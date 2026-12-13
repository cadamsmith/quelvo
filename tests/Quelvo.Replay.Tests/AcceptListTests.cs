namespace Quelvo.Replay.Tests;

public class AcceptListTests
{
    private static ResponseSnapshot Ok() => new(200, new Dictionary<string, string>(), "ok");

    private static ReplayResult Result(params Diff[] diffs) => new(
        [
            new ReplayedExchange("a", "GET", "/Catalog?page=2", Ok(), Ok(), [], []),
            new ReplayedExchange("b", "GET", "/bundles/jquery?v=1", Ok(), Ok(), [], []),
        ],
        [],
        diffs);

    private static Diff Meaningful(string exchangeId, string field, string? legacy, string? migrated) =>
        new(exchangeId, field, legacy, migrated, DiffClassification.Meaningful);

    [Fact]
    public void A_matching_meaningful_diff_is_accepted_with_its_reason_and_the_result_is_clean()
    {
        var list = AcceptList.Parse("""
            { "accept": [ { "field": "header Cache-Control", "legacy": "private", "migrated": "*no-cache*", "reason": "Core's default" } ] }
            """);
        var result = Result(Meaningful("a", "header Cache-Control", "private", "no-cache, no-store"));
        result.Clean.ShouldBeFalse();

        var (accepted, uses) = list.Apply(result);

        accepted.Diffs.ShouldBe([new Diff("a", "header Cache-Control", "private", "no-cache, no-store", DiffClassification.Accepted, "Core's default")]);
        accepted.Clean.ShouldBeTrue();
        uses.Single().Accepted.ShouldBe(1);
    }

    [Fact]
    public void Field_and_path_ignore_case_and_values_do_not()
    {
        var list = AcceptList.Parse("""
            { "accept": [ { "field": "HEADER cache-control", "path": "/catalog", "legacy": "Private", "reason": "r" } ] }
            """);

        var (result, _) = list.Apply(Result(
            Meaningful("a", "header Cache-Control", "Private", "x"),
            Meaningful("a", "header Cache-Control", "private", "x")));

        result.Diffs.Select(d => d.Classification).ShouldBe([DiffClassification.Accepted, DiffClassification.Meaningful]);
    }

    [Fact]
    public void A_path_matches_without_the_query_unless_the_pattern_has_one()
    {
        var withoutQuery = AcceptList.Parse("""{ "accept": [ { "field": "body*", "path": "/bundles/*", "reason": "other minifier" } ] }""");
        var withQuery = AcceptList.Parse("""{ "accept": [ { "field": "body*", "path": "/Catalog?page=*", "reason": "r" } ] }""");
        var result = Result(Meaningful("a", "body line 3", "x", "y"), Meaningful("b", "body line 1", "x", "y"));

        withoutQuery.Apply(result).Result.Diffs.Select(d => d.Classification)
            .ShouldBe([DiffClassification.Meaningful, DiffClassification.Accepted]);
        withQuery.Apply(result).Result.Diffs.Select(d => d.Classification)
            .ShouldBe([DiffClassification.Accepted, DiffClassification.Meaningful]);
    }

    [Fact]
    public void A_summary_of_unlisted_diffs_and_harmless_diffs_are_never_accepted()
    {
        var list = AcceptList.Parse("""{ "accept": [ { "field": "body*", "reason": "r" } ] }""");
        var harmless = new Diff("a", "body", "x", "y", DiffClassification.Harmless);

        var (result, uses) = list.Apply(Result(harmless, Meaningful("a", "body (more)", "3 more differences not listed", null)));

        result.Diffs.Select(d => d.Classification).ShouldBe([DiffClassification.Harmless, DiffClassification.Meaningful]);
        result.Clean.ShouldBeFalse();
        uses.Single().Accepted.ShouldBe(0);
    }

    [Fact]
    public void A_value_pattern_needs_a_value_and_a_rule_with_a_path_skips_database_diffs()
    {
        var list = AcceptList.Parse("""
            { "accept": [
              { "field": "header Vary", "migrated": "*", "reason": "r" },
              { "field": "table *", "path": "*", "reason": "r" }
            ] }
            """);

        var (result, uses) = list.Apply(Result(
            Meaningful("a", "header Vary", "Accept-Encoding", null),
            Meaningful(ReplayResult.DatabaseExchangeId, "table dbo.Catalog row 13", "x", "y")));

        result.Diffs.ShouldAllBe(d => d.Classification == DiffClassification.Meaningful);
        uses.Select(u => u.Accepted).ShouldBe([0, 0]);
    }

    [Fact]
    public void The_first_matching_rule_wins()
    {
        var list = AcceptList.Parse("""
            { "accept": [ { "field": "header *", "reason": "first" }, { "field": "header Pragma", "reason": "second" } ] }
            """);

        var (result, uses) = list.Apply(Result(Meaningful("a", "header Pragma", null, "no-cache")));

        result.Diffs.Single().Reason.ShouldBe("first");
        uses.Select(u => u.Accepted).ShouldBe([1, 0]);
    }

    [Theory]
    [InlineData("""{ "accept": [ { "field": "header X" } ] }""", "has no reason")]
    [InlineData("""{ "accept": [ { "reason": "r" } ] }""", "has no field")]
    [InlineData("""{ "accept": [ { "field": "header X", "reason": "r", "value": "v" } ] }""", "not a valid accept file")]
    [InlineData("""{ "rules": [] }""", "not a valid accept file")]
    [InlineData("""{ }""", "no \"accept\" list")]
    [InlineData("""not json""", "not a valid accept file")]
    public void A_bad_accept_file_is_refused(string json, string message)
    {
        Should.Throw<InvalidDataException>(() => AcceptList.Parse(json)).Message.ShouldContain(message);
    }
}
