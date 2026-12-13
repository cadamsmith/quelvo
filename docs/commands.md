# The `quelvo` commands

Every command in detail, with the decision record behind each option. For the end-to-end walkthrough (record, replay,
report, keep checking) see [run.md](run.md).

`scan <path>` finds solutions and projects, classifies each project as old-style or SDK-style,
reads target frameworks and NuGet packages, measures each project (lines, views, controllers, actions), and flags
known migration blockers from packages, code, views, file types and `Web.config`.

`migrate <path>` runs every codemod over the folder, in pipeline order, and rewrites it in place: only the files that
change, each in the encoding it was read in. Binary files and restored `packages/` folders are left alone. It lists the
changed files and every note a codemod left for a person. `--dry-run` writes nothing, and `--json` writes the result as
JSON ([ADR 0048](decisions/0048-migrate-runs-codemods-in-place.md)). `--build` then builds the folder, fixes the
restore errors a deterministic fixer can ([ADR 0146](decisions/0146-build-fix-loop-deterministic-fixers-first.md)),
runs the tests of a clean build, and lists what is left; it exits 0 only when the folder builds and its tests pass
([ADR 0149](decisions/0149-migrate-build-runs-the-loop.md)). Replay is still a separate step.

`replay <recording> --legacy <url> --migrated <url>` sends a recording to two running apps and diffs the responses.
With `--legacy-db`/`--migrated-db` connection strings it also resets their SQL Server databases to a snapshot before each
pass and compares what each pass wrote. `--out` writes the full result as JSON. `--accept <file>` names known
differences that are accepted for this app, each with a reason ([ADR 0035](decisions/0035-replay-accept-file.md)).
`--sign-in <file>` names the login form and a test account per recorded user, so each target is signed in as the
recording was; passwords and the recorder's hash key come from environment variables
([ADR 0038](decisions/0038-replay-sign-in-per-target.md)).
`--stubs <file>` runs stand-ins for what the apps call while they handle a request: an HTTP stub that answers from canned
routes (a roles service, a layout service, an error log, a central sign-on ticket check) and an SMTP stub that delivers
nothing. Both apps are configured to call them, and each request's calls are compared between the two
([ADR 0053](decisions/0053-replay-side-effect-stubs.md)). A route can also match a SOAP call's operation
(`"soapAction"`), so each operation of a WCF service gets its own answer at one address
([ADR 0175](decisions/0175-stub-routes-match-soap-actions.md)).
`--legacy-files`/`--migrated-files` name folders each app writes to (exports, uploads); what each pass added, changed or
removed there is compared, text as text and xlsx and PDF by content
([ADR 0072](decisions/0072-replay-compares-files-written-to-disk.md)).
`--save-expected <file>` saves the legacy app's pass (its responses, databases' end state, files written and stub
calls) as expected results; without `--migrated`, only the legacy app is replayed. A later run takes
`--expected <file>` in place of `--legacy`: the migrated app alone is replayed and compared against the saved pass, the
start of a regression suite that runs after the legacy app is gone
([ADR 0197](decisions/0197-replay-against-saved-expected-results.md)). The file holds full responses, like a
recording: keep it with the recording, outside the recording folder.
`replay-suite <folder> --recording <dir> --expected <file>` writes an xUnit project that replays the migrated app against
each saved pass, one test per pass, to run with `dotnet test` on every deploy; the app's URL and database connection
strings come from environment variables ([ADR 0198](decisions/0198-replay-suite-as-an-xunit-project.md)).
Exit code 0 is clean, 3 is not clean, 1 is a run that could not be done
([ADR 0029](decisions/0029-replay-command.md)).

`stubs <file>` runs the same stubs on their own until stopped, printing each call, for recording an app whose services
do not exist ([ADR 0054](decisions/0054-stubs-command-and-encoded-origin.md)).

`report <result.json> --app <name>` turns the JSON written by `replay --out` into the migration confidence report, in
Markdown or, with `--format html`, as one self-contained HTML file styled like the website
([ADR 0068](decisions/0068-confidence-report-as-html.md)): the verdict, what was replayed, every open difference, the accepted ones grouped by their reason, the harmless
ones counted by field, and what the run does not cover. `--out` writes it to a file, `--date` sets its date
([ADR 0040](decisions/0040-report-from-one-replay-result.md)).

`eval <manifest> --corpus <clone>` takes each corpus entry out of a local quelvo-corpus clone at its pinned commit,
runs every codemod, builds it, and scores it against the manifest's expected outcome. Tests and replay are not run yet
and never count as passed ([ADR 0074](decisions/0074-first-eval-runner-codemods-then-build.md)). After a failed
build it also compiles, with Roslyn, the projects MSBuild skipped behind a failed one, and reports those errors
separately, as a measurement of what is left ([ADR 0199](decisions/0199-eval-compiles-projects-behind-a-failed-one.md)).
