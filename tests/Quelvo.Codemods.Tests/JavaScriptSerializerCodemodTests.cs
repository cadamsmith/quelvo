namespace Quelvo.Codemods.Tests;

public class JavaScriptSerializerCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "JavaScriptSerializer");
    private const string ProjectFile = "Harbor.Shared.csproj";
    private const string Library = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Polly\" Version=\"8.5.0\" />\n  </ItemGroup>\n</Project>\n";

    private readonly JavaScriptSerializerCodemod _codemod = new();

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

    private static ProjectSnapshot Project(string code, string projectText = Library) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal) { ["App.csproj"] = projectText, ["Code.cs"] = code });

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

        changes.Files.Keys.Order().ShouldBe(["BerthClient.cs", ProjectFile, "ManifestWriter.cs", "TideClient.cs"]);
        changes.Notes.Count.ShouldBe(2);
        changes.Notes[0].ShouldStartWith("CraneClient.cs: JavaScriptSerializer is left: the file tests a value for int");
        // ADR 0121: Serialize moves too, with a note naming what still differs.
        changes.Notes[1].ShouldStartWith("ManifestWriter.cs: line 9: `new JavaScriptSerializer().Serialize(manifest)` is now JsonConvert.SerializeObject");
        changes.Notes[1].ShouldContain("no longer converted from the server's time zone", Case.Sensitive);
    }

    [Fact]
    public void Rewrites_Serialize_through_a_local_with_Deserialize()
    {
        var changes = _codemod.Apply(Project("public class C { public string R(string j) { var s = new JavaScriptSerializer(); var c = s.Deserialize<C>(j); return s.Serialize(c); } }\n"));

        changes.Files["Code.cs"].ShouldNotBeNull().ShouldContain(
            "var c = JsonConvert.DeserializeObject<C>(j); return JsonConvert.SerializeObject(c, new JsonSerializerSettings { DateFormatHandling = DateFormatHandling.MicrosoftDateFormat, ");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("is now JsonConvert.SerializeObject");
    }

    [Fact]
    public void Leaves_Serialize_into_a_StringBuilder_with_a_note()
    {
        var changes = _codemod.Apply(Project("public class C { public void R(object o, StringBuilder b) => new JavaScriptSerializer().Serialize(o, b); }\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("`new JavaScriptSerializer().Serialize(o, b)` is left");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Adds_the_package_after_the_last_one_and_keeps_a_using_still_needed()
    {
        var code = "using System.Web.Script.Serialization;\n\npublic class C\n{\n    [ScriptIgnore] public int X { get; set; }\n"
                   + "    public C Read(string json) => new JavaScriptSerializer().Deserialize<C>(json);\n}\n";

        var changes = _codemod.Apply(Project(code));

        changes.Files["App.csproj"]!.ShouldContain(
            "    <PackageReference Include=\"Polly\" Version=\"8.5.0\" />\n    <PackageReference Include=\"Newtonsoft.Json\" Version=\"13.0.3\" />\n");
        var rewritten = changes.Files["Code.cs"]!;
        rewritten.ShouldStartWith("using System.Web.Script.Serialization;\nusing Newtonsoft.Json;\n");
        rewritten.ShouldContain("public C Read(string json) => JsonConvert.DeserializeObject<C>(json);");
    }

    [Fact]
    public void Keeps_a_Newtonsoft_reference_that_is_there()
    {
        var project = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Newtonsoft.Json\" Version=\"12.0.1\" />\n  </ItemGroup>\n</Project>\n";

        var changes = _codemod.Apply(Project("public class C { public C R(string j) => new JavaScriptSerializer().Deserialize<C>(j); }\n", project));

        changes.Files.Keys.ShouldBe(["Code.cs"]);
    }

    [Theory]
    // A serializer with settings, or used for something else as well.
    [InlineData("public class C { public C R(string j) => new JavaScriptSerializer { MaxJsonLength = 10 }.Deserialize<C>(j); }")]
    [InlineData("public class C { public C R(string j) => new JavaScriptSerializer(new SimpleTypeResolver()).Deserialize<C>(j); }")]
    [InlineData("public class C { public C R(string j) { var s = new JavaScriptSerializer(); s.MaxJsonLength = 10; return s.Deserialize<C>(j); } }")]
    [InlineData("public class C { public C R(string j) { var s = new JavaScriptSerializer(); Use(s); return s.Deserialize<C>(j); } }")]
    // A field, the non-generic form, a named argument.
    [InlineData("public class C { private readonly JavaScriptSerializer _s = new JavaScriptSerializer(); public C R(string j) => _s.Deserialize<C>(j); }")]
    [InlineData("public class C { public object R(string j) => new JavaScriptSerializer().DeserializeObject(j); }")]
    [InlineData("public class C { public C R(string j) => new JavaScriptSerializer().Deserialize<C>(input: j); }")]
    // A value tested for a type only JavaScriptSerializer gives an object slot (with a note).
    [InlineData("public class C { public bool R(string j) => new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(j)[\"a\"] is ArrayList; }")]
    [InlineData("public class C { public int R(string j) => (int)new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(j)[\"a\"]; }")]
    public void Leaves_serializers_it_cannot_swap_exactly(string code)
    {
        _codemod.Apply(Project(code + "\n")).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_projects_that_are_not_SDK_style_or_never_name_the_serializer()
    {
        var oldStyle = Project("public class C { public C R(string j) => new JavaScriptSerializer().Deserialize<C>(j); }\n",
            "<Project ToolsVersion=\"15.0\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\" />");
        _codemod.CanApply(oldStyle).ShouldBeFalse();
        _codemod.Apply(oldStyle).ShouldBeSameAs(ProjectChanges.None);

        var none = Project("public class C { }\n");
        _codemod.CanApply(none).ShouldBeFalse();
    }
}
