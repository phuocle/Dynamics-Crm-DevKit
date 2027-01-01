# DynamicsCrm.DevKit

## Core operating rules

- Preserve unrelated working-tree changes. Never stage, commit, or push unless explicitly requested; never use `git add .` or `git add -A`.
- Treat missing or deleted files as intentional user state, especially during test cycles. Never recreate, restore, check out, reset, or overwrite them because a build or diff shows them missing; restore them only when the user explicitly asks. If a build or tool removes files, preserve that state and report it without bringing files back.
- Run the smallest build covering the changed component. Full debug/release packaging requires an explicit user request; component-specific installation requirements are listed below.
- Keep source version `4.56.78.90`. Build scripts may replace only `xxxx.yy.zz HH.mm.ss`; verify the placeholder is restored afterward and before any commit.
- Preserve public command names, tool names, and JSON keys unless the task explicitly changes them.
- Identify the affected component before editing. If its ownership remains unclear between CLI, Shared, and VSIX, ask: they use different frameworks and binaries.
- Before describing or changing existing behavior, trace the relevant source and check applicable tests. If source, tests, and documentation disagree, identify the discrepancy and do not infer a behavior change without user direction.
- After editing, inspect the actual diff and verify the requested outcome using an appropriate built or installed artifact. For user-visible output, inspect the rendered output as well as its content. Report what was verified and any limitations; do not claim completion without evidence.

## Guidance and workflows

`AGENTS.md` is the canonical, client-neutral repository guidance. Keep `CLAUDE.md` and `.github/copilot-instructions.md` as thin bridges without duplicated rules. Client configuration belongs in `.codex/`, `.vscode/`, `.zcode/`, or `.mcp.json`; never commit credentials or local configuration.

Executable recipes live as agent skills under `.agents/skills/` — read the complete `SKILL.md` of a skill before executing it; these are instruction recipes, not generated slash commands. `README.md` in that folder indexes all skills; `devkit-skill-shared` owns the shared PowerShell scripts and `DevKit.ReleaseConfig.json` that the other skills invoke.

| Task | Skill |
|---|---|
| Build analyzer (incl. analyzer dev rules) | `devkit-skill-build-analyzer` |
| Build VSIX | `devkit-skill-build-vsix` |
| Full configured release | `devkit-skill-build-release` |
| Timestamped release without tests/coverage (user-requested fast mode) | `devkit-skill-build-release-only` |
| Timestamped CLI-only Release build/install without tests/coverage | `devkit-skill-build-release-cli` |
| Visual Studio 2019 configured release | `devkit-skill-build-release-2019` |
| Unit tests (pass/fail + timing) / coverage reports | `devkit-skill-unit-test` / `devkit-skill-code-coverage` |
| Client-code pipeline (clean/install/generate/sync/test) | `devkit-skill-client-code` |
| Prepare and commit changes | `devkit-skill-commit` |

For long tasks or context handoffs, retain the current objective, affected components, user constraints, completed checks, and remaining work. Re-read applicable guidance if context is missing.

## Component boundaries

Paths are relative to this directory; abbreviated paths in later sections are relative to their component.

| Component | Path | Framework |
|---|---|---|
| VSIX (VS 2022 / VS 2026) | `DynamicsCrm.DevKit.Vsix/` | .NET Framework 4.8 |
| VSIX (VS 2019 Lite) | `DynamicsCrm.DevKit.Vsix.2019/` | .NET Framework 4.7.2 |
| CLI (`devkit`) | `DynamicsCrm.DevKit.Cli/` | .NET 10.0 |
| Analyzers | `DynamicsCrm.DevKit.Analyzers/` | .NET Standard 2.0 |
| Shared (code generation + Dataverse) | `DynamicsCrm.DevKit.Shared/` | Shared Project (.shproj) |
| MCP server | `DynamicsCrm.DevKit.Cli/Mcp/` | Inside CLI |

- CLI entry: `Program.cs` → Spectre.Console.Cli `CommandApp`.
- VSIX entry: `DevKitPackage.cs`.
- Shared: `Helper.cs` and `XrmHelper.cs` are large by design; do not refactor unless asked.
- Analyzers inherit `BaseDiagnosticAnalyzer`; core files in `Core/`: `DiagnosticIdentifiers.cs`, `DiagnosticDescriptors.cs`, `AnalyzerHelper.cs`.

## CLI

`Commands/DevKitCommand<T>` handles connection, validation, header, output, and exit codes. Arguments derive from `Models/DevKitCommandArgs`; implementations in `Tasks/` implement `ITask`. MCP uses `Mcp/McpServerHost.cs` with `Tools/`, `Resources/`, and `Prompts/`.

