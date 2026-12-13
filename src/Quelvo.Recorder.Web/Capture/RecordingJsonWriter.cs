// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay.Tests (net10.0),
// so it must not use System.Web and must build for both.
using System.Globalization;
using System.Text;
using Quelvo.Recording;

namespace Quelvo.Recorder.Web;

/// <summary>
/// Writes one exchange as a JSON document with camelCase property names. Hand-written so the recorder adds no
/// serializer dependency to the legacy app (ADR 0019). Replay reads the files with System.Text.Json.
/// Every number and date is written with the invariant culture and a round-trip format ("o" for dates, "G17" for
/// doubles, because "R" does not always round-trip on .NET Framework x64), so values read back equal on net48 and .NET.
/// </summary>
public static class RecordingJsonWriter
{
    public static string Write(RecordedExchange exchange)
    {
        if (exchange == null)
        {
            throw new ArgumentNullException(nameof(exchange));
        }

        var json = new StringBuilder();
        json.Append('{');
        Property(json, "formatVersion", exchange.FormatVersion.ToString(CultureInfo.InvariantCulture), first: true);
        Property(json, "id", Quote(exchange.Id));
        Property(json, "startedAt", Quote(exchange.StartedAt.ToString("o", CultureInfo.InvariantCulture)));
        Property(json, "durationMs", exchange.DurationMs.ToString("G17", CultureInfo.InvariantCulture));
        Property(json, "sessionKey", Quote(exchange.SessionKey));
        Property(json, "userKey", Quote(exchange.UserKey));

        json.Append(",\"request\":{");
        Property(json, "method", Quote(exchange.Request.Method), first: true);
        Property(json, "pathAndQuery", Quote(exchange.Request.PathAndQuery));
        Headers(json, exchange.Request.Headers);
        Body(json, exchange.Request.Body, exchange.Request.BodyBytes, exchange.Request.BodyTruncated, exchange.Request.BodyOmitted);
        Names(json, "redacted", exchange.Request.Redacted);
        json.Append('}');

        json.Append(",\"response\":{");
        Property(json, "statusCode", exchange.Response.StatusCode.ToString(CultureInfo.InvariantCulture), first: true);
        Headers(json, exchange.Response.Headers);
        Body(json, exchange.Response.Body, exchange.Response.BodyBytes, exchange.Response.BodyTruncated, exchange.Response.BodyOmitted);
        Names(json, "redacted", exchange.Response.Redacted);
        json.Append('}');

        json.Append('}');
        return json.ToString();
    }

    private static void Headers(StringBuilder json, Dictionary<string, string> headers)
    {
        json.Append(",\"headers\":{");
        var first = true;
        foreach (var header in headers)
        {
            Property(json, header.Key, Quote(header.Value), first);
            first = false;
        }

        json.Append('}');
    }

    private static void Names(StringBuilder json, string name, List<string>? values)
    {
        json.Append(',').Append(Quote(name)).Append(":[");
        if (values != null)
        {
            for (var i = 0; i < values.Count; i++)
            {
                if (i > 0)
                {
                    json.Append(',');
                }

                json.Append(Quote(values[i]));
            }
        }

        json.Append(']');
    }

    private static void Body(StringBuilder json, string? body, long bytes, bool truncated, string? omitted)
    {
        Property(json, "body", Quote(body));
        Property(json, "bodyBytes", bytes.ToString(CultureInfo.InvariantCulture));
        Property(json, "bodyTruncated", truncated ? "true" : "false");
        Property(json, "bodyOmitted", Quote(omitted));
    }

    private static void Property(StringBuilder json, string name, string rawValue, bool first = false)
    {
        if (!first)
        {
            json.Append(',');
        }

        json.Append(Quote(name)).Append(':').Append(rawValue);
    }

    private static string Quote(string? value)
    {
        if (value == null)
        {
            return "null";
        }

        var quoted = new StringBuilder(value.Length + 2);
        quoted.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"': quoted.Append("\\\""); break;
                case '\\': quoted.Append("\\\\"); break;
                case '\n': quoted.Append("\\n"); break;
                case '\r': quoted.Append("\\r"); break;
                case '\t': quoted.Append("\\t"); break;
                default:
                    if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    {
                        quoted.Append(c).Append(value[++i]);
                    }
                    else if (char.IsSurrogate(c))
                    {
                        // A lone surrogate is not valid UTF-16; keep the file readable instead.
                        quoted.Append('\uFFFD');
                    }
                    else if (c < ' ' || c == '\u2028' || c == '\u2029')
                    {
                        quoted.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        quoted.Append(c);
                    }

                    break;
            }
        }

        quoted.Append('"');
        return quoted.ToString();
    }
}
