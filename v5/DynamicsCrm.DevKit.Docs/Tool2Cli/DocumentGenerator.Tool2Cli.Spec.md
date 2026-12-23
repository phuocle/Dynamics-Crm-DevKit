# Implementation Spec: Migrate Document Generator from `DynamicsCrm.DevKit.Tool` to `DynamicsCrm.DevKit.Cli` (`devkit tool`) + DSL Integration

> **Target audience:** Autonomous coding AI executing this migration end-to-end without additional clarification.
> **Constraints from user (aP):**
> - Move Document Generation (`documentgenerator` + `documentcodegenerator`) from `DynamicsCrm.DevKit.Tool` to `DynamicsCrm.DevKit.Cli` under the new `devkit tool <subcommand>` branch.
> - Remove Document Generation completely from `DynamicsCrm.DevKit.Tool` and its unit tests.
> - **No backwards compatibility required** (neither `devkit-tool` nor `devkit` v5 has been released to production).
> - Integrate the existing MCP read-only DSL pipelines (Business Rules, Calculated, Rollup, Power Fx — with Boolean/OptionSet display names, duplicate `[value]` disambiguation, and `"Display Name" (entity)` lookups without GUIDs) directly into generated Markdown docs.
> - Prove everything with accurate unit tests in `DynamicsCrm.DevKit.Cli.UnitTests` and verify `DynamicsCrm.DevKit.Tool` + `DynamicsCrm.DevKit.Tool.UnitTests` still compile and pass cleanly.

---

## 1. CLI Command & Flag Design (`devkit tool`)

Register a new Spectre.Console.Cli branch `tool` in `DynamicsCrm.DevKit.Cli/Program.cs` (mirroring the existing `config.AddBranch("auth", ...)` pattern).

```csharp
config.AddBranch("tool", tool =>
{
    tool.SetDescription("Utility tools (Dataverse solution documentation, server-side code documentation)");

    tool.AddCommand<ToolDocCommand>("doc")
        .WithDescription("Generate Dataverse solution & entity documentation in Markdown (ERD, Global OptionSets, Calculated/Rollup/Power Fx/Business Rule DSL)")
        .WithExample(new[] { "tool", "doc", "--solution", "MySolution", "--out", "./docs" })
        .WithExample(new[] { "tool", "doc", "--conn", "AuthType=ClientSecret;...", "--solution", "MySolution", "--out", "./docs", "--timezone", "+7" });

    tool.AddCommand<ToolDocCodeCommand>("doc-code")
        .WithDescription("Generate server-side code documentation in Markdown from compiled assemblies ([DocumentMethod])")
        .WithExample(new[] { "tool", "doc-code", "--folder", "./bin/Debug", "--out", "./docs" })
        .WithExample(new[] { "tool", "doc-code", "--folder", "./bin/Debug", "--out", "./docs", "--devops", "AzureDevOps", "--org", "myorg", "--project", "MyProject" });
});
```

### 1.1 `devkit tool doc` (`ToolDocCommand` + `ToolDocCommandArgs`)
- **Base class:** `DevKitCommand<ToolDocCommandArgs>` (inherits full 11-auth-type connection + project `.env` `DEVKIT_*` + `--conn` + `--auth` + `--url` support).
- **Args class:** `ToolDocCommandArgs : DevKitCommandArgs`
  - `[CommandOption("--solution <SOLUTION>")]` (`Solution`, required): Dataverse solution unique name.
  - `[CommandOption("--out|-o <FOLDER>")]` (`Output`, required): Output directory for generated Markdown files.
  - `[CommandOption("--timezone <TIMEZONE>")]` (`TimeZone`, optional): Timezone override (e.g. `+7`, `-6`, `SE Asia Standard Time`). Defaults to `WhoAmI` user's Dataverse `usersettings.timezonecode`.
- **Validation:** Reject missing `--solution` or `--out` with `ExitCodes.ValidationError`.

