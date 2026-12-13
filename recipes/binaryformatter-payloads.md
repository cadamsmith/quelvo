# BinaryFormatter payloads

## Detect

- `System.Runtime.Serialization.Formatters.Binary.BinaryFormatter` in any project, often in a utility library.
- On the new target framework: `error SYSLIB0011: 'BinaryFormatter' is obsolete` (with warnings as errors).
- `[Serializable]` DTOs returned from an endpoint as a stream, or stored in files, caches or session state.
- `quelvo scan` reports it as QV2009 (Medium; High when the code also deserializes).

## Steps

1. Keep the format ([ADR 0014](../docs/decisions/0014-binaryformatter-kept-serialize-only.md)): add the
   `System.Runtime.Serialization.Formatters` package where `BinaryFormatter` is called, set
   `<EnableUnsafeBinaryFormatterSerialization>true</EnableUnsafeBinaryFormatterSerialization>` in the app project,
   and suppress SYSLIB0011 only in the project that calls it. The `binary-formatter-compat` codemod does this
   ([ADR 0078](../docs/decisions/0078-binaryformatter-compat-codemod.md)) for apps that reference the project directly;
   set the switch by hand in test projects and apps that reach it through another library.
2. Keep the assembly name, assembly version and type names of every serialized type: they are written into the
   payload. With `GenerateAssemblyInfo` off, `AssemblyInfo.cs` keeps the version (see
   [sdk-style-conversion](sdk-style-conversion.md)).
3. Remove deserialization code that nothing calls. If something deserializes data that could come from outside,
   stop: that is a decision for the owner. A reader that only needs the data can use `System.Formats.Nrbf`, which
   decodes without creating the types.
4. Changing the format is a separate change, made with the payload's consumers, not part of the migration.

## Gotchas

- Without the package, at run time: `System.PlatformNotSupportedException: BinaryFormatter serialization and
  deserialization have been removed.`
- With the package but without the switch: `System.NotSupportedException: BinaryFormatter serialization and
  deserialization are disabled within this application.`
- Microsoft calls the package legacy and ships only fixes "necessary to maintain functionality". Say so in the report.
- Renaming the assembly or moving a nested DTO changes the payload, and an old client can no longer read it.
- The payload holds private fields, so runtime library changes show up even when the data is the same. A
  `List<T>` made with `ToList()` has `_version` 5 and 8 slots for 5 items on .NET Framework, and `_version` 1 and 5
  slots on .NET 10: 721 bytes against 719 in eShop MVC. Build such lists with `Add` in a loop to keep the bytes.

## Verify

- Compare the payload bytes from the legacy and migrated apps for the same data. Replay does this for HTTP bodies.
- Decode the migrated payload with `NrbfDecoder` and check the type and assembly names.
