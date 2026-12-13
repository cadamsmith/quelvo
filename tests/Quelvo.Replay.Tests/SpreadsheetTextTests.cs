using System.IO.Compression;
using System.Text;

namespace Quelvo.Replay.Tests;

/// <summary>Spreadsheet downloads are compared by cell values, not bytes (#96, ADR 0070). Workbooks are built here.</summary>
public class SpreadsheetTextTests
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    internal const string Xlsx = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>A minimal xlsx: one or more sheets (name, sheetData XML), optional shared strings, optional styles.</summary>
    internal static byte[] Workbook(
        (string Name, string SheetData)[] sheets, string[]? sharedStrings = null, bool withStyles = false, bool reverseParts = false)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string xml)
            {
                var entry = zip.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(xml);
            }

            Part("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            Part("_rels/.rels",
                $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"{Rel}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");

            var sheetList = new StringBuilder();
            var rels = new StringBuilder();
            for (var i = 0; i < sheets.Length; i++)
            {
                // reverseParts: sheet 1 is stored as the last file, so order must come from workbook.xml.
                var file = reverseParts ? sheets.Length - i : i + 1;
                sheetList.Append($"<sheet name=\"{sheets[i].Name}\" sheetId=\"{i + 1}\" r:id=\"rId{i + 1}\"/>");
                rels.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet{file}.xml\"/>");
                Part($"xl/worksheets/sheet{file}.xml", $"<worksheet xmlns=\"{Main}\"><sheetData>{sheets[i].SheetData}</sheetData></worksheet>");
            }

            if (sharedStrings is not null)
            {
                rels.Append($"<Relationship Id=\"rIdS\" Type=\"{Rel}/sharedStrings\" Target=\"/xl/sharedStrings.xml\"/>");
                Part("xl/sharedStrings.xml",
                    $"<sst xmlns=\"{Main}\">{string.Concat(sharedStrings.Select(s => $"<si>{s}</si>"))}</sst>");
            }

            if (withStyles)
            {
                rels.Append($"<Relationship Id=\"rIdT\" Type=\"{Rel}/styles\" Target=\"styles.xml\"/>");
                Part("xl/styles.xml", $"<styleSheet xmlns=\"{Main}\"><numFmts count=\"1\"/></styleSheet>");
            }

            Part("xl/workbook.xml", $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Rel}\"><sheets>{sheetList}</sheets></workbook>");
            Part("xl/_rels/workbook.xml.rels",
                $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">{rels}</Relationships>");
        }

        return stream.ToArray();
    }

    // What one writer produces: shared strings, cell references, numbers spelled with a trailing zero.
    internal static byte[] SharedStyle() => Workbook(
        [("Orders", "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"B1\" t=\"s\"><v>1</v></c></row>"
            + "<row r=\"2\"><c r=\"A2\" t=\"s\"><v>2</v></c><c r=\"B2\"><v>12.50</v></c><c r=\"C2\" s=\"3\"/></row>"
            + "<row r=\"3\"><c r=\"B3\"><f>SUM(B2:B2)</f><v>12.5</v></c><c r=\"C3\" t=\"b\"><v>1</v></c></row>")],
        ["<t>Customer</t>", "<t>Total</t>", "<r><rPr><b/></rPr><t>Ada</t></r><r><t> Lovelace</t></r><rPh><t>ignored</t></rPh>"],
        withStyles: true);

    // The same cells from another writer: inline strings, no references, no styles.
    internal static byte[] InlineStyle(string total = "12.5") => Workbook(
        [("Orders", "<row><c t=\"inlineStr\"><is><t>Customer</t></is></c><c t=\"inlineStr\"><is><t>Total</t></is></c></row>"
            + $"<row><c t=\"inlineStr\"><is><t>Ada Lovelace</t></is></c><c><v>{total}</v></c></row>"
            + "<row><c r=\"B3\"><f>SUM(B2:B2)</f><v>12.5</v></c><c t=\"b\"><v>1</v></c></row>")]);

    private static ResponseSnapshot Snapshot(byte[] bytes, string contentType = Xlsx) =>
        new(200, new Dictionary<string, string> { ["Content-Type"] = contentType }, null, null,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), bytes.Length,
            SpreadsheetText.TryExtract(bytes));

    [Fact]
    public void Cells_are_read_in_sheet_order_with_shared_strings_resolved_and_numbers_canonical()
    {
        SpreadsheetText.TryExtract(SharedStyle()).ShouldBe(
            "Orders!A1\tCustomer\nOrders!B1\tTotal\nOrders!A2\tAda Lovelace\nOrders!B2\t12.5\nOrders!B3\t12.5\nOrders!C3\tTRUE\n");
    }

    [Fact]
    public void Two_writers_with_the_same_cells_read_the_same()
    {
        SpreadsheetText.TryExtract(InlineStyle()).ShouldBe(SpreadsheetText.TryExtract(SharedStyle()));
    }

    [Fact]
    public void Sheets_follow_the_workbook_not_the_file_names()
    {
        var workbook = Workbook(
            [("First", "<row r=\"1\"><c r=\"A1\"><v>1</v></c></row>"), ("Second", "<row r=\"1\"><c r=\"A1\"><v>2</v></c></row>")],
            reverseParts: true);

        SpreadsheetText.TryExtract(workbook).ShouldBe("First!A1\t1\nSecond!A1\t2\n");
    }

    [Fact]
    public void A_formula_without_a_cached_value_is_shown_as_the_formula()
    {
        var workbook = Workbook([("S", "<row r=\"1\"><c r=\"A1\"><f>A2*2</f></c><c r=\"B1\" t=\"inlineStr\"><is><t>a\tb\nc</t></is></c></row>")]);

        SpreadsheetText.TryExtract(workbook).ShouldBe("S!A1\t=A2*2\nS!B1\ta\\tb\\nc\n");
    }

    [Theory]
    [InlineData(new byte[] { 1, 2, 3, 4 })]
    [InlineData(new byte[] { (byte)'P', (byte)'K', 3, 4, 5, 6 })]
    public void Bytes_that_are_not_a_workbook_are_not_read(byte[] bytes)
    {
        SpreadsheetText.TryExtract(bytes).ShouldBeNull();
    }

    [Fact]
    public void A_zip_that_is_not_a_spreadsheet_is_not_read()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            writer.Write("<document/>");
        }

        SpreadsheetText.TryExtract(stream.ToArray()).ShouldBeNull();
    }

    [Fact]
    public void A_shared_string_index_out_of_range_is_not_read()
    {
        var workbook = Workbook([("S", "<row r=\"1\"><c r=\"A1\" t=\"s\"><v>5</v></c></row>")], ["<t>only</t>"]);

        SpreadsheetText.TryExtract(workbook).ShouldBeNull();
    }

    // In the diff engine

    private static readonly NormalizingDiffEngine Engine = NormalizingDiffEngine.CreateDefault();

    [Fact]
    public void Same_cells_in_different_bytes_are_harmless()
    {
        var diff = Engine.Compare("1", Snapshot(SharedStyle()), Snapshot(InlineStyle())).ShouldHaveSingleItem();

        diff.Classification.ShouldBe(DiffClassification.Harmless);
        diff.Legacy.ShouldNotBeNull().ShouldStartWith("bytes differ, content equal");
    }

    [Fact]
    public void A_changed_cell_is_meaningful_and_names_the_cell()
    {
        var diff = Engine.Compare("1", Snapshot(SharedStyle()), Snapshot(InlineStyle(total: "13"))).ShouldHaveSingleItem();

        diff.Classification.ShouldBe(DiffClassification.Meaningful);
        diff.Legacy.ShouldNotBeNull().ShouldContain("Orders!B2\t12.5");
        diff.Migrated.ShouldNotBeNull().ShouldContain("Orders!B2\t13");
    }

    [Fact]
    public void A_timestamp_of_this_run_in_a_cell_is_noise_like_in_any_body()
    {
        static byte[] Generated(DateTimeOffset at) => Workbook(
            [("S", $"<row r=\"1\"><c r=\"A1\" t=\"str\"><v>Generated {at.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}</v></c></row>")]);
        var engine = NormalizingDiffEngine.CreateDefault();
        var now = DateTimeOffset.UtcNow;

        engine.Compare("1", Snapshot(Generated(now)), Snapshot(Generated(now.AddSeconds(7))))
            .ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Harmless);
    }

    [Fact]
    public void A_stored_date_in_a_cell_that_differs_is_meaningful()
    {
        var legacy = Workbook([("S", "<row r=\"1\"><c r=\"A1\" t=\"str\"><v>Due 2026-01-31</v></c></row>")]);
        var migrated = Workbook([("S", "<row r=\"1\"><c r=\"A1\" t=\"str\"><v>Due 2026-01-30</v></c></row>")]);

        Engine.Compare("1", Snapshot(legacy), Snapshot(migrated))
            .ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Meaningful);
    }

    private static readonly NormalizingDiffEngine WithOrigins =
        NormalizingDiffEngine.CreateDefault(new Uri("http://legacy.test/"), new Uri("http://migrated.test/"));

    private static byte[] Link(string url) =>
        Workbook([("S", $"<row r=\"1\"><c r=\"A1\" t=\"str\"><v>{url}orders/1</v></c></row>")]);

    [Fact]
    public void A_cell_that_still_links_to_the_legacy_app_is_meaningful_even_in_the_same_bytes()
    {
        var workbook = Link("http://legacy.test/");

        WithOrigins.Compare("1", Snapshot(workbook), Snapshot(workbook))
            .ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Meaningful);
    }

    [Fact]
    public void A_cell_that_links_to_each_side_s_own_origin_is_harmless()
    {
        WithOrigins.Compare("1", Snapshot(Link("http://legacy.test/")), Snapshot(Link("http://migrated.test/")))
            .ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Harmless);
    }

    [Fact]
    public void A_workbook_against_an_unreadable_body_is_still_a_binary_difference()
    {
        var diff = Engine.Compare("1", Snapshot(SharedStyle()), Snapshot([(byte)'P', (byte)'K', 1, 2])).ShouldHaveSingleItem();

        diff.Classification.ShouldBe(DiffClassification.Meaningful);
        diff.Legacy.ShouldNotBeNull().ShouldStartWith("binary body differs");
    }
}
