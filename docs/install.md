# Installing Quelvo

> **Not published yet.** Quelvo isn't on NuGet. Until it is, run the command from source
> (`dotnet run --project src/Quelvo.Cli -- <command>`) and build the recorder with `dotnet pack src/Quelvo.Recorder.Web`.
> The steps below are for packages built that way, or handed over as `.nupkg` files.

Quelvo has two packages ([ADR 0135](decisions/0135-cli-tool-and-recorder-packages.md)):

| Package | What it is | Where it goes |
|---|---|---|
| `Quelvo.Cli` | The `quelvo` command, as a .NET tool | The machine that runs the migration and the replay |
| `Quelvo.Recorder.Web` | The recorder, an IIS module (`net48`) | The legacy app, on its IIS server |

Both have the same version number. They are published to a private GitHub Packages feed. To use it you need read
access to the packages and a GitHub personal access token (classic) with the `read:packages` scope. Add the feed once:

```sh
dotnet nuget add source https://nuget.pkg.github.com/cadamsmith/index.json --name quelvo \
  --username <your GitHub user name> --password <the token>
```

(On macOS and Linux, add `--store-password-in-clear-text`: the token is then stored unencrypted in your NuGet config.)
If you were given the `.nupkg` files instead, use `--add-source <folder>` in the commands below, as for any local
folder. Replace `0.2.0` with the version you were given.

## The `quelvo` command

You need the **.NET 10 SDK**, not just the runtime. `quelvo migrate` and `quelvo eval` run `dotnet build`, and
the migrated projects target .NET 10. With only an older or newer .NET installed, `quelvo` stops with "You must
install or update .NET to run this application".

```sh
dotnet tool install --global Quelvo.Cli --version 0.2.0
quelvo --version
quelvo scan path/to/LegacySolution
```

For one repository only, install it as a local tool instead:

```sh
dotnet new tool-manifest
dotnet tool install Quelvo.Cli --version 0.2.0
dotnet quelvo --version
```

`quelvo migrate` changes the folder you give it in place, so run it on a copy or a clean git working tree.
`quelvo llm` shows whether any request would go to an LLM; none does unless you set `QUELVO_LLM`
([what leaves the machine](llm-data.md)).

## The recorder

The recorder runs inside the legacy app under IIS (.NET Framework 4.8, integrated pipeline). The package only puts
`Quelvo.Recorder.Web.dll` in the app's `bin` folder. It does not change `Web.config`; you register it yourself.

1. Add the package to the web project: `Install-Package Quelvo.Recorder.Web -Version 0.2.0 -Source quelvo`
   (packages.config), or `<PackageReference Include="Quelvo.Recorder.Web" Version="0.2.0" />`. Or copy the DLL from
   the package's `lib/net48` folder into the deployed site's `bin`, without touching the project.
2. Register the module and choose a folder for the recording in `Web.config`:

   ```xml
   <configuration>
     <appSettings>
       <add key="Quelvo.Recorder:Directory" value="App_Data\quelvo-recording" />
     </appSettings>
     <system.webServer>
       <modules>
         <add name="QuelvoRecorder" type="Quelvo.Recorder.Web.RecordingHttpModule, Quelvo.Recorder.Web" />
       </modules>
     </system.webServer>
   </configuration>
   ```

   A relative folder is taken from the app's root. The app pool's identity needs write access to it.
3. To stop recording, remove the `modules` entry or the `Directory` setting.

Every exchange is scrubbed before it is written ([ADR 0023](decisions/0023-recorder-scrubbing-policy.md)). Cookies,
`Authorization` headers and values whose names look like secrets are always redacted. These optional appSettings
change what is kept:

| Setting | Value |
|---|---|
| `Quelvo.Recorder:KeepHeaders` | Comma-separated extra header names to keep |
| `Quelvo.Recorder:KeepFields` | Comma-separated query, form and JSON field names to keep |
| `Quelvo.Recorder:ResponseBodies` | `keep` (default) or `omit` |
| `Quelvo.Recorder:HashKey` | At least 16 characters. Session ids and user names are recorded as keyed hashes. Set the same key for replay to match recorded users; unset, a random key is used |
| `Quelvo.Recorder:PiiPattern:<name>` | A regular expression; matches are redacted |

A setting that cannot be applied switches recording off, and a recording error never fails a request: the
exchange is dropped and the error traced.

These optional appSettings limit how much is recorded ([ADR 0143](decisions/0143-recorder-off-file-and-sampling.md)).
They were added in version 0.2.0:

| Setting | Value |
|---|---|
| `Quelvo.Recorder:SampleRate` | The share of requests recorded, from `0` to `1`, such as `0.25` for about one request in four. Default `1` |
| `Quelvo.Recorder:MaxBodyBytes` | The most bytes kept of each request or response body. Longer bodies are recorded truncated. Default `1048576` (1 MiB) |
| `Quelvo.Recorder:OffFile` | The off file's path. A relative path is taken from the app's root folder. Default `App_Data/quelvo-recorder.off` |

**To stop recording without restarting the app,** create the off file, `App_Data/quelvo-recorder.off` by default. New
requests stop being recorded within 2 seconds, and exchanges still in flight are dropped. Delete the file to start
again. Changing `Web.config` also works, but it restarts the app. `MaxBodyBytes` set here replaces a value set in code.

Sampling counts requests, not users: at `0.25`, a user's sign-in may be recorded and the next page not. A sample
covers fewer routes and fewer complete flows than a full recording.

Checked under IIS Express in CI ([ADR 0144](decisions/0144-recorder-safety-checked-under-iis-express.md)): with the
off file present, with a setting it cannot apply, and with a recording folder it cannot create, the app keeps serving
and nothing is recorded. Measured on one hosted runner, the recorder added about 0.5 ms to small requests, and about
33 ms to a 2 MiB text response (12 ms without, 45 ms with, medians). Your server, traffic and response sizes will
differ: record on staging with the app's own traffic first, compare response times, and keep the off file's path at
hand before recording in production.

## Next

[Running Quelvo](run.md) walks through recording, replaying against both apps, the confidence report, and the
regression suite that keeps checking the migrated app after the legacy app is gone.