### 1.2 `devkit tool doc-code` (`ToolDocCodeCommand` + `ToolDocCodeCommandArgs`)
- **Base class:** `AsyncCommand<ToolDocCodeCommandArgs>` (offline — does **NOT** require a Dataverse connection; mirror `AuthCertCommand`).
- **Args class:** `ToolDocCodeCommandArgs : CommandSettings`
  - `[CommandOption("--folder|-f <FOLDER>")]` (`Folder`, required): Folder containing compiled `.dll` assemblies to scan.
  - `[CommandOption("--out|-o <OUTPUT>")]` (`Output`, required): Output directory for generated Markdown files.
  - `[CommandOption("--devops <DEVOPS>")]` (`DevOps`, optional): `AzureDevOps`, `GitHub`, `Jira`, `Custom`.
  - `[CommandOption("--org <ORG>")]` (`Org`, optional): DevOps org / GitHub owner / Jira subdomain / Custom URL template (required when `--devops` is specified).
  - `[CommandOption("--project <PROJECT>")]` (`Project`, optional): DevOps project / GitHub repo.
- **Validation:** Reject missing `--folder`, missing `--out`, or `--devops` without `--org` with `ExitCodes.ValidationError`.

### 1.3 Help & Bare-command Handling
- Update `SpectreLog.WriteHelp()` (locate via grep for `WriteHelp` in `DynamicsCrm.DevKit.Cli/`) to document the `tool` branch (`devkit tool doc`, `devkit tool doc-code`).
- Check `ShouldShowBareCommandHelp` in `DynamicsCrm.DevKit.Cli/Program.cs` so bare `devkit tool` displays the `tool` branch help cleanly.

---

## 2. Package & Project Changes

### 2.1 `DynamicsCrm.DevKit.Cli/DynamicsCrm.DevKit.Cli.csproj`
Add `Mono.Cecil` (required by `TaskDocumentCodeGenerator` to inspect assemblies without loading them into the AppDomain):
```xml
<PackageReference Include="Mono.Cecil" Version="0.11.6" />
```

### 2.2 `DynamicsCrm.DevKit.Tool/DynamicsCrm.DevKit.Tool.csproj`
- Check if any remaining file in `DynamicsCrm.DevKit.Tool` references `Mono.Cecil`. If none do (only `TaskDocumentCodeGenerator` used it), remove `<PackageReference Include="Mono.Cecil" Version="0.11.6" />`.

---

## 3. Code Migration & DSL Integration Blueprint

### 3.1 Files to Create in `DynamicsCrm.DevKit.Cli/`

| New Path | Source / Purpose |
|---|---|
| `DynamicsCrm.DevKit.Cli/Models/ToolDocCommandArgs.cs` | Settings for `devkit tool doc` (inherits `DevKitCommandArgs`). |
| `DynamicsCrm.DevKit.Cli/Models/ToolDocCodeCommandArgs.cs` | Settings for `devkit tool doc-code` (inherits `CommandSettings`). |
| `DynamicsCrm.DevKit.Cli/Commands/ToolDocCommand.cs` | `DevKitCommand<ToolDocCommandArgs>` invoking `TaskDocumentGenerator.Run(serviceClient, ...)`. |
| `DynamicsCrm.DevKit.Cli/Commands/ToolDocCodeCommand.cs` | `AsyncCommand<ToolDocCodeCommandArgs>` invoking `TaskDocumentCodeGenerator.Run(...)`. |
| `DynamicsCrm.DevKit.Cli/Tasks/Tool/DocumentMetadataExtensions.cs` | Migrated from `DynamicsCrm.DevKit.Tool/Extensions/MetadataExtensions.cs` (namespace `DynamicsCrm.DevKit.Cli.Tasks.Tool`). |
| `DynamicsCrm.DevKit.Cli/Tasks/Tool/DocumentMethodEnums.cs` | `DocumentMethodStage` and `DocumentMethodMessage` enums migrated from `DynamicsCrm.DevKit.Tool/lib/DocumentMethodAttribute.cs` (only the enums are needed by Cecil mapping; `ProjectTemplates/CSharp/01.SharedProjectTemplate/DocumentMethodAttribute.cs` stays untouched). |
| `DynamicsCrm.DevKit.Cli/Tasks/Tool/TaskDocumentCodeGenerator.cs` | Migrated from `DynamicsCrm.DevKit.Tool/Tasks/TaskDocumentCodeGenerator.cs` (`DevOpsLinkBuilder` + `TaskDocumentCodeGenerator`). Replace `ToolConsole.MarkupLine` with `SpectreLog` / `AnsiConsole`. Update footer tool name to `DynamicsCrm.DevKit.Cli.Tool.DocCode` (or `Assembly.GetExecutingAssembly().GetName().Name + ".Tool.DocCode"`). |
| `DynamicsCrm.DevKit.Cli/Tasks/Tool/TaskDocumentGenerator.cs` | Migrated from `DynamicsCrm.DevKit.Tool/Tasks/TaskDocumentGenerator.cs` and **upgraded with the 4 DSL engines** detailed in Section 3.2. |

