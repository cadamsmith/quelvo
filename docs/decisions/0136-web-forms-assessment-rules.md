# 0136. Web Forms assessment rules beyond the page count

## Context

Milestone 2 (#3) asks for "Web Forms assessment rules beyond the page count (server controls, ViewState use,
UpdatePanels, data-source controls, user controls, master pages)". Until now `quelvo scan` counted `.aspx` pages with
code-behind (QV3003) and `.aspx` views without it (QV3002), and nothing else about a Web Forms app. Two apps with seven
pages each can differ by weeks of work: one binds a `SqlDataSource` and swaps `UpdatePanel`s, the other shows labels.

## Decision

Six rules, placed by what they read, as the rule-ID ranges already split it (docs/architecture.md):

| Rule | Severity | What is counted | Where |
| --- | --- | --- | --- |
| QV2012 | Low | `asp:` tags with `runat="server"`, listed by kind ("By kind: Label 19, TextBox 13, ...") | markup |
| QV2013 | Medium | `ViewState[...]` (also `this.`/`Page.ViewState`): Roslyn element access in C#, text in markup | code |
| QV2014 | High | `asp:UpdatePanel` | markup |
| QV2015 | High | `asp:SqlDataSource`, `ObjectDataSource`, `EntityDataSource`, `LinqDataSource`, `XmlDataSource`, `AccessDataSource`, `SiteMapDataSource` | markup |
| QV3004 | Medium | `.ascx` files with code-behind (user controls) | file names |
| QV3005 | Low | `.master` files with code-behind (master pages) | file names |

- **A server control is an `asp:` tag with `runat="server"`.** Child elements without it (`BoundField`, `ListItem`,
  `Parameter`, `ScriptReference`) are settings of their parent, not controls to rewrite: on the first run over the
  corpus they were 13 of eShop's 74 matches and 31 of the synthetic Web Forms app's 143. `Content` and
  `ContentPlaceHolder` are not counted either: they are master-page plumbing (QV3005), and MVC views on the Web Forms
  view engine use `asp:Content` too. `<form runat="server">` and `<head runat="server">` are on every page and say
  nothing, so they are not counted. Third-party and user-control tags (`<telerik:...>`, `<uc:...>`) are not counted
  here; user controls are QV3004, and control suites are left for a rule of their own when an app shows one.
- **Kinds are listed by name and count only**, no attribute values, as `Web.config` rules give names and counts
  (QV4003). Tag names are matched ignoring case, as ASP.NET does; the first spelling seen names the kind.
- **Server-side comments (`<%-- --%>`) are blanked before any view pattern runs**, keeping line breaks so line numbers
  stay right. What they hold never runs. HTML comments (`<!-- -->`) are not blanked: a server control inside one still
  runs. This applies to every view rule, old ones included; on the corpus it changed no existing finding.
- **UpdatePanels and data-source controls are High.** The Web Forms recipe lists both as "not met yet": no rewrite
  path is written down, so each is a blocker until one is. ViewState in code is Medium: it is a known trap (state that
  silently stops crossing the postback), with a known fix. The server-control count and master pages are Low: they size
  the work, and the recipe maps each.
- **User controls and master pages count only with code-behind**, the same test as QV3003. Without one they are MVC
  partials and layouts on the Web Forms view engine, which QV3002 already covers.
- **File patterns ignore case on every OS.** `Site.Master` is the usual name, and `*.master` on Linux matched only
  lower case. `AnalysisContext.EnumerateFiles` now matches case-insensitively everywhere (Win32 wildcard rules kept).
  macOS already matched ignoring case, so the corpus check below says nothing about this; on Linux it can only add
  files whose extension is in another case. The `Site.Master` test is the check, on the Linux CI job.

## Consequences

- On the corpus (quelvo-corpus at 67e2822):
  - eShop's Web Forms app: 61 server controls, 1 user control, 2 master pages, no ViewState in code, no UpdatePanel or
    data-source control.
  - The synthetic Web Forms app: 112 server controls, 20 ViewState uses, 2 UpdatePanels, 1 data-source control,
    1 user control, 1 master page.
  - NuGet Gallery's Dynamic Data admin area: 139 server controls, 27 user controls, 5 UpdatePanels, 1 master page.
- Existing rules give the same findings on the corpus as before (checked on macOS: this covers the comment blanking,
  not the casing change).
- The eval runner does not score scan findings (the wide-tier check only reports them), so the baseline does not move.
- Not done: Web Forms written with inline `<script runat="server">` and no code-behind still counts as view-engine
  views (QV3002); third-party control suites; a rough effort estimate from these counts (its own checklist line).

## Date

2026-12-08
