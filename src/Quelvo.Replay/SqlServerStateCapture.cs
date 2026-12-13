using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;

namespace Quelvo.Replay;

/// <summary>
/// Reads every user table of a target's SQL Server databases after its replay pass (ADR 0028). Values are turned into
/// invariant text: dates and times as ISO 8601 (so the timestamp normalizer recognizes them), numbers with the
/// invariant culture, binary values as hex (or a SHA-256 when long). Rowversion columns are skipped: they change on
/// every write. Columns of CLR types (geography, geometry, hierarchyid) are skipped: reading them needs extra packages.
/// </summary>
public sealed class SqlServerStateCapture : IDatabaseStateCapture
{
    private const string TablesSql = """
        SELECT s.name, t.name, t.object_id
        FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id
        WHERE t.is_ms_shipped = 0
        ORDER BY s.name, t.name;
        """;

    private const string ColumnsSql = """
        SELECT c.name, ty.name, ty.is_assembly_type
        FROM sys.columns c JOIN sys.types ty ON ty.user_type_id = c.user_type_id
        WHERE c.object_id = @id
        ORDER BY c.column_id;
        """;

    private const string KeySql = """
        SELECT c.name
        FROM sys.indexes i
        JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id = @id AND i.is_primary_key = 1
        ORDER BY ic.key_ordinal;
        """;

    private const int MaxInlineBinary = 64;

    private readonly IReadOnlyDictionary<string, IReadOnlyList<SqlServerDatabase>> databasesByTarget;

    /// <param name="databasesByTarget">
    /// The databases each target writes to, by <see cref="ReplayTarget.Name"/>: the same lists the
    /// <see cref="SqlServerSnapshotResetter"/> gets. List each target's databases in the same order: they are compared
    /// by position. A missing target is an error.
    /// </param>
    public SqlServerStateCapture(IReadOnlyDictionary<string, IReadOnlyList<SqlServerDatabase>> databasesByTarget)
    {
        this.databasesByTarget = databasesByTarget;
    }

    /// <summary>The most rows read from one table. A larger table is marked truncated and not compared.</summary>
    public int MaxRowsPerTable { get; init; } = 50_000;

    /// <summary>How long reading one table may take.</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromMinutes(5);

    public async Task<DatabaseState> CaptureAsync(ReplayTarget target, CancellationToken cancellationToken = default)
    {
        if (!databasesByTarget.TryGetValue(target.Name, out var databases))
        {
            throw new InvalidOperationException(
                $"No databases configured for target '{target.Name}'. Configure an empty list if it writes to none.");
        }

        var contents = new List<DatabaseContents>(databases.Count);
        foreach (var database in databases)
        {
            contents.Add(await CaptureDatabaseAsync(database, cancellationToken).ConfigureAwait(false));
        }

        return new DatabaseState(contents);
    }

    private async Task<DatabaseContents> CaptureDatabaseAsync(SqlServerDatabase database, CancellationToken cancellationToken)
    {
        // Unpooled, like the resetter: a pooled connection left in the database would block the next revert.
        var connectionString = new SqlConnectionStringBuilder(database.ConnectionString)
        {
            InitialCatalog = database.Name,
            Pooling = false,
        }.ConnectionString;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var tables = new List<(string Schema, string Name, int Id)>();
        await using (var command = Command(connection, TablesSql))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                tables.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
            }
        }

        var contents = new List<TableContents>(tables.Count);
        foreach (var (schema, name, id) in tables)
        {
            contents.Add(await CaptureTableAsync(connection, schema, name, id, cancellationToken).ConfigureAwait(false));
        }

        return new DatabaseContents(database.Name, contents);
    }

    private async Task<TableContents> CaptureTableAsync(
        SqlConnection connection, string schema, string name, int id, CancellationToken cancellationToken)
    {
        var columns = new List<string>();
        var skipped = new List<string>();
        await using (var command = Command(connection, ColumnsSql, id))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var column = reader.GetString(0);
                var type = reader.GetString(1);
                if (reader.GetBoolean(2) || type is "timestamp" or "rowversion")
                {
                    skipped.Add(column);
                }
                else
                {
                    columns.Add(column);
                }
            }
        }

        var key = new List<string>();
        await using (var command = Command(connection, KeySql, id))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                key.Add(reader.GetString(0));
            }
        }

        // A key column that cannot be read leaves no usable key: rows are then paired by content.
        if (!key.All(k => columns.Contains(k, StringComparer.Ordinal)))
        {
            key.Clear();
        }

        var tableName = schema + "." + name;
        if (columns.Count == 0)
        {
            return new TableContents(tableName, columns, key, [], skipped);
        }

        var select = $"SELECT TOP ({MaxRowsPerTable + 1}) {string.Join(", ", columns.Select(Quote))} FROM {Quote(schema)}.{Quote(name)}"
            + (key.Count > 0 ? " ORDER BY " + string.Join(", ", key.Select(Quote)) : string.Empty) + ";";

        var rows = new List<IReadOnlyList<string?>>();
        var truncated = false;
        await using (var command = Command(connection, select))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (rows.Count == MaxRowsPerTable)
                {
                    truncated = true;
                    break;
                }

                var row = new string?[columns.Count];
                for (var i = 0; i < columns.Count; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : Format(reader.GetValue(i));
                }

                rows.Add(row);
            }
        }

        return new TableContents(tableName, columns, key, rows, skipped, truncated);
    }

    /// <summary>A value as invariant text. Public so tests and other captures format values the same way.</summary>
    public static string Format(object value) => value switch
    {
        string s => s,
        DateTime d => d.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeSpan t => t.ToString("c", CultureInfo.InvariantCulture),
        Guid g => g.ToString("D"),
        bool b => b ? "true" : "false",
        double x => x.ToString("R", CultureInfo.InvariantCulture),
        float x => x.ToString("R", CultureInfo.InvariantCulture),
        byte[] bytes => bytes.Length <= MaxInlineBinary
            ? "0x" + Convert.ToHexString(bytes)
            : $"sha256:{Convert.ToHexString(SHA256.HashData(bytes))} ({bytes.Length.ToString(CultureInfo.InvariantCulture)} bytes)",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private SqlCommand Command(SqlConnection connection, string sql, int? id = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = (int)CommandTimeout.TotalSeconds;
        if (id is not null)
        {
            command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = id.Value });
        }

        return command;
    }

    private static string Quote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";
}
