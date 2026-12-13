using System.Diagnostics;
using System.Web;
using System.Web.Configuration;
using System.Web.SessionState;
using Quelvo.Recording;

namespace Quelvo.Recorder.Web;

/// <summary>
/// Drop-in IIS module for the legacy app. Captures request/response pairs, scrubs them, and hands them to a sink.
/// Records method, URL, status, headers, timing, bodies (up to <see cref="MaxBodyBytes"/>) and keyed hashes of the
/// session id and user name. Every exchange is scrubbed by the policy of ADR 0023 before it is written.
/// </summary>
/// <remarks>
/// Register in web.config under system.webServer/modules:
/// <c>&lt;add name="QuelvoRecorder" type="Quelvo.Recorder.Web.RecordingHttpModule, Quelvo.Recorder.Web" /&gt;</c>
/// and either add the <see cref="DirectorySetting"/> appSetting or set <see cref="Sink"/> at startup, for example to a
/// <see cref="FileRecordingSink"/>. The scrubbing settings (<see cref="ScrubPolicy"/>) are appSettings too. A setting
/// that cannot be applied switches recording off. The module never fails a request: a recording error is traced and
/// the exchange is dropped.
/// </remarks>
public sealed class RecordingHttpModule : IHttpModule
{
    private const string ExchangeKey = "Quelvo.Recorder.Exchange";
    private const string StopwatchKey = "Quelvo.Recorder.Stopwatch";
    private const string CaptureKey = "Quelvo.Recorder.Capture";
    private const string RequestCaptureKey = "Quelvo.Recorder.RequestCapture";

    /// <summary>
    /// The policy built from appSettings, used by the default scrubber and for the session and user keys.
    /// Code may set it at startup; appSettings then do not replace it.
    /// </summary>
    public static ScrubPolicy? Policy { get; set; }

    /// <summary>
    /// Scrubber applied to every exchange. Scrubbing is not optional: when this is null, the module uses a
    /// <see cref="PolicyScrubber"/> on <see cref="Policy"/>.
    /// </summary>
    public static IScrubber? Scrubber { get; set; }

    /// <summary>True when a setting could not be applied: nothing is recorded (ADR 0023).</summary>
    public static bool Disabled { get; private set; }

    public static IRecordingSink Sink { get; set; } = new NullRecordingSink();

    /// <summary>
    /// The off file and the sample rate (ADR 0143), built from appSettings. Code may set it at startup; appSettings
    /// then do not replace it.
    /// </summary>
    public static RecordingGate? Gate { get; set; }

    /// <summary>The most bytes kept of each request or response body. Longer bodies are recorded truncated.</summary>
    public static int MaxBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// appSetting naming a folder for a <see cref="FileRecordingSink"/>, so the recorder can be dropped into an app by
    /// changing only Web.config (ADR 0021). A relative path is taken from the app's root folder. Ignored when code
    /// has already set <see cref="Sink"/>.
    /// </summary>
    public const string DirectorySetting = "Quelvo.Recorder:Directory";

    private static readonly object ConfigureLock = new object();
    private static volatile bool configured;

    public void Init(HttpApplication context)
    {
        // Init runs once per HttpApplication instance, and IIS creates several of them; configure only once.
        ConfigureFromAppSettings();
        context.BeginRequest += OnBeginRequest;
        context.EndRequest += OnEndRequest;
    }

    public void Dispose()
    {
    }

