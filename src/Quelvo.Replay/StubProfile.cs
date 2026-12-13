using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace Quelvo.Replay;

/// <summary>
/// The stubs file given to <c>quelvo replay --stubs</c> (ADR 0053): what the HTTP stub answers, and where the HTTP and
/// SMTP stubs listen. It is kept with the app's replay script, like the accept and sign-in files. Both apps are
/// configured to call the same stub addresses: replay runs the legacy pass, then the migrated pass, so one stub serves
/// both in turn.
/// </summary>
public sealed record StubProfile(HttpStubSettings? Http, SmtpStubSettings? Smtp)
{
    public static StubProfile Load(string path)
    {
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"The stubs file {path} could not be read: {ex.Message}", ex);
        }

        return Parse(json, path, Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
    }

    /// <param name="baseDirectory">Where a route's <c>bodyFile</c> is looked for.</param>
    public static StubProfile Parse(string json, string source = "stubs file", string baseDirectory = ".")
    {
        StubFile? file;
        try
        {
            file = JsonSerializer.Deserialize<StubFile>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The {source} is not valid JSON: {ex.Message}", ex);
        }

        if (file is null || (file.Http is null && file.Smtp is null))
        {
            throw new InvalidDataException($"The {source} names no stub: give \"http\", \"smtp\" or both.");
        }

        return new StubProfile(
            file.Http is null ? null : HttpSettings(file.Http, source, baseDirectory),
            file.Smtp is null ? null : SmtpSettings(file.Smtp, source));
    }

    private static HttpStubSettings HttpSettings(HttpSection section, string source, string baseDirectory)
    {
        if (!Uri.TryCreate(section.Listen, UriKind.Absolute, out var listen) || listen.Scheme != Uri.UriSchemeHttp)
        {
            throw new InvalidDataException(
                $"In the {source}, http.listen must be an http URL such as http://localhost:9101 (got {section.Listen ?? "nothing"}).");
        }

        var routes = new List<StubRoute>();
        var raw = section.Routes ?? [];
        for (var i = 0; i < raw.Count; i++)
        {
            var route = raw[i];
            var where = $"In the {source}, http route {i + 1}";
            if (string.IsNullOrWhiteSpace(route.Path) || !route.Path.StartsWith('/'))
            {
                throw new InvalidDataException($"{where} needs a path starting with /, such as /roles/*.");
            }

            if (route.Body is not null && route.BodyFile is not null)
            {
                throw new InvalidDataException($"{where} ({route.Path}) has both body and bodyFile: give one.");
            }

            var body = route.Body;
            if (route.BodyFile is not null)
            {
                var file = Path.Combine(baseDirectory, route.BodyFile);
                try
                {
                    body = File.ReadAllText(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidDataException($"{where} ({route.Path}): bodyFile {file} could not be read: {ex.Message}", ex);
                }
            }

            var method = string.IsNullOrWhiteSpace(route.Method) || route.Method == "*" ? null : route.Method.ToUpperInvariant();
            var status = route.Status ?? 200;
            if (status is < 100 or > 599)
            {
                throw new InvalidDataException($"{where} ({route.Path}) has status {status}: give 100 to 599.");
            }

            routes.Add(new StubRoute(
                method,
                route.Path,
                status,
                route.ContentType,
                body ?? "",
                route.Headers ?? new Dictionary<string, string>(),
                route.Compare,
                string.IsNullOrWhiteSpace(route.SoapAction) ? null : route.SoapAction.Trim().Trim('"')));
        }

        return new HttpStubSettings(listen, routes);
    }

    private static SmtpStubSettings SmtpSettings(SmtpSection section, string source)
    {
        var listen = section.Listen ?? "";
        var colon = listen.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(listen.AsSpan(colon + 1), out var port) || port is < 0 or > 65535)
        {
            throw new InvalidDataException(
                $"In the {source}, smtp.listen must be host:port, such as localhost:2525 (got {(listen.Length == 0 ? "nothing" : listen)}).");
        }

        return new SmtpStubSettings(listen[..colon], port);
    }

    private sealed class StubFile
    {
        public HttpSection? Http { get; set; }

        public SmtpSection? Smtp { get; set; }
    }

    private sealed class HttpSection
    {
        public string? Listen { get; set; }

        public List<RouteSection>? Routes { get; set; }
    }

    private sealed class RouteSection
    {
        public string? Method { get; set; }

        public string? Path { get; set; }

        public int? Status { get; set; }

        public string? ContentType { get; set; }

        public string? Body { get; set; }

        public string? BodyFile { get; set; }

        public Dictionary<string, string>? Headers { get; set; }

        public bool? Compare { get; set; }

        public string? SoapAction { get; set; }
    }

    private sealed class SmtpSection
    {
        public string? Listen { get; set; }
    }
}

