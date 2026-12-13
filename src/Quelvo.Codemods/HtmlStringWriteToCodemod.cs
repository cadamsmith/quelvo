using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a class that implemented MVC 5's <c>IHtmlString</c> the <c>WriteTo</c> that ASP.NET Core's <c>IHtmlContent</c>
/// needs (ADR 0162). <c>IHtmlString</c> had one member, <c>ToHtmlString()</c>; once the class implements
/// <c>IHtmlContent</c> it fails with CS0535 until it can write itself.
/// </summary>
/// <remarks>
/// <para>For a class whose base list names <c>IHtmlString</c> or <c>IHtmlContent</c> (simple or qualified), that has a
/// parameterless <c>string ToHtmlString()</c> and no <c>WriteTo</c>:</para>
/// <list type="bullet">
/// <item>an <c>IHtmlString</c> base becomes <c>IHtmlContent</c>. <c>ihtmlstring-to-ihtmlcontent</c> does this in libraries
/// only (ADR 0098); a web project's class gets it here;</item>
/// <item><c>public void WriteTo(TextWriter writer, HtmlEncoder encoder) =&gt; writer.Write(ToHtmlString());</c> goes after
/// <c>ToHtmlString</c>. It writes the string as it is, without encoding: <c>IHtmlString</c> meant the string was HTML
/// already, and MVC 5 wrote it unencoded, so the page renders the same (the owner's choice).</item>
/// </list>
/// <para>The file gets the <c>System.IO</c>, <c>System.Text.Encodings.Web</c> and <c>Microsoft.AspNetCore.Html</c> usings
/// it needs. <c>ToHtmlString()</c> stays, so callers keep it.</para>
/// </remarks>
public sealed class HtmlStringWriteToCodemod : ICodemod
{
    public string Name => "ihtmlstring-writeto";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("ToHtmlString", StringComparison.Ordinal)
        && (file.Content.Contains("IHtmlString", StringComparison.Ordinal) || file.Content.Contains("IHtmlContent", StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var newline = ConstructorInjection.NewlineOf(content);
        var edits = new List<(TextSpan Span, string Text)>();

        foreach (var type in root.DescendantNodes().OfType<TypeDeclarationSyntax>().Where(t => t is ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax))
        {
            var bases = type.BaseList?.Types.Select(b => b.Type).Where(t => LastName(t) is "IHtmlString" or "IHtmlContent").ToList() ?? [];
            var toHtml = type.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m =>
                m.Identifier.ValueText == "ToHtmlString" && m.ParameterList.Parameters.Count == 0 && m.ReturnType.ToString() == "string");
            if (bases.Count == 0 || toHtml is null
                || type.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "WriteTo"))
            {
                continue;
            }

            foreach (var name in bases.Where(b => LastName(b) == "IHtmlString"))
            {
                edits.Add((name.Span, "IHtmlContent"));
            }

            var indent = Indentation(content, toHtml);
            edits.Add((new TextSpan(toHtml.FullSpan.End, 0),
                newline + indent + "public void WriteTo(TextWriter writer, HtmlEncoder encoder)" + newline
                + indent + "{" + newline
                + indent + "    writer.Write(ToHtmlString());" + newline
                + indent + "}" + newline));
        }

        if (edits.Count == 0)
        {
            return file;
        }

        if (ConstructorInjection.AddUsings(root, content, newline, "System.IO", "System.Text.Encodings.Web", "Microsoft.AspNetCore.Html") is { } usings)
        {
            edits.Add(usings);
        }

        return file with { Content = ConstructorInjection.ApplyEdits(content, edits) };
    }

    private static string LastName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => "",
    };

    /// <summary>The whitespace before the member's first token on its line.</summary>
    private static string Indentation(string content, SyntaxNode member)
    {
        var start = member.SpanStart;
        var lineStart = content.LastIndexOf('\n', Math.Max(start - 1, 0)) + 1;
        var leading = content[lineStart..start];
        return string.IsNullOrWhiteSpace(leading) ? leading : "    ";
    }
}
