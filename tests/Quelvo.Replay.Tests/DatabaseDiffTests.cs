using System.Globalization;

namespace Quelvo.Replay.Tests;

public class DatabaseDiffTests
{
    private const string Db = ReplayResult.DatabaseExchangeId;

    private static readonly NormalizingDiffEngine Engine = NormalizingDiffEngine.CreateDefault();

    private static TableContents Table(string name, string[] columns, string[] key, params string?[][] rows) =>
        new(name, columns, key, rows, []);

    private static DatabaseState State(params TableContents[] tables) => new([new DatabaseContents("shop", tables)]);

    private static TableContents Orders(params string?[][] rows) => Table("dbo.Orders", ["Id", "Status", "Total"], ["Id"], rows);

    [Fact]
    public void Identical_states_give_no_diffs()
    {
        var state = State(Orders(["1", "Paid", "10.00"]));

        Engine.CompareDatabases(state, state).ShouldBeEmpty();
    }

    [Fact]
    public void Rows_are_matched_by_key_and_compared_column_by_column()
    {
        var legacy = State(Orders(["1", "Paid", "10.00"], ["2", "New", "5.00"]));
        var migrated = State(Orders(["2", "New", "5.00"], ["1", "Shipped", "10.00"]));

        Engine.CompareDatabases(legacy, migrated).ShouldBe(
            [new Diff(Db, "db shop.dbo.Orders [Id=1] Status", "Paid", "Shipped", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Rows_written_by_only_one_side_are_meaningful()
    {
        var legacy = State(Orders(["1", "Paid", "10.00"], ["3", "New", "7.00"]));
        var migrated = State(Orders(["1", "Paid", "10.00"], ["4", "New", "7.00"], ["5", null, "1.00"]));

        Engine.CompareDatabases(legacy, migrated).ShouldBe(
        [
            new Diff(Db, "db shop.dbo.Orders [Id=3]", "Id=3, Status=New, Total=7.00", null, DiffClassification.Meaningful),
            new Diff(Db, "db shop.dbo.Orders [Id=4]", null, "Id=4, Status=New, Total=7.00", DiffClassification.Meaningful),
            new Diff(Db, "db shop.dbo.Orders [Id=5]", null, "Id=5, Status=NULL, Total=1.00", DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void Server_generated_timestamps_and_guids_are_harmless()
    {
        // Written during the run, in local time as a datetime column holds it.
        var first = DateTime.Now.AddSeconds(-4).ToString("yyyy-MM-dd'T'HH:mm:ss.fff", CultureInfo.InvariantCulture);
        var second = DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.f", CultureInfo.InvariantCulture);
        var legacy = State(Table("dbo.Log", ["Id", "At"], ["Id"], ["1", first]));
        var migrated = State(Table("dbo.Log", ["Id", "At"], ["Id"], ["1", second]));

        Engine.CompareDatabases(legacy, migrated).ShouldBe(
            [new Diff(Db, "db shop.dbo.Log [Id=1] At", first, second, DiffClassification.Harmless)]);
    }

    [Fact]
    public void A_stored_date_that_changed_is_meaningful()
    {
        var legacy = State(Table("dbo.Orders", ["Id", "Placed"], ["Id"], ["1", "2019-03-14T09:30:00"]));
        var migrated = State(Table("dbo.Orders", ["Id", "Placed"], ["Id"], ["1", "2019-03-14T08:30:00"]));

        Engine.CompareDatabases(legacy, migrated).Single().Classification.ShouldBe(DiffClassification.Meaningful);
    }

    [Fact]
    public void Rows_keyed_by_a_generated_guid_pair_up_by_content()
    {
        var legacy = State(Table("dbo.Carts", ["Id", "Item"], ["Id"], ["3f2504e0-4f89-11d3-9a0c-0305e82c3301", "Mug"]));
        var migrated = State(Table("dbo.Carts", ["Id", "Item"], ["Id"], ["9a2504e0-4f89-11d3-9a0c-0305e82c3302", "Mug"]));

        var diff = Engine.CompareDatabases(legacy, migrated).Single();

        diff.Field.ShouldBe("db shop.dbo.Carts [Id=3f2504e0-4f89-11d3-9a0c-0305e82c3301]");
        diff.Classification.ShouldBe(DiffClassification.Harmless);
    }

    [Fact]
    public void Tables_without_a_key_compare_as_a_multiset()
    {
        var legacy = State(Table("dbo.Tags", ["Name"], [], ["a"], ["b"], ["b"]));
        var migrated = State(Table("dbo.Tags", ["Name"], [], ["b"], ["a"], ["c"]));

        Engine.CompareDatabases(legacy, migrated).ShouldBe(
        [
            new Diff(Db, "db shop.dbo.Tags row", "Name=b", null, DiffClassification.Meaningful),
            new Diff(Db, "db shop.dbo.Tags row", null, "Name=c", DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void Null_and_empty_string_are_different_values()
    {
        var legacy = State(Orders(["1", null, "10.00"]));
        var migrated = State(Orders(["1", "", "10.00"]));

        Engine.CompareDatabases(legacy, migrated).Single().Classification.ShouldBe(DiffClassification.Meaningful);
    }

    [Fact]
    public void Missing_tables_and_changed_columns_are_meaningful_and_migration_history_is_ignored()
    {
        var legacy = State(
            Table("dbo.__MigrationHistory", ["MigrationId"], ["MigrationId"], ["201801"]),
            Table("dbo.Audit", ["Id"], ["Id"]),
            Orders());
        var migrated = State(
            Table("dbo.__EFMigrationsHistory", ["MigrationId"], ["MigrationId"], ["20261126"]),
            Table("dbo.Orders", ["Id", "Status"], ["Id"]));

        Engine.CompareDatabases(legacy, migrated).ShouldBe(
        [
            new Diff(Db, "db shop.dbo.Audit", "table", null, DiffClassification.Meaningful),
            new Diff(Db, "db shop.dbo.Orders columns", "Id, Status, Total", "Id, Status", DiffClassification.Meaningful),
        ]);
    }

    [Fact]
    public void A_truncated_table_is_not_compared_and_says_so()
    {
        var legacy = State(Orders(["1", "Paid", "10.00"]) with { Truncated = true });
        var migrated = State(Orders(["1", "Paid", "10.00"]));

        Engine.CompareDatabases(legacy, migrated).ShouldBe(
            [new Diff(Db, "db shop.dbo.Orders", "too many rows to compare", "1 rows", DiffClassification.Meaningful)]);
    }

    [Fact]
    public void Databases_pair_by_position_not_by_name()
    {
        var legacy = new DatabaseState([new DatabaseContents("Catalog", [Orders(["1", "Paid", "10.00"])])]);
        var migrated = new DatabaseState([new DatabaseContents("Catalog_Core", [Orders(["1", "Paid", "10.00"])])]);

        Engine.CompareDatabases(legacy, migrated).ShouldBeEmpty();
    }

    [Fact]
    public void A_large_table_diff_is_capped_with_a_summary()
    {
        var engine = new NormalizingDiffEngine([]) { MaxDiffsPerItem = 2 };
        var legacy = State(Orders([.. Enumerable.Range(1, 5).Select(i => new[] { i.ToString(System.Globalization.CultureInfo.InvariantCulture), "Paid", "1" })]));
        var migrated = State(Orders([.. Enumerable.Range(1, 5).Select(i => new[] { i.ToString(System.Globalization.CultureInfo.InvariantCulture), "New", "1" })]));

        var diffs = engine.CompareDatabases(legacy, migrated);

        diffs.Count.ShouldBe(3);
        diffs[^1].ShouldBe(new Diff(Db, "db shop.dbo.Orders (more)", "3 more differences not listed", null, DiffClassification.Meaningful));
    }
}
