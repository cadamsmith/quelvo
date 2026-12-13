using System.Text.Json;
using Quelvo.Recording;

namespace Quelvo.Replay;

/// <summary>
/// Reads a recording folder written by the recorder's <c>FileRecordingSink</c>: one JSON document per exchange
/// (ADR 0019). Files still being written (<c>*.tmp</c>) are skipped.
/// </summary>
public static class RecordingLoader
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Every exchange in the folder, oldest first.</summary>
    public static IReadOnlyList<RecordedExchange> LoadDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException($"Recording folder not found: {directory}");
        }

        return Directory.EnumerateFiles(directory, "*.json")
            .Select(LoadFile)
            .OrderBy(e => e.StartedAt)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .ToList();
    }

    public static RecordedExchange LoadFile(string path) => Parse(File.ReadAllText(path), path);

    public static RecordedExchange Parse(string json, string source = "recording")
    {
        RecordedExchange? exchange;
        try
        {
            exchange = JsonSerializer.Deserialize<RecordedExchange>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{source}: not a valid recorded exchange: {ex.Message}", ex);
        }

        if (exchange is null)
        {
            throw new InvalidDataException($"{source}: empty recording.");
        }

        if (exchange.FormatVersion != RecordingFormat.Version)
        {
            throw new InvalidDataException(
                $"{source}: recording format version {exchange.FormatVersion} is not supported (expected {RecordingFormat.Version}).");
        }

        // The serializer creates plain dictionaries; header names are case-insensitive.
        exchange.Request.Headers = new Dictionary<string, string>(exchange.Request.Headers, StringComparer.OrdinalIgnoreCase);
        exchange.Response.Headers = new Dictionary<string, string>(exchange.Response.Headers, StringComparer.OrdinalIgnoreCase);
        return exchange;
    }
}
