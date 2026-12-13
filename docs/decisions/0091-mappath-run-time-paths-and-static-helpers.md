# 0091: `server-mappath` maps paths read at run time and reaches static helpers

Date: 2026-12-07

## Context

After ADR 0090, the one error left in `synthetic-fenwick-visitors`, and one of the errors in `-assets` and
`-permits`, is in the template starter's `Infrastructure/ExportFiles.cs`:

```csharp
public static class ExportFiles
{
    public static string Write(string prefix, string csv)
    {
        var folder = HttpContext.Current.Server.MapPath(AppSettings.ExportFolder);
```

`server-mappath` (ADR 0046, ADR 0081) left this call for two reasons:
- The argument is a setting (`"~/App_Data/exports"` in `Web.config`), not a `~` literal, so the codemod cannot choose
  `WebRootPath` or `ContentRootPath` while it runs.
- `Write` is a public static method of a static class, so no constructor parameter reaches it.

## Decision

- **A path known only at run time goes through a generated helper.** The rule covers an argument that is a name or a
  member read, such as `x`, `_folder` or `Settings.Folder`.
  - The call becomes `MapVirtualPath(environment, argument)`. A private static helper with that name is added to the
    class.
  - The helper decides at run time the way the codemod decides from the project's files:
    - `~` and `~/` map to the content root.
    - `App_Data` stays under the content root.
    - A first folder that exists under the web root and not under the content root maps to the web root.
    - Anything else maps to the content root.
  - A path that does not start with `~/` throws `ArgumentException`. MapPath also accepted request-relative paths,
    and guessing a root for those would write to the wrong folder without any error.
  - Arguments built in place (`"~/x/" + name`, `a ?? b`, a method call) are still left alone. The codemod could read
    their parts, and they are the next case to handle.
- **A static method no instance reaches gets the environment as a new first parameter.** This applies only when every
  reference to the method in the project is a plain `Type.Method(...)` call from an instance member of a class that
  `ConstructorInjection` can inject into, or that already has an `IWebHostEnvironment` field. Each such caller is
  injected and passes its field.
  - The method is left unchanged, with no note, when any of these holds:
    - It is overloaded, partial, generic, nested or an extension method.
    - It is called from a static member or from its own class, used as a method group, called through a qualified
      name, or reached through `using static`.
    - Nothing calls it.
  - In those cases the call fails to compile and says so, as before.
  - A `public` method's signature changes. That is safe only because the codemod sees every caller in the project. A
    caller in another project breaks the build, and the error names the method.

## Consequences

- `quelvo eval --baseline` against the ADR 0090 baseline: 0 regressions and 3 better. The total goes from 221 to 218.
  - **`synthetic-fenwick-visitors` builds.** It is the first template-family app, and the only eval entry today, to
    reach the tests stage. It had 1 error.
  - `synthetic-fenwick-assets` goes from 4 errors to 3, and `-permits` from 7 to 6.
  - No new errors were reported. In assets and permits, what remains is the `IHtmlString` errors (ADR 0084) and
    `JsonRequestBehavior`.
  - `synthetic-fenwick-training`'s `ExportFiles.cs` is rewritten too. Its count is unchanged (7), because declaration
    errors are still in front of it.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes. Only synthetic moves: `server-mappath` changed goes
  from 1 to 4, in both modes.
  - Before, only assets changed, through a literal path in its `ReportsController`. Now permits, training and visitors
    change too: their `ExportFiles.cs`, plus the controller that calls `Write`.
  - Notes with each codemod alone go from 1 to 4. They are the existing "needs `FrameworkReference`" note, one per
    changed project that is not yet SDK-style.
- Left for later:
  - `synthetic-fat-controller` passes `ConfigurationManager.AppSettings[...] ?? "~/App_Data/exports"`, a `??`
    expression.
  - `synthetic-static-context` wraps `MapPath` in its own `RequestInfo.MapPath(string)` through a `using` alias for
    `HttpContext`.
  - Both errors are still hidden behind other errors in those entries.
