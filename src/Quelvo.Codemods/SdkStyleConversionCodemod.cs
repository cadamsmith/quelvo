using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// Converts an old-style C# project to SDK-style on the same target framework (#26 rank 4; recipe
/// <c>sdk-style-conversion</c>; eShop MVC log entries 1 and 21, Web Forms log entries 1 and 2).
/// </summary>
/// <remarks>
/// <para>What it writes:</para>
/// <list type="bullet">
/// <item><c>Microsoft.NET.Sdk.Web</c> for a web application project (its <c>ProjectTypeGuids</c>), otherwise <c>Microsoft.NET.Sdk</c>.</item>
/// <item>The same framework (<c>v4.7.2</c> → <c>net472</c>); <c>tfm-bump</c> moves it later. <c>OutputType</c> unless it is
/// a library, <c>RootNamespace</c>/<c>AssemblyName</c> when they differ from the file name, and a short list of build
/// settings that change the output (warnings, signing, unsafe code, language version).</item>
/// <item><c>GenerateAssemblyInfo=false</c> when the project compiles an <c>AssemblyInfo.cs</c>; the file stays. When that
/// file gives a wildcard version (<c>1.0.*</c>), also <c>Deterministic=false</c>, as the old project built (ADR 0176).</item>
/// <item>Conditional <c>DefineConstants</c> other than <c>DEBUG</c> and <c>TRACE</c>, so <c>#if</c> code keeps compiling the same way.</item>
/// <item>Packages from the project's <c>&lt;PackageReference&gt;</c> items when it has any (a <c>packages.config</c>
/// beside them is stale), otherwise from <c>packages.config</c>. <c>packages.config</c> is deleted either way.
/// <c>Microsoft.Net.Compilers</c> is dropped: an SDK project cannot build with an old compiler package.</item>
/// <item>References to non-NuGet assemblies (a <c>HintPath</c> outside <c>packages\</c>) and to framework assemblies the
/// SDK does not add by itself; project references without their GUIDs.</item>
/// <item><c>&lt;Compile Remove&gt;</c> for every <c>.cs</c> file on disk the old project did not compile, because SDK
/// projects compile all of them; linked files (outside the folder) as explicit items.</item>
/// <item><c>Update</c> items for files with copy-to-output or copy-to-publish settings (a <c>Content</c> item that is
/// copied to the output is also copied on publish, as web publish deployed it), and explicit items for embedded
/// resources the SDK does not pick up (anything but <c>.resx</c>).</item>
/// <item><c>EntityDeploy</c> items (an EDMX model), so EntityFramework's build targets still embed the model (ADR 0187).</item>
/// <item>Custom <c>Import</c>s and non-empty custom <c>Target</c>s, kept as they were, with a note.</item>
/// </list>
/// <para>Everything else (configuration property groups, IIS settings, NuGet import guards, item lists the SDK globs) is
/// dropped. Notes list what a person should check. Projects that are already SDK-style are left alone.</para>
/// </remarks>
public sealed class SdkStyleConversionCodemod : IProjectCodemod
{
    private const string WebApplicationGuid = "349c5851-65df-11da-9384-00065b846f21";

    /// <summary>Framework assemblies an SDK-style .NET Framework project references without being asked.</summary>
    private static readonly HashSet<string> ImplicitReferences = new(StringComparer.OrdinalIgnoreCase)
    {
        "mscorlib", "System", "System.Core", "System.Data", "System.Drawing", "System.IO.Compression.FileSystem",
        "System.Numerics", "System.Runtime.Serialization", "System.Xml", "System.Xml.Linq",
    };

    /// <summary>Unconditional properties that change the build output, carried over as they are.</summary>
    private static readonly string[] KeptProperties =
    [
        "LangVersion", "AllowUnsafeBlocks", "TreatWarningsAsErrors", "WarningsAsErrors", "NoWarn",
        "SignAssembly", "AssemblyOriginatorKeyFile", "DelaySign", "Nullable",
    ];

