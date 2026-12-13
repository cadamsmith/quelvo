using System.Text.RegularExpressions;
using Quelvo.Recorder.Web;
using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

/// <summary>The recorder's scrubbing policy (ADR 0023), tested on .NET 10 as linked source.</summary>
public sealed class ScrubbingTests
{
    private static ScrubPolicy Policy(string keepFields = "", string keepHeaders = "", bool responseBodies = true, params PiiPattern[] patterns) =>
        new(keepHeaders.Split(',', StringSplitOptions.RemoveEmptyEntries), keepFields.Split(',', StringSplitOptions.RemoveEmptyEntries),
            patterns, responseBodies, "0123456789abcdef0123"u8.ToArray());

    private static RecordedExchange Scrub(RecordedExchange exchange, ScrubPolicy policy)
    {
        new PolicyScrubber(policy).Scrub(exchange);
        return exchange;
    }

    private static RecordedExchange Request(string pathAndQuery, string? contentType = null, string? body = null)
    {
        var exchange = new RecordedExchange();
        exchange.Request.PathAndQuery = pathAndQuery;
        if (contentType != null)
        {
            exchange.Request.Headers["Content-Type"] = contentType;
        }

        exchange.Request.Body = body;
        exchange.Request.BodyBytes = body?.Length ?? 0;
        return exchange;
    }

    private static RecordedExchange Response(string? contentType, string body, bool truncated = false)
    {
        var exchange = new RecordedExchange();
        if (contentType != null)
        {
            exchange.Response.Headers["Content-Type"] = contentType;
        }

        exchange.Response.Body = body;
        exchange.Response.BodyBytes = body.Length;
        exchange.Response.BodyTruncated = truncated;
        return exchange;
    }

    [Fact]
    public void Unknown_headers_are_redacted_and_listed_and_credential_headers_are_redacted_even_when_allow_listed()
    {
        var exchange = Request("/");
        exchange.Request.Headers["Accept"] = "application/json";
        exchange.Request.Headers["X-Tenant"] = "acme";
        exchange.Request.Headers["X-Api-Key"] = "k-123";
        exchange.Request.Headers["Authorization"] = "Bearer abc";
        exchange.Request.Headers["Referer"] = "https://example.invalid/?q=1";
        exchange.Response.Headers["Location"] = "/next?token=1";
        exchange.Response.Headers["ETag"] = "\"v1\"";
        exchange.Response.Headers["Set-Cookie"] = "a=1";

        Scrub(exchange, Policy(keepHeaders: "x-tenant,Authorization"));

        exchange.Request.Headers["Accept"].ShouldBe("application/json");
        exchange.Request.Headers["X-Tenant"].ShouldBe("acme");
        exchange.Request.Headers["X-Api-Key"].ShouldBe(PolicyScrubber.Redacted);
        exchange.Request.Headers["Authorization"].ShouldBe(PolicyScrubber.Redacted);
        exchange.Request.Headers["Referer"].ShouldBe(PolicyScrubber.Redacted);
        exchange.Request.Redacted.ShouldBe(["header:X-Api-Key", "header:Authorization", "header:Referer"]);
        exchange.Response.Headers["Location"].ShouldBe(PolicyScrubber.Redacted);
        exchange.Response.Headers["ETag"].ShouldBe("\"v1\"");
        exchange.Response.Headers["Set-Cookie"].ShouldBe(PolicyScrubber.Redacted);
        exchange.Response.Redacted.ShouldBe(["header:Location", "header:Set-Cookie"]);
    }

    [Fact]
    public void Query_parameters_are_kept_only_when_allow_listed_and_never_when_they_look_secret()
    {
        var exchange = Scrub(Request("/orders/7?page=2&sort=name&reset_token=abc&flag&empty=&q=x+y"), Policy("page,reset_token,q"));

        exchange.Request.PathAndQuery.ShouldBe("/orders/7?page=2&sort=%5BREDACTED%5D&reset_token=%5BREDACTED%5D&flag&empty=&q=x+y");
        exchange.Request.Redacted.ShouldBe(["query:sort", "query:reset_token"]);
    }

