using System.Globalization;
using System.Text.Json;

namespace Quelvo.Replay;

/// <summary>
/// Compares two JSON bodies by structure (ADR 0028). Each difference is reported at its JSONPath, as <c>$.items[2].name</c>.
/// Property order is ignored. Arrays are compared position by position, since order can be behaviour; an array that
/// holds the same items after normalization in another order is one meaningful diff, at <c>$.items (order)</c>
/// (ADR 0058), not one per moved item.
/// </summary>
internal static class JsonBodyComparer
{
    private const int MaxValueLength = 200;

    /// <summary>False, with nothing added, when either body is not valid JSON.</summary>
    public static bool TryCompare(string legacy, string migrated, SideNormalizers normalize, DiffSink sink)
    {
        JsonDocument legacyDocument;
        JsonDocument migratedDocument;
        try
        {
            legacyDocument = JsonDocument.Parse(legacy);
        }
        catch (JsonException)
        {
            return false;
        }

        using (legacyDocument)
        {
            try
            {
                migratedDocument = JsonDocument.Parse(migrated);
            }
            catch (JsonException)
            {
                return false;
            }

            using (migratedDocument)
            {
                CompareElements(legacyDocument.RootElement, migratedDocument.RootElement, "$", normalize, sink);
            }
        }

        return true;
    }

    private static void CompareElements(JsonElement legacy, JsonElement migrated, string path, SideNormalizers normalize, DiffSink sink)
    {
        if (sink.Full)
        {
            return;
        }

        if (legacy.ValueKind != migrated.ValueKind && !(IsBoolean(legacy) && IsBoolean(migrated)))
        {
            sink.Add(" " + path, Show(legacy), Show(migrated), DiffClassification.Meaningful);
            return;
        }

        switch (legacy.ValueKind)
        {
            case JsonValueKind.Object:
                CompareObjects(legacy, migrated, path, normalize, sink);
                break;

            case JsonValueKind.Array:
                CompareArrays(legacy, migrated, path, normalize, sink);
                break;

            case JsonValueKind.String:
                var a = legacy.GetString()!;
                var b = migrated.GetString()!;
                var same = string.Equals(normalize.Legacy(a), normalize.Migrated(b), StringComparison.Ordinal);
                if (!string.Equals(a, b, StringComparison.Ordinal))
                {
                    sink.Add(" " + path, Show(legacy), Show(migrated), same ? DiffClassification.Harmless : DiffClassification.Meaningful);
                }
                else if (!same)
                {
                    // The same text pointing at different targets (ADR 0033).
                    sink.Add(" " + path, Show(legacy), Show(migrated), DiffClassification.Meaningful);
                }

                break;

            case JsonValueKind.Number:
                var rawA = legacy.GetRawText();
                var rawB = migrated.GetRawText();
                if (!string.Equals(rawA, rawB, StringComparison.Ordinal))
                {
                    // 1.0 against 1, or 1e2 against 100: the same number written differently.
                    sink.Add(" " + path, rawA, rawB, SameNumber(legacy, migrated) ? DiffClassification.Harmless : DiffClassification.Meaningful);
                }

                break;

            default:
                // True, false and null: equal kinds are equal values.
                if (legacy.ValueKind != migrated.ValueKind)
                {
                    sink.Add(" " + path, Show(legacy), Show(migrated), DiffClassification.Meaningful);
                }

                break;
        }
    }

