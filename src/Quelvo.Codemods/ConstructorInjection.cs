using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>The field a rewritten member reads through, and the edits that give the class that field.</summary>
internal sealed record InjectionPlan(string Field, List<(TextSpan Span, string Text)> Edits);

/// <summary>
/// Gives a class a constructor-injected service, syntax only (ADR 0042, reused by ADR 0046): a
/// <c>private readonly</c> field and a constructor parameter, or a new public constructor. Shared by the codemods that
/// replace a static API with an injected one.
/// </summary>
/// <remarks>
/// A class is left alone (no plan) when a constructor parameter would not reach it cleanly: static, abstract or
/// partial; a primary constructor; more than one instance constructor, or a non-public or expression-bodied one;
/// derived from <c>HttpApplication</c> or a Web Forms page, user control or master page (they are rewritten, not
/// injected); a test class (its framework builds it and has nothing to pass); or the class already uses the
/// parameter name or its underscore form anywhere, so the new name cannot be shadowed. An existing field of the
/// service type is reused. The field follows the class's naming: <c>_name</c> if an instance field starts with an
/// underscore or there are none, otherwise <c>name</c>, assigned with <c>this.</c>.
/// </remarks>
internal static partial class ConstructorInjection
{
    private static readonly HashSet<string> SkippedBaseTypes = new(StringComparer.Ordinal) { "HttpApplication", "Page", "UserControl", "MasterPage" };

    /// <summary>Test framework attributes: a test class is built by its framework, which has no service to pass.</summary>
    private static readonly HashSet<string> TestAttributes = new(StringComparer.Ordinal)
    {
        "Fact", "Theory", "TestClass", "TestMethod", "DataTestMethod", "TestFixture", "Test", "TestCase", "TestCaseSource",
    };

    /// <summary>
    /// The class whose instance field code at <paramref name="node"/> can use, or null when it runs where no instance
    /// field is in reach: a static member, a static lambda or local function, an initializer, a constructor
    /// initializer, an attribute.
    /// </summary>
    public static ClassDeclarationSyntax? InstanceClass(SyntaxNode node)
    {
        foreach (var ancestor in node.Ancestors())
        {
            switch (ancestor)
            {
                case ConstructorInitializerSyntax or AttributeSyntax or FieldDeclarationSyntax or EnumMemberDeclarationSyntax:
                    return null;

                case EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax }:
                    return null;

                case LocalFunctionStatementSyntax local when local.Modifiers.Any(SyntaxKind.StaticKeyword):
                    return null;

                case AnonymousFunctionExpressionSyntax lambda when lambda.Modifiers.Any(SyntaxKind.StaticKeyword):
                    return null;

                case ClassDeclarationSyntax type:
                    return type;

                case BaseTypeDeclarationSyntax:
                    return null; // struct, record, interface, enum

                case MemberDeclarationSyntax member when member.Modifiers.Any(SyntaxKind.StaticKeyword)
                                                         || member is OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax:
                    return null;
            }
        }

