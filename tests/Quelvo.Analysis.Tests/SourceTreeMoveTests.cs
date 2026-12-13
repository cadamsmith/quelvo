using Quelvo.Codemods;

namespace Quelvo.Analysis.Tests;

public sealed class SourceTreeMoveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("quelvo-move-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(string relative, byte[] bytes)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void Write_moves_binary_files_byte_for_byte()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x00, 0x01, 0x02];
        Write("App.csproj", """
            <Project ToolsVersion="15.0" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <PropertyGroup><ProjectTypeGuids>{349c5851-65df-11da-9384-00065b846f21}</ProjectTypeGuids></PropertyGroup>
              <ItemGroup><Content Include="Images\logo.png" /><Content Include="Content\site.css" /></ItemGroup>
            </Project>
            """u8.ToArray());
        Write("Images/logo.png", png);
        Write("Content/site.css", "body { }\n"u8.ToArray());

        var tree = SourceTree.Load(_root);
        var run = CodemodPipeline.Run(tree.Texts, [CodemodStep.Of(new StaticFilesWwwrootCodemod())]);
        var changes = tree.Write(run.Tree, run.Moves);

        changes.ShouldAllBe(c => c.Error == null);
        File.ReadAllBytes(Path.Combine(_root, "wwwroot", "Images", "logo.png")).ShouldBe(png);
        File.ReadAllText(Path.Combine(_root, "wwwroot", "Content", "site.css")).ShouldBe("body { }\n");
        File.Exists(Path.Combine(_root, "Images", "logo.png")).ShouldBeFalse();
        File.ReadAllText(Path.Combine(_root, "App.csproj")).ShouldContain("""<Content Include="wwwroot\Images\logo.png" />""");
    }

    [Fact]
    public void Write_without_the_moves_writes_a_moved_binary_file_as_empty()
    {
        Write("logo.png", [0x00, 0x01]);
        var tree = SourceTree.Load(_root);

        var moved = new Dictionary<string, string>(tree.Texts) { ["wwwroot/logo.png"] = "" };
        moved.Remove("logo.png");
        tree.Write(moved);

        // Without the move the new file gets the snapshot's empty text: the reason PipelineRun.Moves exists.
        File.ReadAllBytes(Path.Combine(_root, "wwwroot", "logo.png")).ShouldBeEmpty();
    }
}