    private static void ConfigureFromAppSettings()
    {
        if (configured)
        {
            return;
        }

        lock (ConfigureLock)
        {
            if (configured)
            {
                return;
            }

            configured = true;
            try
            {
                var appSettings = WebConfigurationManager.AppSettings;
                var settings = new List<KeyValuePair<string, string?>>();
                foreach (var key in appSettings.AllKeys)
                {
                    settings.Add(new KeyValuePair<string, string?>(key, appSettings[key]));
                }

                Policy ??= ScrubPolicy.FromSettings(settings);
                Scrubber ??= new PolicyScrubber(Policy);
                Gate ??= RecordingGate.FromSettings(settings, HttpRuntime.AppDomainAppPath);
                if (Gate.MaxBodyBytes is int maxBodyBytes)
                {
                    MaxBodyBytes = maxBodyBytes;
                }
            }
            catch (Exception ex)
            {
                // A setting that cannot be applied must not leave scrubbing weaker than intended, or record more than
                // the sample rate allows: record nothing.
                Disabled = true;
                Trace.TraceError("Quelvo recorder: settings not applied, recording is off: {0}", ex);
                return;
            }

            try
            {
                var directory = WebConfigurationManager.AppSettings[DirectorySetting];
                if (string.IsNullOrWhiteSpace(directory) || Sink is not NullRecordingSink)
                {
                    return;
                }

                if (!Path.IsPathRooted(directory))
                {
                    directory = Path.Combine(HttpRuntime.AppDomainAppPath, directory);
                }

                Sink = new FileRecordingSink(directory);
            }
            catch (Exception ex)
            {
                // Never fail the legacy app because of the recorder: without a sink, nothing is recorded.
                Trace.TraceError("Quelvo recorder: {0} not applied: {1}", DirectorySetting, ex);
            }
        }
    }

    private static void OnBeginRequest(object sender, EventArgs e)
    {
        if (Disabled)
        {
            return;
        }

        var http = ((HttpApplication)sender).Context;
        try
        {
            // No gate means configuration did not finish: record nothing.
            if (Gate?.ShouldRecord() != true)
            {
                return;
            }

            var exchange = new RecordedExchange { StartedAt = DateTimeOffset.UtcNow };
            exchange.Request.Method = http.Request.HttpMethod;
            exchange.Request.PathAndQuery = http.Request.RawUrl;
            foreach (var key in http.Request.Headers.AllKeys)
            {
                exchange.Request.Headers[key] = http.Request.Headers[key];
            }

            var capture = new CapturingStream(http.Response.Filter, MaxBodyBytes);
            http.Response.Filter = capture;

            InstallRequestFilter(http);

            http.Items[ExchangeKey] = exchange;
            http.Items[CaptureKey] = capture;
            http.Items[StopwatchKey] = Stopwatch.StartNew();
        }
        catch (Exception ex)
        {
            // Never fail the legacy app's request because of the recorder.
            Trace.TraceError("Quelvo recorder: request not recorded: {0}", ex);
            http.Items.Remove(ExchangeKey);
        }
    }

    private static void OnEndRequest(object sender, EventArgs e)
    {
        var http = ((HttpApplication)sender).Context;
        if (http.Items[ExchangeKey] is not RecordedExchange exchange)
        {
            return;
        }

        try
        {
            exchange.Response.StatusCode = http.Response.StatusCode;
            foreach (var key in http.Response.Headers.AllKeys)
            {
                exchange.Response.Headers[key] = http.Response.Headers[key];
            }

            if (http.Items[StopwatchKey] is Stopwatch stopwatch)
            {
                exchange.DurationMs = stopwatch.Elapsed.TotalMilliseconds;
            }

            Apply(exchange.Request, CaptureRequestBody(http.Request, http.Items[RequestCaptureKey] as CapturingReadStream));
            SetKeys(exchange, http);

            // The response filter can still receive the final flush after EndRequest, so the response body is read
            // when the request has completed. Checked under IIS Express by quelvo-corpus CI (issue #40).
            var capture = http.Items[CaptureKey] as CapturingStream;
            var contentType = http.Response.ContentType;
            var contentEncoding = http.Response.Headers["Content-Encoding"];
            http.AddOnRequestCompleted(_ => Complete(exchange, capture, contentType, contentEncoding));
        }
        catch (Exception ex)
        {
            // Never fail the legacy app's request because of the recorder.
            Trace.TraceError("Quelvo recorder: exchange {0} not recorded: {1}", exchange.Id, ex);
        }
    }

