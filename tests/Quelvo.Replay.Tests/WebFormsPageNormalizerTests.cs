using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

/// <summary>The Web Forms page rules and browser-equivalent markup (ADR 0194).</summary>
public class WebFormsPageNormalizerTests
{
    private const string Doc = "<!DOCTYPE html><html><body>";
    private const string End = "</body></html>";

    // ---- browser-html

    [Fact]
    public void An_end_tag_with_nothing_to_close_is_dropped() =>
        new BrowserEquivalentHtmlNormalizer().Normalize($"{Doc}<table><tr><td><img src='/1.png' /></a></td></tr></table>{End}")
            .ShouldBe($"{Doc}<table><tr><td><img src='/1.png' /></td></tr></table>{End}");

    [Theory]
    [InlineData("<p><a href=\"/\">x</a></p>")] // matched
    [InlineData("<script>var s = '</a>';</script>")] // inside a script
    [InlineData("<!-- </a> -->")] // inside a comment
    [InlineData("<ul><li>one<li>two</ul>")] // an implied end, closed by its parent
    public void Markup_a_browser_reads_differently_is_kept(string body) =>
        new BrowserEquivalentHtmlNormalizer().Normalize(Doc + body + End).ShouldBe(Doc + body + End);

    [Fact]
    public void Title_whitespace_is_collapsed() =>
        new BrowserEquivalentHtmlNormalizer().Normalize("<html><head><title>\r\n  Home Page  - Catalog\r\n</title></head></html>")
            .ShouldBe("<html><head><title>Home Page - Catalog</title></head></html>");

    [Fact]
    public void Text_that_is_not_a_page_is_left_alone() =>
        new BrowserEquivalentHtmlNormalizer().Normalize("{\"html\":\"</a>\"}").ShouldBe("{\"html\":\"</a>\"}");

    // ---- webforms-plumbing

    private const string WebFormsEdit =
        "<!DOCTYPE html><html><head><script src=\"/bundles/modernizr?v=1\"></script></head><body>" +
        "<form method=\"post\" action=\"./13\" onsubmit=\"javascript:return WebForm_OnSubmit();\" id=\"ctl01\">" +
        "<input type=\"hidden\" name=\"__VIEWSTATE\" id=\"__VIEWSTATE\" value=\"x\" />" +
        "<script type=\"text/javascript\">\n//<![CDATA[\nvar theForm = document.forms['ctl01'];\nfunction __doPostBack(t, a) {}\n//]]>\n</script>" +
        "<script src=\"/bundles/MsAjaxJs?v=2\" type=\"text/javascript\"></script>" +
        "<script src=\"../../Scripts/app.js\" type=\"text/javascript\"></script>" +
        "<input name=\"ctl00$MainContent$Name\" type=\"text\" id=\"MainContent_Name\" class=\"form-control\" />" +
        "<span id=\"MainContent_ctl01\" class=\"text-danger\" style=\"display:none;\">Required</span>" +
        "<input type=\"submit\" name=\"ctl00$MainContent$ctl07\" value=\"[ Save ]\" onclick=\"javascript:WebForm_DoPostBackWithOptions(new WebForm_PostBackOptions(&quot;ctl00$MainContent$ctl07&quot;, &quot;&quot;, true, &quot;&quot;, &quot;&quot;, false, false))\" class=\"btn\" />" +
        "</form></body></html>";

    [Fact]
    public void The_server_form_its_scripts_and_the_button_handlers_are_removed()
    {
        var normalized = new WebFormsPlumbingNormalizer().Normalize(WebFormsEdit);

        normalized.ShouldNotContain("<form");
        normalized.ShouldNotContain("</form>");
        normalized.ShouldNotContain("__doPostBack");
        normalized.ShouldNotContain("MsAjaxJs");
        normalized.ShouldNotContain("onclick");
        normalized.ShouldContain("<input type=\"submit\" value=\"[ Save ]\" class=\"btn\" />");
        normalized.ShouldContain("/bundles/modernizr?v=1"); // the app's own scripts stay
        normalized.ShouldContain("../../Scripts/app.js");
        normalized.ShouldContain("name=\"ctl00$MainContent$Name\""); // names are the control-id rule's
    }

    [Fact]
    public void A_page_that_is_not_web_forms_keeps_its_forms_and_scripts()
    {
        const string razor = "<!DOCTYPE html><html><body><form method=\"post\"><input type=\"submit\" name=\"ctl1\" onclick=\"go()\" /></form>" +
                             "<script>function __go() {}</script></body></html>";

        new WebFormsPlumbingNormalizer().Normalize(razor).ShouldBe(razor);
    }

    // ---- webforms-control-ids