| Command | Implementation |
|---|---|
| `generator` | `TaskGenerator` |
| `server` | `TaskServer` |
| `webresource` | `TaskWebResource` |
| `modelbuilder` | `TaskModelBuilder` |
| `solution` | `TaskPacSolutionPackager` |
| `pcf` | `PcfCommand` / `TaskPcf` |
| `report` | `ReportCommand` |
| `new-project` | `NewProjectCommand` |
| `new-item` | `NewItemCommand` |
| `auth` | `AuthCertCommand` |
| `tool` | `ToolDocCommand`, `ToolDocCodeCommand`, `ToolNUglifyCommand`, `ToolCoverageToXmlCommand`, `ToolSolutionLayerCommand` |
| `ai` | `AiInitCommand` (`devkit ai init`) |
| `mcp` | `McpServerHost` |

Deprecated: `plugin`, `workflow`, `dataprovider` → `server`; `datasource` → `server --type datasources`; `proxytype` → `modelbuilder`; `legacy-solution` → `solution`; `downloadwebresource` → `webresource --type download`; `downloadreport` → `report --type download`; `uploadreport` → `report --type upload`.

Normal CLI connection defaults: arguments take priority, with missing values filled from project `.env` (`DEVKIT_*` or `--env <id|alias|default>` selecting `DEVKIT_<id>_*` / `DEVKIT_<id>_ALIAS`); `--conn` takes precedence when connecting. Normal commands search upward from the resolved `--json` directory (falling back to the current directory if the `--json` tree has no `.env`). OS environment variables are not read for connection values. Auth types: `Interactive`, `DeviceCode`, `ClientSecret`, `Certificate`, `DefaultAzure`, `ManagedIdentity`, `WorkloadIdentity`, `AccessToken`, `FromPac`, `OAuth` (legacy), `AD` (on-prem).

MCP uses mutually exclusive configuration sources. The instance name with optional `--env <id|alias|default>` selects `.env` mode, searching from the process working directory upward to the drive root; multiple organizations are available only in this mode. Any other explicit configuration option (even empty/default-valued, including `--plain`, `--dry-run`, `--bypass-elicitation`, `--bypass-unsupported-elicitation`, and `--as-user`) selects args-only mode: one organization, complete connection arguments, no `.env` lookup/merge/discovery/policy/color. Combining `--env` with configuration options, or `--conn` with `--auth`, is an error. Informational modes do not start a server or require `.env` credentials.

## MCP

- MCP exposes one consolidated catalog of enabled tools. Verify names with `devkit mcp --tools`, built-in prompt playbooks with `devkit mcp --prompts`, and connection setup with `devkit mcp --setup-guide`. Each public tool method's `[McpServerTool(ReadOnly = ...)]` describes its behavior to clients. Dry-run is startup-only and protects mutations at execution time. Use `get_context` with `action=whoami` or `action=connections` for connection checks.
- Apply `[McpServerToolType]` only to tool classes, never helpers.
- Keep entry classes in `DynamicsCrm.DevKit.Cli.Mcp.Tools`; put extracted domain helpers in subnamespaces such as `Tools.Form`, `Tools.Ribbon`, and `Tools.SiteMap`.
- Maintain `DisabledToolSet` and `ToolResourceMap` in `McpServerHost.cs` when adding tools; use `nameof()` for tool type references.
- When editing `Mcp/Tools/`, preserve error text, output shape, structured result fields, and temp-file paths unless explicitly changed by the task.
- Mutating MCP tools that publish customizations must honor `payload.publish` (default `true`) via `PublishHelper` scoping, read unpublished drafts (`RetrieveUnpublished*` / `RetrieveAsIfPublished=true`) before backup/update, and return success with `published=false` when deferred rather than `*_publish_failed`; see `DynamicsCrm.DevKit.Docs/Mcp/Mcp-Publish-Flag-Review.md` for exceptions (`ribbon.rebuild_cache`, `theme`, `offline_profile`).

After editing `DynamicsCrm.DevKit.Cli/Mcp/**`, rebuild and reinstall using the devkit-skill-build-release-cli skill (`.agents/skills/devkit-skill-shared/scripts/Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release`).

A separate AI handles live MCP testing for MCP fixes. Skip the release skill's live MCP verification steps, including restarting the connector, calling `get_context(action="whoami")`, and running live MCP tool calls, unless the user explicitly requests live MCP testing. CLI build and artifact verification and explicitly requested unit tests still apply.

