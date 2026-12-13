// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay.Tests (net10.0),
// so it must not use System.Web and must build for both.
using System.Text;

namespace Quelvo.Recorder.Web;

/// <summary>What the recorder keeps of one body.</summary>
public sealed class CapturedBody
{
    public string? Body { get; set; }

    public long BodyBytes { get; set; }

    public bool BodyTruncated { get; set; }

    public string? BodyOmitted { get; set; }
}

/// <summary>
/// Decides which bodies are kept and decodes them. Request bodies are kept only when the scrubber can go through them
/// field by field: form posts and JSON (ADR 0023). Response bodies are kept for every text content type.
/// </summary>
public static class BodyCapture
{
    public const string OmittedNoScrubber = "no field scrubber for this content type";

    public const string OmittedNotText = "content type is not text";

    public const string OmittedBinaryUnderText = "binary bytes under a text content type";

    public const string OmittedUnreadable = "body could not be read";

    public const string OmittedEncodedPrefix = "encoded by the app: ";

    public static CapturedBody FromRequest(string? contentType, byte[] bytes, long totalBytes)
    {
        if (totalBytes == 0)
        {
            return new CapturedBody();
        }

        if (!IsScrubbableRequest(contentType))
        {
            return Omitted(totalBytes, IsText(contentType) || IsMultipart(contentType) ? OmittedNoScrubber : OmittedNotText);
        }

        return Decode(contentType, bytes, totalBytes);
    }

    /// <summary>True for request bodies the scrubber can go through field by field: form posts and JSON.</summary>
    public static bool IsScrubbableRequest(string? contentType) => IsForm(contentType) || IsJson(contentType);

    public static bool IsForm(string? contentType) => MediaType(contentType) == "application/x-www-form-urlencoded";

    public static bool IsJson(string? contentType)
    {
        var mediaType = MediaType(contentType);
        return mediaType == "application/json" || mediaType.EndsWith("+json", StringComparison.Ordinal);
    }

    private static bool IsMultipart(string? contentType) => MediaType(contentType).StartsWith("multipart/", StringComparison.Ordinal);

    /// <summary>
    /// A response body. <paramref name="contentEncoding"/> is the response's Content-Encoding header: when the app
    /// compressed the body itself (for example a gzip action filter), the captured bytes are not text.
    /// </summary>
    public static CapturedBody FromResponse(string? contentType, string? contentEncoding, byte[] bytes, long totalBytes)
    {
        if (totalBytes == 0)
        {
            return new CapturedBody();
        }

        var encoding = contentEncoding?.Trim();
        if (!string.IsNullOrEmpty(encoding) && !encoding!.Equals("identity", StringComparison.OrdinalIgnoreCase))
        {
            return Omitted(totalBytes, OmittedEncodedPrefix + encoding);
        }

        return Decode(contentType, bytes, totalBytes);
    }

    public static CapturedBody Omitted(long totalBytes, string reason) =>
        new CapturedBody { BodyBytes = totalBytes, BodyOmitted = reason };

    /// <summary>True for content types whose bodies are text: text/*, JSON, XML and JavaScript.</summary>
    public static bool IsText(string? contentType)
    {
        var mediaType = MediaType(contentType);
        if (mediaType.Length == 0)
        {
            return false;
        }

        return mediaType.StartsWith("text/", StringComparison.Ordinal)
            || mediaType == "application/json"
            || mediaType.EndsWith("+json", StringComparison.Ordinal)
            || mediaType == "application/xml"
            || mediaType.EndsWith("+xml", StringComparison.Ordinal)
            || mediaType == "application/javascript"
            || mediaType == "application/x-javascript";
    }

    /// <summary>The charset parameter's encoding, or UTF-8 when there is none or it is unknown.</summary>
    public static Encoding CharsetEncoding(string? contentType)
    {
        if (contentType != null)
        {
            foreach (var part in contentType.Split(';'))
            {
                var pair = part.Split(new[] { '=' }, 2);
                if (pair.Length == 2 && pair[0].Trim().Equals("charset", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        return Encoding.GetEncoding(pair[1].Trim().Trim('"'));
                    }
                    catch (ArgumentException)
                    {
                        break;
                    }
                }
            }
        }

        return new UTF8Encoding(false);
    }

    private static CapturedBody Decode(string? contentType, byte[] bytes, long totalBytes)
    {
        if (!IsText(contentType) && !IsForm(contentType))
        {
            return Omitted(totalBytes, OmittedNotText);
        }

        // A text content type is only a claim: an app that never sets one gets ASP.NET's default text/html, whatever
        // it writes (eShop's BinaryFormatter endpoint does). A NUL byte never occurs in text in a single-byte or UTF-8
        // charset, so such a body is binary and decoding it would only record garbage.
        var encoding = CharsetEncoding(contentType);
        if (!IsWideEncoding(encoding) && Array.IndexOf(bytes, (byte)0) >= 0)
        {
            return Omitted(totalBytes, OmittedBinaryUnderText);
        }

        return new CapturedBody
        {
            Body = encoding.GetString(bytes),
            BodyBytes = totalBytes,
            BodyTruncated = totalBytes > bytes.Length,
        };
    }

    /// <summary>UTF-16 and UTF-32, whose text has NUL bytes in it.</summary>
    private static bool IsWideEncoding(Encoding encoding) =>
        encoding.CodePage == 1200 || encoding.CodePage == 1201 || encoding.CodePage == 12000 || encoding.CodePage == 12001;

    private static string MediaType(string? contentType)
    {
        if (contentType == null)
        {
            return string.Empty;
        }

        var semicolon = contentType.IndexOf(';');
        var mediaType = semicolon < 0 ? contentType : contentType.Substring(0, semicolon);
        return mediaType.Trim().ToLowerInvariant();
    }
}
