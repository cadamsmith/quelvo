using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// One line of the package map. <see cref="From"/> ids (any match, case-insensitive) become <see cref="To"/>:
/// <list type="bullet">
/// <item><b>Drop</b>: <see cref="To"/> is null. ASP.NET Core or the runtime provides it, or it only served the old pipeline.</item>
/// <item><b>Replace</b>: <see cref="To"/> is another id. <see cref="Companions"/> are dropped with it, because the new
/// package brings its own (an explicit old version would be a downgrade).</item>
/// <item><b>Upgrade</b>: <see cref="To"/> is the same id. The version is raised to <see cref="Version"/>, never lowered; with
/// no <see cref="Version"/> it is kept, and only <see cref="Adds"/> apply (ADR 0192).</item>
/// </list>
/// <see cref="Adds"/> are added beside the result when missing. Every version here is one a hand migration ran.
/// </summary>
public sealed record PackageMapping(
    IReadOnlyList<string> From,
    string? To = null,
    string? Version = null,
    IReadOnlyList<string>? Companions = null,
    IReadOnlyList<(string Id, string Version)>? Adds = null);

/// <summary>
/// Rewrites <c>&lt;PackageReference&gt;</c> items in a <c>.csproj</c> (SDK-style or old-style) with the package map from
/// the eShop MVC and Web Forms hand migrations (MVC log entry 3, Web Forms log entry 2, #26 rank 3).
/// </summary>
/// <remarks>
/// <para>
/// Edits text in place: a dropped item is removed with its line, a replaced or upgraded one keeps its position and its
/// style (<c>Version</c> attribute or child element), and an added one goes right after the item that triggered it, in
/// the same style. Packages not in the map are left alone, including ones eShop dropped only because it did not use
/// them (<c>Microsoft.AspNet.WebApi.Client</c>): they run on .NET 10. <c>Newtonsoft.Json</c> is kept but raised to
/// 13.0.3 (ADR 0102).
/// </para>
/// <para>
/// Does not read <c>packages.config</c>; converting it to <c>&lt;PackageReference&gt;</c> items is the SDK-style
/// conversion's job. A version that is not a plain number (a property, a range, or none under central package
/// management) is left as it is.
/// </para>
/// </remarks>
public sealed partial class PackageMapCodemod(IReadOnlyList<PackageMapping>? map = null) : ICodemod
{
    /// <summary>The DragonBundles release <c>global-asax-program</c>'s bundle registrations are written for (ADR 0077).</summary>
    /// <summary>ElmahCoreEx 3.0.0: net10.0, Apache-2.0, no deprecation or known vulnerability on nuget.org (checked 2026-12-10).</summary>
    internal const string ElmahCoreExVersion = "3.0.0";

    internal const string DragonBundlesVersion = "0.9.0";