    [Fact]
    public void Control_tree_names_are_cut_and_generated_ids_removed_on_a_web_forms_page()
    {
        var normalizer = new WebFormsControlIdNormalizer(["MainContent_"]);

        var normalized = normalizer.Normalize(WebFormsEdit);

        normalized.ShouldContain("<input name=\"Name\" type=\"text\" class=\"form-control\" />");
        normalized.ShouldContain("<span class=\"text-danger\" style=\"display:none;\">Required</span>");
        normalized.ShouldContain("id=\"ctl01\""); // no known prefix: the server form's id is the plumbing rule's
    }

    [Fact]
    public void An_id_equal_to_its_name_is_removed_on_any_page() =>
        new WebFormsControlIdNormalizer().Normalize("<html><input name=\"Name\" type=\"text\" id=\"Name\" /><a id=\"top\"></a></html>")
            .ShouldBe("<html><input name=\"Name\" type=\"text\" /><a id=\"top\"></a></html>");

    [Theory]
    [InlineData("$('#MainContent_Name').focus();")]
    [InlineData("document.getElementById(\"MainContent_Name\")")]
    public void An_id_the_apps_own_scripts_refer_to_is_kept(string script)
    {
        var normalizer = new WebFormsControlIdNormalizer(["MainContent_"], script);

        normalizer.Normalize(WebFormsEdit).ShouldContain("id=\"MainContent_Name\"");
    }

    [Fact]
    public void The_prefixes_and_the_apps_scripts_are_learned_from_the_recording()
    {
        static RecordedExchange Response(string path, string type, string body)
        {
            var exchange = new RecordedExchange { Id = path, Request = { Method = "GET", PathAndQuery = path } };
            exchange.Response.Body = body;
            exchange.Response.Headers["Content-Type"] = type;
            return exchange;
        }

        var normalizer = WebFormsControlIdNormalizer.FromRecording([
            Response("/Catalog/Edit/1", "text/html", WebFormsEdit),
            Response("/Scripts/app.js", "text/javascript", "$('#MainContent_Price').val();"),
            Response("/bundles/WebFormsJs?v=1", "text/javascript", "document.getElementById('MainContent_Name')"),
        ]);

        normalizer.ClientIdPrefixes.ShouldBe(["MainContent_"]);
        var page = WebFormsEdit.Replace("</form>", "<input name=\"ctl00$MainContent$Price\" id=\"MainContent_Price\" /></form>");
        var normalized = normalizer.Normalize(page);
        normalized.ShouldContain("id=\"MainContent_Price\""); // the app's script uses it
        normalized.ShouldNotContain("id=\"MainContent_Name\""); // only Web Forms' own script does
    }

    // ---- aspnet-error-page

    [Fact]
    public void Error_pages_from_system_web_and_a_rewrite_reduce_to_the_exception_type()
    {
        const string legacy = "<!DOCTYPE html><html><head><title>Input string was not in a correct format.</title></head><body>" +
                              "<span><H1>Server Error in '/' Application.<hr width=100% size=1 color=silver></H1>" +
                              "<b> Exception Details: </b>System.FormatException: Input string was not in a correct format.<br></body></html>";
        const string rewrite = "<!DOCTYPE html><html><head><title>The input string &#39;abc&#39; was not in a correct format.</title></head>" +
                               "<body><h1>Server Error in '/' Application.</h1><p><b>Exception Details:</b> System.FormatException: The input string " +
                               "&#39;abc&#39; was not in a correct format.</p></body></html>";
        var normalizer = new AspNetErrorPageNormalizer();

        normalizer.Normalize(legacy).ShouldBe("<ASP.NET error page: System.FormatException>");
        normalizer.Normalize(rewrite).ShouldBe("<ASP.NET error page: System.FormatException>");
        normalizer.Normalize("<html><p>Server Error in '/' Application.</p></html>").ShouldBe("<html><p>Server Error in '/' Application.</p></html>");
    }

    // ---- together

    [Fact]
    public void A_web_forms_page_and_its_rewrite_differ_only_harmlessly()
    {
        const string rewrite =
            "<!DOCTYPE html><html><head><script src=\"/bundles/modernizr?v=1\"></script></head><body>" +
            "<script src=\"../../Scripts/app.js\" type=\"text/javascript\"></script>" +
            "<input name=\"Name\" type=\"text\" id=\"Name\" class=\"form-control\" />" +
            "<span class=\"text-danger\" style=\"display:none;\">Required</span>" +
            "<input type=\"submit\" value=\"[ Save ]\" class=\"btn\" /></body></html>";
        var engine = new NormalizingDiffEngine([
            new WebFormsPlumbingNormalizer(), new WebFormsControlIdNormalizer(["MainContent_"]), new WebFormsStateNormalizer(),
            new BrowserEquivalentHtmlNormalizer(),
        ]);
        ResponseSnapshot Page(string body) =>
            new(200, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = "text/html" }, body, null);

        var diffs = engine.Compare("1", Page(WebFormsEdit), Page(rewrite));

        diffs.ShouldNotBeEmpty();
        diffs.ShouldAllBe(d => d.Classification == DiffClassification.Harmless);
    }
}
