using System.CommandLine;
using Microsoft.Data.SqlClient;
using Quelvo.Replay;

namespace Quelvo.Cli;

/// <summary>
/// <c>quelvo replay</c> (ADR 0029): replays a recording folder against the legacy and the migrated app and prints the
/// diff. With databases, each target's databases are reset to a baseline taken at the start of the run, and their end
/// states are compared.
/// </summary>
public static class ReplayCommand
{
    /// <summary>Exit code when the run finished but the result is not clean.</summary>
    public const int NotCleanExitCode = 3;

    public static Command Build(TextWriter output, TextWriter error)
    {
        var recording = new Argument<string>("recording") { Description = "Folder of recorded exchanges (one JSON file each)." };
        var legacy = new Option<string>("--legacy") { Description = "Base URL of the running legacy app." };
        var migrated = new Option<string>("--migrated") { Description = "Base URL of the running migrated app." };
        var legacyDb = new Option<string[]>("--legacy-db")
        {
            Description = "SQL Server connection string of a database the legacy app writes to (Initial Catalog names it). Repeat for more.",
        };
        var migratedDb = new Option<string[]>("--migrated-db")
        {
            Description = "SQL Server connection string of a database the migrated app writes to, in the same order as --legacy-db.",
        };
        var legacyFiles = new Option<string[]>("--legacy-files")
        {
            Description = "Folder the legacy app writes files to (exports, uploads). Read before and after its pass; what it added, changed or removed is compared. Repeat for more.",
        };
        var migratedFiles = new Option<string[]>("--migrated-files")
        {
            Description = "Folder the migrated app writes files to, in the same order as --legacy-files.",
        };
        var outFile = new Option<string>("--out") { Description = "Also write the full result, with every response, as JSON to this file." };
        var accept = new Option<string>("--accept")
        {
            Description = "JSON file of known differences to accept, each with a reason. Accepted differences are listed but do not make the result unclean.",
        };

        var signIn = new Option<string>("--sign-in")
        {
            Description = "JSON file naming the login form and test accounts to sign in with on each target. Passwords and the recorder's hash key come from environment variables it names.",
        };

        var stubs = new Option<string>("--stubs")
        {
            Description = "JSON file of side-effect stubs to run: an HTTP stub with canned answers for the services the apps call, and an SMTP stub. Both apps must be configured to call them; what each app sent is compared.",
        };

        var saveExpected = new Option<string>("--save-expected")
        {
            Description = "Save the legacy app's pass (responses, database end state, files, stub calls) to this file, as the expected results of later runs. Without --migrated, only the legacy app is replayed.",
        };

        var expected = new Option<string>("--expected")
        {
            Description = "Compare the migrated app against expected results saved with --save-expected, in place of a running legacy app.",
        };

        var command = new Command("replay", "Replay recorded traffic against the legacy and migrated apps and diff them.");
        command.Arguments.Add(recording);
        command.Options.Add(legacy);
        command.Options.Add(migrated);
        command.Options.Add(legacyDb);
        command.Options.Add(migratedDb);
        command.Options.Add(legacyFiles);
        command.Options.Add(migratedFiles);
        command.Options.Add(outFile);
        command.Options.Add(accept);
        command.Options.Add(signIn);
        command.Options.Add(stubs);
        command.Options.Add(saveExpected);
        command.Options.Add(expected);
        command.SetAction(parseResult =>
        {
            var options = new ReplayOptions(
                parseResult.GetValue(recording)!,
                parseResult.GetValue(legacy),
                parseResult.GetValue(migrated),
                parseResult.GetValue(legacyDb) ?? [],
                parseResult.GetValue(migratedDb) ?? [],
                parseResult.GetValue(outFile),
                parseResult.GetValue(accept),
                parseResult.GetValue(signIn),
                parseResult.GetValue(stubs))
            {
                LegacyFiles = parseResult.GetValue(legacyFiles) ?? [],
                MigratedFiles = parseResult.GetValue(migratedFiles) ?? [],
                SaveExpected = parseResult.GetValue(saveExpected),
                Expected = parseResult.GetValue(expected),
            };
            return RunAsync(options, output, error).GetAwaiter().GetResult();
        });
        return command;
    }

