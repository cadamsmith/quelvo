using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>Adds a <c>&lt;PackageReference&gt;</c> to an SDK-style project file as text, keeping its formatting.</summary>
internal static partial class ProjectFilePackages
{
    /// <summary>
    /// The project text with the package after the last <c>PackageReference</c> line, or in a new <c>ItemGroup</c> before
    /// <c>&lt;/Project&gt;</c>, opening a self-closing <c>&lt;Project /&gt;</c> for it. Unchanged when it already has one.
    /// </summary>
    public static string WithPackage(string text, string id, string version)
    {
        if (Regex.IsMatch(text, $@"<PackageReference\s+(?:Include|Update)\s*=\s*""{Regex.Escape(id)}""", RegexOptions.IgnoreCase))
        {
            return text;
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var reference = $"<PackageReference Include=\"{id}\" Version=\"{version}\" />";
        var references = PackageReferenceLine().Matches(text);
        if (references.Count > 0)
        {
            var last = references[^1];
            return text[..(last.Index + last.Length)] + newline + last.Groups["indent"].Value + reference + text[(last.Index + last.Length)..];
        }

        var group = $"  <ItemGroup>{newline}    {reference}{newline}  </ItemGroup>{newline}";
        var close = text.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (close >= 0)
        {
            return text[..close] + group + newline + text[close..];
        }

        var selfClosing = SelfClosingProject().Match(text);
        return selfClosing.Success
            ? text[..selfClosing.Index] + selfClosing.Groups["open"].Value + ">" + newline + newline + group + newline + "</Project>"
              + text[(selfClosing.Index + selfClosing.Length)..]
            : text;
    }

    [GeneratedRegex(@"^(?<indent>[ \t]*)<PackageReference\b[^\n]*?/>[ \t]*(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex PackageReferenceLine();

    [GeneratedRegex(@"(?<open><Project\b[^>]*?)\s*/>")]
    private static partial Regex SelfClosingProject();
}
