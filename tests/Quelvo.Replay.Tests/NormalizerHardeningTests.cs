using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

/// <summary>ADR 0058: noise narrowed to what the run generated; renamed framework cookies; reordered JSON arrays.</summary>
public class NormalizerHardeningTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 15, 0, 0, TimeSpan.Zero);

    // UTC+2 all year, so a reading without an offset can be told apart from its UTC reading.
    private static readonly TimeZoneInfo PlusTwo = TimeZoneInfo.CreateCustomTimeZone("plus-two", TimeSpan.FromHours(2), "plus-two", "plus-two");

    private static TimestampNormalizer Timestamps() =>
        new(() => Now, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(1), PlusTwo);

    [Theory]
    [InlineData("2026-12-01T15:00:00Z")]
    [InlineData("2026-12-01T14:56:30.1234567Z")]
    [InlineData("2026-12-01T17:00:30+02:00")]
    [InlineData("2026-12-01T15:00:30")] // its UTC reading
    [InlineData("2026-12-01T17:00:30.25")] // its local reading, in UTC+2
    [InlineData("2026-12-01T14:55:00Z")] // the run's first second, as a whole second
    [InlineData("/Date(1796137200000)/")]
    [InlineData("\\/Date(1796137200000+0100)\\/")]
    public void A_timestamp_of_the_run_is_noise(string value)
    {
        Timestamps().Normalize("at " + value).ShouldBe("at <timestamp>");
    }

    [Theory]
    [InlineData("2019-03-14T09:30:00Z")]
    [InlineData("2026-12-01T14:50:00Z")] // before the run
    [InlineData("2026-12-01T15:05:00Z")] // after now, past the minute allowed
    [InlineData("2026-12-01T16:00:00+02:00")] // 14:00 UTC
    [InlineData("2026-12-01T13:00:00")] // neither reading is in the run
    [InlineData("/Date(1552555800000)/")]
    [InlineData("2026-12-01T15:00:00+15:00")] // not a real offset
    public void A_stored_or_far_away_timestamp_stays(string value)
    {
        Timestamps().Normalize("at " + value).ShouldBe("at " + value);
    }

    [Fact]
    public void A_guid_found_in_the_recording_stays_and_a_new_one_is_noise()
    {
        var normalizer = new GuidNormalizer(["3F2504E0-4F89-11D3-9A0C-0305E82C3301"]);

        normalizer.Normalize("item 3f2504e0-4f89-11d3-9a0c-0305e82c3301, request 9a2504e0-4f89-11d3-9a0c-0305e82c3302")
            .ShouldBe("item 3f2504e0-4f89-11d3-9a0c-0305e82c3301, request <guid>");
    }

    [Theory]
    // In an element id after "_", or after a letter: still a GUID.
    [InlineData("id=\"repo_9a2504e0-4f89-11d3-9a0c-0305e82c3302\"", "id=\"repo_<guid>\"")]
    [InlineData("row9a2504e0-4f89-11d3-9a0c-0305e82c3302", "row<guid>")]
    // Inside a longer run of hex: not one.
    [InlineData("ab9a2504e0-4f89-11d3-9a0c-0305e82c3302", "ab9a2504e0-4f89-11d3-9a0c-0305e82c3302")]
    [InlineData("9a2504e0-4f89-11d3-9a0c-0305e82c3302ff", "9a2504e0-4f89-11d3-9a0c-0305e82c3302ff")]
    public void A_guid_is_found_wherever_no_hex_runs_on(string content, string expected)
    {
        new GuidNormalizer().Normalize(content).ShouldBe(expected);
    }

    [Fact]
    public void Guids_are_found_in_requests_and_responses()
    {
        var exchange = new RecordedExchange
        {
            Request = new RecordedRequest
            {
                PathAndQuery = "/orders/11111111-1111-1111-1111-111111111111",
                Body = "basket=22222222-2222-2222-2222-222222222222",
                Headers = new Dictionary<string, string> { ["X-Tenant"] = "33333333-3333-3333-3333-333333333333" },
            },
            Response = new RecordedResponse
            {
                Body = "{\"id\":\"44444444-4444-4444-4444-444444444444\"}",
                Headers = new Dictionary<string, string> { ["Location"] = "/items/55555555-5555-5555-5555-555555555555" },
            },
        };

        GuidNormalizer.FoundIn([exchange]).Order(StringComparer.Ordinal).ShouldBe(
        [
            "11111111-1111-1111-1111-111111111111", "22222222-2222-2222-2222-222222222222",
            "33333333-3333-3333-3333-333333333333", "44444444-4444-4444-4444-444444444444",
            "55555555-5555-5555-5555-555555555555",
        ]);
    }

    [Fact]
    public void A_recorded_guid_the_migrated_app_changed_is_meaningful()
    {
        var recorded = new RecordedExchange
        {
            Response = new RecordedResponse { Body = "{\"id\":\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\"}" },
        };
        var engine = NormalizingDiffEngine.CreateDefault(recording: [recorded]);

        var diffs = engine.Compare(
            "1",
            Json("{\"id\":\"3f2504e0-4f89-11d3-9a0c-0305e82c3301\",\"trace\":\"aaaaaaaa-0000-0000-0000-000000000001\"}"),
            Json("{\"id\":\"9a2504e0-4f89-11d3-9a0c-0305e82c3302\",\"trace\":\"bbbbbbbb-0000-0000-0000-000000000002\"}"));

        diffs.Select(d => (d.Field, d.Classification)).ShouldBe(
        [
            ("body $.id", DiffClassification.Meaningful),
            ("body $.trace", DiffClassification.Harmless),
        ]);
    }

    [Theory]
    [InlineData("<input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"abc\" />", "<input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"<antiforgery-token>\" />")]
    [InlineData("<input type=\"hidden\" value=\"abc\" name=\"__RequestVerificationToken\">", "<input type=\"hidden\" value=\"<antiforgery-token>\" name=\"__RequestVerificationToken\">")]
    [InlineData("<INPUT name='__RequestVerificationToken' value='a+b/c='>", "<INPUT name='__RequestVerificationToken' value='<antiforgery-token>'>")]
    [InlineData("<input name=__RequestVerificationToken value=\"abc\">", "<input name=__RequestVerificationToken value=\"<antiforgery-token>\">")]
    [InlineData("<input name=\"Quantity\" value=\"3\" />", "<input name=\"Quantity\" value=\"3\" />")]
    [InlineData("<input name=\"__RequestVerificationTokenCopy\" value=\"abc\" />", "<input name=\"__RequestVerificationTokenCopy\" value=\"abc\" />")]
    public void The_antiforgery_field_is_found_in_any_attribute_order_and_quote(string input, string expected)
    {
        new AntiForgeryNormalizer().Normalize(input).ShouldBe(expected);
    }

    [Fact]
    public void A_renamed_antiforgery_cookie_is_paired_by_its_prefix()
    {
        var diffs = Compare(
            "__RequestVerificationToken_L2FwcA2=x; path=/; HttpOnly",
            ".AspNetCore.Antiforgery.Xk3fQ=y; path=/; samesite=strict; httponly");

        diffs.ShouldBe(
        [
            new Diff(
                "1", "header Set-Cookie __RequestVerificationToken_L2FwcA2 → .AspNetCore.Antiforgery.Xk3fQ",
                "__RequestVerificationToken_L2FwcA2; httponly; path=/", ".AspNetCore.Antiforgery.Xk3fQ; httponly; path=/; samesite=strict",
                DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void A_cookie_kept_by_name_is_compared_by_name()
    {
        Compare("__RequestVerificationToken=x; path=/; HttpOnly", "__RequestVerificationToken=y; path=/; HttpOnly; SameSite=Strict")
            .Single().Field.ShouldBe("header Set-Cookie __RequestVerificationToken");
    }

    [Fact]
    public void Sign_in_cookies_are_paired_only_one_to_one()
    {
        Compare(".ASPXAUTH=a; path=/; HttpOnly", ".AspNetCore.Identity.Application=b; path=/; httponly")
            .Single().Classification.ShouldBe(DiffClassification.Harmless);

        // Two candidates: which one replaced it is a judgment, so neither is paired.
        Compare(".ASPXAUTH=a; path=/", ".AspNetCore.Cookies=b; path=/, .AspNetCore.Identity.Application=c; path=/")
            .Select(d => d.Field).ShouldBe(
            [
                "header Set-Cookie .ASPXAUTH",
                "header Set-Cookie .AspNetCore.Cookies",
                "header Set-Cookie .AspNetCore.Identity.Application",
            ]);
    }

    [Fact]
    public void An_apps_own_renamed_cookie_is_never_paired()
    {
        Compare("theme=dark; path=/", "ui-theme=dark; path=/").Select(d => d.Field)
            .ShouldBe(["header Set-Cookie theme", "header Set-Cookie ui-theme"]);
    }

    [Fact]
    public void A_reordered_json_array_is_one_meaningful_diff()
    {
        var engine = new NormalizingDiffEngine([]);

        var diffs = engine.Compare(
            "1",
            Json("""{"items":[{"id":1,"name":"Mug"},{"id":2,"name":"Cap"},{"id":3,"name":"Pen"}]}"""),
            Json("""{"items":[{"name":"Cap","id":2},{"id":3.0,"name":"Pen"},{"id":1,"name":"Mug"}]}"""));

        diffs.Select(d => (d.Field, d.Classification)).ShouldBe([("body $.items (order)", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Noise_inside_items_does_not_hide_a_reorder()
    {
        var diffs = NormalizingDiffEngine.CreateDefault().Compare(
            "1",
            Json("""["aaaaaaaa-0000-0000-0000-000000000001","Mug"]"""),
            Json("""["Mug","bbbbbbbb-0000-0000-0000-000000000002"]"""));

        diffs.Select(d => d.Field).ShouldBe(["body $ (order)"]);
    }

    [Fact]
    public void An_array_with_other_items_is_still_compared_by_position()
    {
        var diffs = new NormalizingDiffEngine([]).Compare("1", Json("[1,2,3]"), Json("[3,2,4]"));

        diffs.Select(d => d.Field).ShouldBe(["body $[0]", "body $[2]"]);
    }

    private static List<Diff> Compare(string legacyCookies, string migratedCookies) =>
        new NormalizingDiffEngine([]).Compare(
            "1",
            new ResponseSnapshot(200, new Dictionary<string, string> { ["Set-Cookie"] = legacyCookies }, "ok"),
            new ResponseSnapshot(200, new Dictionary<string, string> { ["Set-Cookie"] = migratedCookies }, "ok"))
        .ToList();

    private static ResponseSnapshot Json(string body) =>
        new(200, new Dictionary<string, string> { ["Content-Type"] = "application/json" }, body);
}