    public sealed record ReplayOptions(
        string Recording,
        string? Legacy,
        string? Migrated,
        IReadOnlyList<string> LegacyDb,
        IReadOnlyList<string> MigratedDb,
        string? Out,
        string? Accept = null,
        string? SignIn = null,
        string? Stubs = null)
    {
        /// <summary>Folders the legacy app writes files to (ADR 0072).</summary>
        public IReadOnlyList<string> LegacyFiles { get; init; } = [];

        /// <summary>Folders the migrated app writes files to, paired with <see cref="LegacyFiles"/> by position.</summary>
        public IReadOnlyList<string> MigratedFiles { get; init; } = [];

        /// <summary>Where to save the legacy app's pass as expected results (ADR 0197).</summary>
        public string? SaveExpected { get; init; }

        /// <summary>Expected results to compare the migrated app against, in place of the legacy app (ADR 0197).</summary>
        public string? Expected { get; init; }
    }

    public static async Task<int> RunAsync(ReplayOptions options, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        var problem = Validate(options, out var legacyTarget, out var migratedTarget, out var legacyDbs, out var migratedDbs);
        if (problem is not null)
        {
            error.WriteLine(problem);
            return 1;
        }

        ReplayPass? expectedPass = null;
        if (options.Expected is not null)
        {
            try
            {
                expectedPass = ReplayPassFile.Load(options.Expected);
            }
            catch (InvalidDataException ex)
            {
                error.WriteLine(ex.Message);
                return 1;
            }
        }

        AcceptList? acceptList = null;
        if (options.Accept is not null)
        {
            try
            {
                acceptList = AcceptList.Load(options.Accept);
            }
            catch (InvalidDataException ex)
            {
                error.WriteLine(ex.Message);
                return 1;
            }
        }

        SignInProfile? signInProfile = null;
        if (options.SignIn is not null)
        {
            try
            {
                signInProfile = SignInProfile.Load(options.SignIn);
            }
            catch (InvalidDataException ex)
            {
                error.WriteLine(ex.Message);
                return 1;
            }
        }

        StubProfile? stubProfile = null;
        if (options.Stubs is not null)
        {
            try
            {
                stubProfile = StubProfile.Load(options.Stubs);
            }
            catch (InvalidDataException ex)
            {
                error.WriteLine(ex.Message);
                return 1;
            }
        }

        IReadOnlyList<Quelvo.Recording.RecordedExchange> exchanges;
        try
        {
            exchanges = RecordingLoader.LoadDirectory(options.Recording);
        }
        catch (Exception ex) when (ex is DirectoryNotFoundException or InvalidDataException or IOException)
        {
            error.WriteLine(ex.Message);
            return 1;
        }

        var withDatabases = legacyDbs.Count > 0 || migratedDbs.Count > 0;
        var databases = new Dictionary<string, IReadOnlyList<SqlServerDatabase>>();
        if (legacyTarget is not null)
        {
            databases[legacyTarget.Name] = legacyDbs;
        }

        if (migratedTarget is not null)
        {
            databases[migratedTarget.Name] = migratedDbs;
        }

        var resetter = withDatabases ? new SqlServerSnapshotResetter(databases) : null;
        List<ISideEffectStub> stubList = [];
        if (stubProfile?.Http is { } http)
        {
            stubList.Add(new HttpStubServer(http));
        }

        if (stubProfile?.Smtp is { } smtp)
        {
            stubList.Add(new SmtpStubServer(smtp));
        }

        var sideEffects = stubProfile is null ? null : new SideEffectLog();
        var runner = new HttpReplayRunner(
            NormalizingDiffEngine.CreateDefault(legacyTarget?.BaseAddress, migratedTarget?.BaseAddress, exchanges, expectedPass),
            (IStateResetter?)resetter ?? new NoOpStateResetter())
        {
            DatabaseCapture = withDatabases ? new SqlServerStateCapture(databases) : null,
            SignIn = signInProfile,
            SideEffects = sideEffects,
            Files = options.LegacyFiles.Count > 0 || options.MigratedFiles.Count > 0
                ? new FileFolders(options.LegacyFiles.Select(Path.GetFullPath).ToList(), options.MigratedFiles.Select(Path.GetFullPath).ToList())
                : null,
        };

        output.WriteLine($"Replaying {exchanges.Count} recorded exchanges from {options.Recording}");
        if (expectedPass is not null)
        {
            output.WriteLine(
                $"  expected: {options.Expected} ({expectedPass.Exchanges.Count} responses from {expectedPass.Target.BaseAddress}, saved {expectedPass.StartedAt:yyyy-MM-dd HH:mm zzz})");
        }

        if (legacyTarget is not null)
        {
            output.WriteLine($"  legacy:   {legacyTarget.BaseAddress}");
        }

        if (migratedTarget is not null)
        {
            output.WriteLine($"  migrated: {migratedTarget.BaseAddress}");
        }

        var dbCount = Math.Max(legacyDbs.Count, migratedDbs.Count);
        output.WriteLine(withDatabases
            ? $"  state:    {dbCount} database(s) per target, reset to a snapshot taken now before each pass"
            : "  state:    not reset (no --legacy-db/--migrated-db): later requests see what earlier passes wrote");
        if (expectedPass is not null && expectedPass.Database is not null && migratedDbs.Count == 0)
        {
            output.WriteLine("            the expected results hold database state, but without --migrated-db it is not compared");
        }

        var folderCount = Math.Max(options.LegacyFiles.Count, options.MigratedFiles.Count);
        output.WriteLine(folderCount > 0
            ? $"  files:    {folderCount} folder(s) per target, read before and after each pass"
            : "  files:    not compared (no --legacy-files/--migrated-files)");
        if (acceptList is not null)
        {
            output.WriteLine($"  accept:   {acceptList.Rules.Count} rule(s) from {options.Accept}");
        }

        if (signInProfile is not null)
        {
            output.WriteLine($"  sign-in:  {signInProfile.Users.Count} test account(s) from {options.SignIn}, at {signInProfile.LoginPath}");
        }

        RunOutcome? outcome;
        var started = new List<ISideEffectStub>();
        try
        {
            foreach (var stub in stubList)
            {
                try
                {
                    await stub.StartAsync(sideEffects!, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or InvalidOperationException)
                {
                    error.WriteLine($"The {stub.Name} stub could not listen on {stub.Address}: {ex.Message}");
                    return 1;
                }

                started.Add(stub);
            }

            if (stubProfile is not null)
            {
                var routes = stubProfile.Http is null ? "" : $" ({stubProfile.Http.Routes.Count} route(s))";
                output.WriteLine($"  stubs:    {string.Join(", ", started.Select(s => $"{s.Name} at {s.Address}"))}{routes}, from {options.Stubs}");
            }

            output.WriteLine();
            outcome = await RunWithStateAsync(
                () => RunAsync(runner, exchanges, legacyTarget, migratedTarget, expectedPass, options.SaveExpected, cancellationToken),
                resetter, error, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (var stub in started)
            {
                await stub.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (outcome is null)
        {
            return 1;
        }

        if (outcome.Saved is { } pass)
        {
            output.WriteLine(outcome.WasSaved
                ? $"Expected results ({pass.Exchanges.Count} responses) saved to {options.SaveExpected}"
                : $"Expected results NOT saved: the legacy pass had a request without a response or a failed sign-in");
        }

        if (outcome.Result is not { } result)
        {
            // Only the legacy pass ran, to save it: the run is good when every request and sign-in got its answer.
            pass = outcome.Saved!;
            var errors = pass.Exchanges.Count(e => e.Response.Error is not null);
            var failedSignIns = pass.SignIns.Count(s => !s.Succeeded);
            output.WriteLine($"  skipped: {pass.Skipped.Count}; without a response: {errors}; failed sign-ins: {failedSignIns}");
            output.WriteLine(pass.Database is null ? "  databases: not saved (no --legacy-db)" : $"  databases: {pass.Database.Databases.Count} saved");
            return outcome.WasSaved ? 0 : NotCleanExitCode;
        }

        IReadOnlyList<AcceptRuleUse> uses = [];
        if (acceptList is not null)
        {
            (result, uses) = acceptList.Apply(result);
        }

        ReplayOutput.WriteText(result, output, uses);
        if (options.Out is not null)
        {
            ReplayOutput.WriteJsonFile(result, options.Out);
            output.WriteLine($"Full result written to {options.Out}");
        }

        return result.Clean ? 0 : NotCleanExitCode;
    }

    /// <summary>
    /// What a run produced: the comparison, the legacy pass saved as expected results, or both (ADR 0197).
    /// </summary>
    private sealed record RunOutcome(ReplayResult? Result, ReplayPass? Saved)
    {
        /// <summary>False when the legacy pass had a request without a response or a failed sign-in.</summary>
        public bool WasSaved { get; init; }
    }

    /// <summary>
    /// The run the options ask for: both apps live; the legacy app saved, then the migrated app compared against it;
    /// the legacy app only, saved; or the migrated app against saved expected results.
    /// </summary>
    private static async Task<RunOutcome> RunAsync(
        HttpReplayRunner runner,
        IReadOnlyList<Quelvo.Recording.RecordedExchange> exchanges,
        ReplayTarget? legacyTarget,
        ReplayTarget? migratedTarget,
        ReplayPass? expectedPass,
        string? saveExpected,
        CancellationToken cancellationToken)
    {
        if (expectedPass is not null)
        {
            return new RunOutcome(await runner.RunAgainstAsync(exchanges, expectedPass, migratedTarget!, cancellationToken).ConfigureAwait(false), null);
        }

        if (saveExpected is null)
        {
            return new RunOutcome(await runner.RunAsync(exchanges, legacyTarget!, migratedTarget!, cancellationToken).ConfigureAwait(false), null);
        }

        var saved = await runner.RunPassAsync(exchanges, legacyTarget!, runner.Files?.Legacy, cancellationToken).ConfigureAwait(false);

        // A pass with a request that got no answer, or a failed sign-in, would make every later run unclean.
        var saveable = saved.Exchanges.Count > 0
            && saved.Exchanges.All(e => e.Response.Error is null) && saved.SignIns.All(s => s.Succeeded);
        if (saveable)
        {
            ReplayPassFile.Save(saved, saveExpected);
        }

        var result = migratedTarget is null
            ? null
            : await runner.RunAgainstAsync(exchanges, saved, migratedTarget, cancellationToken).ConfigureAwait(false);
        return new RunOutcome(result, saved) { WasSaved = saveable };
    }

    /// <summary>Runs the replay between taking and dropping the database baseline. Null when it stopped on an error.</summary>
    private static async Task<RunOutcome?> RunWithStateAsync(
        Func<Task<RunOutcome>> run,
        SqlServerSnapshotResetter? resetter,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        try
        {
            if (resetter is not null)
            {
                await resetter.CreateBaselineAsync(cancellationToken).ConfigureAwait(false);
            }

            try
            {
                return await run().ConfigureAwait(false);
            }
            finally
            {
                if (resetter is not null)
                {
                    // Leave the databases as the last pass left them, without the baseline snapshot.
                    await resetter.DropBaselineAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or SqlException or InvalidOperationException)
        {
            error.WriteLine($"Replay stopped: {ex.Message}");
            return null;
        }
    }

    private static string? Validate(
        ReplayOptions options,
        out ReplayTarget? legacy,
        out ReplayTarget? migrated,
        out IReadOnlyList<SqlServerDatabase> legacyDbs,
        out IReadOnlyList<SqlServerDatabase> migratedDbs)
    {
        legacy = null;
        migrated = null;
        legacyDbs = [];
        migratedDbs = [];

        string? problem;
        if (options.SaveExpected is not null && InRecordingFolder(options.SaveExpected, options.Recording))
        {
            return "Save the expected results outside the recording folder: every .json file in it is read as a recorded request.";
        }

        if (options.Expected is not null)
        {
            // The expected results stand for the legacy app: nothing of the legacy side may be given (ADR 0197).
            if (options.Legacy is not null || options.SaveExpected is not null || options.LegacyDb.Count > 0 || options.LegacyFiles.Count > 0)
            {
                return "--expected stands for the legacy app: leave out --legacy, --legacy-db, --legacy-files and --save-expected.";
            }

            if (!TryTarget("migrated", options.Migrated, out migrated, out problem))
            {
                return problem;
            }

            return ParseDatabases([options.MigratedDb], out migratedDbs, out _);
        }

        if (!TryTarget("legacy", options.Legacy, out legacy, out problem))
        {
            return problem;
        }

        if (options.SaveExpected is not null && options.Migrated is null)
        {
            // The legacy app alone, to save its pass.
            if (options.MigratedDb.Count > 0 || options.MigratedFiles.Count > 0 || options.Out is not null)
            {
                return "Without --migrated nothing is compared: leave out --migrated-db, --migrated-files and --out.";
            }

            return ParseDatabases([options.LegacyDb], out legacyDbs, out _);
        }

        if (!TryTarget("migrated", options.Migrated, out migrated, out problem))
        {
            return problem;
        }

        if (options.LegacyFiles.Count != options.MigratedFiles.Count)
        {
            return $"Give as many --migrated-files as --legacy-files ({options.LegacyFiles.Count} and {options.MigratedFiles.Count}): folders are compared in pairs, by position.";
        }

        if (options.LegacyDb.Count != options.MigratedDb.Count)
        {
            return $"Give as many --migrated-db as --legacy-db ({options.LegacyDb.Count} and {options.MigratedDb.Count}): databases are compared in pairs, by position.";
        }

        return ParseDatabases([options.LegacyDb, options.MigratedDb], out legacyDbs, out migratedDbs);
    }

    /// <summary>Parses one or two lists of connection strings; the second result is empty when one list is given.</summary>
    private static string? ParseDatabases(
        IReadOnlyList<string>[] lists, out IReadOnlyList<SqlServerDatabase> first, out IReadOnlyList<SqlServerDatabase> second)
    {
        first = [];
        second = [];
        var parsed = new List<SqlServerDatabase>[lists.Length];
        for (var i = 0; i < lists.Length; i++)
        {
            parsed[i] = [];
            foreach (var connectionString in lists[i])
            {
                if (!TryDatabase(connectionString, out var database, out var problem))
                {
                    return problem;
                }

                parsed[i].Add(database!);
            }
        }

        first = parsed[0];
        second = lists.Length > 1 ? parsed[1] : [];
        return null;
    }

    internal static bool InRecordingFolder(string file, string recording) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(file)) ?? ""),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(recording)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool TryTarget(string name, string? url, out ReplayTarget? target, out string? problem)
    {
        target = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            problem = $"--{name} is required: the base URL of the running {name} app.";
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            problem = $"--{name} must be an absolute http or https URL: {url}";
            return false;
        }

        target = new ReplayTarget(name, uri);
        problem = null;
        return true;
    }

    private static bool TryDatabase(string connectionString, out SqlServerDatabase? database, out string? problem)
    {
        database = null;
        SqlConnectionStringBuilder builder;
        try
        {
            builder = new SqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
        {
            // Never echo the connection string: it may hold a password.
            problem = $"A database connection string could not be read: {ex.Message}";
            return false;
        }

        if (string.IsNullOrWhiteSpace(builder.InitialCatalog))
        {
            problem = $"A database connection string has no Initial Catalog (server {builder.DataSource}): it must name the database.";
            return false;
        }

        database = new SqlServerDatabase(connectionString, builder.InitialCatalog);
        problem = null;
        return true;
    }
}
