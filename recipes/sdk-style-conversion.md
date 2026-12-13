# Convert an old-style project to SDK-style

## Detect

- `.csproj`/`.vbproj` with `ToolsVersion` and the `http://schemas.microsoft.com/developer/msbuild/2003` namespace, no `Sdk` attribute.
- `<TargetFrameworkVersion>v4.x</TargetFrameworkVersion>`, explicit `<Compile Include>` lists, `packages.config`.
- `quelvo scan` reports the project format as `old-style`.
- An old-style project can already restore `<PackageReference>` items, with a stale `packages.config` beside it.

## Steps

1. Convert libraries first, in dependency order; the web project goes last. An internal package the apps restore from
   a private feed is a library too: port it, publish it to the same feed under a new major version, and migrate each
   app with `quelvo migrate --package Id=Version` so its reference moves there
   ([ADR 0102](../docs/decisions/0102-ported-packages-as-new-versions.md)).
2. Replace the project file with an SDK-style one (`Microsoft.NET.Sdk`, or `Microsoft.NET.Sdk.Web` for the web app).
3. Move `packages.config` entries to `<PackageReference>`; delete `packages.config` and `HintPath` references.
   If the old project already has `<PackageReference>` items, those are what restores: take the list from them and
   treat `packages.config` as stale.
4. Remove explicit `<Compile>` items (SDK globbing includes them); keep only real exceptions.
5. Move `Properties/AssemblyInfo.cs` attributes into the project file, or set `GenerateAssemblyInfo` to `false`.
   Otherwise: `error CS0579: Duplicate 'System.Reflection.AssemblyVersionAttribute' attribute`. Keep the file when
   the assembly version is observable (serialized payloads, see [binaryformatter-payloads](binaryformatter-payloads.md))
   or it holds other attributes (log4net's `XmlConfigurator`).
   A wildcard version (`AssemblyVersion("1.0.*")`) fails with CS8357 under the SDK's deterministic builds: the
   conversion sets `Deterministic` to `false`, as the old project built
   ([ADR 0176](../docs/decisions/0176-ucd-purchasing-initializers-remoting-usings-wildcard-versions.md)).
6. Keep the old TFM (`net48`) until the project builds, then bump the TFM as a separate step (`tfm-bump` codemod).
   Some blockers appear only on the new TFM (SYSLIB0011 for `BinaryFormatter`), and the web project is recreated
   anyway, so this step mostly pays off for larger libraries. A `<TargetFrameworks>` list of only .NET Framework
   TFMs becomes `net10.0`, and conditions on its highest entry move to `net10.0`
   ([ADR 0166](../docs/decisions/0166-framework-only-targetframeworks-lists.md)). A list with other entries, or given
   by a property, is left.
7. Restore and package errors after the bump: see [package-and-build-fixes](package-and-build-fixes.md).

## Gotchas

- Globbing picks up files that were on disk but excluded from the old project: dead code may suddenly compile (or fail).
  The conversion writes `<Compile Remove>` for each such file, expanding the old project's own `Compile` wildcards
  (`Properties\AssemblyInfo.*.cs`) to tell them apart; a wildcard outside the folder is still a guess it leaves to you
  (ADR 0182).
- Transitive `PackageReference` resolution can pull different versions than `packages.config` pinned.
- `Content`/`EmbeddedResource`/`CopyToOutputDirectory` items are easy to lose; diff the build output folder.
- Files the app reads at run time relative to `AppDomain.CurrentDomain.BaseDirectory` (SQL scripts, `log4net.xml`)
  were in the site root on IIS; now that is the output folder. They need `CopyToOutputDirectory` *and*
  `CopyToPublishDirectory`.
- When `packages.config` and `<PackageReference>` disagree, tools that read only `packages.config` get the wrong
  versions (eShop MVC: Autofac 4.9.1 in one, 6.1.0 in the other; the Web API packages in only one).
- Web application projects (`ProjectTypeGuids`) do not convert in place: the web project is recreated as an ASP.NET Core project.
- A ported package built on newer dependencies raises their floor: a direct reference below it (Newtonsoft.Json 12.x
  under a package built on 13.0.3) fails restore with NU1605, a downgrade. `package-map` raises Newtonsoft.Json below
  13.0.3, which also clears its NU1903 advisory.
- Visual Studio pinned `<LangVersion>7.3</LangVersion>` in many .NET Framework projects. The conversion keeps it, and
  `lang-version-floor` raises any pin below 12 to `12.0`, because the codemods write newer C#. Don't remove the pin:
  unpinned, .NET 10 compiles C# 14, where `field` inside a property accessor means the backing field
  ([ADR 0206](../docs/decisions/0206-lang-version-floor-and-msbuild-packages.md)).

## Verify

- The project builds on the old TFM with the same output assemblies and content files as before.
- Existing tests still pass before any TFM change.
- Replay is unchanged at this stage for libraries, because behavior should not have moved at all.
