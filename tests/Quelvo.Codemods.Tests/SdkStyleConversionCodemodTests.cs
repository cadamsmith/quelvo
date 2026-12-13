namespace Quelvo.Codemods.Tests;

public class SdkStyleConversionCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SdkStyleConversion");

    private readonly SdkStyleConversionCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(Dictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            if (text is null)
            {
                result.Remove(path);
            }
            else
            {
                result[path] = text;
            }
        }

        return result;
    }

    private static ProjectSnapshot Project(string csproj, params (string Path, string Text)[] files) =>
        new("App.csproj", new Dictionary<string, string>(files.Select(f => KeyValuePair.Create(f.Path, f.Text))) { ["App.csproj"] = csproj });

    private static string OldStyle(string items, string properties = "") => $"""
        <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
          <PropertyGroup>
            <TargetFrameworkVersion>v4.8</TargetFrameworkVersion>{properties}
          </PropertyGroup>
          <ItemGroup>{items}</ItemGroup>
        </Project>
        """;

    [Fact]
    public void Converts_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }
    }

    [Fact]
    public void Notes_what_a_person_should_check()
    {
        var changes = _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", Folder("before")));

        changes.Notes.ShouldBe(
        [
            "Microsoft.Net.Compilers is dropped: it replaces the SDK's compiler with an older one the SDK cannot run.",
            @"1 .cs file(s) on disk were not compiled by the old project and are excluded: Old\LegacyPlantsController.cs. Delete them if they are dead code.",
            "1 Content item(s) outside wwwroot without copy settings are dropped: IIS served them from the site root, and they are no longer published. "
            + "On ASP.NET Core, files served to browsers go under wwwroot.",
            @"Kept Import ..\build\Garden.Versioning.targets: check that it works with the SDK.",
            "Kept Target StampVersion: check that it works with the SDK.",
            "Web application project: the Web SDK builds an executable, so it builds only once it has a Program.Main. "
            + "The global-asax-program codemod writes a Program.cs from Global.asax (ADR 0076); otherwise expect CS5001.",
        ]);
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", before)));

        var again = new ProjectSnapshot("Garden.Web.csproj", once);
        _codemod.CanApply(again).ShouldBeFalse();
        _codemod.Apply(again).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Trusts_PackageReference_items_over_a_stale_packages_config()
    {
        var project = Project(
            OldStyle("""<PackageReference Include="Autofac"><Version>6.1.0</Version></PackageReference>"""),
            ("packages.config", """<packages><package id="Autofac" version="4.9.1" /></packages>"""));

        var changes = _codemod.Apply(project);

        changes.Files["App.csproj"]!.ShouldContain("""<PackageReference Include="Autofac" Version="6.1.0" />""");
        changes.Files["App.csproj"]!.ShouldNotContain("4.9.1");
        changes.Files["packages.config"].ShouldBeNull();
        changes.Notes.ShouldContain(n => n.StartsWith("packages.config is deleted without being read", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("[assembly: AssemblyVersion(\"1.0.*\")]\n", true)]
    [InlineData("[assembly: System.Reflection.AssemblyFileVersionAttribute( \"2.3.*\" )]\n", true)]
    // Commented out, or a fixed version: the build stays deterministic.
    [InlineData("// [assembly: AssemblyVersion(\"1.0.*\")]\n[assembly: AssemblyVersion(\"1.0.0.0\")]\n", false)]
    public void Turns_off_deterministic_builds_only_for_a_wildcard_version(string assemblyInfo, bool wildcard)
    {
        var project = Project(OldStyle("""<Compile Include="Properties\AssemblyInfo.cs" />"""), ("Properties/AssemblyInfo.cs", assemblyInfo));

        var csproj = _codemod.Apply(project).Files["App.csproj"]!;

        csproj.ShouldContain("<GenerateAssemblyInfo>false</GenerateAssemblyInfo>");
        csproj.Contains("<Deterministic>false</Deterministic>", StringComparison.Ordinal).ShouldBe(wildcard);
    }

    [Fact]
    public void Expands_a_compile_wildcard_so_files_it_did_not_compile_are_still_removed()
    {
        var project = Project(OldStyle("""<Compile Include="Properties\AssemblyInfo.*.cs" /><Compile Include="Plant.cs" />"""),
            ("Plant.cs", "class Plant { }"), ("Stale.cs", "class Stale { }"),
            ("Properties/AssemblyInfo.Core.cs", "// a"), ("Properties/Other.cs", "// b"));

        var csproj = _codemod.Apply(project).Files["App.csproj"]!;

        csproj.ShouldContain("""<Compile Remove="Stale.cs" />""");
        csproj.ShouldContain("""<Compile Remove="Properties\Other.cs" />""");
        csproj.ShouldNotContain("AssemblyInfo.Core.cs");
        csproj.ShouldNotContain("Plant.cs");
    }

    [Theory]
    [InlineData("Properties\\AssemblyInfo.*.cs", "Properties/AssemblyInfo.Core.cs", true)]
    [InlineData("Properties\\AssemblyInfo.*.cs", "Properties/Sub/AssemblyInfo.Core.cs", false)]
    [InlineData("**\\*.cs", "A.cs", true)]
    [InlineData("**\\*.cs", "Deep/Er/A.cs", true)]
    [InlineData("Models\\??.cs", "models/AB.cs", true)]
    [InlineData("Models\\??.cs", "Models/ABC.cs", false)]
    public void Matches_a_wildcard_as_MSBuild_does(string include, string file, bool matches)
    {
        SdkStyleConversionCodemod.Wildcard("", include, [file]).Any().ShouldBe(matches);
    }

    [Fact]
    public void Keeps_an_EDMX_model_as_an_EntityDeploy_item()
    {
        var csproj = _codemod.Apply(Project(OldStyle("""<EntityDeploy Include="Data\TidesModel.edmx"><Generator>EntityModelCodeGenerator</Generator><LastGenOutput>TidesModel.Designer.cs</LastGenOutput></EntityDeploy>"""),
            ("Data/TidesModel.edmx", "<edmx />"))).Files["App.csproj"]!;

        csproj.ShouldContain("""<EntityDeploy Include="Data\TidesModel.edmx" />""");
        csproj.ShouldNotContain("Generator");
    }

    [Fact]
    public void Marks_development_dependencies_private()
    {
        var project = Project(OldStyle(""), ("packages.config", """<packages><package id="Garden.Analyzers" version="1.0.0" developmentDependency="true" /></packages>"""));

        _codemod.Apply(project).Files["App.csproj"]!.ShouldContain("""<PackageReference Include="Garden.Analyzers" Version="1.0.0" PrivateAssets="all" />""");
    }

    [Fact]
    public void Converts_a_library_to_the_plain_sdk_and_keeps_names_that_differ()
    {
        var csproj = _codemod.Apply(Project(OldStyle("", """

                <OutputType>Exe</OutputType>
                <RootNamespace>Garden.Tools</RootNamespace>
                <AssemblyName>App</AssemblyName>
            """))).Files["App.csproj"]!;

        csproj.ShouldStartWith("<Project Sdk=\"Microsoft.NET.Sdk\">");
        csproj.ShouldContain("<TargetFramework>net48</TargetFramework>");
        csproj.ShouldContain("<OutputType>Exe</OutputType>");
        csproj.ShouldContain("<RootNamespace>Garden.Tools</RootNamespace>");
        csproj.ShouldNotContain("<AssemblyName>");
    }

    [Fact]
    public void Excludes_folders_of_nested_projects_and_files_it_did_not_compile()
    {
        var project = Project(
            OldStyle("""<Compile Include="Plant.cs" />"""),
            ("Plant.cs", ""), ("Unused.cs", ""), ("Tests/Tests.csproj", "<Project />"), ("Tests/PlantTests.cs", ""));

        var csproj = _codemod.Apply(project).Files["App.csproj"]!;

        csproj.ShouldContain("""<Compile Remove="Tests\**" />""");
        csproj.ShouldContain("""<Compile Remove="Unused.cs" />""");
        csproj.ShouldNotContain("PlantTests.cs");
        csproj.ShouldNotContain("""<Compile Remove="Plant.cs" />""");
    }

    [Fact]
    public void Expands_a_wildcard_that_compiles_everything_and_does_not_guess_one_outside_the_folder()
    {
        var everything = _codemod.Apply(Project(OldStyle("""<Compile Include="**\*.cs" />"""), ("Plant.cs", ""), ("Deep/Unused.cs", "")));
        everything.Files["App.csproj"]!.ShouldNotContain("Compile Remove");
        everything.Notes.ShouldNotContain(n => n.Contains("wildcard", StringComparison.Ordinal));

        var outside = _codemod.Apply(Project(OldStyle("""<Compile Include="..\Shared\*.cs" />"""), ("Plant.cs", "")));
        outside.Files["App.csproj"]!.ShouldNotContain("Compile Remove");
        outside.Notes.ShouldContain(n => n.Contains("wildcard", StringComparison.Ordinal));
    }

    [Fact]
    public void Keeps_crlf_line_endings()
    {
        var csproj = _codemod.Apply(Project(OldStyle("").Replace("\n", "\r\n", StringComparison.Ordinal))).Files["App.csproj"]!;

        csproj.ShouldContain("\r\n");
        csproj.Replace("\r\n", "", StringComparison.Ordinal).ShouldNotContain("\n");
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net48</TargetFramework></PropertyGroup></Project>")]
    [InlineData("<Project><Sdk Name=\"Microsoft.NET.Sdk\" /></Project>")]
    [InlineData("<Project><Import Project=\"Sdk.props\" Sdk=\"Microsoft.NET.Sdk\" /></Project>")]
    [InlineData("not xml")]
    public void Leaves_sdk_style_and_unreadable_projects_alone(string csproj)
    {
        var project = Project(csproj);
        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).IsEmpty.ShouldBeTrue();
    }

    [Fact]
    public void Leaves_vb_projects_alone()
    {
        _codemod.CanApply(new ProjectSnapshot("App.vbproj", new Dictionary<string, string> { ["App.vbproj"] = OldStyle("") })).ShouldBeFalse();
    }
}
