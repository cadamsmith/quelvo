using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Quelvo.Recording;

namespace Quelvo.Replay;

/// <summary>
/// Replays a recording over HTTP (ADR 0026). One pass per target: reset its state, then send every recorded request in
/// recording order, one at a time. Then each pair of responses is diffed. With a <see cref="DatabaseCapture"/>, each target's
/// databases are read right after its pass, before the next reset, and the two states are diffed too (ADR 0028). Redirects are not followed, so each response is
/// compared exactly as the app sent it. Requests whose body was not recorded in full are skipped and listed, never sent
/// with a made-up body.
/// <para>
/// Session continuity (ADR 0030): within a pass, each recorded session (<see cref="RecordedExchange.SessionKey"/>) keeps
/// the cookies its target set, and sends them on every request that was recorded with a <c>Cookie</c> header. A redacted
/// value of a field in <see cref="FreshFormFields"/> (the antiforgery token) is replaced with the value the same target
/// last gave that session in a page. A Web Forms postback gets the target's own ViewState, or is translated for a
/// target whose form page had none (ADR 0193).
/// </para>
/// <para>
/// Sign-in (ADR 0038): with a <see cref="SignIn"/> profile, a recorded login POST gets a test account's user name and
/// password in place of the redacted ones, and a session recorded as signed in without one is signed in first.
/// </para>
/// <para>
/// Side effects (ADR 0053): with a <see cref="SideEffects"/> log that running stubs write to, each stub call is labelled
/// with the exchange in flight when it arrived, and each exchange's calls are compared between the targets.
/// </para>
/// </summary>
public sealed class HttpReplayRunner : IReplayRunner
{
    /// <summary>The value the recorder writes for a redacted header, and URL-encoded for a redacted query or form value (ADR 0023).</summary>
    public const string RedactedValue = "[REDACTED]";