    private static void Complete(RecordedExchange exchange, CapturingStream? capture, string? contentType, string? contentEncoding)
    {
        try
        {
            if (capture != null)
            {
                Apply(exchange.Response, BodyCapture.FromResponse(contentType, contentEncoding, capture.GetCapturedBytes(), capture.TotalBytes));
            }

            // The off file also stops exchanges already in flight when it appeared.
            if (Gate?.IsOff() != false)
            {
                return;
            }

            var scrubber = Scrubber;
            if (scrubber == null)
            {
                // Configuration has not produced a scrubber: never write an unscrubbed exchange.
                Trace.TraceError("Quelvo recorder: exchange {0} not written: no scrubber", exchange.Id);
                return;
            }

            scrubber.Scrub(exchange);
            Sink.Write(exchange);
        }
        catch (Exception ex)
        {
            // Never fail or crash the legacy app because of the recorder.
            Trace.TraceError("Quelvo recorder: exchange {0} not written: {1}", exchange.Id, ex);
        }
    }

    /// <summary>
    /// Puts a <see cref="CapturingReadStream"/> in front of the request body, for bodies the recorder keeps (form posts
    /// and JSON, ADR 0023). ASP.NET reads the body through it once, when the app first needs the body, so the copy
    /// survives the app disposing <c>Request.InputStream</c> (ADR 0022).
    /// </summary>
    private static void InstallRequestFilter(HttpContext http)
    {
        if (!BodyCapture.IsScrubbableRequest(http.Request.ContentType))
        {
            return;
        }

        try
        {
            // The getter creates the source stream that the setter requires, so read it first.
            var source = http.Request.Filter;
            var capture = new CapturingReadStream(source, MaxBodyBytes);
            http.Request.Filter = capture;
            http.Items[RequestCaptureKey] = capture;
        }
        catch (Exception ex) when (ex is HttpException || ex is InvalidOperationException)
        {
            // For example, another module already read the body. The body is then re-read at EndRequest.
            Trace.TraceWarning("Quelvo recorder: request filter not installed: {0}", ex);
        }
    }

    private static CapturedBody CaptureRequestBody(HttpRequest request, CapturingReadStream? filter)
    {
        // The app read the body, so it went through the filter.
        if (filter != null && (filter.ReachedEnd || filter.TotalBytes > 0))
        {
            return BodyCapture.FromRequest(request.ContentType, filter.GetCapturedBytes(), filter.TotalBytes);
        }

        var length = request.ContentLength;
        if (length <= 0)
        {
            // IIS gives a chunked upload a length only when it has read the whole body ahead of the app. A large one
            // the app never read has none, so it is read to the end here (issue #40, ADR 0022).
            return IsChunked(request) ? CaptureUnreadChunkedBody(request) : new CapturedBody();
        }

        // Decide before touching InputStream: bodies the recorder does not keep are never read.
        var decided = BodyCapture.FromRequest(request.ContentType, Array.Empty<byte>(), length);
        if (decided.BodyOmitted != null)
        {
            return decided;
        }

        try
        {
            var stream = request.InputStream;
            var position = stream.Position;
            stream.Position = 0;
            var buffer = new byte[Math.Min(length, MaxBodyBytes)];
            var read = 0;
            int n;
            while (read < buffer.Length && (n = stream.Read(buffer, read, buffer.Length - read)) > 0)
            {
                read += n;
            }

            stream.Position = position;
            if (read == 0)
            {
                // A stream the app disposed reads as empty.
                return BodyCapture.Omitted(length, BodyCapture.OmittedUnreadable);
            }

            if (read < buffer.Length)
            {
                Array.Resize(ref buffer, read);
            }

            return BodyCapture.FromRequest(request.ContentType, buffer, length);
        }
        catch (Exception ex) when (ex is HttpException || ex is InvalidOperationException || ex is NotSupportedException)
        {
            // For example, the app already read the body with GetBufferlessInputStream.
            return BodyCapture.Omitted(length, BodyCapture.OmittedUnreadable);
        }
    }

