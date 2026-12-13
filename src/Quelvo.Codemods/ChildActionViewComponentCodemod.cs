using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves an MVC 5 child action (<c>[ChildActionOnly]</c>, gone on ASP.NET Core) to a view component, and its
/// <c>@Html.Action("A", "C")</c> calls to <c>@await Component.InvokeAsync("A")</c> (ADR 0107).
/// </summary>
/// <remarks>
/// <para>The action becomes <c>ViewComponents/&lt;A&gt;ViewComponent.cs</c> in the controller's namespace, with an
/// <c>Invoke()</c> method holding the same body:</para>
/// <list type="bullet">
/// <item><c>return PartialView("_X")</c> (or <c>PartialView()</c>, the action's own name) → <c>return View("~/Views/…/_X.cshtml")</c>:
/// the view MVC 5 found, in <c>Views/&lt;C&gt;/</c> and then <c>Views/Shared/</c>, by path, so it does not move.</item>
/// <item>A controller field set with <c>new T()</c> becomes a local set the same way: MVC 5 made a new controller for
/// each child action, so each render already had its own. It is <c>using var</c> when the controller's
/// <c>Dispose</c> disposes it.</item>
/// </list>
/// <para>Left, with a note: any other attribute, parameters, a base type other than <c>Controller</c>, a body that uses
/// the controller's other members, <c>this</c>, or what a view component lacks (<c>Response</c>, <c>Session</c>,
/// <c>Json</c>, redirects...), any other return, a view not found, and a name taken twice. A call naming a moved action
/// any other way (no controller, route values, <c>RenderAction</c>) is left and noted.</para>
/// </remarks>
public sealed partial class ChildActionViewComponentCodemod : IProjectCodemod
{
    private const string Attribute = "ChildActionOnly";

    /// <summary>Members a controller has and a view component does not.</summary>
    private static readonly HashSet<string> ControllerOnly = new(StringComparer.Ordinal)
    {
        "Response", "Session", "Server", "Json", "Content", "View", "PartialView", "Redirect", "RedirectPermanent",
        "RedirectToAction", "RedirectToActionPermanent", "RedirectToRoute", "RedirectToRoutePermanent", "LocalRedirect",
        "File", "HttpNotFound", "NotFound", "Ok", "BadRequest", "StatusCode", "Unauthorized", "Forbid", "Challenge",
        "SignIn", "SignOut", "Problem", "Created", "Accepted", "NoContent", "JavaScript", "ControllerContext",
        "TryUpdateModel", "UpdateModel", "TryValidateModel", "ValidateModel", "Resolver", "Profile", "AsyncManager",
        "ActionInvoker", "Binders", "ValidateRequest", "Dispose", "Execute", "Initialize",
    };

