// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay.Tests (net10.0),
// so it must not use System.Web and must build for both.
using System.Text;
using System.Text.RegularExpressions;
using Quelvo.Recording;

namespace Quelvo.Recorder.Web;

/// <summary>Removes secrets and PII from an exchange BEFORE it is written anywhere.</summary>
public interface IScrubber
{
    void Scrub(RecordedExchange exchange);
}

/// <summary>
/// Applies a <see cref="ScrubPolicy"/> (ADR 0023). Request inputs (header values, query parameters, form fields, JSON
/// properties) are kept only when allow-listed; secret-looking names are always redacted, in requests and in JSON
/// responses; PII patterns run over everything kept. A body that cannot be scrubbed is not recorded. Scrubbing an
/// exchange twice gives the same result as scrubbing it once.
/// </summary>
public sealed class PolicyScrubber : IScrubber
{
    public const string Redacted = "[REDACTED]";

    /// <summary><see cref="Redacted"/> as it is written into a query string or form body.</summary>
    public const string RedactedEncoded = "%5BREDACTED%5D";

    public const string OmittedTruncated = "cut off by the size cap; cannot be scrubbed";
    public const string OmittedNotJson = "not valid JSON; cannot be scrubbed";
    public const string OmittedPatternTimeout = "a PII pattern timed out; cannot be scrubbed";
    public const string OmittedResponseBodiesOff = "response bodies are off (" + ScrubPolicy.ResponseBodiesSetting + ")";

    public PolicyScrubber(ScrubPolicy policy)
    {
        Policy = policy ?? throw new ArgumentNullException(nameof(policy));
    }

    public ScrubPolicy Policy { get; }

    public void Scrub(RecordedExchange exchange)
    {
        var request = exchange.Request;
        var response = exchange.Response;
        var requestNames = new Names(request.Redacted);
        var responseNames = new Names(response.Redacted);

        // Read before the headers are scrubbed. Content-Type is kept anyway, but the body rules must not depend on it.
        request.Headers.TryGetValue("Content-Type", out var requestType);
        response.Headers.TryGetValue("Content-Type", out var responseType);

        ScrubHeaders(request.Headers, Policy.KeepsRequestHeader, requestNames);
        ScrubHeaders(response.Headers, Policy.KeepsResponseHeader, responseNames);
        request.PathAndQuery = ScrubPathAndQuery(request.PathAndQuery, requestNames);
        ScrubRequestBody(request, requestType, requestNames);
        ScrubResponseBody(response, responseType, responseNames);
    }

    private void ScrubHeaders(Dictionary<string, string> headers, Func<string, bool> keeps, Names names)
    {
        foreach (var name in new List<string>(headers.Keys))
        {
            string? kept = null;
            if (keeps(name))
            {
                kept = TryPatterns(headers[name] ?? string.Empty, names);
            }

            if (kept == null)
            {
                headers[name] = Redacted;
                names.Add("header:" + name);
            }
            else
            {
                headers[name] = kept;
            }
        }
    }

    private string ScrubPathAndQuery(string pathAndQuery, Names names)
    {
        var mark = pathAndQuery.IndexOf('?');
        var path = mark < 0 ? pathAndQuery : pathAndQuery.Substring(0, mark);
        var scrubbedPath = TryPatterns(path, names) ?? Redacted;
        if (mark < 0)
        {
            return scrubbedPath;
        }

        return scrubbedPath + "?" + ScrubFormEncoded(pathAndQuery.Substring(mark + 1), "query", names);
    }

    private void ScrubRequestBody(RecordedRequest request, string? contentType, Names names)
    {
        if (request.Body == null)
        {
            return;
        }

        if (request.BodyTruncated)
        {
            Omit(request, OmittedTruncated);
        }
        else if (BodyCapture.IsForm(contentType))
        {
            request.Body = ScrubFormEncoded(request.Body, "form", names);
        }
        else if (BodyCapture.IsJson(contentType))
        {
            var body = ScrubJson(request.Body, name => name == null || !Policy.KeepsField(name), names, out var reason);
            if (body == null)
            {
                Omit(request, reason!);
            }
            else
            {
                request.Body = body;
            }
        }
        else
        {
            Omit(request, BodyCapture.OmittedNoScrubber);
        }
    }

