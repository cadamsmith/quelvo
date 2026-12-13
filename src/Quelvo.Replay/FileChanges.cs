using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Quelvo.Replay;

/// <summary>
/// Folders each target writes files to during replay (#100, ADR 0072), paired by position: the legacy app's first folder
/// is compared with the migrated app's first folder, and so on.
/// </summary>
public sealed record FileFolders(IReadOnlyList<string> Legacy, IReadOnlyList<string> Migrated);

public enum FileChangeKind
{
    /// <summary>A file that was not there when the pass started.</summary>
    Added,

    /// <summary>
    /// A file that was there when the pass started and was written during it: its contents or its last-write time
    /// changed. A rewrite with the same bytes counts, so a file left by an earlier run is still compared.
    /// </summary>
    Changed,

    /// <summary>A file that was there when the pass started and is gone at its end.</summary>
    Removed,
}

/// <summary>
/// One file a pass wrote or removed. <see cref="Contents"/> describes a written file the way a response body is
/// described: text, or a hash and length, plus the text of an xlsx or PDF file (ADR 0069, 0070, 0071). It is null for a
/// removed file.
/// </summary>
/// <param name="Path">Relative to the folder, with <c>/</c> between segments.</param>
public sealed record FileChange(string Path, FileChangeKind Kind, ResponseSnapshot? Contents);

/// <summary>What one pass did to one folder.</summary>
/// <param name="Folder">The folder as given, for the output.</param>
public sealed record FolderChanges(string Folder, IReadOnlyList<FileChange> Changes);

/// <summary>
/// One file a target wrote or removed during its pass, as listed in the result (no contents; those are in the diffs).
/// </summary>
public sealed record WrittenFile(string Target, string Folder, string Path, FileChangeKind Kind, long Length);

/// <summary>Each file under a folder by relative path, with its length, SHA-256 and last-write time, at one moment.</summary>
public sealed class FolderSnapshot
{
    /// <summary>Past this size a written file is compared by hash only: it is not read into memory for its text.</summary>
    public const long MaxContentBytes = 64L * 1024 * 1024;

    private readonly Dictionary<string, (long Length, string Hash, DateTime Written)> files;

    private FolderSnapshot(string root, Dictionary<string, (long, string, DateTime)> files)
    {
        Root = root;
        this.files = files;
    }

    public string Root { get; }

    public int Count => files.Count;

    /// <summary>Reads the folder now. A folder that does not exist is empty: the app may create it during the pass.</summary>
    public static FolderSnapshot Take(string root)
    {
        var files = new Dictionary<string, (long, string, DateTime)>(StringComparer.Ordinal);
        if (Directory.Exists(root))
        {
            foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    files[Relative(root, path)] = (
                        stream.Length, Convert.ToHexString(SHA256.HashData(stream)), File.GetLastWriteTimeUtc(path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Gone or locked between listing and reading: it counts as absent at this moment.
                }
            }
        }

        return new FolderSnapshot(root, files);
    }

    /// <summary>What changed between this snapshot (the start of a pass) and <paramref name="after"/> (its end).</summary>
    public FolderChanges ChangesTo(FolderSnapshot after)
    {
        var changes = new List<FileChange>();
        foreach (var (path, (length, hash, written)) in after.files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!files.TryGetValue(path, out var before))
            {
                changes.Add(new FileChange(path, FileChangeKind.Added, Contents(after.Root, path, length, hash)));
            }
            else if (before.Hash != hash || before.Written != written)
            {
                changes.Add(new FileChange(path, FileChangeKind.Changed, Contents(after.Root, path, length, hash)));
            }
        }

        foreach (var path in files.Keys.Where(p => !after.files.ContainsKey(p)).OrderBy(p => p, StringComparer.Ordinal))
        {
            changes.Add(new FileChange(path, FileChangeKind.Removed, null));
        }

