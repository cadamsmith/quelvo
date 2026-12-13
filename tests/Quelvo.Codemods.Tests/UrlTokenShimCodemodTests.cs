using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Quelvo.Codemods.Tests;

public class UrlTokenShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "UrlTokenShim");
    private const string ProjectFile = "Harbour.Tokens.csproj";
    private readonly UrlTokenShimCodemod _codemod = new();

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
    // System.Web's output for these bytes: base64 "+/8=" and "AQ==", padding count as the last digit.
    [InlineData(new byte[] { 0xFB, 0xFF }, "-_81")]
    [InlineData(new byte[] { 0x01 }, "AQ2")]
    [InlineData(new byte[] { 0x01, 0x02, 0x03 }, "AQID0")]
    [InlineData(new byte[0], "")]
    public void The_shim_keeps_System_Web_s_format(byte[] bytes, string token)
    {
        var shim = Folder("after")["UrlToken.cs"];
        var compilation = CSharpCompilation.Create("Shim", [CSharpSyntaxTree.ParseText(shim, cancellationToken: TestContext.Current.CancellationToken)],
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(a => MetadataReference.CreateFromFile(a)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success.ShouldBeTrue();
        var type = Assembly.Load(stream.ToArray()).GetType("Harbour.Tokens.UrlToken").ShouldNotBeNull();

        type.GetMethod("Encode")!.Invoke(null, [bytes]).ShouldBe(token);
        ((byte[])type.GetMethod("Decode")!.Invoke(null, [token])!).ShouldBe(bytes);
    }

    [Fact]
    public void Leaves_a_project_with_its_own_UrlToken_with_a_note()
    {
        var changes = _codemod.Apply(Project("class UrlToken { }\nclass A { string B(byte[] b) => HttpServerUtility.UrlTokenEncode(b); }\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("UrlToken");
    }

    [Theory]
    [InlineData("class A { string B(Codec c, byte[] b) => c.UrlTokenEncode(b); }\n")]
    [InlineData("class A { string B(byte[] b) => Convert.ToBase64String(b); }\n")]
    public void Leaves_code_without_System_Web_s_url_tokens(string code)
    {
        _codemod.Apply(Project(code)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_an_old_style_project()
    {
        var project = Project("class A { string B(byte[] b) => HttpServerUtility.UrlTokenEncode(b); }\n", "<Project ToolsVersion=\"15.0\" />\n");

        _codemod.CanApply(project).ShouldBeFalse();
    }
}