    public string Name => "child-action-view-component";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsSource(f.Key) && f.Value.Contains(Attribute, StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = project.ProjectFile.Contains('/', StringComparison.Ordinal) ? project.ProjectFile[..(project.ProjectFile.LastIndexOf('/') + 1)] : "";
        var sources = project.Files
            .Where(f => IsSource(f.Key))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var declaredTypes = sources
            .SelectMany(s => s.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            .Select(t => t.Identifier.ValueText)
            .ToHashSet(StringComparer.Ordinal);

        var notes = new List<string>();
        var found = new List<Move>();
        foreach (var (path, content, root) in sources.Where(s => s.Content.Contains(Attribute, StringComparison.Ordinal)))
        {
            foreach (var method in root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(IsChildAction))
            {
                var controller = method.Parent as ClassDeclarationSyntax;
                var label = $"{path}: child action {controller?.Identifier.ValueText}.{method.Identifier.ValueText} is left";
                var reason = Refusal(method, controller, path, folder, project, out var move);
                if (reason is not null)
                {
                    notes.Add($"{label}: {reason}.");
                }
                else
                {
                    found.Add(move! with { Path = path, Content = content });
                }
            }
        }

        // A view component name is the project's: it must be taken once, and not already.
        var moves = new List<Move>();
        foreach (var group in found.GroupBy(m => m.Action, StringComparer.Ordinal))
        {
            var componentPath = $"{folder}ViewComponents/{group.Key}ViewComponent.cs";
            if (group.Count() > 1 || declaredTypes.Contains(group.Key + "ViewComponent") || project.Files.ContainsKey(componentPath))
            {
                notes.AddRange(group.Select(m =>
                    $"{m.Path}: child action {m.Controller}Controller.{m.Action} is left: the view component name {group.Key}ViewComponent is taken."));
                continue;
            }

            moves.Add(group.Single() with { ComponentPath = componentPath });
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var byFile in moves.GroupBy(m => m.Path, StringComparer.Ordinal))
        {
            var content = byFile.First().Content;
            // Directives before an action's comments stay in the controller (ADR 0163).
            var edits = byFile.Select(m => (MemberTrivia.WithoutDirectives(m.Method), "")).ToList();
            files[byFile.Key] = ApplyEdits(content, edits);
            foreach (var move in byFile)
            {
                files[move.ComponentPath] = ComponentText(move, ConstructorInjection.NewlineOf(content));
            }
        }

        foreach (var view in project.Files.Where(f => f.Key.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var rewritten = HtmlAction().Replace(view.Value, match =>
                moves.Any(m => m.Action == match.Groups["action"].Value && m.Controller == match.Groups["controller"].Value)
                    ? $"@await Component.InvokeAsync(\"{match.Groups["action"].Value}\")"
                    : match.Value);
            if (!ReferenceEquals(rewritten, view.Value) && rewritten != view.Value)
            {
                files[view.Key] = rewritten;
            }

            foreach (Match other in AnyActionCall().Matches(rewritten))
            {
                if (moves.Any(m => m.Action == other.Groups["action"].Value))
                {
                    notes.Add($"{view.Key}: Html.{other.Groups["method"].Value}(\"{other.Groups["action"].Value}\"...) is left: "
                              + $"call the {other.Groups["action"].Value} view component with @await Component.InvokeAsync(\"{other.Groups["action"].Value}\").");
                }
            }
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    private sealed record Move(MethodDeclarationSyntax Method, ClassDeclarationSyntax Class, string Controller, string Action,
        string ViewPath, IReadOnlyList<(string Name, string Initializer, bool Disposed)> Fields)
    {
        public string Path { get; init; } = "";

        public string Content { get; init; } = "";

        public string ComponentPath { get; init; } = "";
    }

    private static bool IsChildAction(MethodDeclarationSyntax method) =>
        method.AttributeLists.SelectMany(l => l.Attributes).Any(a => AttributeName(a) == Attribute);

    private static string AttributeName(AttributeSyntax attribute)
    {
        var name = attribute.Name switch
        {
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            SimpleNameSyntax simple => simple.Identifier.ValueText,
            _ => attribute.Name.ToString(),
        };
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }

    /// <summary>Why <paramref name="method"/> cannot move, or null with the <paramref name="move"/> to make.</summary>
    private static string? Refusal(MethodDeclarationSyntax method, ClassDeclarationSyntax? controller, string path, string folder,
        ProjectSnapshot project, out Move? move)
    {
        move = null;
        if (controller is null || !controller.Identifier.ValueText.EndsWith("Controller", StringComparison.Ordinal)
            || controller.Identifier.ValueText == "Controller"
            || controller.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword) || m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.AbstractKeyword))
            || controller.TypeParameterList is not null)
        {
            return "it is not in a plain controller class";
        }

        if (controller.BaseList?.Types.FirstOrDefault()?.Type.ToString() is not ("Controller" or "Microsoft.AspNetCore.Mvc.Controller" or "System.Web.Mvc.Controller"))
        {
            return "the controller's base type is not Controller, whose members a view component may lack";
        }

        if (path.StartsWith(folder + "Areas/", StringComparison.OrdinalIgnoreCase))
        {
            return "it is in an area";
        }

        if (method.AttributeLists.SelectMany(l => l.Attributes).Count() > 1)
        {
            return "it has other attributes (a view component takes none of them)";
        }

        if (method.ParameterList.Parameters.Count > 0 || method.TypeParameterList is not null)
        {
            return "it takes parameters";
        }

        if (method.Modifiers.Count != 1 || !method.Modifiers[0].IsKind(SyntaxKind.PublicKeyword) || method.Body is null)
        {
            return "it is not a public instance method with a block body";
        }

        var body = method.Body;
        if (body.DescendantNodes().Any(n => n is ThisExpressionSyntax or BaseExpressionSyntax))
        {
            return "it uses this or base";
        }

        var controllerName = controller.Identifier.ValueText[..^"Controller".Length];
        var action = method.Identifier.ValueText;
        var members = controller.Members.ToList();
        var fields = new List<(string Name, string Initializer, bool Disposed)>();
        string? viewName = null;
        var returns = body.DescendantNodes(n => n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<ReturnStatementSyntax>().ToList();
        var views = new HashSet<InvocationExpressionSyntax>();
        foreach (var statement in returns)
        {
            if (statement.Expression is not InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "PartialView" } } call
                || call.ArgumentList.Arguments.Count > 2
                || call.ArgumentList.Arguments.Any(a => a.NameColon is not null || !a.RefKindKeyword.IsKind(SyntaxKind.None))
                || (call.ArgumentList.Arguments.Count > 0 && call.ArgumentList.Arguments[0].Expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression }))
            {
                return "it returns something other than PartialView(\"name\") or PartialView(\"name\", model)";
            }

            var name = call.ArgumentList.Arguments.Count > 0 ? ((LiteralExpressionSyntax)call.ArgumentList.Arguments[0].Expression).Token.ValueText : action;
            if (viewName is not null && viewName != name)
            {
                return "it returns more than one view";
            }

            viewName = name;
            views.Add(call);
        }

