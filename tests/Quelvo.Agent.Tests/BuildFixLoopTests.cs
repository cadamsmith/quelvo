using Quelvo.Core;

namespace Quelvo.Agent.Tests;

/// <summary>The build → fix loop (ADR 0146) on a throwaway folder, with the build faked.</summary>
public sealed class BuildFixLoopTests : IDisposable
{
    private const string Project = "src/App/App.csproj";

    private const string Downgraded = """
        <Project Sdk="Microsoft.NET.Sdk">
          <ItemGroup>
            <PackageReference Include="EntityFramework" Version="6.4.0-preview3" />
          </ItemGroup>
        </Project>
        """;

    private static readonly BuildError Downgrade = new("NU1605", Project, Project, null,
        "Warning As Error: Detected package downgrade: EntityFramework from 6.5.2 to 6.4.0-preview3. Reference the package directly from the project to select a different version.");

    private static readonly BuildError FrameworkOnly = new("NU1701", Project, Project, null,
        "Warning As Error: Package 'Owin 1.0.0' was restored using '.NETFramework,Version=v4.6.1' instead of the project target framework 'net10.0'.");

    private readonly string _folder = Directory.CreateTempSubdirectory("quelvo-buildfix-").FullName;

    public BuildFixLoopTests()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "src", "App"));
        File.WriteAllText(Path.Combine(_folder, "src", "App", "App.csproj"), Downgraded);
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string ProjectText => File.ReadAllText(Path.Combine(_folder, "src", "App", "App.csproj"));

    /// <summary>Answers each build with the next attempt in line, repeating the last one.</summary>
    private static Func<CancellationToken, Task<BuildAttempt>> Builds(params BuildAttempt[] attempts)
    {
        var next = 0;
        return _ => Task.FromResult(attempts[Math.Min(next++, attempts.Length - 1)]);
    }

    private static BuildAttempt Failed(params BuildError[] errors) => new(false, errors);

    private static readonly BuildAttempt Success = new(true, []);

    [Fact]
    public async Task A_build_that_succeeds_first_time_is_built_once_and_nothing_changes()
    {
        var result = await new BuildFixLoop(BuildFixers.Default).RunAsync(_folder, Builds(Success), TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.Built);
        result.Builds.ShouldBe(1);
        result.Fixes.ShouldBeEmpty();
        ProjectText.ShouldBe(Downgraded);
    }

    [Fact]
    public async Task A_fixed_error_is_written_and_the_app_is_built_again()
    {
        var result = await new BuildFixLoop(BuildFixers.Default).RunAsync(_folder, Builds(Failed(Downgrade), Success),
            TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.Built);
        result.Builds.ShouldBe(2);
        result.Fixes.ShouldHaveSingleItem().ShouldBe(new BuildFix("package-downgrade", Project, "EntityFramework 6.4.0-preview3 -> 6.5.2"));
        ProjectText.ShouldBe(Downgraded.Replace("6.4.0-preview3", "6.5.2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Errors_no_fixer_handles_stop_the_loop_after_one_build()
    {
        var result = await new BuildFixLoop(BuildFixers.Default).RunAsync(_folder, Builds(Failed(FrameworkOnly)),
            TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.NoFixerApplies);
        result.Builds.ShouldBe(1);
        result.Last.Errors.ShouldBe([FrameworkOnly]);
        ProjectText.ShouldBe(Downgraded);
    }

    [Fact]
    public async Task Fixes_that_leave_the_errors_as_they_were_stop_the_loop()
    {
        var result = await new BuildFixLoop(BuildFixers.Default).RunAsync(_folder, Builds(Failed(Downgrade, FrameworkOnly), Failed(FrameworkOnly, Downgrade)),
            TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.FixesChangedNothing);
        result.Builds.ShouldBe(2);
        result.Fixes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_build_failure_with_no_error_lines_stops_the_loop()
    {
        var result = await new BuildFixLoop(BuildFixers.Default).RunAsync(_folder, Builds(new BuildAttempt(false, [], "no .sln")),
            TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.NoErrorLines);
        result.Builds.ShouldBe(1);
    }

    /// <summary>Appends one more comment to the project on every call, so every round changes something.</summary>
    private sealed class AlwaysChanges : IBuildFixer
    {
        public string Name => "always";

        public BuildFixerOutput Fix(IReadOnlyDictionary<string, string> projects, IReadOnlyList<BuildError> errors) =>
            new(new Dictionary<string, string> { [Project] = projects[Project] + "<!-- again -->" }, [new BuildFix(Name, Project, "again")]);
    }

    [Fact]
    public async Task The_loop_stops_after_its_round_cap()
    {
        var round = 0;
        var result = await new BuildFixLoop([new AlwaysChanges()], maxRounds: 2).RunAsync(_folder,
            _ => Task.FromResult(Failed(new BuildError("CS0246", Project, "A.cs", ++round, "missing"))), TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.RoundCapReached(2));
        result.Builds.ShouldBe(3);
        result.Fixes.Count.ShouldBe(2);
    }

    /// <summary>A fixer that would silence the error instead of fixing it.</summary>
    private sealed class Silencer(string replacement) : IBuildFixer
    {
        public string Name => "silencer";

        public BuildFixerOutput Fix(IReadOnlyDictionary<string, string> projects, IReadOnlyList<BuildError> errors) =>
            new(new Dictionary<string, string> { [Project] = projects[Project].Replace("<ItemGroup>", replacement, StringComparison.Ordinal) },
                [new BuildFix(Name, Project, "silenced")]);
    }

    [Theory]
    [InlineData("<PropertyGroup><NoWarn>NU1701</NoWarn></PropertyGroup><ItemGroup>")]
    [InlineData("<PropertyGroup><NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup>")]
    [InlineData("<PropertyGroup><WarningsNotAsErrors>NU1701</WarningsNotAsErrors></PropertyGroup><ItemGroup>")]
    public async Task A_change_to_warning_suppression_is_refused(string replacement)
    {
        var result = await new BuildFixLoop([new Silencer(replacement)]).RunAsync(_folder, Builds(Failed(FrameworkOnly)),
            TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.NoFixerApplies);
        result.Fixes.ShouldBeEmpty();
        ProjectText.ShouldBe(Downgraded);
    }

    [Fact]
    public async Task Removing_treat_warnings_as_errors_is_refused()
    {
        const string strict = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n  </PropertyGroup>\n</Project>\n";
        File.WriteAllText(Path.Combine(_folder, "src", "App", "App.csproj"), strict);
        var result = await new BuildFixLoop([new Relaxer()]).RunAsync(_folder, Builds(Failed(FrameworkOnly)), TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.NoFixerApplies);
        ProjectText.ShouldBe(strict);
    }

    private sealed class Relaxer : IBuildFixer
    {
        public string Name => "relaxer";

        public BuildFixerOutput Fix(IReadOnlyDictionary<string, string> projects, IReadOnlyList<BuildError> errors) =>
            new(new Dictionary<string, string> { [Project] = projects[Project].Replace("    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>\n", "", StringComparison.Ordinal) },
                [new BuildFix(Name, Project, "relaxed")]);
    }

    [Fact]
    public void Projects_are_found_outside_bin_and_obj_with_forward_slashes()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "src", "App", "obj"));
        File.WriteAllText(Path.Combine(_folder, "src", "App", "obj", "App.csproj.nuget.g.props"), "<Project />");
        File.WriteAllText(Path.Combine(_folder, "src", "App", "obj", "Copy.csproj"), "<Project />");
        File.WriteAllText(Path.Combine(_folder, "Other.vbproj"), "<Project />");
        File.WriteAllText(Path.Combine(_folder, "Setup.wixproj"), "<Project />");

        BuildFixLoop.LoadProjects(_folder).Keys.ShouldBe(["Other.vbproj", Project]);
    }

    [Fact]
    public void Projects_under_a_wider_root_are_keyed_relative_to_the_app_folder()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "tools", "Contracts"));
        File.WriteAllText(Path.Combine(_folder, "tools", "Contracts", "Contracts.csproj"), "<Project />");

        BuildFixLoop.LoadProjects(Path.Combine(_folder, "src"), _folder).Keys.ShouldBe(["../tools/Contracts/Contracts.csproj", "App/App.csproj"]);
    }

    [Fact]
    public async Task A_project_above_the_app_folder_is_fixed_when_the_root_holds_it()
    {
        var app = Path.Combine(_folder, "src");
        var error = Downgrade with { Project = "App/App.csproj", File = "App/App.csproj" };
        Directory.CreateDirectory(Path.Combine(_folder, "tools"));
        File.Move(Path.Combine(_folder, "src", "App", "App.csproj"), Path.Combine(_folder, "tools", "App.csproj"));
        var above = error with { Project = "../tools/App.csproj", File = "../tools/App.csproj" };

        var result = await new BuildFixLoop(BuildFixers.Default) { ProjectsRoot = _folder }
            .RunAsync(app, Builds(Failed(above), Success), TestContext.Current.CancellationToken);

        result.StopReason.ShouldBe(BuildFixLoop.Built);
        result.Fixes.ShouldNotBeEmpty();
        File.ReadAllText(Path.Combine(_folder, "tools", "App.csproj")).ShouldNotBe(Downgraded);
    }
}
