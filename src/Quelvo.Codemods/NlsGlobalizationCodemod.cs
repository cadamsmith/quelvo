using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>
/// Has a migrated app run with Windows' own culture data (NLS), as .NET Framework did, instead of ICU (ADR 0239):
/// <c>&lt;RuntimeHostConfigurationOption Include="System.Globalization.UseNls" Value="true" /&gt;</c>.
/// </summary>
/// <remarks>
/// <para>On Windows, .NET 5 and later take culture names, sorting and formats from ICU. A .NET Framework app got them
/// from NLS: <c>CultureInfo.DisplayName</c> reads "Arabic (U.A.E.)" there and "Arabic (United Arab Emirates)" on .NET 10,
/// the list of cultures differs, and so can string comparison and date formats. The switch restores NLS on Windows. Off
/// Windows there is no NLS and the runtime ignores it.</para>
/// <para>Applies to an SDK-style project that runs, on a <c>net5.0</c>-or-later <c>TargetFramework</c> (after
/// <c>tfm-bump</c>): the Web SDK, an <c>Exe</c> or <c>WinExe</c>, or a test project (a test framework package). A library
/// takes the setting of the app that runs it. Left: projects that already set <c>UseNls</c> or
/// <c>InvariantGlobalization</c>. The option goes in its own <c>ItemGroup</c> before the first one (or before
/// <c>&lt;/Project&gt;</c>).</para>
/// </remarks>
public sealed partial class NlsGlobalizationCodemod : ICodemod
{
    private const string Option = "System.Globalization.UseNls";

    public string Name => "nls-globalization";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        && SdkProject().IsMatch(file.Content)
        && ModernTargetFramework().IsMatch(file.Content)
        && (WebSdk().IsMatch(file.Content) || Executable().IsMatch(file.Content) || TestPackage().IsMatch(file.Content))
        && !file.Content.Contains(Option, StringComparison.OrdinalIgnoreCase)
        && !file.Content.Contains("InvariantGlobalization", StringComparison.OrdinalIgnoreCase);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var text = file.Content;
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var group = $"  <ItemGroup>{newline}"
                    + $"    <!-- Windows' own culture data (NLS), as .NET Framework used: culture names, sorting, formats (ADR 0239). -->{newline}"
                    + $"    <RuntimeHostConfigurationOption Include=\"{Option}\" Value=\"true\" />{newline}"
                    + $"  </ItemGroup>{newline}{newline}";
        var at = FirstItemGroup().Match(text) is { Success: true } first ? first.Index : text.LastIndexOf("</Project>", StringComparison.Ordinal);
        if (at < 0)
        {
            return file;
        }

        // Before </Project> with nothing else: the group sits on its own lines.
        var prefix = FirstItemGroup().IsMatch(text) || at == 0 || text[at - 1] == '\n' ? "" : newline;
        return file with { Content = text[..at] + prefix + group + text[at..] };
    }

    [GeneratedRegex(@"<Project\s+Sdk\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex SdkProject();

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk\.Web""", RegexOptions.IgnoreCase)]
    private static partial Regex WebSdk();

    [GeneratedRegex(@"<TargetFramework>\s*net([5-9]|\d\d)\.\d+(-windows[\d.]*)?\s*</TargetFramework>", RegexOptions.IgnoreCase)]
    private static partial Regex ModernTargetFramework();

    [GeneratedRegex(@"<OutputType>\s*(Exe|WinExe)\s*</OutputType>", RegexOptions.IgnoreCase)]
    private static partial Regex Executable();

    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""(Microsoft\.NET\.Test\.Sdk|xunit[^""]*|NUnit[^""]*|MSTest[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex TestPackage();

    [GeneratedRegex(@"^[ \t]*<ItemGroup\b", RegexOptions.Multiline)]
    private static partial Regex FirstItemGroup();
}
