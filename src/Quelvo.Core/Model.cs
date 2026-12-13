namespace Quelvo.Core;

/// <summary>How much a finding is expected to cost the migration. Ordered: higher is worse.</summary>
public enum Severity
{
    Info = 0,
    Low = 1,
    Medium = 2,
    High = 3,
}

public enum ProjectFormat
{
    Unknown = 0,
    OldStyle,
    SdkStyle,
}

/// <summary>A NuGet package a project depends on, and where we learned about it.</summary>
public sealed record PackageInfo(string Id, string Version, string Source);

/// <summary>How big a project is. A rough input for effort: counts, not quality.</summary>
public sealed record ProjectSize(
    int SourceFiles,
    int SourceLines,
    int Views,
    int Controllers,
    int Actions,
    int LargestControllerLines);

public sealed record ProjectInfo(
    string Name,
    string Path,
    string Language,
    ProjectFormat Format,
    IReadOnlyList<string> TargetFrameworks,
    IReadOnlyList<PackageInfo> Packages)
{
    /// <summary>Filled in by the size analyzer; null when it has not run or the language is not supported.</summary>
    public ProjectSize? Size { get; init; }

    /// <summary>
    /// The projects this one references through <c>&lt;ProjectReference&gt;</c>, as paths relative to the scanned root,
    /// in file order. A reference that cannot be resolved (it uses an MSBuild property) is kept as written.
    /// Empty in older scan files.
    /// </summary>
    public IReadOnlyList<string> ProjectReferences { get; init; } = [];
}

/// <summary>Everything found under a scanned root. Paths are relative to <see cref="RootPath"/>.</summary>
public sealed record Inventory(
    string RootPath,
    IReadOnlyList<string> Solutions,
    IReadOnlyList<ProjectInfo> Projects);

/// <summary>One thing the analysis noticed: a blocker, a legacy pattern, or a note.</summary>
public sealed record Finding(
    string RuleId,
    Severity Severity,
    string Title,
    string Message,
    string? ProjectPath = null,
    string? Location = null,
    int Count = 1);

/// <summary>
/// One controller action found in the source (ADR 0067). <paramref name="Verbs"/> is empty when any verb reaches it.
/// <paramref name="Route"/> is the attribute route (with any <c>RoutePrefix</c>), or null when the action is reached by
/// the conventional route. <paramref name="Roles"/> are the roles an <c>[Authorize]</c> on the action or its controller
/// asks for; <paramref name="RequiresSignIn"/> is true for any <c>[Authorize]</c> not lifted by <c>[AllowAnonymous]</c>.
/// </summary>
public sealed record ActionInfo(
    string Project,
    string Controller,
    string Action,
    bool IsApi,
    IReadOnlyList<string> Verbs,
    string? Route,
    IReadOnlyList<string> Roles,
    bool RequiresSignIn);

public sealed record ScanResult(Inventory Inventory, IReadOnlyList<Finding> Findings)
{
    /// <summary>Every action in the C# projects, for route coverage in the confidence report. Empty in older scan files.</summary>
    public IReadOnlyList<ActionInfo> Actions { get; init; } = [];

    /// <summary>The relative size of the migration (ADR 0141). Null in older scan files.</summary>
    public EffortEstimate? Effort { get; init; }
}

/// <summary>
/// A relative size band (ADR 0141): where an app or project falls against Quelvo's reference apps. Not hours, not days,
/// and not a price tier. Uncalibrated until logged engagement hours exist.
/// </summary>
public enum EffortBand
{
    S = 0,
    M,
    L,
    XL,
}

/// <summary>
/// One project's share of the estimate. <see cref="FindingPoints"/> come from its findings by severity and count;
/// <see cref="SizePoints"/> from its source lines, on a log scale.
/// </summary>
public sealed record ProjectEffort(string ProjectPath, int FindingPoints, int SizePoints, int Points, EffortBand Band);

/// <summary>
/// The relative size of a migration (ADR 0141): points summed over the projects, and a band. <see cref="Note"/> says
/// what the band is not; every place that shows the band shows it too.
/// </summary>
public sealed record EffortEstimate(int Points, EffortBand Band, IReadOnlyList<ProjectEffort> Projects)
{
    public const string Meaning =
        "Relative size against Quelvo's reference apps, uncalibrated: not hours, not days, not a price tier.";

    public string Note { get; init; } = Meaning;
}

public sealed record MigrationStep(int Order, string ProjectPath, string Description);

/// <summary>Per-project migration steps, in the order they should run (dependencies first).</summary>
public sealed record MigrationPlan(IReadOnlyList<MigrationStep> Steps);

