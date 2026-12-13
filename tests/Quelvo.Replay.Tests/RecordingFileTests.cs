using System.Text;
using Quelvo.Recorder.Web;
using Quelvo.Recording;

namespace Quelvo.Replay.Tests;

/// <summary>The recorder's capture code (linked source) and the replay loader, which meet only through files.</summary>
public sealed class RecordingFileTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "quelvo-recording-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static RecordedExchange Sample(DateTimeOffset startedAt, string id = "abc")
    {
        var exchange = new RecordedExchange
        {
            Id = id,
            StartedAt = startedAt,
            DurationMs = 12.345678901234567,
            SessionKey = "s1",
            UserKey = null,
        };
        exchange.Request.Method = "POST";
        exchange.Request.PathAndQuery = "/api/items?q=café&x=\"1\"";
        exchange.Request.Headers["Content-Type"] = "application/json; charset=utf-8";
        exchange.Request.Body = "{\"name\":\"Ada \\\"the\\\" first\",\"emoji\":\"\U0001F600\",\"ctl\":\"\u0001\"}\r\n\tline\u2028";
        exchange.Request.BodyBytes = 60;
        exchange.Response.StatusCode = 201;
        exchange.Response.Headers["Location"] = "/api/items/7";
        exchange.Response.Body = "<p>café</p>";
        exchange.Response.BodyBytes = 5_000_000;
        exchange.Response.BodyTruncated = true;
        exchange.Request.Redacted.AddRange(["header:X-Api-Key", "json:$.name"]);
        return exchange;
    }

    [Fact]
    public void Writer_output_reads_back_equal_through_the_loader()
    {
        var original = Sample(new DateTimeOffset(2026, 11, 25, 10, 15, 30, 123, TimeSpan.FromHours(-5)).AddTicks(4567));

        var loaded = RecordingLoader.Parse(RecordingJsonWriter.Write(original));

        loaded.FormatVersion.ShouldBe(RecordingFormat.Version);
        loaded.Id.ShouldBe(original.Id);
        loaded.StartedAt.ShouldBe(original.StartedAt);
        loaded.StartedAt.Offset.ShouldBe(original.StartedAt.Offset);
        loaded.DurationMs.ShouldBe(original.DurationMs);
        loaded.SessionKey.ShouldBe("s1");
        loaded.UserKey.ShouldBeNull();
        loaded.Request.Method.ShouldBe("POST");
        loaded.Request.PathAndQuery.ShouldBe(original.Request.PathAndQuery);
        loaded.Request.Body.ShouldBe(original.Request.Body);
        loaded.Request.BodyBytes.ShouldBe(60);
        loaded.Request.BodyOmitted.ShouldBeNull();
        loaded.Response.StatusCode.ShouldBe(201);
        loaded.Response.Body.ShouldBe(original.Response.Body);
        loaded.Response.BodyBytes.ShouldBe(5_000_000);
        loaded.Response.BodyTruncated.ShouldBeTrue();
        loaded.Request.Headers["content-type"].ShouldBe("application/json; charset=utf-8");
        loaded.Response.Headers["LOCATION"].ShouldBe("/api/items/7");
        loaded.Request.Redacted.ShouldBe(["header:X-Api-Key", "json:$.name"]);
        loaded.Response.Redacted.ShouldBeEmpty();
    }

    [Fact]
    public void Writer_replaces_a_lone_surrogate_so_the_file_stays_readable()
    {
        var exchange = Sample(DateTimeOffset.UnixEpoch);
        exchange.Response.Body = "a\ud800b";

        RecordingLoader.Parse(RecordingJsonWriter.Write(exchange)).Response.Body.ShouldBe("a�b");
    }

    [Fact]
    public void File_sink_writes_one_file_per_exchange_and_the_loader_orders_them_by_start()
    {
        var sink = new FileRecordingSink(directory);
        var later = Sample(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero), "later");
        var earlier = Sample(new DateTimeOffset(2026, 11, 25, 7, 0, 0, TimeSpan.FromHours(-2)), "earlier");
        sink.Write(later);
        sink.Write(earlier);
        File.WriteAllText(Path.Combine(directory, "half-written.json" + FileRecordingSink.TempExtension), "{");

        Directory.GetFiles(directory, "*.json").Select(Path.GetFileName).Order(StringComparer.Ordinal).ShouldBe(
            ["20261125T0900000000000Z-earlier.json", "20261125T1200000000000Z-later.json"]);
        RecordingLoader.LoadDirectory(directory).Select(e => e.Id).ShouldBe(["earlier", "later"]);
    }

    [Fact]
    public void Loader_rejects_an_unknown_format_version_and_broken_json()
    {
        var exchange = Sample(DateTimeOffset.UnixEpoch);
        exchange.FormatVersion = 99;

        Should.Throw<InvalidDataException>(() => RecordingLoader.Parse(RecordingJsonWriter.Write(exchange), "x.json"))
            .Message.ShouldContain("format version 99");
        Should.Throw<InvalidDataException>(() => RecordingLoader.Parse("{\"formatVersion\":", "y.json"))
            .Message.ShouldStartWith("y.json:");
    }

    [Fact]
    public void Capturing_stream_passes_everything_through_and_keeps_up_to_the_cap()
    {
        using var inner = new MemoryStream();
        using var capture = new CapturingStream(inner, maxCapturedBytes: 5);

        capture.Write("abc"u8.ToArray(), 0, 3);
        capture.Write("defgh"u8.ToArray(), 1, 4);
        capture.Flush();

        inner.ToArray().ShouldBe("abcefgh"u8.ToArray());
        capture.GetCapturedBytes().ShouldBe("abcef"u8.ToArray());
        capture.TotalBytes.ShouldBe(7);
        capture.Truncated.ShouldBeTrue();
    }

    [Fact]
    public void Capturing_read_stream_passes_everything_through_and_keeps_up_to_the_cap()
    {
        using var capture = new CapturingReadStream(new MemoryStream("abcdefgh"u8.ToArray()), maxCapturedBytes: 5);

        var read = new MemoryStream();
        var buffer = new byte[3];
        int n;
        while ((n = capture.Read(buffer, 0, buffer.Length)) > 0)
        {
            read.Write(buffer, 0, n);
        }

        read.ToArray().ShouldBe("abcdefgh"u8.ToArray());
        capture.GetCapturedBytes().ShouldBe("abcde"u8.ToArray());
        capture.TotalBytes.ShouldBe(8);
        capture.ReachedEnd.ShouldBeTrue();
    }

    [Fact]
    public void Capturing_read_stream_keeps_its_copy_after_the_reader_disposes_it()
    {
        // The app's `using (new StreamReader(Request.InputStream))` must not lose what the recorder kept.
        var capture = new CapturingReadStream(new MemoryStream("{\"a\":1}"u8.ToArray()), maxCapturedBytes: 100);
        using (var reader = new StreamReader(capture))
        {
            reader.ReadToEnd().ShouldBe("{\"a\":1}");
        }

        capture.GetCapturedBytes().ShouldBe("{\"a\":1}"u8.ToArray());
        capture.TotalBytes.ShouldBe(7);
    }

    [Fact]
    public void Request_bodies_are_kept_only_for_form_posts_and_json_which_the_scrubber_can_go_through()
    {
        var form = "user=ada&password=hunter2"u8.ToArray();
        BodyCapture.FromRequest("application/x-www-form-urlencoded; charset=utf-8", form, form.Length).Body
            .ShouldBe("user=ada&password=hunter2");
        BodyCapture.FromRequest("application/vnd.api+json", "{}"u8.ToArray(), 2).Body.ShouldBe("{}");

        foreach (var contentType in new[] { "Multipart/Form-Data; boundary=x", "application/xml", "text/plain" })
        {
            var body = BodyCapture.FromRequest(contentType, form, form.Length);
            body.Body.ShouldBeNull();
            body.BodyBytes.ShouldBe(form.Length);
            body.BodyOmitted.ShouldBe(BodyCapture.OmittedNoScrubber);
        }

        BodyCapture.FromRequest("application/octet-stream", [1, 2], 2).BodyOmitted.ShouldBe(BodyCapture.OmittedNotText);
    }

    [Fact]
    public void Text_bodies_are_decoded_with_their_charset_and_binary_or_compressed_bodies_are_omitted()
    {
        var latin1 = Encoding.Latin1.GetBytes("café");

        BodyCapture.FromResponse("text/html; charset=ISO-8859-1", null, latin1, latin1.Length).Body.ShouldBe("café");
        BodyCapture.FromResponse("application/json", null, "{\"a\":\"é\"}"u8.ToArray(), 10).Body.ShouldBe("{\"a\":\"é\"}");
        BodyCapture.FromResponse("application/problem+json; charset=\"utf-8\"", null, "{}"u8.ToArray(), 2).Body.ShouldBe("{}");
        BodyCapture.FromResponse("text/plain; charset=no-such-charset", null, "ok"u8.ToArray(), 2).Body.ShouldBe("ok");

        var truncated = BodyCapture.FromResponse("text/plain", null, "abc"u8.ToArray(), 1000);
        truncated.Body.ShouldBe("abc");
        truncated.BodyTruncated.ShouldBeTrue();

        var gzip = BodyCapture.FromResponse("text/html", "gzip", [0x1f, 0x8b], 2);
        gzip.Body.ShouldBeNull();
        gzip.BodyOmitted.ShouldBe(BodyCapture.OmittedEncodedPrefix + "gzip");
        BodyCapture.FromResponse("text/plain", "identity", "ok"u8.ToArray(), 2).Body.ShouldBe("ok");

        var image = BodyCapture.FromResponse("image/png", null, [0x89, 0x50], 2);
        image.Body.ShouldBeNull();
        image.BodyOmitted.ShouldBe(BodyCapture.OmittedNotText);
        BodyCapture.FromResponse(null, null, [1], 1).BodyOmitted.ShouldBe(BodyCapture.OmittedNotText);

        // ASP.NET's default content type on a binary body (eShop's /api/files): omitted, not decoded into garbage.
        var binary = BodyCapture.FromResponse("text/html", null, [0x00, 0x01, 0x00, 0x00, 0xFF], 721);
        binary.Body.ShouldBeNull();
        binary.BodyBytes.ShouldBe(721);
        binary.BodyOmitted.ShouldBe(BodyCapture.OmittedBinaryUnderText);
        BodyCapture.FromRequest("application/json", [0x7B, 0x00, 0x7D], 3).BodyOmitted.ShouldBe(BodyCapture.OmittedBinaryUnderText);
        var utf16 = Encoding.Unicode.GetBytes("hé");
        BodyCapture.FromResponse("text/plain; charset=utf-16", null, utf16, utf16.Length).Body.ShouldBe("hé");

        var empty = BodyCapture.FromResponse("text/html", null, [], 0);
        empty.Body.ShouldBeNull();
        empty.BodyOmitted.ShouldBeNull();
    }
}
