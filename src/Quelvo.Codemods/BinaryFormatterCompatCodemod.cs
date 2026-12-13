using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Keeps a project's <c>BinaryFormatter</c> working on .NET 9 and later, as ADR 0014 decided: the payload stays the
/// same, through Microsoft's compat package (ADR 0078).
/// </summary>
/// <remarks>
/// <para>Applies to SDK-style projects on <c>net9.0</c> or later (after <c>tfm-bump</c>).</para>
/// <list type="bullet">
/// <item>A project whose own C# code names <c>BinaryFormatter</c> gets <c>SYSLIB0011</c> in its unconditioned
/// <c>&lt;NoWarn&gt;</c> and a <c>&lt;PackageReference&gt;</c> to <c>System.Runtime.Serialization.Formatters</c>. Only
/// that project: the package flows to the projects that reference it.</item>
/// <item>An app (the Web SDK, or <c>OutputType</c> <c>Exe</c>/<c>WinExe</c>) that names it, or references a project in
/// the tree that does, gets <c>EnableUnsafeBinaryFormatterSerialization=true</c>. Without it the package throws
/// <c>NotSupportedException</c> at run time. Direct references only.</item>
/// <item>Code that deserializes is left alone with a note: whether anything calls it can only be seen across the whole
/// solution, and if it reads data from outside, the owner decides (ADR 0014).</item>
/// </list>
/// </remarks>
public sealed partial class BinaryFormatterCompatCodemod : IProjectCodemod
{
    /// <summary>The compat package release ADR 0014 checked at run time on eShop MVC.</summary>
    internal const string FormattersVersion = "10.0.16";

    private const string Package = "System.Runtime.Serialization.Formatters";
    private const string Warning = "SYSLIB0011";
    private const string Switch = "EnableUnsafeBinaryFormatterSerialization";

    public string Name => "binary-formatter-compat";

    public bool CanApply(ProjectSnapshot project) =>
        IsModernSdkProject(project.ProjectText)
        && (UsesBinaryFormatter(project) || (IsApp(project.ProjectText) && project.References.Any(UsesBinaryFormatter)));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var text = project.ProjectText;
        var notes = new List<string>();
        var uses = UsesBinaryFormatter(project);
        if (uses)
        {
            text = EnsureNoWarn(text);
            text = EnsurePackage(text);
            notes.Add($"{Package} {FormattersVersion} keeps BinaryFormatter's payload unchanged; Microsoft calls the package "
                + "legacy and ships only fixes needed to keep it working. Say so in the report: changing the format, with "
                + "the payload's consumers, is the way off it (ADR 0014, binaryformatter-payloads recipe). Keep the "
                + "assembly name, version and type names of what is serialized: they are in the payload.");
            notes.AddRange(Deserializations(project).Select(d =>
                $"{d.Path}: line {d.Line} deserializes with BinaryFormatter, which can run code chosen by whoever wrote "
                + "the payload. Remove it if nothing calls it; if it reads data that can come from outside the app, the "
                + "owner decides (ADR 0014)."));
        }

        if (IsApp(project.ProjectText))
        {
            switch (PropertyValue(text, Switch))
            {
                case null:
                    text = AddProperty(text, Switch, "true");
                    break;
                case var value when !string.Equals(value.Trim(), "true", StringComparison.OrdinalIgnoreCase):
                    notes.Add($"{project.ProjectFile} sets {Switch} to \"{value}\", which left as it is makes BinaryFormatter "
                        + "throw NotSupportedException at run time. Set it to true to keep the payload (ADR 0014).");
                    break;
            }
        }
        else if (uses)
        {
            notes.Add($"Set <{Switch}>true</{Switch}> in every app that runs this code, including test projects; "
                + "without it BinaryFormatter throws NotSupportedException at run time. Apps in the tree that reference "
                + "this project directly get it from this codemod.");
        }

        if (string.Equals(text, project.ProjectText, StringComparison.Ordinal))
        {
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        return new ProjectChanges(new Dictionary<string, string?> { [project.ProjectFile] = text }, notes);
    }

