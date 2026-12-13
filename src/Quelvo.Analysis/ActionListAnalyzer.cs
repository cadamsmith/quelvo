using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>
/// Lists every controller action with its verbs, attribute route and the roles it asks for (ADR 0067), so the
/// confidence report can say which actions the recordings reached. Syntax only: a route set up in code (RouteConfig,
/// WebApiConfig) is not read, so the report matches by the conventional routes and the attribute routes it can see.
/// </summary>
public sealed class ActionListAnalyzer : IAnalyzer
{
    private static readonly string[] Verbs = ["Get", "Post", "Put", "Delete", "Patch", "Head", "Options"];

    public string Name => "action-list";

    public void Analyze(AnalysisContext context)
    {
        foreach (var project in context.Projects.Where(p => p.Language == "C#"))
        {
            var projectDir = Path.GetDirectoryName(context.Absolute(project.Path))!;
            foreach (var file in context.EnumerateFiles(projectDir, "*.cs").Order(StringComparer.Ordinal))
            {
                var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), path: file).GetRoot();
                foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    if (BaseName(type) is not { } baseName)
                    {
                        continue;
                    }

                    var isApi = baseName == "ApiController";
                    var controller = type.Identifier.ValueText;
                    controller = controller.EndsWith("Controller", StringComparison.Ordinal) && controller.Length > "Controller".Length
                        ? controller[..^"Controller".Length]
                        : controller;
                    var prefix = StringArgument(type.AttributeLists, "RoutePrefix");
                    var classRoles = Roles(type.AttributeLists);
                    var classAuthorized = Has(type.AttributeLists, "Authorize");

                    foreach (var method in type.Members.OfType<MethodDeclarationSyntax>().Where(IsAction))
                    {
                        var attributes = method.AttributeLists;
                        var verbs = attributes.SelectMany(l => l.Attributes)
                            .Select(a => AttributeName(a))
                            .Where(n => n.StartsWith("Http", StringComparison.Ordinal))
                            .Select(n => n[4..].ToUpperInvariant())
                            .Where(n => Verbs.Contains(char.ToUpperInvariant(n[0]) + n[1..].ToLowerInvariant()))
                            .Distinct()
                            .ToList();
                        if (verbs.Count == 0 && isApi)
                        {
                            // Web API picks the action by a verb at the start of its name.
                            var named = Verbs.FirstOrDefault(v => method.Identifier.ValueText.StartsWith(v, StringComparison.OrdinalIgnoreCase));
                            if (named is not null)
                            {
                                verbs.Add(named.ToUpperInvariant());
                            }
                        }

                        var route = StringArgument(attributes, "Route");
                        var template = route is null ? null
                            : route.StartsWith('~') ? route.TrimStart('~', '/')
                            : string.IsNullOrEmpty(prefix) ? route
                            : route.Length == 0 ? prefix : prefix.TrimEnd('/') + "/" + route;
                        if (route is null && prefix is not null && isApi)
                        {
                            template = prefix;
                        }

                        var anonymous = Has(attributes, "AllowAnonymous");
                        var roles = Roles(attributes).Concat(classRoles).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                        var requiresSignIn = !anonymous && (classAuthorized || Has(attributes, "Authorize"));
                        context.Actions.Add(new ActionInfo(
                            project.Path, controller, method.Identifier.ValueText, isApi, verbs, template,
                            anonymous ? [] : roles, requiresSignIn));
                    }
                }
            }
        }
    }

    private static string? BaseName(ClassDeclarationSyntax type)
    {
        if (type.BaseList is null)
        {
            return null;
        }

        foreach (var t in type.BaseList.Types)
        {
            var name = t.Type.ToString();
            name = name[(name.LastIndexOf('.') + 1)..];
            if (name.EndsWith("Controller", StringComparison.Ordinal) || name == "ControllerBase")
            {
                return name;
            }
        }

        return null;
    }

    private static bool IsAction(MethodDeclarationSyntax method) =>
        method.Modifiers.Any(SyntaxKind.PublicKeyword)
        && !method.Modifiers.Any(SyntaxKind.StaticKeyword)
        && !Has(method.AttributeLists, "NonAction");

    private static string AttributeName(AttributeSyntax a)
    {
        var name = a.Name.ToString();
        name = name[(name.LastIndexOf('.') + 1)..];
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }

    private static bool Has(SyntaxList<AttributeListSyntax> lists, string name) =>
        lists.SelectMany(l => l.Attributes).Any(a => AttributeName(a) == name);

    private static string? StringArgument(SyntaxList<AttributeListSyntax> lists, string name)
    {
        var attribute = lists.SelectMany(l => l.Attributes).FirstOrDefault(a => AttributeName(a) == name);
        var first = attribute?.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals is null)?.Expression;
        return first is LiteralExpressionSyntax { Token.Value: string value } ? value : attribute is null ? null : "";
    }

    private static IEnumerable<string> Roles(SyntaxList<AttributeListSyntax> lists)
    {
        foreach (var attribute in lists.SelectMany(l => l.Attributes).Where(a => AttributeName(a) == "Authorize"))
        {
            var roles = attribute.ArgumentList?.Arguments
                .FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == "Roles")?.Expression;
            if (roles is LiteralExpressionSyntax { Token.Value: string value })
            {
                foreach (var role in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    yield return role;
                }
            }
        }
    }
}
