using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Replaces <c>JavaScriptSerializer.Deserialize&lt;T&gt;</c> (<c>System.Web.Script.Serialization</c>, gone on .NET 10)
/// with Newtonsoft.Json's <c>JsonConvert.DeserializeObject&lt;T&gt;</c> (ADR 0093).
/// </summary>
/// <remarks>
/// <para>Newtonsoft.Json, not System.Text.Json: into an <c>object</c> slot (a <c>Dictionary&lt;string, object&gt;</c>
/// value) both old and new give a <c>bool</c>, <c>string</c> or number, where System.Text.Json gives a
/// <c>JsonElement</c>, so a test like <c>value is bool</c> would quietly turn false. Both match property names
/// ignoring case.</para>
/// <list type="bullet">
/// <item><c>new JavaScriptSerializer().Deserialize&lt;T&gt;(x)</c> → <c>JsonConvert.DeserializeObject&lt;T&gt;(x)</c>.</item>
/// <item><c>Serialize(x)</c> → <c>JsonConvert.SerializeObject(x, settings)</c> with <c>MicrosoftDateFormat</c>,
/// <c>DateTimeZoneHandling.Utc</c> and <c>EscapeHtml</c>, and a note naming what still differs (ADR 0121).</item>
/// <item>A local <c>var s = new JavaScriptSerializer();</c> used only for <c>s.Deserialize&lt;T&gt;(x)</c> and <c>s.Serialize(x)</c> calls: the
/// declaration goes and each call is rewritten.</item>
/// <item>The file gets <c>using Newtonsoft.Json;</c>, loses <c>using System.Web.Script.Serialization;</c> when nothing
/// else in it names that namespace's types, and the project gets a <c>PackageReference</c> to Newtonsoft.Json unless it
/// has one.</item>
/// </list>
/// <para>Left, with a note: a file that tests an <c>object</c> slot for a type only JavaScriptSerializer produces
/// there (<c>int</c>, <c>decimal</c>, <c>ArrayList</c>, <c>object[]</c>, <c>Dictionary&lt;string, object&gt;</c>):
/// Newtonsoft.Json gives <c>long</c>, <c>double</c>, <c>JArray</c> and <c>JObject</c> instead; its <c>Serialize</c> calls
/// are then left too, with a note. Left silently: a serializer with settings
/// (initializer, constructor argument, any other member used), a field, and <c>DeserializeObject</c>.</para>
/// <para>Runs on SDK-style projects (after <c>sdk-style-conversion</c>).</para>
/// </remarks>
public sealed partial class JavaScriptSerializerCodemod : IProjectCodemod
{
    /// <summary>The Newtonsoft.Json release the corpus apps already use (static-context's packages.config).</summary>
    internal const string NewtonsoftVersion = "13.0.3";

    private const string Serializer = "JavaScriptSerializer";
    private const string OldNamespace = "System.Web.Script.Serialization";
    private const string NewNamespace = "Newtonsoft.Json";

    /// <summary>The types of <c>System.Web.Script.Serialization</c> code may name.</summary>
    private static readonly HashSet<string> OldNamespaceTypes = new(StringComparer.Ordinal)
    {
        Serializer, "ScriptIgnore", "ScriptIgnoreAttribute", "JavaScriptConverter", "JavaScriptTypeResolver", "SimpleTypeResolver",
    };

    /// <summary>Types an <c>object</c> slot holds only from JavaScriptSerializer.</summary>
    private static readonly HashSet<string> SlotTypes = new(StringComparer.Ordinal)
    {
        "int", "Int32", "decimal", "Decimal", "ArrayList", "object[]", "Object[]",
        "Dictionary<string, object>", "IDictionary<string, object>", "Dictionary<string,object>", "IDictionary<string,object>",
    };

    public string Name => "javascriptserializer-to-newtonsoft";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains(Serializer, StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && f.Value.Contains(Serializer, StringComparison.Ordinal))
                     .OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var creations = root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Where(IsSerializerCreation).ToList();
            if (creations.Count == 0)
            {
                continue;
            }

