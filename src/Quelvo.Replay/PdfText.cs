using System.Globalization;
using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Quelvo.Replay;

/// <summary>
/// The text of a PDF as a reader sees it, one line per text line (<c>page 1&#9;Total 12.50</c>), so two PDFs with the
/// same words in the same places compare equal even when their bytes differ (#96, ADR 0071). Words are put in reading
/// order by position, not by the order the writer drew them; fonts, metadata (creation date, producer) and drawing are
/// ignored.
/// </summary>
internal static class PdfText
{
    /// <summary>Past this many pages or characters the body is compared by hash.</summary>
    private const int MaxPages = 2_000;

    private const int MaxCharacters = 64 * 1024 * 1024;

    /// <summary>
    /// The PDF's text, or null when the bytes are not a PDF replay can read (encrypted, damaged) or it has no words.
    /// </summary>
    public static string? TryExtract(byte[] bytes)
    {
        if (!LooksLikePdf(bytes))
        {
            return null;
        }

        try
        {
            using var document = PdfDocument.Open(bytes, new ParsingOptions { UseLenientParsing = true });
            if (document.NumberOfPages > MaxPages)
            {
                return null;
            }

            var text = new StringBuilder();
            var words = false;
            foreach (var page in document.GetPages())
            {
                var number = page.Number.ToString(CultureInfo.InvariantCulture);
                var lines = Lines(page.GetWords()).ToList();
                if (lines.Count == 0)
                {
                    // A page without words still counts, so a page added or lost is a difference.
                    text.Append("page ").Append(number).Append('\n');
                    continue;
                }

                words = true;
                foreach (var line in lines)
                {
                    text.Append("page ").Append(number).Append('\t').Append(line).Append('\n');
                    if (text.Length > MaxCharacters)
                    {
                        return null;
                    }
                }
            }

            // No words at all (scanned pages, only images): nothing to compare by text.
            return words ? text.ToString() : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A third-party parser on untrusted bytes throws many kinds of exception: any of them means "compare by hash".
            return null;
        }
    }

    // "%PDF-" in the first kilobyte, as readers allow a little junk before the header.
    private static bool LooksLikePdf(byte[] bytes)
    {
        ReadOnlySpan<byte> header = "%PDF-"u8;
        return bytes.AsSpan(0, Math.Min(bytes.Length, 1024)).IndexOf(header) >= 0;
    }

    /// <summary>
    /// Words grouped into lines by baseline (top of the page first), each line's words left to right, joined by one
    /// space. Two writers that draw the same line in another order, or space it differently, give the same line.
    /// </summary>
    private static IEnumerable<string> Lines(IEnumerable<Word> words)
    {
        var placed = words
            .Where(w => !string.IsNullOrWhiteSpace(w.Text))
            .Select(w => (Word: w, Baseline: w.Letters.Count > 0 ? w.Letters[0].StartBaseLine.Y : w.BoundingBox.Bottom))
            .OrderByDescending(w => w.Baseline)
            .ThenBy(w => w.Word.BoundingBox.Left)
            .ToList();

        var line = new List<(Word Word, double Baseline)>();
        foreach (var word in placed)
        {
            if (line.Count > 0 && Math.Abs(line[0].Baseline - word.Baseline) > Tolerance(line[0].Word))
            {
                yield return Join(line);
                line.Clear();
            }

            line.Add(word);
        }

        if (line.Count > 0)
        {
            yield return Join(line);
        }
    }

    // A third of the text height, at least one point: a subscript or a slightly raised word stays on its line.
    private static double Tolerance(Word word) => Math.Max(1, word.BoundingBox.Height / 3);

    private static string Join(List<(Word Word, double Baseline)> line) =>
        string.Join(' ', line.OrderBy(w => w.Word.BoundingBox.Left).Select(w => w.Word.Text.Trim()));
}
