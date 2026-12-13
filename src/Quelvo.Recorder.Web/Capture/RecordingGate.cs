// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay.Tests (net10.0),
// so it must not use System.Web and must build for both.
using System.Globalization;
using System.Threading;

namespace Quelvo.Recorder.Web;

/// <summary>
/// Decides, per request, whether the recorder records (ADR 0143): an off file that stops recording without restarting
/// the app, and a sample rate. Any doubt means "don't record"; the request itself is never affected.
/// </summary>
public sealed class RecordingGate
{
    /// <summary>appSetting: the share of requests recorded, from 0 to 1 (invariant culture). Default 1, every request.</summary>
    public const string SampleRateSetting = "Quelvo.Recorder:SampleRate";

    /// <summary>
    /// appSetting: the off file's path. A relative path is taken from the app's root folder. While the file exists,
    /// nothing is recorded. Default <see cref="DefaultOffFile"/>.
    /// </summary>
    public const string OffFileSetting = "Quelvo.Recorder:OffFile";

    /// <summary>
    /// appSetting: the most bytes kept of each request or response body, a whole number above 0. Unset, the module's
    /// default (1 MiB) stays.
    /// </summary>
    public const string MaxBodyBytesSetting = "Quelvo.Recorder:MaxBodyBytes";

    /// <summary>In App_Data, which IIS never serves.</summary>
    public const string DefaultOffFile = "App_Data/quelvo-recorder.off";

    /// <summary>How often the off file is looked for. Creating it stops new recordings within this time.</summary>
    public static readonly TimeSpan OffFileCheckInterval = TimeSpan.FromSeconds(2);

    private const double GoldenRatioConjugate = 0.6180339887498949;

    private readonly Func<string, bool> fileExists;
    private readonly Func<DateTime> utcNow;
    private long requests;
    private long nextCheckTicks;
    private volatile bool off;

    public RecordingGate(double sampleRate, string offFilePath, Func<string, bool>? fileExists = null, Func<DateTime>? utcNow = null)
    {
        if (double.IsNaN(sampleRate) || sampleRate < 0 || sampleRate > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(sampleRate), sampleRate, "The sample rate must be from 0 to 1.");
        }

        SampleRate = sampleRate;
        OffFilePath = offFilePath ?? throw new ArgumentNullException(nameof(offFilePath));
        this.fileExists = fileExists ?? File.Exists;
        this.utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public double SampleRate { get; }

    public string OffFilePath { get; }

    /// <summary>
    /// The body-size cap from <see cref="MaxBodyBytesSetting"/>, or null when it is not set. When set, it replaces any
    /// value code gave <c>RecordingHttpModule.MaxBodyBytes</c>: the appSetting is the operator's control.
    /// </summary>
    public int? MaxBodyBytes { get; private set; }

    /// <summary>
    /// Builds a gate from appSettings. An unreadable sample rate throws <see cref="FormatException"/>, so the module
    /// switches recording off, as for any setting it cannot apply (ADR 0023).
    /// </summary>
    public static RecordingGate FromSettings(IEnumerable<KeyValuePair<string, string?>> settings, string appRoot)
    {
        var sampleRate = 1.0;
        var offFile = DefaultOffFile;
        int? maxBodyBytes = null;
        foreach (var setting in settings)
        {
            var key = setting.Key ?? string.Empty;
            var value = (setting.Value ?? string.Empty).Trim();
            if (key.Equals(SampleRateSetting, StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out sampleRate)
                    || double.IsNaN(sampleRate) || sampleRate < 0 || sampleRate > 1)
                {
                    throw new FormatException($"{SampleRateSetting} must be a number from 0 to 1, such as 0.25.");
                }
            }
            else if (key.Equals(OffFileSetting, StringComparison.OrdinalIgnoreCase) && value.Length > 0)
            {
                offFile = value;
            }
            else if (key.Equals(MaxBodyBytesSetting, StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) || bytes <= 0)
                {
                    throw new FormatException($"{MaxBodyBytesSetting} must be a whole number of bytes above 0, such as 65536.");
                }

                maxBodyBytes = bytes;
            }
        }

        var path = Path.IsPathRooted(offFile) ? offFile : Path.Combine(appRoot, offFile);
        return new RecordingGate(sampleRate, path) { MaxBodyBytes = maxBodyBytes };
    }

    /// <summary>True when this request should be recorded: the off file is absent and the request is in the sample.</summary>
    public bool ShouldRecord() => !IsOff() && InSample();

    /// <summary>
    /// True while the off file exists, looked for at most every <see cref="OffFileCheckInterval"/>. If it cannot be
    /// looked for, the gate counts as off.
    /// </summary>
    public bool IsOff()
    {
        var now = utcNow().Ticks;
        var next = Interlocked.Read(ref nextCheckTicks);
        if (now >= next && Interlocked.CompareExchange(ref nextCheckTicks, now + OffFileCheckInterval.Ticks, next) == next)
        {
            try
            {
                off = fileExists(OffFilePath);
            }
            catch (Exception)
            {
                off = true;
            }
        }

        return off;
    }

    /// <summary>
    /// Every request at rate 1, none at 0. Otherwise request n (from 0) is kept when frac(n × 0.618…) is below the rate:
    /// a golden-ratio sequence, evenly spread with no short period, and the same on every run. A fixed stride such as
    /// "every fourth request" would line up with a page's own requests (page, CSS, script, icon) and could record the
    /// same asset every time.
    /// </summary>
    private bool InSample()
    {
        if (SampleRate >= 1)
        {
            return true;
        }

        if (SampleRate <= 0)
        {
            return false;
        }

        var n = Interlocked.Increment(ref requests) - 1;
        var position = n * GoldenRatioConjugate;
        return position - Math.Floor(position) < SampleRate;
    }
}
