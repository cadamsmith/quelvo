# 0224: ASP.NET Dynamic Data is not migrated; it is kept out of the build and reported

Date: 2026-12-13

## Context

`System.Web.UI` is the largest cause in the common-shapes bar (ADR 0201): 386 errors in 5 apps. 157 of them were NuGet
Gallery's `Areas/Admin/DynamicData` folder.

That folder is ASP.NET Dynamic Data (2008): a generic database admin that reads the EF model at runtime. It has 6
`.aspx` pages, 27 `.ascx` controls (page, entity, field and filter templates) and a `DynamicDataManager` that
`AdminAreaRegistration` calls when the `AdminPanelDatabaseAccessEnabled` setting is on.

- **No successor.** Microsoft didn't carry Dynamic Data to ASP.NET Core. Its .NET Framework source is MIT licensed
  ([microsoft/referencesource](https://github.com/microsoft/referencesource)), but it is built on Web Forms' page and
  control model, which ASP.NET Core does not have, so it cannot be ported on its own.
- **One community port exists.** `Core.AspNet.Web.DynamicData`, built on a port of Web Forms itself, was checked on
  2026-12-13. It is two weeks old, its source repository returns 404, and it lacks the foreign-key and children
  templates NuGet's admin uses (#51).
- **Visitors never see it.** It is an internal admin, so recordings of public traffic don't reach it. Replay has
  nothing to compare it against.

The options were:
1. report it and leave it unmigrated;
2. generate Razor Pages for each entity from the model;
3. write a generic runtime admin;
4. leave it to the agent.

## Decision

Decided by the owner (option 1, "do 1"). Option 2 stays the upgrade path if users ask for it.

- **A Dynamic Data folder** is a folder with a `PageTemplates` subfolder of `.aspx` pages and a `FieldTemplates`
  subfolder of `.ascx` controls. Dynamic Data requires that layout wherever `DynamicDataFolderVirtualPath` points.
  `DynamicDataFolders` finds it, and the scan, the codemod and later Web Forms measures all use it, so they agree.
- **The `dynamic-data-not-migrated` project codemod**, run right after `unused-package-drop`:
  - **Keeps the folder out of the build:** `Compile`, `Content` and `None` removes in the project file. The files are
    **not deleted**: they stay as the spec for whoever rebuilds the admin.
  - **Drops a `using`** of a namespace declared only inside the folder.
  - **Comments out a registration call.** A statement that calls a type declared only there, such as
    `DynamicDataManager.Register(...)`, becomes a `// Quelvo: not migrated, ASP.NET Dynamic Data (ADR 0224): ...`
    comment, with a note.
    - **Only when it is alone on its lines inside a `{ }` block.** In a braceless `if`/`else`/loop body, or on a line
      shared with other code, a comment would silently change what runs. There the call is left to fail to compile,
      with a note.
    - **A type counts only in a file that imports its namespace or is in it,** so a same-named local elsewhere is never
      touched.
  - **Leaves any other use to fail to compile, with a note.** That includes the Visual Studio template's registration
    in `Global.asax`, which uses the framework's own types; no eval app has that shape.
- **`package-map` drops the Dynamic Data providers:** `Microsoft.AspNet.DynamicData.EFProvider`,
  `DynamicData.EFCodeFirstProvider` and its `NuGet.StrongName` fork.
- **Scan rule QV3008** (High, "ASP.NET Dynamic Data → not migrated") reports each folder once, with its template
  count, so the effort estimate (ADR 0141) still counts rebuilding the admin. The Web Forms rules (QV3002 to QV3005,
  and the view and code patterns such as QV2012 to QV2015) skip the folder's files, so the scan doesn't ask for them to
  be rewritten.
- **The confidence report lists it**, by folder and template count, in "What this report does not cover", in both Markdown and HTML, from the scan's
  findings in a fixed set of not-migrated rules. Only QV3008 is in the set: WCF hosting is not, without the owner.
- **`Core.AspNet.Web.DynamicData` is not named** in the scan or the report until #51 is re-checked.

## Consequences

- **Bar:** 211 causes and 8,174 errors → 208 and 7,928. `System.Web.UI` 386 → 232.
- **NuGet Gallery:** errors behind failed projects 2,689 → 2,117, with no new error. Its .NET Framework-only
  packages 63 → 60.
- **Eval:** 0 regressions; baseline regenerated. The only new errors in the run are SmartStoreNET's 5 CS0102 duplicate
  view classes, which come and go between runs (ADR 0222). This baseline has them; the last one didn't.
- **A migrated NuGet Gallery has no `/Admin/Database` pages.** The `AdminPanelDatabaseAccessEnabled` setting now does
  nothing. The migrate notes and the report say so.
- **Later codemods still rewrite the excluded files.** They don't know the folder is out of the build. The files stay
  readable as a spec, but are no longer byte-for-byte the legacy ones.
