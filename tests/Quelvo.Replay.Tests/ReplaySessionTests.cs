namespace Quelvo.Replay.Tests;

public class ReplaySessionTests
{
    [Theory]
    [InlineData("""<input name="__RequestVerificationToken" type="hidden" value="abc" />""", "abc")]
    [InlineData("""<INPUT type=hidden value='a&#43;b&amp;c' NAME='__RequestVerificationToken'>""", "a+b&c")]
    [InlineData("""<input type="hidden" value=unquoted name=__RequestVerificationToken>""", "unquoted")]
    [InlineData("""<input data-name="__RequestVerificationToken" name="Other" value="no" />""", null)]
    [InlineData("""<input name="__RequestVerificationToken" />""", null)]
    [InlineData("""<p>__RequestVerificationToken</p>""", null)]
    public void Finds_the_value_of_a_named_input(string html, string? expected)
    {
        ReplaySession.FindInputValue(html, "__RequestVerificationToken").ShouldBe(expected);
    }

    [Fact]
    public void The_first_matching_input_wins()
    {
        var html = """<input name="Name" value="x"><input name="t" value="1"><input name="t" value="2">""";

        ReplaySession.FindInputValue(html, "t").ShouldBe("1");
    }

    [Fact]
    public void Refreshes_only_redacted_values_of_known_fields_and_keeps_the_rest_byte_for_byte()
    {
        var refreshed = new List<string>();
        var body = "a%20b=1+2&t=%5BREDACTED%5D&Password=%5BREDACTED%5D&t=kept&flag&t=[REDACTED]";

        var result = ReplaySession.RefreshForm(body, name => name == "t" ? "x/y" : null, refreshed);

        result.ShouldBe("a%20b=1+2&t=x%2Fy&Password=%5BREDACTED%5D&t=kept&flag&t=x%2Fy");
        refreshed.ShouldBe(["form:t"]);
    }

    [Fact]
    public void A_body_with_nothing_to_refresh_is_returned_as_it_is()
    {
        var refreshed = new List<string>();
        var body = "t=%5BREDACTED%5D";

        ReplaySession.RefreshForm(body, _ => null, refreshed).ShouldBeSameAs(body);
        refreshed.ShouldBeEmpty();
    }

    [Fact]
    public void Absorbs_cookies_and_the_latest_field_value()
    {
        var session = new ReplaySession();
        var uri = new Uri("http://localhost:8085/Catalog/Create");

        session.Absorb(uri, ["a=1; path=/; HttpOnly", "b=2; domain=elsewhere.test"], """<input name="t" value="v1">""", ["t"]);
        session.Absorb(uri, [], """<input name="t" value="v2">""", ["t"]);
        session.Absorb(uri, [], "<p>no field</p>", ["t"]);

        session.CookieHeader(new Uri("http://localhost:8085/Catalog/Edit/1")).ShouldBe("a=1");
        session.Field("t").ShouldBe("v2");
        new ReplaySession().CookieHeader(uri).ShouldBeNull();
    }

    [Fact]
    public void Hidden_inputs_are_listed_in_page_order_decoded_and_only_when_hidden_and_named()
    {
        var html = """
            <form>
              <input type='HIDDEN' value="a&amp;b" name="__VIEWSTATE">
              <input name="UserName" type="text" value="x">
              <input type="hidden" name="ReturnUrl">
              <input type="hidden" value="no-name">
              <input data-type="hidden" name="Fake" value="f">
              <input type=hidden name=__EVENTVALIDATION value=ev>
            </form>
            """;

        ReplaySession.HiddenInputs(html).ShouldBe(
        [
            new KeyValuePair<string, string>("__VIEWSTATE", "a&b"),
            new KeyValuePair<string, string>("ReturnUrl", ""),
            new KeyValuePair<string, string>("__EVENTVALIDATION", "ev"),
        ]);
    }

    [Fact]
    public void A_type_attribute_never_counts_as_the_value()
    {
        ReplaySession.FindInputValue("""<input type="hidden" name="t">""", "t").ShouldBeNull();
        ReplaySession.FindInputValue("""<input type="hidden" name="t" value="v">""", "t").ShouldBe("v");
    }
}