### 3.2 DSL Integration Details in `TaskDocumentGenerator.cs` (CRITICAL)

Because `TaskDocumentGenerator` already fetches all entities via `RetrieveAllEntitiesRequest { EntityFilters = EntityFilters.All }` into `metadataDict`:

1. **Create a zero-extra-roundtrip `DslOptionLabelResolver`:**
   ```csharp
   var labelResolver = new DslOptionLabelResolver(
       primaryEntity: null,
       entityLoader: entityName => metadataDict.TryGetValue(entityName.ToLowerInvariant(), out var found) ? found : null);
   ```
   This resolves Boolean (`Yes`/`No`, `Male`/`Female`, `Do Not Allow`/`Allow`), OptionSet/State/Status (`Category_A` when unique, `Category_A [100000099]` when duplicate), and related-entity attributes (`contact.statecode`, `contact.donotemail`, etc.) completely in-memory with **zero extra Dataverse calls**.

2. **Delete the legacy regex `ParseFormulaXml(...)` completely.** Replace Calculated & Rollup rendering (`## Calculated & Rollup Fields`) with:
   - Read raw definition via `FormulaColumnSpec.ReadDefinition(attr)` (from `DynamicsCrm.DevKit.Cli.Mcp.Tools.Models`).
   - For `attr.SourceType == 1` (Calculated):
     ```csharp
     var decompiled = CalculatedColumnXamlDecompiler.Decompile(rawFormula, labelResolver, entity.LogicalName);
     var dsl = !string.IsNullOrWhiteSpace(decompiled.FormulaText) ? decompiled.FormulaText : "*Definition not available*";
     ```
   - For `attr.SourceType == 2` (Rollup):
     ```csharp
     var decompiled = RollupColumnXamlDecompiler.Decompile(rawFormula, labelResolver, entity.LogicalName);
     var dsl = !string.IsNullOrWhiteSpace(decompiled.FormulaText) ? decompiled.FormulaText : "*Definition not available*";
     ```
   - **Markdown formatting for multiline DSL:** Calculated formulas often span multiple lines (`IF ...\nELSE IF ...\nELSE ...`). Inside a Markdown table cell, format multiline DSL cleanly (e.g. `<br/>` between lines inside code formatting or render a clean subsection/code block per formula column, or escape `|` as `\|` and `\n` as `<br/>` so Markdown tables never break!). Prefer escaping `|` and replacing newlines with `<br/>` inside the table cell OR rendering a `### <logicalName>` fenced `text` block when multiline — keep the exact choice consistent and explicitly tested!
   - **Dependencies (optional high-value metadata):** Call `FormulaReferenceHelper.ExtractDependencies(entity.LogicalName, attr, entity.Attributes)` to optionally display cross-table / time-dependent badges or referenced columns.

