namespace Quelvo.Codemods.Tests;

public class BinaryFormatterCompatCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "BinaryFormatterCompat");

    private const string ProjectFile = "Heron.Archive.csproj";

    private readonly BinaryFormatterCompatCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(IReadOnlyDictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            result[path] = text!;
        }

        return result;
    }

    private const string Library = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
          </PropertyGroup>
        </Project>
        """;

    private const string WebApp = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
          </PropertyGroup>
          <ItemGroup>
            <ProjectReference Include="..\Heron.Archive\Heron.Archive.csproj" />
          </ItemGroup>
        </Project>
        """;

    private const string Writer = """
        using System.Runtime.Serialization.Formatters.Binary;

        public class Writer
        {
            public void Write(System.IO.Stream s, object o) => new BinaryFormatter().Serialize(s, o);
        }
        """;

    private static ProjectSnapshot Project(string projectText, params (string Path, string Text)[] files) =>
        new("App.csproj", new Dictionary<string, string>(files.Select(f => KeyValuePair.Create(f.Path, f.Text)), StringComparer.Ordinal)
        {
            ["App.csproj"] = projectText,
        });

    private string ProjectAfter(ProjectSnapshot project) =>
        Applied(project.Files, _codemod.Apply(project))[project.ProjectFile];

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.Count.ShouldBe(3);
        changes.Notes[0].ShouldStartWith("System.Runtime.Serialization.Formatters 10.0.16 keeps BinaryFormatter's payload unchanged");
        changes.Notes[1].ShouldStartWith("Snapshots/SnapshotWriter.cs: line 22 deserializes with BinaryFormatter");
        changes.Notes[2].ShouldStartWith("Set <EnableUnsafeBinaryFormatterSerialization>true</EnableUnsafeBinaryFormatterSerialization> in every app");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));
        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("old-style", """<Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><PropertyGroup><TargetFrameworkVersion>v4.8</TargetFrameworkVersion></PropertyGroup></Project>""")]
    [InlineData("still on .NET Framework", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net48</TargetFramework></PropertyGroup></Project>""")]
    [InlineData("on .NET 8", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>""")]
    [InlineData("multi-targeted", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFrameworks>net48;net10.0</TargetFrameworks></PropertyGroup></Project>""")]
    [InlineData("not XML", "<Project")]
    public void Leaves_projects_it_does_not_target_alone(string reason, string projectText)
    {
        var project = Project(projectText, ("Writer.cs", Writer));
        _codemod.CanApply(project).ShouldBeFalse(reason);
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("// BinaryFormatter was removed here")]
    [InlineData("public class Docs { public const string Note = \"BinaryFormatter\"; }")]
    [InlineData("using System.Runtime.Serialization.Formatters.Binary;\npublic class Empty { }")]
    [InlineData("public class Writer { public void Write() => System.Text.Json.JsonSerializer.Serialize(1); }")]
    public void Leaves_code_that_does_not_use_BinaryFormatter_alone(string code)
    {
        var project = Project(Library, ("Writer.cs", code));
        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_an_app_alone_when_nothing_it_references_uses_BinaryFormatter()
    {
        var reference = new ProjectSnapshot("Heron.Archive.csproj", new Dictionary<string, string>
        {
            ["Heron.Archive.csproj"] = Library,
            ["Clock.cs"] = "public class Clock { }",
        });
        var app = Project(WebApp) with { References = [reference] };
        _codemod.CanApply(app).ShouldBeFalse();
    }

    [Fact]
    public void Turns_the_switch_on_in_an_app_that_references_a_project_using_BinaryFormatter()
    {
        var reference = new ProjectSnapshot("Heron.Archive.csproj", new Dictionary<string, string>
        {
            ["Heron.Archive.csproj"] = Library,
            ["Writer.cs"] = Writer,
        });
        var app = Project(WebApp) with { References = [reference] };

        var changes = _codemod.Apply(app);

        changes.Notes.ShouldBeEmpty();
        changes.Files["App.csproj"].ShouldBe("""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <EnableUnsafeBinaryFormatterSerialization>true</EnableUnsafeBinaryFormatterSerialization>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Heron.Archive\Heron.Archive.csproj" />
              </ItemGroup>
            </Project>
            """);
    }

    [Theory]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""")]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>WinExe</OutputType><TargetFramework>net9.0-windows</TargetFramework></PropertyGroup></Project>""")]
    [InlineData("""<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""")]
    public void An_app_that_uses_BinaryFormatter_itself_gets_all_three(string projectText)
    {
        var after = ProjectAfter(Project(projectText, ("Writer.cs", Writer)));

        after.ShouldContain("<NoWarn>$(NoWarn);SYSLIB0011</NoWarn>");
        after.ShouldContain("<PackageReference Include=\"System.Runtime.Serialization.Formatters\" Version=\"10.0.16\" />");
        after.ShouldContain("<EnableUnsafeBinaryFormatterSerialization>true</EnableUnsafeBinaryFormatterSerialization>");
    }

    [Fact]
    public void Notes_an_app_that_turns_the_switch_off_and_leaves_it()
    {
        const string projectText = """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <NoWarn>$(NoWarn);SYSLIB0011</NoWarn>
                <EnableUnsafeBinaryFormatterSerialization>false</EnableUnsafeBinaryFormatterSerialization>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="System.Runtime.Serialization.Formatters" Version="10.0.16" />
              </ItemGroup>
            </Project>
            """;
        var changes = _codemod.Apply(Project(projectText, ("Writer.cs", Writer)));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldContain(n => n.StartsWith("App.csproj sets EnableUnsafeBinaryFormatterSerialization to \"false\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<NoWarn>$(NoWarn);CS1591</NoWarn>", "<NoWarn>$(NoWarn);CS1591;SYSLIB0011</NoWarn>")]
    [InlineData("<NoWarn></NoWarn>", "<NoWarn>$(NoWarn);SYSLIB0011</NoWarn>")]
    [InlineData("<NoWarn>CS1591;</NoWarn>", "<NoWarn>CS1591;SYSLIB0011</NoWarn>")]
    [InlineData("<NoWarn>CS1591,syslib0011</NoWarn>", "<NoWarn>CS1591,syslib0011</NoWarn>")]
    public void Merges_into_an_existing_NoWarn(string noWarn, string expected)
    {
        var projectText = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                {noWarn}
              </PropertyGroup>
            </Project>
            """;
        var after = ProjectAfter(Project(projectText, ("Writer.cs", Writer)));

        after.ShouldContain(expected);
        after.Split("<NoWarn>").Length.ShouldBe(2);
    }

    [Fact]
    public void Leaves_a_conditional_NoWarn_that_extends_the_list_alone()
    {
        const string projectText = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <PropertyGroup Condition=" '$(Configuration)' == 'Debug' ">
                <NoWarn>$(NoWarn);CS1591</NoWarn>
              </PropertyGroup>
            </Project>
            """;
        var after = ProjectAfter(Project(projectText, ("Writer.cs", Writer)));

        after.ShouldContain("<NoWarn>$(NoWarn);CS1591</NoWarn>");
        after.ShouldContain("""
                <TargetFramework>net10.0</TargetFramework>
                <NoWarn>$(NoWarn);SYSLIB0011</NoWarn>
              </PropertyGroup>
            """);
    }

    [Fact]
    public void Keeps_CRLF_line_endings()
    {
        var projectText = Library.Replace("\n", "\r\n", StringComparison.Ordinal);
        var after = ProjectAfter(Project(projectText, ("Writer.cs", Writer)));

        after.Replace("\r\n", "", StringComparison.Ordinal).ShouldNotContain("\n");
        after.ShouldContain("<NoWarn>$(NoWarn);SYSLIB0011</NoWarn>\r\n");
    }

    [Fact]
    public void Does_not_add_the_package_twice_when_it_is_referenced_by_Update()
    {
        const string projectText = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Update="System.Runtime.Serialization.Formatters" Version="10.0.14" />
              </ItemGroup>
            </Project>
            """;
        ProjectAfter(Project(projectText, ("Writer.cs", Writer))).Split("System.Runtime.Serialization.Formatters").Length.ShouldBe(2);
    }

    [Fact]
    public void Pipeline_gives_each_project_its_direct_references()
    {
        var tree = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Heron.Archive/Heron.Archive.csproj"] = Library,
            ["Heron.Archive/Writer.cs"] = Writer,
            ["web/Heron.Web/Heron.Web.csproj"] = WebApp.Replace(@"..\Heron.Archive", @"..\..\heron.archive", StringComparison.Ordinal),
            ["Heron.Tools/Heron.Tools.csproj"] = """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                  <ItemGroup><ProjectReference Include="$(SolutionDir)Heron.Archive\Heron.Archive.csproj" /></ItemGroup>
                </Project>
                """,
        };

        var run = CodemodPipeline.Run(tree, [CodemodStep.Of(_codemod)]);

        run.Failures.ShouldBeEmpty();
        run.Tree["Heron.Archive/Heron.Archive.csproj"].ShouldContain("SYSLIB0011");
        // Resolved through "..", backslashes and a difference in case.
        run.Tree["web/Heron.Web/Heron.Web.csproj"].ShouldContain("<EnableUnsafeBinaryFormatterSerialization>true</EnableUnsafeBinaryFormatterSerialization>");
        // A reference through an MSBuild property is not followed.
        run.Tree["Heron.Tools/Heron.Tools.csproj"].ShouldBe(tree["Heron.Tools/Heron.Tools.csproj"]);
    }
}
