namespace Quelvo.Codemods.Tests;

public class ResponseCookieShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ResponseCookieShim");
    private const string ProjectFile = "Harbour.Consent.csproj";
    private readonly ResponseCookieShimCodemod _codemod = new();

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
            result[path] = text!;
        }

        return result;
    }

    private static ProjectSnapshot Project(string source, string project = "<Project Sdk=\"Microsoft.NET.Sdk\" />\n") =>
        new(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal) { [ProjectFile] = project, ["A.cs"] = source });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var after = Applied(before, _codemod.Apply(new ProjectSnapshot(ProjectFile, before)));

        after.Keys.Order(StringComparer.Ordinal).ShouldBe(Folder("after").Keys.Order(StringComparer.Ordinal));
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Response.Cookies[\"a\"].Value = v;", "ResponseCookie.For(Response, \"a\").Value = v;")]
    [InlineData("_httpResponse.Cookies[key].Expires = d;", "ResponseCookie.For(_httpResponse, key).Expires = d;")]
    [InlineData("var gone = filterContext.HttpContext.Response.Cookies[name] != null;",
        "var gone = ResponseCookie.For(filterContext.HttpContext.Response, name) != null;")]
    public void Rewrites_any_receiver_named_response(string statement, string expected)
    {
        var changes = _codemod.Apply(Project($"namespace Harbour.Consent {{ class A {{ void B() {{ {statement} }} }} }}\n"));

        changes.Files["A.cs"].ShouldBe($"namespace Harbour.Consent {{ class A {{ void B() {{ {expected} }} }} }}\n");
    }

    [Fact]
    public void Leaves_a_project_with_its_own_ResponseCookie_with_a_note()
    {
        var changes = _codemod.Apply(Project("class ResponseCookie { }\nclass A { void B() => Response.Cookies[\"a\"].Value = \"b\"; }\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("ResponseCookie");
    }

    [Theory]
    // ASP.NET Core's request indexer exists and gives the value.
    [InlineData("class A { string B() => Request.Cookies[\"a\"]; }\n")]
    [InlineData("class A { string B(HttpContext c) => c.Request.Cookies[\"a\"]; }\n")]
    // A Cookies collection on something that is not a response.
    [InlineData("class A { object B(Jar jar) => jar.Cookies[0]; }\n")]
    public void Leaves_other_cookie_collections(string code)
    {
        _codemod.Apply(Project(code)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_an_old_style_project()
    {
        _codemod.CanApply(Project("class A { void B() => Response.Cookies[\"a\"].Value = \"b\"; }\n", "<Project ToolsVersion=\"15.0\" />\n")).ShouldBeFalse();
    }
}