    private void ScrubResponseBody(RecordedResponse response, string? contentType, Names names)
    {
        if (response.Body == null)
        {
            return;
        }

        if (!Policy.KeepResponseBodies)
        {
            Omit(response, OmittedResponseBodiesOff);
            return;
        }

        if (BodyCapture.IsJson(contentType))
        {
            if (response.BodyTruncated)
            {
                Omit(response, OmittedTruncated);
                return;
            }

            var body = ScrubJson(response.Body, name => name != null && ScrubPolicy.IsSecretName(name), names, out var reason);
            if (body == null)
            {
                Omit(response, reason!);
            }
            else
            {
                response.Body = body;
            }

            return;
        }

        var scrubbed = TryPatterns(response.Body, names);
        if (scrubbed == null)
        {
            Omit(response, OmittedPatternTimeout);
        }
        else
        {
            response.Body = scrubbed;
        }
    }

    private string? ScrubJson(string json, Func<string?, bool> redact, Names names, out string? reason)
    {
        try
        {
            reason = null;
            return JsonScrubber.Scrub(json, redact, text => Patterns(text, names), names.Add);
        }
        catch (FormatException)
        {
            reason = OmittedNotJson;
            return null;
        }
        catch (RegexMatchTimeoutException)
        {
            reason = OmittedPatternTimeout;
            return null;
        }
    }

    /// <summary>
    /// Scrubs <c>name=value&amp;...</c> text (a query string or a form body) in place: kept pairs are copied as they
    /// were unless a pattern matches, redacted values become <see cref="RedactedEncoded"/>. Names are kept.
    /// </summary>
    private string ScrubFormEncoded(string encoded, string kind, Names names)
    {
        var output = new StringBuilder(encoded.Length);
        var pairs = encoded.Split('&');
        for (var p = 0; p < pairs.Length; p++)
        {
            if (p > 0)
            {
                output.Append('&');
            }

            var pair = pairs[p];
            var equals = pair.IndexOf('=');
            var rawName = equals < 0 ? pair : pair.Substring(0, equals);
            var name = FormDecode(rawName);
            var scrubbedName = TryPatterns(name, names);
            output.Append(scrubbedName == null ? RedactedEncoded : scrubbedName == name ? rawName : Uri.EscapeDataString(scrubbedName));
            if (equals < 0)
            {
                continue;
            }

            output.Append('=');
            var rawValue = pair.Substring(equals + 1);
            if (rawValue.Length == 0)
            {
                continue;
            }

            string? kept = null;
            if (Policy.KeepsField(name))
            {
                var value = FormDecode(rawValue);
                var scrubbed = TryPatterns(value, names);
                kept = scrubbed == null ? null : scrubbed == value ? rawValue : Uri.EscapeDataString(scrubbed);
            }

            if (kept == null)
            {
                output.Append(RedactedEncoded);
                names.Add(kind + ":" + name);
            }
            else
            {
                output.Append(kept);
            }
        }

        return output.ToString();
    }

    private static string FormDecode(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text.Replace('+', ' '));
        }
        catch (UriFormatException)
        {
            return text;
        }
    }

    /// <summary>The text with every PII pattern applied, or null when a pattern timed out.</summary>
    private string? TryPatterns(string text, Names names)
    {
        try
        {
            return Patterns(text, names);
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private string Patterns(string text, Names names)
    {
        foreach (var pattern in Policy.Patterns)
        {
            text = pattern.Replace(text, out var matched);
            if (matched)
            {
                names.Add("pii:" + pattern.Name);
            }
        }

        return text;
    }

    private static void Omit(RecordedRequest request, string reason)
    {
        request.Body = null;
        request.BodyTruncated = false;
        request.BodyOmitted = reason;
    }

    private static void Omit(RecordedResponse response, string reason)
    {
        response.Body = null;
        response.BodyTruncated = false;
        response.BodyOmitted = reason;
    }

    /// <summary>A redacted-names list without repeats, in first-seen order.</summary>
    private sealed class Names
    {
        private readonly List<string> list;
        private readonly HashSet<string> seen;

        public Names(List<string> list)
        {
            this.list = list;
            seen = new HashSet<string>(list, StringComparer.Ordinal);
        }

        public void Add(string name)
        {
            if (seen.Add(name))
            {
                list.Add(name);
            }
        }
    }
}
