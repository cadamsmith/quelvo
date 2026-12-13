using Microsoft.Data.SqlClient;

namespace Quelvo.Replay.Tests;

/// <summary>
/// Runs against a real SQL Server named by <c>QUELVO_TEST_SQLSERVER</c>, like <see cref="SqlServerSnapshotResetterTests"/>:
/// skipped locally without it, a failure in CI without it.
/// </summary>
public sealed class SqlServerStateCaptureTests : IAsyncLifetime
{
    private const string Variable = "QUELVO_TEST_SQLSERVER";

    private static readonly string? Server = Environment.GetEnvironmentVariable(Variable);

    private static readonly ReplayTarget Legacy = new("legacy", new Uri("http://legacy.test/"));
    private static readonly ReplayTarget Migrated = new("migrated", new Uri("http://migrated.test/"));

    private readonly List<SqlServerDatabase> created = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var database in created)
        {
            await Execute($"""
                IF DB_ID('{database.BaselineName}') IS NOT NULL DROP DATABASE [{database.BaselineName}];
                IF DB_ID('{database.Name}') IS NOT NULL
                BEGIN
                    ALTER DATABASE [{database.Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                    DROP DATABASE [{database.Name}];
                END;
                """, "master");
        }
    }

    private static void RequireServer()
    {
        if (Server is not null)
        {
            return;
        }

        if (Environment.GetEnvironmentVariable("CI") is not null)
        {
            throw new InvalidOperationException($"{Variable} is not set in CI: the SQL Server tests cannot run.");
        }

        Assert.Skip($"Set {Variable} to a SQL Server connection string to run this test.");
    }

    private async Task<SqlServerDatabase> CreateShop()
    {
        RequireServer();
        var database = new SqlServerDatabase(Server!, "quelvo_test_" + Guid.NewGuid().ToString("N")[..12]);
        created.Add(database);
        await Execute($"CREATE DATABASE [{database.Name}];", "master");
        await Execute("""
            CREATE TABLE dbo.Orders (
                Id int NOT NULL PRIMARY KEY,
                Status nvarchar(20) NULL,
                Total decimal(9, 2) NOT NULL,
                PlacedAt datetime2 NOT NULL,
                Token uniqueidentifier NOT NULL,
                Paid bit NOT NULL,
                Thumb varbinary(max) NULL,
                Version rowversion);
            CREATE TABLE dbo.Tags (Name nvarchar(20) NOT NULL);
            EXEC('CREATE SCHEMA sales');
            CREATE TABLE sales.[Odd]]Name] (A int NOT NULL, B int NOT NULL, CONSTRAINT PK_Odd PRIMARY KEY (B, A));
            """, database.Name);
        await Execute("""
            INSERT dbo.Orders (Id, Status, Total, PlacedAt, Token, Paid, Thumb)
            VALUES (2, NULL, 5.5, '2026-11-26T10:00:00', '3f2504e0-4f89-11d3-9a0c-0305e82c3301', 0, NULL),
                   (1, N'Paid', 10, '2026-11-25T09:30:00.25', '9a2504e0-4f89-11d3-9a0c-0305e82c3302', 1, 0x0102FF);
            INSERT dbo.Tags VALUES (N'b'), (N'a');
            INSERT sales.[Odd]]Name] VALUES (1, 2), (2, 1);
            """, database.Name);
        return database;
    }

    private static async Task Execute(string sql, string catalog)
    {
        await using var connection = new SqlConnection(
            new SqlConnectionStringBuilder(Server) { InitialCatalog = catalog, Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static IEnumerable<string> Rows(TableContents table) =>
        table.Rows.Select(row => string.Join("|", row.Select(v => v ?? "NULL")));

    private static Dictionary<string, IReadOnlyList<SqlServerDatabase>> Targets(SqlServerDatabase database) =>
        new() { ["legacy"] = [database], ["migrated"] = [database] };

    [Fact]
    public async Task Every_user_table_is_read_in_key_order_with_invariant_values()
    {
        var database = await CreateShop();

        var state = await new SqlServerStateCapture(Targets(database)).CaptureAsync(Legacy, Ct);

        var contents = state.Databases.ShouldHaveSingleItem();
        contents.Name.ShouldBe(database.Name);
        contents.Tables.Select(t => t.Name).ShouldBe(["dbo.Orders", "dbo.Tags", "sales.Odd]Name"]);

        var orders = contents.Tables[0];
        orders.Columns.ShouldBe(["Id", "Status", "Total", "PlacedAt", "Token", "Paid", "Thumb"]);
        orders.SkippedColumns.ShouldBe(["Version"]);
        orders.KeyColumns.ShouldBe(["Id"]);
        orders.Truncated.ShouldBeFalse();
        Rows(orders).ShouldBe(
        [
            "1|Paid|10.00|2026-11-25T09:30:00.25|9a2504e0-4f89-11d3-9a0c-0305e82c3302|true|0x0102FF",
            "2|NULL|5.50|2026-11-26T10:00:00|3f2504e0-4f89-11d3-9a0c-0305e82c3301|false|NULL",
        ]);

        contents.Tables[1].KeyColumns.ShouldBeEmpty();
        contents.Tables[1].Rows.Count.ShouldBe(2);
        contents.Tables[2].KeyColumns.ShouldBe(["B", "A"]);
        Rows(contents.Tables[2]).ShouldBe(["2|1", "1|2"]);
    }

    [Fact]
    public async Task A_table_over_the_limit_is_marked_truncated()
    {
        var database = await CreateShop();

        var state = await new SqlServerStateCapture(Targets(database)) { MaxRowsPerTable = 1 }.CaptureAsync(Legacy, Ct);

        state.Databases[0].Tables.ShouldAllBe(t => t.Truncated);
        state.Databases[0].Tables[0].Rows.Count.ShouldBe(1);
    }

    [Fact]
    public async Task An_unknown_target_is_an_error()
    {
        var capture = new SqlServerStateCapture(new Dictionary<string, IReadOnlyList<SqlServerDatabase>>());

        await Should.ThrowAsync<InvalidOperationException>(() => capture.CaptureAsync(Legacy, Ct));
    }

    [Fact]
    public async Task Reset_capture_and_diff_find_what_one_pass_wrote_differently()
    {
        // Both targets share one database: each pass starts from the baseline, and its state is read before the next reset.
        var database = await CreateShop();
        var resetter = new SqlServerSnapshotResetter(Targets(database));
        var capture = new SqlServerStateCapture(Targets(database));
        await resetter.CreateBaselineAsync(Ct);

        await resetter.ResetAsync(Legacy, Ct);
        await Execute("UPDATE dbo.Orders SET Status = N'Shipped', PlacedAt = SYSUTCDATETIME() WHERE Id = 2;", database.Name);
        var legacy = await capture.CaptureAsync(Legacy, Ct);

        await resetter.ResetAsync(Migrated, Ct);
        await Execute("UPDATE dbo.Orders SET Status = N'Cancelled', PlacedAt = SYSUTCDATETIME() WHERE Id = 2;", database.Name);
        var migrated = await capture.CaptureAsync(Migrated, Ct);

        var diffs = NormalizingDiffEngine.CreateDefault().CompareDatabases(legacy, migrated);

        diffs.Where(d => d.Classification == DiffClassification.Meaningful).ShouldBe(
            [new Diff(ReplayResult.DatabaseExchangeId, $"db {database.Name}.dbo.Orders [Id=2] Status", "Shipped", "Cancelled", DiffClassification.Meaningful)]);
        diffs.Where(d => d.Classification == DiffClassification.Harmless).ShouldAllBe(d => d.Field.EndsWith(" PlacedAt", StringComparison.Ordinal));
    }
}