        return null;
    }

    /// <summary>
    /// A class whose base type is an attribute (<c>Attribute</c>, <c>ActionFilterAttribute</c>, an app's <c>XAttribute</c>):
    /// the runtime builds it from the attribute's arguments, so a constructor parameter breaks every use (ADR 0183).
    /// </summary>
    /// <summary>
    /// The classes the project's code creates with <c>new X(...)</c>. A constructor parameter added to one of them breaks
    /// that call, so <c>configuration-injection</c> leaves them and <c>configuration-static-accessor</c> takes their reads.
    /// Text only: a <c>new X(</c> in a comment counts too, which only sends a class to the holder.
    /// </summary>
    public static HashSet<string> ConstructedWithNew(ProjectSnapshot project) =>
        [.. project.Files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => NewCall().Matches(f.Value).Select(m => m.Groups["name"].Value))];

    /// <summary>The innermost class <paramref name="node"/> runs in, when its name is in <paramref name="constructed"/>.</summary>
    public static bool InConstructedClass(SyntaxNode node, IReadOnlySet<string> constructed) =>
        constructed.Count > 0 && node.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault() is { } type
        && constructed.Contains(type.Identifier.ValueText);

    [System.Text.RegularExpressions.GeneratedRegex(@"\bnew\s+(?:[A-Za-z_][A-Za-z0-9_]*\.)*(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(")]
    private static partial System.Text.RegularExpressions.Regex NewCall();

    public static bool IsAttributeClass(ClassDeclarationSyntax type) =>
        type.BaseList?.Types.FirstOrDefault() is { } first && SimpleName(first.Type).EndsWith("Attribute", StringComparison.Ordinal);

    /// <summary>The field to read through and the edits that give the class one, or null to leave the class alone.</summary>
    public static InjectionPlan? Plan(ClassDeclarationSyntax type, string content, string newline, string serviceType, string parameterName)
    {
        var underscoreName = "_" + parameterName;
        var modifiers = type.Modifiers;
        if (modifiers.Any(SyntaxKind.StaticKeyword) || modifiers.Any(SyntaxKind.AbstractKeyword) || modifiers.Any(SyntaxKind.PartialKeyword)
            || type.ParameterList is not null
            || type.BaseList?.Types.FirstOrDefault() is { } first && SkippedBaseTypes.Contains(SimpleName(first.Type))
            || IsAttributeClass(type)
            || IsTestClass(type))
        {
            return null;
        }

        var fields = type.Members.OfType<FieldDeclarationSyntax>()
            .Where(f => !f.Modifiers.Any(SyntaxKind.StaticKeyword) && !f.Modifiers.Any(SyntaxKind.ConstKeyword))
            .ToList();

        // Reuse a field of the service type the class already has.
        if (fields.FirstOrDefault(f => SimpleName(f.Declaration.Type) == serviceType && f.Declaration.Variables.Count == 1) is { } existing)
        {
            return new InjectionPlan(existing.Declaration.Variables[0].Identifier.ValueText, []);
        }

        var constructors = type.Members.OfType<ConstructorDeclarationSyntax>().Where(c => !c.Modifiers.Any(SyntaxKind.StaticKeyword)).ToList();
        if (constructors.Count > 1
            || constructors is [var only] && (!only.Modifiers.Any(SyntaxKind.PublicKeyword) || only.Body is null)
            || type.DescendantTokens().Any(t => t.IsKind(SyntaxKind.IdentifierToken) && (t.ValueText == parameterName || t.ValueText == underscoreName)))
        {
            return null;
        }

        var names = fields.SelectMany(f => f.Declaration.Variables).Select(v => v.Identifier.ValueText).ToList();
        var underscore = names.Count == 0 || names.Any(n => n.StartsWith('_'));
        var field = underscore ? underscoreName : parameterName;
        var assignment = underscore ? $"{field} = {parameterName};" : $"this.{field} = {parameterName};";
        var parameter = $"{serviceType} {parameterName}";

        var anchor = fields.Count > 0 ? (SyntaxNode)fields[^1] : type.Members[0];
        var indent = Indent(content, anchor);
        var unit = indent.Contains('\t', StringComparison.Ordinal) ? "\t" : "    ";
        var edits = new List<(TextSpan Span, string Text)>();

        var block = new StringBuilder($"{indent}private readonly {serviceType} {field};{newline}");
        if (constructors.Count == 0)
        {
            block.Append(newline)
                .Append($"{indent}public {type.Identifier.ValueText}({parameter}){newline}")
                .Append($"{indent}{{{newline}")
                .Append($"{indent}{unit}{assignment}{newline}")
                .Append($"{indent}}}{newline}");
        }
        else
        {
            edits.AddRange(ConstructorEdits(constructors[0], content, newline, unit, parameter, assignment));
        }

        if (fields.Count > 0)
        {
            edits.Add((new TextSpan(EndOfLine(content, fields[^1].Span.End), 0), block.ToString()));
        }
        else
        {
            edits.Add((new TextSpan(type.Members[0].FullSpan.Start, 0), block + newline));
        }

        return new InjectionPlan(field, edits);
    }

    /// <summary>
    /// The edit that adds <c>using X;</c> for each of <paramref name="namespaces"/> the file lacks, in order, after the
    /// last top-level using (or before the first member when there are none), or null when nothing is missing.
    /// </summary>
    public static (TextSpan Span, string Text)? AddUsings(SyntaxNode root, string content, string newline, params string[] namespaces)
    {
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
            .ToList();
        var missing = namespaces.Where(ns => !usings.Any(u => u.Name?.ToString() == ns)).ToList();
        if (missing.Count == 0)
        {
            return null;
        }

        if (usings.Count > 0)
        {
            var last = usings.Where(u => u.Parent == usings[0].Parent).Last();
            var indent = Indent(content, last);
            return (new TextSpan(last.Span.End, 0), string.Concat(missing.Select(ns => $"{newline}{indent}using {ns};")));
        }

        return root.ChildNodes().FirstOrDefault(n => n is MemberDeclarationSyntax) is { } member
            ? (new TextSpan(member.FullSpan.Start, 0), string.Concat(missing.Select(ns => $"using {ns};{newline}")) + newline)
            : null;
    }

    /// <summary>Applies non-overlapping edits, last first, so earlier spans stay valid.</summary>
    public static string ApplyEdits(string content, IEnumerable<(TextSpan Span, string Text)> edits)
    {
        var builder = new StringBuilder(content);
        foreach (var (span, text) in edits.OrderByDescending(e => e.Span.Start).ThenByDescending(e => e.Span.Length))
        {
            builder.Remove(span.Start, span.Length).Insert(span.Start, text);
        }

        return builder.ToString();
    }

    public static string NewlineOf(string content) => content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    public static string SimpleName(SyntaxNode type) => type switch
    {
        QualifiedNameSyntax qualified => SimpleName(qualified.Right),
        AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
        GenericNameSyntax generic => generic.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };

    /// <summary>The whitespace before the node on its line, or "" when something else comes first.</summary>
    public static string Indent(string content, SyntaxNode node)
    {
        var lineStart = node.SpanStart == 0 ? 0 : content.LastIndexOf('\n', node.SpanStart - 1) + 1;
        var before = content[lineStart..node.SpanStart];
        return string.IsNullOrWhiteSpace(before) ? before : "";
    }

    /// <summary>The class, or one of its own members, carries a test framework attribute.</summary>
    private static bool IsTestClass(ClassDeclarationSyntax type) =>
        type.AttributeLists.Concat(type.Members.Where(m => m is not BaseTypeDeclarationSyntax).SelectMany(m => m.AttributeLists))
            .SelectMany(list => list.Attributes)
            .Any(attribute => TestAttributes.Contains(AttributeName(attribute)));

    private static string AttributeName(AttributeSyntax attribute)
    {
        var name = SimpleName(attribute.Name);
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }

    private static IEnumerable<(TextSpan, string)> ConstructorEdits(
        ConstructorDeclarationSyntax constructor, string content, string newline, string unit, string parameter, string assignment)
    {
        var parameters = constructor.ParameterList.Parameters;
        if (parameters.Count == 0)
        {
            yield return (new TextSpan(constructor.ParameterList.CloseParenToken.SpanStart, 0), parameter);
        }
        else if (OnOwnLine(content, parameters[^1]))
        {
            yield return (new TextSpan(parameters[^1].Span.End, 0), $",{newline}{Indent(content, parameters[^1])}{parameter}");
        }
        else
        {
            yield return (new TextSpan(parameters[^1].Span.End, 0), $", {parameter}");
        }

        var body = constructor.Body!;
        var indent = Indent(content, constructor);
        if (body.Statements.Count > 0)
        {
            var firstStatement = body.Statements[0];
            yield return (new TextSpan(firstStatement.FullSpan.Start, 0),
                $"{Indent(content, firstStatement)}{assignment}{newline}");
        }
        else if (SameLine(content, body.OpenBraceToken.SpanStart, body.CloseBraceToken.SpanStart))
        {
            yield return (body.Span, $"{{{newline}{indent}{unit}{assignment}{newline}{indent}}}");
        }
        else
        {
            yield return (new TextSpan(body.OpenBraceToken.Span.End, 0), $"{newline}{indent}{unit}{assignment}");
        }
    }

    private static bool OnOwnLine(string content, SyntaxNode node) =>
        Indent(content, node).Length > 0 || node.SpanStart == 0 || content[node.SpanStart - 1] == '\n';

    private static bool SameLine(string content, int a, int b) => content.IndexOf('\n', a, b - a) < 0;

    /// <summary>The position just after the line break that ends the line <paramref name="position"/> is on.</summary>
    private static int EndOfLine(string content, int position)
    {
        var next = content.IndexOf('\n', position);
        return next < 0 ? content.Length : next + 1;
    }
}
