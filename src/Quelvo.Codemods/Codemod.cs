namespace Quelvo.Codemods;

/// <summary>A file as a codemod sees it: a path (for matching) and its text.</summary>
public sealed record CodemodFile(string Path, string Content);

/// <summary>
/// A deterministic rewrite. Rules for every codemod:
/// it is pure (no I/O), idempotent (applying twice equals applying once),
/// and unit-tested with before/after fixtures.
/// </summary>
public interface ICodemod
{
    string Name { get; }

    bool CanApply(CodemodFile file);

    /// <summary>Returns the rewritten file, or the same instance when nothing changes.</summary>
    CodemodFile Apply(CodemodFile file);
}