    public static IReadOnlyList<PackageMapping> DefaultMap { get; } =
    [
        // Kept with a newer version. EF 6.5 needs the SQL Server provider package to use Microsoft.Data.SqlClient, and
        // that provider pulls System.Security.Cryptography.Pkcs 9.0.11 (NU1903, high severity) unless it is pinned:
        // both hand migrations had to (MVC log entry 4, Web Forms log entry 3).
        new(["EntityFramework"], "EntityFramework", "6.5.2",
            Adds: [("Microsoft.EntityFramework.SqlServer", "6.5.2"), ("System.Security.Cryptography.Pkcs", "10.0.16")]),
        new(["log4net"], "log4net", "3.6.0"),
        // Below 13.0.1 it has a high-severity advisory (NU1903, GHSA-5crp-9r3c-p9vr), and a ported package built on
        // 13.0.3 (ADRs 0093, 0102) makes a lower direct reference a downgrade error (NU1605).
        new(["Newtonsoft.Json"], "Newtonsoft.Json", "13.0.3"),
        // NUnit 2 has no adapter for dotnet test: its tests build and never run. Raised to the last 3.x, which keeps the
        // classic asserts (Assert.AreEqual) that NUnit 4 moved to ClassicAssert, with the test SDK and the adapter that
        // let dotnet test find them. The static-context app's 22 tests pass on .NET 10 with these versions (ADR 0148).
        new(["NUnit"], "NUnit", "3.14.0", Adds: [("Microsoft.NET.Test.Sdk", "17.14.1"), ("NUnit3TestAdapter", "5.0.0")]),
        // MSTest likewise: without the test SDK dotnet test runs nothing on .NET 10 (Bonobo Git Server). Raised to the last
        // 3.x, which still has [ExpectedException]; MSTest 4 removed it.
        new(["MSTest.TestFramework"], "MSTest.TestFramework", "3.11.1", Adds: [("Microsoft.NET.Test.Sdk", "17.14.1")]),
        new(["MSTest.TestAdapter"], "MSTest.TestAdapter", "3.11.1"),
        // System.Data.SQLite 1.0.x ships SQLite.Interop natives for Windows, Linux x64 and Intel Macs only. 2.0 runs on
        // e_sqlite3, which SQLitePCLRaw ships for every platform; System.Data.SQLite and its EF6 provider 2.0.3 with
        // e_sqlite3 3.53.3 ran ADO.NET and EF6 queries on .NET 10 on Apple Silicon (ADR 0237). Core became the main
        // package; Linq has no 2.0 and pins Core 1.0.x.
        new(["System.Data.SQLite", "System.Data.SQLite.Core"], "System.Data.SQLite", "2.0.3", Adds: [("SQLitePCLRaw.lib.e_sqlite3", "3.53.3")]),
        new(["System.Data.SQLite.EF6"], "System.Data.SQLite.EF6", "2.0.3"),
        new(["System.Data.SQLite.Linq"]),

        // Replaced.
        new(["Autofac.Mvc5", "Autofac.WebApi2", "Autofac.Web"], "Autofac.Extensions.DependencyInjection", "11.0.2",
            Companions: ["Autofac"]),
        new(["Microsoft.ApplicationInsights.Web"], "Microsoft.ApplicationInsights.AspNetCore", "2.23.0",
            Companions:
            [
                "Microsoft.ApplicationInsights", "Microsoft.ApplicationInsights.Agent.Intercept",
                "Microsoft.ApplicationInsights.DependencyCollector", "Microsoft.ApplicationInsights.PerfCounterCollector",
                "Microsoft.ApplicationInsights.WindowsServer", "Microsoft.ApplicationInsights.WindowsServer.TelemetryChannel",
                // The .NET Framework SDK needed 4.5; the ASP.NET Core one pulls 6.0 or later, so an explicit 4.5 is a
                // downgrade error (NU1605), found by running this map and the SDK-style conversion on eShop.
                "System.Diagnostics.PerformanceCounter",
            ]),
        // ELMAH as ElmahCoreEx, the maintained ElmahCore fork (owner's choice, ADR 0186); global-asax-program sets it up.
        // PDFsharp 1.x is a .NET Framework-only package (NU1701, ADR 0185) that pulls System.Drawing.Common 4.7.0, which has a
        // critical advisory (GHSA-rxg9-xrhp-64gj). Kept at its version, as the owner chose, with the patched library pinned;
        // System.Drawing.Common 6 and later runs on Windows only, where PDFsharp 1.x did anyway (ADR 0192).
        .. new[] { "PDFsharp", "PDFsharp-MigraDoc", "PDFsharp-MigraDoc-GDI", "PDFsharp-gdi", "PDFsharp-wpf" }
            .Select(id => new PackageMapping([id], id, Adds: [("System.Drawing.Common", "10.0.16")])),
        // ElmahCoreEx 3.0.0 pulls Microsoft.Data.SqlClient 7.1.0 and with it System.Security.Cryptography.Pkcs 9.0.18, which has
        // high-severity advisories (NU1903): pinned as for EF6 (ADR 0191).
        new(["elmah.corelibrary", "elmah", "Elmah.Mvc"], "ElmahCoreEx", ElmahCoreExVersion, Adds: [("System.Security.Cryptography.Pkcs", "10.0.16")]),

        // Bundles keep their URLs; global-asax-program registers them (ADR 0077).
        new(["Microsoft.AspNet.Web.Optimization", "Microsoft.AspNet.Web.Optimization.WebForms"], "DragonBundles", DragonBundlesVersion),

        // Dropped: ASP.NET Core provides it, or it only served the System.Web pipeline or the old compiler.
        new([
            "Microsoft.AspNet.Mvc", "Microsoft.AspNet.Razor", "Microsoft.AspNet.WebPages",
            "Microsoft.AspNet.WebApi", "Microsoft.AspNet.WebApi.Core", "Microsoft.AspNet.WebApi.WebHost",
            "Microsoft.AspNet.TelemetryCorrelation", "Microsoft.AspNet.SessionState.SessionStateModule",
            "Microsoft.AspNet.FriendlyUrls", "Microsoft.AspNet.FriendlyUrls.Core",
            "Microsoft.AspNet.ScriptManager.MSAjax", "Microsoft.AspNet.ScriptManager.WebForms",
            "AspNet.ScriptManager.bootstrap", "AspNet.ScriptManager.jQuery",
            "Microsoft.CodeDom.Providers.DotNetCompilerPlatform", "Microsoft.Net.Compilers",
            "Microsoft.Web.Infrastructure", "WebGrease", "Antlr",
        ]),

        // Dropped: MVC 5-era add-ons built on System.Web.Mvc, Web Pages or Web Optimization, with no ASP.NET Core build.
        // Restored on .NET 10, they bring MVC 5's assemblies back, and every use becomes CS7069 in a compiled reference
        // that no source codemod can fix; dropped, their uses fail in source where they are (ADR 0204). UcdArch.Mvc is
        // not here: it is an app's own toolkit, to port like ADR 0102's packages.
        new([
            "Microsoft.AspNet.Mvc.Futures", "Mvc4Futures", "Mvc3Futures",
            "MvcContrib", "MvcContrib.Mvc5", "MvcContrib.Mvc3-ci", "MvcContrib.Mvc3.FluentHtml-ci", "MvcContrib.Mvc3.TestHelper-ci",
            "MvcContrib.FluentHtml", "MvcContrib.TestHelper",
            "Unity.Mvc", "Unity.Mvc5", "Unity.Mvc4", "Unity.Mvc3", "FluentValidation.Mvc5", "FluentValidation.Mvc4", "FluentValidation.Mvc3",
            "DataAnnotationsExtensions.MVC3", "MvcCheckBoxList", "SpecsFor.Mvc",
            "Microsoft.AspNet.WebHelpers", "Microsoft.AspNet.WebPages.Data", "Microsoft.AspNet.WebPages.WebData",
            "BundleTransformer.Core", "BundleTransformer.SassAndScss", "BundleTransformer.Autoprefixer", "BundleTransformer.JsMin",
            "BundleTransformer.NUglify", "BundleTransformer.MicrosoftAjax", "BundleTransformer.Yui", "BundleTransformer.CleanCss",
            "BundleTransformer.Less", "BundleTransformer.UglifyJs", "BundleTransformer.TypeScript", "BundleTransformer.Csso",
            // ASP.NET Dynamic Data's providers: Dynamic Data is not migrated (ADR 0224).
            "Microsoft.AspNet.DynamicData.EFProvider", "DynamicData.EFCodeFirstProvider", "NuGet.StrongName.DynamicData.EFCodeFirstProvider",
        ]),

        // Dropped: .NET Framework polyfills for what is in the .NET 10 runtime itself.
        new([
            "System.Buffers", "System.Memory", "System.Numerics.Vectors", "System.Runtime.CompilerServices.Unsafe",
            "System.Threading.Tasks.Extensions", "System.Threading.Channels", "System.Diagnostics.DiagnosticSource",
            "System.IO.Compression", "System.IO.Compression.ZipFile", "System.Net.Http",
            // .NET Framework 4.0's HttpClient and async/await back-ports (ADR 0186).
            "Microsoft.Net.Http", "Microsoft.Bcl", "Microsoft.Bcl.Build", "Microsoft.Bcl.Async",
        ]),

        // Dropped: content-only client libraries. Their files are already in the project; NuGet does not copy content
        // from <PackageReference> anyway.
        new([
            "bootstrap", "jQuery", "jQuery.Validation", "Microsoft.jQuery.Unobtrusive.Validation",
            "Modernizr", "popper.js", "Respond",
        ]),
    ];

