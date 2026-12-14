using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Quelvo.Recorder.Web;

namespace Quelvo.Replay;

/// <summary>
/// Stands in for the services an app calls over HTTP while it handles a request (ADR 0053): a roles service, a layout
/// service, an error log, a central sign-on server's ticket check. It answers from the stub file's routes and logs each
/// call. A call no route matches gets a 404 and is logged as unmatched, which makes the replay result not clean: both
/// apps getting the same made-up failure would otherwise compare as equal.
/// <para>
/// Query, form and JSON values whose names look secret (the recorder's rule, <see cref="ScrubPolicy.IsSecretName"/>)
/// are redacted before a call is logged: outbound calls are where an app's own credentials travel.
/// </para>
/// </summary>
public sealed class HttpStubServer(HttpStubSettings settings) : ISideEffectStub
{
    /// <summary>The most of a request body that is read and compared.</summary>
    public const int MaxBodyBytes = 1024 * 1024;

    private WebApplication? app;

    public string Name => "http";

    public string Address { get; private set; } = settings.Listen.ToString();

    public async Task StartAsync(SideEffectLog log, CancellationToken cancellationToken = default)
    {
        // The content root is the CLI's own folder, not the current one: run from inside an app's folder, its
        // appsettings.json (and any Kestrel endpoints in it) must not change where the stub listens.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        // Nor may environment variables such as ASPNETCORE_URLS: only the stubs file decides.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(Listen(settings.Listen));
        app = builder.Build();
        app.Run(context => HandleAsync(context, log));
        await app.StartAsync(cancellationToken).ConfigureAwait(false);

        var addresses = app.Services.GetService(typeof(IServer)) is IServer server
            ? server.Features.Get<IServerAddressesFeature>()?.Addresses
            : null;
        if (addresses?.FirstOrDefault() is { } bound)
        {
            // The address it bound, 127.0.0.1 for a port it picked: "localhost" would send clients to ::1 first, where
            // another process may hold the same port number.
            Address = bound;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (app is not null)
        {
            await app.StopAsync(cancellationToken).ConfigureAwait(false);
            await app.DisposeAsync().ConfigureAwait(false);
            app = null;
        }
    }

    // Kestrel does not bind "localhost:0"; a free port on the loopback address does the same.
    private static string Listen(Uri listen) =>
        listen.IsLoopback && listen.Port == 0 ? "http://127.0.0.1:0" : listen.GetLeftPart(UriPartial.Authority);

    private async Task HandleAsync(HttpContext context, SideEffectLog log)
    {
        var request = context.Request;
        var path = (request.PathBase + request.Path).Value;
        if (string.IsNullOrEmpty(path))
        {
            path = "/";
        }

        var body = await ReadBodyAsync(request).ConfigureAwait(false);
        var soapAction = StubRoute.RequestSoapAction(request.Headers["SOAPAction"], request.ContentType);
        var route = settings.Routes.FirstOrDefault(r => r.Matches(request.Method, path, soapAction));
        // The SOAP action names the operation: two calls to one WCF address are different calls (ADR 0175).
        var description = $"{request.Method} {path}{NormalizeQuery(request.QueryString.Value)}"
                          + (soapAction is null ? "" : $" (SOAPAction {soapAction})");
        var content = NormalizeBody(request.ContentType, body);

        if (route is null)
        {
            log.Add(Name, description, content, compared: true, unmatched: true);
            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            context.Response.ContentType = "text/plain; charset=utf-8";
            await context.Response.WriteAsync(
                $"No quelvo stub route for {request.Method} {path}{(soapAction is null ? "" : $" with SOAPAction {soapAction}")}.",
                context.RequestAborted).ConfigureAwait(false);
            return;
        }

        log.Add(Name, description, content, route.Compares(request.Method), unmatched: false);
        context.Response.StatusCode = route.Status;
        foreach (var (name, value) in route.Headers)
        {
            context.Response.Headers[name] = value;
        }

        if (route.ContentType is not null)
        {
            context.Response.ContentType = route.ContentType;
        }

        if (route.Body.Length > 0 && !HttpMethods.IsHead(request.Method))
        {
            await context.Response.WriteAsync(route.Body, context.RequestAborted).ConfigureAwait(false);
        }
    }

    private static async Task<byte[]> ReadBodyAsync(HttpRequest request)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, request.HttpContext.RequestAborted).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length < MaxBodyBytes)
            {
                buffer.Write(chunk, 0, (int)Math.Min(read, MaxBodyBytes - buffer.Length));
            }
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// The query with each name and value decoded, so <c>%2F</c>, <c>%2f</c> and <c>/</c> compare equal: .NET Framework's
    /// <c>WebClient</c> and .NET's <c>HttpClient</c> encode differently.
    /// </summary>
    internal static string NormalizeQuery(string? query)
    {
        if (string.IsNullOrEmpty(query) || query == "?")
        {
            return "";
        }

        return "?" + string.Join('&', DecodePairs(query.TrimStart('?')).Select(p => p.Value is null ? p.Name : $"{p.Name}={Scrub(p.Name, p.Value)}"));
    }

    /// <summary>
    /// A request body as text to compare (ADR 0053). Form bodies become one decoded <c>name=value</c> per line, JSON is
    /// written compactly with object members sorted, other text is kept with line endings made <c>\n</c>, and anything
    /// else is described by its type and size.
    /// </summary>
    internal static string? NormalizeBody(string? contentType, byte[] body)
    {
        if (body.Length == 0)
        {
            return null;
        }

        var mediaType = contentType?.Split(';')[0].Trim().ToLowerInvariant();
        var text = Encoding.UTF8.GetString(body);
        if (mediaType == "application/x-www-form-urlencoded")
        {
            return string.Join('\n', DecodePairs(text).Select(p => $"{p.Name}={(p.Value is null ? null : Scrub(p.Name, p.Value))}"));
        }

        if (mediaType is "application/json" || (mediaType?.EndsWith("+json", StringComparison.Ordinal) ?? false)
            || (mediaType is null or "text/plain" && text.TrimStart() is ['{' or '[', ..]))
        {
            try
            {
                return Canonical(JsonNode.Parse(text))?.ToJsonString() ?? "null";
            }
            catch (JsonException)
            {
                // Not JSON after all: compare it as text.
            }
        }

        var textual = mediaType is null || mediaType.StartsWith("text/", StringComparison.Ordinal)
            || mediaType.EndsWith("xml", StringComparison.Ordinal) || mediaType.EndsWith("+xml", StringComparison.Ordinal);
        if (textual && !text.Contains('�', StringComparison.Ordinal))
        {
            return text.ReplaceLineEndings("\n");
        }

        return string.Create(CultureInfo.InvariantCulture, $"({body.Length} bytes of {mediaType ?? "unknown type"})");
    }

    private static IEnumerable<(string Name, string? Value)> DecodePairs(string encoded)
    {
        foreach (var pair in encoded.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            yield return equals < 0
                ? (Decode(pair), null)
                : (Decode(pair[..equals]), Decode(pair[(equals + 1)..]));
        }
    }

    private static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

    private static string Scrub(string name, string value) => ScrubPolicy.IsSecretName(name) ? HttpReplayRunner.RedactedValue : value;

    private static JsonNode? Canonical(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(
                p.Key, ScrubPolicy.IsSecretName(p.Key) ? JsonValue.Create(HttpReplayRunner.RedactedValue) : Canonical(p.Value)))),
        JsonArray array => new JsonArray([.. array.Select(Canonical)]),
        _ => node?.DeepClone(),
    };
}
