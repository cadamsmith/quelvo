# Running Quelvo: record, replay, report, and keep checking

This guide walks through checking a migrated ASP.NET app against the legacy one it replaces. You record real traffic on
the legacy app, replay it against both apps, read the confidence report, and keep a regression suite that runs after the
legacy app is gone. It works the same way whoever did the migration: Quelvo, another tool, or people.

Install the `quelvo` command and the recorder first: see [Installing Quelvo](install.md). Everything below runs on your
machines. Nothing leaves them unless you set up an LLM ([what leaves the machine](llm-data.md)), and replay uses none.

## What you need

- **The legacy app on IIS with the recorder**, ideally on staging with realistic use ([the recorder](install.md#the-recorder)).
- **The migrated app, running** where the replaying machine can reach it.
- **The .NET 10 SDK and `quelvo`** on the machine that replays.
- **For database checks:** each app's SQL Server databases, both starting from the same data. A copy of the same
  backup is simplest. Replay resets them with database snapshots, so it needs SQL Server 2016 SP1 or later (LocalDB
  works), and a login allowed to create databases.
- **For apps with sign-in:** a test account for each user you record, with the same user name on both apps.

## 1. Record

1. Register the recorder in the legacy app's `Web.config` ([install](install.md#the-recorder)). Set
   `Quelvo.Recorder:HashKey` to a key of at least 16 characters if the app has sign-in, and keep the key: replay needs
   the same one to match recorded users to test accounts.
2. Use the app as its users do: the pages, the searches, the forms that save something, the exports. What isn't
   recorded isn't checked, and the report lists the routes the recording missed when you give it `--scan`.
3. Stop recording: create the off file (`App_Data/quelvo-recorder.off` by default), or remove the module.
4. Copy the recording folder off the server. Each request is one JSON file.

The recorder scrubs cookies, `Authorization` headers and fields whose names look like secrets before anything is
written ([ADR 0023](decisions/0023-recorder-scrubbing-policy.md)). Open a few files and check that nothing sensitive to
your app is left. Add `Quelvo.Recorder:PiiPattern:<name>` patterns for anything that is, and record again. Treat the
recording as you would the database: keep it in your own repository or storage.

## 2. Replay against both apps

Start each app on its own database copy, then:

```sh
quelvo replay recording/ \
  --legacy https://legacy.staging.example/ \
  --migrated https://migrated.staging.example/ \
  --legacy-db "Server=db;Database=Shop;Integrated Security=True;TrustServerCertificate=True" \
  --migrated-db "Server=db;Database=ShopMigrated;Integrated Security=True;TrustServerCertificate=True" \
  --out results/result.json
```

The host names and connection strings above are placeholders. Replay sends every recorded request to the legacy app,
then to the migrated app. Before each pass, it resets that app's databases to a snapshot taken at the start of the run.
It then compares the responses, and what each pass wrote to the databases.

It lists each meaningful difference under its request, then a summary. This one is from the eShopModernizing MVC replay in
quelvo-corpus CI, the legacy app against its hand migration:

```text
Requests replayed: 35   skipped: 0   with redacted input: 35   with fresh tokens: 4   without a response: 0
Database side effects: compared at the end of each pass
Differences: 0 meaningful, 38 accepted, 252 harmless
Requests with no meaningful difference: 35 of 35
Result: CLEAN
```

- **Harmless** differences are known noise that replay recognizes itself: dates, generated ids, antiforgery tokens,
  formatting that renders the same.
- **Meaningful** differences need a person: fix the migrated app, or accept the difference with a reason.
- **Exit codes:** 0 is clean, 3 means a meaningful difference is left, 1 means the run could not be done.

Options for what else to compare:

| Option | What it adds |
|---|---|
| `--accept <file>` | Known differences you accept for this app, each with a reason (below) |
| `--sign-in <file>` | Signs each recorded user in on both apps with their test account (below) |
| `--stubs <file>` | Stand-ins for the services the apps call, and the email they send; each request's calls are compared ([ADR 0053](decisions/0053-replay-side-effect-stubs.md)) |
| `--legacy-files`, `--migrated-files` | Folders each app writes to; added, changed and removed files are compared, xlsx and PDF by content ([ADR 0072](decisions/0072-replay-compares-files-written-to-disk.md)) |

### Accepting a difference

Some differences are deliberate: a header ASP.NET Core sends differently, a bundle built by another minifier. List
them in an accept file, each with a reason. The reason is printed with every difference it accepts, and the report
groups accepted differences by it:

```json
{
  "accept": [
    {
      "field": "header Vary",
      "legacy": "*Accept-Encoding",
      "reason": "IIS compresses responses and adds Vary; the migrated app's host does not compress."
    },
    {
      "field": "body*",
      "path": "/bundles/*",
      "reason": "Another minifier builds the bundles; the same source files go in."
    }
  ]
}
```

`field` and `path` are matched whole, with `*` for any run of characters. A left-out pattern matches anything.
`legacy` and `migrated` match each side's value ([ADR 0035](decisions/0035-replay-accept-file.md)). Accept only what
you would sign off on: an accepted difference doesn't make the result unclean.

### Signing in

```json
{
  "loginPath": "/Account/Login",
  "userNameField": "UserName",
  "passwordField": "Password",
  "hashKeyVariable": "QUELVO_HASH_KEY",
  "users": [
    { "userName": "test.clerk", "passwordVariable": "CLERK_PASSWORD" }
  ]
}
```

The file holds no secrets: passwords and the recorder's hash key come from the environment variables it names.
A recorded login is filled in with the test account. A session recorded already signed in is signed in first, on
each app. A sign-in counts when the app answers with a redirect and sets a cookie, as forms and cookie authentication
do; a failed one makes the result not clean ([ADR 0038](decisions/0038-replay-sign-in-per-target.md)).

## 3. Read the confidence report

```sh
quelvo scan path/to/LegacySolution --json > results/scan.json
quelvo report results/result.json --app "Shop" --format html --scan results/scan.json --out results/report.html
```

The report gives the verdict, what was replayed, every open difference, the accepted ones grouped by their reason, and
what the run doesn't cover. With `--scan`, it also lists the routes and roles the recording exercised and the ones it
missed. Without `--format html` it is Markdown. [A sample](samples/eshop-mvc-confidence-report.md), from a real run,
shows what it looks like.

`result.json` and the report hold real responses. Keep them with the recording.

## 4. Keep checking after the legacy app is gone

Save the legacy app's pass once, while it still runs:

```sh
quelvo replay recording/ --legacy https://legacy.staging.example/ \
  --legacy-db "Server=db;Database=Shop;Integrated Security=True;TrustServerCertificate=True" \
  --save-expected expected/legacy-pass.json
```

Only a good pass is saved: every request got a response and every sign-in succeeded. Keep the file outside the
recording folder ([ADR 0197](decisions/0197-replay-against-saved-expected-results.md)).

From then on the migrated app can be checked alone, against that pass:

```sh
quelvo replay recording/ --expected expected/legacy-pass.json \
  --migrated https://migrated.staging.example/ \
  --migrated-db "Server=db;Database=ShopMigrated;Integrated Security=True;TrustServerCertificate=True" \
  --accept accept.json
```

To run it as tests, on every deploy, write a test project:

```sh
quelvo replay-suite replay-suite/ --recording recording/ --expected expected/legacy-pass.json \
  --accept accept.json --migrated-db-env SHOP_DB
```

Then, in the `replay-suite` folder:

```sh
export QUELVO_MIGRATED_URL=https://migrated.staging.example/
export SHOP_DB="Server=db;Database=ShopMigrated;Integrated Security=True;TrustServerCertificate=True"
dotnet tool restore
dotnet test
```

- **One test per saved pass.** Add more recordings with more `replay-suite` runs. A test with the same `--name` is
  replaced ([ADR 0198](decisions/0198-replay-suite-as-an-xunit-project.md)).
- **No secrets in the suite.** The URL and the connection strings come from environment variables. In CI, set them
  from the pipeline's secrets.
- **The test project pins the `quelvo` version that wrote it.** `dotnet tool restore` installs that version from the
  feed you added during [install](install.md#the-quelvo-command).
- **Keep the suite folder, the recordings and the saved passes in the same layout.** The suite finds them by relative
  paths.

**Before each run, restore the migrated app's databases to the state the legacy app's were in when the pass was
saved.** That's the same backup you started both apps from. Replay resets the databases to where they are at the start
of the run, not to the saved pass's start. Data that has moved on shows up as differences. The tests run one at a
time, in the order the suite lists them, and each starts where the one before left the databases.

The eShopModernizing MVC suite runs this way in quelvo-corpus CI, on a runner where the legacy app never ran. It gave
the same result as the live replay: 35 of 35 requests, 0 meaningful, 38 accepted, 252 harmless.

## What to keep, and where

| File | Holds | Keep it |
|---|---|---|
| Recording folder | Scrubbed requests and full responses | In your own repository or storage, with access like the database's |
| Saved pass (`--save-expected`) | Full responses and the databases' end state | With the recording, outside its folder |
| `result.json`, the report, the suite's `results/` | Full responses | With the recording; `results/` is git-ignored in the suite |
| Accept file, sign-in file, stubs file | Rules and names, no secrets | With the suite, under version control |