    // Set by HttpClient from the target and the content, or meaningless on a new connection.
    private static readonly HashSet<string> NotForwarded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Transfer-Encoding", "Connection", "Keep-Alive", "Expect", "TE", "Trailer",
        "Upgrade", "Proxy-Connection", "Accept-Encoding",
    };

    private readonly IDiffEngine diffEngine;
    private readonly IStateResetter stateResetter;
    private readonly Func<HttpMessageHandler> handlerFactory;

    /// <param name="handlerFactory">
    /// Creates the handler for each pass. Defaults to a <see cref="SocketsHttpHandler"/> with redirects and cookies off
    /// and automatic decompression on. A replacement must keep redirects and cookies off.
    /// </param>
    public HttpReplayRunner(IDiffEngine diffEngine, IStateResetter stateResetter, Func<HttpMessageHandler>? handlerFactory = null)
    {
        this.diffEngine = diffEngine;
        this.stateResetter = stateResetter;
        this.handlerFactory = handlerFactory ?? CreateDefaultHandler;
    }

    /// <summary>
    /// Reads each target's databases after its pass, so their end states can be compared. Null (the default) compares
    /// responses only, and <see cref="ReplayResult.DatabaseCompared"/> is false.
    /// </summary>
    public IDatabaseStateCapture? DatabaseCapture { get; init; }

    /// <summary>
    /// Folders each target writes files to (#100, ADR 0072). Each is read at the start and the end of the target's pass,
    /// and what the two passes added, changed or removed is compared. Null (the default) compares no files, and
    /// <see cref="ReplayResult.FilesCompared"/> is false.
    /// </summary>
    public FileFolders? Files { get; init; }

    /// <summary>How long one request may take before it is recorded as an error.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Form fields whose redacted value is replaced, per target and session, with the value of the hidden input of the
    /// same name in the latest page that target sent the session (ADR 0030). Defaults to the antiforgery token.
    /// </summary>
    public IReadOnlySet<string> FreshFormFields { get; init; } =
        new HashSet<string>(StringComparer.Ordinal) { "__RequestVerificationToken" };

    /// <summary>
    /// The login form and test accounts to sign in with, per target and recorded session (ADR 0038). Null (the
    /// default) signs nobody in.
    /// </summary>
    public SignInProfile? SignIn { get; init; }

    /// <summary>
    /// The log the side-effect stubs write to (ADR 0053). The caller starts and stops the stubs; the runner labels their
    /// calls by pass and exchange and compares them. Null (the default) compares no side effects.
    /// </summary>
    public SideEffectLog? SideEffects { get; init; }

    /// <summary>
    /// How long a pass waits, after its last response, with no stub call arriving, so late calls such as a mail sent
    /// after the response are counted in that pass. It waits at most ten times this long.
    /// </summary>
    public TimeSpan SideEffectSettle { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The handler keeps no cookies of its own: the runner keeps them per recorded session (ADR 0030), so one pass never
    /// mixes two sessions' cookies.
    /// </summary>
    public static HttpMessageHandler CreateDefaultHandler() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All,
    };

    public async Task<ReplayResult> RunAsync(
        IReadOnlyList<RecordedExchange> recording,
        ReplayTarget legacy,
        ReplayTarget migrated,
        CancellationToken cancellationToken = default)
    {
        var (toSend, skipped) = Sendable(recording, legacy, migrated);
        var legacyPass = await SendPassAsync(toSend, skipped, legacy, Files?.Legacy, cancellationToken).ConfigureAwait(false);
        var migratedPass = await SendPassAsync(toSend, skipped, migrated, Files?.Migrated, cancellationToken).ConfigureAwait(false);
        var result = Compare(legacyPass, migratedPass);

        // Calls that came while no pass ran are listed too: an unanswered one still makes the result unclean.
        return SideEffects is null ? result : result with { SideEffects = SideEffects.Calls };
    }

    /// <summary>
    /// One pass against one target, to be saved as the expected side of later runs (ADR 0197). With
    /// <see cref="DatabaseCapture"/>, its databases are read at the end; <paramref name="folders"/> are read before and after.
    /// </summary>
    public Task<ReplayPass> RunPassAsync(
        IReadOnlyList<RecordedExchange> recording,
        ReplayTarget target,
        IReadOnlyList<string>? folders = null,
        CancellationToken cancellationToken = default)
    {
        var (toSend, skipped) = Sendable(recording, target);
        return SendPassAsync(toSend, skipped, target, folders, cancellationToken);
    }

    /// <summary>
    /// Replays the requests of a saved pass against one target and compares that target's pass with the saved one
    /// (ADR 0197): the saved pass is the legacy side of the result. Only the requests the saved pass answered are sent,
    /// in recording order. The diff engine must know the saved pass's origin and time (see
    /// <see cref="NormalizingDiffEngine.CreateDefault"/>).
    /// </summary>
    /// <exception cref="InvalidOperationException">The saved pass has a request the recording does not.</exception>
    public async Task<ReplayResult> RunAgainstAsync(
        IReadOnlyList<RecordedExchange> recording,
        ReplayPass expected,
        ReplayTarget target,
        CancellationToken cancellationToken = default)
    {
        var recorded = recording.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        if (expected.Exchanges.FirstOrDefault(e => !recorded.Contains(e.ExchangeId)) is { } stray)
        {
            throw new InvalidOperationException(
                $"The expected results answer {stray.ExchangeId} ({stray.Method} {stray.PathAndQuery}), which is not in the recording: " +
                "they were saved from another recording.");
        }

        var answered = expected.Exchanges.Select(e => e.ExchangeId).ToHashSet(StringComparer.Ordinal);
        var savedSkips = expected.Skipped.ToDictionary(s => s.ExchangeId, StringComparer.Ordinal);
        var (sendable, skipped) = Sendable(recording, target);
        var toSend = new List<RecordedExchange>();
        foreach (var exchange in sendable)
        {
            if (answered.Contains(exchange.Id))
            {
                toSend.Add(exchange);
            }
            else
            {
                var reason = savedSkips.TryGetValue(exchange.Id, out var saved) ? saved.Reason : "not in the expected results";
                skipped.Add(new SkippedExchange(exchange.Id, exchange.Request.Method, exchange.Request.PathAndQuery, reason));
            }
        }

        var pass = await SendPassAsync(toSend, skipped, target, Files?.Migrated, cancellationToken).ConfigureAwait(false);
        var result = Compare(expected, pass);
        // The log may hold the saved pass's own calls too, when it ran in this run: those come from the pass.
        return SideEffects is null
            ? result
            : result with { SideEffects = [.. expected.SideEffects, .. SideEffects.Calls.Where(c => c.Target != expected.Target.Name)] };
    }

    /// <summary>
    /// Compares two passes over the same recording (ADR 0197). Requests are paired by exchange id, in the migrated
    /// pass's order; one answered by only one pass is listed as skipped. Databases, files and side effects are compared
    /// when both passes have them.
    /// </summary>
    public ReplayResult Compare(ReplayPass legacy, ReplayPass migrated)
    {
        var legacyById = legacy.Exchanges.ToDictionary(e => e.ExchangeId, StringComparer.Ordinal);
        var migratedIds = migrated.Exchanges.Select(e => e.ExchangeId).ToHashSet(StringComparer.Ordinal);
        var skipped = new List<SkippedExchange>(migrated.Skipped);
        var skippedIds = skipped.Select(s => s.ExchangeId).ToHashSet(StringComparer.Ordinal);
        foreach (var s in legacy.Skipped.Where(s => skippedIds.Add(s.ExchangeId)))
        {
            skipped.Add(s);
        }

        var exchanges = new List<ReplayedExchange>(migrated.Exchanges.Count);
        var diffs = new List<Diff>();
        var sent = new List<string>();
        foreach (var m in migrated.Exchanges)
        {
            if (!legacyById.TryGetValue(m.ExchangeId, out var l))
            {
                if (skippedIds.Add(m.ExchangeId))
                {
                    skipped.Add(new SkippedExchange(m.ExchangeId, m.Method, m.PathAndQuery, $"not replayed against {legacy.Target.Name}"));
                }

                continue;
            }

            // An input counts as refreshed only when both targets got a fresh value; otherwise it stays redacted.
            var refreshed = l.Refreshed.Where(name => m.Refreshed.Contains(name)).ToList();
            var redacted = m.Redacted.Where(name => !refreshed.Contains(name, StringComparer.Ordinal)).ToList();
            exchanges.Add(new ReplayedExchange(m.ExchangeId, m.Method, m.PathAndQuery, l.Response, m.Response, redacted, refreshed));
            diffs.AddRange(diffEngine.Compare(m.ExchangeId, l.Response, m.Response));
            sent.Add(m.ExchangeId);
        }

        foreach (var l in legacy.Exchanges.Where(l => !migratedIds.Contains(l.ExchangeId) && skippedIds.Add(l.ExchangeId)))
        {
            skipped.Add(new SkippedExchange(l.ExchangeId, l.Method, l.PathAndQuery, $"not replayed against {migrated.Target.Name}"));
        }

        var databaseCompared = legacy.Database is not null && migrated.Database is not null;
        if (databaseCompared)
        {
            diffs.AddRange(diffEngine.CompareDatabases(legacy.Database!, migrated.Database!));
        }

        var filesCompared = legacy.Files is not null && migrated.Files is not null;
        if (filesCompared)
        {
            diffs.AddRange(diffEngine.CompareFiles(legacy.Files!, migrated.Files!));
        }

        var sideEffectsCompared = legacy.SideEffectsLogged && migrated.SideEffectsLogged;
        if (sideEffectsCompared)
        {
            diffs.AddRange(CompareSideEffects(sent, legacy.SideEffects, migrated.SideEffects));
        }

        return new ReplayResult(exchanges, skipped, diffs, databaseCompared)
        {
            SignIns = [.. legacy.SignIns, .. migrated.SignIns],
            SideEffects = [.. legacy.SideEffects, .. migrated.SideEffects],
            SideEffectsCompared = sideEffectsCompared,
            FilesCompared = filesCompared,
            FilesWritten = [.. Written(legacy.Target, legacy.Files ?? []), .. Written(migrated.Target, migrated.Files ?? [])],
        };
    }

    /// <summary>The recorded requests that can be sent to every target, and the others with the reason.</summary>
    private static (List<RecordedExchange> ToSend, List<SkippedExchange> Skipped) Sendable(
        IReadOnlyList<RecordedExchange> recording, params ReplayTarget[] targets)
    {
        var skipped = new List<SkippedExchange>();
        var toSend = new List<RecordedExchange>();
        foreach (var exchange in recording)
        {
            var reason = SkipReason(exchange.Request) ?? BuildProblem(exchange.Request, targets);
            if (reason is null)
            {
                toSend.Add(exchange);
            }
            else
            {
                skipped.Add(new SkippedExchange(exchange.Id, exchange.Request.Method, exchange.Request.PathAndQuery, reason));
            }
        }

        return (toSend, skipped);
    }

    /// <summary>
    /// Compares each exchange's stub calls between the passes, then the calls each made outside every exchange
    /// (ADR 0053).
    /// </summary>
    private List<Diff> CompareSideEffects(
        IReadOnlyList<string> sent, IReadOnlyList<SideEffectCall> legacyCalls, IReadOnlyList<SideEffectCall> migratedCalls)
    {
        var legacyBy = legacyCalls.ToLookup(c => c.ExchangeId ?? ReplayResult.SideEffectsExchangeId);
        var migratedBy = migratedCalls.ToLookup(c => c.ExchangeId ?? ReplayResult.SideEffectsExchangeId);
        var diffs = new List<Diff>();
        foreach (var exchangeId in sent.Append(ReplayResult.SideEffectsExchangeId))
        {
            var l = legacyBy[exchangeId].ToList();
            var m = migratedBy[exchangeId].ToList();
            if (l.Count > 0 || m.Count > 0)
            {
                diffs.AddRange(diffEngine.CompareSideEffects(exchangeId, l, m));
            }
        }

        return diffs;
    }

    private async Task<DatabaseState?> CaptureAsync(ReplayTarget target, CancellationToken cancellationToken) =>
        DatabaseCapture is null ? null : await DatabaseCapture.CaptureAsync(target, cancellationToken).ConfigureAwait(false);

    /// <summary>Why a recorded request cannot be sent as it was recorded, or null when it can.</summary>
    public static string? SkipReason(RecordedRequest request)
    {
        // The recorder writes the placeholder in place of the whole path when it could not scrub it (ADR 0023).
        if (!request.PathAndQuery.StartsWith('/'))
        {
            return "request path not recorded";
        }

        if (string.IsNullOrWhiteSpace(request.Method) || !request.Method.All(char.IsAsciiLetter))
        {
            return "request method not usable";
        }

        if (request.BodyOmitted is not null)
        {
            return $"request body not recorded: {request.BodyOmitted}";
        }

        if (request.BodyTruncated)
        {
            return "request body recorded only in part";
        }

        return request.BodyBytes > 0 && request.Body is null ? "request body not recorded" : null;
    }

    // A recorded path that passes SkipReason can still fail to form a URI or request (odd characters, a bad header).
    // One such entry is skipped rather than stopping the run.
    private static string? BuildProblem(RecordedRequest request, ReplayTarget[] targets)
    {
        try
        {
            foreach (var target in targets)
            {
                BuildRequest(target.BaseAddress, request).Dispose();
            }

            return null;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException or FormatException)
        {
            return $"request cannot be built: {ex.Message}";
        }
    }

    private static IEnumerable<WrittenFile> Written(ReplayTarget target, IReadOnlyList<FolderChanges> folders) =>
        folders.SelectMany(f => f.Changes.Select(c => new WrittenFile(
            target.Name, f.Folder, c.Path, c.Kind,
            c.Contents is null ? 0 : FileChangeComparer.Length(c.Contents))));

    /// <summary>
    /// One target's pass: reset its state, read its folders, send every request, then read its folders again (ADR 0072)
    /// and its databases (ADR 0028).
    /// </summary>
    private async Task<ReplayPass> SendPassAsync(
        List<RecordedExchange> exchanges, List<SkippedExchange> skipped, ReplayTarget target, IReadOnlyList<string>? folders,
        CancellationToken cancellationToken)
    {
        await stateResetter.ResetAsync(target, cancellationToken).ConfigureAwait(false);
        var startedAt = DateTimeOffset.Now;
        var before = (folders ?? []).Select(FolderSnapshot.Take).ToList();
        var signIns = new List<SignInAttempt>();
        var callsBefore = SideEffects?.Calls.Count ?? 0;
        SideEffects?.BeginPass(target.Name);
        List<(ResponseSnapshot Response, List<string> Refreshed)> responses;
        try
        {
            // With stubs this also waits for late calls, so a file written with a late mail is in the snapshot below.
            responses = await SendRequestsAsync(exchanges, target, signIns, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            SideEffects?.EndPass();
        }

        IReadOnlyList<FolderChanges>? files = folders is null ? null : [.. before.Select(b => b.ChangesTo(FolderSnapshot.Take(b.Root)))];
        var database = await CaptureAsync(target, cancellationToken).ConfigureAwait(false);
        var finishedAt = DateTimeOffset.Now;
        var passExchanges = exchanges.Select((e, i) => new PassExchange(
            e.Id, e.Request.Method, e.Request.PathAndQuery, responses[i].Response, responses[i].Refreshed)
        {
            Redacted = e.Request.Redacted,
        }).ToList();
        return new ReplayPass(target, startedAt, finishedAt, passExchanges)
        {
            Skipped = skipped,
            Database = database,
            Files = files,
            SideEffectsLogged = SideEffects is not null,
            SideEffects = SideEffects is null ? [] : [.. SideEffects.Calls.Skip(callsBefore).Where(c => c.Target == target.Name)],
            SignIns = signIns,
        };
    }

    private async Task<List<(ResponseSnapshot Response, List<string> Refreshed)>> SendRequestsAsync(
        List<RecordedExchange> exchanges, ReplayTarget target, List<SignInAttempt> signIns, CancellationToken cancellationToken)
    {
        using var client = new HttpClient(handlerFactory(), disposeHandler: true)
        {
            BaseAddress = target.BaseAddress,
            Timeout = Timeout.InfiniteTimeSpan,
        };

        // One session per recorded session key, new for every pass. Requests recorded without a key share one session,
        // as requests from a single client would (ADR 0030).
        var sessions = new Dictionary<string, ReplaySession>(StringComparer.Ordinal);
        var responses = new List<(ResponseSnapshot, List<string>)>(exchanges.Count);
        for (var i = 0; i < exchanges.Count; i++)
        {
            var exchange = exchanges[i];
            var key = exchange.SessionKey ?? "";
            if (!sessions.TryGetValue(key, out var session))
            {
                session = new ReplaySession();
                sessions.Add(key, session);
            }

            // Recorded as signed in, without a login of its own in this pass: sign in as that user first (ADR 0038).
            if (SignIn?.ByKey(exchange.UserKey) is { } user && session.SignedInAs != user.UserKey)
            {
                signIns.Add(await SignInAsync(client, target, session, user, exchange.Id, cancellationToken).ConfigureAwait(false));
                session.SignedInAs = user.UserKey;
            }

            var loginUser = SignIn is not null && SignIn.IsLoginPost(exchange.Request) ? LoginUser(exchanges, i, key) : null;
            SideEffects?.BeginExchange(exchange.Id);
            (ResponseSnapshot Response, List<string> Refreshed) sent;
            try
            {
                sent = await SendAsync(client, exchange.Request, session, loginUser, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                SideEffects?.EndExchange();
            }

            if (responses.Count == 0 && sent.Response.Error is not null)
            {
                // A first request that gets no answer almost always means the target is not running.
                throw new HttpRequestException(
                    $"{target.Name} ({target.BaseAddress}) did not answer the first replayed request: {sent.Response.Error}");
            }

            // A request recorded without a user does not sign the session out: IIS serves static files without forms
            // authentication, so they carry no user in the middle of a signed-in visit (ADR 0038).
            if (loginUser is not null)
            {
                signIns.Add(Attempt(target, loginUser, exchange.Id, recorded: true, sent.Response));
                session.SignedInAs = loginUser.UserKey;
            }

            responses.Add(sent);
        }

        await SettleAsync(cancellationToken).ConfigureAwait(false);
        return responses;
    }

    /// <summary>
    /// Waits until neither a response nor a stub call has come for <see cref="SideEffectSettle"/>, or ten times that has
    /// passed.
    /// </summary>
    private async Task SettleAsync(CancellationToken cancellationToken)
    {
        if (SideEffects is null || SideEffectSettle <= TimeSpan.Zero)
        {
            return;
        }

        var settle = (long)SideEffectSettle.TotalMilliseconds;
        var lastResponse = Environment.TickCount64;
        var deadline = lastResponse + (settle * 10);
        while (true)
        {
            var quietFor = Environment.TickCount64 - Math.Max(SideEffects.LastCallTicks, lastResponse);
            var wait = settle - quietFor;
            if (wait <= 0 || Environment.TickCount64 >= deadline)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(wait, deadline - Environment.TickCount64)), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The test account a recorded login POST signs in: the user named in its body when the name was kept, otherwise
    /// the user of the same session's next request made while signed in. Null when the profile has no such account.
    /// </summary>
    private SignInUser? LoginUser(List<RecordedExchange> exchanges, int index, string sessionKey)
    {
        var profile = SignIn!;
        if (FormValue(exchanges[index].Request.Body!, profile.UserNameField) is { } name && name != RedactedValue)
        {
            return profile.ByName(name);
        }

        for (var j = index + 1; j < exchanges.Count; j++)
        {
            if ((exchanges[j].SessionKey ?? "") == sessionKey && exchanges[j].UserKey is { } userKey)
            {
                return profile.ByKey(userKey);
            }
        }

        return null;
    }

    /// <summary>The decoded value of the first pair named <paramref name="name"/> in a form body, or null.</summary>
    private static string? FormValue(string body, string name)
    {
        foreach (var pair in body.Split('&'))
        {
            var equals = pair.IndexOf('=');
            if (equals > 0 && ReplaySession.FormDecode(pair[..equals]) == name)
            {
                return ReplaySession.FormDecode(pair[(equals + 1)..]);
            }
        }

        return null;
    }

    /// <summary>
    /// Signs <paramref name="session"/> in as <paramref name="user"/> on the target (ADR 0038): GETs the login page,
    /// then posts its hidden inputs back with the extra fields, the user name and the password. Neither request is
    /// compared; both go through the session's cookie jar.
    /// </summary>
    private async Task<SignInAttempt> SignInAsync(
        HttpClient client, ReplayTarget target, ReplaySession session, SignInUser user, string beforeExchangeId,
        CancellationToken cancellationToken)
    {
        var profile = SignIn!;
        var loginUri = Combine(client.BaseAddress!, profile.LoginPath);

        using var get = new HttpRequestMessage(HttpMethod.Get, loginUri);
        var page = await SendWithSessionAsync(client, get, session, sendCookies: true, cancellationToken).ConfigureAwait(false);
        if (page.Error is not null)
        {
            return Attempt(target, user, beforeExchangeId, recorded: false, page);
        }

        // FormUrlEncodedContent takes nullable pairs; an invariant KeyValuePair would not convert without a warning.
        var fields = new List<KeyValuePair<string?, string?>>();
        var overrides = new Dictionary<string, string>(profile.ExtraFields, StringComparer.Ordinal)
        {
            [profile.UserNameField] = user.UserName,
            [profile.PasswordField] = user.Password,
        };
        IReadOnlyList<KeyValuePair<string, string>> hiddenInputs = page.Body is null ? [] : ReplaySession.HiddenInputs(page.Body);
        foreach (var hidden in hiddenInputs)
        {
            if (!overrides.ContainsKey(hidden.Key) && !fields.Exists(f => f.Key == hidden.Key))
            {
                fields.Add(new KeyValuePair<string?, string?>(hidden.Key, hidden.Value));
            }
        }

        fields.AddRange(overrides.Select(o => new KeyValuePair<string?, string?>(o.Key, o.Value)));
        using var post = new HttpRequestMessage(HttpMethod.Post, loginUri) { Content = new FormUrlEncodedContent(fields) };
        var response = await SendWithSessionAsync(client, post, session, sendCookies: true, cancellationToken).ConfigureAwait(false);
        return Attempt(target, user, beforeExchangeId, recorded: false, response);
    }

    /// <summary>A sign-in succeeded when the target redirected and set at least one cookie (ADR 0038).</summary>
    private static SignInAttempt Attempt(ReplayTarget target, SignInUser user, string exchangeId, bool recorded, ResponseSnapshot response)
    {
        if (response.Error is not null)
        {
            return new SignInAttempt(target.Name, user.UserName, exchangeId, recorded, 0, Succeeded: false, response.Error);
        }

        var redirected = response.StatusCode is >= 300 and < 400;
        var setCookie = response.Headers.ContainsKey("Set-Cookie");
        string? problem = (redirected, setCookie) switch
        {
            (true, true) => null,
            (false, _) => $"answered {response.StatusCode}, not a redirect",
            _ => "redirected without setting a cookie",
        };
        return new SignInAttempt(target.Name, user.UserName, exchangeId, recorded, response.StatusCode, problem is null, problem);
    }

    private async Task<(ResponseSnapshot Response, List<string> Refreshed)> SendAsync(
        HttpClient client, RecordedRequest recorded, ReplaySession session, SignInUser? loginUser, CancellationToken cancellationToken)
    {
        var refreshed = new List<string>();
        var prepared = AsWebFormsPostback(recorded, session, refreshed, out var translated);
        using var request = BuildRequest(client.BaseAddress!, WithFreshFields(prepared, session, loginUser, refreshed));

        // A postback translated for a rewrite needs the antiforgery cookie that goes with the token it now carries.
        var response = await SendWithSessionAsync(
            client, request, session, sendCookies: translated || recorded.Headers.ContainsKey("Cookie"), cancellationToken).ConfigureAwait(false);
        return (response, refreshed);
    }

    /// <summary>
    /// A recorded Web Forms postback made sendable to this target (ADR 0193): with the state fields of the target's
    /// latest form page in the session, or translated for a target whose form page had no ViewState. The recorded
    /// request itself when it is not a postback or the session has no form page yet.
    /// </summary>
    private static RecordedRequest AsWebFormsPostback(
        RecordedRequest recorded, ReplaySession session, List<string> refreshed, out bool translated)
    {
        translated = false;
        if (recorded.Body is null || !IsForm(recorded.Headers.GetValueOrDefault("Content-Type"))
            || WebFormsPostback.Prepare(recorded.Body, session.LatestForm, refreshed, out translated) is not { } body)
        {
            return recorded;
        }

        return WithBody(recorded, body);
    }

    private static RecordedRequest WithBody(RecordedRequest recorded, string body) => new()
    {
        Method = recorded.Method,
        PathAndQuery = recorded.PathAndQuery,
        Headers = recorded.Headers,
        Body = body,
        BodyBytes = recorded.BodyBytes,
        BodyTruncated = recorded.BodyTruncated,
        BodyOmitted = recorded.BodyOmitted,
        Redacted = recorded.Redacted,
    };

    /// <summary>
    /// Sends one request in a session: with the session's cookies in place of any recorded ones when
    /// <paramref name="sendCookies"/>, and takes in the cookies and fresh fields of the response.
    /// </summary>
    private async Task<ResponseSnapshot> SendWithSessionAsync(
        HttpClient client, HttpRequestMessage request, ReplaySession session, bool sendCookies, CancellationToken cancellationToken)
    {
        if (sendCookies)
        {
            // The recorded cookies are redacted and belong to another app instance anyway: send this session's own.
            request.Headers.Remove("Cookie");
            if (session.CookieHeader(request.RequestUri!) is { } cookie)
            {
                request.Headers.TryAddWithoutValidation("Cookie", cookie);
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            return Failed($"request failed: {ex.Message}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failed($"no response within {RequestTimeout.TotalMilliseconds:0} ms");
        }

        using (response)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var header in response.Headers.Concat(response.Content.Headers))
            {
                headers[header.Key] = string.Join(", ", header.Value);
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            var contentType = response.Content.Headers.ContentType;
            var body = DecodeBody(contentType, bytes);

            IEnumerable<string> setCookies = response.Headers.TryGetValues("Set-Cookie", out var values) ? values : [];
            session.Absorb(request.RequestUri!, setCookies, body, FreshFormFields, isPage: IsPage(contentType?.MediaType));
            var binary = body is null && bytes.Length > 0;

            // A document with no text to read (a scanned PDF, a workbook of charts) is compared by hash, never "equal".
            var content = binary ? SpreadsheetText.TryExtract(bytes) ?? PdfText.TryExtract(bytes) : null;
            return new ResponseSnapshot(
                (int)response.StatusCode, headers, body, null,
                binary ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) : null,
                binary ? bytes.Length : 0,
                string.IsNullOrEmpty(content) ? null : content);
        }
    }

    /// <summary>
    /// The recorded request with each redacted <see cref="FreshFormFields"/> value in a form body replaced by the
    /// session's latest value, and on a login POST the redacted user name and password replaced by
    /// <paramref name="loginUser"/>'s (ADR 0038). The recorded request itself when there is nothing to replace.
    /// </summary>
    private RecordedRequest WithFreshFields(
        RecordedRequest recorded, ReplaySession session, SignInUser? loginUser, List<string> refreshed)
    {
        if (recorded.Body is null || (FreshFormFields.Count == 0 && loginUser is null)
            || !IsForm(recorded.Headers.GetValueOrDefault("Content-Type")))
        {
            return recorded;
        }

        string? FreshValue(string name)
        {
            if (loginUser is not null && SignIn is { } profile)
            {
                if (name == profile.UserNameField)
                {
                    return loginUser.UserName;
                }

                if (name == profile.PasswordField)
                {
                    return loginUser.Password;
                }
            }

            return FreshFormFields.Contains(name) ? session.Field(name) : null;
        }

        var body = ReplaySession.RefreshForm(recorded.Body, FreshValue, refreshed);
        if (ReferenceEquals(body, recorded.Body))
        {
            return recorded;
        }

        return WithBody(recorded, body);
    }

    private static bool IsForm(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var parsed)
        && string.Equals(parsed.MediaType, "application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);

    /// <summary>Builds the request as recorded, minus connection headers and headers the recorder redacted.</summary>
    public static HttpRequestMessage BuildRequest(Uri baseAddress, RecordedRequest recorded)
    {
        var request = new HttpRequestMessage(new HttpMethod(recorded.Method), Combine(baseAddress, recorded.PathAndQuery));

        if (recorded.Body is not null)
        {
            request.Content = new ByteArrayContent(
                RequestEncoding(recorded.Headers.GetValueOrDefault("Content-Type")).GetBytes(recorded.Body));
        }

        foreach (var (name, value) in recorded.Headers)
        {
            if (NotForwarded.Contains(name) || value == RedactedValue)
            {
                continue;
            }

            if (name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
            {
                // Content headers go on the content; without a body there is nothing to describe.
                request.Content?.Headers.TryAddWithoutValidation(name, value);
            }
            else
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        return request;
    }

    /// <summary>
    /// The response body as text, or null when there is none or its content type is not text. A body sent with no
    /// content type at all is text when it is valid UTF-8 with no NUL or other control characters but tab, line breaks
    /// and form feed, as a browser would sniff it: System.Web sends a page so when the app clears the response and writes
    /// it again (Bonobo's error pages). The missing header is still a difference of its own.
    /// </summary>
    public static string? DecodeBody(MediaTypeHeaderValue? contentType, byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return null;
        }

        if (contentType is null)
        {
            return SniffedText(bytes);
        }

        return IsText(contentType.MediaType) ? CharsetEncoding(contentType.CharSet).GetString(bytes) : null;
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static string? SniffedText(byte[] bytes)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        return text.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r' or '\f')) ? null : text.TrimStart('\uFEFF');
    }

    // Same rule as the recorder's BodyCapture.IsText, so both sides keep the same bodies. Not shared as linked source:
    // Quelvo.Replay.Tests already links the recorder's capture files, and the duplicate type would not compile.
    private static bool IsText(string? mediaType)
    {
        if (string.IsNullOrEmpty(mediaType))
        {
            return false;
        }

        mediaType = mediaType.ToLowerInvariant();
        return mediaType.StartsWith("text/", StringComparison.Ordinal)
            || mediaType == "application/json"
            || mediaType.EndsWith("+json", StringComparison.Ordinal)
            || mediaType == "application/xml"
            || mediaType.EndsWith("+xml", StringComparison.Ordinal)
            || mediaType == "application/javascript"
            || mediaType == "application/x-javascript";
    }

    private static bool IsPage(string? mediaType) =>
        string.Equals(mediaType, "text/html", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mediaType, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase);

    private static Encoding RequestEncoding(string? contentType) =>
        MediaTypeHeaderValue.TryParse(contentType, out var parsed) ? CharsetEncoding(parsed.CharSet) : CharsetEncoding(null);

    private static Encoding CharsetEncoding(string? charset)
    {
        if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                return Encoding.GetEncoding(charset.Trim('"'));
            }
            catch (ArgumentException)
            {
                // Unknown charset: fall back to UTF-8, as the recorder does.
            }
        }

        return new UTF8Encoding(false);
    }

    private static Uri Combine(Uri baseAddress, string pathAndQuery)
    {
        // Keep a base path (an app under a virtual directory) instead of letting a leading slash replace it.
        return new Uri(baseAddress.AbsoluteUri.TrimEnd('/') + pathAndQuery);
    }

    private static ResponseSnapshot Failed(string error) =>
        new(0, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), null, error);
}
