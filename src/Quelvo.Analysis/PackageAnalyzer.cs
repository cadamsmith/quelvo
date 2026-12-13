using System.Xml.Linq;
using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>
/// A known package (or family of packages) and what it means for the migration.
/// <see cref="VersionPrefix"/> narrows the match. A rule yields one finding per project, however many of its packages match.
/// </summary>
public sealed record PackageRule(
    string RuleId, IReadOnlyList<string> PackageIds, string? VersionPrefix, Severity Severity, string Title, string Message)
{
    public PackageRule(string ruleId, string packageId, string? versionPrefix, Severity severity, string title, string message)
        : this(ruleId, [packageId], versionPrefix, severity, title, message)
    {
    }
}

/// <summary>
/// Reads <c>packages.config</c> next to each project and flags known blockers. When the project file already has
/// <c>&lt;PackageReference&gt;</c> items, those are what the build restores: <c>packages.config</c> is then only compared
/// against them (QV1009), not added to the inventory.
/// </summary>
public sealed class PackageAnalyzer(IReadOnlyList<PackageRule>? rules = null) : IAnalyzer
{
    /// <summary>Small hard-coded table for now; grows from real engagements (see docs/migration-knowledge.md).</summary>
    public static IReadOnlyList<PackageRule> DefaultRules { get; } =
    [
        new("QV1001", "Microsoft.AspNet.Mvc", null, Severity.Medium,
            "MVC 5 → ASP.NET Core MVC", "Controllers, filters, Razor helpers and routing need porting."),
        new("QV1002", "Unity.Mvc5", null, Severity.High,
            "No modern version; use built-in DI", "Unity.Mvc5 has no ASP.NET Core version. Move registrations to Microsoft.Extensions.DependencyInjection."),
        new("QV1003", "Microsoft.AspNet.Web.Optimization", null, Severity.Low,
            "Replace bundling", "System.Web.Optimization is gone. Replace @Scripts.Render/@Styles.Render with a build-time bundler or plain tags."),
        new("QV1004", "EntityFramework", "6.", Severity.Medium,
            "Runs on .NET 10; EF Core later", "EF6 runs on modern .NET. Keep it for the migration and move to EF Core as a separate project."),
        // The meta-package and the packages apps reference directly (MixedRestore, NuGet Gallery: Core and WebHost only).
        new("QV1005", ["Microsoft.AspNet.WebApi", "Microsoft.AspNet.WebApi.Core", "Microsoft.AspNet.WebApi.WebHost", "Microsoft.AspNet.WebApi.Owin"], null, Severity.Medium,
            "Web API 2 → ASP.NET Core controllers", "Watch JSON casing (PascalCase → camelCase), date and decimal formats."),
        new("QV1006", "Microsoft.AspNet.SignalR", null, Severity.Medium,
            "SignalR 2 → ASP.NET Core SignalR", "Needs the new server API and a new JavaScript client."),
        new("QV1007", ["elmah", "elmah.corelibrary", "Elmah.Mvc"], null, Severity.Medium,
            "ELMAH error logging → replace", "ELMAH is built on HttpModules and web.config sections. Replace it with ASP.NET Core logging and exception handling, or a community port."),
        new("QV1008", "DotNetCasClient", null, Severity.Medium,
            "CAS client module → ASP.NET Core authentication handler", "The CAS HttpModule and its config section do not exist on ASP.NET Core. Move sign-on to an authentication handler; existing auth cookies will not carry over."),
        // QV1010 and QV1011 came from the wide-tier check on NuGet Gallery (#51).
        new("QV1010", ["Owin", "Microsoft.Owin", "Microsoft.Owin.Host.SystemWeb"], null, Severity.Medium,
            "OWIN pipeline → ASP.NET Core middleware", "The OWIN startup class (IAppBuilder, [assembly: OwinStartup]) and its middleware (Microsoft.Owin.Security.*, Autofac.Owin, Web API on OWIN) have no ASP.NET Core equivalent package. Move each piece to ASP.NET Core middleware or authentication handlers in Program.cs, keeping the registration order; OWIN cookie auth tickets will not carry over."),
        new("QV1011", ["Microsoft.AspNet.WebApi.OData", "Microsoft.AspNet.OData"], null, Severity.High,
            "Web API OData → ASP.NET Core OData (different routing)", "ASP.NET Core OData (Microsoft.AspNetCore.OData) is a different package with its own routing, EDM model setup and query options. Feeds have to be rewritten, and their URLs, metadata documents and paging links compared by replay, not assumed."),
        // QV1012 and QV1013 (ADR 0137): only the web integration packages, which target .NET Framework only.
        // The containers' core packages (Ninject, Autofac) run on modern .NET and are not flagged.
        new("QV1012", ["Ninject.MVC5", "Ninject.MVC3", "Ninject.Web", "Ninject.Web.Common.WebHost", "Ninject.Web.WebApi", "Ninject.Web.WebApi.WebHost"], null, Severity.Medium,
            "Ninject web integration → built-in DI", "Ninject's MVC, Web API and WebHost integration packages target .NET Framework only, and Ninject has no ASP.NET Core integration of its own. Move the registrations to Microsoft.Extensions.DependencyInjection with their lifetimes (per-request becomes Scoped), and replace the NinjectWebCommon bootstrapper with Program.cs."),
        new("QV1013", ["Autofac.Mvc5", "Autofac.WebApi2", "Autofac.Mvc5.Owin", "Autofac.WebApi2.Owin", "Autofac.Owin", "Autofac.Web"], null, Severity.Low,
            "Autofac web integration → Autofac.Extensions.DependencyInjection", "Autofac's MVC 5, Web API 2, OWIN and Web Forms integration packages target .NET Framework only; Autofac itself runs on modern .NET. Keep the container and its modules through Autofac.Extensions.DependencyInjection. InstancePerRequest() throws on ASP.NET Core and becomes InstancePerLifetimeScope(); controllers are created by ASP.NET Core, not by RegisterControllers()."),
    ];

