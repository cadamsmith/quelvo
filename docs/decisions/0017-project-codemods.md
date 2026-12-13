# 0017: Codemods that need a whole project take a snapshot of it

Date: 2026-11-25

## Context

`ICodemod` takes one file and returns it rewritten. That fits every codemod built so far (#26 ranks 1, 2, 3 and 5).
It does not fit converting an old-style project to SDK-style (#26 rank 4), which the eShop hand migrations showed
needs more than the project file:

- **Compile globbing.** Old-style projects list every `<Compile>` item; SDK-style projects compile every `*.cs` on
  disk. A file on disk that the old project left out would start compiling, silently. Emitting `<Compile Remove>` for
  those needs the folder's file list.
- **`packages.config`.** When the project file has no `<PackageReference>` items, the package list is in
  `packages.config` (eShop Web Forms), which is then deleted. When it has them, `packages.config` is stale and is
  only deleted (eShop MVC log entry 21).
- **`Properties/AssemblyInfo.cs`.** If it exists, the converted project needs `GenerateAssemblyInfo=false`
  (eShop MVC log entry 1).

Issue #2 says the scaffold's interfaces are guesses for the hand migration to correct.

## Decision

- A second interface, `IProjectCodemod`, next to `ICodemod`. It takes a `ProjectSnapshot`: the project file's path and
  every file under the project folder (path → text). It returns `ProjectChanges`: files to write, files to delete
  (mapped to null), and notes for a person.
- It stays pure: the caller reads the snapshot and applies the changes, so tests run on in-memory folders and the
  same rules hold as for `ICodemod` (idempotent, before/after fixtures, here as folders).
- `ICodemod` is unchanged. A codemod uses `IProjectCodemod` only when it needs another file than the one it rewrites.

## Consequences

- The SDK-style conversion can be built and tested without touching disk.
- Notes give a project codemod a way to say what it could not decide (a custom MSBuild target it kept, files it
  excluded from compilation), for the report. `ICodemod` has no such channel; QV2008 shows the workaround there
  (a scan rule with the same detection).
- Nothing reads snapshots from disk yet; that comes with the orchestrator (`quelvo migrate`, issue #2).
- Update, 2026-12-06: a snapshot also carries read-only snapshots of the projects it references
  (`ProjectSnapshot.References`, [ADR 0078](0078-binaryformatter-compat-codemod.md)). A project codemod still changes
  only its own project.
- Update, 2026-12-06: a project codemod can also move files (`ProjectChanges.Moves`), which the pipeline reports and
  `SourceTree.Write` copies byte for byte, binary files included
  ([ADR 0081](0081-static-files-to-wwwroot-and-gone-namespace-usings.md)).
