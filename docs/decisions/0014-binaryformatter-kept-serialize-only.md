# 0014: BinaryFormatter payloads are kept, serialize-only, through the compat package

Date: 2026-11-25

## Context

The eShop MVC hand migration (issue #2) has a Web API 2 endpoint, `GET /api/files`, that answers with a
`BinaryFormatter` payload: the catalog brands as a `List<FilesController.BrandDTO>`, written by the
`eShopLegacy.Utilities` library. The same library also had a `DeserializeBinary` method that nothing called.

.NET 9 removed `BinaryFormatter` from the runtime. On .NET 10 the migrated app compiles only once SYSLIB0011 is
suppressed, and at run time:

- without any package, `/api/files` is a 500 with `System.PlatformNotSupportedException: BinaryFormatter
  serialization and deserialization have been removed.`
- with Microsoft's `System.Runtime.Serialization.Formatters` package (10.0.15) but without the
  `EnableUnsafeBinaryFormatterSerialization` switch, it is a 500 with `System.NotSupportedException: BinaryFormatter
  serialization and deserialization are disabled within this application.`
- with both, it answers 200 with the payload.

Microsoft describes that package as legacy: it ships only "low-risk, high-impact fixes that are necessary to maintain
functionality". The danger of `BinaryFormatter` is deserialization: reading a payload can run code chosen by whoever
wrote it. Writing the app's own objects carries no such risk.

The options for a migration whose promise is "behaves the same":

1. Keep the wire format with the compat package and the switch.
2. Change the format (JSON, or a hand-written NRBF writer). Every client that reads the payload breaks or must change.
3. Remove the endpoint. Same problem as 2, more abruptly.

## Decision

- **A migration keeps a `BinaryFormatter` payload it finds**, through `System.Runtime.Serialization.Formatters` and
  `EnableUnsafeBinaryFormatterSerialization=true`, with the same assembly name, version and type names, because those
  are written into the payload.
- **Serialize only.** Code that deserializes is removed if nothing calls it. If something does call it on data that
  could come from outside, the migration stops and the owner decides; a reader of NRBF data can use
  `System.Formats.Nrbf`, which decodes without instantiating types.
- **Replacing the format is a separate change** made with the client and the payload's consumers, not part of the
  migration, in line with "keep EF6, don't move to EF Core in the same migration".
- SYSLIB0011 is suppressed in the project that calls `BinaryFormatter`, and only there.

## Consequences

- In eShop MVC (`quelvo-corpus`, `eShopModernizing/eShopMigratedMVC/`), `/api/files` still answers with a payload that
  names `eShopLegacyMVC.Controllers.WebApi.FilesController+BrandDTO, eShopLegacyMVC, Version=1.0.0.0` (checked on
  macOS with mock data), and `DeserializeBinary` is gone.
- What has not been checked: that the bytes equal what the legacy app sends, or that a .NET Framework client can read
  them. The smoke check only asserts a non-empty body. Replay will compare the bodies.
- Update, 2026-11-25: the bytes are now checked. A CI job in `quelvo-corpus` compares `/api/files` from both apps
  and requires them to be equal. It first found two differences, the `Content-Type` (`text/html` in legacy) and the
  layout of the serialized `List<T>` that `ToList()` builds on .NET 10 (migration log entries 22 and 23); after the
  fixes both apps send the same 721 bytes. Whether a .NET Framework client can read them is still not checked,
  though identical bytes make it very likely.
- The app depends on a package Microsoft calls legacy. A report to the client must say so, and say that changing the
  format is the way off it.
- `quelvo scan` has no rule for `BinaryFormatter` yet, so it does not warn about any of this.
  Update, 2026-12-06: it has one now (QV2009), and the `binary-formatter-compat` codemod applies this decision
  except for deleting deserialization, which it notes instead ([ADR 0078](0078-binaryformatter-compat-codemod.md)).
