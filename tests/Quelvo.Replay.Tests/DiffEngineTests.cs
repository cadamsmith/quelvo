namespace Quelvo.Replay.Tests;

public class DiffEngineTests
{
    private static readonly NormalizingDiffEngine Engine = NormalizingDiffEngine.CreateDefault();

    private static ResponseSnapshot Response(
        string? body, string? contentType = "text/html; charset=utf-8", int status = 200, params (string Name, string Value)[] headers)
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (contentType is not null)
        {
            all["Content-Type"] = contentType;
        }

        foreach (var (name, value) in headers)
        {
            all[name] = value;
        }

        return new ResponseSnapshot(status, all, body);
    }

    private static ResponseSnapshot Json(string body, params (string Name, string Value)[] headers) =>
        Response(body, "application/json; charset=utf-8", 200, headers);

    private static IEnumerable<(string Field, DiffClassification Classification)> Summary(IEnumerable<Diff> diffs) =>
        diffs.Select(d => (d.Field, d.Classification));

    // Expires is harmless on its own (a date); these tests are about what it does to Cache-Control.
    private static IEnumerable<(string Field, DiffClassification Classification)> Caching(IEnumerable<Diff> diffs) =>
        Summary(diffs).Where(d => d.Field != "header Expires");

    private static ResponseSnapshot Binary(string hash, int length = 100) =>
        new(200, new Dictionary<string, string> { ["Content-Type"] = "application/pdf" }, null, null, hash, length);

    // Compression (ADR 0191)

    [Fact]
    public void Vary_Accept_Encoding_from_the_hosts_compression_is_harmless()
    {
        var legacy = Response("<p>a</p>", headers: [("Cache-Control", "private"), ("Vary", "Accept-Encoding")]);
        var migrated = Response("<p>a</p>", headers: [("Cache-Control", "private")]);

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("header Vary", DiffClassification.Harmless)]);
    }

    [Fact]
    public void A_Vary_that_differs_in_another_header_is_still_meaningful()
    {
        var legacy = Response("<p>a</p>", headers: [("Cache-Control", "private"), ("Vary", "Accept-Encoding, Cookie")]);
        var migrated = Response("<p>a</p>", headers: [("Cache-Control", "private"), ("Vary", "Accept-Encoding")]);

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("header Vary", DiffClassification.Meaningful)]);
    }

    // Scripts laid out differently (ADR 0189)

    private static ResponseSnapshot Script(string body, string contentType = "text/javascript; charset=utf-8") =>
        Response(body, contentType);

    [Fact]
    public void A_script_bundle_that_differs_only_in_line_breaks_and_a_source_map_comment_is_harmless()
    {
        // System.Web.Optimization minified the bundle as one script; DragonBundles joins minified files with a line break.
        var legacy = "window.tides=window.tides||{};tides.root=document.body.getAttribute(\"data-root\");tides.util=function(){return 1}";
        var migrated = "window.tides=window.tides||{};tides.root=document.body.getAttribute(\"data-root\");\r\ntides.util=function(){return 1}\r\n//# sourceMappingURL=app.map";

        Summary(Engine.Compare("1", Script(legacy), Script(migrated, "text/javascript"))).Where(d => d.Field == "body")
            .ShouldBe([("body", DiffClassification.Harmless)]);
    }

    [Fact]
    public void A_script_whose_code_differs_is_meaningful()
    {
        var diffs = Engine.Compare("1", Script("tides.load();tides.show()"), Script("tides.load();\ntides.hide()"));

        diffs.ShouldContain(d => d.Classification == DiffClassification.Meaningful);
    }

    [Fact]
    public void A_line_break_that_ends_a_comment_is_not_layout()
    {
        // Joined, the comment swallows the next statement: different code.
        var diffs = Engine.Compare("1", Script("tides.load();// then show;\ntides.show()"), Script("tides.load();// then show;tides.show()"));

        diffs.ShouldContain(d => d.Classification == DiffClassification.Meaningful);
    }

    [Fact]
    public void A_script_that_does_not_parse_is_compared_as_text()
    {
        var diffs = Engine.Compare("1", Script("tides.load(;"), Script("tides.load(;\n"));

        diffs.ShouldNotContain(d => d.Classification == DiffClassification.Harmless && d.Field == "body");
    }

    [Fact]
    public void Markup_is_not_compared_as_script()
    {
        var diffs = Engine.Compare("1", Response("<p>a;b</p>"), Response("<p>a;\nb</p>"));

        diffs.ShouldNotContain(d => d.Field == "body" && d.Classification == DiffClassification.Harmless && d.Legacy == "a;b");
    }

    // Non-text bodies (#96)

    [Fact]
    public void Identical_binary_bodies_are_equal()
    {
        Engine.Compare("1", Binary("AAAA1111BBBB2222"), Binary("AAAA1111BBBB2222")).ShouldBeEmpty();
    }

    [Fact]
    public void A_binary_body_that_differs_is_meaningful_and_says_so()
    {
        var diffs = Engine.Compare("1", Binary("AAAA1111BBBB2222"), Binary("CCCC3333DDDD4444", 120));

        var diff = diffs.ShouldHaveSingleItem();
        diff.Field.ShouldBe("body");
        diff.Classification.ShouldBe(DiffClassification.Meaningful);
        diff.Legacy.ShouldNotBeNull().ShouldStartWith("binary body differs");
        diff.Migrated.ShouldNotBeNull().ShouldContain("120 bytes");
    }

    [Fact]
    public void A_binary_body_against_no_body_is_meaningful()
    {
        var diffs = Engine.Compare("1", Binary("AAAA1111BBBB2222"), Response(null, "application/pdf"));

        diffs.ShouldHaveSingleItem().Classification.ShouldBe(DiffClassification.Meaningful);
    }

    // Headers

    [Fact]
    public void Transport_headers_are_ignored_and_server_fingerprints_are_harmless()
    {
        var legacy = Response("ok", headers: [("Date", "Mon, 23 Nov 2026 10:00:00 GMT"), ("Server", "Microsoft-IIS/10.0"),
            ("X-AspNetMvc-Version", "5.2"), ("Content-Length", "2")]);
        var migrated = Response("ok", headers: [("Date", "Mon, 23 Nov 2026 10:00:07 GMT"), ("Server", "Kestrel")]);

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe(
        [
            ("header Server", DiffClassification.Harmless),
            ("header X-AspNetMvc-Version", DiffClassification.Harmless),
        ]);
    }

    [Fact]
    public void A_header_only_one_side_sends_is_meaningful()
    {
        var legacy = Response("ok", headers: [("X-Frame-Options", "SAMEORIGIN")]);
        var migrated = Response("ok");

        Engine.Compare("1", legacy, migrated).ShouldBe(
            [new Diff("1", "header X-Frame-Options", "SAMEORIGIN", null, DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Header_names_match_whatever_their_case()
    {
        var legacy = new ResponseSnapshot(200, new Dictionary<string, string> { ["cache-control"] = "no-cache" }, "ok");
        var migrated = new ResponseSnapshot(200, new Dictionary<string, string> { ["Cache-Control"] = "no-cache" }, "ok");

        Engine.Compare("1", legacy, migrated).ShouldBeEmpty();
    }

    [Fact]
    public void Content_type_compares_media_type_and_parameters_without_case()
    {
        Engine.Compare("1", Response("ok", "text/html; charset=utf-8"), Response("ok", "Text/HTML; Charset=UTF-8")).ShouldBeEmpty();

        Summary(Engine.Compare("2", Response("ok", "text/html; charset=utf-8"), Response("ok", "text/plain; charset=utf-8")))
            .ShouldBe([("header Content-Type", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Unordered_list_headers_ignore_order_and_case()
    {
        Engine.Compare(
            "1",
            Response("ok", headers: [("Cache-Control", "private, max-age=0")]),
            Response("ok", headers: [("Cache-Control", "max-age=0, Private")])).ShouldBeEmpty();

        Summary(Engine.Compare(
            "2",
            Response("ok", headers: [("Cache-Control", "private")]),
            Response("ok", headers: [("Cache-Control", "no-cache")])))
            .ShouldBe([("header Cache-Control", DiffClassification.Meaningful)]);
    }

    // Caching headers (ADR 0131)

    [Theory]
    [InlineData("private", "no-store, no-cache")]
    [InlineData("s-maxage=0, private", "no-store, no-cache")]
    [InlineData("public", "no-cache")]
    [InlineData("public, max-age=3600", "private, max-age=0")]
    [InlineData("private", "private, no-cache")]
    [InlineData("s-maxage=0, private", "private")] // System.Web's default after an action, and the migrated fill-in (ADR 0132)
    public void Cache_control_that_caches_no_more_widely_is_harmless(string legacy, string migrated)
    {
        Summary(Engine.Compare(
            "1",
            Response("ok", headers: [("Cache-Control", legacy)]),
            Response("ok", headers: [("Cache-Control", migrated)])))
            .ShouldBe([("header Cache-Control", DiffClassification.Harmless)]);
    }

    [Theory]
    [InlineData("private", "no-cache")] // a shared cache may now store it
    [InlineData("private", "public")]
    [InlineData("no-cache", "max-age=60")] // reused without asking
    [InlineData("no-store", "private")]
    [InlineData("private", "private, max-age=600")] // a heuristic guess became a stated lifetime (ADR 0132)
    [InlineData("s-maxage=0, private", null)] // a signed-in page a proxy may now store
    public void Cache_control_that_caches_more_widely_is_meaningful(string legacy, string? migrated)
    {
        Summary(Engine.Compare(
            "1",
            Response("ok", headers: [("Cache-Control", legacy)]),
            migrated is null ? Response("ok") : Response("ok", headers: [("Cache-Control", migrated)])))
            .ShouldBe([("header Cache-Control", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Missing_cache_control_on_a_redirect_nothing_may_store_is_harmless()
    {
        Summary(Engine.Compare(
            "1",
            Response(null, null, 302, ("Cache-Control", "private"), ("Location", "/a")),
            Response(null, null, 302, ("Location", "/a"))))
            .ShouldBe([("header Cache-Control", DiffClassification.Harmless)]);

        // Expires makes it storable and possibly fresh.
        Summary(Engine.Compare(
            "2",
            Response(null, null, 302, ("Cache-Control", "private"), ("Location", "/a")),
            Response(null, null, 302, ("Location", "/a"), ("Expires", "Thu, 01 Jan 2099 00:00:00 GMT"))))
            .ShouldContain(("header Cache-Control", DiffClassification.Meaningful));
    }

    [Fact]
    public void An_expires_that_is_not_a_later_date_is_stale()
    {
        // "Expires: -1" is invalid, so already expired: a 404 that a cache may store but never reuse without asking.
        Caching(Engine.Compare(
            "1",
            Response("gone", status: 404, headers: [("Cache-Control", "private")]),
            Response("gone", status: 404, headers: [("Cache-Control", "no-cache"), ("Expires", "-1")])))
            .ShouldBe([("header Cache-Control", DiffClassification.Meaningful)]); // shared storage is wider than private

        Caching(Engine.Compare(
            "2",
            Response("gone", status: 404, headers: [("Cache-Control", "public")]),
            Response("gone", status: 404, headers: [("Pragma", "no-cache"), ("Expires", "-1")])))
            .ShouldBe([("header Cache-Control", DiffClassification.Harmless), ("header Pragma", DiffClassification.Meaningful)]);

        Caching(Engine.Compare(
            "3",
            Response("gone", status: 404, headers: [("Cache-Control", "public")]),
            Response("gone", status: 404, headers: [("Date", "Mon, 07 Dec 2026 10:00:00 GMT"), ("Expires", "Mon, 07 Dec 2026 09:00:00 GMT")])))
            .ShouldBe([("header Cache-Control", DiffClassification.Harmless)]);

        Caching(Engine.Compare(
            "4",
            Response("gone", status: 404, headers: [("Cache-Control", "public")]),
            Response("gone", status: 404, headers: [("Date", "Mon, 07 Dec 2026 10:00:00 GMT"), ("Expires", "Mon, 07 Dec 2026 11:00:00 GMT")])))
            .ShouldBe([("header Cache-Control", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Pragma_is_harmless_beside_cache_control_and_meaningful_alone()
    {
        Summary(Engine.Compare(
            "1",
            Response("ok", headers: [("Cache-Control", "no-cache")]),
            Response("ok", headers: [("Cache-Control", "no-cache"), ("Pragma", "no-cache")])))
            .ShouldBe([("header Pragma", DiffClassification.Harmless)]);

        Summary(Engine.Compare("2", Response("ok"), Response("ok", headers: [("Pragma", "no-cache")])))
            .ShouldBe([("header Pragma", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Vary_is_harmless_only_when_no_cache_may_store_the_migrated_response()
    {
        Summary(Engine.Compare(
            "1",
            Response("ok", headers: [("Cache-Control", "private"), ("Vary", "Accept-Encoding")]),
            Response("ok", headers: [("Cache-Control", "no-store")])))
            .ShouldBe([("header Cache-Control", DiffClassification.Harmless), ("header Vary", DiffClassification.Harmless)]);

        Summary(Engine.Compare(
            "2",
            Response("ok", headers: [("Cache-Control", "public"), ("Vary", "User-Agent, Accept-Encoding")]),
            Response("ok", headers: [("Cache-Control", "no-cache")])))
            .ShouldBe([("header Cache-Control", DiffClassification.Harmless), ("header Vary", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Accept_ranges_is_harmless()
    {
        Summary(Engine.Compare("1", Response("ok"), Response("ok", headers: [("Accept-Ranges", "bytes")])))
            .ShouldBe([("header Accept-Ranges", DiffClassification.Harmless)]);
    }

    [Fact]
    public void A_charset_left_out_is_harmless_only_for_an_ascii_body()
    {
        Summary(Engine.Compare("1", Response("ok", "text/plain; charset=utf-8"), Response("ok", "text/plain")))
            .ShouldBe([("header Content-Type", DiffClassification.Harmless)]);

        Summary(Engine.Compare("2", Response("café", "text/plain; charset=utf-8"), Response("café", "text/plain")))
            .ShouldBe([("header Content-Type", DiffClassification.Meaningful)]);

        // A charset that does not read ASCII as ASCII.
        Summary(Engine.Compare("3", Response("ok", "text/plain; charset=utf-16"), Response("ok", "text/plain")))
            .ShouldBe([("header Content-Type", DiffClassification.Meaningful)]);

        // Another parameter differs too.
        Summary(Engine.Compare("4", Response("ok", "text/plain; charset=utf-8; format=flowed"), Response("ok", "text/plain")))
            .ShouldBe([("header Content-Type", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void The_body_and_content_type_of_the_same_redirect_are_harmless()
    {
        var diffs = Engine.Compare(
            "1",
            Response("<html><body>Object moved to <a href=\"/a\">here</a></body></html>", status: 302, headers: [("Location", "/a")]),
            Response(null, null, 302, ("Location", "/a")));

        Summary(diffs).ShouldBe([("header Content-Type", DiffClassification.Harmless), ("body", DiffClassification.Harmless)]);

        // A different status, or a page that is not a redirect, keeps its body compared.
        Summary(Engine.Compare("2", Response("Moved", status: 302, headers: [("Location", "/a")]), Response(null, null, 301, ("Location", "/a"))))
            .ShouldContain(("body", DiffClassification.Meaningful));
        Summary(Engine.Compare("3", Response("a", status: 404), Response("b", status: 404)))
            .ShouldContain(("body line 1", DiffClassification.Meaningful));
    }

    [Fact]
    public void Location_is_compared_without_its_origin()
    {
        var same = Engine.Compare(
            "1",
            Response(null, status: 302, headers: [("Location", "http://legacy.test/Catalog?page=2")]),
            Response(null, status: 302, headers: [("Location", "http://migrated.test/Catalog?page=2")]));
        Summary(same).ShouldBe([("header Location", DiffClassification.Harmless)]);

        var relative = Engine.Compare(
            "2",
            Response(null, status: 302, headers: [("Location", "http://legacy.test/Catalog")]),
            Response(null, status: 302, headers: [("Location", "/Catalog")]));
        Summary(relative).ShouldBe([("header Location", DiffClassification.Harmless)]);

        var elsewhere = Engine.Compare(
            "3",
            Response(null, status: 302, headers: [("Location", "/Catalog")]),
            Response(null, status: 302, headers: [("Location", "/Account/Login?ReturnUrl=%2FCatalog")]));
        Summary(elsewhere).ShouldBe([("header Location", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Cookies_are_compared_by_name_and_attributes_not_by_value()
    {
        var legacy = Response("ok", headers: [("Set-Cookie",
            "ASP.NET_SessionId=abc123; path=/; HttpOnly; SameSite=Lax, theme=dark; expires=Wed, 23-Dec-2026 10:00:00 GMT; path=/")]);
        var migrated = Response("ok", headers: [("Set-Cookie",
            "theme=light; Expires=Thu, 24 Dec 2026 11:00:00 GMT; Path=/, .AspNetCore.Session=CfDJ8; path=/; samesite=lax; httponly")]);

        // The session cookie was only renamed by the framework.
        Engine.Compare("1", legacy, migrated).ShouldBe(
        [
            new Diff(
                "1", "header Set-Cookie ASP.NET_SessionId → .AspNetCore.Session", "ASP.NET_SessionId; httponly; path=/; samesite=lax",
                ".AspNetCore.Session; httponly; path=/; samesite=lax", DiffClassification.Harmless),
        ]);
    }

    [Fact]
    public void A_cookie_that_loses_an_attribute_is_meaningful()
    {
        Summary(Engine.Compare(
            "1",
            Response("ok", headers: [("Set-Cookie", "auth=x; path=/; secure; HttpOnly")]),
            Response("ok", headers: [("Set-Cookie", "auth=y; path=/; secure")])))
            .ShouldBe([("header Set-Cookie auth", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void A_failed_request_is_compared_by_status_only()
    {
        var failed = new ResponseSnapshot(0, new Dictionary<string, string>(), null, "request failed: reset");

        Summary(Engine.Compare("1", Response("ok"), failed)).ShouldBe([("status", DiffClassification.Meaningful)]);
    }

    // JSON bodies

    [Fact]
    public void Json_property_order_and_number_formatting_do_not_count()
    {
        Engine.Compare("1", Json("""{"a":1,"b":[true,null]}"""), Json("""{ "b": [ true, null ], "a": 1 }""")).ShouldBeEmpty();

        Summary(Engine.Compare("2", Json("""{"price":1.50}"""), Json("""{"price":1.5}""")))
            .ShouldBe([("body $.price", DiffClassification.Harmless)]);
    }

    [Fact]
    public void Json_differences_are_reported_at_their_path()
    {
        var legacy = Json("""{"items":[{"id":1,"name":"Mug"},{"id":2,"name":"Cap"}],"total":2,"page":1}""");
        var migrated = Json("""{"items":[{"id":1,"name":"Mug"},{"id":2,"name":"Hat"}],"total":"2","next":null}""");

        Engine.Compare("1", legacy, migrated).ShouldBe(
        [
            new Diff("1", "body $.items[1].name", "\"Cap\"", "\"Hat\"", DiffClassification.Meaningful),
            new Diff("1", "body $.total", "2", "\"2\"", DiffClassification.Meaningful),
            new Diff("1", "body $.page", "1", null, DiffClassification.Meaningful),
            new Diff("1", "body $.next", null, "null", DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void A_property_that_changed_case_is_reported_once_and_its_value_still_compared()
    {
        Engine.Compare("1", Json("""{"CustomerName":"Ada","Id":7}"""), Json("""{"customerName":"Ada","id":8}""")).ShouldBe(
        [
            new Diff("1", "body $.CustomerName (name)", "CustomerName", "customerName", DiffClassification.Meaningful),
            new Diff("1", "body $.Id (name)", "Id", "id", DiffClassification.Meaningful),
            new Diff("1", "body $.Id", "7", "8", DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void Json_arrays_compare_length_then_position_by_position()
    {
        Engine.Compare("1", Json("[1,2,3]"), Json("[1,5]")).ShouldBe(
        [
            new Diff("1", "body $.length", "3", "2", DiffClassification.Meaningful),
            new Diff("1", "body $[1]", "2", "5", DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void Noise_inside_json_strings_is_harmless()
    {
        var now = DateTimeOffset.UtcNow;
        var diffs = Engine.Compare(
            "1",
            Json($$"""{"created":"\/Date({{now.ToUnixTimeMilliseconds()}})\/","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301"}"""),
            Json($$"""{"created":"{{now:yyyy-MM-dd'T'HH:mm:ss}}Z","id":"9a2504e0-4f89-11d3-9a0c-0305e82c3302"}"""));

        Summary(diffs).ShouldBe(
        [
            ("body $.created", DiffClassification.Harmless),
            ("body $.id", DiffClassification.Harmless),
        ]);
    }

    [Fact]
    public void Odd_property_names_are_quoted_in_the_path()
    {
        Summary(Engine.Compare("1", Json("""{"first name":"A"}"""), Json("""{"first name":"B"}""")))
            .ShouldBe([("body $[\"first name\"]", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Json_sent_as_text_by_mvc5_is_still_compared_as_json()
    {
        var legacy = Response("""{"a":1, "b":2}""", "text/plain; charset=utf-8");
        var migrated = Response("""{"b":2,"a":1}""", "text/plain; charset=utf-8");

        Engine.Compare("1", legacy, migrated).ShouldBeEmpty();
    }

    [Fact]
    public void Invalid_json_falls_back_to_a_text_diff()
    {
        Summary(Engine.Compare("1", Json("""{"a":1}"""), Json("""{"a":1""")))
            .ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void A_large_json_diff_is_capped_with_a_summary()
    {
        var engine = new NormalizingDiffEngine([]) { MaxDiffsPerItem = 3 };
        var legacy = Json("[" + string.Join(",", Enumerable.Range(0, 10)) + "]");
        var migrated = Json("[" + string.Join(",", Enumerable.Range(100, 10)) + "]");

        var diffs = engine.Compare("1", legacy, migrated);

        diffs.Count.ShouldBe(4);
        diffs[^1].ShouldBe(new Diff("1", "body (more)", "7 more differences not listed", null, DiffClassification.Meaningful));
    }

    // Text bodies

    [Fact]
    public void Html_whitespace_layout_is_ignored()
    {
        var legacy = Response("<ul>\r\n    <li>Mug</li>\r\n    <li>Cap</li>\r\n</ul>");
        var migrated = Response("<ul>\n<li>Mug</li><li>Cap</li>\n</ul>\n");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body", DiffClassification.Harmless)]);
    }

    [Fact]
    public void A_page_sent_with_no_type_is_read_as_the_other_sides_markup()
    {
        // Bonobo's 404 page: legacy sends it with no Content-Type; the missing header is its own difference.
        var legacy = Response("<ul>\r\n    <li>Mug</li>\r\n    <li>Cap</li>\r\n</ul>", contentType: null);
        var migrated = Response("<ul>\n<li>Mug</li><li>Cap</li>\n</ul>\n");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe(
            [("header Content-Type", DiffClassification.Meaningful), ("body", DiffClassification.Harmless)]);
    }

    [Fact]
    public void Text_with_no_type_that_is_not_markup_keeps_its_whitespace()
    {
        Summary(Engine.Compare("1", Response("a  b", contentType: null), Response("a b")))
            .ShouldContain(("body line 1", DiffClassification.Meaningful));
    }

    [Fact]
    public void Whitespace_still_counts_in_plain_text()
    {
        Summary(Engine.Compare("1", Response("a  b", "text/plain"), Response("a b", "text/plain")))
            .ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void A_text_diff_shows_the_differing_region_with_its_line()
    {
        var legacy = Response("<h1>Catalog</h1>\n<p>3 items</p>");
        var migrated = Response("<h1>Catalog</h1>\n<p>2 items</p>");

        Engine.Compare("1", legacy, migrated).ShouldBe(
        [
            new Diff(
                "1", "body line 2", "line 2: <h1>Catalog</h1><p>3 items</p>", "line 2: <h1>Catalog</h1><p>2 items</p>",
                DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void A_long_tag_shows_where_the_two_sides_part()
    {
        var common = "<input data-val=\"true\" data-val-length=\"" + new string('x', 300) + "\"";
        var legacy = Response("<p>" + common + " name=\"Name\" /></p>");
        var migrated = Response("<p>" + common + " maxlength=\"50\" name=\"Name\" /></p>");

        var diff = Engine.Compare("1", legacy, migrated).ShouldHaveSingleItem();

        diff.Migrated!.ShouldContain("maxlength=\"50\"");
        diff.Legacy!.ShouldStartWith("line 1: <p>…xxx");
        diff.Legacy!.ShouldContain("x\" name=\"Name\"");
    }

    [Fact]
    public void Every_differing_region_of_a_page_is_reported_not_only_the_first()
    {
        var rows = Enumerable.Range(1, 60).Select(i => $"<tr><td>{i}</td><td>Item {i}</td></tr>").ToList();
        var changed = rows.ToList();
        changed[4] = "<tr><td>5</td><td>ITEM 5</td></tr>";
        changed.RemoveAt(29);
        changed.Insert(50, "<tr><td>new</td><td>Extra</td></tr>");

        var diffs = Engine.Compare(
            "1", Response(string.Join("\n", rows)), Response(string.Join("\n", changed)));

        Summary(diffs).ShouldBe(
        [
            ("body line 5", DiffClassification.Meaningful),
            ("body line 30", DiffClassification.Meaningful),
            ("body line 51", DiffClassification.Meaningful),
        ]);
        diffs[0].Legacy!.ShouldContain("<td>Item 5</td>");
        diffs[0].Migrated!.ShouldContain("<td>ITEM 5</td>");
        diffs[1].Legacy!.ShouldContain("<td>30</td>");
        diffs[1].Migrated!.ShouldNotContain("<td>30</td>");
        diffs[2].Legacy!.ShouldNotContain("Extra");
        diffs[2].Migrated!.ShouldContain("<td>new</td><td>Extra</td>");
    }

    [Fact]
    public void Regions_on_one_long_line_are_numbered()
    {
        var legacy = Response("<p>a</p><p>b</p><p>c</p><p>d</p><p>e</p>");
        var migrated = Response("<p>A</p><p>b</p><p>c</p><p>d</p><p>E</p>");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe(
        [
            ("body line 1", DiffClassification.Meaningful),
            ("body line 1 #2", DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void Changes_a_tag_or_two_apart_in_markup_are_one_region()
    {
        var legacy = Response("<tr><td>1</td><td>2</td></tr>");
        var migrated = Response("<tr><td>one</td><td>two</td></tr>");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    // Markup style (ADR 0036)

    [Fact]
    public void Markup_style_alone_is_harmless()
    {
        var legacy = Response(
            "<link href=\"/Content/site.css\" rel=\"stylesheet\"/>\n" +
            "<span class=\"field-validation-valid text-danger\" data-valmsg-for=\"Name\"></span>\n" +
            "<input Title=\"Not allowed\" id=\"Pic\" name=\"Pic\" type=\"text\" readonly><br/>");
        var migrated = Response(
            "<link href='/Content/site.css' rel=\"stylesheet\" />\n" +
            "<span data-valmsg-for=\"Name\" class=\"text-danger  field-validation-valid\"></span>\n" +
            "<input id=\"Pic\" name=\"Pic\" readonly type=\"text\" Title=\"Not allowed\" /><br>");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body", DiffClassification.Harmless)]);
    }

    [Fact]
    public void A_hidden_input_may_move_within_its_form()
    {
        var legacy = Response(
            "<form action=\"/Catalog/Edit/13\" method=\"post\"><input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"aaa\" />" +
            "<input name=\"Id\" type=\"hidden\" value=\"13\" /><input name=\"Name\" /><button>Save</button></form>");
        var migrated = Response(
            "<form action=\"/Catalog/Edit/13\" method=\"post\"><input name=\"Id\" type=\"hidden\" value=\"13\" />" +
            "<input name=\"Name\" /><button>Save</button><input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"bbb\" /></form>");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body", DiffClassification.Harmless)]);
    }

    [Theory]
    [InlineData("<a class=\"btn\" href=\"/a\">x</a>", "<a href=\"/b\" class=\"btn\">x</a>")] // a changed value
    [InlineData("<input data-val-number=\"Must be a number\" name=\"Stock\" />", "<input name=\"Stock\" />")] // a missing attribute
    [InlineData("<input name=\"Stock\" />", "<input name=\"Stock\" data-val-range=\"Out of range\" />")] // an added attribute
    [InlineData("<span class=\"text-danger\"></span>", "<span class=\"text-danger field-validation-valid\"></span>")] // a class added
    [InlineData("<span class=\"a b\"></span>", "<span class=\"b\"></span>")] // a class removed
    [InlineData("<input disabled name=\"N\" />", "<input name=\"N\" />")] // a bare attribute removed
    [InlineData("<div/>", "<div>")] // a self-closing slash outside a void element
    [InlineData("<A href=\"/a\">x</A>", "<a href=\"/a\">x</a>")] // tag names are compared as written
    public void A_real_change_in_a_tag_still_differs(string legacyTag, string migratedTag)
    {
        Summary(Engine.Compare("1", Response($"<p>{legacyTag}</p>"), Response($"<p>{migratedTag}</p>")))
            .ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void A_hidden_input_moved_out_of_its_form_still_differs()
    {
        var legacy = Response("<form method=\"post\"><input name=\"T\" type=\"hidden\" value=\"1\" /><input name=\"N\" /></form><p>x</p>");
        var migrated = Response("<form method=\"post\"><input name=\"N\" /></form><input name=\"T\" type=\"hidden\" value=\"1\" /><p>x</p>");

        var diffs = Engine.Compare("1", legacy, migrated);

        diffs.ShouldNotBeEmpty();
        diffs.ShouldAllBe(d => d.Classification == DiffClassification.Meaningful);
    }

    [Fact]
    public void A_hidden_input_with_another_value_still_differs()
    {
        var legacy = Response("<form><input type=\"hidden\" name=\"Id\" value=\"13\" /><input name=\"N\" /></form>");
        var migrated = Response("<form><input name=\"N\" /><input name=\"Id\" type=\"hidden\" value=\"14\" /></form>");

        var diffs = Engine.Compare("1", legacy, migrated);

        Summary(diffs).ShouldBe([("body line 1", DiffClassification.Meaningful)]);
        diffs[0].Migrated!.ShouldContain("value=\"14\"");
    }

    [Fact]
    public void Hidden_inputs_that_share_a_name_keep_their_order()
    {
        // Posted as Ids=1&Ids=2 against Ids=2&Ids=1: a list binds in that order.
        var legacy = Response("<form><input name=\"Ids\" type=\"hidden\" value=\"1\" /><input name=\"Ids\" type=\"hidden\" value=\"2\" /></form>");
        var migrated = Response("<form><input name=\"Ids\" type=\"hidden\" value=\"2\" /><input name=\"Ids\" type=\"hidden\" value=\"1\" /></form>");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void A_region_shows_its_tags_as_written_not_in_canonical_form()
    {
        var legacy = Response("<a title=\"t\" class=\"b a\" href=\"/x\">x</a>");
        var migrated = Response("<a href='/y' class=\"a b\" title=\"t\"/>");

        var diff = Engine.Compare("1", legacy, migrated).ShouldHaveSingleItem();

        diff.Legacy!.ShouldContain("<a title=\"t\" class=\"b a\" href=\"/x\">");
        diff.Migrated!.ShouldContain("<a href='/y' class=\"a b\" title=\"t\"/>");
    }

    [Fact]
    public void A_placeholder_inside_an_attribute_value_stays_in_its_tag()
    {
        // The antiforgery normalizer leaves value="<antiforgery-token>"; its '>' must not end the tag.
        var legacy = Response("<form><input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"abc\" /><input name=\"N\" /></form>");
        var migrated = Response("<form><input name=\"N\" /><input name=\"__RequestVerificationToken\" value=\"def\" type=\"hidden\"/></form>");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body", DiffClassification.Harmless)]);
    }

    // Character references (ADR 0037)

    [Fact]
    public void Character_references_in_attribute_values_and_text_are_harmless()
    {
        var legacy = Response(
            "<input data-val-regex-pattern=\"^\\d+(\\.\\d{0,2})*$\" name=\"Price\" />" +
            "<span>The value &#39;abc&#39; is not valid for Price.</span><a href=\"/x?a=1&amp;b=2\">A &amp; B</a>");
        var migrated = Response(
            "<input data-val-regex-pattern=\"^\\d&#x2B;(\\.\\d{0,2})*$\" name=\"Price\" />" +
            "<span>The value &#x27;abc&#x27; is not valid for Price.</span><a href=\"/x?a=1&#38;b=2\">A &#x26; B</a>");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body", DiffClassification.Harmless)]);
    }

    [Theory]
    [InlineData("<p>&lt;b&gt;x&lt;/b&gt;</p>", "<p><b>x</b></p>")] // escaped markup against real markup
    [InlineData("<p>&#39;a&#39;</p>", "<p>&quot;a&quot;</p>")] // another character
    [InlineData("<a title=\"a&amp;b\">x</a>", "<a title=\"a&amp;amp;b\">x</a>")] // decoded once, not twice
    [InlineData("<p>a&nbsp;b</p>", "<p>a b</p>")] // a non-breaking space is not a space
    public void Text_that_decodes_differently_still_differs(string legacyBody, string migratedBody)
    {
        var diffs = Engine.Compare("1", Response(legacyBody), Response(migratedBody));

        diffs.ShouldNotBeEmpty();
        diffs.ShouldAllBe(d => d.Classification == DiffClassification.Meaningful);
    }

    [Fact]
    public void Markup_rules_do_not_apply_to_plain_text()
    {
        var legacy = Response("<a class=\"x y\">", "text/plain");
        var migrated = Response("<a class=\"y x\">", "text/plain");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Plain_text_is_lined_up_line_by_line()
    {
        var legacy = Response("alpha\nbeta\ngamma\ndelta", "text/plain");
        var migrated = Response("alpha\nBETA\ngamma\ndelta\nepsilon", "text/plain");

        Engine.Compare("1", legacy, migrated).ShouldBe(
        [
            new Diff("1", "body line 2", "line 2: alpha\nbeta\ngamma\ndelta", "line 2: alpha\nBETA\ngamma\ndelta\nepsilon", DiffClassification.Meaningful),
            new Diff("1", "body line 4", "line 4: alpha\nbeta\ngamma\ndelta\n <end>", "line 5: alpha\nBETA\ngamma\ndelta\nepsilon <end>", DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void Noise_inside_a_changed_page_is_not_a_region()
    {
        var engine = NormalizingDiffEngine.CreateDefault();
        var legacy = Response("<link href=\"/Content/css?v=D7j98aaaaaaaaaaaaaaaa\" />\n<p>3 items</p>");
        var migrated = Response("<link href=\"/Content/css?v=lknsbcbbbbbbbbbbbbbbb\" />\n<p>2 items</p>");

        Summary(engine.Compare("1", legacy, migrated)).ShouldBe([("body line 2", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Many_text_regions_are_capped_with_a_summary()
    {
        var engine = new NormalizingDiffEngine([]) { MaxDiffsPerItem = 2 };
        var legacy = Response(string.Join("\n", Enumerable.Range(0, 10).Select(i => $"line {i}")), "text/plain");
        var migrated = Response(string.Join("\n", Enumerable.Range(0, 10).Select(i => i % 2 == 0 ? $"LINE {i}" : $"line {i}")), "text/plain");

        var diffs = engine.Compare("1", legacy, migrated);

        diffs.Count.ShouldBe(3);
        diffs[^1].ShouldBe(new Diff("1", "body (more)", "3 more differences not listed", null, DiffClassification.Meaningful));
    }

    [Fact]
    public void A_body_that_changed_completely_is_one_region()
    {
        var legacy = Response(string.Join("\n", Enumerable.Range(0, 5000).Select(i => $"a{i}")), "text/plain");
        var migrated = Response(string.Join("\n", Enumerable.Range(0, 5000).Select(i => $"b{i}")), "text/plain");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Excerpts_are_cut_around_the_difference()
    {
        var prefix = new string('a', 200) + "\n" + new string('b', 100);
        var (legacy, migrated) = TextBodyComparer.Excerpts(prefix + "X" + new string('c', 100), prefix + "Y" + new string('c', 100));

        legacy.ShouldBe("line 2: …" + new string('b', 60) + "X" + new string('c', 59) + "…");
        migrated.ShouldBe("line 2: …" + new string('b', 60) + "Y" + new string('c', 59) + "…");
    }

    [Fact]
    public void A_body_only_one_side_returns_is_meaningful()
    {
        Engine.Compare("1", Response("ok"), Response(null)).ShouldBe(
            [new Diff("1", "body", "ok", null, DiffClassification.Meaningful)]);
    }

    // Each target's own origin (ADR 0033)

    private static readonly NormalizingDiffEngine OnTwoPorts = NormalizingDiffEngine.CreateDefault(
        new Uri("http://localhost:8085/"), new Uri("http://localhost:8086/"));

    [Fact]
    public void Each_targets_own_origin_in_a_page_is_harmless()
    {
        var legacy = Response("<img src=\"http://localhost:8085/items/1/pic\" /><a href=\"//localhost:8085/x\">x</a>");
        var migrated = Response("<img src=\"http://LOCALHOST:8086/items/1/pic\" /><a href=\"//localhost:8086/x\">x</a>");

        Summary(OnTwoPorts.Compare("1", legacy, migrated)).ShouldBe([("body", DiffClassification.Harmless)]);
    }

    [Fact]
    public void Each_targets_own_origin_url_encoded_in_a_return_url_is_harmless()
    {
        // A sign-out link that sends the user back to the app, as HttpUtility.UrlEncode writes it (lower case).
        var legacy = Response("<a href=\"http://sso.example.test/logout?service=http%3a%2f%2flocalhost%3a8085%2f\">Sign out</a>");
        var migrated = Response("<a href=\"http://sso.example.test/logout?service=http%3A%2F%2Flocalhost%3A8086%2f\">Sign out</a>");

        Summary(OnTwoPorts.Compare("1", legacy, migrated)).ShouldBe([("body", DiffClassification.Harmless)]);
    }

    [Fact]
    public void An_encoded_url_to_another_origin_still_differs()
    {
        var elsewhere = OnTwoPorts.Compare(
            "1",
            Response("<a href=\"/logout?service=http%3a%2f%2flocalhost%3a8086%2f\">x</a>"),
            Response("<a href=\"/logout?service=http%3a%2f%2flocalhost%3a8085%2f\">x</a>"));
        Summary(elsewhere).ShouldBe([("body line 1", DiffClassification.Meaningful)]);

        var longerPort = OnTwoPorts.Compare(
            "1", Response("<p>http%3a%2f%2flocalhost%3a80851</p>"), Response("<p>http%3a%2f%2flocalhost%3a80861</p>"));
        Summary(longerPort).ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void A_url_with_a_user_on_each_sides_own_origin_is_the_same()
    {
        // Bonobo's personal clone URL: http://admin@host:port/repo.git.
        var same = OnTwoPorts.Compare(
            "1",
            Response("<button data-clipboard-text=\"http://admin@localhost:8085/smoke-repo.git\"></button>"),
            Response("<button data-clipboard-text=\"http://admin@localhost:8086/smoke-repo.git\"></button>"));
        Summary(same).ShouldBe([("body", DiffClassification.Harmless)]);

        // The user still counts.
        var otherUser = OnTwoPorts.Compare(
            "1",
            Response("<button data-clipboard-text=\"http://admin@localhost:8085/smoke-repo.git\"></button>"),
            Response("<button data-clipboard-text=\"http://smoke@localhost:8086/smoke-repo.git\"></button>"));
        Summary(otherUser).ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void A_line_break_written_raw_or_as_a_character_reference_is_the_same()
    {
        // MVC 5 wrote a resource's line breaks raw in an attribute, ASP.NET Core writes &#xA;.
        var legacy = Response("<i title=\"Groups are supported.\n\nThe pattern\">x</i>");
        var migrated = Response("<i title=\"Groups are supported.&#xA;&#xA;The pattern\">x</i>");

        Summary(Engine.Compare("1", legacy, migrated)).ShouldBe([("body", DiffClassification.Harmless)]);
    }

    [Fact]
    public void A_url_to_another_origin_still_differs()
    {
        var elsewhere = OnTwoPorts.Compare(
            "1", Response("<a href=\"http://localhost:8085/a\">a</a>"), Response("<a href=\"http://localhost:8086/b\">a</a>"));
        Summary(elsewhere).ShouldBe([("body line 1", DiffClassification.Meaningful)]);

        var longerPort = OnTwoPorts.Compare("1", Response("<p>http://localhost:80851/</p>"), Response("<p>http://localhost:80861/</p>"));
        Summary(longerPort).ShouldBe([("body line 1", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void A_migrated_app_that_points_at_the_legacy_app_differs_even_when_the_text_is_the_same()
    {
        // The migrated app kept the legacy app's base URL in its configuration: the same text, another target.
        const string page = "<img src=\"http://localhost:8085/items/1/pic\" />";
        Summary(OnTwoPorts.Compare("1", Response(page), Response(page))).ShouldBe([("body line 1", DiffClassification.Meaningful)]);

        var header = OnTwoPorts.Compare(
            "1",
            Response("ok", headers: [("Content-Location", "http://localhost:8085/a")]),
            Response("ok", headers: [("Content-Location", "http://localhost:8085/a")]));
        header.ShouldBe([new Diff("1", "header Content-Location", "http://localhost:8085/a", "http://localhost:8085/a", DiffClassification.Meaningful)]);

        // Without origins, the same text is the same.
        Engine.Compare("1", Response(page), Response(page)).ShouldBeEmpty();
    }

    [Fact]
    public void Each_targets_own_origin_in_json_and_headers_is_harmless()
    {
        var legacy = Json("{\"Self\":\"http:\\/\\/localhost:8085\\/api\\/brands\"}", ("Link", "<http://localhost:8085/api/brands?page=2>; rel=\"next\""));
        var migrated = Json("{\"Self\":\"http://localhost:8086/api/brands\"}", ("Link", "<http://localhost:8086/api/brands?page=2>; rel=\"next\""));

        Summary(OnTwoPorts.Compare("1", legacy, migrated)).ShouldBe(
        [
            ("header Link", DiffClassification.Harmless),
            ("body $.Self", DiffClassification.Harmless),
        ]);
    }

    // Local date-times (ADR 0034)

    private static readonly DateTime RunStart = new(2026, 11, 26, 19, 11, 0, DateTimeKind.Local);

    private static LocalDateTimeNormalizer DateTimes() =>
        new(() => RunStart, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));

    [Theory]
    [InlineData("11/26/2026 7:11:11 PM")]
    [InlineData("11/26/2026 7:11:11\u202FPM")]
    [InlineData("11/26/2026 7:12 PM")]
    [InlineData("26/11/2026 19:11:11")]
    [InlineData("26/11/2026 19:09")]
    public void A_culture_date_time_during_the_run_is_noise(string value)
    {
        DateTimes().Normalize($"<p>Session started {value}.</p>").ShouldBe("<p>Session started <local-date-time>.</p>");
    }

    [Theory]
    [InlineData("11/26/2026 6:11:11 PM")] // an hour before the run
    [InlineData("11/25/2026 7:11:11 PM")] // the day before
    [InlineData("26/11/2026 19:30:00")] // in the future
    [InlineData("11/26/2026")] // a date alone is data
    [InlineData("7:11:11 PM")] // so is a time alone
    [InlineData("13/13/2026 19:11:11")] // not a date
    [InlineData("11/26/2026 13:11:11 PM")] // not a time
    public void A_date_time_outside_the_run_or_without_both_parts_stays(string value)
    {
        DateTimes().Normalize(value).ShouldBe(value);
    }

    [Fact]
    public void A_date_time_later_in_a_long_run_is_noise()
    {
        var clock = RunStart;
        var normalizer = new LocalDateTimeNormalizer(() => clock, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1));
        clock = RunStart.AddMinutes(40);

        normalizer.Normalize("11/26/2026 7:50:30 PM").ShouldBe("<local-date-time>");
        normalizer.Normalize("11/26/2026 7:55:30 PM").ShouldBe("11/26/2026 7:55:30 PM");
    }
}