            var serializes = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(i => CalledOn(i) is not null && MethodName(i) == "Serialize").ToList();
            void SerializeNotes(IReadOnlyList<(TextSpan Span, string Text)> applied)
            {
                foreach (var serialize in serializes)
                {
                    notes.Add(applied.Any(e => e.Span == serialize.Span)
                        ? $"{path}: line {Line(serialize)}: `{serialize}` is now JsonConvert.SerializeObject with JavaScriptSerializer's \"\\/Date(ms)\\/\" "
                          + "dates and HTML escaping (ADR 0121). It still differs in three ways: a DateTime of unspecified kind (EF6's) is no "
                          + "longer converted from the server's time zone to UTC; a \" in a string is written as \\u0022, not \\\"; and a whole "
                          + "decimal or double is written as 12.0, not 12. Check the page or client that reads it if any of those can occur."
                        : $"{path}: line {Line(serialize)}: `{serialize}` is left: JavaScriptSerializer writes dates as \"\\/Date(ms)\\/\" "
                          + "and escapes < > & ' in strings. Use JsonConvert.SerializeObject with settings that match what the reader "
                          + "expects (DateFormatHandling.MicrosoftDateFormat, StringEscapeHandling.EscapeHtml), or change the reader too.");
                }
            }

            var edits = new List<(TextSpan Span, string Text)>();
            foreach (var creation in creations)
            {
                if (Deserialization(creation) is { } edit)
                {
                    edits.AddRange(edit);
                }
            }

            if (edits.Count == 0)
            {
                SerializeNotes([]);
                continue;
            }

            if (TestedSlotType(root) is { } tested)
            {
                SerializeNotes([]);
                notes.Add($"{path}: JavaScriptSerializer is left: the file tests a value for {tested}, which JavaScriptSerializer gives "
                          + "in an object slot and Newtonsoft.Json does not (it gives long, double, JArray, JObject). Change the test "
                          + "with the swap.");
                continue;
            }