    private readonly IReadOnlyList<PackageMapping> _map = map ?? DefaultMap;

    public string Name => "package-map";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("<PackageReference", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var items = PackageReferenceElement().Matches(content)
            .Select(m => Item.TryParse(m, content))
            .OfType<Item>()
            .ToList();

        var present = new HashSet<string>(items.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
        var edits = new List<(int Start, int Length, string Text)>();

        foreach (var item in items)
        {
            var mapping = _map.FirstOrDefault(m => m.From.Contains(item.Id, StringComparer.OrdinalIgnoreCase)) ?? SatelliteOfDropped(item.Id);
            // A companion goes only when its group is being replaced in this file, not merely when the target is present.
            var companionOf = mapping is null
                ? _map.FirstOrDefault(m => m.Companions?.Contains(item.Id, StringComparer.OrdinalIgnoreCase) == true
                                           && items.Any(i => m.From.Contains(i.Id, StringComparer.OrdinalIgnoreCase)))
                : null;

            if (companionOf is not null || mapping is { To: null })
            {
                edits.Add(RemoveLine(content, item));
                continue;
            }

            if (mapping is null)
            {
                continue;
            }

            var isUpgrade = string.Equals(mapping.To, item.Id, StringComparison.OrdinalIgnoreCase);
            if (!isUpgrade && present.Contains(mapping.To!))
            {
                // The replacement is already there (or another item of this group became it): this one goes.
                edits.Add(RemoveLine(content, item));
                continue;
            }

            var text = item.Text;
            if (!isUpgrade)
            {
                text = item.WithId(mapping.To!).WithVersion(mapping.Version!).Text;
                present.Add(mapping.To!);
            }
            else if (mapping.Version is { } raised && IsLower(item.Version, raised))
            {
                text = item.WithVersion(raised).Text;
            }

            foreach (var (id, version) in mapping.Adds ?? [])
            {
                if (present.Add(id))
                {
                    text += item.Newline + item.Indent + item.WithId(id).WithVersion(version).WithoutOtherChildren().Text;
                }
            }

            if (text != item.Text)
            {
                edits.Add((item.Start, item.Text.Length, text));
            }
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var builder = new StringBuilder(content);
        foreach (var (start, length, text) in edits.OrderByDescending(e => e.Start))
        {
            builder.Remove(start, length).Insert(start, text);
        }

        return file with { Content = builder.ToString() };
    }

    /// <summary>The item and its whole line (indentation and line break) when nothing else is on that line.</summary>
    private static (int, int, string) RemoveLine(string content, Item item)
    {
        var start = item.Start;
        var end = item.Start + item.Text.Length;
        var lineStart = start - item.Indent.Length;
        var lineEnd = end;
        while (lineEnd < content.Length && content[lineEnd] is ' ' or '\t')
        {
            lineEnd++;
        }

        if (content.AsSpan(lineStart, start - lineStart).IsWhiteSpace()
            && (lineEnd == content.Length || content[lineEnd] is '\r' or '\n'))
        {
            if (lineEnd < content.Length && content[lineEnd] == '\r')
            {
                lineEnd++;
            }

            if (lineEnd < content.Length && content[lineEnd] == '\n')
            {
                lineEnd++;
            }

            return (lineStart, lineEnd - lineStart, "");
        }

        return (start, end - start, "");
    }

    /// <summary>
    /// A localized resource package of a dropped one, such as <c>Microsoft.AspNet.Razor.de</c> or
    /// <c>Microsoft.AspNet.Mvc.zh-Hans</c>: it depends on its parent, so keeping it would restore the parent (ADR 0204).
    /// </summary>
    private PackageMapping? SatelliteOfDropped(string id) =>
        SatelliteId().Match(id) is { Success: true } satellite
        && _map.FirstOrDefault(m => m.From.Contains(satellite.Groups["parent"].Value, StringComparer.OrdinalIgnoreCase)) is { To: null } parent
            ? parent
            : null;

    [GeneratedRegex(@"^(?<parent>.+)\.[a-z]{2}(?:-[A-Za-z]{2,4})?$")]
    private static partial Regex SatelliteId();

    /// <summary>True when <paramref name="current"/> is a plain version lower than <paramref name="target"/>.</summary>
    private static bool IsLower(string current, string target) =>
        System.Version.TryParse(current, out var have)
        && System.Version.TryParse(target, out var want)
        && have < want;

    /// <summary>One <c>&lt;PackageReference&gt;</c> element as text, with what is needed to edit it in place.</summary>
    private sealed partial record Item(int Start, string Text, string Id, string Version, string Indent, string Newline)
    {
        public static Item? TryParse(Match match, string content)
        {
            XElement element;
            try
            {
                element = XElement.Parse(match.Value);
            }
            catch (XmlException)
            {
                return null;
            }

            if (element.Attribute("Include")?.Value is not { Length: > 0 } id)
            {
                return null;
            }

            var version = element.Attribute("Version")?.Value
                          ?? element.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value.Trim()
                          ?? "";
            var lineStart = content.LastIndexOf('\n', Math.Max(match.Index - 1, 0)) + 1;
            var before = content[lineStart..match.Index];
            var indent = string.IsNullOrWhiteSpace(before) ? before : "";
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            return new Item(match.Index, match.Value, id, version, indent, newline);
        }

        public Item WithId(string id) =>
            this with { Id = id, Text = IncludeAttribute().Replace(Text, m => $"{m.Groups["open"].Value}{id}{m.Groups["close"].Value}", 1) };

        public Item WithVersion(string version)
        {
            if (VersionAttribute().IsMatch(Text))
            {
                return this with { Version = version, Text = VersionAttribute().Replace(Text, m => $"{m.Groups["open"].Value}{version}{m.Groups["close"].Value}", 1) };
            }

            if (VersionElement().IsMatch(Text))
            {
                return this with { Version = version, Text = VersionElement().Replace(Text, m => $"{m.Groups["open"].Value}{version}{m.Groups["close"].Value}", 1) };
            }

            // No version anywhere (central package management): add none, so the central file stays the source.
            return this;
        }

        /// <summary>Keeps only <c>Version</c> among child elements, for a new item cloned from this one.</summary>
        public Item WithoutOtherChildren()
        {
            var open = Text.IndexOf('>', StringComparison.Ordinal);
            var close = Text.LastIndexOf('<');
            if (Text[open - 1] == '/' || close <= open)
            {
                return this; // Self-closing: no children.
            }

            var inner = OtherChildElement().Replace(Text[(open + 1)..close], "");
            return this with { Text = Text[..(open + 1)] + inner + Text[close..] };
        }

        [GeneratedRegex(@"(?<open>\bInclude\s*=\s*"")[^""]*(?<close>"")")]
        private static partial Regex IncludeAttribute();

        [GeneratedRegex(@"(?<open>\bVersion\s*=\s*"")[^""]*(?<close>"")")]
        private static partial Regex VersionAttribute();

        [GeneratedRegex(@"(?<open><Version>\s*)[^<]*?(?<close>\s*</Version>)")]
        private static partial Regex VersionElement();

        // A child element other than <Version>, with the whitespace before it.
        [GeneratedRegex(@"\s*<(?!Version\b|/)(?<name>[\w.]+)[^>]*?(/>|>[^<]*</\k<name>>)")]
        private static partial Regex OtherChildElement();
    }

    [GeneratedRegex(@"<PackageReference\b(?:[^>""]|""[^""]*"")*?(?:/>|>.*?</PackageReference\s*>)", RegexOptions.Singleline)]
    private static partial Regex PackageReferenceElement();
}