    [Fact]
    public void Form_fields_match_the_allow_list_on_their_last_segment_and_web_forms_control_fields_are_kept()
    {
        const string body = "__EVENTTARGET=ctl00%24Main%24Save&__VIEWSTATE=dDw0NTY%3D&ctl00%24Main%24Quantity=3"
            + "&Items%5B0%5D.Quantity=4&Customer.Address.City=Leeds&Tags%5B1%5D=red&Notes=call+me"
            + "&__RequestVerificationToken=tok&ctl00%24Main%24Password=hunter2";

        var exchange = Scrub(Request("/cart", "application/x-www-form-urlencoded", body),
            Policy("Quantity,City,Tags,__RequestVerificationToken,Password"));

        exchange.Request.Body.ShouldBe(
            "__EVENTTARGET=ctl00%24Main%24Save&__VIEWSTATE=%5BREDACTED%5D&ctl00%24Main%24Quantity=3"
            + "&Items%5B0%5D.Quantity=4&Customer.Address.City=Leeds&Tags%5B1%5D=red&Notes=%5BREDACTED%5D"
            + "&__RequestVerificationToken=%5BREDACTED%5D&ctl00%24Main%24Password=%5BREDACTED%5D");
        exchange.Request.Redacted.ShouldBe(
            ["form:__VIEWSTATE", "form:Notes", "form:__RequestVerificationToken", "form:ctl00$Main$Password"]);
    }

    [Theory]
    [InlineData("Password", true)]
    [InlineData("ConfirmPassword", true)]
    [InlineData("user_password", true)]
    [InlineData("access-token", true)]
    [InlineData("ApiKey", true)]
    [InlineData("api_key", true)]
    [InlineData("ClientSecret", true)]
    [InlineData("Secretary", true)]
    [InlineData("Credentials", true)]
    [InlineData("pwd", true)]
    [InlineData("PIN", true)]
    [InlineData("Customer.SSN", true)]
    [InlineData("cvv", true)]
    [InlineData("card_number", true)]
    [InlineData("ctl00$Main$txtPassword", true)]
    [InlineData("BusinessName", false)]
    [InlineData("ClassName", false)]
    [InlineData("AccessNumber", false)]
    [InlineData("AddressNote", false)]
    [InlineData("Pinned", false)]
    [InlineData("Shipping", false)]
    [InlineData("CardHolder", false)]
    public void The_secret_name_rule_matches_long_words_anywhere_and_short_words_only_whole(string name, bool secret) =>
        ScrubPolicy.IsSecretName(name).ShouldBe(secret);

    [Theory]
    [InlineData("Quantity", "Quantity")]
    [InlineData("ctl00$Main$Quantity", "Quantity")]
    [InlineData("Items[0].Quantity", "Quantity")]
    [InlineData("Customer.Address.City", "City")]
    [InlineData("Tags[2]", "Tags")]
    [InlineData("Grid[1][2]", "Grid")]
    [InlineData("", "")]
    [InlineData("[0]", "")]
    public void Last_segment_drops_prefixes_and_trailing_indexes(string name, string segment) =>
        ScrubPolicy.LastSegment(name).ShouldBe(segment);

    [Fact]
    public void Json_request_values_are_redacted_by_property_name_and_the_rest_of_the_text_is_copied_as_it_was()
    {
        const string body = "{ \"customer\": {\"name\":\"Ada\", \"email\" : \"ada@example.invalid\"},\n"
            + "\t\"items\":[{\"sku\":\"A\\u00e9\",\"qty\":2},{\"sku\":\"B\",\"qty\":1e3}], \"tags\":[\"x\",\"y\"],"
            + "\"gift\":true, \"note\":null, \"password\":\"p\", \"caf\\u00e9\":\"ok\" }";

        var exchange = Scrub(Request("/api/orders", "application/json; charset=utf-8", body), Policy("sku,qty,customer,password,café"));

        exchange.Request.Body.ShouldBe(
            "{ \"customer\": {\"name\":\"[REDACTED]\", \"email\" : \"[REDACTED]\"},\n"
            + "\t\"items\":[{\"sku\":\"A\\u00e9\",\"qty\":2},{\"sku\":\"B\",\"qty\":1e3}], \"tags\":[\"[REDACTED]\",\"[REDACTED]\"],"
            + "\"gift\":\"[REDACTED]\", \"note\":null, \"password\":\"[REDACTED]\", \"caf\\u00e9\":\"ok\" }");
        exchange.Request.Redacted.ShouldBe(
            ["json:$.customer.name", "json:$.customer.email", "json:$.tags[]", "json:$.gift", "json:$.password"]);
        exchange.Request.BodyOmitted.ShouldBeNull();
    }