3. **Upgrade Power Fx rendering (`### Power Fx`):**
   - Read raw definition via `FormulaColumnSpec.ReadDefinition(attr)`.
   - Format with:
     ```csharp
     var dsl = PowerFxFormulaFormatter.Format(rawFormula, labelResolver, entity.LogicalName);
     ```
   - Escape pipes `|` and preserve readability so `global_v4_v4_category.'100000000'` renders as `global_v4_v4_category.'Category_A'` (or `'Category_A [100000099]'` on duplicate), and `v4_gender = true` renders as `v4_gender = Male`.

4. **Upgrade Business Rules (`### Business Rules`):**
   - In `GetBusinessRules(IOrganizationService service)`, add `<attribute name="xaml" />` to the `workflow` FetchXML (`category = 2`).
   - Add `public string RuleText { get; set; }` to `BusinessRuleInfo`.
   - Decompile each rule's `xaml` using the in-memory `labelResolver`:
     ```csharp
     var detail = new BusinessRuleDetailEntry { EntityName = primaryEntity, Name = name };
     BusinessRuleXamlDecompiler.Decompile(xaml, detail, null, labelResolver);
     var ruleText = BusinessRuleTextRenderer.Render(detail.Steps);
     ```
   - Render both the summary table (`# | Name | Scope | Status | Description`) AND, for every rule with non-empty `RuleText`, render its readable DSL block (e.g., `<details><summary><b>Rule Name</b> — Logic (DSL)</summary>` containing a fenced ````text` block with `ruleText`, preserving 2-space indentation, Boolean/OptionSet display names, and `"Display Name" (entity)` lookups with zero GUIDs and zero raw XAML!).
   - Also keep `GetSourceType(int? sourceType)` consistent (add `4 => "```AI Prompt```"` if encountered).
   - Keep `GlobalOptionSet.md` and `Erd.md` generation and idempotent footer comparison (`IsTheSame`) intact. Update `GetToolName()` to `Assembly.GetExecutingAssembly().GetName().Name + ".Tool.Doc"`.

---

## 4. Removal Inventory in `DynamicsCrm.DevKit.Tool`

Delete the following files from `DynamicsCrm.DevKit.Tool/`:
1. `DynamicsCrm.DevKit.Tool/Commands/DocumentGeneratorCommand.cs`
2. `DynamicsCrm.DevKit.Tool/Commands/DocumentCodeGeneratorCommand.cs`
3. `DynamicsCrm.DevKit.Tool/Tasks/TaskDocumentGenerator.cs`
4. `DynamicsCrm.DevKit.Tool/Tasks/TaskDocumentCodeGenerator.cs`
5. `DynamicsCrm.DevKit.Tool/Extensions/MetadataExtensions.cs`
6. `DynamicsCrm.DevKit.Tool/lib/DocumentMethodAttribute.cs`
7. `DynamicsCrm.DevKit.Tool/Test/bat/DocumentGenerator.bat` (if present and unused)
8. `DynamicsCrm.DevKit.Tool/Test/bat/DocumentCodeGenerator.bat` (if present and unused)
9. `DynamicsCrm.DevKit.Tool/Test/DocumentGenerator/` (sample output folder if unused by remaining commands)

Edit in `DynamicsCrm.DevKit.Tool/`:
- `DynamicsCrm.DevKit.Tool/Program.cs`: Remove `AddCommand<DocumentGeneratorCommand>("documentgenerator")`, `AddCommand<DocumentCodeGeneratorCommand>("documentcodegenerator")`, and their lines from `WriteHelp()`.
- `DynamicsCrm.DevKit.Tool/DynamicsCrm.DevKit.Tool.csproj`: Remove `Mono.Cecil` package reference if unused.
- `DynamicsCrm.DevKit.Tool/README.md`: Remove references to `documentgenerator` and `documentcodegenerator` (do NOT touch the `xxxx.yy.zz HH.mm.ss` placeholder if present).

Delete / migrate in `DynamicsCrm.DevKit.Tool.UnitTests/`:
- Move to `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Tool/` (and adapt namespaces/types):
  1. `TaskDocumentGeneratorTests.cs`
  2. `TaskDocumentGeneratorBranchTests.cs`
  3. `TaskDocumentCodeGeneratorTests.cs`
  4. `MetadataExtensionsTests.cs`
  5. `DevOpsLinkBuilderTests.cs`
- Update remaining `DynamicsCrm.DevKit.Tool.UnitTests/`:
  - `ProgramTests.cs`, `CommandExecuteTests.cs`, `CommandSettingsTests.cs`: remove assertions/cases referencing `documentgenerator` and `documentcodegenerator`.
  - Keep `FakeDataverseService.cs` if still used by `TaskCreateEntityTests` / `TaskSolutionLayerTests`.

---

## 5. Unit Test Proof Plan (`DynamicsCrm.DevKit.Cli.UnitTests`)

Create tests under `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Tool/`:

1. **`ToolDocCommandTests.cs` & `ToolDocCodeCommandTests.cs`**:
   - CLI parsing & validation for `devkit tool doc` (`--solution`, `--out`, `--timezone`, connection args) and `devkit tool doc-code` (`--folder`, `--out`, `--devops`, `--org`, `--project`).
   - Verify `devkit tool --help` lists `doc` and `doc-code`.
2. **`TaskDocumentGeneratorDslTests.cs`** (new dedicated DSL proof using real embedded fixtures from `BusinessRuleFixtures.*`, `CalculatedColumnFixtures.*`, `RollupColumnFixtures.*`, `PowerFxColumnFixtures.*` or minimal representative XAML):
   - **Calculated Column in `<entity>.md`**: proves `IF v4_optionset = Category_A [100000000] ... ELSE IF v4_optionset = Category_B ...`, Boolean condition (`creditonhold = Yes`), Boolean return (`THEN Male ELSE Female`), and related entity (`primarycontactid.donotemail = Do Not Allow`). Asserts zero raw `<Activity` / `<mxswa:` XAML.
   - **Rollup Column in `<entity>.md`**: proves `SUM(contact.numberofchildren via contact_customer_accounts [HIERARCHY account_parent_account] SOURCE WHERE creditonhold = No ... TARGET WHERE statecode = Active AND donotemail = Do Not Allow ...)`.
   - **Power Fx Column in `<entity>.md`**: proves `Switch(v4_optionset, global_v4_v4_category.'Category_A [100000000]', ..., global_v4_v4_category.'Category_B', ...)` and Boolean comparisons resolved while string literals & comments remain intact.
   - **Business Rule in `<entity>.md`**: proves `ruleText` is rendered with Boolean display name (`Yes`/`Male`), OptionSet unique vs duplicate (`Category_B` vs `Category_A [100000000]`), Lookup display name (`"Abagail Keebler" (contact)` with zero GUIDs and zero `&#160;` HTML entities), and zero raw XAML.
3. **Migrated legacy tests** (`TaskDocumentGeneratorTests`, `TaskDocumentGeneratorBranchTests`, `TaskDocumentCodeGeneratorTests`, `DocumentMetadataExtensionsTests`, `DevOpsLinkBuilderTests`):
   - Prove ERD `classDiagram`, `GlobalOptionSet.md`, `Server-Side Code` merge from `doc-code`, timezone resolution, idempotent timestamp footer (`IsTheSame`), and DevOps link builders all pass with 0 regressions.

---

## 6. Verification Checklist (Execute in Order)

1. Build & test `DynamicsCrm.DevKit.Cli.UnitTests`:
   ```powershell
   dotnet test DynamicsCrm.DevKit.Cli.UnitTests\DynamicsCrm.DevKit.Cli.UnitTests.csproj --filter "FullyQualifiedName~Cli.Tool|FullyQualifiedName~DslOptionAndBooleanLabelTests|FullyQualifiedName~FormulaAndRuleGoldenDslProofTests" --verbosity minimal
   ```
2. Build & test `DynamicsCrm.DevKit.Tool` and `DynamicsCrm.DevKit.Tool.UnitTests` to confirm clean removal with zero broken references:
   ```powershell
   dotnet test DynamicsCrm.DevKit.Tool.UnitTests\DynamicsCrm.DevKit.Tool.UnitTests.csproj --verbosity minimal
   ```
3. Rebuild and reinstall the `devkit` CLI Release artifact via `devkit-skill-build-release-cli`:
   ```powershell
   & ".\.agents\skills\devkit-skill-shared\scripts\Release.DynamicsCrm.DevKit.Cli.ps1" -Configuration Release
   ```
4. Verify CLI help output renders cleanly:
   ```powershell
   devkit tool --help
   devkit tool doc --help
   devkit tool doc-code --help
   ```
5. Verify `DynamicsCrm.DevKit.Shared/Const.cs` still has `xxxx.yy.zz HH.mm.ss` restored and inspect `git status --short`.

---

## 7. Execution Status (Phase 1 — Completed 2026-12-23)

- [x] Added `devkit tool doc` and `devkit tool doc-code` to `DynamicsCrm.DevKit.Cli` (`Program.cs`, `SpectreLog.cs`, `Models/`, `Commands/`, `Tasks/Tool/`, `Mono.Cecil 0.11.6`).
- [x] Integrated all 4 shared MCP DSL engines (`DslOptionLabelResolver`, `CalculatedColumnXamlDecompiler`, `RollupColumnXamlDecompiler`, `PowerFxFormulaFormatter`, `BusinessRuleXamlDecompiler` + `BusinessRuleTextRenderer`) with zero extra Dataverse round-trips and deleted legacy regex `ParseFormulaXml`.
- [x] Removed `documentgenerator`, `documentcodegenerator`, `MetadataExtensions`, `DocumentMethodAttribute`, `Mono.Cecil`, and corresponding tests from `DynamicsCrm.DevKit.Tool` / `DynamicsCrm.DevKit.Tool.UnitTests`.
- [x] Verified `DynamicsCrm.DevKit.Cli.UnitTests` (`21 / 21` passed) and `DynamicsCrm.DevKit.Tool.UnitTests` (`194 / 194` passed).
- [x] Rebuilt & installed `devkit` CLI Release (`0 warnings, 0 errors`, `Const.cs` restored, `devkit tool --help` / `doc --help` / `doc-code --help` verified).
- [x] Real-world verified on `D:\azure\abiz\Union-Hub` (`.env` auto-loaded, 22 Markdown files generated, zero raw XAML, Business Rule `IF contact.abiz_is_union_member = No`, Rollup `via <relationship>`, Calculated, Power Fx, and 3 Server-Side Code merges verified).

---

## 8. Phase 2 Completed & Phase 3 Proposal (Awaiting aP Approval)

- [x] **Phase 2 Completed:**
  - Moved `nuglify` → `devkit tool nuglify` (`NUglify 1.23.6`), `coveragetoxml` → `devkit tool coverage-to-xml`, and `solutionlayer` → `devkit tool solution-layer` (`DevKitCommand<T>` + `System.Text.Json`, expanding Include-All entities & batching 200 requests/call) into `DynamicsCrm.DevKit.Cli`, removed from `DynamicsCrm.DevKit.Tool`.
  - Retired `decrypt` (CLI auto-decrypts secrets) and `createentity` (superseded by MCP `manage_schema`).
  - Verified `Cli.UnitTests` (`17/17` passed), `Tool.UnitTests` (`164/164` passed), CLI Release build/install (`0 warnings, 0 errors`, `Const.cs` restored), and `devkit tool --help` (`doc`, `doc-code`, `nuglify`, `coverage-to-xml`, `solution-layer`).
- [ ] **Phase 3 — Sunset `DynamicsCrm.DevKit.Tool` (awaiting aP approval):**
  - Remove `DynamicsCrm.DevKit.Tool` and `DynamicsCrm.DevKit.Tool.UnitTests` projects from solution, remove `Release.DynamicsCrm.DevKit.Tool.ps1` / `devkit-skill-build-tool`, and update `AGENTS.md`, `DevKit.ReleaseConfig.json`, `Run-Coverage.ps1`, and release skills to the 3 remaining components (Analyzer, CLI, VSIX).

