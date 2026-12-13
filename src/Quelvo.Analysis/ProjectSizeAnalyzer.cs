using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>
/// Measures each C# project (files, lines, views, controllers, actions) so a small app can be told from a large one,
/// and flags very large controllers. Counts are rough: syntax only, generated code included.
/// </summary>
public sealed class ProjectSizeAnalyzer(int largeControllerLines = 1000) : IAnalyzer
{
    private static readonly string[] ViewPatterns = ["*.cshtml", "*.aspx", "*.ascx"];

    public string Name => "project-size";

    public void Analyze(AnalysisContext context)
    {
        for (var i = 0; i < context.Projects.Count; i++)
        {
            var project = context.Projects[i];
            if (project.Language != "C#")
            {
                continue;
            }

            var projectDir = Path.GetDirectoryName(context.Absolute(project.Path))!;
            int files = 0, lines = 0, controllers = 0, actions = 0, largest = 0, large = 0;
            string? largestFile = null;

            foreach (var file in context.EnumerateFiles(projectDir, "*.cs").Order(StringComparer.Ordinal))
            {
                var text = File.ReadAllText(file);
                files++;
                lines += text.AsSpan().Count('\n') + (text.Length > 0 && text[^1] != '\n' ? 1 : 0);

                var root = CSharpSyntaxTree.ParseText(text, path: file).GetRoot();
                foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(IsController))
                {
                    controllers++;
                    actions += type.Members.OfType<MethodDeclarationSyntax>().Count(IsAction);

                    var span = type.GetLocation().GetLineSpan();
                    var length = span.EndLinePosition.Line - span.StartLinePosition.Line + 1;
                    if (length >= largeControllerLines)
                    {
                        large++;
                    }

                    if (length > largest)
                    {
                        largest = length;
                        largestFile = file;
                    }
                }
            }

            var views = ViewPatterns.Sum(p => context.EnumerateFiles(projectDir, p).Count());
            context.Projects[i] = project with { Size = new ProjectSize(files, lines, views, controllers, actions, largest) };

            if (large > 0)
            {
                context.Findings.Add(new Finding(
                    "QV2004", Severity.Medium, $"Large controllers ({largeControllerLines:N0}+ lines) → hard to review",
                    $"{large} controller(s) of {largeControllerLines:N0} lines or more; the largest is {largest:N0} lines. "
                    + "Mechanical edits in files this size are hard to review by eye, so lean on replay to verify them.",
                    project.Path, context.Relative(largestFile!), large));
            }
        }
    }

    /// <summary>A class whose base type name ends in "Controller": Controller, ApiController, ControllerBase, BaseController...</summary>
    private static bool IsController(ClassDeclarationSyntax type) =>
        type.BaseList is { } bases && bases.Types.Any(t =>
        {
            var name = t.Type.ToString();
            name = name[(name.LastIndexOf('.') + 1)..];
            return name.EndsWith("Controller", StringComparison.Ordinal) || name == "ControllerBase";
        });

    private static bool IsAction(MethodDeclarationSyntax method) =>
        method.Modifiers.Any(SyntaxKind.PublicKeyword)
        && !method.Modifiers.Any(SyntaxKind.StaticKeyword)
        && !method.AttributeLists.SelectMany(l => l.Attributes).Any(a => a.Name.ToString() is "NonAction" or "NonActionAttribute");
}
