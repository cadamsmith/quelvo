using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// Registers in code the database providers a project's <c>Web.config</c> or <c>App.config</c> registered, which .NET 10
/// does not read (ADR 0237): <c>&lt;system.data&gt;&lt;DbProviderFactories&gt;</c> for ADO.NET, and EF6's
/// <c>&lt;entityFramework&gt;&lt;providers&gt;</c>.
/// </summary>
/// <remarks>
/// <para>The project gets <c>ProviderRegistrations.cs</c> in its root namespace, whose <c>[ModuleInitializer]</c> runs
/// when the assembly loads, before any code of it:</para>
/// <list type="bullet">
/// <item>each factory the config adds (after its <c>&lt;clear/&gt;</c> and <c>&lt;remove&gt;</c>) is registered with
/// <c>DbProviderFactories.RegisterFactory(invariant, type)</c>. The type name is the config's; a type that is not there
/// fails only when that provider is asked for, as before;</item>
/// <item>each EF6 provider is added when EF6 loads its configuration (<c>DbConfiguration.Loaded</c>), from the type's
/// static <c>Instance</c>, as EF6 read it from the config file. This adds to the app's own <c>DbConfiguration</c>,
/// such as the one <c>ef6-context-configuration</c> gives SQL Server contexts, instead of replacing it: EF6 allows one
/// per app.</item>
/// </list>
/// <para>EF6's part is written only for a project that references the <c>EntityFramework</c> package. Only SDK-style
/// projects on .NET (not .NET Framework). Left: a project with its own <c>ProviderRegistrations</c> type, with a
/// note.</para>
/// </remarks>
public sealed partial class ProviderRegistrationsCodemod : IProjectCodemod
{
    private const string TypeName = "ProviderRegistrations";
    private const string Marker = "the database providers registered in";

