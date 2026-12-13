# 0208: MVC 5 client validation becomes ASP.NET Core's by codemod

Date: 2026-12-12

## Context

Issue #298 asks for the common-shapes apps' core libraries to compile. The owner chose deterministic shims and
codemods first, smallest blockers first (2026-12-12). Chiro GAP's `Chiro.Cdf.Validation` held back 26 projects with
8 errors. All 8 came from two MVC 5 validator adapters (`: DataAnnotationsModelValidator<TAttribute>`). Ten of the
26 projects sit behind nothing else that fails.

The same API is used in 3 of the 6 common-shapes apps:
- **Chiro GAP:** adapters.
- **NuGet Gallery:** attributes that implement `IClientValidatable`.
- **Orchard:** a `DataAnnotationsModelValidatorProvider` subclass.

ASP.NET Core has no `ModelClientValidationRule`. A validator writes the `data-val-*` attributes itself, in
`AddValidation(ClientModelValidationContext)`. Adapters derive from `AttributeAdapterBase<TAttribute>` and are found
through an `IValidationAttributeAdapterProvider`, not `RegisterAdapter`.

## Decision

- **A project codemod, `client-validation`, rewrites the two common shapes:**
  - **Adapters.** The base becomes `AttributeAdapterBase<TAttribute>`. The
    `(metadata, context, attribute) : base(metadata, context, attribute)` constructor becomes
    `(attribute, IStringLocalizer stringLocalizer) : base(attribute, stringLocalizer)`.
  - **`ErrorMessage` and `GetErrorMessage`.** An adapter's `ErrorMessage` becomes `GetErrorMessage(context)`. The
    adapter gains a `GetErrorMessage` override that formats the attribute's message with the display name, as MVC 5's
    `ErrorMessage` did.
  - **An adapter without `GetClientValidationRules`** passes on the attribute's own `IClientModelValidator`, as MVC 5
    did.
  - **`IClientValidatable` becomes `IClientModelValidator`.** A `metadata` parameter becomes `context.ModelMetadata`.
- **Each rule becomes the attributes MVC 5's unobtrusive generator wrote:**
  - `data-val="true"`.
  - `data-val-{type}` with the message. A message that could be null gets `?? ""`, as MVC 5 wrote
    `rule.ErrorMessage ?? ""`; no message at all gives `""`.
  - `data-val-{type}-{name}` for each parameter. A parameter that isn't already a string goes through
    `Convert.ToString(value, CultureInfo.InvariantCulture)`.
  - All are added with `TryAdd`, which keeps an attribute that is already there, as ASP.NET Core's own
    `MergeAttribute` does.
- **The rules it reads:**
  - The rule types: `ModelClientValidationRule` with an object initializer (`ValidationType`, `ErrorMessage`,
    `ValidationParameters = { { name, value } }`), and the `Required`, `Regex` and `EqualTo` rules.
  - How they are returned: `yield return`, an array, a `List`, or no rules (`return null`, `yield break`,
    `Enumerable.Empty`).
- **What it leaves, with a note** (it stays an MVC 5 type and fails to compile where it should):
  - A rule built in steps, `Range`, `StringLength` and `Remote` rules.
  - An adapter that reads `Metadata` or `ControllerContext`, or overrides `Validate`.
  - Rules that read the controller context.
- **Registration stays broken on purpose.** `DataAnnotationsModelValidatorProvider.RegisterAdapter` is left to fail to
  compile, and each rewritten adapter gets a note to register it through an `IValidationAttributeAdapterProvider`.
  An adapter that compiles but is never registered drops its client validation silently, and replay would not
  notice it reliably.
- **Framework reference.** A library on `Microsoft.NET.Sdk` with a rewritten class gets the `Microsoft.AspNetCore.App`
  framework reference. `aspnetcore-framework-reference` only adds it when `System.Web` is still referenced, and these
  projects referenced only `System.Web.Mvc`. Its insertion is now a shared helper, `WithFrameworkReference`.
- **Orchard's provider subclass is not covered.** It replaces MVC's validator discovery, so it needs judgment.

## Consequences

- **Chiro GAP:** `Chiro.Cdf.Validation` compiles.
  - Projects behind failed ones: 29 → 19.
  - Build errors: 34 → 29.
  - All errors, shown plus hidden: 443 → 432.
  - Newly reached: CS0117 for `ServiceSecurityContext.Current` in `Chiro.Gap.UpdateApi` (WCF service-side), and a
    CS5001.
- **NuGet Gallery:** hidden errors 2,788 → 2,780. Its two `IClientValidatable` attributes are rewritten, in a web
  project that is still behind `NuGetGallery.Core`.
- **Eval:** 0 regressions; baseline regenerated.
- **Wiring is still needed.** A migrated web app needs an adapter provider wired up before custom client validation
  works again (see `docs/migration-knowledge.md`, "Validation").