        if (viewName is null)
        {
            return "it returns no PartialView";
        }

        foreach (var identifier in body.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (identifier.Parent is MemberAccessExpressionSyntax access && access.Name == identifier
                || identifier.Parent is QualifiedNameSyntax qualified && qualified.Right == identifier
                || identifier.Parent is MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax)
            {
                continue;
            }

            var name = identifier.Identifier.ValueText;
            if (name == "PartialView" && identifier.Parent is InvocationExpressionSyntax invocation && views.Contains(invocation))
            {
                continue;
            }

            if (ControllerOnly.Contains(name))
            {
                return $"it uses {name}, which a view component does not have";
            }

            var declared = members.Where(m => Declares(m, name)).ToList();
            if (declared.Count == 0)
            {
                continue;
            }

            if (declared is not [FieldDeclarationSyntax { Declaration.Variables: [{ Initializer.Value: ObjectCreationExpressionSyntax creation }] } field]
                || field.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.ConstKeyword))
                || identifier.Parent is AssignmentExpressionSyntax assignment && assignment.Left == identifier)
            {
                return $"it uses the controller's {name}";
            }

            if (fields.All(f => f.Name != name))
            {
                fields.Add((name, creation.ToString(), DisposedIn(members, name)));
            }
        }

        var viewPath = ViewPath(project, folder, controllerName, viewName);
        if (viewName.Contains('/', StringComparison.Ordinal) || viewName.Contains('~', StringComparison.Ordinal) || viewPath is null)
        {
            return $"its view {viewName} is not in Views/{controllerName} or Views/Shared";
        }

        // Fields in the order the controller declares them, so the locals read the same way.
        var order = members.OfType<FieldDeclarationSyntax>().SelectMany(f => f.Declaration.Variables).Select(v => v.Identifier.ValueText).ToList();
        fields.Sort((a, b) => order.IndexOf(a.Name).CompareTo(order.IndexOf(b.Name)));
        move = new Move(method, controller, controllerName, action, viewPath, fields);
        return null;
    }

    private static bool Declares(MemberDeclarationSyntax member, string name) => member switch
    {
        FieldDeclarationSyntax field => field.Declaration.Variables.Any(v => v.Identifier.ValueText == name),
        PropertyDeclarationSyntax property => property.Identifier.ValueText == name,
        MethodDeclarationSyntax method => method.Identifier.ValueText == name,
        EventDeclarationSyntax e => e.Identifier.ValueText == name,
        EventFieldDeclarationSyntax e => e.Declaration.Variables.Any(v => v.Identifier.ValueText == name),
        _ => false,
    };

    /// <summary>Whether the controller's <c>Dispose</c> calls <c>name.Dispose()</c>.</summary>
    private static bool DisposedIn(IEnumerable<MemberDeclarationSyntax> members, string name) =>
        members.OfType<MethodDeclarationSyntax>()
            .Where(m => m.Identifier.ValueText == "Dispose")
            .SelectMany(m => m.DescendantNodes().OfType<InvocationExpressionSyntax>())
            .Any(i => i.Expression is MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "Dispose",
                Expression: IdentifierNameSyntax target,
            } && target.Identifier.ValueText == name
                || i.Expression is MemberBindingExpressionSyntax { Name.Identifier.ValueText: "Dispose" }
                   && i.Parent is ConditionalAccessExpressionSyntax { Expression: IdentifierNameSyntax conditional }
                   && conditional.Identifier.ValueText == name);

    /// <summary>Where MVC 5 found a partial view: the controller's folder, then Shared.</summary>
    private static string? ViewPath(ProjectSnapshot project, string folder, string controller, string view)
    {
        foreach (var candidate in new[] { $"Views/{controller}/{view}.cshtml", $"Views/Shared/{view}.cshtml" })
        {
            if (project.Files.Keys.Any(k => string.Equals(k, folder + candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return "~/" + candidate;
            }
        }

        return null;
    }

    private static string ComponentText(Move move, string newline)
    {
        var method = move.Method;
        var start = MemberTrivia.WithoutDirectives(method).Start;
        var edits = new List<(TextSpan Span, string Text)>();
        var attributes = method.AttributeLists.Single();
        edits.Add((TextSpan.FromBounds(attributes.Span.Start, attributes.GetLastToken().GetNextToken().SpanStart), ""));
        edits.Add((method.ReturnType.Span, "IViewComponentResult"));
        edits.Add((method.Identifier.Span, "Invoke"));
        foreach (var call in method.Body!.DescendantNodes().OfType<InvocationExpressionSyntax>()
                     .Where(c => c.Parent is ReturnStatementSyntax && c.Expression is IdentifierNameSyntax { Identifier.ValueText: "PartialView" }))
        {
            edits.Add((call.Expression.Span, "View"));
            var path = SymbolDisplay.FormatLiteral(move.ViewPath, quote: true);
            if (call.ArgumentList.Arguments.Count == 0)
            {
                edits.Add((new TextSpan(call.ArgumentList.OpenParenToken.Span.End, 0), path));
            }
            else
            {
                edits.Add((call.ArgumentList.Arguments[0].Expression.Span, path));
            }
        }

        if (move.Fields.Count > 0)
        {
            var indent = Indentation(method.Body.Statements.FirstOrDefault() ?? (SyntaxNode)method.Body, method.SyntaxTree.GetText());
            var locals = string.Concat(move.Fields.Select(f => $"{newline}{indent}{(f.Disposed ? "using " : "")}var {f.Name} = {f.Initializer};"));
            edits.Add((new TextSpan(method.Body.OpenBraceToken.Span.End, 0), locals));
        }

        var text = method.ToFullString();
        foreach (var (span, replacement) in edits.OrderByDescending(e => e.Span.Start))
        {
            text = text.Remove(span.Start - start, span.Length).Insert(span.Start - start, replacement);
        }

        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).SkipWhile(string.IsNullOrWhiteSpace).ToList();
        var methodText = string.Join(newline, lines).TrimEnd();

        var root = (CompilationUnitSyntax)move.Class.SyntaxTree.GetRoot();
        var usings = root.Usings.Select(u => u.ToString()).ToList();
        if (!usings.Contains("using Microsoft.AspNetCore.Mvc;"))
        {
            usings.Add("using Microsoft.AspNetCore.Mvc;");
        }

        var classIndent = Indentation(move.Class, move.Class.SyntaxTree.GetText());
        var type = new List<string>
        {
            $"{classIndent}public class {move.Action}ViewComponent : ViewComponent",
            $"{classIndent}{{",
            methodText,
            $"{classIndent}}}",
        };
        var result = new List<string>(usings) { "" };
        switch (move.Class.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>())
        {
            case FileScopedNamespaceDeclarationSyntax fileScoped:
                result.Add($"namespace {fileScoped.Name};");
                result.Add("");
                result.AddRange(type);
                break;
            case NamespaceDeclarationSyntax block:
                result.Add($"namespace {block.Name}");
                result.Add("{");
                result.AddRange(type);
                result.Add("}");
                break;
            default:
                result.AddRange(type);
                break;
        }

        return string.Join(newline, result) + newline;
    }

    private static string Indentation(SyntaxNode node, SourceText text)
    {
        var line = text.Lines.GetLineFromPosition(node.SpanStart);
        var prefix = text.ToString(TextSpan.FromBounds(line.Start, node.SpanStart));
        return string.IsNullOrWhiteSpace(prefix) ? prefix : "";
    }

    private static string ApplyEdits(string content, IEnumerable<(TextSpan Span, string Text)> edits)
    {
        foreach (var (span, text) in edits.OrderByDescending(e => e.Span.Start))
        {
            content = content.Remove(span.Start, span.Length).Insert(span.Start, text);
        }

        return content;
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>@Html.Action("A", "C")</c>: two literals, nothing else.</summary>
    [GeneratedRegex(@"@Html\.Action\(\s*""(?<action>\w+)""\s*,\s*""(?<controller>\w+)""\s*\)")]
    private static partial Regex HtmlAction();

    [GeneratedRegex(@"Html\.(?<method>Action|RenderAction)\(\s*""(?<action>\w+)""")]
    private static partial Regex AnyActionCall();
}
