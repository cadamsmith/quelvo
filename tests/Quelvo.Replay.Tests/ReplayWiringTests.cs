using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

public class ReplayWiringTests
{
    private static ResponseSnapshot Response(string body, int status = 200) =>
        new(status, new Dictionary<string, string>(), body);

    [Fact]
    public void Normalizers_replace_noise_with_placeholders()
    {
        var now = DateTimeOffset.UtcNow;
        new TimestampNormalizer().Normalize($"at {now:yyyy-MM-dd'T'HH:mm:ss}Z and /Date({now.ToUnixTimeMilliseconds()})/")
            .ShouldBe("at <timestamp> and <timestamp>");
        new GuidNormalizer().Normalize("id=3f2504e0-4f89-11d3-9a0c-0305e82c3301").ShouldBe("id=<guid>");
        new AntiForgeryNormalizer()
            .Normalize("<input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"abc123\" />")
            .ShouldBe("<input name=\"__RequestVerificationToken\" type=\"hidden\" value=\"<antiforgery-token>\" />");
    }

    [Theory]
    [InlineData("<link href=\"/Content/css?v=D7-j98Xr2YbJ5mNfJvqzW1u8k3sQhLpA0cEgTnRwZ_s1\" />", "<link href=\"/Content/css?v=<asset-version>\" />")]
    [InlineData("<script src=\"/js/site.js?x=1&amp;v=lknsbcQWERTYuiop1234_-zx\"></script>", "<script src=\"/js/site.js?x=1&amp;v=<asset-version>\"></script>")]
    [InlineData("/bundles/jquery?v=abcdefghijklmnopqrstuvwxyz0%3D", "/bundles/jquery?v=<asset-version>")]
    [InlineData("<a href=\"/docs?v=2\">v2</a>", "<a href=\"/docs?v=2\">v2</a>")]
    [InlineData("/page?view=abcdefghijklmnopqrstuvwxyz", "/page?view=abcdefghijklmnopqrstuvwxyz")]
    [InlineData("<script src=\"/bundles/jquery?v=fc9a93dd\"></script>", "<script src=\"/bundles/jquery?v=<asset-version>\"></script>")] // DragonBundles (ADR 0133)
    [InlineData("<link href=\"/Content/css?v=27668caa\" rel=\"stylesheet\"/>", "<link href=\"/Content/css?v=<asset-version>\" rel=\"stylesheet\"/>")]
    [InlineData("<script src=\"/bundles/app?v=12345678\"></script>", "<script src=\"/bundles/app?v=<asset-version>\"></script>")]
    [InlineData("<script src=\"/js/site.js?v=3\"></script>", "<script src=\"/js/site.js?v=3\"></script>")]
    [InlineData("<a href=\"/docs?v=fc9a93dd\">docs</a>", "<a href=\"/docs?v=fc9a93dd\">docs</a>")]
    public void The_cache_buster_normalizer_replaces_long_asset_versions_only(string input, string expected)
    {
        new CacheBusterNormalizer().Normalize(input).ShouldBe(expected);
    }

    [Fact]
    public void Pages_that_differ_only_in_asset_versions_are_harmless()
    {
        var engine = NormalizingDiffEngine.CreateDefault();
        var legacy = new ResponseSnapshot(200, new Dictionary<string, string> { ["Content-Type"] = "text/html" },
            "<link href=\"/Content/css?v=D7-j98Xr2YbJ5mNfJvqzW1u8k3sQhLpA0cEgTnRwZ_s1\" /><h1>Catalog</h1>");
        var migrated = legacy with { Body = "<link href=\"/Content/css?v=lknsbcQWERTYuiop1234_-zxcvbnmASDFGHJKL\" /><h1>Catalog</h1>" };

        engine.Compare("1", legacy, migrated).Single().Classification.ShouldBe(DiffClassification.Harmless);
    }

    [Fact]
    public void Diff_engine_marks_noise_harmless_and_real_changes_meaningful()
    {
        var engine = NormalizingDiffEngine.CreateDefault();

        var now = DateTimeOffset.UtcNow;
        engine.Compare(
                "1",
                Response($"{{\"at\":\"{now.AddSeconds(-2):yyyy-MM-dd'T'HH:mm:ss}Z\"}}"),
                Response($"{{\"at\":\"{now:yyyy-MM-dd'T'HH:mm:ss}Z\"}}"))
            .Single().Classification.ShouldBe(DiffClassification.Harmless);

        // The classic "compiles but broken" bug: PascalCase became camelCase.
        engine.Compare("2", Response("{\"CustomerName\":\"Ada\"}"), Response("{\"customerName\":\"Ada\"}"))
            .Single().Classification.ShouldBe(DiffClassification.Meaningful);

        engine.Compare("3", Response("ok"), Response("ok")).ShouldBeEmpty();
    }
}
