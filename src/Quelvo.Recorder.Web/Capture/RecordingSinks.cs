// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay.Tests (net10.0),
// so it must not use System.Web and must build for both.
using System.Globalization;
using System.Text;
using Quelvo.Recording;

namespace Quelvo.Recorder.Web;

/// <summary>Where scrubbed exchanges go (file, queue, ...).</summary>
public interface IRecordingSink
{
    void Write(RecordedExchange exchange);
}

/// <summary>Default sink: drops everything. Nothing is persisted until a real sink is configured.</summary>
public sealed class NullRecordingSink : IRecordingSink
{
    public void Write(RecordedExchange exchange)
    {
    }
}

/// <summary>
/// Writes each exchange to its own JSON file in one folder: <c>{startedAt UTC}-{id}.json</c>, so concurrent requests
/// never share a file and the names sort by start time. Each file is written under a <c>.tmp</c> name and then
/// renamed, so a reader never sees half a file (ADR 0019).
/// </summary>
public sealed class FileRecordingSink : IRecordingSink
{
    public const string TempExtension = ".tmp";

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

    public FileRecordingSink(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("A recording directory is required.", nameof(directory));
        }

        Directory = directory;
        System.IO.Directory.CreateDirectory(directory);
    }

    public string Directory { get; }

    public static string FileName(RecordedExchange exchange)
    {
        if (exchange == null)
        {
            throw new ArgumentNullException(nameof(exchange));
        }

        var started = exchange.StartedAt.UtcDateTime.ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture);
        return started + "-" + exchange.Id + ".json";
    }

    public void Write(RecordedExchange exchange)
    {
        var path = Path.Combine(Directory, FileName(exchange));
        var temp = path + TempExtension;
        File.WriteAllText(temp, RecordingJsonWriter.Write(exchange), Utf8NoBom);
        File.Move(temp, path);
    }
}
