# Power Fx Formula Lab & Golden DSL Proof Runbook

> Companion AI runbook for [MCP-PowerFx-Formula-Lab.html](MCP-PowerFx-Formula-Lab.html).
> Target environment: `DEVKITV4`, entity `account`, solution `devkitv4`.

## Objective

1. Capture real Dataverse `SourceType = 3` (Power Fx Formula) metadata from 12 lab columns (`devkit_fx_*`) created by aP on `account` in `DEVKITV4`.
2. Verify & fix any edge cases in `FormulaReferenceHelper.ExtractFromPowerFx`, `GetTablesTool` (`formulaText` + `formulaDependencies`), and `ManageColumnTool` (e.g., Currency output support if Dataverse supports it).
3. Embed the captured Power Fx samples alongside the existing 67 XAML fixtures (`36 BR + 19 Calculated + 12 Rollup`) so all **79 real DEVKITV4 fixtures** are covered by **Golden DSL Proof Unit Tests** verifying exact DSL output (`ruleText` / `formulaText`), `formulaDependencies`, and strict Zero-XAML serialization.

---

## Step 1 — User (aP) creates 12 Power Fx columns on `account` (`devkitv4`)

| ID | Display Name | Logical Name (DEVKITV4) | Status | Formula |
|---|---|---|---|---|
| A01 | `DKFX-A01 Text Concat & Case` | `devkit_dkfxa01textconcatcase` | ✅ Created (`String`) | `Concatenate(Upper(Trim(v4_string)), " \| ", Lower(Left(name, 10)), " \| ", Right(name, 4), " \| ", Mid(name, 2, 3))` |
| A02 | `DKFX-A02 Text Search & Replace` | `devkit_fx_a02_text_adv` | 🔁 Fixed | `Substitute(Replace(v4_string, 1, 2, "DK"), "-", "_") & " [len=" & Text(Len(v4_string), "0") & "]"` |
| B01 | `DKFX-B01 Whole Number Math` | `devkit_dkfxb01wholenumbermath` | ✅ Created (`Decimal`) | `Abs(v4_integer) + Mod(numberofemployees, 10) + Int(v4_decimal) + Int(Value("42"))` |
| B02 | `DKFX-B02 Decimal Math & Round` | `devkit_dkfxb02decimalmathround` | ✅ Created (`Decimal`) | `Round((v4_decimal * 1.15) - RoundDown(v4_decimal / 3, 2) + RoundUp(v4_decimal, 0), 2)` |
| B03 | `DKFX-B03 Float Power & Sqrt` | `devkit_dkfxb03floatpowersqrt` | ✅ Created (`Double`) | `Sqrt(Abs(v4_decimal)) + Power(2, 3) + (v4_decimal * 10%)` |
| B04 | `DKFX-B04 Currency Calc` | `devkit_fx_b04_money` | 🔁 Fixed | `If(Decimal(creditlimit) > 0, (Decimal(creditlimit) + Decimal(revenue)) * 0.9, Decimal(v4_money))` |
| C01 | `DKFX-C01 Boolean Logic & Text Match` | `devkit_dkfxc01booleanlogictextmatch` | ✅ Created (`Boolean`) | `And(Not(creditonhold), Or(StartsWith(name, "A"), EndsWith(name, "Z"), v4_integer >= 10 && v4_integer <= 100), !IsBlank(v4_string))` |
| C02 | `DKFX-C02 Switch Choice` | `devkit_dkfxc02switchchoice` | ✅ Created (`String`) | `Switch(v4_optionset, global_v4_v4_category.'100000000', "Tier 1", global_v4_v4_category.'100000001', "Tier 2", If(IsBlank(sic), "N/A", sic))` |
| D01 | `DKFX-D01 DateTime Add` | `devkit_dkfxd01datetimeadd` | ✅ Created (`DateTime`) | `DateAdd(v4_datetime, 7, TimeUnit.Days)` |
| D02 | `DKFX-D02 DateDiff & Now` | `devkit_dkfxd02datediffnow` | ✅ Created (`Decimal`) | `DateDiff(v4_datetime, Now(), TimeUnit.Days) + Year(v4_dateonly) + Month(v4_dateonly) + Day(v4_dateonly)` |
| E01 | `DKFX-E01 Related N:1 Lookup` | `devkit_dkfxe01relatedn1lookup` | ✅ Created (`String`) | `If(IsBlank(primarycontactid.jobtitle), "No Title", primarycontactid.fullname & " (" & primarycontactid.jobtitle & ")")` |
| E02 | `DKFX-E02 Chaining Calc & Rollup + Comments` | `devkit_dkfxe02chainingcalcrollupcomments` | ✅ Created (`String`) | `// Ignore v4_memo in comment` + `\n` + `If(Decimal(devkit_ru_a01_sum_money) > 1000, "VIP: " & devkit_calc_a01_strfuncs, "STD: v4_string literal")` |

---

