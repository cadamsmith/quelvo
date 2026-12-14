using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Quelvo.Replay;

/// <summary>
/// Compares two text bodies that are not JSON (ADR 0028, ADR 0032). Each region where the normalized bodies differ is
/// reported as its own diff, with its line and a little context, instead of only the first difference.
/// </summary>
internal static partial class TextBodyComparer
{
    private const int Context = 60;

    /// <summary>How much of a region's own text one side of a diff shows; the full bodies are in the result.</summary>
    private const int MaxRegionLength = 240;

    /// <summary>
    /// For markup: equal tokens between two changed runs that still count as one region, so that
    /// <c>&lt;td&gt;1&lt;/td&gt;&lt;td&gt;2&lt;/td&gt;</c> changing both cells is one region, not two split by
    /// <c>&lt;/td&gt;&lt;td&gt;</c>. Plain text lines are never merged.
    /// </summary>
    private const int MarkupMergeGap = 2;

    /// <summary>
    /// Past this many inserted plus deleted tokens the line-up gives up, and everything between the first and the last
    /// difference is one region. Keeps a body that changed completely from costing seconds.
    /// </summary>
    private const int MaxEdits = 2000;

    /// <param name="ignoreWhitespace">
    /// For HTML and XML: runs of whitespace count as one space, and whitespace between tags as none. Razor on ASP.NET
    /// Core lays out whitespace differently from MVC 5 and Web Forms, and a browser renders both the same. HTML and XML
    /// are lined up tag by tag (and text run by text run), so a page that is all on one line still gets a region per
    /// change; plain text is lined up line by line.
    /// </param>
    public static IReadOnlyList<Diff> Compare(
        string exchangeId, string legacy, string migrated, SideNormalizers normalize, bool ignoreWhitespace,
        int maxDiffs, string field = "body")
    {
        var a = Tokenize(normalize.Legacy(legacy), ignoreWhitespace);
        var b = Tokenize(normalize.Migrated(migrated), ignoreWhitespace);
        if (ignoreWhitespace)
        {
            MoveHiddenInputsToFormEnd(a);
            MoveHiddenInputsToFormEnd(b);
        }

        if (a.Count == b.Count && a.Select(t => t.Key).SequenceEqual(b.Select(t => t.Key), StringComparer.Ordinal))
        {
            // Only noise or markup style differs (ADR 0036): show where in the raw bodies.
            var (rawLegacy, rawMigrated) = Excerpts(legacy, migrated);
            return [new Diff(exchangeId, field, rawLegacy, rawMigrated, DiffClassification.Harmless)];
        }

        var separator = ignoreWhitespace ? string.Empty : "\n";
        var sink = new DiffSink(exchangeId, field, maxDiffs);
        var fields = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var region in Regions(a, b, ignoreWhitespace ? MarkupMergeGap : 0))
        {
            var line = LineAt(a, region.LegacyStart);
            var at = string.Create(CultureInfo.InvariantCulture, $" line {line}");
            var seen = fields.GetValueOrDefault(at) + 1;
            fields[at] = seen;
            if (seen > 1)
            {
                // Several regions on one line (a minified page): keep the fields apart.
                at += string.Create(CultureInfo.InvariantCulture, $" #{seen}");
            }

            var legacyRegion = Join(a, region.LegacyStart, region.LegacyEnd, separator);
            var migratedRegion = Join(b, region.MigratedStart, region.MigratedEnd, separator);
            var skip = Skip(legacyRegion, migratedRegion);
            sink.Add(
                at,
                Show(a, region.LegacyStart, region.LegacyEnd, separator, legacyRegion, skip),
                Show(b, region.MigratedStart, region.MigratedEnd, separator, migratedRegion, skip),
                DiffClassification.Meaningful);
        }

