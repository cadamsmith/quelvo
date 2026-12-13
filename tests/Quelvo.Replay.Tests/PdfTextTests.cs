using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Quelvo.Replay.Tests;

/// <summary>PDF downloads are compared by their text, not bytes (#96, ADR 0071). PDFs are built here.</summary>
public class PdfTextTests
{
    /// <summary>A PDF with one page per entry; each line is (x, y, text), drawn in the order given.</summary>
    internal static byte[] Pdf(string producer, params (double X, double Y, string Text)[][] pages)
    {
        var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Producer = producer;
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var lines in pages)
        {
            var page = builder.AddPage(595, 842);
            foreach (var (x, y, text) in lines)
            {
                page.AddText(text, 12, new PdfPoint(x, y), font);
            }
        }

        return builder.Build();
    }

    // An invoice as one library writes it: header first, top to bottom.
    internal static byte[] Invoice(string producer = "Legacy PDF library", string total = "12.50") => Pdf(
        producer,
        [(50, 800, "Invoice 1001"), (50, 780, "Customer"), (200, 780, "Ada Lovelace"), (50, 760, "Total"), (200, 760, total)]);

    // The same invoice from another library: drawn in another order, the value cells first.
    private static byte[] InvoiceRedrawn(string total = "12.50") => Pdf(
        "Modern PDF library",
        [(200, 760, total), (200, 780, "Ada Lovelace"), (50, 760, "Total"), (50, 800, "Invoice 1001"), (50, 780, "Customer")]);

    private static ResponseSnapshot Snapshot(byte[] bytes) =>
        new(200, new Dictionary<string, string> { ["Content-Type"] = "application/pdf" }, null, null,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)), bytes.Length, PdfText.TryExtract(bytes));

    private static readonly NormalizingDiffEngine Engine = NormalizingDiffEngine.CreateDefault();

    [Fact]
    public void Text_is_read_line_by_line_in_reading_order()
    {
        PdfText.TryExtract(Invoice()).ShouldBe(
            "page 1\tInvoice 1001\npage 1\tCustomer Ada Lovelace\npage 1\tTotal 12.50\n");
    }

    [Fact]
    public void The_drawing_order_and_the_metadata_do_not_count()
    {
        var legacy = Invoice();
        var migrated = InvoiceRedrawn();

        legacy.ShouldNotBe(migrated);
        PdfText.TryExtract(migrated).ShouldBe(PdfText.TryExtract(legacy));
    }

    [Fact]
    public void Pages_are_kept_apart()
    {
        var pdf = Pdf("p", [(50, 800, "One")], [(50, 800, "Two")]);

        PdfText.TryExtract(pdf).ShouldBe("page 1\tOne\npage 2\tTwo\n");
    }

    [Fact]
    public void A_page_without_words_still_counts()
    {
        var pdf = Pdf("p", [(50, 800, "One")], []);

        PdfText.TryExtract(pdf).ShouldBe("page 1\tOne\npage 2\n");
    }

    [Fact]
    public void A_pdf_without_words_is_not_read()
    {
        PdfText.TryExtract(Pdf("p", [])).ShouldBeNull();
    }

    [Theory]
    [InlineData("not a pdf")]
    [InlineData("%PDF-1.7 but nothing after the header")]
    public void Bytes_that_are_not_a_readable_pdf_are_not_read(string content)
    {
        PdfText.TryExtract(System.Text.Encoding.ASCII.GetBytes(content)).ShouldBeNull();
    }

    [Fact]
    public void Same_text_in_different_bytes_is_harmless()
    {
        var diff = Engine.Compare("1", Snapshot(Invoice()), Snapshot(InvoiceRedrawn())).ShouldHaveSingleItem();

        diff.Classification.ShouldBe(DiffClassification.Harmless);
        diff.Legacy.ShouldNotBeNull().ShouldStartWith("bytes differ, content equal");
    }

    [Fact]
    public void A_changed_line_is_meaningful_and_shows_the_line()
    {
        var diff = Engine.Compare("1", Snapshot(Invoice()), Snapshot(InvoiceRedrawn(total: "13.00"))).ShouldHaveSingleItem();

        diff.Classification.ShouldBe(DiffClassification.Meaningful);
        diff.Legacy.ShouldNotBeNull().ShouldContain("Total 12.50");
        diff.Migrated.ShouldNotBeNull().ShouldContain("Total 13.00");
    }

    [Fact]
    public void A_pdf_against_a_spreadsheet_is_meaningful()
    {
        var spreadsheet = SpreadsheetTextTests.SharedStyle();
        var migrated = new ResponseSnapshot(200, new Dictionary<string, string>(), null, null, "FFFF0000FFFF0000", spreadsheet.Length,
            SpreadsheetText.TryExtract(spreadsheet));

        Engine.Compare("1", Snapshot(Invoice()), migrated).ShouldContain(d => d.Classification == DiffClassification.Meaningful);
    }
}