    [Fact]
    public void A_json_request_with_every_name_allow_listed_comes_back_unchanged()
    {
        const string body = " {\"a\" : [ 1, -2.5E+3, \"\\\"q\\\" \\\\ \\/ \\n é \U0001F600\" ], \"b\":{ }, \"c\":[] } \r\n";

        Scrub(Request("/", "application/json", body), Policy("a,b,c")).Request.Body.ShouldBe(body);
    }

    [Fact]
    public void A_json_value_with_no_property_name_is_redacted_in_a_request()
    {
        Scrub(Request("/", "application/json", "[1,\"two\"]"), Policy()).Request.Body.ShouldBe("[\"[REDACTED]\",\"[REDACTED]\"]");
        Scrub(Request("/", "application/json", "\"x\""), Policy()).Request.Body.ShouldBe("\"[REDACTED]\"");
    }

    [Theory]
    [InlineData("{\"a\":1")]
    [InlineData("{\"a\":1}}")]
    [InlineData("{\"a\" 1}")]
    [InlineData("{a:1}")]
    [InlineData("[1,]x")]
    [InlineData("{\"a\":01}")]
    [InlineData("{\"a\":tru}")]
    [InlineData("{\"a\":\"x\ny\"}")]
    [InlineData("{\"\\q\":1}")]
    [InlineData("")]
    public void A_request_body_that_is_not_valid_json_is_not_recorded(string body)
    {
        var request = Scrub(Request("/", "application/json", body), Policy("a")).Request;

        request.Body.ShouldBeNull();
        request.BodyOmitted.ShouldBe(PolicyScrubber.OmittedNotJson);
    }

    [Fact]
    public void Deep_json_nesting_is_refused_without_recursing()
    {
        var deep = new string('[', 1_000_000) + new string(']', 1_000_000);

        var request = Scrub(Request("/", "application/json", deep), Policy()).Request;

        request.Body.ShouldBeNull();
        request.BodyOmitted.ShouldBe(PolicyScrubber.OmittedNotJson);
        var fine = new string('[', JsonScrubber.MaxDepth) + new string(']', JsonScrubber.MaxDepth);
        Scrub(Request("/", "application/json", fine), Policy()).Request.Body.ShouldBe(fine);
    }

    [Fact]
    public void Truncated_and_unscrubbable_request_bodies_are_not_recorded()
    {
        var truncated = Request("/", "application/json", "{\"a\":1}");
        truncated.Request.BodyTruncated = true;
        Scrub(truncated, Policy("a"));
        truncated.Request.Body.ShouldBeNull();
        truncated.Request.BodyTruncated.ShouldBeFalse();
        truncated.Request.BodyOmitted.ShouldBe(PolicyScrubber.OmittedTruncated);

        var xml = Scrub(Request("/", "application/xml", "<password>p</password>"), Policy()).Request;
        xml.Body.ShouldBeNull();
        xml.BodyOmitted.ShouldBe(BodyCapture.OmittedNoScrubber);
    }

