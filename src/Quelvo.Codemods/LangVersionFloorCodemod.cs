using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// Raises a <c>&lt;LangVersion&gt;</c> pinned below C# 12 to 12, in an SDK-style project (ADR 0206). Other codemods write
/// C# 12 (collection expressions, primary constructors, top-level statements, patterns, ranges); a project that pins
/// 7.3, as Visual Studio wrote for .NET Framework, cannot compile them.
/// </summary>
/// <remarks>
/// <c>latest</c>, <c>latestMajor</c>, <c>default</c>, <c>preview</c>, a property (<c>$(...)</c>) and anything at 12 or
/// above are left. The pin is raised, not removed: without one, .NET 10 compiles C# 14, where <c>field</c> is a keyword
/// inside property accessors and changes what existing code means.
/// </remarks>
public sealed partial class LangVersionFloorCodemod : ICodemod
{
    /// <summary>The lowest C# version the codemods' own output needs.</summary>
    public const int Floor = 12;

    public string Name => "lang-version-floor";

    public bool CanApply(CodemodFile file)
    {
        if (!file.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || !file.Content.Contains("<LangVersion>", StringComparison.Ordinal))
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

        var updated = LangVersionElement().Replace(file.Content, match => IsBelowFloor(match.Groups["version"].Value.Trim())
            ? $"{match.Groups["open"].Value}{Floor}.0{match.Groups["close"].Value}"
            : match.Value);
        return updated == file.Content ? file : file with { Content = updated };
    }

    /// <summary><c>7.3</c>, <c>5</c>, <c>ISO-2</c>: a numbered version below the floor.</summary>
    internal static bool IsBelowFloor(string version)
    {
        if (version.StartsWith("ISO-", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var major = version.Split('.')[0];
        return int.TryParse(major, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number < Floor;
    }

    [GeneratedRegex(@"(?<open><LangVersion(?:\s[^>]*)?>)(?<version>[^<]*)(?<close></LangVersion>)")]
    private static partial Regex LangVersionElement();
}
