using NUglify;
using NUglify.JavaScript;

namespace Quelvo.Replay;

/// <summary>
/// Whether two script bodies are the same code laid out differently (ADR 0189). A bundling library can minify a
/// bundle as one script or file by file: DragonBundles joins its files with a line break where System.Web.Optimization
/// served one line, and a migrated site may serve a source map comment the legacy one did not.
/// </summary>
/// <remarks>
/// Both bodies are minified with the same settings and the results compared. Minifying keeps what a script does, so
/// equal output means the difference is only whitespace, line breaks or comments. That is safer than a text rule: a
/// line break after <c>// a comment;</c> ends the comment, and joining the lines would hide the next statement, which
/// the minifier sees. A body the minifier can't parse is never called the same.
/// </remarks>
internal static class ScriptBodies
{
    private static readonly CodeSettings Settings = new()
    {
        // Comments never change what a script does, including /*! license */ ones.
        PreserveImportantComments = false,
    };

    public static bool SameCode(string legacy, string migrated)
    {
        if (string.Equals(legacy, migrated, StringComparison.Ordinal))
        {
            return false; // nothing to explain: the text comparer reports no difference
        }

        return Minified(legacy) is { } a && Minified(migrated) is { } b && string.Equals(a, b, StringComparison.Ordinal);
    }

    private static string? Minified(string script)
    {
        var result = Uglify.Js(script, Settings);
        return result.HasErrors ? null : result.Code;
    }
}
