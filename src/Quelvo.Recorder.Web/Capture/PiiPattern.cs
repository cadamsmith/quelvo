// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay (net10.0) with ScrubPolicy
// (ADR 0053), so it must not use System.Web and must build for both.
using System.Text.RegularExpressions;

namespace Quelvo.Recorder.Web;

/// <summary>
/// A named pattern for personal data. Each match in a kept value or body becomes <c>[REDACTED:&lt;name&gt;]</c> (ADR 0023).
/// </summary>
public sealed class PiiPattern
{
    // Both built-in patterns only start a match at the start of a run (the lookbehinds), so each run of candidate
    // characters is scanned once: linear time on a 1 MiB body, on .NET Framework as well as .NET.
    private static readonly Regex Email = new Regex(
        @"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)+",
        RegexOptions.CultureInvariant,
        ScrubPolicy.PatternTimeout);

    private static readonly Regex CardCandidate = new Regex(
        @"(?<![0-9])[0-9](?:[ -]?[0-9]){12,18}(?![0-9])",
        RegexOptions.CultureInvariant,
        ScrubPolicy.PatternTimeout);

    public static readonly IReadOnlyList<PiiPattern> BuiltIn = new[]
    {
        new PiiPattern("email", Email, null, '@'),
        new PiiPattern("card", CardCandidate, PassesLuhn, null),
    };

    private readonly Func<string, bool>? accept;
    private readonly char? required;

    public PiiPattern(string name, Regex regex)
        : this(name, regex, null, null)
    {
    }

    private PiiPattern(string name, Regex regex, Func<string, bool>? accept, char? required)
    {
        Name = name;
        Regex = regex;
        this.accept = accept;
        this.required = required;
    }

    public string Name { get; }

    public Regex Regex { get; }

    public string Marker => "[REDACTED:" + Name + "]";

    /// <summary>
    /// Replaces every match with <see cref="Marker"/>. Returns the text unchanged when nothing matched.
    /// Throws <see cref="RegexMatchTimeoutException"/> when the pattern runs too long.
    /// </summary>
    public string Replace(string text, out bool matched)
    {
        // Every match contains this character, so a text without it cannot match: skip the regex.
        if (required.HasValue && text.IndexOf(required.Value) < 0)
        {
            matched = false;
            return text;
        }

        var any = false;
        var result = Regex.Replace(text, m =>
        {
            if (accept != null && !accept(m.Value))
            {
                return m.Value;
            }

            any = true;
            return Marker;
        });
        matched = any;
        return any ? result : text;
    }

    /// <summary>The Luhn check card numbers pass, on the digits only.</summary>
    public static bool PassesLuhn(string candidate)
    {
        var sum = 0;
        var digits = 0;
        var doubled = false;
        for (var i = candidate.Length - 1; i >= 0; i--)
        {
            var c = candidate[i];
            if (c < '0' || c > '9')
            {
                continue;
            }

            var d = c - '0';
            if (doubled)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
            digits++;
            doubled = !doubled;
        }

        return digits >= 13 && digits <= 19 && sum % 10 == 0;
    }
}