/// <summary>The outcome of one agent/eval run. This is what the eval harness scores.</summary>
public sealed record RunResult(
    string Name,
    bool Built,
    bool TestsPassed,
    bool ReplayClean,
    decimal CostUsd,
    int Steps,
    string? FailureReason = null)
{
    public bool Succeeded => Built && TestsPassed && ReplayClean;

    /// <summary>
    /// The checks this run did not do, e.g. "tests" or "replay" (ADR 0074). The flag for a check not run stays false:
    /// a check that did not run never counts as passed.
    /// </summary>
    public IReadOnlyList<string> NotRun { get; init; } = [];

    /// <summary>
    /// The distinct build errors, paths relative to the app folder. MSBuild skips a project whose reference failed, so
    /// this is a lower bound on what is left to fix, not the full count; <see cref="Hidden"/> measures the rest.
    /// </summary>
    public IReadOnlyList<BuildError> BuildErrors { get; init; } = [];

    /// <summary>
    /// What <c>dotnet test</c> reported after a clean build (ADR 0147), or null when no tests ran: the app did not build, it
    /// has no tests, or none could be run.
    /// </summary>
    public TestCounts? Tests { get; init; }

    /// <summary>
    /// The errors in projects <c>dotnet build</c> skipped because a reference failed, from compiling them anyway
    /// (ADR 0199). A measurement only: it never decides whether the entry built. Null when the build succeeded or it
    /// was not measured.
    /// </summary>
    public HiddenCompile? Hidden { get; init; }

    /// <summary>Changes the build → fix loop made after the codemods, one line each: fixer, project, what changed (ADR 0146).</summary>
    public IReadOnlyList<string> BuildFixes { get; init; } = [];

    /// <summary>
    /// Packages restore could only take as a .NET Framework build (NU1701), as <c>Id Version (project)</c>: the build may
    /// pass while they fail when the app runs (ADR 0185).
    /// </summary>
    public IReadOnlyList<string> FrameworkPackages { get; init; } = [];

    /// <summary>Codemods that threw or were not idempotent on this run.</summary>
    public int CodemodFailures { get; init; }

    /// <summary>Files the codemods changed that could not be written.</summary>
    public int UnwrittenFiles { get; init; }
}

/// <summary>
/// The test results of one run, summed over the app's solutions from <c>dotnet test</c>'s TRX files (ADR 0147).
/// <paramref name="Executed"/> excludes skipped tests; <paramref name="Failed"/> also counts errors, timeouts and aborts;
/// <paramref name="FailedTests"/> names them, in order.
/// </summary>
public sealed record TestCounts(int Total, int Executed, int Passed, int Failed, IReadOnlyList<string> FailedTests);

/// <summary>
/// One error from a build. <paramref name="Project"/> and <paramref name="File"/> are relative to the app folder, or null
/// when MSBuild gave none.
/// </summary>
public sealed record BuildError(string Code, string? Project, string? File, int? Line, string Message);

/// <summary>
/// What compiling the projects behind a failed one found (ADR 0199): the errors <c>dotnet build</c> didn't show, grouped
/// by code and message, and how well this compiler agreed with <c>dotnet build</c> on the projects it did compile.
/// </summary>
/// <param name="Projects">Projects behind a failed one: compiled here, never by <c>dotnet build</c>.</param>
/// <param name="Groups">The errors <c>dotnet build</c> didn't show, by code and message, most first.</param>
/// <param name="CheckedErrors">C# errors <c>dotnet build</c> reported in the failed projects.</param>
/// <param name="MatchedErrors">How many of <paramref name="CheckedErrors"/> this compiler also found.</param>
/// <param name="ExtraErrors">Errors in the failed projects that <c>dotnet build</c> didn't report: method bodies <c>csc</c> skipped.</param>
public sealed record HiddenCompile(int Projects, IReadOnlyList<HiddenErrorGroup> Groups, int CheckedErrors, int MatchedErrors, int ExtraErrors)
{
    /// <summary>Projects the workspace could not load or compile, with why. Their errors are not counted.</summary>
    public IReadOnlyList<string> NotLoaded { get; init; } = [];

    /// <summary>
    /// The CS7069 errors ("claims it is defined in 'System.Web'") in the compiled projects, failed and hidden, counted by
    /// the reference they come through: the package, <c>lib/</c> assembly or project whose member names a System.Web type.
    /// </summary>
    public IReadOnlyList<SystemWebReference> SystemWebReferences { get; init; } = [];

    /// <summary>
    /// The CS0012 errors ("defined in an assembly that is not referenced") counted the same way: the compiled reference
    /// whose member names a type from an assembly that isn't there, such as a vendor DLL built on MVC 5 (ADR 0213).
    /// </summary>
    public IReadOnlyList<SystemWebReference> UnreferencedAssemblyReferences { get; init; } = [];

    /// <summary>Every error in <see cref="Groups"/>.</summary>
    public int Total => Groups.Sum(g => g.Count);
}

/// <summary>Hidden errors with one code and message (ADR 0199): how many, and how many of them are in test projects.</summary>
public sealed record SystemWebReference(string Reference, int Errors);

public sealed record HiddenErrorGroup(string Code, string Message, int Count, int InTests);

