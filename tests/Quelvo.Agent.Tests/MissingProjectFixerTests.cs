using Quelvo.Core;

namespace Quelvo.Agent.Tests;

/// <summary>
/// The missing-project solution fixer (ADR 0200, #227): before → after, idempotency, and the inputs it must leave alone.
/// The error is MSBuild's wording, as .NET SDK 10 printed it for a solution that lists a project from a private submodule.
/// </summary>
public class MissingProjectFixerTests
{
    private const string Sln = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Web", "Web\Web.csproj", "{11111111-1111-1111-1111-111111111111}"
        	ProjectSection(ProjectDependencies) = postProject
        		{22222222-2222-2222-2222-222222222222} = {22222222-2222-2222-2222-222222222222}
        	EndProjectSection
        EndProject
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Cas", "..\tools\Cas\Cas.csproj", "{22222222-2222-2222-2222-222222222222}"
        EndProject
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Tools", "Tools", "{33333333-3333-3333-3333-333333333333}"
        EndProject
        Global
        	GlobalSection(ProjectConfigurationPlatforms) = postSolution
        		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.Build.0 = Debug|Any CPU
        		{22222222-2222-2222-2222-222222222222}.Debug|Any CPU.Build.0 = Debug|Any CPU
        	EndGlobalSection
        	GlobalSection(NestedProjects) = preSolution
        		{22222222-2222-2222-2222-222222222222} = {33333333-3333-3333-3333-333333333333}
        	EndGlobalSection
        EndGlobal

        """;

    private const string SlnAfter = """
        Microsoft Visual Studio Solution File, Format Version 12.00
        Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Web", "Web\Web.csproj", "{11111111-1111-1111-1111-111111111111}"
        	ProjectSection(ProjectDependencies) = postProject
        	EndProjectSection
        EndProject
        Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Tools", "Tools", "{33333333-3333-3333-3333-333333333333}"
        EndProject
        Global
        	GlobalSection(ProjectConfigurationPlatforms) = postSolution
        		{11111111-1111-1111-1111-111111111111}.Debug|Any CPU.Build.0 = Debug|Any CPU
        	EndGlobalSection
        	GlobalSection(NestedProjects) = preSolution
        	EndGlobalSection
        EndGlobal

        """;

    private static readonly BuildError NotFound = new("MSB3202", "App.sln", "NuGet.targets", 521,
        "The project file \"../../Gap/tools/Cas/Cas.csproj\" was not found.");

    private static Func<string, bool> Exists(params string[] present) => path => present.Contains(path);

    private static string Fix(string name, string text, Func<string, bool> exists, params BuildError[] errors)
    {
        var output = new MissingProjectFixer().Fix(new Dictionary<string, string> { [name] = text }, errors, exists);
        return output.Changed.TryGetValue(name, out var changed) ? changed : text;
    }

    [Fact]
    public void Takes_the_missing_project_out_of_a_sln_with_its_configurations_nesting_and_dependencies()
    {
        var output = new MissingProjectFixer().Fix(new Dictionary<string, string> { ["App.sln"] = Sln }, [NotFound], Exists("Web/Web.csproj"));

        output.Changed["App.sln"].ShouldBe(SlnAfter);
        output.Fixes.ShouldHaveSingleItem().Summary.ShouldStartWith("removed ../tools/Cas/Cas.csproj from the solution");
    }

    [Fact]
    public void Running_twice_equals_running_once()
    {
        var once = Fix("App.sln", Sln, Exists("Web/Web.csproj"), NotFound);

        Fix("App.sln", once, Exists("Web/Web.csproj"), NotFound).ShouldBe(once);
    }

    [Fact]
    public void Takes_the_missing_project_out_of_an_slnx()
    {
        const string slnx = "<Solution>\n  <Project Path=\"Web/Web.csproj\" />\n  <Folder Name=\"/tools/\">\n    <Project Path=\"../tools/Cas/Cas.csproj\">\n      <Build Project=\"false\" />\n    </Project>\n  </Folder>\n</Solution>\n";
        var error = NotFound with { Project = "App.slnx" };

        Fix("App.slnx", slnx, Exists("Web/Web.csproj"), error)
            .ShouldBe("<Solution>\n  <Project Path=\"Web/Web.csproj\" />\n  <Folder Name=\"/tools/\">\n  </Folder>\n</Solution>\n");
    }

    [Fact]
    public void Leaves_a_listed_project_whose_file_is_there()
    {
        Fix("App.sln", Sln, Exists("Web/Web.csproj", "../tools/Cas/Cas.csproj"), NotFound).ShouldBe(Sln);
    }

    [Fact]
    public void Leaves_the_solution_alone_without_an_MSB3202_for_it()
    {
        Fix("App.sln", Sln, Exists("Web/Web.csproj"), NotFound with { Code = "MSB3644" }).ShouldBe(Sln);
        Fix("App.sln", Sln, Exists("Web/Web.csproj"), NotFound with { Project = "Other.sln" }).ShouldBe(Sln);
        Fix("App.sln", Sln, Exists("Web/Web.csproj"), NotFound with { Message = "The project file \"../../Gap/tools/Sso/Sso.csproj\" was not found." }).ShouldBe(Sln);
    }

    [Fact]
    public async Task The_loop_writes_the_solution_and_logs_the_fix()
    {
        var folder = Directory.CreateTempSubdirectory("quelvo-missing-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "Web"));
            File.WriteAllText(Path.Combine(folder, "Web", "Web.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />\n");
            File.WriteAllText(Path.Combine(folder, "App.sln"), Sln);
            var builds = 0;

            var result = await new BuildFixLoop([]).RunAsync(folder, _ => Task.FromResult(++builds == 1
                ? new BuildAttempt(false, [NotFound])
                : new BuildAttempt(true, [])), TestContext.Current.CancellationToken);

            result.StopReason.ShouldBe(BuildFixLoop.Built);
            result.Fixes.ShouldHaveSingleItem().Fixer.ShouldBe("missing-project");
            File.ReadAllText(Path.Combine(folder, "App.sln")).ShouldBe(SlnAfter);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
