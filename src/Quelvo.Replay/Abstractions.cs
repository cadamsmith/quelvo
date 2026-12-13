using Quelvo.Recording;

namespace Quelvo.Replay;

/// <summary>An app under replay: the legacy original or the migrated version.</summary>
public sealed record ReplayTarget(string Name, Uri BaseAddress);

/// <summary>
/// One response as replay saw it. <see cref="Body"/> is null when there was none or it is not text.
/// <see cref="Error"/> is set, and <see cref="StatusCode"/> is 0, when the request got no response at all.
/// <see cref="BinaryHash"/> and <see cref="BinaryLength"/> describe a non-empty body that is not text (a PDF, a
/// spreadsheet, an image), so two such bodies can at least be told apart (#96). <see cref="ContentText"/> is what a
/// reader sees in such a body, when replay can read the format: an xlsx workbook's cell values (ADR 0070) or a
/// PDF's text (ADR 0071).
/// </summary>
public sealed record ResponseSnapshot(
    int StatusCode, IReadOnlyDictionary<string, string> Headers, string? Body, string? Error = null,
    string? BinaryHash = null, int BinaryLength = 0, string? ContentText = null);

public enum DiffClassification
{
    /// <summary>Explained by known noise (timestamps, GUIDs, tokens, each app's own origin, renamed framework cookies).</summary>
    Harmless,

    /// <summary>A behavioral difference a human (or the decision model) must resolve.</summary>
    Meaningful,

    /// <summary>
    /// A meaningful difference someone accepted for this app, with a reason, in an accept file (ADR 0035). It does not
    /// make a result unclean, and it is listed with its reason.
    /// </summary>
    Accepted,
}

/// <param name="Reason">For an <see cref="DiffClassification.Accepted"/> diff: the reason the accept rule gives.</param>
public sealed record Diff(
    string ExchangeId, string Field, string? Legacy, string? Migrated, DiffClassification Classification, string? Reason = null);

/// <summary>One recorded request as sent to both targets.</summary>
/// <param name="Redacted">
/// What the recorder redacted in the request (names only) and replay could not fill in. The request was sent with the
/// placeholders, so a matching result for it proves less than one for an intact request.
/// </param>
/// <param name="Refreshed">
/// Redacted inputs that each target got a fresh value for from its own earlier response, such as the antiforgery token
/// (ADR 0030). They are not in <paramref name="Redacted"/>.
/// </param>
public sealed record ReplayedExchange(
    string ExchangeId,
    string Method,
    string PathAndQuery,
    ResponseSnapshot Legacy,
    ResponseSnapshot Migrated,
    IReadOnlyList<string> Redacted,
    IReadOnlyList<string> Refreshed);

/// <summary>A recorded request that was not sent, because it could not be sent as it was recorded.</summary>
public sealed record SkippedExchange(string ExchangeId, string Method, string PathAndQuery, string Reason);

/// <param name="DatabaseCompared">
/// True when the databases each target wrote to were captured after its pass and compared (ADR 0028). False means
/// a clean result says nothing about database side effects.
/// </param>
public sealed record ReplayResult(
    IReadOnlyList<ReplayedExchange> Exchanges,
    IReadOnlyList<SkippedExchange> Skipped,
    IReadOnlyList<Diff> Diffs,
    bool DatabaseCompared = false)
{
    /// <summary>The <see cref="Diff.ExchangeId"/> of database diffs: they describe a whole pass, not one request.</summary>
    public const string DatabaseExchangeId = "database";

    /// <summary>
    /// The <see cref="Diff.ExchangeId"/> of diffs between stub calls made outside every exchange: during sign-ins, or
    /// after a pass's last response (ADR 0053).
    /// </summary>
    public const string SideEffectsExchangeId = "side-effects";

    /// <summary>The <see cref="Diff.ExchangeId"/> of diffs between files written to disk: they describe a whole pass (ADR 0072).</summary>
    public const string FilesExchangeId = "files";

    /// <summary>
    /// True when the folders each target writes to were read at the start and end of its pass and what changed was
    /// compared (ADR 0072). False means a clean result says nothing about files written to disk.
    /// </summary>
    public bool FilesCompared { get; init; }

    /// <summary>Every file a target added, changed or removed in the given folders during its pass.</summary>
    public IReadOnlyList<WrittenFile> FilesWritten { get; init; } = [];

    public int RequestsReplayed => Exchanges.Count;

    /// <summary>Replayed requests sent with redacted parts replay could not fill in (passwords, PII).</summary>
    public int RequestsWithRedactedInput => Exchanges.Count(e => e.Redacted.Count > 0);

    /// <summary>Replayed requests whose redacted parts got a fresh value per target, such as the antiforgery token.</summary>
    public int RequestsWithRefreshedInput => Exchanges.Count(e => e.Refreshed.Count > 0);

    /// <summary>
    /// Every sign-in made in the run, recorded or scripted, on both targets (ADR 0038). Empty without a sign-in profile.
    /// </summary>
    public IReadOnlyList<SignInAttempt> SignIns { get; init; } = [];

    /// <summary>Sign-ins that did not succeed. Any one makes the result not clean (ADR 0038).</summary>
    public int SignInsFailed => SignIns.Count(s => !s.Succeeded);

    /// <summary>
    /// Every call the apps made to the side-effect stubs during the run (ADR 0053). Empty without stubs.
    /// </summary>
    public IReadOnlyList<SideEffectCall> SideEffects { get; init; } = [];

    /// <summary>
    /// True when stubs ran, so outbound HTTP calls and mail were compared per exchange. False means a clean result says
    /// nothing about them.
    /// </summary>
    public bool SideEffectsCompared { get; init; }

    /// <summary>Calls no stub route answered. Any one makes the result not clean (ADR 0053).</summary>
    public int SideEffectsUnmatched => SideEffects.Count(c => c.Unmatched);

    /// <summary>Replayed requests where at least one target gave no response.</summary>
    public int RequestsWithErrors => Exchanges.Count(e => e.Legacy.Error is not null || e.Migrated.Error is not null);

    /// <summary>
    /// At least one request was replayed, every replayed request got a response from both targets, and no diff is
    /// meaningful: each is harmless or accepted (ADR 0035). Skipped requests do not make a result unclean; they are
    /// listed in <see cref="Skipped"/>. Every sign-in must have succeeded, or the rest was compared signed out (ADR 0038).
    /// Every call to a stub must have been answered by a route, or both apps may have got the same made-up failure (ADR 0053).
    /// </summary>
    public bool Clean =>
        RequestsReplayed > 0 && RequestsWithErrors == 0 && SignInsFailed == 0 && SideEffectsUnmatched == 0
        && Diffs.All(d => d.Classification != DiffClassification.Meaningful);
}

