namespace Quelvo.Codemods.Tests;

public class CapturedHttpContextCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "CapturedHttpContext");
    private const string ProjectFile = "Harbor.Berths.csproj";

    private readonly CapturedHttpContextCodemod _codemod = new();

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

    private const string Middleware =
        "public static class Events { public static Task Begin(HttpContext context, RequestDelegate next) { var x = new Info(); return next(context); } }\n";

    private static ProjectSnapshot Project(string type, string creator = Middleware) =>
        new("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />\n",
            ["Events.cs"] = creator,
            ["Info.cs"] = type,
        });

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

        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Logging/BerthNote.cs: BerthNote reads HttpContext.Current and is left: `HttpContext.Current.Request.Path`");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        var again = _codemod.Apply(new ProjectSnapshot(ProjectFile, once));
        again.Files.ShouldBeEmpty();
        again.Notes.ShouldHaveSingleItem().ShouldContain("BerthNote reads HttpContext.Current and is left");
    }

    [Theory]
    [InlineData("public class Info : Base { public override string ToString() => HttpContext.Current.Request.RawUrl; }", "has a base type")]
    [InlineData("public static class Info { public static string Read() => HttpContext.Current.Request.RawUrl; }", "static")]
    [InlineData("public class Info { public Info() { } public override string ToString() => HttpContext.Current.Request.RawUrl; }", "declares a constructor")]
    [InlineData("public class Info { public static string Read() => HttpContext.Current.Request.RawUrl; }", "a static member")]
    [InlineData("public class Info { private readonly string url = HttpContext.Current.Request.RawUrl; }", "an initializer")]
    [InlineData("public class Info { public object Read() => HttpContext.Current.Items; }", "is not a read it rewrites")]
    [InlineData("public class Info { public string Read() => HttpContext.Current?.Request?.RawUrl.ToUpper(); }", "is not a read it rewrites")]
    public void Leaves_classes_it_cannot_give_the_request_with_a_note(string type, string reason)
    {
        var changes = _codemod.Apply(Project(type + "\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain(reason);
    }

    [Theory]
    [InlineData("public static class Events { public static object Make() => new Info(); }\n", "no HttpContext parameter")]
    [InlineData("public static class Events { public static object Make(HttpContext context) => new Info { }; }\n", "arguments or an initializer")]
    [InlineData(Middleware + "public class Later : Info { }\n", "derives from it")]
    public void Leaves_classes_whose_creators_cannot_pass_the_request_with_a_note(string creator, string reason)
    {
        var changes = _codemod.Apply(Project("public class Info { public override string ToString() => HttpContext.Current.Request.RawUrl; }\n", creator));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain(reason);
    }

    [Theory]
    // Not a value made per request: a static helper, or a class nothing creates with new (a service, say).
    [InlineData("public static class Info { public static string Read() => HttpContext.Current.Request.RawUrl; }\n")]
    [InlineData("public class Info { public string Read() => HttpContext.Current.Request.RawUrl; }\n", "public static class Events { }\n")]
    public void Leaves_classes_nothing_creates_alone_without_a_note(string type, string creator = "public static class Events { }\n")
    {
        _codemod.Apply(Project(type, creator)).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_an_assignment_to_HttpContext_Current_alone()
    {
        _codemod.Apply(Project("public class Info { public void Set(HttpContext c) { HttpContext.Current = c; } }\n")).ShouldBeSameAs(ProjectChanges.None);
    }
}
