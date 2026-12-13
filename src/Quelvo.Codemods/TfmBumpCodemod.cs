using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// Bumps a single <c>&lt;TargetFramework&gt;</c> in an SDK-style project to the target TFM.
/// Leaves netstandard and multi-targeted projects alone, and edits text in place so formatting survives.
/// </summary>
/// <remarks>
/// A <c>&lt;TargetFrameworks&gt;</c> list whose every entry is .NET Framework (<c>net472</c>, <c>net462;net48</c>) is not
/// multi-targeting anything that survives: it becomes the target TFM, and conditions on the highest old entry
/// (<c>'$(TargetFramework)' == 'net472'</c>) are rewritten to it, so the settings that build used still apply (ADR 0166).
/// A list with any other entry (<c>netstandard2.0;net472</c>) is left.
/// </remarks>
public sealed partial class TfmBumpCodemod(string targetFramework = "net10.0") : ICodemod
{
    public string Name => "tfm-bump";

    public bool CanApply(CodemodFile file)
    {
        if (!file.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
            && !file.Path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            return XDocument.Parse(file.Content).Root?.Attribute("Sdk") is not null;
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var updated = TargetFrameworkElement().Replace(file.Content, match =>
        {
            var current = match.Groups["tfm"].Value.Trim();
            return ShouldBump(current)
                ? $"{match.Groups["open"].Value}{targetFramework}{match.Groups["close"].Value}"
                : match.Value;
        });

        updated = BumpFrameworkList(updated);
        return updated == file.Content ? file : file with { Content = updated };
    }

    /// <summary>A <c>TargetFrameworks</c> list of .NET Framework entries only, as the target TFM, with its conditions.</summary>
    private string BumpFrameworkList(string content)
    {
        var match = TargetFrameworksElement().Match(content);
        if (!match.Success)
        {
            return content;
        }

        var entries = match.Groups["tfms"].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (entries.Length == 0 || !entries.All(e => FrameworkTfm().IsMatch(e)))
        {
            return content;
        }

        var highest = entries.OrderBy(FrameworkVersion).Last();
        content = content[..match.Groups["tfms"].Index] + targetFramework + content[(match.Groups["tfms"].Index + match.Groups["tfms"].Length)..];
        return Regex.Replace(content, $@"(?<open>'\$\(TargetFramework\)'\s*==\s*')(?<tfm>{Regex.Escape(highest)})(?=')",
            m => m.Groups["open"].Value + targetFramework, RegexOptions.IgnoreCase);
    }

    /// <summary><c>net472</c> as 4.7.2, <c>net48</c> as 4.8, <c>net35</c> as 3.5, for ordering.</summary>
    private static Version FrameworkVersion(string tfm)
    {
        var digits = tfm[3..];
        return new Version(string.Join('.', digits.Select(d => d.ToString())) + (digits.Length == 1 ? ".0" : ""));
    }

    private bool ShouldBump(string tfm) =>
        !string.Equals(tfm, targetFramework, StringComparison.OrdinalIgnoreCase)
        && !tfm.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase)
        && BumpableTfm().IsMatch(tfm);

    [GeneratedRegex(@"<TargetFrameworks>(?<tfms>[^<]*)</TargetFrameworks>")]
    private static partial Regex TargetFrameworksElement();

    // .NET Framework only: net20, net35, net40, net45, net462, net472, net48, net481.
    [GeneratedRegex(@"^net\d{2,3}$", RegexOptions.IgnoreCase)]
    private static partial Regex FrameworkTfm();

    [GeneratedRegex(@"(?<open><TargetFramework>)(?<tfm>[^<]*)(?<close></TargetFramework>)")]
    private static partial Regex TargetFrameworkElement();

    // net48, net472, netcoreapp3.1, net6.0, net8.0-windows ...
    [GeneratedRegex(@"^(net\d{2,3}|netcoreapp\d\.\d|net\d+\.\d)(-[\w.]+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex BumpableTfm();
}
