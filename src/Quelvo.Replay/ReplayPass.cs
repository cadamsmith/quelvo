using System.Text.Json;
using System.Text.Json.Serialization;

namespace Quelvo.Replay;

/// <summary>
/// What one target did in one replay pass (ADR 0197): each response, what its databases held at the end, the files it
/// wrote, the calls it made to the stubs and its sign-ins. A replay compares two passes. A pass saved to a file is the
/// expected side of a later run against one app: the regression suite (ADR 0062).
/// </summary>
/// <param name="StartedAt">When the pass started, on the replaying machine's clock and with its offset.</param>
/// <param name="FinishedAt">When the pass ended. Values between the two read as moments of the pass (ADR 0058).</param>
public sealed record ReplayPass(
    ReplayTarget Target,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IReadOnlyList<PassExchange> Exchanges)
{
    /// <summary>Recorded requests the pass did not send, with the reason.</summary>
    public IReadOnlyList<SkippedExchange> Skipped { get; init; } = [];

    /// <summary>What the target's databases held at the end of the pass; null when they were not read.</summary>
    public DatabaseState? Database { get; init; }

    /// <summary>What the pass did to each of the target's folders; null when no folders were given.</summary>
    public IReadOnlyList<FolderChanges>? Files { get; init; }

    /// <summary>True when stubs ran during the pass, so <see cref="SideEffects"/> is every call the target made.</summary>
    public bool SideEffectsLogged { get; init; }

    /// <summary>The calls the target made to the stubs during the pass.</summary>
    public IReadOnlyList<SideEffectCall> SideEffects { get; init; } = [];

    /// <summary>The sign-ins made during the pass (ADR 0038).</summary>
    public IReadOnlyList<SignInAttempt> SignIns { get; init; } = [];
}

/// <summary>One recorded request as one target answered it.</summary>
/// <param name="Refreshed">Redacted inputs the target gave a fresh value for, such as the antiforgery token (ADR 0030).</param>
public sealed record PassExchange(
    string ExchangeId, string Method, string PathAndQuery, ResponseSnapshot Response, IReadOnlyList<string> Refreshed)
{
    /// <summary>What the recorder redacted in the request (names only), as recorded (ADR 0023).</summary>
    public IReadOnlyList<string> Redacted { get; init; } = [];
}

/// <summary>
/// Reads and writes a <see cref="ReplayPass"/> as a JSON file (ADR 0197). The file holds full responses and table rows,
/// as a recording does: it belongs where the recording is kept, never in this repository.
/// </summary>
public static class ReplayPassFile
{
    /// <summary>The file format's version. A file with another one is refused.</summary>
    public const int Format = 1;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string ToJson(ReplayPass pass) =>
        JsonSerializer.Serialize(new SavedPass { Format = Format, Pass = pass }, JsonOptions);

    public static void Save(ReplayPass pass, string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, ToJson(pass));
    }

    /// <exception cref="InvalidDataException">The file is not a saved pass this version can read.</exception>
    public static ReplayPass Load(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"The expected results could not be read from {path}: {ex.Message}", ex);
        }

        return FromJson(json, path);
    }

    /// <exception cref="InvalidDataException">The text is not a saved pass this version can read.</exception>
    public static ReplayPass FromJson(string json, string source = "the expected results")
    {
        SavedPass? saved;
        try
        {
            saved = JsonSerializer.Deserialize<SavedPass>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{source} is not a saved replay pass: {ex.Message}", ex);
        }

        if (saved?.Pass is not { } pass)
        {
            throw new InvalidDataException($"{source} holds no replay pass.");
        }

        if (saved.Format != Format)
        {
            throw new InvalidDataException(
                $"{source} has format {saved.Format}; this quelvo reads format {Format}. Save the expected results again.");
        }

        // JSON gives case-sensitive dictionaries; header names are compared without case everywhere else.
        return pass with
        {
            Exchanges = [.. pass.Exchanges.Select(e => e with { Response = WithHeaderComparer(e.Response) })],
            Files = pass.Files?.Select(f => f with
            {
                Changes = [.. f.Changes.Select(c => c with { Contents = c.Contents is null ? null : WithHeaderComparer(c.Contents) })],
            }).ToList(),
        };
    }

    private static ResponseSnapshot WithHeaderComparer(ResponseSnapshot response) =>
        response with { Headers = new Dictionary<string, string>(response.Headers, StringComparer.OrdinalIgnoreCase) };

    private sealed class SavedPass
    {
        public int Format { get; set; }

        public ReplayPass? Pass { get; set; }
    }
}
