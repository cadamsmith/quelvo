using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Quelvo.Replay;

/// <summary>
/// One test of a replay regression suite (ADR 0198): a recording and the legacy pass saved from it, replayed against the
/// migrated app with <c>quelvo replay --expected</c>. Paths are relative to the suite's folder. Secrets are never stored:
/// the migrated app's database connection strings come from the environment variables <see cref="MigratedDbEnv"/> names.
/// </summary>
public sealed record ReplaySuiteEntry(string Name, string Recording, string Expected)
{
    /// <summary>The accept list of known differences, or null.</summary>
    public string? Accept { get; init; }

    /// <summary>The sign-in profile, or null. Its passwords already come from environment variables.</summary>
    public string? SignIn { get; init; }

    /// <summary>The side-effect stubs profile, or null.</summary>
    public string? Stubs { get; init; }

    /// <summary>Environment variables that hold the migrated app's database connection strings, in --legacy-db order.</summary>
    public IReadOnlyList<string> MigratedDbEnv { get; init; } = [];

    /// <summary>Folders the migrated app writes files to, in --legacy-files order.</summary>
    public IReadOnlyList<string> MigratedFiles { get; init; } = [];
}

/// <summary>The suite's list of tests, kept in <c>suite.json</c> next to the generated test project.</summary>
public sealed record ReplaySuiteManifest(int Format, IReadOnlyList<ReplaySuiteEntry> Entries)
{
    /// <summary>The manifest format's version. The generated tests refuse another one.</summary>
    public const int CurrentFormat = 1;
}

/// <summary>
/// Writes a replay regression suite (ADR 0198): an xUnit v3 project that runs <c>quelvo replay --expected</c> once per
/// saved legacy pass, so a migrated app can be checked with <c>dotnet test</c> after the legacy app is retired. The test
/// code is the same for every suite; what differs is <c>suite.json</c>. Writing an entry with a name the suite already
/// has replaces it, so emitting twice equals emitting once.
/// </summary>
public static partial class ReplaySuite
{
    /// <summary>The file that lists the suite's tests.</summary>
    public const string ManifestFile = "suite.json";

    /// <summary>The environment variable that holds the migrated app's base URL.</summary>
    public const string MigratedUrlVariable = "QUELVO_MIGRATED_URL";

    /// <summary>The environment variable that overrides how quelvo is run: a <c>quelvo.dll</c> or an executable.</summary>
    public const string CommandVariable = "QUELVO_COMMAND";

    /// <summary>The xunit.v3 version the generated project uses. A test keeps it equal to Directory.Packages.props.</summary>
    public const string XunitVersion = "4.0.4";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>True when <paramref name="name"/> can name a test: letters, digits, dot, dash and underscore.</summary>
    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    /// <summary>
    /// Writes the suite's project to <paramref name="suiteDirectory"/> and adds <paramref name="entry"/> to its
    /// <c>suite.json</c>, replacing an entry of the same name. Paths in <paramref name="entry"/> are taken as given
    /// (absolute or relative to the current directory) and stored relative to the suite's folder.
    /// </summary>
    /// <returns>True when an entry of the same name was replaced.</returns>
    /// <exception cref="InvalidDataException">The folder holds a <c>suite.json</c> this version can't read.</exception>
    public static bool Emit(string suiteDirectory, ReplaySuiteEntry entry, string quelvoVersion)
    {
        if (!IsValidName(entry.Name))
        {
            throw new ArgumentException($"'{entry.Name}' can't name a test: use letters, digits, '.', '-' and '_'.", nameof(entry));
        }

        var root = Path.GetFullPath(suiteDirectory);
        Directory.CreateDirectory(root);
        var manifestPath = Path.Combine(root, ManifestFile);
        var entries = File.Exists(manifestPath) ? LoadManifest(manifestPath).Entries.ToList() : [];

        var stored = entry with
        {
            Recording = Relative(root, entry.Recording),
            Expected = Relative(root, entry.Expected),
            Accept = entry.Accept is null ? null : Relative(root, entry.Accept),
            SignIn = entry.SignIn is null ? null : Relative(root, entry.SignIn),
            Stubs = entry.Stubs is null ? null : Relative(root, entry.Stubs),
            MigratedFiles = [.. entry.MigratedFiles.Select(f => Relative(root, f))],
        };

        var index = entries.FindIndex(e => string.Equals(e.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            entries[index] = stored;
        }
        else
        {
            entries.Add(stored);
        }

        foreach (var (path, contents) in ProjectFiles(quelvoVersion))
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, contents);
        }