    private readonly IReadOnlyList<PackageRule> _rules = rules ?? DefaultRules;

    public string Name => "packages";

    public void Analyze(AnalysisContext context)
    {
        for (var i = 0; i < context.Projects.Count; i++)
        {
            var project = context.Projects[i];
            var configPath = Path.Combine(
                Path.GetDirectoryName(context.Absolute(project.Path))!, "packages.config");

            if (File.Exists(configPath))
            {
                var fromConfig = ReadPackagesConfig(configPath);
                if (project.Packages.Count == 0)
                {
                    project = project with { Packages = fromConfig };
                    context.Projects[i] = project;
                }
                else
                {
                    // The project file restores its <PackageReference> items; a packages.config beside them is
                    // left over from a conversion. Keep the project file's list and report where they disagree.
                    ReportDisagreements(context, project, fromConfig);
                }
            }

            foreach (var rule in _rules)
            {
                var package = project.Packages.FirstOrDefault(p => Matches(rule, p));
                if (package is not null)
                {
                    context.Findings.Add(new Finding(
                        rule.RuleId, rule.Severity, rule.Title, rule.Message, project.Path,
                        $"{package.Id} {package.Version}".TrimEnd()));
                }
            }
        }
    }

    private static void ReportDisagreements(AnalysisContext context, ProjectInfo project, IReadOnlyList<PackageInfo> fromConfig)
    {
        var inProject = project.Packages
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase);
        var inConfig = fromConfig
            .GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Version, StringComparer.OrdinalIgnoreCase);

        var differences = new List<(string Id, string Text)>();
        foreach (var (id, version) in inConfig)
        {
            if (!inProject.TryGetValue(id, out var projectVersion))
            {
                differences.Add((id, $"{id} {version} only in packages.config"));
            }
            else if (projectVersion.Length > 0 && !string.Equals(projectVersion, version, StringComparison.OrdinalIgnoreCase))
            {
                // An empty version is centrally managed or set elsewhere: not comparable, not a difference.
                differences.Add((id, $"{id} {version} in packages.config, {projectVersion} in the project file"));
            }
        }

        differences.AddRange(inProject
            .Where(p => !inConfig.ContainsKey(p.Key))
            .Select(p => (p.Key, $"{p.Key} {p.Value}".TrimEnd() + " only in the project file")));

        if (differences.Count == 0)
        {
            return;
        }

        differences.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Id, b.Id));
        context.Findings.Add(new Finding(
            "QV1009", Severity.Medium, "packages.config disagrees with <PackageReference> → trust the project file",
            $"{differences.Count} package(s) differ between packages.config and the project file's <PackageReference> items. "
            + "The build restores the project file's list, so this scan uses it. Build the package map from the project file "
            + "and delete packages.config when the project is converted.",
            project.Path, differences[0].Text, differences.Count));
    }

    public static IReadOnlyList<PackageInfo> ReadPackagesConfig(string path)
    {
        try
        {
            return XDocument.Load(path).Descendants("package")
                .Where(e => e.Attribute("id") is not null)
                .Select(e => new PackageInfo(
                    e.Attribute("id")!.Value, e.Attribute("version")?.Value ?? "", "packages.config"))
                .ToList();
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }
    }

    private static bool Matches(PackageRule rule, PackageInfo package) =>
        rule.PackageIds.Contains(package.Id, StringComparer.OrdinalIgnoreCase)
        && (rule.VersionPrefix is null || package.Version.StartsWith(rule.VersionPrefix, StringComparison.Ordinal));
}
