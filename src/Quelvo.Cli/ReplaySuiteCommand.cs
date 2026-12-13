using System.CommandLine;
using System.Reflection;
using Quelvo.Replay;

namespace Quelvo.Cli;

/// <summary>
/// <c>quelvo replay-suite</c> (ADR 0198): writes or updates a replay regression suite, an xUnit project that runs
/// <c>quelvo replay --expected</c> once per saved legacy pass, and adds one recording and its saved pass to it.
/// </summary>
public static class ReplaySuiteCommand
{
    public static Command Build(TextWriter output, TextWriter error)
    {
        var suite = new Argument<string>("suite") { Description = "Folder of the test project to write or update." };
        var recording = new Option<string>("--recording") { Description = "Folder of recorded exchanges the pass was saved from.", Required = true };
        var expected = new Option<string>("--expected") { Description = "The legacy pass saved from it with quelvo replay --save-expected.", Required = true };
        var name = new Option<string>("--name") { Description = "The test's name. Defaults to the recording folder's name. A test of the same name is replaced." };
        var accept = new Option<string>("--accept") { Description = "Accept list of known differences, as for quelvo replay." };
        var signIn = new Option<string>("--sign-in") { Description = "Sign-in profile, as for quelvo replay." };
        var stubs = new Option<string>("--stubs") { Description = "Side-effect stubs profile, as for quelvo replay." };
        var migratedDbEnv = new Option<string[]>("--migrated-db-env")
        {
            Description = "Name of an environment variable that will hold the migrated app's database connection string, in --legacy-db order. Repeat for more.",
        };
        var migratedFiles = new Option<string[]>("--migrated-files")
        {
            Description = "Folder the migrated app writes files to, in --legacy-files order. Repeat for more.",
        };

        var command = new Command("replay-suite", "Write a test project that replays the migrated app against saved legacy passes, to run with dotnet test.");
        command.Arguments.Add(suite);
        command.Options.Add(recording);
        command.Options.Add(expected);
        command.Options.Add(name);
        command.Options.Add(accept);
        command.Options.Add(signIn);
        command.Options.Add(stubs);
        command.Options.Add(migratedDbEnv);
        command.Options.Add(migratedFiles);
        command.SetAction(parseResult =>
        {
            var recordingPath = parseResult.GetValue(recording)!;
            var entry = new ReplaySuiteEntry(
                parseResult.GetValue(name) ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(recordingPath))),
                recordingPath,
                parseResult.GetValue(expected)!)
            {
                Accept = parseResult.GetValue(accept),
                SignIn = parseResult.GetValue(signIn),
                Stubs = parseResult.GetValue(stubs),
                MigratedDbEnv = parseResult.GetValue(migratedDbEnv) ?? [],
                MigratedFiles = parseResult.GetValue(migratedFiles) ?? [],
            };
            return Run(parseResult.GetValue(suite)!, entry, output, error);
        });
        return command;
    }

    public static int Run(string suiteDirectory, ReplaySuiteEntry entry, TextWriter output, TextWriter error)
    {
        var problem = Validate(entry);
        if (problem is not null)
        {
            error.WriteLine(problem);
            return 1;
        }

        bool replaced;
        try
        {
            replaced = ReplaySuite.Emit(suiteDirectory, entry, QuelvoVersion());
        }
        catch (InvalidDataException ex)
        {
            error.WriteLine(ex.Message);
            return 1;
        }

        var count = ReplaySuite.LoadManifest(Path.Combine(suiteDirectory, ReplaySuite.ManifestFile)).Entries.Count;
        output.WriteLine($"{(replaced ? "Replaced" : "Added")} test '{entry.Name}' in {suiteDirectory} ({count} test(s)).");
        output.WriteLine($"Run it: set {ReplaySuite.MigratedUrlVariable} to the migrated app's URL, then dotnet tool restore and dotnet test in that folder.");
        if (entry.MigratedDbEnv.Count > 0)
        {
            output.WriteLine($"  and set {string.Join(", ", entry.MigratedDbEnv)} to its connection string(s).");
        }

        return 0;
    }

    private static string? Validate(ReplaySuiteEntry entry)
    {
        if (!ReplaySuite.IsValidName(entry.Name))
        {
            return $"'{entry.Name}' can't name a test: pass --name with letters, digits, '.', '-' and '_'.";
        }

        if (!Directory.Exists(entry.Recording))
        {
            return $"Recording folder not found: {entry.Recording}";
        }

        if (ReplayCommand.InRecordingFolder(entry.Expected, entry.Recording))
        {
            return "The saved pass is in the recording folder, where every .json file is read as a recorded request: move it out.";
        }

        if (entry.MigratedDbEnv.FirstOrDefault(v => !EnvironmentName(v)) is { } bad)
        {
            return $"'{bad}' is not an environment variable name. Pass the variable's name, never the connection string.";
        }

        try
        {
            ReplayPassFile.Load(entry.Expected);
            if (entry.Accept is not null)
            {
                AcceptList.Load(entry.Accept);
            }

            if (entry.SignIn is not null)
            {
                SignInProfile.Load(entry.SignIn);
            }

            if (entry.Stubs is not null)
            {
                StubProfile.Load(entry.Stubs);
            }
        }
        catch (InvalidDataException ex)
        {
            return ex.Message;
        }

        return entry.MigratedFiles.FirstOrDefault(f => !Directory.Exists(f)) is { } missing
            ? $"Folder not found: {missing}"
            : null;
    }

    private static bool EnvironmentName(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !char.IsAsciiDigit(name[0]);

    /// <summary>The running quelvo's version, without the source revision: the version the suite's tool manifest pins.</summary>
    private static string QuelvoVersion()
    {
        var version = typeof(ReplaySuiteCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? version : version[..plus];
    }
}
