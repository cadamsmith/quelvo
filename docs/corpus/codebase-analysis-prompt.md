# Codebase analysis prompt

Paste into a fresh Claude session along with one zipped codebase. One session per codebase; save each JSON summary, then aggregate them in a final session.

Rules for which codebases may be analyzed, and how, are in [../corpus.md](../corpus.md#studying-real-world-legacy-shapes). The prompt below is kept verbatim; change it deliberately.

````markdown
You are analyzing a legacy .NET codebase (attached as a zip) to document its
"shape": architecture, tech stack, patterns, and migration blockers. The goal
is a structural profile I can use to build synthetic look-alike apps for
testing a .NET Framework → modern .NET migration tool.

## Ground rules
- Read-only analysis. Do not build, run, or modify the code.
- Do not reproduce source code. Describe patterns in your own words; a short
  illustrative snippet (≤5 lines, with identifiers genericized) is OK only when
  a pattern can't be described otherwise.
- Redact all secrets and personal data: connection strings, passwords, API
  keys, machine keys, server names, IPs, emails, names, and any customer or
  user records. Write [REDACTED] and note only that the item exists.
- Refer to the business domain generically (e.g. "order tracking app"),
  not by internal names.
- If something can't be determined, say "unknown". Don't guess.

## Method
1. Extract the zip into its own empty directory.
2. Inventory first: list every .sln, .csproj/.vbproj, packages.config,
   web.config/app.config, global.asax, .svc, .aspx/.ascx, .cshtml, bundle
   config, package.json, build/CI files, SQL/migration files, and test projects.
   Count files and lines of code by language.
3. Then answer the questions below, citing file paths (not contents) as
   evidence.

## Questions

### 1. Overview
- What kind of app is this (internal tool, public site, API, batch job)?
- How many solutions and projects are there, and what kind is each (web, class library, console, service, test)?
- What is the size by language (C#, VB.NET, JS, SQL, other)?
- Which target framework version(s) does each project use?
- Are the project files old-style or SDK-style?
- Roughly how old is the code (earliest framework or package versions, dated comments)?

### 2. Architecture
- What is the overall structure (monolith, layered/n-tier, multiple apps sharing libraries)?
- How do the projects depend on each other? Draw a text diagram.
- Where does business logic live: code-behind, controllers, services, stored procedures?
- Is there dependency injection? If so, which container (Unity, Autofac, Ninject, none)?
- Are there background jobs, Windows services, scheduled tasks, or queues?

### 3. Web framework and legacy patterns
- Which web framework is used: Web Forms, MVC (which version), Web API, WCF, ASMX, or a mix?
- How often does each of these appear, and where?
  - HttpContext.Current, Session, Application state, Cache
  - HttpModules and HttpHandlers, and Global.asax events
  - ViewState, UpdatePanels, server controls, and third-party control suites (Telerik, DevExpress, Infragistics)
  - System.Web references in non-web class libraries
  - Static or singleton state, and the use of AppDomain, Remoting, or reflection-heavy code
- What other Windows-only dependencies exist (registry, COM interop, WMI, Windows event log, file share paths)?

### 4. Authentication and authorization
- Which auth mechanism is used: Forms auth, Windows/AD, Membership/Role providers, ASP.NET Identity, OWIN, CAS/Shibboleth/SAML, custom?
- Where is authorization enforced (attributes, web.config `<authorization>`, manual checks)?
- Are there custom principals, auth cookies, or encryption that relies on the machine key?

### 5. Data access
- Which database(s) are used, and how many connection strings are there (count only, redacted)?
- Which data access approach is used: EF6 (database-first EDMX, code-first), LINQ to SQL, ADO.NET, Dapper, Enterprise Library, typed DataSets?
- How heavily does the app rely on stored procedures? Are schema or migration scripts included?
- How are transactions handled? Is there distributed transaction (MSDTC) or TransactionScope usage?
- Are there other data stores (Oracle, MySQL, flat files, Excel, LDAP)?

### 6. Configuration
- How complex is web.config: custom config sections, appSettings count, transforms per environment?
- Where are secrets stored (web.config, a separate file, environment)? Answer with location only, redacted.
- Are there config values the code reads at runtime through ConfigurationManager across many layers?

### 7. Frontend and tooling
- Which JS/CSS libraries are used, and which versions (jQuery, Bootstrap, Knockout, Angular.js, Kendo)?
- How are assets bundled: System.Web.Optimization, a bundler, gulp/grunt, webpack, or none?
- Is there client-side validation (jQuery Validation, unobtrusive validation)?
- Is there a package.json or node tooling? Which package managers are used (npm, bower, NuGet content packages)?

### 8. Testing
- Are there test projects? Which frameworks do they use (MSTest, NUnit, xUnit), and which mocking libraries?
- Roughly how many tests are there, and what kind (unit, integration, UI/Selenium)?
- How testable is the code (static dependencies, HttpContext coupling, direct DB access)?

### 9. Build, CI/CD, and deployment
- Which build system is used (MSBuild, NuGet restore style, custom scripts)?
- Are there CI/CD definitions (TFS/Azure DevOps XAML or YAML, Jenkins, TeamCity, GitHub Actions, none)?
- How is the app deployed (Web Deploy, publish profiles, xcopy, MSI, IIS-specific settings)?
- Are there IIS dependencies (application pools, virtual directories, URL Rewrite, integrated vs classic pipeline)?

### 10. Third-party dependencies
- List all NuGet packages and versions, and the referenced DLLs not managed by NuGet (lib folders, GAC).
- Flag each one as: has a modern .NET version / has a replacement / Framework-only / abandoned.

### 11. Migration assessment
- What are the top 10 blockers to reaching .NET 10, ranked by effort?
- Estimate the effort per project (low/medium/high/rewrite), with reasons.
- Which parts would an automated tool likely handle, and which would need a human?

### 12. Blueprint for a synthetic look-alike
- Describe a minimal fictional app (different domain, same shape) that reproduces this codebase's key patterns: project layout, frameworks, auth style, data access style, config quirks, frontend stack, and test setup.
- What are the 5 most important patterns the synthetic app must include to be realistic?

## Output
1. A Markdown report with the sections above.
2. A JSON summary using this schema, so results can be aggregated across codebases:

```json
{
  "app_type": "",
  "project_count": 0,
  "loc_by_language": {},
  "target_frameworks": [],
  "project_format": "old-style | sdk | mixed",
  "web_frameworks": [],
  "di_container": "",
  "auth": [],
  "data_access": [],
  "databases": [],
  "stored_proc_heavy": false,
  "frontend_libs": [],
  "bundling": "",
  "test_frameworks": [],
  "test_count_estimate": 0,
  "ci_cd": "",
  "deployment": "",
  "windows_only_deps": [],
  "legacy_pattern_counts": {
    "httpcontext_current": 0,
    "session": 0,
    "httpmodules": 0,
    "viewstate_pages": 0,
    "system_web_in_libraries": 0
  },
  "top_blockers": [],
  "overall_migration_effort": "low | medium | high | rewrite"
}
```
````
