using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Quelvo.Replay;

/// <summary>
/// The cell values of an xlsx workbook as text, one line per cell (<c>Sheet1!B2&#9;42</c>), so two spreadsheets that a
/// reader sees as the same compare equal even when their bytes differ (#96, ADR 0070). Styles, column widths, shared
/// versus inline strings and how a number is spelled (<c>1</c> or <c>1.0</c>) do not count.
/// </summary>
internal static class SpreadsheetText
{
    /// <summary>Past this many characters in one part, or this many cells in all, the body is compared by hash.</summary>
    private const long MaxCharactersPerPart = 64L * 1024 * 1024;

    private const int MaxCells = 1_000_000;

    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = MaxCharactersPerPart,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    /// <summary>The workbook's cells as text, or null when the bytes are not a readable xlsx (or xlsm) workbook.</summary>
    public static string? TryExtract(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K')
        {
            return null;
        }

        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
            var parts = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in zip.Entries)
            {
                parts.TryAdd(entry.FullName.TrimStart('/'), entry);
            }

            return Extract(parts);
        }
        // Any malformed workbook (a broken zip, bad XML, duplicate relationship ids) is compared by hash instead.
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or FormatException
            or OverflowException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static string? Extract(Dictionary<string, ZipArchiveEntry> parts)
    {
        var workbookPath = Relationships(parts, "_rels/.rels", string.Empty)
            .FirstOrDefault(r => r.Type.EndsWith("/officeDocument", StringComparison.Ordinal)).Target
            ?? "xl/workbook.xml";
        if (!parts.TryGetValue(workbookPath, out var workbook))
        {
            return null;
        }

        // A docx or pptx is a zip with an office document too, but it has no sheets.
        var sheets = Sheets(workbook);
        if (sheets.Count == 0)
        {
            return null;
        }

        var folder = Folder(workbookPath);
        var relsPath = folder + "_rels/" + workbookPath[folder.Length..] + ".rels";
        var rels = Relationships(parts, relsPath, folder);
        var targets = rels.ToDictionary(r => r.Id, r => r.Target, StringComparer.Ordinal);
        var sharedStringsPath = rels.FirstOrDefault(r => r.Type.EndsWith("/sharedStrings", StringComparison.Ordinal)).Target;
        var shared = sharedStringsPath is not null && parts.TryGetValue(sharedStringsPath, out var sst)
            ? SharedStrings(sst)
            : [];

        var text = new StringBuilder();
        var cells = 0;
        foreach (var (name, id) in sheets)
        {
            if (id is null || !targets.TryGetValue(id, out var target) || !parts.TryGetValue(target, out var sheet))
            {
                return null;
            }

            if (!AppendCells(text, name, sheet, shared, ref cells))
            {
                return null;
            }
        }

        return text.ToString();
    }

    private static List<(string Name, string? Id)> Sheets(ZipArchiveEntry workbook)
    {
        var sheets = new List<(string, string?)>();
        using var reader = Open(workbook);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "sheet")
            {
                sheets.Add((reader.GetAttribute("name") ?? string.Empty, RelationshipId(reader)));
            }
        }

        return sheets;
    }

    // r:id, in the transitional or the strict relationships namespace.
    private static string? RelationshipId(XmlReader reader)
    {
        for (var i = 0; i < reader.AttributeCount; i++)
        {
            reader.MoveToAttribute(i);
            if (reader.LocalName == "id" && reader.NamespaceURI.Length > 0)
            {
                var value = reader.Value;
                reader.MoveToElement();
                return value;
            }
        }

        reader.MoveToElement();
        return null;
    }

    private static List<(string Id, string Type, string Target)> Relationships(
        Dictionary<string, ZipArchiveEntry> parts, string path, string folder)
    {
        var rels = new List<(string, string, string)>();
        if (!parts.TryGetValue(path, out var entry))
        {
            return rels;
        }

        using var reader = Open(entry);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship"
                && reader.GetAttribute("TargetMode") is not "External")
            {
                rels.Add((
                    reader.GetAttribute("Id") ?? string.Empty,
                    reader.GetAttribute("Type") ?? string.Empty,
                    Resolve(folder, reader.GetAttribute("Target") ?? string.Empty)));
            }
        }

        return rels;
    }

    private static List<string> SharedStrings(ZipArchiveEntry entry)
    {
        var strings = new List<string>();
        using var reader = Open(entry);
        var current = new StringBuilder();
        var phonetic = 0;
        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "t" && phonetic == 0)
            {
                // Moves past the end tag on its own.
                current.Append(reader.ReadElementContentAsString());
                continue;
            }

            switch (reader.NodeType)
            {
                case XmlNodeType.Element when reader.LocalName == "si":
                    current.Clear();
                    if (reader.IsEmptyElement)
                    {
                        strings.Add(string.Empty);
                    }

                    break;
                case XmlNodeType.Element when reader.LocalName == "rPh" && !reader.IsEmptyElement:
                    phonetic++;
                    break;
                case XmlNodeType.EndElement when reader.LocalName == "rPh":
                    phonetic--;
                    break;
                case XmlNodeType.EndElement when reader.LocalName == "si":
                    strings.Add(current.ToString());
                    break;
            }

            reader.Read();
        }

        return strings;
    }

    private static bool AppendCells(StringBuilder text, string sheetName, ZipArchiveEntry sheet, List<string> shared, ref int cells)
    {
        using var reader = Open(sheet);
        var row = 0;
        var column = 0;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            if (reader.LocalName == "row")
            {
                row = int.TryParse(reader.GetAttribute("r"), NumberStyles.None, CultureInfo.InvariantCulture, out var r) ? r : row + 1;
                column = 0;
            }
            else if (reader.LocalName == "c")
            {
                var reference = reader.GetAttribute("r");
                if (reference is not null && TryParseReference(reference, out var refRow, out var refColumn))
                {
                    row = refRow;
                    column = refColumn;
                }
                else
                {
                    column++;
                }

                var value = CellValue(reader, reader.GetAttribute("t"), shared);
                if (value is null)
                {
                    continue;
                }

                if (++cells > MaxCells)
                {
                    return false;
                }

                text.Append(sheetName).Append('!').Append(ColumnName(column))
                    .Append(row.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(Escape(value)).Append('\n');
            }
        }

        return true;
    }

    /// <summary>
    /// The cell's value as a reader sees it, or null for a cell that holds only a style. A formula without a cached
    /// value (EPPlus writes those unless the workbook was calculated) is shown as the formula.
    /// </summary>
    private static string? CellValue(XmlReader reader, string? type, List<string> shared)
    {
        if (reader.IsEmptyElement)
        {
            return null;
        }

        string? value = null;
        string? formula = null;
        string? inline = null;
        var depth = reader.Depth;
        reader.Read();
        while (!reader.EOF && reader.Depth > depth)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                // Each ReadElementContentAsString moves past the end tag on its own.
                if (reader.LocalName == "v" && reader.Depth == depth + 1)
                {
                    value = reader.ReadElementContentAsString();
                    continue;
                }

                if (reader.LocalName == "f" && reader.Depth == depth + 1)
                {
                    formula = reader.ReadElementContentAsString();
                    continue;
                }

                if (reader.LocalName == "t")
                {
                    inline = (inline ?? string.Empty) + reader.ReadElementContentAsString();
                    continue;
                }
            }

            reader.Read();
        }

        if (type == "inlineStr")
        {
            return inline;
        }

        if (value is null)
        {
            return string.IsNullOrEmpty(formula) ? null : "=" + formula;
        }

        return type switch
        {
            "s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < shared.Count
                ? shared[index]
                : throw new FormatException("shared string index out of range"),
            "b" => value.Trim() == "1" ? "TRUE" : "FALSE",
            "str" or "e" or "d" => value,
            _ => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? number.ToString("R", CultureInfo.InvariantCulture)
                : value,
        };
    }

    private static bool TryParseReference(string reference, out int row, out int column)
    {
        row = 0;
        column = 0;
        var i = 0;
        while (i < reference.Length && char.IsAsciiLetter(reference[i]))
        {
            column = (column * 26) + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
            i++;
        }

        return i > 0 && column > 0
            && int.TryParse(reference.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out row) && row > 0;
    }

    private static string ColumnName(int column)
    {
        var name = string.Empty;
        while (column > 0)
        {
            column--;
            name = (char)('A' + (column % 26)) + name;
            column /= 26;
        }

        return name;
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal);

    private static XmlReader Open(ZipArchiveEntry entry) => XmlReader.Create(entry.Open(), Settings);

    private static string Folder(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? string.Empty : path[..(slash + 1)];
    }

    /// <summary>A relationship target as a part name: relative to the source part's folder, or absolute.</summary>
    private static string Resolve(string folder, string target)
    {
        var path = target.StartsWith('/') ? target.TrimStart('/') : folder + target;
        var segments = new List<string>();
        foreach (var segment in path.Split('/'))
        {
            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }
            }
            else if (segment is not "." and not "")
            {
                segments.Add(segment);
            }
        }

        return string.Join('/', segments);
    }
}
