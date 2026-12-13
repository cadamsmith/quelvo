namespace Quelvo.Replay;

/// <summary>
/// One call a target made to a side-effect stub during replay (ADR 0053): an outbound HTTP request or an email.
/// </summary>
/// <param name="Target">The target whose pass was running when the call arrived; null when no pass was.</param>
/// <param name="ExchangeId">
/// The recorded exchange that was being sent when the call arrived; null for a call outside every exchange: during a
/// sign-in, or after the pass's last response (a late or fire-and-forget call).
/// </param>
/// <param name="Stub">The stub that took the call: <c>http</c> or <c>smtp</c>.</param>
/// <param name="Description">One line naming the call, as <c>POST /errorlog</c> or <c>mail to a@example.test: Subject</c>.</param>
/// <param name="Content">What the call carried, normalized for comparison: a request body, or a mail's headers and text.</param>
/// <param name="Compared">False for a call the stub file says not to compare, such as a read the app may cache.</param>
/// <param name="Unmatched">True when no stub route answered the call. Any one makes the result not clean.</param>
public sealed record SideEffectCall(
    string? Target, string? ExchangeId, string Stub, string Description, string? Content, bool Compared, bool Unmatched);

/// <summary>
/// Collects what the stubs take during a replay run and labels each call with the pass and exchange that were running
/// when it arrived (ADR 0053). Replay sends one request at a time, so a call that arrives while a request is in flight
/// belongs to that request. The runner moves the labels; stubs only add calls.
/// </summary>
public sealed class SideEffectLog
{
    private readonly Lock gate = new();
    private readonly List<SideEffectCall> calls = [];
    private string? target;
    private string? exchangeId;
    private long lastCallTicks;

    /// <summary>Every call so far, in arrival order.</summary>
    public IReadOnlyList<SideEffectCall> Calls
    {
        get
        {
            lock (gate)
            {
                return [.. calls];
            }
        }
    }

    /// <summary>When the latest call arrived, on <see cref="Environment.TickCount64"/>; 0 before the first.</summary>
    public long LastCallTicks => Interlocked.Read(ref lastCallTicks);

    /// <summary>Called by a stub for every call it takes.</summary>
    public void Add(string stub, string description, string? content, bool compared, bool unmatched)
    {
        lock (gate)
        {
            calls.Add(new SideEffectCall(target, exchangeId, stub, description, content, compared, unmatched));
            Interlocked.Exchange(ref lastCallTicks, Environment.TickCount64);
        }
    }

    internal void BeginPass(string targetName) => Set(targetName, null);

    internal void BeginExchange(string id) => SetExchange(id);

    internal void EndExchange() => SetExchange(null);

    internal void EndPass() => Set(null, null);

    private void SetExchange(string? id)
    {
        lock (gate)
        {
            exchangeId = id;
        }
    }

    private void Set(string? targetName, string? id)
    {
        lock (gate)
        {
            target = targetName;
            exchangeId = id;
        }
    }
}

/// <summary>
/// Compares the calls two targets made for the same exchange (ADR 0053), whatever order the apps made them in. Calls
/// are paired in three rounds: the same once normalized (harmless if the raw text differs, otherwise no diff), then the
/// same stub and description with different content (meaningful), and what is left was made by one side only
/// (meaningful).
/// </summary>
internal static class SideEffectComparer
{
    public static IReadOnlyList<Diff> Compare(
        string exchangeId,
        IEnumerable<SideEffectCall> legacy,
        IEnumerable<SideEffectCall> migrated,
        SideNormalizers normalize,
        int max)
    {
        var left = Sorted(legacy, normalize.Legacy);
        var right = Sorted(migrated, normalize.Migrated);
        var found = new List<(string? Legacy, string? Migrated, DiffClassification Classification)>();

        foreach (var l in left.ToList())
        {
            var match = right.FindIndex(r => r.Normalized == l.Normalized);
            if (match >= 0)
            {
                if (!string.Equals(l.Raw, right[match].Raw, StringComparison.Ordinal))
                {
                    found.Add((l.Raw, right[match].Raw, DiffClassification.Harmless));
                }

                left.Remove(l);
                right.RemoveAt(match);
            }
        }

        // The same error reported on both sides: only the platform's stack trace and type names differ (ADR 0192).
        foreach (var l in left.ToList())
        {
            var match = right.FindIndex(r => r.Call.Stub == l.Call.Stub && r.Call.Description == l.Call.Description
                                             && ErrorReportText.SameError(l.Normalized, r.Normalized));
            if (match >= 0)
            {
                found.Add((l.Raw, right[match].Raw, DiffClassification.Harmless));
                left.Remove(l);
                right.RemoveAt(match);
            }
        }

        foreach (var l in left.ToList())
        {
            var match = right.FindIndex(r => r.Call.Stub == l.Call.Stub && r.Call.Description == l.Call.Description);
            if (match >= 0)
            {
                found.Add((l.Raw, right[match].Raw, DiffClassification.Meaningful));
                left.Remove(l);
                right.RemoveAt(match);
            }
        }

        found.AddRange(left.Select(l => ((string?)l.Raw, (string?)null, DiffClassification.Meaningful)));
        found.AddRange(right.Select(r => ((string?)null, (string?)r.Raw, DiffClassification.Meaningful)));

        var sink = new DiffSink(exchangeId, "side-effect", max);
        for (var i = 0; i < found.Count; i++)
        {
            sink.Add(" " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), found[i].Legacy, found[i].Migrated, found[i].Classification);
        }

        return sink.Finish();
    }

    // Sorted by the normalized text, so the result does not depend on the order the calls were made in.
    private static List<(SideEffectCall Call, string Raw, string Normalized)> Sorted(
        IEnumerable<SideEffectCall> calls, Func<string, string> normalize) => calls
        .Where(c => c.Compared)
        .Select(c => (Call: c, Raw: Text(c), Normalized: normalize(Text(c))))
        .OrderBy(c => c.Normalized, StringComparer.Ordinal)
        .ThenBy(c => c.Raw, StringComparer.Ordinal)
        .ToList();

    internal static string Text(SideEffectCall call) =>
        string.IsNullOrEmpty(call.Content) ? $"{call.Stub} {call.Description}" : $"{call.Stub} {call.Description}\n{call.Content}";
}
