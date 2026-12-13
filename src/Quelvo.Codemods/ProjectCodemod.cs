namespace Quelvo.Codemods;

/// <summary>
/// A project as a project codemod sees it: the project file's path and every file under the project's folder, by
/// path relative to that folder with '/' separators. Text files carry their content; a binary file may map to an
/// empty string, since its name is all a project codemod needs. Build output (<c>bin</c>, <c>obj</c>) is left out.
/// </summary>
public sealed record ProjectSnapshot(string ProjectFile, IReadOnlyDictionary<string, string> Files)
{
    public string ProjectText => Files[ProjectFile];

    /// <summary>
    /// Read-only snapshots of the projects this one names in its <c>&lt;ProjectReference&gt;</c> items, where they are
    /// in the tree being migrated (ADR 0078). Direct references only: their own <see cref="References"/> are empty.
    /// A codemod reads them to decide what to write in this project; it never changes them.
    /// </summary>
    public IReadOnlyList<ProjectSnapshot> References { get; init; } = [];
}

/// <summary>
/// What a project codemod changes. <see cref="Files"/> maps a relative path to its new content, or to null to delete
/// it. <see cref="Notes"/> are things a person should look at, for the report.
/// </summary>
public sealed record ProjectChanges(IReadOnlyDictionary<string, string?> Files, IReadOnlyList<string> Notes)
{
    public static ProjectChanges None { get; } = new(new Dictionary<string, string?>(), []);

    /// <summary>
    /// Files to move, old relative path to new, applied before <see cref="Files"/> (ADR 0081). A move keeps the file's
    /// bytes, binary files included, which a snapshot holds only as an empty string.
    /// </summary>
    public IReadOnlyDictionary<string, string> Moves { get; init; } = new Dictionary<string, string>();

    public bool IsEmpty => Files.Count == 0 && Moves.Count == 0;
}

/// <summary>
/// A deterministic rewrite that needs more than one file (ADR 0017). Same rules as <see cref="ICodemod"/>: pure (no
/// I/O; the caller reads the snapshot and writes the changes), idempotent (applying it to the result changes nothing),
/// and tested with before/after fixtures, here whole folders.
/// </summary>
public interface IProjectCodemod
{
    string Name { get; }

    bool CanApply(ProjectSnapshot project);

    ProjectChanges Apply(ProjectSnapshot project);
}
