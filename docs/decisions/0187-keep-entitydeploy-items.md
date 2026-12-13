# 0187: The SDK-style conversion keeps EntityDeploy items, so EDMX models are still embedded

Date: 2026-12-10

## Context

Running the eval's migrated `synthetic-fenwick-assets` (ADR 0186) failed at its first query. Looking into it showed that
`Fenwick.Assets.Data.dll` held none of `AssetsModel.csdl`, `.ssdl` or `.msl`. Without them, the EntityClient connection
string's `res://*/AssetsModel.csdl` cannot resolve, whatever the connection or provider.

- The legacy project listed the model as `<EntityDeploy Include="AssetsModel.edmx">`. `sdk-style-conversion` dropped
  the item type with a note ("Item types dropped: EntityDeploy").
- EntityFramework 6.5.2's build targets embed an `EntityDeploy` item's model, and its props add `**/*.edmx` as one by
  default, but only when `EnableDefaultItems` is set. NuGet imports those props before the SDK sets it, so in the
  migrated project no `EntityDeploy` item existed and the target did nothing. No warning was given.
- Putting the item back (`<EntityDeploy Include="AssetsModel.edmx" />`) in the migrated project, `dotnet build` (SDK
  10.0.405) embedded all three resources.

## Decision

`sdk-style-conversion` keeps each `EntityDeploy` item as `<EntityDeploy Include="..." />`, without the designer's
`Generator`/`LastGenOutput` metadata, and no longer lists the type as dropped.

## Consequences

- **Eval against the ADR 0186 baseline (SDK 10.0.405): 0 regressions, 0 better, 0 new.** Builds don't change; the
  assemblies of the EDMX projects now carry their models. The baseline is unchanged.
- This is the first of the three things an EDMX context needs on .NET 10. The owner then decided proposed #77: a codemod
  moves the model, its connection string and the context to `Microsoft.Data.SqlClient` together, reading the
  connection string from appsettings.json. That is the next ADR.