        return new FolderChanges(Root, changes);
    }

    /// <summary>
    /// A written file as a body: decoded text when it is valid UTF-8 without NUL characters, otherwise its hash and
    /// length, with the text of an xlsx or PDF file when replay can read one.
    /// </summary>
    internal static ResponseSnapshot Contents(byte[] bytes, string hash)
    {
        var content = SpreadsheetText.TryExtract(bytes) ?? PdfText.TryExtract(bytes);
        if (string.IsNullOrEmpty(content) && TryText(bytes) is { } text)
        {
            return new ResponseSnapshot(0, NoHeaders, text);
        }

        return new ResponseSnapshot(0, NoHeaders, null, null, hash, bytes.Length, string.IsNullOrEmpty(content) ? null : content);
    }

    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static ResponseSnapshot Contents(string root, string path, long length, string hash)
    {
        if (length > MaxContentBytes)
        {
            return new ResponseSnapshot(0, NoHeaders, null, null, hash, (int)Math.Min(length, int.MaxValue));
        }

        try
        {
            var bytes = File.ReadAllBytes(System.IO.Path.Combine(root, path));
            return Contents(bytes, Convert.ToHexString(SHA256.HashData(bytes)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Changed again or locked since the snapshot: compare what the snapshot saw.
            return new ResponseSnapshot(0, NoHeaders, null, null, hash, (int)Math.Min(length, int.MaxValue));
        }
    }

    private static string? TryText(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            var text = StrictUtf8.GetString(bytes);
            return text.Contains('\0', StringComparison.Ordinal) ? null : text.TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static string Relative(string root, string path) =>
        System.IO.Path.GetRelativePath(root, path).Replace(System.IO.Path.DirectorySeparatorChar, '/');
}

/// <summary>
/// Compares what the two passes did to each pair of folders (ADR 0072). Files are paired by relative path, case
/// ignored, after the noise normalizers have run on the path, so <c>export-&lt;timestamp&gt;.csv</c> pairs with the
/// other side's file of the same name and a different timestamp. Written files are compared like response bodies; a
/// file only one side wrote or removed is meaningful.
/// </summary>
internal static class FileChangeComparer
{
    internal delegate void BodyComparer(
        string exchangeId, string field, ResponseSnapshot legacy, ResponseSnapshot migrated, SideNormalizers normalize, List<Diff> diffs);

    private const string Id = ReplayResult.FilesExchangeId;

    public static List<Diff> Compare(
        IReadOnlyList<FolderChanges> legacy, IReadOnlyList<FolderChanges> migrated, SideNormalizers normalize, BodyComparer compareBodies)
    {
        var diffs = new List<Diff>();
        for (var i = 0; i < Math.Max(legacy.Count, migrated.Count); i++)
        {
            var legacyChanges = i < legacy.Count ? legacy[i].Changes : [];
            var migratedChanges = i < migrated.Count ? migrated[i].Changes : [];
            var prefix = Math.Max(legacy.Count, migrated.Count) > 1 ? string.Create(CultureInfo.InvariantCulture, $"folder {i + 1} ") : string.Empty;
            ComparePair(legacyChanges, migratedChanges, prefix, normalize, compareBodies, diffs);
        }

        return diffs;
    }

    private static void ComparePair(
        IReadOnlyList<FileChange> legacy, IReadOnlyList<FileChange> migrated, string prefix, SideNormalizers normalize,
        BodyComparer compareBodies, List<Diff> diffs)
    {
        var migratedByKey = migrated
            .GroupBy(c => Key(normalize.Migrated, c.Path), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new Queue<FileChange>(g), StringComparer.Ordinal);

        foreach (var legacyChange in legacy)
        {
            var key = Key(normalize.Legacy, legacyChange.Path);
            if (!migratedByKey.TryGetValue(key, out var queue) || queue.Count == 0)
            {
                diffs.Add(OneSided(prefix, legacyChange, legacySide: true));
                continue;
            }

            var migratedChange = queue.Dequeue();
            var field = "file " + prefix + legacyChange.Path;
            var legacyRemoved = legacyChange.Kind == FileChangeKind.Removed;
            var migratedRemoved = migratedChange.Kind == FileChangeKind.Removed;
            if (legacyRemoved && migratedRemoved)
            {
                continue;
            }

            if (legacyRemoved || migratedRemoved)
            {
                diffs.Add(new Diff(Id, field, Describe(legacyChange), Describe(migratedChange), DiffClassification.Meaningful));
                continue;
            }

            compareBodies(Id, field, legacyChange.Contents!, migratedChange.Contents!, normalize, diffs);
        }

        foreach (var left in migratedByKey.Values.SelectMany(q => q))
        {
            diffs.Add(OneSided(prefix, left, legacySide: false));
        }
    }

    private static Diff OneSided(string prefix, FileChange change, bool legacySide) =>
        new(Id, "file " + prefix + change.Path,
            legacySide ? Describe(change) : null,
            legacySide ? null : Describe(change),
            DiffClassification.Meaningful);

    private static string Describe(FileChange change)
    {
        var kind = change.Kind.ToString().ToLowerInvariant();
        return change.Contents is { } contents
            ? string.Create(CultureInfo.InvariantCulture, $"{kind}, {Length(contents)} bytes")
            : kind;
    }

    internal static long Length(ResponseSnapshot contents) =>
        contents.BinaryHash is not null ? contents.BinaryLength : Encoding.UTF8.GetByteCount(contents.Body ?? string.Empty);

    private static string Key(Func<string, string> normalize, string path) => normalize(path).ToLowerInvariant();
}
