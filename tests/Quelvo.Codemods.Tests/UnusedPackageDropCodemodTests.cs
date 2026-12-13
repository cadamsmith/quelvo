namespace Quelvo.Codemods.Tests;

public class UnusedPackageDropCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "UnusedPackageDrop");

    private readonly UnusedPackageDropCodemod _codemod = new();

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

    private const string ProjectWithRecaptcha = """
        <Project Sdk="Microsoft.NET.Sdk.Web">
          <ItemGroup>
            <PackageReference Include="recaptcha" Version="1.0.5.0" />
          </ItemGroup>
        </Project>
        """;

    private static ProjectSnapshot Project(string projectText, params (string Path, string Text)[] files) =>
        new("App.csproj", new Dictionary<string, string>(files.Select(f => KeyValuePair.Create(f.Path, f.Text)), StringComparer.Ordinal)
        {
            ["App.csproj"] = projectText,
        });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot("Lantern.Web.csproj", before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Lantern.Web.csproj: dropped the package recaptcha 1.0.5.0.");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot("Lantern.Web.csproj", before)));
        var snapshot = new ProjectSnapshot("Lantern.Web.csproj", once);

        _codemod.CanApply(snapshot).ShouldBeFalse();
        _codemod.Apply(snapshot).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Drops_MVC_futures_when_nothing_uses_Microsoft_Web_Mvc()
    {
        var project = new ProjectSnapshot("Tests.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Tests.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"Microsoft.AspNet.Mvc.Futures\" Version=\"5.0.0\" />\n  </ItemGroup>\n</Project>\n",
            ["T.cs"] = "namespace T;\npublic class C { }\n",
        });

        _codemod.Apply(project).Files["Tests.csproj"].ShouldNotBeNull().ShouldNotContain("Futures");
    }

    [Fact]
    public void Leaves_a_project_without_the_package_alone()
    {
        var project = Project("""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Serilog" Version="2.10.0" />
              </ItemGroup>
            </Project>
            """);

        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    [InlineData("Captcha.cs", "using Recaptcha;\nnamespace App;\npublic class C { }")]
    [InlineData("Captcha.cs", "namespace App;\npublic class C { object V() => new Recaptcha.RecaptchaValidator(); }")]
    [InlineData("Captcha.cs", "using R = Recaptcha.RecaptchaValidator;\nnamespace App;\npublic class C { }")]
    [InlineData("Views/Signup/Index.cshtml", "<h2>Sign up</h2>\n@Html.Raw(Recaptcha.RecaptchaControl.Render())")]
    [InlineData("Views/web.config", "<configuration><namespaces><add namespace=\"Recaptcha\" /></namespaces></configuration>")]
    [InlineData("Signup.aspx", "<%@ Import Namespace=\"Recaptcha\" %>\n<recaptcha:RecaptchaControl runat=\"server\" />")]
    public void Keeps_a_package_the_code_uses(string path, string content)
    {
        var project = Project(ProjectWithRecaptcha, (path, content));

        _codemod.CanApply(project).ShouldBeTrue();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Keeps_a_package_named_by_a_global_using()
    {
        var project = Project("""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="recaptcha" Version="1.0.5.0" />
                <Using Include="Recaptcha" />
              </ItemGroup>
            </Project>
            """);

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void A_namespace_that_only_starts_with_the_name_is_not_a_use()
    {
        var project = Project(ProjectWithRecaptcha,
            ("Views/web.config", "<configuration><namespaces><add namespace=\"App.Recaptcha\" /><add namespace=\"RecaptchaV3\" /></namespaces></configuration>"));

        _codemod.Apply(project).Files["App.csproj"]!.ShouldNotContain("recaptcha");
    }

    [Theory]
    [InlineData("<PackageReference Include=\"Recaptcha\" Version=\"1.0.5.0\" />")]
    [InlineData("<PackageReference Include=\"recaptcha\">\r\n      <Version>1.0.5.0</Version>\r\n    </PackageReference>")]
    public void Drops_any_casing_and_element_style_with_crlf(string element)
    {
        var text = $"<Project Sdk=\"Microsoft.NET.Sdk.Web\">\r\n  <ItemGroup>\r\n    <PackageReference Include=\"Serilog\" Version=\"2.10.0\" />\r\n    {element}\r\n  </ItemGroup>\r\n</Project>\r\n";

        var changes = _codemod.Apply(Project(text));

        changes.Files["App.csproj"].ShouldBe(
            "<Project Sdk=\"Microsoft.NET.Sdk.Web\">\r\n  <ItemGroup>\r\n    <PackageReference Include=\"Serilog\" Version=\"2.10.0\" />\r\n  </ItemGroup>\r\n</Project>\r\n");
    }
}
