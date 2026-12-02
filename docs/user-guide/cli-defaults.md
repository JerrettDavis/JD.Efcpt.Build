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
| Config overrides | All `EfcptConfig*` properties apply, including values derived from the project (root namespace, `<Nullable>`, auto-generated DbContext name) | A user-owned `efcpt-config.json` is used as written; only `EfcptConfig*` properties you set explicitly apply |
| Compile items | `*.g.cs` from the output dir | The SDK's normal globbing; files written on the generating build are added once, so no duplicate-item workaround is needed |

Generated files are ordinary source files: you can commit them, and they show up in the project folder.

## Explicit settings win

`EfcptCliDefaults` only supplies defaults. If your project sets `EfcptGeneratedDir` or
`EfcptApplyMsBuildOverrides` itself, your value is used (`true` restores the legacy behavior including derived values; `false` applies no overrides at all). Setting `EfcptGeneratedDir` yourself also keeps
the usual `*.g.cs` rename behavior for that directory.

## Why a property at all?

The behavior needs no configuration: `EfcptSqlProj` plus the package reference is enough. `EfcptCliDefaults` exists
only as an unambiguous opt-out for projects that rely on the legacy layout, because an explicit
`EfcptGeneratedDir` that happens to equal the old default path cannot be told apart from "not set".

## Not combined with

- `EfcptMermaidOnly` / `EfcptGenerateMermaid` - Mermaid-only cleanup deletes `*.g.cs` under the output
  directory, so output is never relocated for it (and the overrides stay on, since it relies on them).
- `EfcptSplitOutputs` - the split pipeline owns its own layout.

In both cases `EfcptCliDefaults` is accepted but has no effect on the output location.

## Notes

- Code-generation templates are still staged under `obj/efcpt`, never into your project folder.
- Like the CLI, `efcpt` also writes `efcpt-readme.md` into the project folder.
- Direct `EfcptDacpac` mode always uses the shipped default config (a known, separate limitation); use `EfcptSqlProj` for a user-owned config.
- The first build writes the files into the project; later builds only regenerate when the dacpac, config,
  or renaming file changes.

## Migrating from the legacy layout

Existing projects upgrading to a version with this default will, on their next build, generate plain `.cs`
files into the project folder instead of `obj/efcpt/Generated/*.g.cs`. To avoid that:

- keep the old behavior: `<EfcptCliDefaults>false</EfcptCliDefaults>` (e.g. in `Directory.Build.props`); or
- adopt the new layout: delete any `EfcptGeneratedDir`/`EfcptApplyMsBuildOverrides` workarounds (explicit `EfcptConfig*` properties keep working), and remove a
  hand-written `<Compile Remove="...*.g.cs" />` duplicate-item target. Stale `*.g.cs` files you committed
  from the old layout should be deleted, or they will clash with the new `.cs` files.