    public string Name => "provider-registrations";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && ModernTarget().IsMatch(project.ProjectText)
        && Config(project) is not null;

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project) || Config(project) is not { } configPath || Load(project.Files[configPath]) is not { } root)
        {
            return ProjectChanges.None;
        }

        var factories = Factories(root);
        var providers = EntityFramework().IsMatch(project.ProjectText) ? Providers(root) : [];
        if (factories.Count + providers.Count == 0)
        {
            return ProjectChanges.None;
        }

        var path = ConfigurationStaticAccessorCodemod.Folder(project) + TypeName + ".cs";
        if (project.Files.TryGetValue(path, out var existing))
        {
            return existing.Contains(Marker, StringComparison.Ordinal)
                ? ProjectChanges.None
                : new ProjectChanges(new Dictionary<string, string?>(), [$"{path}: the project has its own file there, so the providers {configPath} "
                                                                         + "registers were not registered in code. .NET 10 does not read them (ADR 0237)."]);
        }

        if (project.Files.Any(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                                   && f.Value.Contains($"class {TypeName}", StringComparison.Ordinal)))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: the project has its own type named {TypeName}, so the providers {configPath} registers were not "
                 + "registered in code. .NET 10 does not read them (ADR 0237)."]);
        }

        var newline = project.ProjectText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var text = Text(ConfigurationStaticAccessorCodemod.RootNamespace(project), configPath, factories, providers, newline);
        return new ProjectChanges(new Dictionary<string, string?>(StringComparer.Ordinal) { [path] = text }, []);
    }

    /// <summary>The project's own <c>Web.config</c>, else its <c>App.config</c>, next to the project file.</summary>
    private static string? Config(ProjectSnapshot project)
    {
        var folder = ConfigurationStaticAccessorCodemod.Folder(project);
        return project.Files.Keys.FirstOrDefault(k => k.Equals(folder + "web.config", StringComparison.OrdinalIgnoreCase))
               ?? project.Files.Keys.FirstOrDefault(k => k.Equals(folder + "app.config", StringComparison.OrdinalIgnoreCase));
    }

    private static XElement? Load(string text)
    {
        try
        {
            return XDocument.Parse(text.TrimStart('﻿')).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The factories the config adds, in order, after its own clear and remove.</summary>
    private static List<(string Invariant, string Type)> Factories(XElement root)
    {
        var result = new List<(string Invariant, string Type)>();
        foreach (var entry in root.Elements().Where(e => e.Name.LocalName == "system.data")
                     .Elements().Where(e => e.Name.LocalName == "DbProviderFactories").Elements())
        {
            var invariant = entry.Attribute("invariant")?.Value.Trim();
            switch (entry.Name.LocalName)
            {
                case "clear":
                    result.Clear();
                    break;
                case "remove" when invariant is not null:
                    result.RemoveAll(f => f.Invariant.Equals(invariant, StringComparison.OrdinalIgnoreCase));
                    break;
                case "add" when invariant is { Length: > 0 } && entry.Attribute("type")?.Value.Trim() is { Length: > 0 } type:
                    result.RemoveAll(f => f.Invariant.Equals(invariant, StringComparison.OrdinalIgnoreCase));
                    result.Add((invariant, type));
                    break;
            }
        }

        return result;
    }

    private static List<(string Invariant, string Type)> Providers(XElement root) =>
        [.. root.Elements().Where(e => e.Name.LocalName == "entityFramework")
            .Elements().Where(e => e.Name.LocalName == "providers")
            .Elements().Where(e => e.Name.LocalName == "provider")
            .Select(e => (Invariant: e.Attribute("invariantName")?.Value.Trim() ?? "", Type: e.Attribute("type")?.Value.Trim() ?? ""))
            .Where(p => p.Invariant.Length > 0 && p.Type.Length > 0)];

    private static string Literal(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string Text(string rootNamespace, string configPath, List<(string Invariant, string Type)> factories,
        List<(string Invariant, string Type)> providers, string newline)
    {
        var lines = new List<string> { "#nullable disable", "", "using System;", "using System.Data.Common;" };
        if (providers.Count > 0)
        {
            lines.AddRange(["using System.Data.Entity;", "using System.Data.Entity.Core.Common;", "using System.Data.Entity.Infrastructure.DependencyResolution;", "using System.Reflection;"]);
        }

        lines.AddRange(
        [
            "using System.Runtime.CompilerServices;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            $"    /// Was {Marker} {configPath}, which .NET 10 does not read (ADR 0237): the same",
            "    /// providers, registered when this assembly loads.",
            "    /// </summary>",
            $"    internal static class {TypeName}",
            "    {",
            "        [ModuleInitializer]",
            "        internal static void Register()",
            "        {",
        ]);
        lines.AddRange(factories.Select(f => $"            DbProviderFactories.RegisterFactory({Literal(f.Invariant)}, {Literal(f.Type)});"));
        if (providers.Count > 0)
        {
            if (factories.Count > 0)
            {
                lines.Add("");
            }

            lines.Add("            // EF6 providers, added to the app's own DbConfiguration when EF6 loads it.");
            lines.Add("            DbConfiguration.Loaded += (sender, e) =>");
            lines.Add("            {");
            lines.AddRange(providers.Select(p => $"                AddProvider(e, {Literal(p.Invariant)}, {Literal(p.Type)});"));
            lines.Add("            };");
        }

        lines.Add("        }");
        if (providers.Count > 0)
        {
            lines.AddRange(
            [
                "",
                "        /// <summary>The provider's static Instance, which EF6 read from the config file's type name.</summary>",
                "        private static void AddProvider(DbConfigurationLoadedEventArgs e, string invariantName, string typeName)",
                "        {",
                "            var type = Type.GetType(typeName, false);",
                "            const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;",
                "            var instance = type?.GetProperty(\"Instance\", Static)?.GetValue(null) ?? type?.GetField(\"Instance\", Static)?.GetValue(null);",
                "            if (instance is DbProviderServices services)",
                "            {",
                "                e.AddDependencyResolver(new SingletonDependencyResolver<DbProviderServices>(services, invariantName), false);",
                "            }",
                "        }",
            ]);
        }

        lines.AddRange(["    }", "}", ""]);
        return string.Join(newline, lines);
    }

    [GeneratedRegex(@"<TargetFrameworks?>[^<]*\bnet(\d{2,}|[5-9])\.\d")]
    private static partial Regex ModernTarget();

    [GeneratedRegex(@"<PackageReference\s+Include=""EntityFramework""", RegexOptions.IgnoreCase)]
    private static partial Regex EntityFramework();
}