/// <summary>Replays each recorded request against both targets on identical state and diffs the results.</summary>
public interface IReplayRunner
{
    Task<ReplayResult> RunAsync(
        IReadOnlyList<RecordedExchange> recording,
        ReplayTarget legacy,
        ReplayTarget migrated,
        CancellationToken cancellationToken = default);
}

public interface IDiffEngine
{
    /// <summary>Compares one request's two responses: status, headers and body.</summary>
    IReadOnlyList<Diff> Compare(string exchangeId, ResponseSnapshot legacy, ResponseSnapshot migrated);

    /// <summary>
    /// Compares what the two passes left in their databases. Databases are paired by position, tables by schema and
    /// name. Every diff has <see cref="ReplayResult.DatabaseExchangeId"/> as its exchange id.
    /// </summary>
    IReadOnlyList<Diff> CompareDatabases(DatabaseState legacy, DatabaseState migrated);

    /// <summary>
    /// Compares the stub calls the two targets made for one exchange, or outside every exchange (ADR 0053). Calls whose
    /// <see cref="SideEffectCall.Compared"/> is false are left out.
    /// </summary>
    IReadOnlyList<Diff> CompareSideEffects(string exchangeId, IReadOnlyList<SideEffectCall> legacy, IReadOnlyList<SideEffectCall> migrated);

    /// <summary>
    /// Compares what the two passes did to their folders, paired by position (ADR 0072). Every diff has
    /// <see cref="ReplayResult.FilesExchangeId"/> as its exchange id.
    /// </summary>
    IReadOnlyList<Diff> CompareFiles(IReadOnlyList<FolderChanges> legacy, IReadOnlyList<FolderChanges> migrated);
}

/// <summary>The contents of every database a target writes to, as they were at the end of its replay pass.</summary>
public sealed record DatabaseState(IReadOnlyList<DatabaseContents> Databases);

public sealed record DatabaseContents(string Name, IReadOnlyList<TableContents> Tables);

/// <summary>
/// One table's rows. Every value is text in an invariant format (see <see cref="SqlServerStateCapture"/>), or null.
/// </summary>
/// <param name="Name">Schema and table, as <c>dbo.Items</c>.</param>
/// <param name="KeyColumns">The primary key's columns, in key order; empty when the table has none.</param>
/// <param name="Rows">Each row's values, in the order of <paramref name="Columns"/>.</param>
/// <param name="SkippedColumns">Columns not captured, because they always differ (rowversion) or are not readable.</param>
/// <param name="Truncated">True when the table had more rows than the capture reads. Such a table is not compared.</param>
public sealed record TableContents(
    string Name,
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> KeyColumns,
    IReadOnlyList<IReadOnlyList<string?>> Rows,
    IReadOnlyList<string> SkippedColumns,
    bool Truncated = false);

/// <summary>Reads what a target's databases hold, right after its replay pass (ADR 0028).</summary>
public interface IDatabaseStateCapture
{
    Task<DatabaseState> CaptureAsync(ReplayTarget target, CancellationToken cancellationToken = default);
}

/// <summary>Rewrites non-deterministic values to stable placeholders so they do not show up as diffs.</summary>
public interface INoiseNormalizer
{
    string Name { get; }

    string Normalize(string content);
}

/// <summary>Restores the DB snapshot (and any other state) before each replay pass.</summary>
public interface IStateResetter
{
    Task ResetAsync(ReplayTarget target, CancellationToken cancellationToken = default);
}

/// <summary>
/// A stand-in for something an app calls while it handles a request, such as another service over HTTP or an SMTP
/// server (ADR 0053). It answers the way the real one would and adds every call to the run's <see cref="SideEffectLog"/>,
/// so what the legacy and the migrated app tried to do can be compared.
/// </summary>
public interface ISideEffectStub
{
    /// <summary>Short name used in the log and the output: <c>http</c>, <c>smtp</c>.</summary>
    string Name { get; }

    /// <summary>Where it listens. After <see cref="StartAsync"/>, with the port it really got.</summary>
    string Address { get; }

    Task StartAsync(SideEffectLog log, CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}