## Verification

For a requested full release verification, read and follow these two skills in order:

1. `devkit-skill-build-release`: wait for completion, verify installed CLI version and all three Analyzer/CLI/VSIX artifacts under `Published/<version>/`, and confirm temporary build-date replacements are restored.
2. `devkit-skill-code-coverage`: run `Run-Coverage.ps1` without `-Components` to build and test all four `*.UnitTests` projects: Cli, Vsix, Analyzers, and Vsix.2019. Allow roughly 5 minutes for coverage (an estimate, not a timeout); wait for completion. Report pass/fail per project, then measured line/branch/method coverage per assembly and HTML report locations. Report failures and any collected coverage; never infer success from the release build alone.

When the user explicitly requests a release without test verification, follow `devkit-skill-build-release-only` instead: it runs the current-date release script (`Release-DynamicsCrm-DevKit-CurrentDate.ps1`) with output verification only and skips the coverage pass by user decision.

For component-scoped changes, use the checks below; a full release still requires an explicit user request.

| Changed component | Required verification |
|---|---|
| Analyzers | `dotnet build DynamicsCrm.DevKit.Analyzers/DynamicsCrm.DevKit.Analyzers.csproj --configuration Debug --no-incremental`, then the devkit-skill-build-analyzer skill (`Run-Analyzer-Coverage.ps1`) |
| CLI | `dotnet build DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj`; run focused net10.0 tests |
| VSIX | Build with Visual Studio MSBuild, not `dotnet build` |

When CLI changes require refreshing the installed `devkit`, use the devkit-skill-build-release-cli skill (`Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release`). Release scripts restore date-replacement files in `finally`; still inspect the working tree afterward.

All test projects use MSTest and are named `DynamicsCrm.DevKit.<Component>.UnitTests` (plus `DynamicsCrm.DevKit.Cli.UnitTests.Slow` for slow CLI tests and `DynamicsCrm.DevKit.Tests.Shared` for cross-suite test helpers):

| Component | Test framework target / runner |
|---|---|
| `Cli` (Fast: `Cli.UnitTests`, Slow: `Cli.UnitTests.Slow`) | net10.0 |
| `Vsix`, `Analyzers` | net48 |
| `Vsix.2019` | net472, non-SDK; VS MSBuild + `vstest.console`, not `dotnet test` |

- **CLI Fast vs Slow test placement**:
  - Place fast, parallel-safe unit tests (`< 200ms` per method, `< 1s` per class) in `DynamicsCrm.DevKit.Cli.UnitTests`.
  - Place slow tests (`>= 200ms` per method or `>= 1s` per class), subprocess/E2E/template-build tests, Roslyn `CSharpCompilation`, `Process.Start`, `Thread.Sleep`, `Task.Delay`, `TcpListener`, or new `[DoNotParallelize]` tests in `DynamicsCrm.DevKit.Cli.UnitTests.Slow` (namespace `DynamicsCrm.DevKit.Cli.UnitTests.Slow.*`).
  - `FastSuitePolicyGateTests` in `DynamicsCrm.DevKit.Cli.UnitTests` enforces this statically; use `.agents/skills/devkit-skill-shared/scripts/Test-CliFastGate.ps1` for the optional TRX duration warning gate.
  - Daily/dev runs target `DynamicsCrm.DevKit.Cli.UnitTests`; `Run-Coverage.ps1` and full releases run both `Cli.UnitTests` and `Cli.UnitTests.Slow` and merge their Cobertura reports into one CLI coverage report.
- net10.0 suites run MethodLevel-parallel: mark shared-state classes `[DoNotParallelize]`. Preserve `WaitScalePercent` when adding slow metadata wait paths; tests set it to zero.
- Coverage entry point: `.agents/skills/devkit-skill-shared/scripts/Run-Coverage.ps1` (all four suites, or a subset such as `-Components Cli,Vsix`); follow the devkit-skill-code-coverage skill.

## Conventions

- Name `ServiceClient` variables `serviceClient`; `IOrganizationService` variables `orgService` (field `_orgService`); `IOrganizationServiceAsync2` variables `orgServiceAsync`.
- Prefer existing helpers in `DynamicsCrm.DevKit.Shared/` and `DynamicsCrm.DevKit.Cli/Mcp/Tools/Helper/` before creating new ones.
- Product documentation belongs in `DynamicsCrm.DevKit.Docs/{ComponentName}/` as `.md` (when the user says `Docs` / "folder Docs", it always refers to `DynamicsCrm.DevKit.Docs/`); agent skills belong in `.agents/skills/`.