/// <param name="Listen">Where the HTTP stub listens. Port 0 picks a free port.</param>
/// <param name="Routes">Tried in order; the first that matches answers.</param>
public sealed record HttpStubSettings(Uri Listen, IReadOnlyList<StubRoute> Routes);

/// <param name="Host"><c>localhost</c>, an IP address, or <c>*</c> / <c>0.0.0.0</c> for every interface.</param>
/// <param name="Port">Port 0 picks a free port.</param>
public sealed record SmtpStubSettings(string Host, int Port);

/// <summary>One canned answer of the HTTP stub (ADR 0053).</summary>
/// <param name="method">Upper case, or null for any method.</param>
/// <param name="path">The request path, without the query. <c>*</c> matches any run of characters. Case is ignored.</param>
/// <param name="compare">
/// Whether calls it answers are compared between the two targets. Defaults to false for GET, HEAD and OPTIONS (reads an
/// app may cache, so their number differs harmlessly) and true for everything else.
/// </param>
/// <param name="soapAction">
/// The SOAP action the call must name, or null for any (ADR 0175). A WCF or ASMX client posts every operation of a
/// service to the same address and names the operation in the <c>SOAPAction</c> header (SOAP 1.1) or in the
/// <c>action</c> parameter of its <c>Content-Type</c> (SOAP 1.2). Compared exactly, without the quotes.
/// </param>
public sealed class StubRoute(
    string? method,
    string path,
    int status,
    string? contentType,
    string body,
    IReadOnlyDictionary<string, string> headers,
    bool? compare,
    string? soapAction = null)
{
    private readonly Regex pattern = new(
        "^" + Regex.Escape(path).Replace(@"\*", ".*", StringComparison.Ordinal) + "$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline,
        TimeSpan.FromSeconds(1));

    public string? Method => method;

    public string Path => path;

    public int Status => status;

    public string? ContentType => contentType;

    public string Body => body;

    public IReadOnlyDictionary<string, string> Headers => headers;

    /// <summary>Whether to compare calls it answers; null decides by each call's method (<see cref="Compares"/>).</summary>
    public bool? Compare => compare;

    /// <summary>Whether a call with this method that the route answered is compared between the two targets.</summary>
    public bool Compares(string requestMethod) =>
        compare ?? !(HttpMethods.IsGet(requestMethod) || HttpMethods.IsHead(requestMethod) || HttpMethods.IsOptions(requestMethod));

    /// <summary>The SOAP action a call must name to match, or null for any.</summary>
    public string? SoapAction => soapAction;

    public bool Matches(string requestMethod, string requestPath, string? requestSoapAction = null) =>
        (Method is null || string.Equals(Method, requestMethod, StringComparison.OrdinalIgnoreCase))
        && pattern.IsMatch(requestPath)
        && (SoapAction is null || string.Equals(SoapAction, requestSoapAction, StringComparison.Ordinal));

    /// <summary>
    /// The SOAP action a request names: its <c>SOAPAction</c> header (SOAP 1.1), else the <c>action</c> parameter of its
    /// <c>Content-Type</c> (SOAP 1.2), without quotes. Null when it names none or an empty one.
    /// </summary>
    public static string? RequestSoapAction(string? soapActionHeader, string? contentType)
    {
        var action = soapActionHeader?.Trim().Trim('"');
        if (string.IsNullOrEmpty(action) && contentType is not null
            && Microsoft.Net.Http.Headers.MediaTypeHeaderValue.TryParse(contentType, out var media))
        {
            action = media.Parameters.FirstOrDefault(p => p.Name.Equals("action", StringComparison.OrdinalIgnoreCase))
                ?.Value.ToString().Trim('"');
        }

        return string.IsNullOrEmpty(action) ? null : action;
    }
}
