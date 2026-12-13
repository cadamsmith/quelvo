using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// In a web project's controllers: a hand-made forms ticket sign-in and <c>FormsAuthentication.SignOut()</c> become
/// cookie-scheme <c>SignInAsync</c> and <c>SignOutAsync</c>, the ticket's user data going into a
/// <c>ClaimTypes.UserData</c> claim; and, in any project, <c>FormsIdentity</c>'s <c>Ticket.UserData</c> reads that claim
/// (ADR 0124).
/// </summary>
public sealed partial class FormsSignInCodemod
{
    /// <summary>The claim the ticket's user data travels in, written at sign-in and read where <c>Ticket.UserData</c> was.</summary>
    internal const string UserDataClaim = "ClaimTypes.UserData";

    private const string Scheme = "CookieAuthenticationDefaults.AuthenticationScheme";

    /// <summary>What a controller's sign-in and sign-out became, with the actions that must now be async.</summary>
    private sealed class ControllerAuth
    {
        public List<(TextSpan Span, string Text)> Edits { get; } = [];

        public HashSet<MethodDeclarationSyntax> Actions { get; } = [];

        public List<string> Notes { get; } = [];
    }

    /// <summary>The sign-ins and sign-outs in a web project file's controller actions, or why each is left.</summary>
    private static ControllerAuth ControllerSignIns(string path, SyntaxNode root, IReadOnlyCollection<string> otherSources)
    {
        var result = new ControllerAuth();
        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(c => SimpleName(c.Type) == "FormsAuthenticationTicket"))
        {
            if (creation.Parent is not EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax first } } })
            {
                continue;
            }

            var line = first.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            if (TicketSignIn(first, creation, out var span, out var replacement) is { } why)
            {
                result.Notes.Add($"{path}: line {line}: the forms ticket sign-in is left: {why}. Sign in with HttpContext.SignInAsync on the "
                                 + "cookie scheme by hand (see the forms-auth-to-cookie-auth recipe).");
                continue;
            }

            if (Action(first, otherSources) is not { } action)
            {
                result.Notes.Add($"{path}: line {line}: the forms ticket sign-in is left: it is not in a controller action that can become async.");
                continue;
            }

            result.Edits.Add((span, replacement));
            result.Actions.Add(action);
        }

        foreach (var signOut in root.DescendantNodes().OfType<ExpressionStatementSyntax>().Where(IsSignOut))
        {
            if (Action(signOut, otherSources) is not { } action)
            {
                continue;
            }

            result.Edits.Add((signOut.Span, $"await HttpContext.SignOutAsync({Scheme});"));
            result.Actions.Add(action);
        }

        foreach (var action in result.Actions)
        {
            if (!action.Modifiers.Any(SyntaxKind.AsyncKeyword))
            {
                var type = action.ReturnType is PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword } ? "Task" : $"Task<{action.ReturnType}>";
                result.Edits.Add((action.ReturnType.Span, $"async {type}"));
            }
        }

        return result;
    }

    /// <summary>
    /// Checks the statements from the ticket on are exactly the forms sign-in, and gives their span and the
    /// <c>SignInAsync</c> that replaces them; or why not.
    /// </summary>
    /// <remarks>
    /// <code>
    /// var ticket = new FormsAuthenticationTicket(v, name, DateTime.Now, DateTime.Now.AddMinutes(FormsAuthentication.Timeout.TotalMinutes), persistent, userData[, FormsAuthentication.FormsCookiePath]);
    /// var cookie = new HttpCookie(FormsAuthentication.FormsCookieName, FormsAuthentication.Encrypt(ticket)) { HttpOnly = true, Path = FormsAuthentication.FormsCookiePath };
    /// if (persistent) { cookie.Expires = ticket.Expiration; }   // optional: without it the cookie lasted the browser session
    /// Response.Cookies.Add(cookie);
    /// </code>
    /// </remarks>
    private static string? TicketSignIn(LocalDeclarationStatementSyntax first, ObjectCreationExpressionSyntax creation, out TextSpan span, out string replacement)
    {
        span = default;
        replacement = "";
        if (first.Parent is not BlockSyntax block)
        {
            return "it is not a statement in a block";
        }

        var args = creation.ArgumentList?.Arguments ?? default;
        if (args.Any(a => a.NameColon is not null))
        {
            return "its ticket is made with named arguments";
        }

        if (args.Count is not (6 or 7)
            || args[2].Expression.ToString() != "DateTime.Now"
            || args[3].Expression.ToString() != "DateTime.Now.AddMinutes(FormsAuthentication.Timeout.TotalMinutes)"
            || args.Count == 7 && args[6].Expression.ToString() != "FormsAuthentication.FormsCookiePath")
        {
            return "its ticket is not issued now, for the forms timeout, on the forms cookie path";
        }

        var ticket = ((VariableDeclaratorSyntax)creation.Parent!.Parent!).Identifier.ValueText;
        var statements = block.Statements;
        var at = statements.IndexOf(first);
        if (at + 2 >= statements.Count
            || statements[at + 1] is not LocalDeclarationStatementSyntax { Declaration.Variables: [{ Initializer.Value: ObjectCreationExpressionSyntax cookieCreation } cookieVariable] }
            || SimpleName(cookieCreation.Type) != "HttpCookie"
            || cookieCreation.ArgumentList?.Arguments.ToString() != $"FormsAuthentication.FormsCookieName, FormsAuthentication.Encrypt({ticket})"
            || cookieCreation.Initializer?.Expressions.Any(e => e.ToString().Replace(" ", "", StringComparison.Ordinal) is not ("HttpOnly=true" or "Path=FormsAuthentication.FormsCookiePath")) == true)
        {
            return "the next statement is not the forms cookie made from it";
        }

        var cookie = cookieVariable.Identifier.ValueText;
        var next = at + 2;
        var persistent = "false";
        if (statements[next] is IfStatementSyntax { Else: null } condition && Only(condition.Statement) is ExpressionStatementSyntax set
            && set.ToString().Replace(" ", "", StringComparison.Ordinal) == $"{cookie}.Expires={ticket}.Expiration;")
        {
            if (condition.Condition.ToString() != args[4].Expression.ToString())
            {
                return "the cookie's expiry depends on something other than the ticket's persistence";
            }

            persistent = condition.Condition.ToString();
            next++;
        }
        else if (statements[next].ToString().Replace(" ", "", StringComparison.Ordinal) == $"{cookie}.Expires={ticket}.Expiration;")
        {
            persistent = "true";
            next++;
        }

        if (next >= statements.Count || statements[next].ToString() != $"Response.Cookies.Add({cookie});")
        {
            return "the cookie is not added to the response next";
        }

        // Nothing after the sign-in may read the ticket or the cookie.
        if (statements.Skip(next + 1).Any(s => s.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == ticket || i.Identifier.ValueText == cookie)))
        {
            return "the ticket or cookie is used after it is added";
        }

        var userData = args[5].Expression;
        var data = userData is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } ? userData.ToString() : $"{userData} ?? string.Empty";
        span = TextSpan.FromBounds(first.SpanStart, statements[next].Span.End);
        replacement = $"await HttpContext.SignInAsync({Scheme}, new ClaimsPrincipal(new ClaimsIdentity(new[] {{ new Claim(ClaimTypes.Name, {args[1]}), "
                      + $"new Claim({UserDataClaim}, {data}) }}, {Scheme})), new AuthenticationProperties {{ IsPersistent = {persistent} }});";
        return null;
    }

    private static StatementSyntax? Only(StatementSyntax statement) => statement is BlockSyntax { Statements: [var one] } ? one : statement is BlockSyntax ? null : statement;

    /// <summary>
    /// The controller action <paramref name="statement"/> is in, when it can become async: an instance method of a class
    /// named <c>...Controller</c>, not in a lambda, and called by nothing in the project (MVC calls it).
    /// </summary>
    private static MethodDeclarationSyntax? Action(StatementSyntax statement, IReadOnlyCollection<string> otherSources)
    {
        if (statement.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { Body: not null } method
            || method.Modifiers.Any(SyntaxKind.StaticKeyword)
            || statement.Ancestors().TakeWhile(a => a != method).Any(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            || method.Parent is not ClassDeclarationSyntax type || !type.Identifier.ValueText.EndsWith("Controller", StringComparison.Ordinal)
            || method.ReturnType.ToString().StartsWith("Task", StringComparison.Ordinal) && !method.Modifiers.Any(SyntaxKind.AsyncKeyword))
        {
            return null;
        }

        var name = method.Identifier.ValueText;
        bool Calls(SyntaxNode root) => root.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i => i.Expression switch
        {
            IdentifierNameSyntax called => called.Identifier.ValueText == name,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: var member } => member == name,
            _ => false,
        });

        return Calls(type) || otherSources.Any(s => s.Contains(name + "(", StringComparison.Ordinal) && Calls(CSharpSyntaxTree.ParseText(s).GetRoot()))
            ? null
            : method;
    }

    private static bool IsSignOut(ExpressionStatementSyntax statement) =>
        statement.Expression is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0, Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SignOut" } access }
        && access.Expression.ToString() is "FormsAuthentication" or "System.Web.Security.FormsAuthentication";

    /// <summary>
    /// <c>x.Ticket.UserData</c> where <c>x</c> is a <c>FormsIdentity</c>, read from the user data claim instead, and the
    /// <c>FormsIdentity</c> that typed <c>x</c> made a <c>ClaimsIdentity</c>. A file using <c>FormsIdentity</c> any other
    /// way (another ticket member, <c>new FormsIdentity</c>) is left as it is.
    /// </summary>
    private static List<(TextSpan Span, string Text)> UserDataReads(SyntaxNode root)
    {
        var types = root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.ValueText == "FormsIdentity").ToList();
        if (types.Count == 0)
        {
            return [];
        }

        var edits = new List<(TextSpan Span, string Text)>();
        var identities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in types)
        {
            switch (type.Parent)
            {
                // var x = expr as FormsIdentity;  FormsIdentity x = (FormsIdentity)expr;
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression } cast
                    when cast.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }:
                    identities.Add(declarator.Identifier.ValueText);
                    break;
                case CastExpressionSyntax cast when cast.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }:
                    identities.Add(declarator.Identifier.ValueText);
                    break;
                case VariableDeclarationSyntax { Variables: [var declared] }:
                    identities.Add(declared.Identifier.ValueText);
                    break;
                default:
                    return [];
            }

            edits.Add((type.Span, "ClaimsIdentity"));
        }

        foreach (var name in root.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => identities.Contains(i.Identifier.ValueText)))
        {
            if (name.Parent is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Ticket" } ticket || ticket.Expression != name)
            {
                continue;
            }

            if (ticket.Parent is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "UserData" } data)
            {
                return [];
            }

            edits.Add((data.Span, $"{name}.FindFirst({UserDataClaim})?.Value"));
        }

        return edits;
    }

    private static string SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };
}
