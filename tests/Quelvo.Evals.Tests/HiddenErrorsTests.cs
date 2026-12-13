using Quelvo.Core;

namespace Quelvo.Evals.Tests;

/// <summary>
/// The errors <c>dotnet build</c> doesn't show (ADR 0199), from a real build and a real Roslyn compile of a small
/// solution: a library with a declaration error and a method-body error, and an app behind it with an error of its own.
/// No packages, so no network.
/// </summary>
public sealed class HiddenErrorsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("quelvo-hidden-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string path, string text)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static string Project(string reference = "") => $"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
          </PropertyGroup>
          {reference}
        </Project>
        """;

    [Fact]
    public async Task Compiles_the_projects_behind_a_failed_one_and_the_method_bodies_csc_skipped()
    {
        Write("App.slnx", "<Solution>\n  <Project Path=\"Lib/Lib.csproj\" />\n  <Project Path=\"Web/Web.csproj\" />\n  <Project Path=\"Tools/Tools.csproj\" />\n</Solution>\n");
        Write("Lib/Lib.csproj", Project());
        Write("Lib/Broken.cs", "namespace Lib;\n\npublic class Broken : MissingBase\n{\n    public int Count() => NotThere();\n}\n");
        Write("Web/Web.csproj", Project("<ItemGroup><ProjectReference Include=\"../Lib/Lib.csproj\" /></ItemGroup>"));
        Write("Web/Home.cs", "namespace Web;\n\npublic class Home\n{\n    public Lib.Broken Item = new();\n    public string Name => Unknown.Value;\n}\n");
        Write("Tools/Tools.csproj", Project());
        Write("Tools/Tool.cs", "namespace Tools;\n\npublic class Tool { }\n");
        var build = await new DotnetBuilder().BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);
        build.Errors.Select(e => (e.Project, e.Code)).ShouldBe([("Lib/Lib.csproj", "CS0246")]);

        var hidden = await new RoslynHiddenErrorCompiler().CompileAsync(_root, build.Errors, TestContext.Current.CancellationToken);

        hidden.NotLoaded.ShouldBeEmpty();
        hidden.Projects.ShouldBe(1);
        hidden.CheckedErrors.ShouldBe(1);
        hidden.MatchedErrors.ShouldBe(1);
        hidden.ExtraErrors.ShouldBe(1);
        hidden.Groups.ShouldBe(
        [
            new HiddenErrorGroup("CS0103", "The name 'NotThere' does not exist in the current context", 1, 0),
            new HiddenErrorGroup("CS0103", "The name 'Unknown' does not exist in the current context", 1, 0),
        ]);
        hidden.Total.ShouldBe(2);

        // A multi-targeted project's errors name it with its target framework; they still match.
        var suffixed = build.Errors.Select(e => e with { Project = e.Project + "::TargetFramework=net10.0" }).ToList();
        var again = await new RoslynHiddenErrorCompiler().CompileAsync(_root, suffixed, TestContext.Current.CancellationToken);
        again.MatchedErrors.ShouldBe(1);
        again.Projects.ShouldBe(1);
    }

    [Fact]
    public async Task Compiles_a_project_that_two_solutions_list_once()
    {
        // #59: SmartStore's two solutions both list its web projects.
        Write("App.slnx", "<Solution>\n  <Project Path=\"Lib/Lib.csproj\" />\n  <Project Path=\"Web/Web.csproj\" />\n</Solution>\n");
        Write("App.Minimal.slnx", "<Solution>\n  <Project Path=\"Lib/Lib.csproj\" />\n  <Project Path=\"Web/Web.csproj\" />\n</Solution>\n");
        Write("Lib/Lib.csproj", Project());
        Write("Lib/Broken.cs", "namespace Lib;\n\npublic class Broken : MissingBase { }\n");
        Write("Web/Web.csproj", Project("<ItemGroup><ProjectReference Include=\"../Lib/Lib.csproj\" /></ItemGroup>"));
        Write("Web/Home.cs", "namespace Web;\n\npublic class Home\n{\n    public Lib.Broken Item = new();\n    public string Name => Unknown.Value;\n}\n");
        var build = await new DotnetBuilder().BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);

        var hidden = await new RoslynHiddenErrorCompiler().CompileAsync(_root, build.Errors, TestContext.Current.CancellationToken);

        hidden.Projects.ShouldBe(1);
        hidden.Groups.ShouldBe([new HiddenErrorGroup("CS0103", "The name 'Unknown' does not exist in the current context", 1, 0)]);
    }

    [Fact]
    public async Task Lists_a_project_without_a_core_library_and_counts_test_projects_apart()
    {
        Write("App.slnx", "<Solution>\n  <Project Path=\"Lib/Lib.csproj\" />\n  <Project Path=\"Old/Old.csproj\" />\n  <Project Path=\"Lib.Tests/Lib.Tests.csproj\" />\n</Solution>\n");
        Write("Lib/Lib.csproj", Project());
        Write("Lib/Broken.cs", "namespace Lib;\n\npublic class Broken : MissingBase { }\n");
        // No core library at all, as a .NET Framework project has on a machine without its reference assemblies.
        Write("Old/Old.csproj", Project("<PropertyGroup><NoStdLib>true</NoStdLib><DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences></PropertyGroup><ItemGroup><ProjectReference Include=\"../Lib/Lib.csproj\" /></ItemGroup>"));
        Write("Old/Old.cs", "namespace Old;\n\npublic class Old { }\n");
        Write("Lib.Tests/Lib.Tests.csproj", Project("<ItemGroup><ProjectReference Include=\"../Lib/Lib.csproj\" /></ItemGroup>"));
        Write("Lib.Tests/BrokenTests.cs", "namespace Lib.Tests;\n\npublic class BrokenTests\n{\n    public void Works() => Assert.True(true);\n}\n");
        var build = await new DotnetBuilder().BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);

        var hidden = await new RoslynHiddenErrorCompiler().CompileAsync(_root, build.Errors, TestContext.Current.CancellationToken);

        hidden.NotLoaded.ShouldBe(["Old/Old.csproj: no framework reference assemblies here (CS0518)"]);
        hidden.Projects.ShouldBe(1);
        hidden.Groups.ShouldBe([new HiddenErrorGroup("CS0103", "The name 'Assert' does not exist in the current context", 1, 1)]);
    }

    [Fact]
    public void Lists_the_projects_of_a_sln_and_an_slnx()
    {
        Write("A.sln", "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Lib\", \"src\\Lib\\Lib.csproj\", \"{11111111-1111-1111-1111-111111111111}\"\nEndProject\n");
        Write("B.slnx", "<Solution>\n  <Project Path=\"src/Web/Web.csproj\" />\n</Solution>\n");

        RoslynHiddenErrorCompiler.ListedProjects(Path.Combine(_root, "A.sln")).ShouldBe([Path.GetFullPath(Path.Combine(_root, "src/Lib/Lib.csproj"))]);
        RoslynHiddenErrorCompiler.ListedProjects(Path.Combine(_root, "B.slnx")).ShouldBe([Path.GetFullPath(Path.Combine(_root, "src/Web/Web.csproj"))]);
    }

    [Fact]
    public void Failure_groups_count_hidden_errors_only_when_asked()
    {
        var shared = new BuildError("CS0246", "Lib/Lib.csproj", "Lib/A.cs", 1, "The type or namespace name 'HttpContextBase' could not be found");
        RunResult Result(string name, bool hiddenOnly) => new(name, false, false, false, 0, 1)
        {
            BuildErrors = hiddenOnly ? [] : [shared],
            Hidden = hiddenOnly ? new HiddenCompile(1, [new HiddenErrorGroup(shared.Code, shared.Message, 3, 0)], 0, 0, 0) : null,
        };
        var summary = new EvalRunSummary(2, 0, 0, [new EvalScore("a", false, Result("a", false)), new EvalScore("b", false, Result("b", true))]);

        EvalComparison.Groups(summary).ShouldHaveSingleItem().Entries.ShouldBe(["a"]);
        var deep = EvalComparison.Groups(summary, includeHidden: true).ShouldHaveSingleItem();
        deep.Entries.ShouldBe(["a", "b"]);
        deep.Occurrences.ShouldBe(4);
    }

    [Theory]
    [InlineData("The type 'HtmlHelper<>' is defined in an assembly that is not referenced. You must add a reference to assembly 'System.Web.Mvc, Version=5.2.3.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35'.", "System.Web.Mvc")]
    [InlineData("The type 'Page' is defined in an assembly that is not referenced. You must add a reference to assembly 'System.Web'.", "System.Web")]
    [InlineData("Something else", "")]
    public void Reads_the_assembly_a_CS0012_needs(string message, string assembly)
    {
        RoslynHiddenErrorCompiler.NeededAssembly(message).ShouldBe(assembly);
    }
}
