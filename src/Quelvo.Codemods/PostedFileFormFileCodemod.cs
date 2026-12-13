using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// MVC 5's uploaded file, <c>HttpPostedFileBase</c> (or its <c>HttpPostedFileWrapper</c>), becomes ASP.NET Core's
/// <c>IFormFile</c> (ADR 0181). Model binding
/// fills either from a file input of the parameter's or property's name, and returns null for an input left empty.
/// </summary>
/// <remarks>
/// <para>The type is renamed wherever it is written (parameters, locals, properties, type arguments, <c>as</c>/<c>is</c>).
/// On a name the enclosing member declares as one (a parameter, local or <c>foreach</c> variable), or a property of the
/// enclosing class declared as one (where <c>InputStream</c> counts its reads in the whole class):</para>
/// <list type="bullet">
/// <item><c>ContentLength</c> (<c>int</c>) → <c>(int)x.Length</c> (<c>long</c>), so the type code sees is unchanged;</item>
/// <item><c>InputStream</c> → <c>OpenReadStream()</c>, only when the member reads it once for that name: each call opens a
/// new stream, where <c>InputStream</c> was one stream whose position moved;</item>
/// <item><c>x.SaveAs(path);</c> → <c>using (var stream = System.IO.File.Create(path)) { x.CopyTo(stream); }</c>;</item>
/// <item><c>FileName</c> and <c>ContentType</c> keep their names and meaning.</item>
/// </list>
/// <para>Left: a file with a class deriving from <c>HttpPostedFileBase</c> or a <c>Mock&lt;HttpPostedFileBase&gt;</c>
/// (test doubles need a person), and <c>Request.Files</c>, whose <c>Form.Files</c> counterpart leaves out inputs left
/// empty where MVC 5 listed them with a length of 0.</para>
/// </remarks>
public sealed class PostedFileFormFileCodemod : ICodemod
{
    private const string Legacy = "HttpPostedFileBase";

    /// <summary>MVC 5 binds an upload to its subclass too, which a model can name as a property's type.</summary>
    private const string Wrapper = "HttpPostedFileWrapper";

    public string Name => "posted-file-form-file";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && (file.Content.Contains(Legacy, StringComparison.Ordinal) || file.Content.Contains(Wrapper, StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var root = CSharpSyntaxTree.ParseText(file.Content).GetRoot();
        if (root.DescendantNodes().OfType<BaseTypeSyntax>().Any(b => IsLegacy(b.Type))
            || root.DescendantNodes().OfType<GenericNameSyntax>().Any(g => g.Identifier.ValueText == "Mock" && g.TypeArgumentList.Arguments.Any(IsLegacy)))
        {
            return file;
        }

        var edits = new List<(TextSpan Span, string Text)>();
        // new HttpPostedFileWrapper(file) wraps System.Web's HttpPostedFile: IFormFile has no constructor, so it is left.
        foreach (var type in root.DescendantNodes().OfType<TypeSyntax>().Where(t => IsLegacy(t) && t.Parent is not ObjectCreationExpressionSyntax))
        {
            edits.Add((type.Span, "IFormFile"));
        }

        if (edits.Count == 0)
        {
            return file;
        }

        foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (access.Expression is not IdentifierNameSyntax receiver || (!IsPostedFile(receiver) && !IsPostedFileProperty(receiver)))
            {
                continue;
            }

            var property = !IsPostedFile(receiver);

            switch (access.Name.Identifier.ValueText)
            {
                case "ContentLength":
                    var length = $"(int){receiver}.Length";
                    // A cast binds tighter than any operator, so it needs parentheses only before a member access or index.
                    edits.Add((access.Span, access.Parent is MemberAccessExpressionSyntax or ElementAccessExpressionSyntax or ConditionalAccessExpressionSyntax
                        ? $"({length})"
                        : length));
                    break;
                case "InputStream" when access.Parent is not AssignmentExpressionSyntax { Left: var left } || left != access:
                    // A property's stream is read once in the whole class; a parameter's or local's, once in its member.
                    var member = property ? access.FirstAncestorOrSelf<TypeDeclarationSyntax>() : (SyntaxNode?)access.FirstAncestorOrSelf<MemberDeclarationSyntax>();
                    var reads = member?.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                        .Count(a => a.Name.Identifier.ValueText == "InputStream" && a.Expression is IdentifierNameSyntax r && r.Identifier.ValueText == receiver.Identifier.ValueText);
                    if (reads == 1)
                    {
                        edits.Add((access.Span, $"{receiver}.OpenReadStream()"));
                    }

                    break;
                case "SaveAs" when access.Parent is InvocationExpressionSyntax { ArgumentList.Arguments: [var path], Parent: ExpressionStatementSyntax statement }:
                    edits.Add((statement.Span, $"using (var stream = System.IO.File.Create({path})) {{ {receiver}.CopyTo(stream); }}"));
                    break;
            }
        }

        var content = file.Content;
        if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), ["Microsoft.AspNetCore.Http"]) is { } usings)
        {
            edits.Add(usings);
        }

        // An edit inside another's span (a ContentLength inside a SaveAs path) is dropped with it.
        edits = [.. edits.Where(e => !edits.Any(o => o != e && o.Span.Contains(e.Span) && o.Span != e.Span))];
        return file with { Content = ConstructorInjection.ApplyEdits(content, edits) };
    }

    /// <summary>The type <c>HttpPostedFileBase</c>, simple or as <c>System.Web.HttpPostedFileBase</c>.</summary>
    private static bool IsLegacy(SyntaxNode node) => node switch
    {
        // A simple name, unless it is the right part of a qualified one: then the qualified name is the type.
        IdentifierNameSyntax { Identifier.ValueText: Legacy or Wrapper } => node.Parent is not QualifiedNameSyntax,
        QualifiedNameSyntax { Right.Identifier.ValueText: Legacy or Wrapper } qualified
            => qualified.Left.ToString().Replace("global::", "", StringComparison.Ordinal) == "System.Web",
        _ => false,
    };

    /// <summary>
    /// A name for a property the enclosing class declares as an uploaded file, not shadowed by a parameter or local of the
    /// member: <c>PostedFile.InputStream</c> in a model.
    /// </summary>
    private static bool IsPostedFileProperty(IdentifierNameSyntax name) =>
        name.FirstAncestorOrSelf<TypeDeclarationSyntax>()?.Members.OfType<PropertyDeclarationSyntax>()
            .Any(p => p.Identifier.ValueText == name.Identifier.ValueText && IsLegacy(p.Type)) == true
        && name.FirstAncestorOrSelf<MemberDeclarationSyntax>()?.DescendantNodes().Any(n =>
            n is ParameterSyntax p && p.Identifier.ValueText == name.Identifier.ValueText
            || n is VariableDeclaratorSyntax v && v.Identifier.ValueText == name.Identifier.ValueText) == false;

    /// <summary>A name the enclosing member declares as an <c>HttpPostedFileBase</c> parameter, local or foreach variable.</summary>
    private static bool IsPostedFile(IdentifierNameSyntax name) =>
        name.FirstAncestorOrSelf<MemberDeclarationSyntax>()?.DescendantNodes().Any(n => n switch
        {
            ParameterSyntax p => p.Identifier.ValueText == name.Identifier.ValueText && p.Type is not null && IsLegacy(p.Type),
            VariableDeclarationSyntax v => IsLegacy(v.Type) && v.Variables.Any(d => d.Identifier.ValueText == name.Identifier.ValueText),
            ForEachStatementSyntax f => f.Identifier.ValueText == name.Identifier.ValueText && IsLegacy(f.Type),
            _ => false,
        }) == true;
}
