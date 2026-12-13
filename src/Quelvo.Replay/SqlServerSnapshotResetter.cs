using Microsoft.Data.SqlClient;

namespace Quelvo.Replay;

/// <summary>A SQL Server database a replay target writes to. The connection string names the server and credentials.</summary>
public sealed record SqlServerDatabase(string ConnectionString, string Name)
{
    /// <summary>The name of the database snapshot that holds this database's baseline.</summary>
    public string BaselineName => Name + SqlServerSnapshotResetter.BaselineSuffix;
}

/// <summary>
/// Resets SQL Server databases with database snapshots (ADR 0027). <see cref="CreateBaselineAsync"/> takes a snapshot of
/// each database once; <see cref="ResetAsync"/> reverts the target's databases to it before each replay pass. Legacy and
/// migrated may share a database, since their passes run one after the other.
/// </summary>
public sealed class SqlServerSnapshotResetter : IStateResetter
{
    public const string BaselineSuffix = "__quelvo_baseline";

    private const string CreateBaselineSql = """
        DECLARE @msg nvarchar(2048);
        IF DB_ID(@database) IS NULL
        BEGIN
            SET @msg = CONCAT('Database ', @database, ' does not exist.');
            THROW 50001, @msg, 1;
        END;
        IF DB_ID(@snapshot) IS NOT NULL
        BEGIN
            DECLARE @drop nvarchar(max) = N'DROP DATABASE ' + QUOTENAME(@snapshot);
            EXEC (@drop);
        END;
        -- One sparse file per data file, next to it on the server, so the path is right for the server's OS.
        DECLARE @files nvarchar(max) = (
            SELECT STRING_AGG(CONVERT(nvarchar(max),
                N'(NAME = ' + QUOTENAME(name) + N', FILENAME = N''' + REPLACE(physical_name + N'.quelvo-baseline.ss', N'''', N'''''') + N''')'), N', ')
            FROM sys.master_files
            WHERE database_id = DB_ID(@database) AND type = 0);
        DECLARE @create nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@snapshot) + N' ON ' + @files + N' AS SNAPSHOT OF ' + QUOTENAME(@database);
        EXEC (@create);
        """;

    private const string RevertSql = """
        DECLARE @msg nvarchar(2048);
        IF DB_ID(@snapshot) IS NULL OR (SELECT source_database_id FROM sys.databases WHERE name = @snapshot) <> DB_ID(@database)
        BEGIN
            SET @msg = CONCAT('No Quelvo baseline for database ', @database, '. Create one before replaying.');
            THROW 50002, @msg, 1;
        END;
        DECLARE @others nvarchar(max) = (
            SELECT STRING_AGG(CONVERT(nvarchar(max), name), N', ')
            FROM sys.databases
            WHERE source_database_id = DB_ID(@database) AND name <> @snapshot);
        IF @others IS NOT NULL
        BEGIN
            SET @msg = CONCAT('Database ', @database, ' has other snapshots (', @others, '); SQL Server reverts only a database with one snapshot.');
            THROW 50003, @msg, 1;
        END;
        DECLARE @single nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@database) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE';
        DECLARE @multi nvarchar(max) = N'ALTER DATABASE ' + QUOTENAME(@database) + N' SET MULTI_USER';
        DECLARE @restore nvarchar(max) =
            N'RESTORE DATABASE ' + QUOTENAME(@database) + N' FROM DATABASE_SNAPSHOT = N''' + REPLACE(@snapshot, N'''', N'''''') + N'''';
        EXEC (@single);
        BEGIN TRY
            EXEC (@restore);
        END TRY
        BEGIN CATCH
            -- Never leave the app's database in single-user mode.
            EXEC (@multi);
            THROW;
        END CATCH;
        EXEC (@multi);
        """;

    private const string DropBaselineSql = """
        IF DB_ID(@snapshot) IS NOT NULL AND (SELECT source_database_id FROM sys.databases WHERE name = @snapshot) = DB_ID(@database)
        BEGIN
            DECLARE @drop nvarchar(max) = N'DROP DATABASE ' + QUOTENAME(@snapshot);
            EXEC (@drop);
        END;
        """;

    private readonly IReadOnlyDictionary<string, IReadOnlyList<SqlServerDatabase>> databasesByTarget;

    /// <param name="databasesByTarget">
    /// The databases each target (by <see cref="ReplayTarget.Name"/>) writes to, all reset together. A target that
    /// writes to no database needs an empty list; a missing target is an error, so a misspelled name cannot skip a reset.
    /// </param>
    public SqlServerSnapshotResetter(IReadOnlyDictionary<string, IReadOnlyList<SqlServerDatabase>> databasesByTarget)
    {
        this.databasesByTarget = databasesByTarget;
    }

    /// <summary>How long one snapshot, revert or drop may take.</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Takes the baseline of every configured database from its current state, replacing an earlier baseline.</summary>
    public async Task CreateBaselineAsync(CancellationToken cancellationToken = default)
    {
        foreach (var database in AllDatabases())
        {
            await ExecuteAsync(CreateBaselineSql, database, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Reverts every database of the target to its baseline. Connections open in those databases are closed.</summary>
    public async Task ResetAsync(ReplayTarget target, CancellationToken cancellationToken = default)
    {
        if (!databasesByTarget.TryGetValue(target.Name, out var databases))
        {
            throw new InvalidOperationException(
                $"No databases configured for target '{target.Name}'. Configure an empty list if it writes to none.");
        }

        foreach (var database in databases)
        {
            await ExecuteAsync(RevertSql, database, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Drops every configured database's baseline, if there is one. The databases keep their current state.</summary>
    public async Task DropBaselineAsync(CancellationToken cancellationToken = default)
    {
        foreach (var database in AllDatabases())
        {
            await ExecuteAsync(DropBaselineSql, database, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The connection string the resetter uses: the same server and credentials, connected to <c>master</c> without
    /// pooling. A connection left in the app's database would block its own switch to single-user mode.
    /// </summary>
    public static string MasterConnectionString(string connectionString) =>
        new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master", Pooling = false }.ConnectionString;

    private IEnumerable<SqlServerDatabase> AllDatabases() =>
        databasesByTarget.Values.SelectMany(d => d).DistinctBy(d => (MasterConnectionString(d.ConnectionString), d.Name));

    private async Task ExecuteAsync(string sql, SqlServerDatabase database, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(MasterConnectionString(database.ConnectionString));
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
        command.Parameters.Add(new SqlParameter("@database", System.Data.SqlDbType.NVarChar, 128) { Value = database.Name });
        command.Parameters.Add(new SqlParameter("@snapshot", System.Data.SqlDbType.NVarChar, 128) { Value = database.BaselineName });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