## Step 2 — AI harvests live metadata from DEVKITV4

1. Verify MCP is connected (`get_context(action="whoami")` on `DEVKITV4`).
2. Call `inspect_metadata(resource="tables", name="account", options={"detail_level":"full","filter":"devkit_fx_","include_relationships":false})` AND (if needed to inspect exact Dataverse attribute properties like `AttributeType`, `FormatName`, `MaxLength`, `Precision`, `Behavior`, `SourceType`) query `EntityDefinitions(LogicalName='account')/Attributes?$filter=startswith(LogicalName,'devkit_fx_')` via `execute_webapi`.
3. Save raw snapshots under `.Docs/PowerFx-Samples/` and embedded unit-test fixtures under `DynamicsCrm.DevKit.Cli.UnitTests/Cli/Mcp/ManageColumn/PowerFxFixtures/*.json` (registering `<EmbeddedResource>` in `DynamicsCrm.DevKit.Cli.UnitTests.csproj`).

---

## Step 3 — Audit & fix Power Fx edge cases found in real metadata

Inspect every captured Power Fx column against:
- `GetTablesTool.PopulateFormulaInfo`: confirms `sourceType == "PowerFx"`, `formulaText` matches Dataverse's exact stored `FormulaDefinition` cleanly.
- `FormulaReferenceHelper.ExtractFromPowerFx`:
  - Local column refs (including quoted display/logical names or `ThisRecord.*`)
  - Choice enum refs (`'v4_optionset (Accounts)'.'Category A'` — must resolve `v4_optionset`, must NOT false-match enum labels)
  - Lookup dot refs (`primarycontactid.emailaddress1`, `primarycontactid.fullname` → `byTable` entry with `table="contact"`, `viaLookup="primarycontactid"`)
  - Recursive chaining (`devkit_fx_e02_chain` → expands `devkit_ru_a01_sum_money` & `devkit_calc_a01_strfuncs` when present in `entityAttributes`)
  - Time functions (`UTCNow()`, `UTCToday()`, `Now()`, `Today()` → `timeDependent: true`)
  - Comment (`// ...`, `/* ... */`) and string literal (`"..."`) ignoring (no false-positive dependencies)
- `ManageColumnTool`: verify whether Dataverse supports `Money` output for Power Fx (`DKFX-B04`) and update validation/docs if needed.

---

## Step 4 — Build Golden DSL Proof Unit Tests (all 79 fixtures)

Create a unified Golden DSL Proof test suite in `DynamicsCrm.DevKit.Cli.UnitTests` covering:

1. **36 Business Rules** (`BusinessRuleFixtures/*.xml`):
   - Decompile every `.xml` fixture → render `ruleText` → serialize `BusinessRuleDetailEntry`.
   - Assert `xamlParseStatus == "complete"`, exact match against committed Golden DSL expectation for all 36 files, zero `<Activity`, and `"steps"` absent from serialized JSON.
2. **19 Calculated Columns** (`CalculatedFixtures/*.xml`):
   - Wrap each `.xml` fixture into `AttributeMetadata` (`SourceType = 1`) and run through `GetTablesTool(detail_level="full")`.
   - Assert `sourceType == "Calculated"`, exact match against committed Golden `formulaText` for all 19 files, non-null `formulaDependencies`, and zero `<Activity` / `rawFormulaDefinition` / `formulaDefinition` in JSON.
3. **12 Rollup Columns** (`RollupFixtures/*.xml`):
   - Wrap each `.xml` fixture into `AttributeMetadata` (`SourceType = 2`) and run through `GetTablesTool(detail_level="full")`.
   - Assert `sourceType == "Rollup"`, exact match against committed Golden `formulaText` for all 12 files (including `SOURCE WHERE ... TARGET WHERE ...`), non-null `formulaDependencies`, and zero `<Activity` / `rawFormulaDefinition` / `formulaDefinition` in JSON.
4. **12 Power Fx Columns** (`PowerFxFixtures/*.json`):
   - Load each fixture into `AttributeMetadata` (`SourceType = 3`) and run through `GetTablesTool(detail_level="full")`.
   - Assert `sourceType == "PowerFx"`, exact match against committed Golden `formulaText`, exact `formulaDependencies` (`byTable`, `viaLookup`, `timeDependent`, `hasCrossTableDependencies`), and zero XAML / legacy fields.

---

## Step 5 — Verify & rebuild CLI

1. Run `dotnet test DynamicsCrm.DevKit.Cli.UnitTests/DynamicsCrm.DevKit.Cli.UnitTests.csproj` (0 failed, 0 warnings).
2. If any `DynamicsCrm.DevKit.Cli/Mcp/**` file changed, run `devkit-skill-build-release-cli` (`Release.DynamicsCrm.DevKit.Cli.ps1 -Configuration Release`) and verify artifacts + restored `Const.cs`.
3. Update `.Docs/MCP-PowerFx-Formula-Lab.html` with harvested results and golden proof pass counts.