    /// <summary>Old-style item types that only fed Visual Studio, or that the SDK globs by itself.</summary>
    private static readonly HashSet<string> SilentlyDroppedItems = new(StringComparer.Ordinal)
    {
        "Folder", "Service", "BootstrapperPackage", "WCFMetadata", "WCFMetadataStorage",
    };

    /// <summary>
    /// Packages that replace the compiler with an older one. The SDK passes the compiler task parameters an old one does
    /// not know (<c>MSB4064</c>), so an SDK-style project cannot build with them, even on its old framework.
    /// </summary>
    private static readonly HashSet<string> CompilerPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.Net.Compilers", "Microsoft.Net.Compilers.Toolset",
    };

    private static readonly string[] StandardImportMarkers =
    [
        "$(MSBuildExtensionsPath", "$(MSBuildToolsPath)", "$(MSBuildBinPath)", "$(VSToolsPath)", @"packages\", "packages/",
    ];

    public string Name => "sdk-style-conversion";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectFile.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        && Load(project.ProjectText) is { } root
        && root.Attribute("Sdk") is null
        && !root.Elements().Any(e => e.Name.LocalName == "Sdk" || (e.Name.LocalName == "Import" && e.Attribute("Sdk") is not null));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var root = Load(project.ProjectText)!;
        var notes = new List<string>();
        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        var name = Path.GetFileNameWithoutExtension(project.ProjectFile);
        var folder = Folder(project.ProjectFile);
        var groups = new List<XElement>();

        // Properties.
        var properties = root.Elements().Where(e => e.Name.LocalName == "PropertyGroup" && e.Attribute("Condition") is null)
            .SelectMany(g => g.Elements())
            .GroupBy(e => e.Name.LocalName)
            .ToDictionary(g => g.Key, g => g.Last().Value.Trim(), StringComparer.Ordinal);

        string? Property(string key) => properties.TryGetValue(key, out var value) && value.Length > 0 ? value : null;

        var isWeb = Property("ProjectTypeGuids")?.Contains(WebApplicationGuid, StringComparison.OrdinalIgnoreCase) == true;
        var main = new XElement("PropertyGroup", new XElement("TargetFramework", TargetFramework(Property("TargetFrameworkVersion"))));
        if (Property("OutputType") is { } outputType && !outputType.Equals("Library", StringComparison.OrdinalIgnoreCase))
        {
            main.Add(new XElement("OutputType", outputType));
        }

        foreach (var key in new[] { "RootNamespace", "AssemblyName" })
        {
            if (Property(key) is { } value && value != name)
            {
                main.Add(new XElement(key, value));
            }
        }

        var items = root.Elements().Where(e => e.Name.LocalName == "ItemGroup").SelectMany(g => g.Elements()).ToList();
        var compiled = items.Where(i => i.Name.LocalName == "Compile").Select(i => i.Attribute("Include")?.Value).OfType<string>().ToList();
        var assemblyInfos = compiled.Where(c => FileName(c).Equals("AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase)).ToList();
        if (assemblyInfos.Count > 0)
        {
            main.Add(new XElement("GenerateAssemblyInfo", "false"));
        }

        // A wildcard version ("1.0.*") needs a non-deterministic build, which old-style projects had and SDK-style ones
        // turn off: CS8357 (ADR 0176).
        if (Property("Deterministic") is null
            && assemblyInfos.Any(c => project.Files.TryGetValue(Combine(folder, c), out var text) && HasWildcardVersion(text)))
        {
            main.Add(new XElement("Deterministic", "false"));
        }

        foreach (var key in KeptProperties)
        {
            if (Property(key) is { } value)
            {
                main.Add(new XElement(key, value));
            }
        }

        groups.Add(main);

        foreach (var conditional in root.Elements().Where(e => e.Name.LocalName == "PropertyGroup" && e.Attribute("Condition") is not null))
        {
            var constants = conditional.Elements().LastOrDefault(e => e.Name.LocalName == "DefineConstants")?.Value
                .Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(c => c is not ("DEBUG" or "TRACE"))
                .ToList();
            if (constants is { Count: > 0 })
            {
                groups.Add(new XElement("PropertyGroup", new XAttribute("Condition", conditional.Attribute("Condition")!.Value),
                    new XElement("DefineConstants", $"$(DefineConstants);{string.Join(';', constants)}")));
            }
        }

        // Project references.
        AddGroup(groups, items.Where(i => i.Name.LocalName == "ProjectReference" && i.Attribute("Include") is not null)
            .Select(i => new XElement("ProjectReference", new XAttribute("Include", i.Attribute("Include")!.Value))));

        // Packages.
        var configPath = Combine(folder, "packages.config");
        var packageReferences = items.Where(i => i.Name.LocalName == "PackageReference" && i.Attribute("Include") is not null).ToList();
        var packages = new List<XElement>();
        if (packageReferences.Count > 0)
        {
            packages.AddRange(packageReferences.Select(PackageReference));
            if (project.Files.ContainsKey(configPath))
            {
                notes.Add("packages.config is deleted without being read: the project already restores its <PackageReference> items.");
            }
        }
        else if (project.Files.TryGetValue(configPath, out var config))
        {
            packages.AddRange(FromPackagesConfig(config));
        }

        var compilers = packages.Where(p => CompilerPackages.Contains(p.Attribute("Include")!.Value)).ToList();
        foreach (var compiler in compilers)
        {
            packages.Remove(compiler);
            notes.Add($"{compiler.Attribute("Include")!.Value} is dropped: it replaces the SDK's compiler with an older one the SDK cannot run.");
        }

        AddGroup(groups, packages);

        if (project.Files.ContainsKey(configPath))
        {
            changes[configPath] = null;
        }

        // Assembly references.
        AddGroup(groups, items.Where(i => i.Name.LocalName == "Reference" && i.Attribute("Include") is not null)
            .Select(Reference)
            .OfType<XElement>());

        // Compile items: linked files, and the files on disk the old project did not compile.
        var compileGroup = new List<XElement>();
        // A wildcard in the project's own folder (Properties\AssemblyInfo.*.cs) is expanded against the files on disk with
        // MSBuild's rules, case-insensitive as on Windows (ADR 0182); one that leaves the folder or uses a property is not.
        if (compiled.Any(c => c.Contains('*', StringComparison.Ordinal)
                              && (c.StartsWith("..", StringComparison.Ordinal) || c.Contains("$(", StringComparison.Ordinal) || c.Contains("..\\", StringComparison.Ordinal))))
        {
            notes.Add("The project compiles a wildcard; files it did not compile were not worked out. Check for .cs files that now compile.");
        }
        else
        {
            var compiledPaths = compiled.Where(c => !c.Contains('*', StringComparison.Ordinal) && !c.Contains('?', StringComparison.Ordinal))
                .Select(c => Combine(folder, c))
                .Concat(compiled.Where(c => c.Contains('*', StringComparison.Ordinal) || c.Contains('?', StringComparison.Ordinal))
                    .SelectMany(c => Wildcard(folder, c, project.Files.Keys)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var nestedProjects = project.Files.Keys
                .Where(f => f != project.ProjectFile && f.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
                .Select(Folder)
                .Where(d => d.Length > folder.Length)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)
                .ToList();

            compileGroup.AddRange(nestedProjects.Select(d => new XElement("Compile", new XAttribute("Remove", Relative(folder, d) + @"\**"))));
            var orphans = project.Files.Keys
                .Where(f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && f.StartsWith(folder, StringComparison.Ordinal))
                .Where(f => !compiledPaths.Contains(f))
                .Where(f => !nestedProjects.Any(d => f.StartsWith(d + "/", StringComparison.OrdinalIgnoreCase)))
                .Order(StringComparer.Ordinal)
                .ToList();

            compileGroup.AddRange(orphans.Select(f => new XElement("Compile", new XAttribute("Remove", Relative(folder, f)))));
            if (orphans.Count > 0)
            {
                notes.Add($"{orphans.Count} .cs file(s) on disk were not compiled by the old project and are excluded: "
                          + string.Join(", ", orphans.Take(10).Select(f => Relative(folder, f)))
                          + (orphans.Count > 10 ? ", ..." : "") + ". Delete them if they are dead code.");
            }
        }

        compileGroup.AddRange(items.Where(i => i.Name.LocalName == "Compile" && i.Attribute("Include")?.Value is { } include && include.StartsWith("..", StringComparison.Ordinal))
            .Select(i => new XElement("Compile", new XAttribute("Include", i.Attribute("Include")!.Value),
                Metadata(i, "Link") is { } link ? new XAttribute("Link", link) : null)));
        AddGroup(groups, compileGroup);

        // Files with copy settings, and embedded resources the SDK does not glob.
        var fileGroup = new List<XElement>();
        var droppedContent = 0;
        foreach (var item in items.Where(i => i.Name.LocalName is "Content" or "None" or "EmbeddedResource" && i.Attribute("Include") is not null))
        {
            var include = item.Attribute("Include")!.Value;
            var copy = new[] { "CopyToOutputDirectory", "CopyToPublishDirectory" }
                .Select(m => Metadata(item, m) is { } value && value != "Never" ? new XAttribute(m, value) : null)
                .OfType<XAttribute>()
                .ToList();

            // Web publish deployed every Content item; an SDK project publishes a file only with CopyToPublishDirectory.
            if (item.Name.LocalName == "Content" && copy.Count == 1 && copy[0].Name.LocalName == "CopyToOutputDirectory")
            {
                copy.Add(new XAttribute("CopyToPublishDirectory", copy[0].Value));
            }

            if (item.Name.LocalName == "EmbeddedResource")
            {
                if (!include.EndsWith(".resx", StringComparison.OrdinalIgnoreCase))
                {
                    fileGroup.Add(new XElement("None", new XAttribute("Remove", include)));
                    fileGroup.Add(new XElement("EmbeddedResource", new XAttribute("Include", include), copy));
                }
            }
            else if (copy.Count > 0)
            {
                fileGroup.Add(new XElement(GlobbedAsContent(include, isWeb) ? "Content" : "None", new XAttribute("Update", include), copy));
            }
            else if (item.Name.LocalName == "Content" && !GlobbedAsContent(include, isWeb))
            {
                // The Web SDK globs and publishes wwwroot (where static-files-wwwroot moved what browsers fetch), views and config.
                droppedContent++;
            }
        }

        AddGroup(groups, fileGroup);

        // An EDMX model, embedded as its .csdl/.ssdl/.msl resources by EntityFramework's build targets. EF 6.5's own default
        // item (**/*.edmx) is not added in an SDK-style project, so without the item the model is not embedded at all
        // (ADR 0187).
        AddGroup(groups, items.Where(i => i.Name.LocalName == "EntityDeploy" && i.Attribute("Include") is not null)
            .Select(i => new XElement("EntityDeploy", new XAttribute("Include", i.Attribute("Include")!.Value))));

        if (droppedContent > 0 && isWeb)
        {
            notes.Add($"{droppedContent} Content item(s) outside wwwroot without copy settings are dropped: IIS served them from the site root, "
                      + "and they are no longer published. On ASP.NET Core, files served to browsers go under wwwroot.");
        }

        var droppedTypes = items.Select(i => i.Name.LocalName)
            .Where(n => n is not ("Compile" or "Content" or "None" or "EmbeddedResource" or "EntityDeploy" or "Reference" or "ProjectReference" or "PackageReference")
                        && !SilentlyDroppedItems.Contains(n))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (droppedTypes.Count > 0)
        {
            notes.Add($"Item types dropped: {string.Join(", ", droppedTypes)}. Check whether the build needed them.");
        }

        // Custom imports and targets, kept as they were.
        foreach (var element in root.Elements())
        {
            if (element.Name.LocalName == "Import" && element.Attribute("Project")?.Value is { } import
                && !StandardImportMarkers.Any(m => import.Contains(m, StringComparison.OrdinalIgnoreCase)))
            {
                groups.Add(WithoutNamespace(element));
                notes.Add($"Kept Import {import}: check that it works with the SDK.");
            }
            else if (element.Name.LocalName == "Target" && element.Attribute("Name")?.Value is { } target
                     && target is not ("EnsureNuGetPackageBuildImports" or "MvcBuildViews")
                     && element.HasElements)
            {
                groups.Add(WithoutNamespace(element));
                notes.Add($"Kept Target {target}: check that it works with the SDK.");
            }
        }

        if (isWeb)
        {
            notes.Add("Web application project: the Web SDK builds an executable, so it builds only once it has a Program.Main. "
                      + "The global-asax-program codemod writes a Program.cs from Global.asax (ADR 0076); otherwise expect CS5001.");
        }

        var sdk = isWeb ? "Microsoft.NET.Sdk.Web" : "Microsoft.NET.Sdk";
        changes[project.ProjectFile] = Write(sdk, groups, project.ProjectText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
        return new ProjectChanges(changes, notes);
    }

    private static XElement? Load(string text)
    {
        try
        {
            return XDocument.Parse(text).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary><c>v4.7.2</c> → <c>net472</c>; <c>v4.0</c> → <c>net40</c>.</summary>
    private static string TargetFramework(string? version)
    {
        var digits = (version ?? "v4.8").TrimStart('v', 'V').Replace(".", "", StringComparison.Ordinal);
        return $"net{digits}";
    }

    private static string? Metadata(XElement item, string name) =>
        item.Attribute(name)?.Value ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

    private static XElement PackageReference(XElement item)
    {
        var reference = new XElement("PackageReference", new XAttribute("Include", item.Attribute("Include")!.Value));
        if (Metadata(item, "Version") is { Length: > 0 } version)
        {
            reference.Add(new XAttribute("Version", version));
        }

        foreach (var child in item.Elements().Where(e => e.Name.LocalName != "Version"))
        {
            reference.Add(new XAttribute(child.Name.LocalName, child.Value.Trim()));
        }

        foreach (var attribute in item.Attributes().Where(a => a.Name.LocalName is not ("Include" or "Version")))
        {
            reference.Add(new XAttribute(attribute.Name.LocalName, attribute.Value));
        }

        return reference;
    }

    private static IEnumerable<XElement> FromPackagesConfig(string config)
    {
        var root = Load(config);
        if (root is null)
        {
            yield break;
        }

        foreach (var package in root.Elements().Where(e => e.Name.LocalName == "package" && e.Attribute("id") is not null))
        {
            var reference = new XElement("PackageReference",
                new XAttribute("Include", package.Attribute("id")!.Value),
                new XAttribute("Version", package.Attribute("version")?.Value ?? ""));
            if (package.Attribute("developmentDependency")?.Value.Equals("true", StringComparison.OrdinalIgnoreCase) == true)
            {
                reference.Add(new XAttribute("PrivateAssets", "all"));
            }

            yield return reference;
        }
    }

    /// <summary>Keeps references the SDK and NuGet will not provide: framework assemblies beyond the implicit set, and local DLLs.</summary>
    private static XElement? Reference(XElement item)
    {
        var include = item.Attribute("Include")!.Value;
        var hintPath = Metadata(item, "HintPath");
        if (hintPath is not null)
        {
            return hintPath.Contains(@"packages\", StringComparison.OrdinalIgnoreCase) || hintPath.Contains("packages/", StringComparison.OrdinalIgnoreCase)
                ? null
                : new XElement("Reference", new XAttribute("Include", include), new XElement("HintPath", hintPath));
        }

        var simpleName = include.Split(',')[0].Trim();
        return ImplicitReferences.Contains(simpleName) ? null : new XElement("Reference", new XAttribute("Include", simpleName));
    }

    /// <summary>Whether the Web SDK (or, for other projects, never) globs this file as Content rather than None.</summary>
    private static bool GlobbedAsContent(string include, bool isWeb)
    {
        if (!isWeb)
        {
            return false;
        }

        var path = include.Replace('\\', '/');
        var extension = Path.GetExtension(path);
        return path.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".config", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".cshtml", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".razor", StringComparison.OrdinalIgnoreCase);
    }

    private static void AddGroup(List<XElement> groups, IEnumerable<XElement> items)
    {
        var list = items.ToList();
        if (list.Count > 0)
        {
            groups.Add(new XElement("ItemGroup", list));
        }
    }

    private static XElement WithoutNamespace(XElement element) =>
        new(element.Name.LocalName,
            element.Attributes().Where(a => !a.IsNamespaceDeclaration).Select(a => new XAttribute(a.Name.LocalName, a.Value)),
            element.Nodes().Select(n => n is XElement child ? WithoutNamespace(child) : n));

    private static string Write(string sdk, List<XElement> groups, string newline)
    {
        var settings = new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            Indent = true,
            IndentChars = "  ",
            NewLineChars = newline,
            ConformanceLevel = ConformanceLevel.Fragment,
        };

        var builder = new StringBuilder();
        builder.Append($"<Project Sdk=\"{sdk}\">").Append(newline);
        foreach (var group in groups)
        {
            var text = new StringBuilder();
            using (var writer = XmlWriter.Create(text, settings))
            {
                group.WriteTo(writer);
            }

            builder.Append(newline);
            foreach (var line in text.ToString().Split(newline))
            {
                builder.Append("  ").Append(line).Append(newline);
            }
        }

        builder.Append(newline).Append("</Project>").Append(newline);
        return builder.ToString();
    }

    private static string Folder(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    /// <summary>
    /// The project files an MSBuild <c>Include</c> wildcard matches: <c>*</c> and <c>?</c> within one path segment, <c>**</c>
    /// across any number of folders, compared case-insensitively.
    /// </summary>
    public static IEnumerable<string> Wildcard(string folder, string include, IEnumerable<string> files)
    {
        var pattern = include.Replace('\\', '/');
        var regex = new System.Text.StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                // **/ matches any folders, none included.
                var slash = i + 2 < pattern.Length && pattern[i + 2] == '/';
                regex.Append(slash ? "(?:[^/]+/)*" : ".*");
                i += slash ? 2 : 1;
            }
            else
            {
                regex.Append(pattern[i] switch
                {
                    '*' => "[^/]*",
                    '?' => "[^/]",
                    var c => System.Text.RegularExpressions.Regex.Escape(c.ToString()),
                });
            }
        }

        var match = new System.Text.RegularExpressions.Regex(regex.Append('$').ToString(), System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var prefix = folder.Length == 0 ? "" : folder + "/";
        return files.Where(f => f.StartsWith(prefix, StringComparison.Ordinal) && match.IsMatch(f[prefix.Length..]));
    }

    /// <summary>An <c>AssemblyVersion</c> or <c>AssemblyFileVersion</c> with a <c>*</c>, outside a line comment.</summary>
    internal static bool HasWildcardVersion(string assemblyInfo) =>
        assemblyInfo.Split('\n').Any(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)
            && System.Text.RegularExpressions.Regex.IsMatch(line, @"Assembly(File)?Version(Attribute)?\s*\(\s*""[^""]*\*[^""]*""\s*\)"));

    private static string FileName(string include) => include.Replace('\\', '/').Split('/')[^1];

    /// <summary>A project-relative include (backslashes, maybe <c>..</c>) as a snapshot key ('/' separators, relative to the snapshot root).</summary>
    private static string Combine(string folder, string include)
    {
        var parts = new List<string>(folder.Length == 0 ? [] : folder.Split('/'));
        foreach (var part in include.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        return string.Join('/', parts);
    }

    /// <summary>A snapshot key as a path relative to the project folder, with backslashes, as old-style projects write them.</summary>
    private static string Relative(string folder, string path) =>
        (folder.Length == 0 ? path : path[(folder.Length + 1)..]).Replace('/', '\\');
}