        File.WriteAllText(manifestPath, ManifestJson(new ReplaySuiteManifest(ReplaySuiteManifest.CurrentFormat, entries)));
        return index >= 0;
    }

    /// <exception cref="InvalidDataException">The file is not a suite manifest this version can read.</exception>
    public static ReplaySuiteManifest LoadManifest(string path)
    {
        ReplaySuiteManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<ReplaySuiteManifest>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{path} is not a replay suite manifest: {ex.Message}", ex);
        }

        if (manifest is null || manifest.Format != ReplaySuiteManifest.CurrentFormat)
        {
            throw new InvalidDataException(
                $"{path} has format {manifest?.Format}; this quelvo writes format {ReplaySuiteManifest.CurrentFormat}.");
        }

        return manifest with { Entries = manifest.Entries ?? [] };
    }

    public static string ManifestJson(ReplaySuiteManifest manifest) => JsonSerializer.Serialize(manifest, JsonOptions) + "\n";

    /// <summary>The generated files other than <c>suite.json</c>, by path relative to the suite's folder.</summary>
    public static IReadOnlyList<(string Path, string Contents)> ProjectFiles(string quelvoVersion) =>
    [
        ("ReplaySuite.csproj", Csproj),
        ("ReplaySuiteTests.cs", Tests),
        ("Directory.Build.props", DirectoryBuildProps),
        ("Directory.Packages.props", DirectoryPackagesProps),
        ("global.json", GlobalJson),
        (".gitignore", GitIgnore),
        (Path.Combine(".config", "dotnet-tools.json"), ToolManifest(quelvoVersion)),
        ("README.md", Readme),
    ];

    private static string Relative(string root, string path) =>
        Path.GetRelativePath(root, Path.GetFullPath(path)).Replace('\\', '/');

    private static string ToolManifest(string quelvoVersion) => $$"""
        {
          "version": 1,
          "isRoot": true,
          "tools": {
            "quelvo.cli": {
              "version": "{{quelvoVersion}}",
              "commands": [ "quelvo" ],
              "rollForward": false
            }
          }
        }

        """;

    private const string Header = "Generated by quelvo replay-suite (ADR 0198). Emitting again overwrites it; suite.json lists the tests.";

    private static readonly string Csproj = $"""
        <!-- {Header} -->
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <OutputType>Exe</OutputType>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
            <IsPackable>false</IsPackable>
            <IsTestProject>true</IsTestProject>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="xunit.v3" Version="{XunitVersion}" />
            <!-- The tests read suite.json, the recordings and the saved passes from this folder. -->
            <AssemblyMetadata Include="QuelvoSuiteDirectory" Value="$(MSBuildProjectDirectory)" />
          </ItemGroup>
        </Project>

        """;

    private static readonly string DirectoryBuildProps = $"""
        <!-- {Header} -->
        <!-- Stops the build settings of the repository this suite sits in from applying to it. -->
        <Project />

        """;

    private static readonly string DirectoryPackagesProps = $"""
        <!-- {Header} -->
        <!-- The suite pins its own package versions, whatever the repository around it does. -->
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
          </PropertyGroup>
        </Project>

        """;

    private const string GlobalJson = """
        {
          "test": {
            "runner": "Microsoft.Testing.Platform"
          }
        }

        """;

    private const string GitIgnore = """
        # Each run's full result: responses and table rows, as sensitive as the recording.
        results/

        """;

    private static readonly string Tests = $$""""
        // {{Header}}
        using System.Diagnostics;
        using System.Reflection;
        using System.Text.Json;
        using Xunit;
        using Xunit.Sdk;
        using Xunit.v3;

        // Every test replays against the same migrated app and its databases, and each starts where the one before left
        // them: one at a time, in suite.json order.
        [assembly: Parallelization(Mode = ParallelMode.None)]

        namespace Quelvo.ReplaySuite;

        [TestCaseOrderer(typeof(UnorderedTestCaseOrderer))]
        public sealed class ReplaySuiteTests
        {
            private const int NotClean = 3;

            private static readonly string SuiteDirectory = typeof(ReplaySuiteTests).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(a => a.Key == "QuelvoSuiteDirectory").Value!;

            public static TheoryData<string> Entries() => new(Load().Select(e => e.Name));

            [Theory]
            [MemberData(nameof(Entries))]
            public void Migrated_app_matches_the_saved_legacy_pass(string name)
            {
                var entry = Load().Single(e => e.Name == name);
                var url = Environment.GetEnvironmentVariable("{{MigratedUrlVariable}}");
                Assert.False(string.IsNullOrWhiteSpace(url), "Set {{MigratedUrlVariable}} to the migrated app's base URL.");

                List<string> args =
                [
                    "replay", Full(entry.Recording),
                    "--expected", Full(entry.Expected),
                    "--migrated", url!,
                    "--out", Path.Combine(SuiteDirectory, "results", name + ".json"),
                ];
                Optional(args, "--accept", entry.Accept);
                Optional(args, "--sign-in", entry.SignIn);
                Optional(args, "--stubs", entry.Stubs);
                foreach (var variable in entry.MigratedDbEnv ?? [])
                {
                    var connection = Environment.GetEnvironmentVariable(variable);
                    Assert.False(string.IsNullOrWhiteSpace(connection), $"Set {variable} to the migrated app's connection string.");
                    args.AddRange(["--migrated-db", connection!]);
                }

                foreach (var folder in entry.MigratedFiles ?? [])
                {
                    args.AddRange(["--migrated-files", Full(folder)]);
                }

                var (exitCode, output, error) = Quelvo(args);
                if (exitCode == NotClean)
                {
                    Assert.Fail($"The migrated app differs from the saved legacy pass.\n{output}{error}");
                }

                Assert.True(exitCode == 0, $"quelvo replay could not run (exit {exitCode}).\n{error}{output}");
            }

            private static string Full(string path) => Path.GetFullPath(Path.Combine(SuiteDirectory, path));

            private static void Optional(List<string> args, string option, string? path)
            {
                if (path is not null)
                {
                    args.AddRange([option, Full(path)]);
                }
            }

            private static (int ExitCode, string Output, string Error) Quelvo(IEnumerable<string> args)
            {
                // QUELVO_COMMAND points at a quelvo.dll or an executable; otherwise the local tool pinned in .config.
                var command = Environment.GetEnvironmentVariable("{{CommandVariable}}");
                var start = new ProcessStartInfo
                {
                    WorkingDirectory = SuiteDirectory,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                if (string.IsNullOrWhiteSpace(command))
                {
                    start.FileName = Dotnet();
                    start.ArgumentList.Add("tool");
                    start.ArgumentList.Add("run");
                    start.ArgumentList.Add("quelvo");
                }
                else if (command.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    start.FileName = Dotnet();
                    start.ArgumentList.Add(command);
                }
                else
                {
                    start.FileName = command;
                }

                foreach (var arg in args)
                {
                    start.ArgumentList.Add(arg);
                }

                using var process = Process.Start(start)!;
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                return (process.ExitCode, output.Result, error.Result);
            }

            /// <summary>The dotnet that runs these tests, so quelvo gets the same SDK; else the first on PATH.</summary>
            private static string Dotnet()
            {
                var exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
                var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant();
                if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host))
                {
                    return host;
                }

                foreach (var name in new[] { "DOTNET_ROOT_" + arch, "DOTNET_ROOT" })
                {
                    if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } root && File.Exists(Path.Combine(root, exe)))
                    {
                        return Path.Combine(root, exe);
                    }
                }

                return "dotnet";
            }

            private static IReadOnlyList<Entry> Load()
            {
                var path = Path.Combine(SuiteDirectory, "{{ManifestFile}}");
                var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))
                    ?? throw new InvalidDataException($"{path} is empty.");
                if (manifest.Format != {{ReplaySuiteManifest.CurrentFormat}})
                {
                    throw new InvalidDataException($"{path} has format {manifest.Format}; emit the suite again with quelvo replay-suite.");
                }

                return manifest.Entries ?? [];
            }

            private sealed record Manifest(int Format, List<Entry>? Entries);

            private sealed record Entry(
                string Name, string Recording, string Expected, string? Accept, string? SignIn, string? Stubs,
                List<string>? MigratedDbEnv, List<string>? MigratedFiles);
        }

        """";

    private static readonly string Readme = $"""
        # Replay regression suite

        {Header}

        Each test replays one recording against the migrated app and compares it with the legacy app's pass saved from
        that recording (`quelvo replay --save-expected`). The legacy app doesn't need to run. A test fails when the
        migrated app's responses, databases, files, stub calls or sign-ins differ in a way the accept list doesn't
        explain, and its message is quelvo's diff.

        ## Run it

        ```sh
        export {MigratedUrlVariable}=https://localhost:5001/
        dotnet tool restore
        dotnet test
        ```

        Run `dotnet test` in this folder, so its `global.json` picks the test runner. `dotnet run` works too.

        - `{MigratedUrlVariable}`: the migrated app's base URL. Required.
        - The variables `suite.json` names in `migratedDbEnv`: the migrated app's database connection strings, for the
          tests that compare databases.
        - The sign-in profile's password variables, for the tests that sign in.
        - `{CommandVariable}` (optional): a `quelvo.dll` or a `quelvo` executable to run instead of the local tool.

        `dotnet tool restore` installs the `quelvo` version pinned in `.config/dotnet-tools.json`. See quelvo's
        install docs for its package feed.

        ## Before each run

        **Seed the migrated app's databases to the state the legacy app's were in when each pass was saved.** Replay
        resets the databases to where they were at the start of the run, not to the saved pass's starting state. A
        database that starts elsewhere shows up as differences.

        The tests run one at a time, in `suite.json` order, and each starts where the one before left the databases. Each run's full result goes to `results/<name>.json`, which
        is git-ignored: like the recordings and the saved passes, it holds real responses and table rows.

        `suite.json` points at the recordings and saved passes by paths relative to this folder: hand over this folder
        together with them, in the same layout.

        ## Add a test

        ```sh
        quelvo replay-suite <this folder> --recording <folder> --expected <saved pass> [--name <name>]
        ```

        An entry with the same name is replaced.

        """;

    [GeneratedRegex("^[A-Za-z0-9._-]+$")]
    private static partial Regex NamePattern();
}
