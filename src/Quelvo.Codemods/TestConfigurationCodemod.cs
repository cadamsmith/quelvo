using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>
/// A test project sets up the <c>CurrentConfiguration</c> and <c>CurrentServices</c> holders, its own and those of the
/// projects it references, as a web app's <c>Program.cs</c> does (ADR 0165, ADR 0229, ADR 0237). A test project has no
/// <c>Program.cs</c>, so a holder threw at the first read.
/// </summary>
/// <remarks>
/// <para>The test project gets <c>TestConfiguration.cs</c> in its root namespace, whose <c>[ModuleInitializer]</c>
/// runs when the test assembly loads. It builds the configuration from <c>appsettings.json</c> in the test output,
/// where <c>webconfig-to-appsettings</c> moved the test project's <c>App.config</c> settings, and is empty without one,
/// so reads return null as they did from an <c>App.config</c> without them. Services holders get MVC 5's default
/// resolver, which code under test reached when no test set one: null for an interface or abstract class, otherwise a
/// new instance. Each holder the test project does not configure itself is set up. The project gets <c>Microsoft.Extensions.Configuration.Json</c>
/// when it lacks it, and its <c>appsettings.json</c>, if any, is copied to the output.</para>
/// <para>A test project here is an SDK-style project that references a test framework or the test SDK. The app's own
/// holder still throws when its <c>Program.cs</c> misses the setup line. Left: a project with its own
/// <c>TestConfiguration</c> type, with a note.</para>
/// </remarks>
public sealed partial class TestConfigurationCodemod : IProjectCodemod
{
    private const string TypeName = "TestConfiguration";
    private const string Marker = "Was the test project's App.config";
    private const string JsonPackage = "Microsoft.Extensions.Configuration.Json";

    public string Name => "test-configuration";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && TestPackage().IsMatch(project.ProjectText)
        && Missing(project) is { Count: > 0 } or { Services.Count: > 0 };

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = ConfigurationStaticAccessorCodemod.Folder(project);
        var path = folder + TypeName + ".cs";
        if (project.Files.ContainsKey(path)
            || project.Files.Any(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && f.Value.Contains($"class {TypeName}", StringComparison.Ordinal)))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: the project has its own {TypeName}, so the configuration holders it reaches were not set up for "
                 + $"its tests. Call {string.Join(", ", Missing(project).Configuration.Concat(Missing(project).Services).Select(h => h + ".Configure(...)"))} "
                 + "before they run (ADR 0237)."]);
        }

        var newline = project.ProjectText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var holders = Missing(project);
        var projectText = project.ProjectText;
        if (holders.Configuration.Count > 0 && !JsonReference().IsMatch(projectText))
        {
            projectText = ProjectFilePackages.WithPackage(projectText, JsonPackage, ConfigurationPackageCodemod.AbstractionsVersion);
        }

        if (holders.Configuration.Count > 0
            && project.Files.Keys.Any(k => k.Equals(folder + "appsettings.json", StringComparison.OrdinalIgnoreCase))
            && !projectText.Contains("\"appsettings.json\"", StringComparison.OrdinalIgnoreCase))
        {
            var end = projectText.LastIndexOf("</Project>", StringComparison.Ordinal);
            projectText = projectText[..end] + "  <ItemGroup>" + newline
                          + "    <None Update=\"appsettings.json\" CopyToOutputDirectory=\"PreserveNewest\" />" + newline
                          + "  </ItemGroup>" + newline + projectText[end..];
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [path] = Text(ConfigurationStaticAccessorCodemod.RootNamespace(project), holders, newline),
        };
        if (projectText != project.ProjectText)
        {
            files[project.ProjectFile] = projectText;
        }

        return new ProjectChanges(files, []);
    }

    private sealed record Holders(List<string> Configuration, List<string> Services)
    {
        public int Count => Configuration.Count;
    }

    /// <summary>
    /// The holders of this project and of the ones it references, as <c>global::Ns.CurrentConfiguration</c> and
    /// <c>global::Ns.CurrentServices</c>, that this project does not configure.
    /// </summary>
    private static Holders Missing(ProjectSnapshot project)
    {
        var own = string.Concat(project.Files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(f => f.Value));
        var files = project.Files.Concat(project.References.SelectMany(r => r.Files)).ToList();
        List<string> Of(Func<KeyValuePair<string, string>, bool> isHolder, Func<string, IEnumerable<string>> holders) =>
        [.. files.Where(isHolder).SelectMany(f => holders(f.Value))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Where(h => !own.Contains(h + ".Configure(", StringComparison.Ordinal))];
        return new Holders(Of(ConfigurationHolderSetupCodemod.IsHolderFile, ConfigurationHolderSetupCodemod.Holders),
            Of(ServicesHolderSetupCodemod.IsHolderFile, ServicesHolderSetupCodemod.Holders));
    }

    private static string Text(string rootNamespace, Holders holders, string newline) => string.Join(newline,
    [
        "#nullable disable",
        "",
        "using System;",
        .. holders.Services.Count > 0 ? new[] { "using System.Collections.Generic;" } : [],
        "using System.Runtime.CompilerServices;",
        .. holders.Configuration.Count > 0 ? new[] { "using Microsoft.Extensions.Configuration;" } : [],
        "",
        $"namespace {rootNamespace}",
        "{",
        "    /// <summary>",
        $"    /// {Marker}, which the code under test read (ADR 0237): its settings, from appsettings.json",
        "    /// in the test output, given to the configuration holders that code reads through before any test runs.",
        "    /// </summary>",
        $"    internal static class {TypeName}",
        "    {",
        "        [ModuleInitializer]",
        "        internal static void Configure()",
        "        {",
        .. holders.Configuration.Count > 0
            ? new[]
            {
                "            var configuration = new ConfigurationBuilder()",
                "                .SetBasePath(AppContext.BaseDirectory)",
                "                .AddJsonFile(\"appsettings.json\", optional: true)",
                "                .Build();",
            }
            : [],
        .. holders.Configuration.Select(h => $"            {h}.Configure(configuration);"),
        .. holders.Services.Select(h => $"            {h}.Configure(new DefaultResolver());"),
        "        }",
        .. holders.Services.Count > 0
            ? new[]
            {
                "",
                "        /// <summary>",
                "        /// MVC 5's default DependencyResolver, which code under test reached when no test set one: null for an interface or",
                "        /// an abstract class, otherwise a new instance, or null when one cannot be made; no services for a list.",
                "        /// </summary>",
                "        private sealed class DefaultResolver : IServiceProvider",
                "        {",
                "            public object GetService(Type serviceType)",
                "            {",
                "                if (serviceType.IsGenericType && serviceType.GetGenericTypeDefinition() == typeof(IEnumerable<>))",
                "                {",
                "                    return Array.CreateInstance(serviceType.GetGenericArguments()[0], 0);",
                "                }",
                "",
                "                if (serviceType.IsInterface || serviceType.IsAbstract)",
                "                {",
                "                    return null;",
                "                }",
                "",
                "                try",
                "                {",
                "                    return Activator.CreateInstance(serviceType);",
                "                }",
                "                catch",
                "                {",
                "                    return null;",
                "                }",
                "            }",
                "        }",
            }
            : [],
        "    }",
        "}",
        "",
    ]);

    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""(Microsoft\.NET\.Test\.Sdk|xunit[^""]*|NUnit[^""]*|MSTest[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex TestPackage();

    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""Microsoft\.Extensions\.Configuration\.Json""", RegexOptions.IgnoreCase)]
    private static partial Regex JsonReference();
}
