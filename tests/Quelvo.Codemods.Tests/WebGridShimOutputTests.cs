using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Http;
using Quelvo.Shims.SystemWebHelpers;

namespace Quelvo.Codemods.Tests;

/// <summary>What the WebGrid shim writes, pinned against the generated _WebGridRenderer of ASP.NET Web Stack (ADR 0230).</summary>
public class WebGridShimOutputTests
{
    public sealed class Tide
    {
        public string Name { get; set; } = "";

        public int Height { get; set; }
    }

    private static HttpContext Context(string query, string pathBase = "")
    {
        var context = new DefaultHttpContext();
        context.Request.PathBase = pathBase;
        context.Request.Path = "/tides";
        context.Request.QueryString = new QueryString(query);
        return context;
    }

    private static string Html(IHtmlContent content)
    {
        using var writer = new StringWriter();
        content.WriteTo(writer, System.Text.Encodings.Web.HtmlEncoder.Default);
        return writer.ToString();
    }

    private static Tide[] Tides(int count) => [.. Enumerable.Range(1, count).Select(i => new Tide { Name = $"T{i:00}", Height = i })];

    [Fact]
    public void A_precomputed_page_without_a_header_gets_the_pager_in_its_footer_and_keeps_the_query()
    {
        // Bonobo's commit list: Bind(rows, null, false, total), displayHeader: false, mode: All.
        var grid = new WebGrid(Context("?q=a%20b&page=2"), rowsPerPage: 2, canPage: true, canSort: false);
        grid.Bind(Tides(2), null, false, 7);

        var html = Html(grid.GetHtml(displayHeader: false, mode: WebGridPagerModes.All,
            columns: grid.Columns(grid.Column(format: item => new HtmlString("<b>" + ((Tide)item.Value).Name + "</b>")))));

        html.ShouldBe(
            "    <table>\r\n" +
            "    <tfoot>\r\n" +
            "        <tr >\r\n" +
            "            <td colspan=\"1\"><a href=\"/tides?q=a+b&amp;page=1\">&lt;</a> <a href=\"/tides?q=a+b&amp;page=1\">1</a> 2 <a href=\"/tides?q=a+b&amp;page=3\">3</a> <a href=\"/tides?q=a+b&amp;page=4\">4</a> <a href=\"/tides?q=a+b&amp;page=3\">&gt;</a> <a href=\"/tides?q=a+b&amp;page=4\">&gt;&gt;</a></td>\r\n" +
            "        </tr>\r\n" +
            "    </tfoot>\r\n" +
            "    <tbody>\r\n" +
            "        <tr>\r\n" +
            "            <td><b>T01</b></td>\r\n" +
            "        </tr>\r\n" +
            "        <tr>\r\n" +
            "            <td><b>T02</b></td>\r\n" +
            "        </tr>\r\n" +
            "    </tbody>\r\n" +
            "    </table>\r\n");
    }

    [Fact]
    public void Sorts_from_the_query_links_headers_under_the_path_base_and_encodes_what_is_not_html()
    {
        var grid = new WebGrid(Context("?sort=Height&sortdir=DESC", "/app"), source: Tides(3), defaultSort: "Name", rowsPerPage: 15);

        var html = Html(grid.GetHtml(tableStyle: "pure-table tides",
            columns: grid.Columns(grid.Column("Name", "Name & place"), grid.Column("Height", format: item => item.Height > 1 ? "<high>" : null, style: "h")),
            htmlAttributes: new { @Id = "Tides", data_x = "1" }));

        html.ShouldBe(
            "    <table class=\"pure-table tides\" Id=\"Tides\" data-x=\"1\">\r\n" +
            "    <thead>\r\n" +
            "        <tr>\r\n" +
            "            <th scope=\"col\">\r\n" +
            "<a href=\"/app/tides?sort=Name&amp;sortdir=ASC\">Name &amp; place</a>            </th>\r\n" +
            "            <th scope=\"col\">\r\n" +
            "<a href=\"/app/tides?sort=Height&amp;sortdir=ASC\">Height</a>            </th>\r\n" +
            "        </tr>\r\n" +
            "    </thead>\r\n" +
            "    <tbody>\r\n" +
            "        <tr>\r\n" +
            "            <td>T03</td>\r\n" +
            "            <td class=\"h\">&lt;high&gt;</td>\r\n" +
            "        </tr>\r\n" +
            "        <tr>\r\n" +
            "            <td>T02</td>\r\n" +
            "            <td class=\"h\">&lt;high&gt;</td>\r\n" +
            "        </tr>\r\n" +
            "        <tr>\r\n" +
            "            <td>T01</td>\r\n" +
            "            <td class=\"h\"></td>\r\n" +
            "        </tr>\r\n" +
            "    </tbody>\r\n" +
            "    </table>\r\n");
    }

    [Fact]
    public void An_ajax_grid_writes_its_script_once_per_request_and_marks_its_links()
    {
        var context = Context("");
        var grid = new WebGrid(context, source: Tides(3), rowsPerPage: 2, ajaxUpdateContainerId: "tides");
        var second = new WebGrid(context, source: Tides(3), rowsPerPage: 2, ajaxUpdateContainerId: "more");

        var first = Html(grid.GetHtml());
        var again = Html(second.Pager());

        first.ShouldStartWith("        <script type=\"text/javascript\">\r\n");
        first.ShouldContain("<table data-swhgajax=\"true\" data-swhgcontainer=\"tides\" data-swhgcallback=\"\">");
        first.ShouldContain("<a data-swhglnk=\"true\" href=\"/tides?page=2\">2</a>");
        again.ShouldNotContain("<script");
        again.ShouldBe("        <span data-swhgajax=\"true\" data-swhgcontainer=\"more\" data-swhgcallback=\"\">\r\n"
                       + "1 <a data-swhglnk=\"true\" href=\"/tides?page=2\">2</a> <a data-swhglnk=\"true\" href=\"/tides?page=2\">&gt;</a>         </span>\r\n");
    }

    [Fact]
    public void Needs_the_request()
    {
        Should.Throw<ArgumentNullException>(() => new WebGrid(null!));
    }
}
