# 0127: Static-context replayed signed in against its own migration, with a scripted EF6 hand step

Date: 2026-12-07

## Context

After ADR 0126, synthetic-static-context builds once migrated. The local check in ADR 0126 ran without a database
and replayed only the 5 exchanges before sign-in. The step after that was a signed-in replay against SQL Server, on
the corpus CI.

The corpus CI already replays this app's recorded, signed-in session, but against two copies of the legacy app
(`replay-sign-in`, ADR 0038). No job had run quelvo's own migration of the app.

The migrated app can't reach its database without a hand step:

- `ef6-context-configuration` leaves database-first (EDMX) contexts alone, with a note to switch them to
  Microsoft.Data.SqlClient by hand (ADR 0043). Doing this with a codemod is #77, which is `proposed`, so it's the
  owner's call.
- The generated constructor reads `name=BookingsEntities` from `ConfigurationManager`. A .NET 10 app doesn't fill
  that, so the connection string `webconfig-to-appsettings` moved into appsettings.json is never read.
- The model isn't embedded. On .NET Framework, `EntityDeploy` embedded the csdl, ssdl and msl resources that the
  connection string names. `sdk-style-conversion` drops that item type with a note. A local publish had no manifest
  resources at all.

## Decision

- **A new job in quelvo-corpus, `replay-migrated`.** It leaves `replay-sign-in` as it is: legacy against legacy is
  the noise floor. The job does this:
  1. Checks out quelvo pinned at 2595b49, the commit for ADR 0126.
  2. Runs `quelvo migrate` on a copy of the app.
  3. Runs the hand step below.
  4. Publishes the web project in Release.
  5. Replays the recorded session against legacy on IIS Express and the migrated app on Kestrel. Each side has its
     own LocalDB instance with the seed scripts loaded.
  6. Replays it twice, as `replay-sign-in.ps1` does: once with the recording's own login filled in, and once starting
     after the login, so replay signs in first.
- **The hand step is a script, `synthetic/static-context-app/ef6-hand-step.cs`, and is idempotent.** It does only
  what the `ef6-context-configuration` note asks, plus the embedding:
  1. **Embeds the model.** It splits `BookingsModel.edmx` into `.csdl`, `.ssdl` and `.msl` and embeds them under
     the names the connection string uses (`Data.BookingsModel.*`).
  2. **Moves the provider.** The SSDL `Provider` and the connection strings' `provider=` become
     `Microsoft.Data.SqlClient`.
  3. **Adds a partial `BookingsEntities` file.** It has an `IConfiguration` constructor and
     `[DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]`. Autofac picks that constructor, and the generated
     context file isn't edited.

  Nothing else in quelvo's output is changed by hand.
- **The migrated app runs under its own environment name, `Replay`.** The migrated Program.cs marks the sign-in
  cookie Secure in Production and Staging, following the transforms' `requireSSL`. The legacy side has `requireSSL`
  turned off, as in `replay-sign-in.ps1`. The connection string comes from `ConnectionStrings__BookingsEntities`,
  with `TrustServerCertificate=True` because Microsoft.Data.SqlClient encrypts by default.
- **Differences are reported, not failed on.** The job fails only in these cases:
  - replay can't run;
  - a sign-in fails;
  - the calendar page isn't the signed-in page on either side.

  An accept file with reasons (ADR 0035) comes once the differences below have been worked through.

## Consequences

The first run is corpus run 47896144480, from quelvo-corpus PR #44.

- **The migrated app runs end to end against SQL Server.** The hand step works, so `/Home/Ping` reads the 4 seeded
  rooms. Sign-ins succeed on both sides in both runs.
- **No status code differs** (14 of 14 exchanges recorded, 8 of 8 scripted).
- **The database ends in the same state.** The only database difference is `AppUser.LastSignInOn`, which is a
  timestamp and classed harmless.
- **No exchange is free of meaningful differences:** 77 in the recorded run (76 harmless) and 40 in the scripted run
  (42 harmless). Grouped, from the recorded run:
  - **JSON dates.** `/Bookings/Availability` sends `"2030-03-06T10:00:00"` where MVC 5's `Json()` sent
    `"\/Date(1899021600000)\/"` (6 values). The `global-asax-program` note already names this, but nothing changes it
    yet. It's the one difference a client reads as data. The app's script handles both forms, but another client
    may not.
  - **Response headers.**
    - `Cache-Control`, `Pragma` and `Vary` (32 together).
    - `Content-Type` charset, or none on a redirect (6).
    - `X-Frame-Options: SAMEORIGIN` is missing on the 4 signed-in pages (calendar twice, Members, Admin). Legacy sent
      it, so this one is about security.
    - `Accept-Ranges` on a bundle (1).
  - **Redirects.** These were known from ADR 0123.
    - The `Location` is absolute, with upper-case escapes (2).
    - The "Object moved" body is gone (4 body differences, with the 404 page's body).
  - **Cookies.**
    - The antiforgery cookie has a new name and `samesite=strict` (2).
    - The sign-in cookie has `samesite=lax` (1), as ADR 0124 found.
  - **Markup** (19 body lines).
    - Bundle `?v=` hashes on every page.
    - Client validation attributes on the sign-in form. This was known; the `webconfig-to-appsettings` note names it.
    - Bundle minification whitespace.
- These groups are what the next slices take on, each with the cheapest lever:
  - JSON dates and `X-Frame-Options` first, as they change what a client gets;
  - then header noise that replay could class as harmless;
  - then accepted differences, each with a reason.
- The job runs on every corpus push that touches `synthetic/`. It costs one more Windows job.
- The quelvo pin has to move forward by hand when a codemod change should show up in this job.
