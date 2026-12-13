using Quelvo.Shims.SystemWebUI;

namespace Quelvo.Codemods.Tests;

/// <summary>
/// What the shim writes, pinned against System.Web's <c>HtmlTextWriter</c> as the reference source has it (ADR 0225).
/// </summary>
public class HtmlTextWriterShimOutputTests
{
    private static string Write(Action<HtmlTextWriter> render)
    {
        using var text = new StringWriter();
        using var writer = new HtmlTextWriter(text) { NewLine = "\n" };
        render(writer);
        return text.ToString();
    }

    [Fact]
    public void A_block_tag_puts_its_content_on_an_indented_line_and_an_inline_tag_does_not()
    {
        var html = Write(w =>
        {
            w.AddAttribute(HtmlTextWriterAttribute.Class, "tide & time");
            w.RenderBeginTag(HtmlTextWriterTag.Div);
            w.RenderBeginTag("span");
            w.Write("low");
            w.RenderEndTag();
            w.RenderEndTag();
        });

        html.ShouldBe("<div class=\"tide &amp; time\">\n\t<span>low</span>\n</div>");
    }

    [Fact]
    public void A_tag_it_does_not_know_is_written_as_a_block()
    {
        var html = Write(w =>
        {
            w.RenderBeginTag("nav");
            w.Write("x");
            w.RenderEndTag();
        });

        html.ShouldBe("<nav>\n\tx\n</nav>");
    }

    [Fact]
    public void Self_closing_tags_get_a_space_and_slash_and_no_end_tag()
    {
        var html = Write(w =>
        {
            w.RenderBeginTag(HtmlTextWriterTag.Br);
            w.RenderEndTag();
            w.AddAttribute(HtmlTextWriterAttribute.Src, "/img/high tide.png");
            w.RenderBeginTag("img");
            w.RenderEndTag();
        });

        html.ShouldBe("<br /><img src=\"/img/high%20tide.png\" />");
    }

    [Fact]
    public void Url_attributes_are_path_encoded_only_through_the_attribute_key_and_never_for_javascript()
    {
        var html = Write(w =>
        {
            w.AddAttribute(HtmlTextWriterAttribute.Href, "javascript:go('a b')");
            w.RenderBeginTag(HtmlTextWriterTag.A);
            w.RenderEndTag();
            w.AddAttribute("href", "/a b?x=1&y=2");
            w.RenderBeginTag(HtmlTextWriterTag.A);
            w.RenderEndTag();
        });

        html.ShouldBe("<a href=\"javascript:go(&#39;a b&#39;)\"></a><a href=\"/a b?x=1&amp;y=2\"></a>");
    }

    [Fact]
    public void Attributes_are_encoded_by_their_registration_and_unknown_ones_always()
    {
        var html = Write(w =>
        {
            w.AddAttribute("id", "a\"b");
            w.AddAttribute("data-tide", "<\"'&>");
            w.AddAttribute("title", "x", false);
            w.RenderBeginTag(HtmlTextWriterTag.Span);
            w.RenderEndTag();
        });

        html.ShouldBe("<span id=\"a\"b\" data-tide=\"&lt;&quot;&#39;&amp;>\" title=\"x\"></span>");
    }

    [Fact]
    public void The_style_attribute_is_written_last()
    {
        var html = Write(w =>
        {
            w.AddAttribute(HtmlTextWriterAttribute.Style, "color:red");
            w.AddAttribute(HtmlTextWriterAttribute.Id, "t");
            w.RenderBeginTag(HtmlTextWriterTag.P);
            w.RenderEndTag();
        });

        html.ShouldBe("<p id=\"t\" style=\"color:red\"></p>");
    }

    [Fact]
    public void Begin_and_end_tag_writers_write_exactly_what_they_are_given()
    {
        var html = Write(w =>
        {
            w.WriteBeginTag("td");
            w.WriteAttribute("title", "\"ebb\"", true);
            w.WriteAttribute("nowrap", null);
            w.Write(HtmlTextWriter.TagRightChar);
            w.WriteEndTag("td");
            w.WriteBreak();
        });

        html.ShouldBe("<td title=\"&quot;ebb&quot;\" nowrap></td><br />");
    }

    [Fact]
    public void Encoded_text_writes_non_breaking_spaces_as_entities()
    {
        Write(w => w.WriteEncodedText("1 < 2 m & \"é\"")).ShouldBe("1 &lt; 2&nbsp;m &amp; &quot;&#233;&quot;");
    }

    [Fact]
    public void Encoded_urls_keep_the_query_and_encode_the_path()
    {
        Write(w => w.WriteEncodedUrl("/tides/höhe 1?d=a b")).ShouldBe("/tides/h%c3%b6he%201?d=a b");
        Write(w => w.WriteEncodedUrlParameter("a b/c")).ShouldBe("a+b%2fc");
    }

    [Fact]
    public void A_subclass_can_drop_attributes_and_wrap_tags()
    {
        using var text = new StringWriter();
        using var writer = new QuietWriter(text);

        writer.AddAttribute(HtmlTextWriterAttribute.Id, "x");
        writer.AddAttribute(HtmlTextWriterAttribute.Class, "keep");
        writer.RenderBeginTag(HtmlTextWriterTag.Span);
        writer.RenderEndTag();

        // As System.Web: the text after the tag goes in front of the end tag.
        text.ToString().ShouldBe("[<span class=\"keep\">]</span>");
    }

    [Fact]
    public void Inner_writer_can_be_swapped()
    {
        using var first = new StringWriter();
        using var second = new StringWriter();
        using var writer = new HtmlTextWriter(first);

        writer.Write("a");
        writer.InnerWriter = second;
        writer.Write("b");

        first.ToString().ShouldBe("a");
        second.ToString().ShouldBe("b");
    }

    private sealed class QuietWriter(TextWriter writer) : HtmlTextWriter(writer)
    {
        protected override bool OnAttributeRender(string name, string? value, HtmlTextWriterAttribute key) => key != HtmlTextWriterAttribute.Id;

        protected override string? RenderBeforeTag() => "[";

        protected override string? RenderAfterTag() => "]";
    }
}
