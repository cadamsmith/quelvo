using Microsoft.Data.SqlClient;

namespace Quelvo.Replay.Tests;

/// <summary>
/// Runs against a real SQL Server named by <c>QUELVO_TEST_SQLSERVER</c> (a connection string; CI starts one in Docker).
/// Skipped locally without it; in CI a missing server is a failure, so a broken container cannot pass as green.
/// </summary>
public sealed class SqlServerSnapshotResetterTests : IAsyncLifetime
{
    private const string Variable = "QUELVO_TEST_SQLSERVER";

    private static readonly string? Server = Environment.GetEnvironmentVariable(Variable);

    private readonly List<SqlServerDatabase> created = [];

    private static readonly ReplayTarget Legacy = new("legacy", new Uri("http://legacy.test/"));
    private static readonly ReplayTarget Migrated = new("migrated", new Uri("http://migrated.test/"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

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

    public async ValueTask DisposeAsync()
    {
        foreach (var database in created)
        {
            // The baseline first: SQL Server refuses to drop a database that has a snapshot.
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

    private async Task<SqlServerDatabase> CreateDatabase(params string[] items)
    {
        RequireServer();
        var database = new SqlServerDatabase(Server!, "quelvo_test_" + Guid.NewGuid().ToString("N")[..12]);
        created.Add(database);
        await Execute($"CREATE DATABASE [{database.Name}];", "master");
        await Execute("CREATE TABLE Items (Name nvarchar(50) NOT NULL);", database.Name);
        foreach (var item in items)
        {
            await Execute($"INSERT Items VALUES (N'{item}');", database.Name);
        }

        return database;
    }

    private static async Task Execute(string sql, string catalog)
    {
        await using var connection = new SqlConnection(Connection(catalog));
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<List<string>> Items(SqlServerDatabase database)
    {
        await using var connection = new SqlConnection(Connection(database.Name));
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand("SELECT Name FROM Items ORDER BY Name;", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var names = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task<string> UserAccess(SqlServerDatabase database)
    {
        await using var connection = new SqlConnection(Connection("master"));
        await connection.OpenAsync(Ct);
        await using var command = new SqlCommand("SELECT user_access_desc FROM sys.databases WHERE name = @name;", connection);
        command.Parameters.AddWithValue("@name", database.Name);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    // Unpooled, so a test's connections never linger into the next reset or the drop.
    private static string Connection(string catalog) =>
        new SqlConnectionStringBuilder(Server) { InitialCatalog = catalog, Pooling = false }.ConnectionString;

    private static SqlServerSnapshotResetter Resetter(
        IReadOnlyList<SqlServerDatabase> legacy, IReadOnlyList<SqlServerDatabase> migrated) =>
        new(new Dictionary<string, IReadOnlyList<SqlServerDatabase>> { ["legacy"] = legacy, ["migrated"] = migrated });

    [Fact]
    public async Task Each_pass_starts_from_the_baseline()
    {
        var database = await CreateDatabase("mug");
        var resetter = Resetter([database], [database]);
        await resetter.CreateBaselineAsync(Ct);

        await resetter.ResetAsync(Legacy, Ct);
        await Execute("INSERT Items VALUES (N'legacy write'); DELETE Items WHERE Name = N'mug';", database.Name);
        await resetter.ResetAsync(Migrated, Ct);
        (await Items(database)).ShouldBe(["mug"]);

        await Execute("INSERT Items VALUES (N'migrated write');", database.Name);
        await resetter.ResetAsync(Legacy, Ct);
        (await Items(database)).ShouldBe(["mug"]);
        (await UserAccess(database)).ShouldBe("MULTI_USER");
    }

    [Fact]
    public async Task Every_database_of_the_target_is_reset_together()
    {
        var catalog = await CreateDatabase("mug");
        var orders = await CreateDatabase("order 1");
        var resetter = Resetter([catalog, orders], []);
        await resetter.CreateBaselineAsync(Ct);

        await Execute("INSERT Items VALUES (N'cap');", catalog.Name);
        await Execute("INSERT Items VALUES (N'order 2');", orders.Name);
        await resetter.ResetAsync(Legacy, Ct);

        (await Items(catalog)).ShouldBe(["mug"]);
        (await Items(orders)).ShouldBe(["order 1"]);
    }

    [Fact]
    public async Task An_open_transaction_in_the_database_does_not_block_the_reset()
    {
        var database = await CreateDatabase("mug");
        var resetter = Resetter([database], []);
        await resetter.CreateBaselineAsync(Ct);

        // Stands in for the app: a connection inside the database, mid-transaction.
        var app = new SqlConnection(Connection(database.Name));
        await app.OpenAsync(Ct);
        var transaction = (SqlTransaction)await app.BeginTransactionAsync(Ct);
        await using (var insert = new SqlCommand("INSERT Items VALUES (N'uncommitted');", app, transaction))
        {
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await resetter.ResetAsync(Legacy, Ct);

        // The reset killed the app's session; closing what is left of it may fail, which is expected here.
        try
        {
            await transaction.DisposeAsync();
            await app.DisposeAsync();
        }
        catch (SqlException)
        {
        }

        (await Items(database)).ShouldBe(["mug"]);
        (await UserAccess(database)).ShouldBe("MULTI_USER");
    }

    [Fact]
    public async Task A_new_baseline_replaces_the_old_one()
    {
        var database = await CreateDatabase("mug");
        var resetter = Resetter([database], []);
        await resetter.CreateBaselineAsync(Ct);
        await Execute("INSERT Items VALUES (N'cap');", database.Name);

        await resetter.CreateBaselineAsync(Ct);
        await Execute("INSERT Items VALUES (N'hat');", database.Name);
        await resetter.ResetAsync(Legacy, Ct);

        (await Items(database)).ShouldBe(["cap", "mug"]);
    }

    [Fact]
    public async Task A_reset_without_a_baseline_fails_and_changes_nothing()
    {
        var database = await CreateDatabase("mug");
        var resetter = Resetter([database], []);

        var ex = await Should.ThrowAsync<SqlException>(() => resetter.ResetAsync(Legacy, Ct));

        ex.Message.ShouldContain($"No Quelvo baseline for database {database.Name}");
        (await UserAccess(database)).ShouldBe("MULTI_USER");
    }

    [Fact]
    public async Task Another_snapshot_of_the_database_is_named_and_the_database_stays_multi_user()
    {
        var database = await CreateDatabase("mug");
        var resetter = Resetter([database], []);
        await resetter.CreateBaselineAsync(Ct);
        var other = database.Name + "_other";
        await Execute($"""
            DECLARE @file nvarchar(260) = (SELECT physical_name FROM sys.master_files WHERE database_id = DB_ID('{database.Name}') AND type = 0);
            DECLARE @sql nvarchar(max) = N'CREATE DATABASE [{other}] ON (NAME = ' + QUOTENAME((SELECT name FROM sys.master_files WHERE database_id = DB_ID('{database.Name}') AND type = 0)) + N', FILENAME = N''' + @file + N'.other.ss'') AS SNAPSHOT OF [{database.Name}]';
            EXEC (@sql);
            """, "master");

        try
        {
            var ex = await Should.ThrowAsync<SqlException>(() => resetter.ResetAsync(Legacy, Ct));
            ex.Message.ShouldContain($"has other snapshots ({other})");
            (await UserAccess(database)).ShouldBe("MULTI_USER");
        }
        finally
        {
            await Execute($"DROP DATABASE [{other}];", "master");
        }
    }

    [Fact]
    public async Task Dropping_the_baseline_keeps_the_current_state()
    {
        var database = await CreateDatabase("mug");
        var resetter = Resetter([database], []);
        await resetter.CreateBaselineAsync(Ct);
        await Execute("INSERT Items VALUES (N'cap');", database.Name);

        await resetter.DropBaselineAsync(Ct);

        (await Items(database)).ShouldBe(["cap", "mug"]);
        await Should.ThrowAsync<SqlException>(() => resetter.ResetAsync(Legacy, Ct));
    }
}

public class SqlServerSnapshotResetterConfigTests
{
    [Fact]
    public async Task A_target_without_configured_databases_is_an_error()
    {
        var resetter = new SqlServerSnapshotResetter(new Dictionary<string, IReadOnlyList<SqlServerDatabase>>
        {
            ["legacy"] = [],
        });

        await resetter.ResetAsync(new ReplayTarget("legacy", new Uri("http://legacy.test/")), TestContext.Current.CancellationToken);
        var ex = await Should.ThrowAsync<InvalidOperationException>(() =>
            resetter.ResetAsync(new ReplayTarget("migratd", new Uri("http://migrated.test/")), TestContext.Current.CancellationToken));

        ex.Message.ShouldContain("No databases configured for target 'migratd'");
    }

    [Fact]
    public void The_resetter_connects_to_master_without_pooling()
    {
        var connection = new SqlConnectionStringBuilder(SqlServerSnapshotResetter.MasterConnectionString(
            "Server=localhost,1433;Database=Shop;Integrated Security=true"));

        connection.InitialCatalog.ShouldBe("master");
        connection.Pooling.ShouldBeFalse();
        connection.DataSource.ShouldBe("localhost,1433");
    }

    [Fact]
    public void The_baseline_is_named_after_the_database()
    {
        new SqlServerDatabase("Server=localhost", "Shop").BaselineName.ShouldBe("Shop__quelvo_baseline");
    }
}
