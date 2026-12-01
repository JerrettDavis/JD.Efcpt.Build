# efcpt CLI Defaults (`EfcptCliDefaults`)

> **Breaking change:** `EfcptCliDefaults` is **on by default**. See [Migrating](#migrating-from-the-legacy-layout).

JD.Efcpt.Build behaves like the `efcpt` CLI out of the box, so adding it to a data-access project needs only
the SQL project reference and the package:

```xml
<PropertyGroup>
  <EfcptSqlProj>..\Database\Database.sqlproj</EfcptSqlProj>
</PropertyGroup>

<ItemGroup>
  <PackageReference Include="JD.Efcpt.Build" Version="x.y.z" PrivateAssets="all" />
</ItemGroup>
```

Earlier versions generated into `obj/efcpt/Generated`, renamed every file to `*.g.cs`, and applied MSBuild
property overrides on top of `efcpt-config.json`. Set `<EfcptCliDefaults>false</EfcptCliDefaults>` to keep that
legacy behavior.

## What it changes

| Aspect | `EfcptCliDefaults=false` (legacy) | `EfcptCliDefaults=true` (default) |
|--------|---------|------------------------------|
| Output location | `obj/efcpt/Generated/` | The project directory (per `efcpt-config.json`, entities land in `Models\`) |
| File names | Renamed to `*.g.cs` | Left as the CLI writes them (`Customer.cs`) |
| `EfcptApplyMsBuildOverrides` | `true` | `false` - `efcpt-config.json` is used as written |
| Compile items | `*.g.cs` from the output dir | The SDK's normal globbing; files written on the generating build are added once, so no duplicate-item workaround is needed |

Generated files are ordinary source files: you can commit them, and they show up in the project folder.

## Explicit settings win

`EfcptCliDefaults` only supplies defaults. If your project sets `EfcptGeneratedDir` or
`EfcptApplyMsBuildOverrides` itself, your value is used. Setting `EfcptGeneratedDir` yourself also keeps
the usual `*.g.cs` rename behavior for that directory.

## Not combined with

- `EfcptMermaidOnly` / `EfcptGenerateMermaid` - Mermaid-only cleanup deletes `*.g.cs` under the output
  directory, so output is never relocated for it (and the overrides stay on, since it relies on them).
- `EfcptSplitOutputs` - the split pipeline owns its own layout.

In both cases `EfcptCliDefaults` is accepted but has no effect on the output location.

## Notes

- Code-generation templates are still staged under `obj/efcpt`, never into your project folder.
- The first build writes the files into the project; later builds only regenerate when the dacpac, config,
  or renaming file changes.

## Migrating from the legacy layout

Existing projects upgrading to a version with this default will, on their next build, generate plain `.cs`
files into the project folder instead of `obj/efcpt/Generated/*.g.cs`. To avoid that:

- keep the old behavior: `<EfcptCliDefaults>false</EfcptCliDefaults>` (e.g. in `Directory.Build.props`); or
- adopt the new layout: delete any `EfcptGeneratedDir`/`EfcptApplyMsBuildOverrides` workarounds, and remove a
  hand-written `<Compile Remove="...*.g.cs" />` duplicate-item target. Stale `*.g.cs` files you committed
  from the old layout should be deleted, or they will clash with the new `.cs` files.
