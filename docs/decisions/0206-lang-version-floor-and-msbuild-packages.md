# 0206: A LangVersion pin below C# 12 is raised to 12; MSBuild task code gets the MSBuild packages

Date: 2026-12-12

## Context

The first eval on Umbraco 8 and Orchard 1.10 (ADR 0205) showed which failed projects hold the most others back.
`Orchard.Framework` holds back 84 of Orchard's projects. Its build showed a single error: CS8370, "Feature 'nullable
reference types' is not available in C# 7.3", in `SystemWebCaching.cs`, the shim `system-web-caching-shim` writes.

Visual Studio pinned `<LangVersion>7.3</LangVersion>` in 86 of Orchard's projects and 2 of Umbraco's. The SDK
conversion keeps the pin (it changes how the code compiles). The codemods, though, write C# 12, and the eval found 49
CS8370 errors across eight features in the two apps: collection expressions, primary constructors, top-level
statements, index and range operators, and or/not/recursive patterns. Making every codemod emit C# 7.3 would mean
rewriting a dozen of them, and their output would read like 2017 code in a .NET 10 app.

Orchard's `MSBuild.Orchard.Tasks` (40 errors, holding back none) has old-style references to
`Microsoft.Build.Framework` and `Microsoft.Build.Utilities.v4.0`, assemblies Visual Studio installed. They do not
resolve on .NET 10, so `Task`, `ITaskItem`, `[Required]` and `[Output]` were unresolved.

## Decision

- **New codemod `lang-version-floor`**, after `tfm-bump`, raises a `<LangVersion>` pinned below 12 to `12.0` in an
  SDK-style project. That covers numbered versions and `ISO-1`/`ISO-2`, conditional groups included.
  - Left alone: `latest`, `latestMajor`, `default`, `preview`, a property, and any version at 12 or above.
  - **The pin is raised, not removed.** Without one, .NET 10 compiles C# 14, where `field` inside a property accessor
    is the backing field. Code with a member named `field` would change meaning without an error. Between 7.3 and 12
    the changes are compile errors, which the eval shows, apart from lambda natural types (C# 10), which can change
    which overload is chosen.
  - 12 is the lowest version that covers what the codemods write today. If one starts writing C# 13 or 14, the eval
    shows CS8370 again and `LangVersionFloorCodemod.Floor` goes up.
- **`namespace-packages` gains two entries.** Code that uses `Microsoft.Build.Utilities` gets
  `Microsoft.Build.Utilities.Core`, and code that uses `Microsoft.Build.Framework` gets `Microsoft.Build.Framework`.
  - Both at 18.3.3: the last release with a `net10.0` build. Later releases target `net11.0` and `netstandard2.0`.
    MIT licence.

## Consequences

- **CS8370 across the eval: 49 → 0.** No regressions.
- **Orchard: 64 → 715 build errors, failed projects 5 → 4.** `MSBuild.Orchard.Tasks` compiles, and `Orchard.Framework` now shows
  its real errors instead of stopping at the first. It still holds back 80 projects: it is Orchard's own MVC platform.
  Its view engines and fake `HttpContextBase`/`HttpRequestBase` subclasses (`HackHttpContext`,
  `HttpRequestPlaceholder`) are judgment work, not codemods. The bar is unchanged at 194 causes, because those errors
  were already counted as hidden.
- SmartStore.Core's 146 errors are the same kind: `FakeHttpContext`, `FakeHttpRequest`, `FakeHttpResponse` and
  `FakeHttpSessionState` subclass the old abstractions. ASP.NET Core builds a `DefaultHttpContext` instead.