            var newline = ConstructorInjection.NewlineOf(content);
            var stillNamed = StillNamesOldNamespace(root, edits);
            if (!stillNamed && root.DescendantNodes().OfType<UsingDirectiveSyntax>().FirstOrDefault(u => u.Name?.ToString() == OldNamespace) is { } old)
            {
                if (root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Name?.ToString() == NewNamespace))
                {
                    edits.Add((WholeLine(content, old), ""));
                }
                else
                {
                    edits.Add((old.Span, $"using {NewNamespace};"));
                }
            }
            else if (ConstructorInjection.AddUsings(root, content, newline, NewNamespace) is { } usings)
            {
                edits.Add(usings);
            }

            SerializeNotes(edits);
            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        if (files.Count > 0 && !NewtonsoftReference().IsMatch(project.ProjectText))
        {
            files[project.ProjectFile] = ProjectFilePackages.WithPackage(project.ProjectText, NewNamespace, NewtonsoftVersion);
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary>The edits for one <c>new JavaScriptSerializer()</c>, or null when it is not used only to deserialize.</summary>
    private static List<(TextSpan Span, string Text)>? Deserialization(ObjectCreationExpressionSyntax creation)
    {
        // new JavaScriptSerializer().Deserialize<T>(x)
        if (creation.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax invocation } access && access.Expression == creation)
        {
            return Rewrite(invocation) is { } edit ? [edit] : null;
        }

        // var s = new JavaScriptSerializer(); ... s.Deserialize<T>(x) ...
        if (creation.Parent is EqualsValueClauseSyntax
            {
                Parent: VariableDeclaratorSyntax declarator,
            } && declarator.Parent is VariableDeclarationSyntax { Variables.Count: 1, Parent: LocalDeclarationStatementSyntax statement }
            && statement.Parent is BlockSyntax block)
        {
            var name = declarator.Identifier.ValueText;
            var references = block.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.ValueText == name).ToList();
            var edits = new List<(TextSpan Span, string Text)>();
            foreach (var reference in references)
            {
                if (reference.Parent is not MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } member || member.Expression != reference
                    || Rewrite(call) is not { } edit)
                {
                    return null;
                }

                edits.Add(edit);
            }

            if (edits.Count == 0)
            {
                return null;
            }

            var text = statement.SyntaxTree.GetText();
            var line = text.Lines.GetLineFromPosition(statement.SpanStart);
            var onItsOwnLine = string.IsNullOrWhiteSpace(text.ToString(TextSpan.FromBounds(line.Start, statement.SpanStart)))
                               && string.IsNullOrWhiteSpace(text.ToString(TextSpan.FromBounds(statement.Span.End, line.End)));
            edits.Add(onItsOwnLine ? (line.SpanIncludingLineBreak, "") : (statement.Span, ""));
            return edits;
        }

        return null;
    }

    /// <summary><c>x.Deserialize&lt;T&gt;(json)</c> with one positional argument → <c>JsonConvert.DeserializeObject&lt;T&gt;(json)</c>.</summary>
    private static (TextSpan Span, string Text)? Rewrite(InvocationExpressionSyntax call) => call switch
    {
        {
            Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "Deserialize", TypeArgumentList.Arguments.Count: 1 } generic } access,
            ArgumentList.Arguments: [{ NameColon: null, RefKindKeyword.RawKind: 0 }],
        } => (TextSpan.FromBounds(access.SpanStart, access.Span.End), $"JsonConvert.DeserializeObject{generic.TypeArgumentList}"),

        // x.Serialize(value) → JsonConvert.SerializeObject(value, settings for JavaScriptSerializer's dates and escaping) (ADR 0121).
        {
            Expression: MemberAccessExpressionSyntax { Name: IdentifierNameSyntax { Identifier.ValueText: "Serialize" } },
            ArgumentList.Arguments: [{ NameColon: null, RefKindKeyword.RawKind: 0 } value],
        } => (call.Span, $"JsonConvert.SerializeObject({value}, {SerializeSettings})"),
        _ => null,
    };

    /// <summary>The settings that write dates and escape strings as JavaScriptSerializer did (ADR 0121).</summary>
    private const string SerializeSettings = "new JsonSerializerSettings { DateFormatHandling = DateFormatHandling.MicrosoftDateFormat, "
                                             + "DateTimeZoneHandling = DateTimeZoneHandling.Utc, StringEscapeHandling = StringEscapeHandling.EscapeHtml }";

    private static bool IsSerializerCreation(ObjectCreationExpressionSyntax creation) =>
        SimpleName(creation.Type) == Serializer && creation.ArgumentList is null or { Arguments.Count: 0 } && creation.Initializer is null;

    /// <summary>The receiver of <c>x.Method(...)</c> when it is a serializer: a <c>new JavaScriptSerializer()</c> or a local holding one.</summary>
    private static ExpressionSyntax? CalledOn(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax { Expression: var receiver }
        && (receiver is ObjectCreationExpressionSyntax creation && SimpleName(creation.Type) == Serializer
            || receiver is IdentifierNameSyntax name && HoldsSerializer(name))
            ? receiver
            : null;

    private static bool HoldsSerializer(IdentifierNameSyntax name) =>
        name.FirstAncestorOrSelf<BlockSyntax>()?.DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .Any(v => v.Identifier.ValueText == name.Identifier.ValueText
                      && v.Initializer?.Value is ObjectCreationExpressionSyntax creation && SimpleName(creation.Type) == Serializer) == true;

    private static string? MethodName(InvocationExpressionSyntax call) =>
        call.Expression is MemberAccessExpressionSyntax { Name: var name } ? name.Identifier.ValueText : null;

    /// <summary>A type JavaScriptSerializer puts in an <c>object</c> slot that Newtonsoft.Json does not, tested with is, as or a cast.</summary>
    private static string? TestedSlotType(SyntaxNode root)
    {
        foreach (var node in root.DescendantNodes())
        {
            var type = node switch
            {
                BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression or (int)SyntaxKind.AsExpression, Right: TypeSyntax t } => t,
                IsPatternExpressionSyntax { Pattern: DeclarationPatternSyntax { Type: var t } } => t,
                IsPatternExpressionSyntax { Pattern: TypePatternSyntax { Type: var t } } => t,
                IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax { Expression: TypeSyntax t } } => t,
                CastExpressionSyntax cast => cast.Type,
                _ => null,
            };
            if (type is not null && SlotTypes.Contains(type.ToString().Replace("System.", "", StringComparison.Ordinal).Replace("Collections.Generic.", "", StringComparison.Ordinal).Replace("Collections.", "", StringComparison.Ordinal)))
            {
                return type.ToString();
            }
        }

        return null;
    }

    /// <summary>Whether code outside the edited spans still names a type of <c>System.Web.Script.Serialization</c>.</summary>
    private static bool StillNamesOldNamespace(SyntaxNode root, List<(TextSpan Span, string Text)> edits) =>
        root.DescendantNodes().OfType<SimpleNameSyntax>()
            .Where(n => OldNamespaceTypes.Contains(n.Identifier.ValueText) && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null)
            .Any(n => !edits.Any(e => e.Span.Contains(n.Span)));

    private static string SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };

    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var start = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = content.IndexOf('\n', node.Span.End);
        return TextSpan.FromBounds(start, end < 0 ? content.Length : end + 1);
    }

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<(?:PackageReference|Reference)\s+(?:Include|Update)\s*=\s*""Newtonsoft\.Json[""\s,]", RegexOptions.IgnoreCase)]
    private static partial Regex NewtonsoftReference();
}
