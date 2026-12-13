# 0166: A TargetFrameworks list of .NET Framework targets only is bumped, with its conditions

Date: 2026-12-10

## Context

All 357 of YAF v2's errors were in one project, `ServiceStack.Text`, built for `net472`: 267 `ReadOnlySpan<>`, 85
`ReadOnlyMemory<>`, and others. The project is already SDK-style, with `<TargetFrameworks>net472</TargetFrameworks>`,
the plural element with one value. `tfm-bump` leaves multi-targeted projects alone, so it stayed on `net472`.
Meanwhile `package-map` dropped `System.Memory`, a .NET Framework polyfill for what .NET 10 has built in. The project
was left on a framework that has no `Span` and with no package to supply it.

A list whose every entry is .NET Framework isn't multi-targeting anything that survives the migration. The owner
chose in a round of questions to bump such lists, and to leave mixed lists (`netstandard2.0;net472`) alone, since
changing those changes what a library ships to other consumers.

## Decision

- **`tfm-bump` replaces a `<TargetFrameworks>` list whose every entry is a .NET Framework TFM** (`net20` to `net481`)
  with the target TFM, `net10.0`.
- **Conditions on the highest old entry** (`'$(TargetFramework)' == 'net472'`, with any spacing) are rewritten to the
  target TFM, so the items and properties that build used still apply. Conditions on lower entries are left. They no
  longer match, as their build no longer exists.
- **Left:** a list with any other entry, and a list given by a property (`$(LibraryTargets)`).

## Consequences

- **Eval against the ADR 0165 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** The baseline is regenerated.
  `yafnet-v2` goes from 357 distinct errors to 15 at the same stage. `ServiceStack.Text` now builds for `net10.0`
  with 14 errors left (type conversions and ref-safety errors, CS0029, CS1503, CS8168, CS8347), and the build reaches
  `YAF.Lucene.Net` (1 error).
