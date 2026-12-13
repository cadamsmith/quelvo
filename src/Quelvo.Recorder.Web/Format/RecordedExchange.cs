// Recording file format. This file is compiled into BOTH Quelvo.Recorder.Web (net48)
// and Quelvo.Replay (net10.0, linked), so keep it to plain classes that build on C# for net48:
// no records, no init-only setters, no System.Text.Json attributes.
#nullable enable

using System;
using System.Collections.Generic;

namespace Quelvo.Recording;

/// <summary>The format version written into every recording file.</summary>
public static class RecordingFormat
{
    public const int Version = 2;
}

public sealed class RecordedRequest
{
    public string Method { get; set; } = "GET";

    public string PathAndQuery { get; set; } = "/";

    public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The body as text, or null when there was none or it was not captured (see <see cref="BodyOmitted"/>).</summary>
    public string? Body { get; set; }

    /// <summary>How many body bytes the request or response really had, captured or not.</summary>
    public long BodyBytes { get; set; }

    /// <summary>True when <see cref="Body"/> holds only the first part of the body (the recorder's size cap).</summary>
    public bool BodyTruncated { get; set; }

    /// <summary>Why a body that existed was not captured, for example a binary content type. Null when it was captured.</summary>
    public string? BodyOmitted { get; set; }

    /// <summary>
    /// What the scrubber redacted, as names and never values: <c>header:X-Api-Key</c>, <c>query:token</c>,
    /// <c>form:Password</c>, <c>json:$.customer.email</c>, <c>pii:email</c> (ADR 0023).
    /// </summary>
    public List<string> Redacted { get; set; } = new List<string>();
}

public sealed class RecordedResponse
{
    public int StatusCode { get; set; }

    public Dictionary<string, string> Headers { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The body as text, or null when there was none or it was not captured (see <see cref="BodyOmitted"/>).</summary>
    public string? Body { get; set; }

    /// <summary>How many body bytes the request or response really had, captured or not.</summary>
    public long BodyBytes { get; set; }

    /// <summary>True when <see cref="Body"/> holds only the first part of the body (the recorder's size cap).</summary>
    public bool BodyTruncated { get; set; }

    /// <summary>Why a body that existed was not captured, for example a binary content type. Null when it was captured.</summary>
    public string? BodyOmitted { get; set; }

    /// <summary>
    /// What the scrubber redacted, as names and never values: <c>header:X-Api-Key</c>, <c>query:token</c>,
    /// <c>form:Password</c>, <c>json:$.customer.email</c>, <c>pii:email</c> (ADR 0023).
    /// </summary>
    public List<string> Redacted { get; set; } = new List<string>();
}

/// <summary>One captured request/response pair, already scrubbed of secrets and PII.</summary>
public sealed class RecordedExchange
{
    public int FormatVersion { get; set; } = RecordingFormat.Version;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset StartedAt { get; set; }

    public double DurationMs { get; set; }

    /// <summary>Opaque key linking requests from the same session, for replay continuity. Never the raw session id.</summary>
    public string? SessionKey { get; set; }

    /// <summary>Opaque key for the authenticated user. Never the raw user name.</summary>
    public string? UserKey { get; set; }

    public RecordedRequest Request { get; set; } = new RecordedRequest();

    public RecordedResponse Response { get; set; } = new RecordedResponse();
}
