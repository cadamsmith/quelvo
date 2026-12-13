using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// In a class library on ASP.NET Core's shared framework, turns <c>FormsAuthentication.SetAuthCookie(name, persistent)</c>
/// into a cookie-scheme <c>SignInAsync</c> and drops <c>Response.SuppressFormsAuthenticationRedirect = true;</c> (ADR 0101).
/// </summary>
/// <remarks>
/// <para>The call becomes <c>await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal,
/// new AuthenticationProperties { IsPersistent = persistent })</c>. The principal has a <c>ClaimTypes.Name</c> claim, so
/// <c>User.Identity.Name</c> is the name as before, and the scheme as its authentication type: without one,
/// <c>IsAuthenticated</c> is false and every signed-in user looks anonymous. <c>context</c> is the enclosing method's
/// <c>HttpContext</c> parameter, or <c>CurrentHttpContext.Value</c> (ADR 0096) where the project has it.</para>
/// <para>The enclosing method must be a statement-level call site in a <c>void</c> or <c>Task</c> method: a <c>void</c> one
/// becomes <c>async Task</c>, which is only done when it is private and every use of it is a call statement in an
/// <c>async</c> method of the class (the middleware's <c>InvokeAsync</c>, ADR 0100), each of which gets <c>await</c>.
/// No blocking on the task. Anything else is left with a note.</para>
/// <para><c>SuppressFormsAuthenticationRedirect</c> stopped FormsAuthenticationModule turning a 401 into a login redirect;
/// ASP.NET Core's cookie handler only redirects on a challenge, so the statement has nothing to suppress. A note per
/// project says what each app must configure.</para>
/// </remarks>
public sealed partial class FormsSignInCodemod : IProjectCodemod
{
    public string Name => "forms-signin-to-cookie-signin";