    private static bool IsChunked(HttpRequest request) =>
        (request.Headers["Transfer-Encoding"] ?? string.Empty).IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0;

    private static CapturedBody CaptureUnreadChunkedBody(HttpRequest request)
    {
        // Same decision as for a body with a length: bodies the recorder does not keep are never read. The length is
        // not known without reading, so an omitted body is recorded with 0 bytes.
        var reason = BodyCapture.FromRequest(request.ContentType, Array.Empty<byte>(), 1).BodyOmitted;
        if (reason != null)
        {
            return BodyCapture.Omitted(0, reason);
        }

        try
        {
            var stream = request.InputStream;
            var kept = new MemoryStream();
            var buffer = new byte[81920];
            long total = 0;
            int n;
            while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                var room = MaxBodyBytes - (int)kept.Length;
                if (room > 0)
                {
                    kept.Write(buffer, 0, Math.Min(room, n));
                }

                total += n;
            }

            return BodyCapture.FromRequest(request.ContentType, kept.ToArray(), total);
        }
        catch (Exception ex) when (ex is HttpException || ex is InvalidOperationException || ex is NotSupportedException)
        {
            return BodyCapture.Omitted(0, BodyCapture.OmittedUnreadable);
        }
    }

    /// <summary>
    /// Keyed hashes of the session id and the user name, read from the live request, never from the recorded Cookie
    /// header (ADR 0023). The session id comes from the session cookie, or from the response for a new session.
    /// </summary>
    private static void SetKeys(RecordedExchange exchange, HttpContext http)
    {
        var policy = Policy;
        if (policy == null)
        {
            return;
        }

        var sessionId = SessionId(http);
        if (!string.IsNullOrEmpty(sessionId))
        {
            exchange.SessionKey = policy.Hash(sessionId!);
        }

        var identity = http.User?.Identity;
        if (identity != null && identity.IsAuthenticated && !string.IsNullOrEmpty(identity.Name))
        {
            exchange.UserKey = policy.Hash(identity.Name);
        }
    }

    private static string? SessionId(HttpContext http)
    {
        var cookieName = SessionCookieName();
        var fromRequest = http.Request.Cookies.Get(cookieName)?.Value;
        if (!string.IsNullOrEmpty(fromRequest))
        {
            return fromRequest;
        }

        // On the response collection, Get and the indexer create a missing cookie, which would change the response.
        foreach (var key in http.Response.Cookies.AllKeys)
        {
            if (string.Equals(key, cookieName, StringComparison.OrdinalIgnoreCase))
            {
                return http.Response.Cookies[key]?.Value;
            }
        }

        return null;
    }

    private static string? sessionCookieName;

    private static string SessionCookieName()
    {
        if (sessionCookieName == null)
        {
            var name = "ASP.NET_SessionId";
            try
            {
                if (WebConfigurationManager.GetSection("system.web/sessionState") is SessionStateSection section
                    && !string.IsNullOrEmpty(section.CookieName))
                {
                    name = section.CookieName;
                }
            }
            catch (Exception ex) when (ex is System.Configuration.ConfigurationException || ex is InvalidOperationException)
            {
                Trace.TraceWarning("Quelvo recorder: sessionState cookie name not read, using {0}: {1}", name, ex);
            }

            sessionCookieName = name;
        }

        return sessionCookieName;
    }

    private static void Apply(RecordedRequest request, CapturedBody body)
    {
        request.Body = body.Body;
        request.BodyBytes = body.BodyBytes;
        request.BodyTruncated = body.BodyTruncated;
        request.BodyOmitted = body.BodyOmitted;
    }

    private static void Apply(RecordedResponse response, CapturedBody body)
    {
        response.Body = body.Body;
        response.BodyBytes = body.BodyBytes;
        response.BodyTruncated = body.BodyTruncated;
        response.BodyOmitted = body.BodyOmitted;
    }
}
