using System.Globalization;

namespace Quelvo.Replay;

/// <summary>
/// Compares what the legacy and migrated passes left in their databases (ADR 0028). Databases pair by position, tables
/// by schema and name, rows by primary key. Rows no key pairs up (a table without a key, or keys the app generated)
/// are then paired by content after normalization, so server-generated GUIDs and timestamps count as harmless.
/// </summary>
internal static class DatabaseStateComparer
{
    /// <summary>Migration bookkeeping tables: EF6 and EF Core keep different ones, by design.</summary>
    public static readonly IReadOnlySet<string> IgnoredTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "dbo.__MigrationHistory", "dbo.__EFMigrationsHistory",
    };

    private const string Id = ReplayResult.DatabaseExchangeId;

    public static IReadOnlyList<Diff> Compare(DatabaseState legacy, DatabaseState migrated, SideNormalizers normalize, int max)
    {
        var diffs = new List<Diff>();
        if (legacy.Databases.Count != migrated.Databases.Count)
        {
            diffs.Add(new Diff(
                Id, "databases", Count(legacy.Databases.Count), Count(migrated.Databases.Count), DiffClassification.Meaningful));
        }

        for (var i = 0; i < Math.Min(legacy.Databases.Count, migrated.Databases.Count); i++)
        {
            CompareDatabase(legacy.Databases[i], migrated.Databases[i], normalize, max, diffs);
        }

        return diffs;
    }

    private static void CompareDatabase(
        DatabaseContents legacy, DatabaseContents migrated, SideNormalizers normalize, int max, List<Diff> diffs)
    {
        var legacyTables = legacy.Tables.Where(t => !IgnoredTables.Contains(t.Name)).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var migratedTables = migrated.Tables.Where(t => !IgnoredTables.Contains(t.Name)).ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var name in legacyTables.Keys.Concat(migratedTables.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var field = $"db {legacy.Name}.{name}";
            var a = legacyTables.GetValueOrDefault(name);
            var b = migratedTables.GetValueOrDefault(name);
            if (a is null || b is null)
            {
                diffs.Add(new Diff(Id, field, a is null ? null : "table", b is null ? null : "table", DiffClassification.Meaningful));
                continue;
            }

            if (a.Truncated || b.Truncated)
            {
                // A partial read proves nothing about the rows not read.
                diffs.Add(new Diff(
                    Id, field, a.Truncated ? "too many rows to compare" : Count(a.Rows.Count) + " rows",
                    b.Truncated ? "too many rows to compare" : Count(b.Rows.Count) + " rows", DiffClassification.Meaningful));
                continue;
            }

            var sink = new DiffSink(Id, field, max);
            CompareTable(a, b, normalize, sink);
            diffs.AddRange(sink.Finish());
        }
    }

    private static void CompareTable(TableContents legacy, TableContents migrated, SideNormalizers normalize, DiffSink sink)
    {
        if (!legacy.Columns.SequenceEqual(migrated.Columns, StringComparer.OrdinalIgnoreCase))
        {
            // Rows of different shapes cannot be compared value by value.
            sink.Add(" columns", string.Join(", ", legacy.Columns), string.Join(", ", migrated.Columns), DiffClassification.Meaningful);
            return;
        }

        var columns = legacy.Columns;
        int[] key = legacy.KeyColumns.SequenceEqual(migrated.KeyColumns, StringComparer.OrdinalIgnoreCase)
            ? [.. legacy.KeyColumns.Select(k => IndexOf(columns, k)).Where(i => i >= 0)]
            : [];

        var unmatchedLegacy = new List<IReadOnlyList<string?>>();
        var unmatchedMigrated = new List<IReadOnlyList<string?>>();

        if (key.Length > 0)
        {
            var migratedByKey = new Dictionary<string, IReadOnlyList<string?>>(StringComparer.Ordinal);
            foreach (var row in migrated.Rows)
            {
                if (!migratedByKey.TryAdd(KeyOf(row, key), row))
                {
                    unmatchedMigrated.Add(row);
                }
            }

            foreach (var row in legacy.Rows)
            {
                if (!migratedByKey.Remove(KeyOf(row, key), out var other))
                {
                    unmatchedLegacy.Add(row);
                    continue;
                }

                for (var c = 0; c < columns.Count && !sink.Full; c++)
                {
                    var classification = CompareValue(row[c], other[c], normalize);
                    if (classification is not null)
                    {
                        sink.Add($" [{KeyText(columns, row, key)}] {columns[c]}", row[c], other[c], classification.Value);
                    }
                }
            }

            unmatchedMigrated.AddRange(migratedByKey.Values);
        }
        else
        {
            unmatchedLegacy.AddRange(legacy.Rows);
            unmatchedMigrated.AddRange(migrated.Rows);
        }

        PairByContent(columns, key, unmatchedLegacy, unmatchedMigrated, normalize, sink);
    }

    /// <summary>
    /// Pairs leftover rows that are identical, then rows identical after normalization (harmless). Whatever is left was
    /// written by only one side.
    /// </summary>
    private static void PairByContent(
        IReadOnlyList<string> columns,
        int[] key,
        List<IReadOnlyList<string?>> legacy,
        List<IReadOnlyList<string?>> migrated,
        SideNormalizers normalize,
        DiffSink sink)
    {
        RemovePairs(legacy, migrated, row => RowText(row, s => s), row => RowText(row, s => s), (_, _) => { });
        RemovePairs(legacy, migrated, row => RowText(row, normalize.Legacy), row => RowText(row, normalize.Migrated), (a, b) =>
            sink.Add(" " + RowLabel(columns, a, key), Show(columns, a), Show(columns, b), DiffClassification.Harmless));

        foreach (var row in legacy)
        {
            sink.Add(" " + RowLabel(columns, row, key), Show(columns, row), null, DiffClassification.Meaningful);
        }

        foreach (var row in migrated)
        {
            sink.Add(" " + RowLabel(columns, row, key), null, Show(columns, row), DiffClassification.Meaningful);
        }
    }

    private static void RemovePairs(
        List<IReadOnlyList<string?>> legacy,
        List<IReadOnlyList<string?>> migrated,
        Func<IReadOnlyList<string?>, string> legacyText,
        Func<IReadOnlyList<string?>, string> migratedText,
        Action<IReadOnlyList<string?>, IReadOnlyList<string?>> paired)
    {
        var waiting = new Dictionary<string, Queue<int>>(StringComparer.Ordinal);
        for (var i = 0; i < migrated.Count; i++)
        {
            var t = migratedText(migrated[i]);
            if (!waiting.TryGetValue(t, out var queue))
            {
                waiting[t] = queue = new Queue<int>();
            }

            queue.Enqueue(i);
        }

        var usedMigrated = new HashSet<int>();
        var keptLegacy = new List<IReadOnlyList<string?>>();
        foreach (var row in legacy)
        {
            if (waiting.TryGetValue(legacyText(row), out var queue) && queue.TryDequeue(out var match))
            {
                usedMigrated.Add(match);
                paired(row, migrated[match]);
            }
            else
            {
                keptLegacy.Add(row);
            }
        }

        legacy.Clear();
        legacy.AddRange(keptLegacy);
        var keptMigrated = migrated.Where((_, i) => !usedMigrated.Contains(i)).ToList();
        migrated.Clear();
        migrated.AddRange(keptMigrated);
    }

    private static DiffClassification? CompareValue(string? legacy, string? migrated, SideNormalizers normalize)
    {
        if (string.Equals(legacy, migrated, StringComparison.Ordinal))
        {
            return null;
        }

        return legacy is not null && migrated is not null
            && string.Equals(normalize.Legacy(legacy), normalize.Migrated(migrated), StringComparison.Ordinal)
                ? DiffClassification.Harmless
                : DiffClassification.Meaningful;
    }

    private static int IndexOf(IReadOnlyList<string> columns, string name)
    {
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    // Unit separator between values, and a marker for null, so ("a", "bc") and ("ab", "c") or null and "" never collide.
    private static string RowText(IEnumerable<string?> values, Func<string, string> map) =>
        string.Join('\u001f', values.Select(v => v is null ? "\u0000" : map(v)));

    private static string KeyOf(IReadOnlyList<string?> row, int[] key) => RowText(key.Select(i => row[i]), s => s);

    private static string KeyText(IReadOnlyList<string> columns, IReadOnlyList<string?> row, int[] key) =>
        string.Join(", ", key.Select(i => columns[i] + "=" + (row[i] ?? "NULL")));

    private static string RowLabel(IReadOnlyList<string> columns, IReadOnlyList<string?> row, int[] key) =>
        key.Length > 0 ? $"[{KeyText(columns, row, key)}]" : "row";

    private static string Show(IReadOnlyList<string> columns, IReadOnlyList<string?> row)
    {
        var text = string.Join(", ", columns.Select((c, i) => c + "=" + (row[i] ?? "NULL")));
        return text.Length <= 300 ? text : text[..300] + "…";
    }

    private static string Count(int count) => count.ToString(CultureInfo.InvariantCulture);
}