        return sink.Finish();
    }

    /// <summary>A short head of a body, for a body that only one side has.</summary>
    public static string? Excerpt(string? body) =>
        body is null ? null : body.Length <= Context * 2 ? body : body[..(Context * 2)] + "…";

    /// <summary>Each side around the first character where the two differ, prefixed with its line number.</summary>
    internal static (string Legacy, string Migrated) Excerpts(string a, string b)
    {
        var index = 0;
        var shortest = Math.Min(a.Length, b.Length);
        while (index < shortest && a[index] == b[index])
        {
            index++;
        }

        return (Around(a, index), Around(b, index));
    }

    /// <summary>
    /// One token of a body: a line of plain text, or a tag or text run of markup, with the line it starts on. Tokens are
    /// lined up by <c>Key</c>: the text itself, or for a start tag its canonical form (ADR 0036).
    /// <c>Text</c> is what a diff shows.
    /// </summary>
    internal readonly record struct Token(string Text, int Line, string Key)
    {
        public Token(string text, int line) : this(text, line, text)
        {
        }
    }

    /// <summary>A changed run: tokens [Start, End) on each side. One side may be empty (an insertion or deletion).</summary>
    internal readonly record struct Region(int LegacyStart, int LegacyEnd, int MigratedStart, int MigratedEnd);

    internal static List<Token> Tokenize(string text, bool markup)
    {
        var tokens = new List<Token>();
        if (!markup)
        {
            var line = 1;
            foreach (var part in text.Split('\n'))
            {
                tokens.Add(new Token(part, line++));
            }

            return tokens;
        }

        var lineNumber = 1;
        var index = 0;
        while (index < text.Length)
        {
            int end;
            if (text[index] == '<')
            {
                var close = TagEnd(text, index);
                end = close < 0 ? text.Length : close + 1;
            }
            else
            {
                var open = text.IndexOf('<', index);
                end = open < 0 ? text.Length : open;
            }

            var piece = Whitespace().Replace(text[index..end], " ");
            if (piece.Length > 0 && piece != " ")
            {
                tokens.Add(new Token(piece, lineNumber, MarkupTag.Key(piece)));
            }

            lineNumber += text.AsSpan(index, end - index).Count('\n');
            index = end;
        }

        // Whitespace at the very start or end of the body is layout too.
        if (tokens.Count > 0)
        {
            tokens[0] = Retext(tokens[0], tokens[0].Text.TrimStart());
            tokens[^1] = Retext(tokens[^1], tokens[^1].Text.TrimEnd());
        }

        return tokens;

        static Token Retext(Token token, string text) => token with { Text = text, Key = MarkupTag.Key(text) };
    }

    /// <summary>
    /// The index of the <c>&gt;</c> that closes the tag opened at <paramref name="open"/>, or -1. In a start tag a
    /// quoted attribute value is skipped, so a <c>&gt;</c> inside it (a normalizer's <c>&lt;antiforgery-token&gt;</c>,
    /// a script in an <c>onclick</c>) does not end the tag (ADR 0036). If a quote is never closed, the first
    /// <c>&gt;</c> ends the tag, as before.
    /// </summary>
    private static int TagEnd(string text, int open)
    {
        var first = text.IndexOf('>', open + 1);
        if (open + 1 >= text.Length || !char.IsAsciiLetter(text[open + 1]))
        {
            return first;
        }

        for (var i = open + 1; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '>':
                    return i;
                case '"' or '\'' when AfterEquals(text, i):
                    var close = text.IndexOf(text[i], i + 1);
                    if (close < 0)
                    {
                        return first;
                    }

                    i = close;
                    break;
            }
        }

        return first;

        // A quote opens a value only right after '=', whitespace allowed between.
        static bool AfterEquals(string text, int quote)
        {
            var j = quote - 1;
            while (j > 0 && char.IsWhiteSpace(text[j]))
            {
                j--;
            }

            return text[j] == '=';
        }
    }

    /// <summary>
    /// Moves every hidden <c>&lt;input&gt;</c> inside a <c>&lt;form&gt;</c> to just before that form's
    /// <c>&lt;/form&gt;</c>, sorted by name; inputs that share a name keep their order (ADR 0036). Where a hidden input sits inside its form does not change
    /// what the form posts: MVC 5 writes the antiforgery input first, ASP.NET Core last. A hidden input outside a form,
    /// or moved out of its form, stays where it is and still differs. Forms do not nest in HTML; a form without its
    /// <c>&lt;/form&gt;</c> is left alone.
    /// </summary>
    internal static void MoveHiddenInputsToFormEnd(List<Token> tokens)
    {
        for (var start = 0; start < tokens.Count; start++)
        {
            if (!MarkupTag.IsStartTag(tokens[start].Text, "form"))
            {
                continue;
            }

            var end = start + 1;
            while (end < tokens.Count && !MarkupTag.IsEndTag(tokens[end].Text, "form"))
            {
                end++;
            }

            if (end == tokens.Count)
            {
                return;
            }

            var inside = tokens.GetRange(start + 1, end - start - 1);
            // Sorted by name, stably: only inputs that share a name post in an order the app can see.
            var hidden = inside
                .Where(t => MarkupTag.IsHiddenInput(t.Text))
                .OrderBy(t => MarkupTag.Parse(t.Text)?.Attribute("name") ?? string.Empty, StringComparer.Ordinal)
                .ToList();
            if (hidden.Count > 0)
            {
                var rest = inside.Where(t => !MarkupTag.IsHiddenInput(t.Text));
                tokens.RemoveRange(start + 1, inside.Count);
                tokens.InsertRange(start + 1, rest.Concat(hidden));
            }

            start = end;
        }
    }

    /// <summary>
    /// The changed runs between two token lists, in order, from a shortest edit script (Myers). Runs separated by at
    /// most <paramref name="mergeGap"/> equal tokens are merged into one region.
    /// </summary>
    internal static List<Region> Regions(IReadOnlyList<Token> a, IReadOnlyList<Token> b, int mergeGap)
    {
        // Intern the tokens so the line-up compares ints.
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        var x = a.Select(t => Id(t.Key)).ToArray();
        var y = b.Select(t => Id(t.Key)).ToArray();

        // Common head and tail cost nothing to skip.
        var head = 0;
        while (head < x.Length && head < y.Length && x[head] == y[head])
        {
            head++;
        }

        var tail = 0;
        while (tail < x.Length - head && tail < y.Length - head && x[^(tail + 1)] == y[^(tail + 1)])
        {
            tail++;
        }

        var changed = new List<Region>();
        var pairs = Match(x.AsSpan(head, x.Length - head - tail), y.AsSpan(head, y.Length - head - tail));
        if (pairs is null)
        {
            changed.Add(new Region(head, x.Length - tail, head, y.Length - tail));
        }
        else
        {
            // Walk the matched pairs; whatever lies between two of them is a changed run.
            var i = head;
            var j = head;
            foreach (var (pi, pj) in pairs.Select(p => (p.I + head, p.J + head)).Append((x.Length - tail, y.Length - tail)))
            {
                if (pi > i || pj > j)
                {
                    changed.Add(new Region(i, pi, j, pj));
                }

                i = pi + 1;
                j = pj + 1;
            }
        }

        var merged = new List<Region>();
        foreach (var region in changed)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                if (region.LegacyStart - last.LegacyEnd <= mergeGap && region.MigratedStart - last.MigratedEnd <= mergeGap)
                {
                    merged[^1] = last with { LegacyEnd = region.LegacyEnd, MigratedEnd = region.MigratedEnd };
                    continue;
                }
            }

            merged.Add(region);
        }

        return merged;

        int Id(string text)
        {
            if (!ids.TryGetValue(text, out var id))
            {
                id = ids.Count;
                ids[text] = id;
            }

            return id;
        }
    }

    /// <summary>
    /// The pairs of equal positions on a shortest edit path between <paramref name="x"/> and <paramref name="y"/>
    /// (Myers' greedy algorithm), or null when the path needs more than <see cref="MaxEdits"/> edits.
    /// </summary>
    private static List<(int I, int J)>? Match(ReadOnlySpan<int> x, ReadOnlySpan<int> y)
    {
        var n = x.Length;
        var m = y.Length;
        var max = Math.Min(n + m, MaxEdits);
        var offset = max + 1;
        var v = new int[2 * max + 3];

        // trace[d] holds v for diagonals -d..d as it was before round d: what the walk back from round d reads.
        var trace = new List<int[]>();

        for (var d = 0; d <= max; d++)
        {
            trace.Add(v.AsSpan(offset - d, 2 * d + 1).ToArray());
            for (var k = -d; k <= d; k += 2)
            {
                var i = k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1])
                    ? v[offset + k + 1]
                    : v[offset + k - 1] + 1;
                var j = i - k;
                while (i < n && j < m && x[i] == y[j])
                {
                    i++;
                    j++;
                }

                v[offset + k] = i;
                if (i >= n && j >= m)
                {
                    return Backtrack(trace, n, m, d);
                }
            }
        }

        return null;
    }

    private static List<(int I, int J)> Backtrack(List<int[]> trace, int n, int m, int edits)
    {
        var pairs = new List<(int I, int J)>();
        var i = n;
        var j = m;
        for (var d = edits; d > 0; d--)
        {
            var v = trace[d];
            var k = i - j;
            var down = k == -d || (k != d && v[k - 1 + d] < v[k + 1 + d]);
            var previousK = down ? k + 1 : k - 1;
            var previousI = v[previousK + d];
            var previousJ = previousI - previousK;

            // The equal run walked after this round's single insertion or deletion.
            while (i > previousI && j > previousJ)
            {
                i--;
                j--;
                pairs.Add((i, j));
            }

            i = previousI;
            j = previousJ;
        }

        // The equal run before the first edit.
        while (i > 0 && j > 0)
        {
            i--;
            j--;
            pairs.Add((i, j));
        }

        pairs.Reverse();
        return pairs;
    }

    private static int LineAt(IReadOnlyList<Token> tokens, int index) =>
        index < tokens.Count ? tokens[index].Line : tokens.Count > 0 ? tokens[^1].Line : 1;

    /// <summary>
    /// One side of a region: its line, a little of what comes before, the region's own tokens, and a little of what
    /// comes after. An empty region shows only the context, so the other side shows what was added there.
    /// </summary>
    private static string Join(IReadOnlyList<Token> tokens, int start, int end, string separator) =>
        string.Join(separator, tokens.Skip(start).Take(end - start).Select(t => t.Text));

    /// <summary>
    /// How much of the start both regions share to leave out, so the excerpt shows where they part: a long tag that
    /// differs only in its last attribute. Nothing when the first difference already shows.
    /// </summary>
    private static int Skip(string legacy, string migrated)
    {
        if (legacy.Length <= MaxRegionLength && migrated.Length <= MaxRegionLength)
        {
            return 0;
        }

        var shared = legacy.AsSpan().CommonPrefixLength(migrated);
        return shared <= MaxRegionLength - Context ? 0 : shared - Context;
    }

    private static string Show(IReadOnlyList<Token> tokens, int start, int end, string separator, string region, int skip)
    {
        var shown = new StringBuilder();
        shown.Append(CultureInfo.InvariantCulture, $"line {LineAt(tokens, start)}: ");

        var before = string.Join(separator, tokens.Take(start).Select(t => t.Text));
        if (before.Length > Context)
        {
            shown.Append('…').Append(before, before.Length - Context, Context);
        }
        else
        {
            shown.Append(before);
        }

        if (start > 0)
        {
            shown.Append(separator);
        }

        if (skip > 0)
        {
            // Both sides leave out the same shared start (Skip).
            shown.Append('…');
            region = region[skip..];
        }

        shown.Append(region.Length > MaxRegionLength ? string.Concat(region.AsSpan(0, MaxRegionLength), "…") : region);

        if (end < tokens.Count)
        {
            shown.Append(separator);
            var after = string.Join(separator, tokens.Skip(end).Select(t => t.Text));
            shown.Append(after.Length > Context ? string.Concat(after.AsSpan(0, Context), "…") : after);
        }
        else
        {
            shown.Append(" <end>");
        }

        return shown.ToString();
    }

    private static string Around(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < index && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        var start = Math.Max(0, index - Context);
        var end = Math.Min(text.Length, index + Context);
        var excerpt = new StringBuilder();
        excerpt.Append(CultureInfo.InvariantCulture, $"line {line}: ");
        if (start > 0)
        {
            excerpt.Append('…');
        }

        excerpt.Append(text, start, end - start);
        if (end < text.Length)
        {
            excerpt.Append('…');
        }

        if (index >= text.Length)
        {
            excerpt.Append(" <end>");
        }

        return excerpt.ToString();
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
