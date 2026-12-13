# 0142. Scan rule for UNC path literals

## Context

`docs/migration-knowledge.md` lists UNC file paths among the Windows-only shapes, and it was the last pattern left on
Milestone 2's (#3) "more package rules and legacy patterns" line after ADR 0138, 0140 and 0141.

Checked on macOS with the .NET 10.0.405 SDK, 2026-12-09: a UNC path is not a share off Windows.
`Path.IsPathRooted(@"\\fileserver\reports\daily.csv")` is false, `Path.GetFullPath` puts it under the current folder,
and `File.WriteAllText` on it silently creates a local file named `\\fileserver\reports\daily.csv`. Nothing throws.

The corpus (quelvo-corpus 67e2822) has no UNC path literals. Its one string that starts with two backslashes is a JSON
escape, `Replace("\\", "\\\\")`, in the synthetic read-only API.

## Decision

QV2025 (Medium) counts C# string literals whose value starts with `\\server\share`, one finding per project:

- **Every string form:** regular (`"\\\\server\\share"`), verbatim (`@"\\server\share"`), and the first text of an
  interpolated string (`$@"\\server\share\{x}"`). The match is on the literal's value, so the escaping doesn't matter.
- **Not matched:** device paths (`\\.\pipe\...`, `\\?\C:\...`), a literal that is only backslashes, local paths,
  URLs, and a server name that comes from an interpolation hole (`$@"\\{server}\share"`).
- **Medium,** like the other Windows-only APIs (ADR 0138): on Windows the path works if the new app's identity can
  reach the share; on Linux the share has to be mounted and the path configured.
- **No server or share names in findings.** Like `Web.config` values, they can be internal host names; the finding
  carries the count and the first file and line only.

## Consequences

- Corpus findings are unchanged (31, 34 and 94); the fixture `UncPaths` checks both sides.
- UNC paths in `Web.config` and other config files are not read: config values never go into findings. Views are not
  scanned for them, and a regex literal such as `@"\\w\s"` would be a false positive.
- This was the last pattern on the checklist line; the line can be ticked.

## Date

2026-12-09