    public bool CanApply(ProjectSnapshot project) =>
        (WebSdk().IsMatch(project.ProjectText)
         || LibrarySdk().IsMatch(project.ProjectText) && project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase))
        && project.Files.Any(f => IsSource(f.Key) && Mentions(f.Value));

    private static bool Mentions(string content) =>
        content.Contains("SetAuthCookie", StringComparison.Ordinal) || content.Contains("SuppressFormsAuthenticationRedirect", StringComparison.Ordinal)
        || content.Contains("FormsAuthenticationTicket", StringComparison.Ordinal) || content.Contains("FormsAuthentication.SignOut", StringComparison.Ordinal)
        || content.Contains("FormsIdentity", StringComparison.Ordinal);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var hasHolder = project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("static class CurrentHttpContext", StringComparison.Ordinal));
        var web = WebSdk().IsMatch(project.ProjectText);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        var signedIn = false;
        var controllerSignIns = 0;
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && Mentions(f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var text = SourceText.From(content);
            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            var edits = new List<(TextSpan Span, string Text)>();
            var madeAsync = new HashSet<MethodDeclarationSyntax>();
            var signedInHere = false;

            // ADR 0124: a web project's controllers sign in and out on their own HttpContext; SetAuthCookie stays libraries' (ADR 0101).
            if (web)
            {
                var controllers = ControllerSignIns(path, root, [.. project.Files.Where(f => IsSource(f.Key) && f.Key != path).Select(f => f.Value)]);
                edits.AddRange(controllers.Edits);
                notes.AddRange(controllers.Notes);
                if (controllers.Edits.Count > 0)
                {
                    signedInHere = true;
                    controllerSignIns++;
                }
            }

            var userData = UserDataReads(root);
            edits.AddRange(userData);
            foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(c => !web && IsSetAuthCookie(c)))
            {
                var line = call.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                var (plan, reason) = Plan(call, hasHolder);
                if (plan is null)
                {
                    notes.Add($"{path}: line {line}: FormsAuthentication.SetAuthCookie is left: {reason}. Sign in with HttpContext.SignInAsync "
                              + "on the app's cookie scheme by hand (ADR 0101).");
                    continue;
                }

                var (context, method) = plan.Value;
                var args = call.ArgumentList.Arguments;
                edits.Add((call.Span,
                    $"await {context}.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(new[] {{ new Claim(ClaimTypes.Name, {args[0]}) }}, "
                    + $"CookieAuthenticationDefaults.AuthenticationScheme)), new AuthenticationProperties {{ IsPersistent = {args[1]} }})"));
                signedIn = signedInHere = true;
                if (!method.Modifiers.Any(SyntaxKind.AsyncKeyword) && madeAsync.Add(method))
                {
                    edits.Add((method.ReturnType.Span, "async Task"));
                    foreach (var caller in Callers(method))
                    {
                        edits.Add((new TextSpan(caller.SpanStart, 0), "await "));
                    }
                }
            }

            foreach (var statement in root.DescendantNodes().OfType<ExpressionStatementSyntax>().Where(s => !web && IsSuppressRedirect(s)))
            {
                var first = text.Lines.GetLineFromPosition(statement.SpanStart);
                var last = text.Lines.GetLineFromPosition(statement.Span.End);
                edits.Add((TextSpan.FromBounds(first.Start, last.EndIncludingLineBreak), ""));
            }

            if (edits.Count == 0)
            {
                continue;
            }

            if (signedInHere
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), "System.Security.Claims", "System.Threading.Tasks",
                    "Microsoft.AspNetCore.Authentication", "Microsoft.AspNetCore.Authentication.Cookies") is { } usings)
            {
                edits.Add(usings);
            }
            else if (!signedInHere && userData.Count > 0
                     && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), "System.Security.Claims") is { } claims)
            {
                edits.Add(claims);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        if (controllerSignIns > 0)
        {
            notes.Add($"{project.ProjectFile}: the forms sign-in and sign-out in controllers are now SignInAsync and SignOutAsync on "
                      + "CookieAuthenticationDefaults.AuthenticationScheme, and their actions are async (ADR 0124). The ticket's user data "
                      + "is a ClaimTypes.UserData claim, which FormsIdentity's Ticket.UserData now reads. The cookie lasts the browser "
                      + "session unless the old code gave it the ticket's expiry, as before.");
        }

        if (signedIn)
        {
            notes.Add($"{project.ProjectFile}: FormsAuthentication.SetAuthCookie is now SignInAsync on CookieAuthenticationDefaults.AuthenticationScheme "
                      + "(ADR 0101). Each app that uses this library adds builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)"
                      + ".AddCookie(options => ...) with the cookie name, timeout and sliding expiration of its Web.config <forms> element, and "
                      + "app.UseAuthentication(). Forms cookies cannot be read by the new app: users sign in again at cutover.");
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary>The context to sign in on and the method that will await it, or why the call is left.</summary>
    private static ((string Context, MethodDeclarationSyntax Method)? Plan, string Reason) Plan(InvocationExpressionSyntax call, bool hasHolder)
    {
        if (call.ArgumentList.Arguments.Count != 2 || call.ArgumentList.Arguments.Any(a => a.NameColon is not null || !a.RefKindKeyword.IsKind(SyntaxKind.None)))
        {
            return (null, "it is not the (userName, createPersistentCookie) overload");
        }

        if (call.Parent is not ExpressionStatementSyntax
            || call.Ancestors().TakeWhile(a => a is not MethodDeclarationSyntax).Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            || call.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { Body: not null } method)
        {
            return (null, "it is not a statement in a method's body");
        }

        var context = method.ParameterList.Parameters.FirstOrDefault(p => AspNetCoreReceivers.IsType(p.Type, "HttpContext"))?.Identifier.ValueText
                      ?? (hasHolder ? "CurrentHttpContext.Value" : null);
        if (context is null)
        {
            return (null, "no ASP.NET Core HttpContext is in reach");
        }

        if (method.Modifiers.Any(SyntaxKind.AsyncKeyword))
        {
            return ((context, method), "");
        }

        if (method.ReturnType is not PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword })
        {
            return (null, $"{method.Identifier.ValueText} returns a value, so it cannot simply become async");
        }

        if (method.Modifiers.Any(m => m.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword)
            || method.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Modifiers.Any(SyntaxKind.PartialKeyword) == true)
        {
            return (null, $"{method.Identifier.ValueText} is not private, so its callers cannot all be seen to await it");
        }

        var type = method.FirstAncestorOrSelf<TypeDeclarationSyntax>()!;
        var uses = type.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.ValueText == method.Identifier.ValueText).ToList();
        if (uses.Count == 0 || uses.Count != Callers(method).Count())
        {
            return (null, $"{method.Identifier.ValueText} is used other than as a call statement in an async method");
        }

        return ((context, method), "");
    }

    /// <summary>The call statements' invocations of <paramref name="method"/> in async methods of its type.</summary>
    private static IEnumerable<InvocationExpressionSyntax> Callers(MethodDeclarationSyntax method) =>
        method.FirstAncestorOrSelf<TypeDeclarationSyntax>()!.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(i => i.Expression is IdentifierNameSyntax name && name.Identifier.ValueText == method.Identifier.ValueText
                        && i.Parent is ExpressionStatementSyntax
                        && i.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } caller && caller != method && caller.Modifiers.Any(SyntaxKind.AsyncKeyword)
                        && !i.Ancestors().TakeWhile(a => a != caller).Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax));

    private static bool IsSetAuthCookie(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetAuthCookie" } access
        && access.Expression.ToString() is "FormsAuthentication" or "System.Web.Security.FormsAuthentication";

    /// <summary><c>x.Response.SuppressFormsAuthenticationRedirect = true;</c></summary>
    private static bool IsSuppressRedirect(ExpressionStatementSyntax statement) =>
        statement.Expression is AssignmentExpressionSyntax
        {
            RawKind: (int)SyntaxKind.SimpleAssignmentExpression,
            Left: MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "SuppressFormsAuthenticationRedirect",
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Response" },
            },
            Right: LiteralExpressionSyntax { RawKind: (int)SyntaxKind.TrueLiteralExpression },
        };

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk""", RegexOptions.IgnoreCase)]
    private static partial Regex LibrarySdk();

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk\.Web""", RegexOptions.IgnoreCase)]
    private static partial Regex WebSdk();
}
