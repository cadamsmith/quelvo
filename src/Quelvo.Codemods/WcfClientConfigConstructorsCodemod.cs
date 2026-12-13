using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Removes the constructors of a WCF client proxy (a class deriving from <c>ClientBase&lt;T&gt;</c>) that read the
/// endpoint from <c>&lt;system.serviceModel&gt;</c> in a config file (ADR 0174). .NET 10's WCF client has no config
/// files: <c>ClientBase&lt;T&gt;</c> has no constructor taking an endpoint configuration name (CS1503), and its
/// parameterless one compiles but throws <c>PlatformNotSupportedException</c> ("Configuration files are not
/// supported") when the proxy is created.
/// </summary>
/// <remarks>
/// <para>Removed, with their own comments: a parameterless constructor with an empty body and no initializer (what
/// "Add Service Reference" generates), and a constructor whose first parameter is a <c>string</c> passed on as
/// <c>base(...)</c>'s first argument (the endpoint configuration name). The constructor taking a <c>Binding</c> and an
/// <c>EndpointAddress</c> stays, and so do the proxy's operations.</para>
/// <para>A call site that used a removed constructor no longer compiles. That is on purpose: it would have failed at
/// run time. It needs a binding and an address in code, which the recipe and ADR 0174 describe.</para>
/// </remarks>
public sealed class WcfClientConfigConstructorsCodemod : ICodemod
{
    public string Name => "wcf-client-config-constructors";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("ClientBase", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var spans = root.DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Where(IsClientProxy)
            .SelectMany(c => c.Members.OfType<ConstructorDeclarationSyntax>())
            .Where(ReadsConfig)
            .Select(c => WholeLines(content, c))
            .ToList();

        if (spans.Count == 0)
        {
            return file;
        }

        var builder = new StringBuilder(content);
        foreach (var span in spans.OrderByDescending(s => s.Start))
        {
            builder.Remove(span.Start, span.Length);
        }

        return file with { Content = builder.ToString() };
    }

    private static bool IsClientProxy(ClassDeclarationSyntax c) =>
        c.BaseList?.Types.FirstOrDefault()?.Type is { } type
        && Regex.Replace(type.ToString(), @"\s+", "") is var name
        && Regex.IsMatch(name, @"^(global::)?(System\.ServiceModel\.)?ClientBase<");

    private static bool ReadsConfig(ConstructorDeclarationSyntax ctor)
    {
        if (ctor.Modifiers.Any(SyntaxKind.StaticKeyword))
        {
            return false;
        }

        var parameters = ctor.ParameterList.Parameters;
        if (parameters.Count == 0)
        {
            return ctor.Initializer is null && ctor.Body is { Statements.Count: 0 } && ctor.ExpressionBody is null;
        }

        return parameters[0].Type?.ToString() is "string" or "System.String" or "global::System.String"
               && ctor.Initializer is { ThisOrBaseKeyword.RawKind: (int)SyntaxKind.BaseKeyword } initializer
               && initializer.ArgumentList.Arguments.FirstOrDefault()?.Expression is IdentifierNameSyntax first
               && first.Identifier.ValueText == parameters[0].Identifier.ValueText;
    }

    /// <summary>
    /// The constructor from the start of the line its own comments (or the constructor) start on, through its last
    /// line's break, plus one blank line after it, so the members around it keep their spacing. A directive before it
    /// stays (ADR 0163).
    /// </summary>
    private static TextSpan WholeLines(string content, ConstructorDeclarationSyntax ctor)
    {
        var first = MemberTrivia.CommentStart(ctor);
        var start = content.LastIndexOf('\n', Math.Max(first - 1, 0)) + 1;
        // A doc comment's trivia starts after its "///".
        if (content[start..first].Trim() is not ("" or "///"))
        {
            start = first;
        }

        var end = NextLine(content, ctor.Span.End);
        // One blank (whitespace-only) line after it goes too.
        var after = NextLine(content, end);
        if (after > end && string.IsNullOrWhiteSpace(content[end..after]))
        {
            end = after;
        }

        return TextSpan.FromBounds(start, end);
    }

    private static int NextLine(string content, int from)
    {
        var newline = content.IndexOf('\n', from);
        return newline < 0 ? content.Length : newline + 1;
    }
}