    [Fact]
    public void Json_responses_lose_only_secret_named_values_and_other_responses_go_through_the_patterns()
    {
        var token = Scrub(Response("application/json", "{\"access_token\":\"eyJ\",\"expires_in\":3600,\"user\":{\"name\":\"Ada\"}}"), Policy());
        token.Response.Body.ShouldBe("{\"access_token\":\"[REDACTED]\",\"expires_in\":3600,\"user\":{\"name\":\"Ada\"}}");
        token.Response.Redacted.ShouldBe(["json:$.access_token"]);

        var html = Scrub(Response("text/html", "<p>Ada, ada@example.invalid</p>"), Policy());
        html.Response.Body.ShouldBe("<p>Ada, [REDACTED:email]</p>");
        html.Response.Redacted.ShouldBe(["pii:email"]);

        var cut = Scrub(Response("application/json", "{\"token\":\"ab", truncated: true), Policy()).Response;
        cut.Body.ShouldBeNull();
        cut.BodyOmitted.ShouldBe(PolicyScrubber.OmittedTruncated);

        var bad = Scrub(Response("application/json", "{not json"), Policy()).Response;
        bad.Body.ShouldBeNull();
        bad.BodyOmitted.ShouldBe(PolicyScrubber.OmittedNotJson);

        var big = Scrub(Response("text/plain", new string('x', 10), truncated: true), Policy()).Response;
        big.Body.ShouldBe(new string('x', 10));
        big.BodyTruncated.ShouldBeTrue();
    }

    [Fact]
    public void Response_bodies_can_be_turned_off()
    {
        var response = Scrub(Response("text/html", "<p>hi</p>"), Policy(responseBodies: false)).Response;

        response.Body.ShouldBeNull();
        response.BodyBytes.ShouldBe(9);
        response.BodyOmitted.ShouldBe(PolicyScrubber.OmittedResponseBodiesOff);
    }

    [Fact]
    public void Pii_patterns_run_over_the_path_and_allow_listed_values()
    {
        var exchange = Request("/users/ada@example.invalid/cards?card=4111+1111+1111+1111&ref=4111111111111112&ts=1732579200000",
            "application/json", "{\"contact\":\"mail ada@example.invalid\",\"number\":4111111111111111}");
        exchange.Request.Headers["X-Contact"] = "ada@example.invalid";

        Scrub(exchange, Policy("card,ref,ts,contact,number", "X-Contact"));

        exchange.Request.PathAndQuery.ShouldBe("/users/[REDACTED:email]/cards?card=%5BREDACTED%3Acard%5D&ref=4111111111111112&ts=1732579200000");
        exchange.Request.Body.ShouldBe("{\"contact\":\"mail [REDACTED:email]\",\"number\":\"[REDACTED:card]\"}");
        exchange.Request.Headers["X-Contact"].ShouldBe("[REDACTED:email]");
        exchange.Request.Redacted.ShouldBe(["pii:email", "pii:card"]);
    }

    [Fact]
    public void Card_numbers_must_pass_the_luhn_check()
    {
        PiiPattern.PassesLuhn("4111 1111 1111 1111").ShouldBeTrue();
        PiiPattern.PassesLuhn("4111111111111112").ShouldBeFalse();
        PiiPattern.PassesLuhn("0000000000").ShouldBeFalse();

        // An MVC 5 JSON date: about one millisecond timestamp in ten passes the Luhn check (ADR 0023).
        var mvcDate = Scrub(Response("text/plain", "\\/Date(1732579200000)\\/"), Policy()).Response.Body;
        mvcDate.ShouldBe(PiiPattern.PassesLuhn("1732579200000") ? "\\/Date([REDACTED:card])\\/" : "\\/Date(1732579200000)\\/");
    }

