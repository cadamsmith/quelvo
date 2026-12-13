using System.Text;

namespace Quelvo.Replay.Tests;

/// <summary>Files written to disk during replay are compared (#100, ADR 0072). Folders are temporary.</summary>
public sealed class FileChangesTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("quelvo-files-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string Folder(string name)
    {
        var path = Path.Combine(root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Put(string folder, string path, string text) => Put(folder, path, Encoding.UTF8.GetBytes(text));

    private static void Put(string folder, string path, byte[] bytes)
    {
        var full = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
    }

    // Snapshots

    [Fact]
    public void Added_changed_and_removed_files_are_found_and_untouched_ones_are_not()
    {
        var folder = Folder("app");
        Put(folder, "keep.txt", "same");
        Put(folder, "edit.txt", "before");
        Put(folder, "gone.txt", "bye");
        var before = FolderSnapshot.Take(folder);

        Put(folder, "edit.txt", "after");
        File.Delete(Path.Combine(folder, "gone.txt"));
        Put(folder, "exports/new.csv", "a,b\n");

        var changes = before.ChangesTo(FolderSnapshot.Take(folder)).Changes;

        changes.Select(c => (c.Path, c.Kind)).ShouldBe([
            ("edit.txt", FileChangeKind.Changed), ("exports/new.csv", FileChangeKind.Added), ("gone.txt", FileChangeKind.Removed)]);
        changes[1].Contents.ShouldNotBeNull().Body.ShouldBe("a,b\n");
        changes[2].Contents.ShouldBeNull();
    }

    [Fact]
    public void A_folder_the_app_creates_during_the_pass_counts_as_empty_before()
    {
        var folder = Path.Combine(root, "later");
        var before = FolderSnapshot.Take(folder);
        Put(Folder("later"), "a.txt", "x");

        before.ChangesTo(FolderSnapshot.Take(folder)).Changes.ShouldHaveSingleItem().Kind.ShouldBe(FileChangeKind.Added);
    }

    [Fact]
    public void Binary_files_are_hashed_and_documents_read_as_text()
    {
        var binary = FolderSnapshot.Contents([0, 1, 2, 0xFF], "AB12");
        binary.Body.ShouldBeNull();
        binary.BinaryHash.ShouldBe("AB12");

        var workbook = FolderSnapshot.Contents(SpreadsheetTextTests.SharedStyle(), "CD34");
        workbook.ContentText.ShouldNotBeNull().ShouldContain("Orders!A2\tAda Lovelace");

        FolderSnapshot.Contents(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("é")).ToArray(), "x").Body.ShouldBe("é");
    }

    // Comparison

    private static readonly NormalizingDiffEngine Engine = NormalizingDiffEngine.CreateDefault();

    private static FolderChanges Changes(params FileChange[] changes) => new("f", changes);

    private static FileChange Written(string path, string text) =>
        new(path, FileChangeKind.Added, FolderSnapshot.Contents(Encoding.UTF8.GetBytes(text), "H" + text.Length));

    [Fact]
    public void The_same_file_written_by_both_is_no_difference()
    {
        Engine.CompareFiles([Changes(Written("exports/m.csv", "a,b\n1,2\n"))], [Changes(Written("exports/m.csv", "a,b\n1,2\n"))])
            .ShouldBeEmpty();
    }

    [Fact]
    public void A_changed_line_is_meaningful_and_names_the_file()
    {
        var diff = Engine.CompareFiles(
                [Changes(Written("exports/m.csv", "a,b\n1,2\n"))], [Changes(Written("Exports/M.csv", "a,b\n1,3\n"))])
            .ShouldHaveSingleItem();

        diff.ExchangeId.ShouldBe(ReplayResult.FilesExchangeId);
        diff.Field.ShouldBe("file exports/m.csv line 2");
        diff.Classification.ShouldBe(DiffClassification.Meaningful);
    }

    [Fact]
    public void A_file_only_one_side_wrote_or_removed_is_meaningful()
    {
        var diffs = Engine.CompareFiles(
            [Changes(Written("a.csv", "x"), new FileChange("old.txt", FileChangeKind.Removed, null))],
            [Changes(Written("b.csv", "x"), Written("old.txt", "kept"))]);

        diffs.Select(d => (d.Field, d.Legacy, d.Migrated)).ShouldBe(
            [("file a.csv", "added, 1 bytes", null), ("file old.txt", "removed", "added, 4 bytes"), ("file b.csv", null, "added, 1 bytes")],
            ignoreOrder: true);
        diffs.ShouldAllBe(d => d.Classification == DiffClassification.Meaningful);
    }

    [Fact]
    public void Files_named_with_a_timestamp_of_this_run_pair_up()
    {
        var now = DateTimeOffset.UtcNow;
        string Name(DateTimeOffset at) => $"export-{at.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}.csv";

        Engine.CompareFiles([Changes(Written(Name(now), "a"))], [Changes(Written(Name(now.AddSeconds(3)), "a"))]).ShouldBeEmpty();
    }

    [Fact]
    public void Several_folders_are_compared_in_pairs_and_named_by_position()
    {
        var diff = Engine.CompareFiles(
                [Changes(), Changes(Written("a.txt", "1"))], [Changes(), Changes(Written("a.txt", "2"))])
            .ShouldHaveSingleItem();

        diff.Field.ShouldBe("file folder 2 a.txt line 1");
    }

    // Through the runner: each fake app writes into its own folder while it handles the request.

    [Fact]
    public async Task A_replay_with_folders_compares_what_each_app_wrote()
    {
        var legacy = Folder("legacy");
        var migrated = Folder("migrated");
        Put(legacy, "old-export.csv", "left over from an earlier run");
        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter(), () => new WritingApps(legacy, migrated))
        {
            Files = new FileFolders([legacy], [migrated]),
        };

        var result = await runner.RunAsync(
            [new() { Id = "1", Request = { Method = "POST", PathAndQuery = "/reports/save" } }],
            new ReplayTarget("legacy", new Uri("http://legacy.test/")),
            new ReplayTarget("migrated", new Uri("http://migrated.test/")),
            TestContext.Current.CancellationToken);

        result.FilesCompared.ShouldBeTrue();
        result.FilesWritten.Select(f => (f.Target, f.Path, f.Kind)).ShouldBe(
            [("legacy", "exports/2026-12.csv", FileChangeKind.Added), ("migrated", "exports/2026-12.csv", FileChangeKind.Added)]);
        var diff = result.Diffs.ShouldHaveSingleItem();
        diff.Field.ShouldBe("file exports/2026-12.csv line 2");
        diff.Migrated.ShouldNotBeNull().ShouldContain("Ada;12.50");
        result.Clean.ShouldBeFalse();
    }

    private async Task<ReplayResult> ReplayRewrites(string legacy, string migrated, string? legacyText, string? migratedText)
    {
        var runner = new HttpReplayRunner(
            NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter(), () => new RewritingApps(legacy, migrated, legacyText, migratedText))
        {
            Files = new FileFolders([legacy], [migrated]),
        };

        return await runner.RunAsync(
            [new() { Id = "1", Request = { Method = "POST", PathAndQuery = "/reports/save" } }],
            new ReplayTarget("legacy", new Uri("http://legacy.test/")),
            new ReplayTarget("migrated", new Uri("http://migrated.test/")),
            TestContext.Current.CancellationToken);
    }

    private static void Leftover(string folder, string text)
    {
        Put(folder, "exports/2026-12.csv", text);
        File.SetLastWriteTimeUtc(Path.Combine(folder, "exports/2026-12.csv"), DateTime.UtcNow.AddHours(-1));
    }

    [Fact]
    public async Task A_rerun_that_rewrites_a_leftover_file_with_the_same_bytes_still_compares_it()
    {
        var legacy = Folder("legacy");
        var migrated = Folder("migrated");
        Leftover(legacy, "name,total\n");

        var result = await ReplayRewrites(legacy, migrated, "name,total\n", migratedText: null);

        result.FilesWritten.Select(f => (f.Target, f.Kind)).ShouldBe([("legacy", FileChangeKind.Changed)]);
        result.Diffs.ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Meaningful);
        result.Clean.ShouldBeFalse();
    }

    [Fact]
    public async Task Both_apps_rewriting_the_same_leftover_content_is_no_difference()
    {
        var legacy = Folder("legacy");
        var migrated = Folder("migrated");
        Leftover(legacy, "name,total\n");
        Leftover(migrated, "name,total\n");

        var result = await ReplayRewrites(legacy, migrated, "name,total\n", "name,total\n");

        result.FilesWritten.Count.ShouldBe(2);
        result.Diffs.ShouldBeEmpty();
        result.Clean.ShouldBeTrue();
    }

    [Fact]
    public async Task Without_folders_files_are_not_compared()
    {
        var runner = new HttpReplayRunner(NormalizingDiffEngine.CreateDefault(), new NoOpStateResetter(), () => new WritingApps(Folder("l"), Folder("m")));

        var result = await runner.RunAsync(
            [new() { Id = "1", Request = { Method = "POST", PathAndQuery = "/reports/save" } }],
            new ReplayTarget("legacy", new Uri("http://legacy.test/")),
            new ReplayTarget("migrated", new Uri("http://migrated.test/")),
            TestContext.Current.CancellationToken);

        result.FilesCompared.ShouldBeFalse();
        result.FilesWritten.ShouldBeEmpty();
        result.Clean.ShouldBeTrue();
    }

    /// <summary>Each app writes its text, or nothing when it is null, to the export file.</summary>
    private sealed class RewritingApps(string legacy, string migrated, string? legacyText, string? migratedText) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isLegacy = request.RequestUri!.Host == "legacy.test";
            if ((isLegacy ? legacyText : migratedText) is { } text)
            {
                Put(isLegacy ? legacy : migrated, "exports/2026-12.csv", text);
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("saved") });
        }
    }

    /// <summary>The migrated app writes the export with semicolons where the legacy one used commas.</summary>
    private sealed class WritingApps(string legacy, string migrated) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var isLegacy = request.RequestUri!.Host == "legacy.test";
            Put(isLegacy ? legacy : migrated, "exports/2026-12.csv", isLegacy ? "name,total\nAda,12.50\n" : "name,total\nAda;12.50\n");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("saved") });
        }
    }
}
