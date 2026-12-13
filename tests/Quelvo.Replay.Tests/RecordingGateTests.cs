using Quelvo.Recorder.Web;

namespace Quelvo.Replay.Tests;

/// <summary>The recorder's off file and sample rate (ADR 0143), as linked source on net10.0.</summary>
public class RecordingGateTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "quelvo-gate-root");

    private static KeyValuePair<string, string?> Setting(string key, string? value) => new(key, value);

    [Fact]
    public void Records_every_request_by_default_and_looks_for_the_off_file_in_App_Data()
    {
        var gate = RecordingGate.FromSettings([], Root);
        gate.SampleRate.ShouldBe(1);
        gate.OffFilePath.ShouldBe(Path.Combine(Root, "App_Data/quelvo-recorder.off"));
    }

    [Theory]
    [InlineData("0.25", 0.25)]
    [InlineData(" 1 ", 1.0)]
    [InlineData("0", 0.0)]
    public void Reads_the_sample_rate_in_invariant_culture(string value, double rate) =>
        RecordingGate.FromSettings([Setting(RecordingGate.SampleRateSetting, value)], Root).SampleRate.ShouldBe(rate);

    [Theory]
    [InlineData("0,25")]
    [InlineData("1.5")]
    [InlineData("-0.1")]
    [InlineData("NaN")]
    [InlineData("")]
    [InlineData("half")]
    public void An_unreadable_sample_rate_throws_so_recording_is_switched_off(string value) =>
        Should.Throw<FormatException>(() => RecordingGate.FromSettings([Setting(RecordingGate.SampleRateSetting, value)], Root));

    [Fact]
    public void Reads_a_body_size_cap_and_leaves_the_default_when_unset()
    {
        RecordingGate.FromSettings([], Root).MaxBodyBytes.ShouldBeNull();
        RecordingGate.FromSettings([Setting(RecordingGate.MaxBodyBytesSetting, "65536")], Root).MaxBodyBytes.ShouldBe(65536);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("64KB")]
    [InlineData("1e6")]
    [InlineData("99999999999")]
    public void An_unreadable_body_size_cap_throws_so_recording_is_switched_off(string value) =>
        Should.Throw<FormatException>(() => RecordingGate.FromSettings([Setting(RecordingGate.MaxBodyBytesSetting, value)], Root));

    [Fact]
    public void Takes_an_absolute_or_a_relative_off_file()
    {
        var absolute = Path.Combine(Path.GetTempPath(), "stop-recording");
        RecordingGate.FromSettings([Setting(RecordingGate.OffFileSetting, absolute)], Root).OffFilePath.ShouldBe(absolute);
        RecordingGate.FromSettings([Setting(RecordingGate.OffFileSetting, "off.txt")], Root).OffFilePath.ShouldBe(Path.Combine(Root, "off.txt"));
    }

    [Theory]
    [InlineData(1.0, 1000)]
    [InlineData(0.25, 251)]
    [InlineData(0.1, 100)]
    [InlineData(0.0, 0)]
    public void Samples_the_rate_within_one_request_in_a_thousand_and_the_same_on_every_run(double rate, int recorded)
    {
        var first = new RecordingGate(rate, "off", fileExists: _ => false);
        var second = new RecordingGate(rate, "off", fileExists: _ => false);
        var picks = Enumerable.Range(0, 1000).Select(_ => first.ShouldRecord()).ToList();

        picks.Count(p => p).ShouldBe(recorded);
        Enumerable.Range(0, 1000).Select(_ => second.ShouldRecord()).ShouldBe(picks);
    }

    [Fact]
    public void A_repeating_page_load_has_every_one_of_its_requests_sampled()
    {
        // One page load is four requests (page, CSS, script, icon), repeated. A fixed stride of four at 0.25 would
        // record the same position every time; the sample must reach all four.
        var gate = new RecordingGate(0.25, "off", fileExists: _ => false);
        var sampledPositions = Enumerable.Range(0, 40).Where(_ => gate.ShouldRecord()).Select(n => n % 4).ToHashSet();
        sampledPositions.ShouldBe([0, 1, 2, 3], ignoreOrder: true);
    }

    [Fact]
    public void The_off_file_stops_recording_within_the_check_interval_and_clearing_it_resumes()
    {
        var exists = false;
        var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var gate = new RecordingGate(1, "off", fileExists: _ => exists, utcNow: () => now);

        gate.ShouldRecord().ShouldBeTrue();

        exists = true;
        gate.ShouldRecord().ShouldBeTrue(); // not looked for again yet
        now += RecordingGate.OffFileCheckInterval;
        gate.ShouldRecord().ShouldBeFalse();
        gate.IsOff().ShouldBeTrue();

        exists = false;
        now += RecordingGate.OffFileCheckInterval;
        gate.ShouldRecord().ShouldBeTrue();
    }

    [Fact]
    public void An_off_file_that_cannot_be_looked_for_counts_as_off()
    {
        var gate = new RecordingGate(1, "off", fileExists: _ => throw new UnauthorizedAccessException());
        gate.ShouldRecord().ShouldBeFalse();
    }

    [Fact]
    public void A_real_off_file_on_disk_is_seen()
    {
        var folder = Directory.CreateTempSubdirectory("quelvo-gate-");
        try
        {
            var offFile = Path.Combine(folder.FullName, "quelvo-recorder.off");
            var now = DateTime.UtcNow;
            var gate = new RecordingGate(1, offFile, utcNow: () => now);
            gate.IsOff().ShouldBeFalse();

            File.WriteAllText(offFile, "");
            now += RecordingGate.OffFileCheckInterval;
            gate.IsOff().ShouldBeTrue();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
