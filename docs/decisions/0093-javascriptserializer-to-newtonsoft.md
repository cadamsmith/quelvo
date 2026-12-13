# 0093: `JavaScriptSerializer.Deserialize` becomes Newtonsoft.Json's `JsonConvert.DeserializeObject`

Date: 2026-12-07

## Context

After ADR 0092, the IHtmlString errors left in `synthetic-fenwick-assets` and `-permits` come from the net48
`Tidewater.Platform` package. No rewrite in those apps can fix them. The owner chose to port the package first, through
its own eval entry `synthetic-platform-module` (9 errors), one codemod slice at a time. This is the "class libraries"
part of #3's "Cover the common shapes". How the apps will consume the ported package is decided later.

Two of the module's errors are `System.Web.Script.Serialization` usings. `RolesClient` and `SignOnClient` deserialize
service responses into `Dictionary<string, object>` and then test the values:
- `valid is bool`
- `rawRoles is IEnumerable`
- `value.ToString()`

On .NET 10 there is no `JavaScriptSerializer`. The obvious replacement, System.Text.Json, puts a `JsonElement` in every
`object` slot. Its compile would succeed, but `valid is bool` would always be false, so every sign-on ticket would be
treated as invalid. Newtonsoft.Json puts primitives in those slots, as JavaScriptSerializer did, and matches property
names ignoring case, as JavaScriptSerializer did.

## Decision

- **A new project codemod, `javascriptserializer-to-newtonsoft`,** runs after `binary-formatter-compat` on SDK-style
  projects.
  - `new JavaScriptSerializer().Deserialize<T>(x)` becomes `JsonConvert.DeserializeObject<T>(x)`.
  - A local `var s = new JavaScriptSerializer();` used only for such calls is removed, and the calls are rewritten.
  - The file swaps `using System.Web.Script.Serialization;` for `using Newtonsoft.Json;`, or keeps it beside the new
    one when the file still names another type of that namespace, such as `ScriptIgnore`.
  - The project gets `<PackageReference Include="Newtonsoft.Json" Version="13.0.3" />` unless it already references
    Newtonsoft.Json. 13.0.3 is the release the corpus apps already use.
- **Left alone, with a note:**
  - A file that tests a value for a type that only JavaScriptSerializer puts in an `object` slot: `int`, `decimal`,
    `ArrayList`, `object[]` or `Dictionary<string, object>`. Newtonsoft gives `long`, `double`, `JArray` or `JObject`,
    so the test would compile and stop matching.
  - `Serialize`. JavaScriptSerializer wrote `"\/Date(ms)\/"` dates and escaped `< > & '`. Pages that write the JSON
    into a `<script>` depend on that, so matching it, or changing the reader, is a decision.
- **Left alone silently:** a serializer with settings (an initializer, a constructor argument, or any other member
  used), a field, `DeserializeObject`, and named arguments. The build error names them.

## Consequences

- `quelvo eval --baseline` against the ADR 0092 baseline: 0 regressions and 1 better. The total goes from 215 to 213.
  - `synthetic-platform-module` goes from 9 errors to 7. Both `Script` errors are gone and no new errors were reported.
  - What remains:
    - `System.Web.Caching` in `PlatformLayout` and `RolesClient`.
    - `System.Web.Security`, `IHttpModule`, `HttpApplication` and `HttpRequest` in `PlatformModule`.
    - `HttpRequest` in `SignOnClient`.
- Wide tier on NuGetGallery, synthetic and eShopModernizing passes. Every folder gets the new row.
  - Only synthetic, chained, applies: 2 projects applicable, 1 changed (the platform module) and 1 note.
  - The note is static-context's `MembersController`, which writes `JavaScriptSerializer().Serialize(rows)` into a
    page.
  - With each codemod alone it applies to nothing, because no project is SDK-style before `sdk-style-conversion`.
- The converted library still lists `<Reference Include="System.Web" />` and has no `Microsoft.AspNetCore.App`
  framework reference. A library built on `System.Web` needs that reference before `HttpContext` code can compile.
  `sdk-style-conversion` is the place for it, and it is a candidate next slice with `HttpRuntime.Cache`.
