using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Marks controller-derived classes without the "Controller" suffix <c>[NonController]</c>, so a class MVC 5 never
/// routed to stays unrouted on ASP.NET Core. Detection is <see cref="ControllerDiscovery.IsUnsuffixedController"/>.
/// </summary>
/// <remarks>
/// <para>
/// This keeps legacy behaviour; the owner may want the class live instead (rename it, or remove the attribute).
/// <c>quelvo scan</c> rule QV2008 lists the same classes so that choice shows up in the report.
/// </para>
/// <para>
/// Writes <c>[NonController]</c> when the file already has <c>using Microsoft.AspNetCore.Mvc;</c>, otherwise
/// <c>[Microsoft.AspNetCore.Mvc.NonController]</c>, so the result compiles whether or not the namespace codemod has run.
/// The attribute goes on its own line above the class and any existing attributes, after doc comments.
/// Classes inside inactive <c>#if</c> blocks are not seen.
/// </para>
/// </remarks>
public sealed class NonControllerCodemod : ICodemod
{
    private const string AspNetCoreMvc = "Microsoft.AspNetCore.Mvc";

    public string Name => "non-controller";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("Controller", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var targets = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(ControllerDiscovery.IsUnsuffixedController)
            .ToList();

        if (targets.Count == 0)
        {
            return file;
        }

        var hasUsing = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Any(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name?.ToString() == AspNetCoreMvc);
        var attribute = hasUsing ? "[NonController]" : $"[{AspNetCoreMvc}.NonController]";
        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        var builder = new StringBuilder(content);
        foreach (var type in targets.OrderByDescending(t => t.SpanStart))
        {
            var position = type.SpanStart;
            var lineStart = content.LastIndexOf('\n', Math.Max(position - 1, 0)) + 1;
            var indent = content[lineStart..position];
            var separator = string.IsNullOrWhiteSpace(indent) ? newline + indent : " ";
            builder.Insert(position, attribute + separator);
        }

        return file with { Content = builder.ToString() };
    }
}