    /// <summary>An SDK-style project with one <c>TargetFramework</c> of <c>net9.0</c> or later, where BinaryFormatter is gone.</summary>
    private static bool IsModernSdkProject(string projectText)
    {
        XElement? root;
        try
        {
            root = XDocument.Parse(projectText).Root;
        }
        catch (XmlException)
        {
            return false;
        }

        if (root?.Attribute("Sdk") is null)
        {
            return false;
        }

        var tfm = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "TargetFramework")?.Value.Trim();
        return tfm is not null && ModernTfm().Match(tfm) is { Success: true } match && int.Parse(match.Groups["major"].Value) >= 9;
    }

    private static bool IsApp(string projectText)
    {
        var root = XDocument.Parse(projectText).Root!;
        if (string.Equals(root.Attribute("Sdk")?.Value.Trim(), "Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return root.Descendants().Where(e => e.Name.LocalName == "OutputType")
            .Any(e => e.Value.Trim() is var type
                      && (type.Equals("Exe", StringComparison.OrdinalIgnoreCase) || type.Equals("WinExe", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool UsesBinaryFormatter(ProjectSnapshot project) =>
        SourceFiles(project).Any(f => Mentions(f.Root));

    private static IEnumerable<(string Path, SyntaxNode Root)> SourceFiles(ProjectSnapshot project) =>
        project.Files
            .Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                        && f.Value.Contains("BinaryFormatter", StringComparison.Ordinal))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (f.Key, CSharpSyntaxTree.ParseText(f.Value).GetRoot()));

    /// <summary>The identifier in code: comments, strings and <c>using</c> directives of its namespace do not count.</summary>
    private static bool Mentions(SyntaxNode root) =>
        root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n => n.Identifier.ValueText == "BinaryFormatter");

    /// <summary><c>x.Deserialize(...)</c> or <c>x.UnsafeDeserialize(...)</c> in a file that names <c>BinaryFormatter</c>.</summary>
    private static IEnumerable<(string Path, int Line)> Deserializations(ProjectSnapshot project) =>
        from file in SourceFiles(project)
        where Mentions(file.Root)
        from call in file.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
        where call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Deserialize" or "UnsafeDeserialize" }
        select (file.Path, call.GetLocation().GetLineSpan().StartLinePosition.Line + 1);

    /// <summary>
    /// Adds the warning to the unconditioned <c>NoWarn</c> (writing one if there is none), and to every other
    /// <c>NoWarn</c> that replaces the list instead of extending <c>$(NoWarn)</c>, since in its configuration that one wins.
    /// </summary>
    private static string EnsureNoWarn(string text)
    {
        var main = MainPropertyGroup(text);
        var elements = NoWarnElement().Matches(text);
        var hasMain = main is not null && elements.Any(e => e.Index >= main.Index && e.Index < main.Index + main.Length);
        foreach (var element in elements.Reverse())
        {
            var value = element.Groups["value"];
            var inMain = main is not null && element.Index >= main.Index && element.Index < main.Index + main.Length;
            if (Lists(value.Value, Warning) || (!inMain && value.Value.Contains("$(NoWarn)", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var joined = value.Value.TrimEnd().TrimEnd(';') is { Length: > 0 } existing ? existing + ";" + Warning : "$(NoWarn);" + Warning;
            text = text[..value.Index] + joined + text[(value.Index + value.Length)..];
        }

        return hasMain ? text : AddProperty(text, "NoWarn", "$(NoWarn);" + Warning);
    }

    private static bool Lists(string noWarn, string id) =>
        noWarn.Split([';', ','], StringSplitOptions.TrimEntries).Contains(id, StringComparer.OrdinalIgnoreCase);

    private static string EnsurePackage(string text)
    {
        if (PackageReferenceTo().IsMatch(text))
        {
            return text;
        }

        var newline = Newline(text);
        var references = PackageReferenceLine().Matches(text);
        if (references.Count > 0)
        {
            var last = references[^1];
            var line = $"{last.Groups["indent"].Value}<PackageReference Include=\"{Package}\" Version=\"{FormattersVersion}\" />";
            return text[..(last.Index + last.Length)] + newline + line + text[(last.Index + last.Length)..];
        }

        var close = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        var group = $"  <ItemGroup>{newline}    <PackageReference Include=\"{Package}\" Version=\"{FormattersVersion}\" />{newline}  </ItemGroup>{newline}{newline}";
        return text[..close] + group + text[close..];
    }

    /// <summary>The text of a property in an unconditioned <c>PropertyGroup</c>, or null.</summary>
    private static string? PropertyValue(string text, string name)
    {
        var root = XDocument.Parse(text).Root!;
        return root.Elements().Where(e => e.Name.LocalName == "PropertyGroup" && e.Attribute("Condition") is null)
            .SelectMany(g => g.Elements())
            .LastOrDefault(e => e.Name.LocalName == name && e.Attribute("Condition") is null)?.Value;
    }

    /// <summary>Adds a property as the last child of the first unconditioned <c>PropertyGroup</c>, with its indentation.</summary>
    private static string AddProperty(string text, string name, string value)
    {
        var newline = Newline(text);
        if (MainPropertyGroup(text) is { } group)
        {
            var body = group.Groups["body"];
            var indent = ChildIndent().Match(body.Value) is { Success: true } child ? child.Groups["indent"].Value : "    ";
            var end = body.Index + body.Value.TrimEnd().Length;
            return text[..end] + newline + indent + $"<{name}>{value}</{name}>" + text[end..];
        }

        var open = ProjectOpen().Match(text);
        var insert = $"{newline}{newline}  <PropertyGroup>{newline}    <{name}>{value}</{name}>{newline}  </PropertyGroup>";
        return text[..(open.Index + open.Length)] + insert + text[(open.Index + open.Length)..];
    }

    private static Match? MainPropertyGroup(string text) =>
        PropertyGroupElement().Matches(text).FirstOrDefault(m => !m.Groups["attributes"].Value.Contains("Condition", StringComparison.Ordinal));

    private static string Newline(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    [GeneratedRegex(@"^net(?<major>\d+)\.\d+(-[\w.]+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ModernTfm();

    [GeneratedRegex(@"<PropertyGroup(?<attributes>\s[^>]*)?>(?<body>.*?)</PropertyGroup>", RegexOptions.Singleline)]
    private static partial Regex PropertyGroupElement();

    [GeneratedRegex(@"<NoWarn>(?<value>[^<]*)</NoWarn>")]
    private static partial Regex NoWarnElement();

    [GeneratedRegex(@"^(?<indent>[ \t]+)<", RegexOptions.Multiline)]
    private static partial Regex ChildIndent();

    [GeneratedRegex(@"<Project\b[^>]*>")]
    private static partial Regex ProjectOpen();

    [GeneratedRegex(@"^(?<indent>[ \t]*)<PackageReference\b[^\n]*?/>[ \t]*(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex PackageReferenceLine();

    [GeneratedRegex(@"<PackageReference\s+(?:Include|Update)\s*=\s*""System\.Runtime\.Serialization\.Formatters""", RegexOptions.IgnoreCase)]
    private static partial Regex PackageReferenceTo();
}
