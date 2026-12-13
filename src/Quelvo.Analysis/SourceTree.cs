using System.Text;

namespace Quelvo.Analysis;

/// <summary>How a file in a <see cref="SourceTree"/> was read, so it can be written back the same way.</summary>
public enum SourceEncoding
{
    /// <summary>Has a NUL byte. Held as an empty string and never written back.</summary>
    Binary,
    Utf8,
    Utf8Bom,

    /// <summary>
    /// Not valid UTF-8, most often Windows-1252 from an old editor. Read as Latin-1, which maps every byte to one
    /// character, so the bytes a codemod does not touch are written back exactly. A character the codemod adds beyond
    /// Latin-1 is written as '?'.
    /// </summary>
    Latin1,
}

public enum FileChangeKind
{
    Added,
    Modified,
    Deleted,
}

/// <summary>One file a run adds, modifies or deletes. <see cref="Error"/> is set when writing it failed.</summary>
public sealed record FileChange(string Path, FileChangeKind Kind, string? Error = null);

/// <summary>
/// Every file under a folder, read into memory for the codemod pipeline: text by relative path with '/' separators,
/// plus how each file was encoded. Build output, VCS folders and restored NuGet packages are left out.
/// <see cref="Write"/> writes back only what a run changed, each file in the encoding it was read in.
/// </summary>
public sealed class SourceTree
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", "node_modules",
    };

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private SourceTree(
        string root,
        SortedDictionary<string, string> texts,
        IReadOnlyDictionary<string, SourceEncoding> encodings,
        IReadOnlyList<string> skipped)
    {
        Root = root;
        Texts = texts;
        Encodings = encodings;
        Skipped = skipped;
    }

    public string Root { get; }

    /// <summary>Each file's text by relative path; a binary file maps to an empty string.</summary>
    public SortedDictionary<string, string> Texts { get; }

    public IReadOnlyDictionary<string, SourceEncoding> Encodings { get; }

    /// <summary>Restored-package folders that were left out, by relative path.</summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <summary>Paths read as Latin-1 because they are not valid UTF-8.</summary>
    public IEnumerable<string> Latin1Paths => Encodings.Where(kv => kv.Value == SourceEncoding.Latin1).Select(kv => kv.Key).Order(StringComparer.Ordinal);

    public static SourceTree Load(string rootPath)
    {
        var root = Path.GetFullPath(rootPath);
        var texts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var encodings = new Dictionary<string, SourceEncoding>(StringComparer.Ordinal);
        var skipped = new List<string>();
        var pending = new Stack<string>([root]);
        while (pending.TryPop(out var dir))
        {
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (SkippedFolders.Contains(Path.GetFileName(sub)))
                {
                    continue;
                }

                if (IsRestoredPackagesFolder(sub))
                {
                    skipped.Add(Relative(root, sub));
                    continue;
                }

                pending.Push(sub);
            }

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var relative = Relative(root, file);
                var (text, encoding) = Decode(File.ReadAllBytes(file));
                texts[relative] = text;
                encodings[relative] = encoding;
            }
        }

        skipped.Sort(StringComparer.Ordinal);
        return new SourceTree(root, texts, encodings, skipped);
    }

    /// <summary>What turning this tree into <paramref name="final"/> would add, modify and delete, by path.</summary>
    public IReadOnlyList<FileChange> Diff(IReadOnlyDictionary<string, string> final)
    {
        var changes = new List<FileChange>();
        foreach (var (path, content) in final)
        {
            if (!Texts.TryGetValue(path, out var before))
            {
                changes.Add(new FileChange(path, FileChangeKind.Added));
            }
            else if (!string.Equals(before, content, StringComparison.Ordinal))
            {
                changes.Add(new FileChange(path, FileChangeKind.Modified));
            }
        }

        changes.AddRange(Texts.Keys.Where(path => !final.ContainsKey(path)).Select(path => new FileChange(path, FileChangeKind.Deleted)));
        return [.. changes.OrderBy(c => c.Path, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Writes <see cref="Diff"/> to disk under <see cref="Root"/>. Files nobody changed are not touched. A changed file
    /// keeps the encoding it was read in; a new file is UTF-8 without a BOM. A file that can't be written (read-only,
    /// locked) carries the error and the rest are still written.
    /// </summary>
    /// <para><paramref name="moves"/> (a pipeline's <c>Moves</c>, old path to new) are copied byte for byte before anything
    /// else is written, binary files included, and keep their encoding if a codemod also changed their text.</para>
    public IReadOnlyList<FileChange> Write(IReadOnlyDictionary<string, string> final, IReadOnlyDictionary<string, string>? moves = null)
    {
        var encodings = new Dictionary<string, SourceEncoding>(Encodings, StringComparer.Ordinal);
        var copied = new Dictionary<string, FileChange>(StringComparer.Ordinal);
        foreach (var (from, to) in moves ?? new Dictionary<string, string>())
        {
            if (!Texts.TryGetValue(from, out var before) || Texts.ContainsKey(to) || final.ContainsKey(from) || !final.TryGetValue(to, out var after))
            {
                continue;
            }

            var change = new FileChange(to, FileChangeKind.Added);
            try
            {
                var target = Full(to);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Full(from), target);
                encodings[to] = Encodings.GetValueOrDefault(from, SourceEncoding.Utf8);
                if (string.Equals(before, after, StringComparison.Ordinal))
                {
                    copied[to] = change;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                copied[to] = change with { Error = $"{ex.GetType().Name}: {ex.Message}" };
            }
        }

        return [.. Diff(final).Select(change => copied.GetValueOrDefault(change.Path) ?? WriteOne(change, final, encodings))];
    }

    private string Full(string path) => Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));

    private FileChange WriteOne(FileChange change, IReadOnlyDictionary<string, string> final, Dictionary<string, SourceEncoding> encodings)
    {
        var fullPath = Full(change.Path);
        try
        {
            if (change.Kind == FileChangeKind.Deleted)
            {
                File.Delete(fullPath);
                return change;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            var encoding = encodings.GetValueOrDefault(change.Path, SourceEncoding.Utf8);
            File.WriteAllText(fullPath, final[change.Path], encoding switch
            {
                SourceEncoding.Utf8Bom => new UTF8Encoding(encoderShouldEmitUTF8Identifier: true),
                SourceEncoding.Latin1 => Encoding.Latin1,
                _ => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            });
            return change;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return change with { Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    /// <summary>
    /// A <c>packages</c> folder from a packages.config restore: every restore leaves <c>Id.Version/Id.Version.nupkg</c>
    /// in it. Any other folder named <c>packages</c> is source (NuGet Gallery's <c>Views/Packages</c>).
    /// </summary>
    private static bool IsRestoredPackagesFolder(string folder) =>
        string.Equals(Path.GetFileName(folder), "packages", StringComparison.OrdinalIgnoreCase)
        && Directory.EnumerateDirectories(folder).Any(package => Directory.EnumerateFiles(package, "*.nupkg").Any());

    private static (string Text, SourceEncoding Encoding) Decode(byte[] bytes)
    {
        if (Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return ("", SourceEncoding.Binary);
        }

        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var body = hasBom ? bytes.AsSpan(3) : bytes.AsSpan();
        try
        {
            return (StrictUtf8.GetString(body), hasBom ? SourceEncoding.Utf8Bom : SourceEncoding.Utf8);
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Latin1.GetString(bytes), SourceEncoding.Latin1);
        }
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}