    [Fact]
    public void Custom_patterns_come_from_settings_and_bad_settings_are_refused()
    {
        var policy = ScrubPolicy.FromSettings(
        [
            new(ScrubPolicy.KeepFieldsSetting, " ref , page "),
            new(ScrubPolicy.PiiPatternSettingPrefix + "account", @"ACC-\d{6}"),
            new(ScrubPolicy.ResponseBodiesSetting, "Omit"),
            new(ScrubPolicy.HashKeySetting, "a-long-enough-key"),
            new("Quelvo.Recorder:Directory", "x"),
        ]);

        policy.KeepResponseBodies.ShouldBeFalse();
        policy.KeepsField("page").ShouldBeTrue();
        policy.Patterns.Select(p => p.Name).ShouldBe(["email", "card", "account"]);
        Scrub(Request("/?ref=ACC-123456"), policy).Request.PathAndQuery.ShouldBe("/?ref=%5BREDACTED%3Aaccount%5D");

        Should.Throw<ArgumentException>(() => ScrubPolicy.FromSettings([new(ScrubPolicy.PiiPatternSettingPrefix + "bad", "(")]));
        Should.Throw<ArgumentException>(() => ScrubPolicy.FromSettings([new(ScrubPolicy.PiiPatternSettingPrefix, "x")]));
        Should.Throw<ArgumentException>(() => ScrubPolicy.FromSettings([new(ScrubPolicy.HashKeySetting, "short")]));
        Should.Throw<ArgumentException>(() => ScrubPolicy.FromSettings([new(ScrubPolicy.ResponseBodiesSetting, "maybe")]));
    }

    [Fact]
    public void A_pattern_that_times_out_drops_what_it_was_checking()
    {
        var slow = new PiiPattern("slow", new Regex("(a+)+$", RegexOptions.None, TimeSpan.FromMilliseconds(1)));
        var input = new string('a', 5000) + "!";
        var exchange = Request("/?q=" + input, "application/json", "{\"q\":\"" + input + "\"}");
        exchange.Response.Body = input;

        Scrub(exchange, Policy("q", patterns: slow));

        exchange.Request.PathAndQuery.ShouldBe("/?q=%5BREDACTED%5D");
        exchange.Request.Redacted.ShouldContain("query:q");
        exchange.Request.Body.ShouldBeNull();
        exchange.Request.BodyOmitted.ShouldBe(PolicyScrubber.OmittedPatternTimeout);
        exchange.Response.Body.ShouldBeNull();
        exchange.Response.BodyOmitted.ShouldBe(PolicyScrubber.OmittedPatternTimeout);
    }

    [Fact]
    public void Built_in_patterns_finish_on_large_bodies_with_no_match()
    {
        // 256 KiB: a pattern that backtracks quadratically would need billions of steps here and hit the timeout,
        // which drops the body; a linear one takes a few milliseconds. Smaller than the 1 MiB cap so a loaded test
        // run cannot hit the timeout by being slow.
        const int size = 256 * 1024;
        foreach (var body in new[] { new string('x', size), new string('7', size), new string('.', size),
                     string.Concat(Enumerable.Repeat("<td>a.b@c 123-456 x@y</td>", size / 25)) })
        {
            var response = Scrub(Response("text/plain", body), Policy()).Response;

            response.BodyOmitted.ShouldBeNull();
            response.Body.ShouldBe(body);
        }
    }

    [Fact]
    public void Scrubbing_twice_gives_the_same_result_as_scrubbing_once()
    {
        RecordedExchange Make()
        {
            var e = Request("/u/ada@example.invalid?page=2&secret=s&x=1", "application/x-www-form-urlencoded",
                "Notes=ada%40example.invalid&Quantity=1&Password=p");
            e.Id = "fixed";
            e.Request.Headers["X-Tenant"] = "t";
            e.Response.Headers["Content-Type"] = "application/json";
            e.Response.Body = "{\"token\":\"t\",\"mail\":\"ada@example.invalid\"}";
            return e;
        }

        var policy = Policy("page,Notes,Quantity");
        var once = RecordingJsonWriter.Write(Scrub(Make(), policy));
        var twice = RecordingJsonWriter.Write(Scrub(Scrub(Make(), policy), policy));

        twice.ShouldBe(once);
    }

    [Fact]
    public void Keys_are_keyed_hashes()
    {
        var a = Policy();
        var other = new ScrubPolicy(hashKey: "another-key-entirely"u8.ToArray());

        a.Hash("ada").ShouldBe(a.Hash("ada"));
        a.Hash("ada").Length.ShouldBe(64);
        a.Hash("ada").ShouldNotContain("ada");
        a.Hash("ada").ShouldNotBe(a.Hash("bob"));
        other.Hash("ada").ShouldNotBe(a.Hash("ada"));
    }
}
