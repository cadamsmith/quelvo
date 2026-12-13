# Case sensitivity on Linux

## Detect

- The target is Linux or containers.
- Mixed-case references to files and URLs in views, CSS, JavaScript and code (`~/Content/Site.css` versus `content/site.css`).
- Other Windows-only assumptions in the same code: registry, COM interop, WMI, event log, UNC paths, backslash path separators.

## Steps

1. Pick one convention for file and folder names and make references match it exactly.
2. Replace hard-coded `\` separators with `Path.Combine`.
3. Find Windows-only APIs and replace them or isolate them behind an interface.
4. Run the test and replay suites on Linux, not only on a Windows dev machine.

## Gotchas

- Routes and files become **case-sensitive on Linux**. Everything works on Windows and macOS dev machines and fails only in the container.
- Backslashes show up earlier, on macOS too: a log4net `<file value="logFiles\myapp.log" />` writes one file named
  `logFiles\myapp.log`. Check config files (log4net, NLog), not only code.
- Names that differ only in case are common and invisible on Windows: `~/Content/site.css` for `Site.css`, a
  `ConfigFile = "log4net.xml"` attribute for `log4Net.xml`.
- Static files and view lookups by path are affected; routing itself still matches case-insensitively, but links generated or typed with different casing to *files* fail.
- Database collation is separate: SQL Server stays case-insensitive unless configured otherwise.
- UNC file shares need a mount; Windows authentication needs a different setup.

## Verify

- Run replay against the migrated app on Linux; casing problems show up as 404s.
- Add a CI job that builds and tests on `ubuntu-latest` (already the default in this repo).
