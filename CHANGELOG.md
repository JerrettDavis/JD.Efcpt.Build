# Changelog

All notable changes to this project are documented here. For detailed release notes and assets, see [GitHub Releases](https://github.com/JerrettDavis/JD.Efcpt.Build/releases).

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Fixed
- With `EfcptDacpac` set, a project's own `efcpt-config.json`, `efcpt.renaming.json` and `Template` folder were ignored and the shipped defaults were always used (#285). They are now resolved the same way as in `EfcptSqlProj` mode (override, project directory, solution directory), with the shipped defaults only as a fallback.

### Added
- `EfcptCliDefaults` (#276), **on by default (breaking change)**: a data-access project now matches the `efcpt` CLI with just `<EfcptSqlProj>` + the package reference. Generated files are written to the project directory as plain `.cs` files (no `.g.cs` rename), a user-owned `efcpt-config.json` is used as written (explicit `EfcptConfig*` properties still apply; values derived from the project - root namespace, `<Nullable>`, auto-generated DbContext name - are no longer injected), and files written by the generating build are added to `Compile` exactly once. Explicit `EfcptGeneratedDir` / `EfcptApplyMsBuildOverrides` still win; not applied with `EfcptMermaidOnly` or `EfcptSplitOutputs`. **Migration:** set `<EfcptCliDefaults>false</EfcptCliDefaults>` to keep the legacy `obj/efcpt/Generated/*.g.cs` layout. See `docs/user-guide/cli-defaults.md`.
- `EfcptMermaidOnly` MSBuild property and `EfcptGenerateMermaid` target for Mermaid-only generation (#246). When `EfcptMermaidOnly=true`, the regular DbContext/entity generation is replaced by a run that emits only the Mermaid ER diagram (a `.md` file written to `$(EfcptMermaidOutputDir)`, default `$(EfcptGeneratedDir)Mermaid\`); no `.g.cs` files are added to the host project's `Compile` list. Can also be invoked standalone via `dotnet build -t:EfcptGenerateMermaid`.

## [0.15.47] - 2026-07-07

### Changed
- Bumped NuGet dependencies (7 updates)
- Bumped GitHub Actions dependencies (2 updates)

## [0.15.46] - 2026-06-30

### Changed
- Bumped NuGet dependencies (5 updates)

## [0.15.45] - 2026-06-22

### Fixed
- Skip container integration tests on transient Docker/registry failures

### Changed
- Bumped NuGet dependencies (3 updates)

## [0.15.44] - 2026-06-22

### Changed
- Bumped actions/checkout from 6 to 7 in GitHub Actions

## [0.15.43] - 2026-06-16

### Changed
- Bumped NuGet dependencies (5 updates)

## [0.15.42] - 2026-06-16

### Changed
- Bumped NuGet dependencies (various updates)

## [0.15.41] - 2026-06-09

### Changed
- Bumped NuGet dependencies (various updates)

## [0.15.40] - 2026-06-04

### Changed
- Bumped NuGet dependencies (various updates)

## [0.15.39] - 2026-05-27

### Changed
- Bumped GitHub Actions dependencies (2 updates)

---

For a complete history of all releases, features, and fixes, visit [GitHub Releases](https://github.com/JerrettDavis/JD.Efcpt.Build/releases).

**Note:** Versions prior to 0.15.0 and detailed release information are available on the [GitHub Releases](https://github.com/JerrettDavis/JD.Efcpt.Build/releases) page, which serves as the canonical source for release history.