    private static void CompareObjects(JsonElement legacy, JsonElement migrated, string path, SideNormalizers normalize, DiffSink sink)
    {
        var legacyProperties = Properties(legacy);
        var migratedProperties = Properties(migrated);
        var matched = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (name, value) in legacyProperties)
        {
            var childPath = Child(path, name);
            if (migratedProperties.TryGetValue(name, out var other))
            {
                matched.Add(name);
                CompareElements(value, other, childPath, normalize, sink);
                continue;
            }

            // The classic "compiles but broken" bug: PascalCase became camelCase. Say so once, then compare the values.
            var renamed = migratedProperties.Keys
                .Where(k => !legacyProperties.ContainsKey(k) && string.Equals(k, name, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (renamed.Count == 1)
            {
                matched.Add(renamed[0]);
                sink.Add(" " + childPath + " (name)", name, renamed[0], DiffClassification.Meaningful);
                CompareElements(value, migratedProperties[renamed[0]], childPath, normalize, sink);
                continue;
            }

            sink.Add(" " + childPath, Show(value), null, DiffClassification.Meaningful);
        }

        foreach (var (name, value) in migratedProperties)
        {
            if (!matched.Contains(name) && !legacyProperties.ContainsKey(name))
            {
                sink.Add(" " + Child(path, name), null, Show(value), DiffClassification.Meaningful);
            }
        }
    }

    private static void CompareArrays(JsonElement legacy, JsonElement migrated, string path, SideNormalizers normalize, DiffSink sink)
    {
        var a = legacy.GetArrayLength();
        var b = migrated.GetArrayLength();
        if (a == b && a > 1)
        {
            var legacyItems = legacy.EnumerateArray().Select(e => Canonical(e, normalize.Legacy)).ToList();
            var migratedItems = migrated.EnumerateArray().Select(e => Canonical(e, normalize.Migrated)).ToList();
            if (!legacyItems.SequenceEqual(migratedItems, StringComparer.Ordinal)
                && legacyItems.Order(StringComparer.Ordinal).SequenceEqual(migratedItems.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            {
                sink.Add(" " + path + " (order)", Show(legacy), Show(migrated), DiffClassification.Meaningful);
                return;
            }
        }

        if (a != b)
        {
            sink.Add(
                " " + path + ".length", a.ToString(CultureInfo.InvariantCulture), b.ToString(CultureInfo.InvariantCulture),
                DiffClassification.Meaningful);
        }

        for (var i = 0; i < Math.Min(a, b) && !sink.Full; i++)
        {
            CompareElements(legacy[i], migrated[i], path + "[" + i.ToString(CultureInfo.InvariantCulture) + "]", normalize, sink);
        }
    }

    /// <summary>
    /// One element as text that is equal for two elements exactly when comparing them finds nothing meaningful: noise
    /// normalized, property order ignored, numbers by value.
    /// </summary>
    private static string Canonical(JsonElement element, Func<string, string> normalize)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = Properties(element)
                    .OrderBy(p => p.Key, StringComparer.Ordinal)
                    .Select(p => JsonSerializer.Serialize(p.Key) + ":" + Canonical(p.Value, normalize));
                return "{" + string.Join(",", properties) + "}";

            case JsonValueKind.Array:
                return "[" + string.Join(",", element.EnumerateArray().Select(e => Canonical(e, normalize))) + "]";

            case JsonValueKind.String:
                return JsonSerializer.Serialize(normalize(element.GetString()!));

            case JsonValueKind.Number:
                return element.TryGetDecimal(out var number)
                    ? number.ToString("G29", CultureInfo.InvariantCulture)
                    : element.GetRawText();

            default:
                return element.GetRawText();
        }
    }

    // A duplicate property name keeps its first value, as most JSON readers do.
    private static Dictionary<string, JsonElement> Properties(JsonElement element)
    {
        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            properties.TryAdd(property.Name, property.Value);
        }

        return properties;
    }

    private static string Child(string path, string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !char.IsAsciiDigit(name[0])
            ? path + "." + name
            : path + "[" + JsonSerializer.Serialize(name) + "]";

    private static bool IsBoolean(JsonElement element) => element.ValueKind is JsonValueKind.True or JsonValueKind.False;

    private static bool SameNumber(JsonElement a, JsonElement b)
    {
        if (a.TryGetDecimal(out var x) && b.TryGetDecimal(out var y))
        {
            return x == y;
        }

        return a.TryGetDouble(out var p) && b.TryGetDouble(out var q) && p.Equals(q);
    }

    private static string Show(JsonElement element)
    {
        var text = element.GetRawText();
        return text.Length <= MaxValueLength ? text : text[..MaxValueLength] + "…";
    }
}
