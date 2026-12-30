# manage_commanding(resource='ribbon'): classic RibbonDiffXml operations

## `operation_contract` — Operation contract

Use `manage_commanding(resource='ribbon')` for classic ribbon customizations; `manage_commanding(resource='command')` manages modern appaction commands. First use `buttons` or `detail` for the entity to inspect existing controls and obtain IDs. Verify JS and image web resources with `manage_assets(resource='webresource')`. Do not invent IDs, names, functions, or operation fields.

Use tool-level `action='update'` and a non-empty JSON array in `payload.operations`. Each operation has its own `action`. JSON property names below are case-sensitive. Operations execute in array order.

Before adding or changing JS handlers, verify functions and parameters using `ribbon_js`. For enable/display rules and translations see `ribbon_rules`. For preload order and updates see `ribbon_dependencies`.

```json
{"resource":"ribbon","action":"update","entity_name":"account",
 "payload":{"operations":[{"action":"add_flyout_static","surface":"main_grid","label":"Actions",
 "items":[{"label":"Review","library":"prefix_/review.js","function":"Example.review",
 "enable_library":"prefix_/review.js","enable_function":"Example.canReview",
 "dependency_libraries":["prefix_/shared.js"]}]}]}}
```

`surface` is `form`, `main_grid`, or `sub_grid`. Optional placement overrides supported on `add_button`, `add_split_button`, `add_flyout_static`, and `add_flyout_dynamic`: `group` (e.g. `"ExportData"`, `"Management"`, `"Save"`, `"Actions"`, or `"MainTab.ExportData"`), `location` (exact RibbonDiffXml Location string; `{entity}` expands to the entity name or `{!EntityLogicalName}` for ApplicationRibbon), and `template_alias` (defaults to `"isv"` for `Save`/`Actions`, and automatically defaults to `"o1"` for other OOB groups such as `ExportData` or `Management`).

For `add_flyout_dynamic` and `update_flyout_dynamic` fields, parameter defaults and examples for entity ribbons and global `ApplicationRibbon`, read `dynamic_flyout`.

JS `library`, `populate_library`, and `enable_library` are web resource names; `function` is the click handler, `populate_function` builds dynamic flyout XML, and `enable_function` is the enable-rule handler. Resource names resolve by display name first, then logical/unique/schema name; ambiguous matches fail.

- `add_button`: required `surface`, `label`, `library`, `function`, and either `enable_library`+`enable_function` or at least one structured/platform rule (`enable_rules`, `display_rules`, `platform_enable_rules`). Optional `parameters` (click JS parameter list), `enable_parameters` (CustomRule parameter list; defaults to click `parameters`), `translations` (e.g. `{"1033":"Approve","1066":"Duyệt"}`), `tooltip_title_translations`, `tooltip_description_translations`, `dependency_libraries`, `modern_image` (image web resource), `tooltip_title`, `tooltip_description`, `sequence` (integer; default 85). On `main_grid` or `sub_grid` only, `selection_min` and `selection_max` are optional nonnegative integers for a selection count rule; minimum must not exceed maximum. These selection fields are supported on add, not update.
- `update_button`: identify a custom button using `button_id` or `label`. With `button_id`, `label` is the new label; when using `label` to identify it, use `new_label` to rename. Supply at least one of the new label, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `library`, `function`, `parameters`, `enable_library`, `enable_function`, `enable_parameters`, `enable_rules`, `display_rules`, `platform_enable_rules`, `dependency_libraries`, `modern_image`, `tooltip_title`, `tooltip_description`, or `sequence`. Updating OOB buttons is unsupported.
- `hide_button`, `show_button`: require `button_id` from `buttons`; work with OOB or custom buttons. For custom buttons hide uses an always-disabled enable rule; for OOB it adds a HideCustomAction.
- `uncustomise_button`: requires `button_id`. Removes any unmanaged `HideCustomAction`, `CustomAction`, or unmanaged OOB `CommandDefinition` override (e.g. from `add_oob_enable_rule`) for that button along with unreferenced `CommandDefinition`, `EnableRule`/`DisplayRule`, and `LocLabel` entries (restoring OOB behavior cleanly; idempotent).
- `add_oob_enable_rule` adds a condition to an OOB button on an entity ribbon or global `applicationribbon`. Use `command_id` from the `command` field of `action='buttons'` (e.g. `Mscrm.RunReportReport`, `Mscrm.ReportMenu.Form`, `Mscrm.ReportMenu.Grid`) or supply `button_id` to resolve its command. Provide `enable_library` and `enable_function`, structured `enable_rules`, or both. Optional fields include `enable_parameters` (default `[]`), `enable_rule_id` (default `devkit.<scope>.<commandSlug>.OobEnableRule`), `default` (true), `preload` (false) and `dependency_libraries`. See `ribbon_dependencies` for preload order. If the command has no local override, DevKit copies its `CommandDefinition` from Dataverse `ribboncommand` (fallback `ribboncommands`) into `RibbonDiffXml`, preserving the original rules and actions. Reusing the same `enable_rule_id` replaces the rule without duplicating its reference.
- `remove_oob_enable_rule`: requires `command_id` or `button_id`, plus optional `enable_rule_id`. Removes the specified EnableRule (or, when `enable_rule_id` is omitted or no custom rules remain on the OOB command, removes the entire unmanaged OOB `<CommandDefinition>` override) and cleans up unreferenced rule definitions. Idempotent.
- `add_split_button`: required `surface`, `label`, `library`, `function`, non-empty `items` array, and either `enable_library`+`enable_function` or at least one structured/platform rule (`enable_rules`, `display_rules`, `platform_enable_rules`). The handler fields describe the split button's main action. Each item requires `label`, `library`, `function`, and either `enable_library`+`enable_function` or structured/platform rules; optional item fields are `parameters`, `enable_parameters`, `enable_rules`, `display_rules`, `platform_enable_rules`, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `dependency_libraries`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence`. Parent optional fields are `parameters`, `enable_parameters`, `enable_rules`, `display_rules`, `platform_enable_rules`, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `dependency_libraries`, `modern_image`, `tooltip_title`, `tooltip_description`, and `sequence` (default 85).
- `add_flyout_static`: required `surface`, `label`, and non-empty `items` array. Each item has the same required and optional fields as an `add_split_button` item. Parent optional fields: `enable_rules`, `display_rules`, `platform_enable_rules`, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence` (default 85), `group`, `location`, `template_alias`.
- `update_split_button`: identify by `split_button_id` or `label`; `update_flyout_static`: identify by `flyout_id` or `label`. With an ID, `label` is the new label; when identifying by label, use `new_label` to rename. Both accept `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `enable_rules`, `display_rules`, `platform_enable_rules`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence`, and `items` updates. The split button also accepts `library`, `function`, `parameters`, `enable_library`, `enable_function`, `enable_parameters`, and `dependency_libraries` for its main action. Each item update identifies an existing item by `item_label` and can set `label` (new label), `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `enable_rules`, `display_rules`, `platform_enable_rules`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence`, `library`, `function`, `parameters`, `enable_library`, `enable_function`, `enable_parameters`, or `dependency_libraries`. These item updates do not add new items.
- `hide_flyout_item`, `show_flyout_item`: require `item_label` and either `flyout_id` or `flyout_label` for an existing flyout anchor. These operations target the item's generated button and toggle its always-disabled rule.
- **Tabs, Groups, Scaling & TabDisplayRules**: `add_tab`, `update_tab`, `remove_tab`, `add_group`, `update_group`, `remove_group`, `set_scaling` (validates every `MaxSize`/`Scale` `group_id` against declared Groups, layout template `size`, unique IDs and `sequence` before mutating XML), `set_tab_display_rule` / `add_tab_display_rule` / `remove_tab_display_rule` (entity scope allows `EntityRule`; `applicationribbon` allows `EntityRule` and `PageRule`).
- **`<Url>` actions on `add_button` / `update_button`**: supply `url: { address, win_mode?, win_params?, pass_params?, parameters? }` (or `url_address`). Dangerous URI schemes (`javascript:`, `vbscript:`, `data:`, `file:`, `blob:`, `about:`) are rejected. Existing actions (such as `<JavaScriptFunction>`) are preserved unless `replace_actions: true`.

The tool validates XSD and pre-publish semantic rules (empty rules, invalid `OrRule`, invalid JS identifiers, bare `$webresource:`, invalid `Url` parameters), backs up, imports (with automatic retry on `0x8004f00e` customization locks), then always executes `PublishAll` asynchronously (on both `update` and `undo`, unless `payload.publish=false` for deferred batching); follow the returned wait/poll instructions using `inspect_diagnostics(resource='system_jobs')` before reading back with `buttons` or `detail`. Pass the returned `backupPath` in `payload.backup_path` for `action='undo'` (cross-environment backups are hard-blocked). On update, `payload.ribbonxml` accepts inline RibbonDiffXml or a file path and preserves existing elements absent from the patch. `payload.operations` takes precedence when both are supplied. `list`, `buttons`, and `detail` (and startup dry-run previews) read published `ribbondiff`/`ribboncommand`/`ribbonrule` (fallback plural) without mutating the org; `list` accepts optional `solution_name` to filter managed or unmanaged solution ribbons; `buttons` exposes each control's `command` (`CommandDefinition` ID) and enriches OOB buttons with managed `$LocLabels:` and `managedSolutionName` provenance.

`rebuild_cache` rejects `payload.publish=false` before importing anything. The marker publish and final PublishAll are both required. Deferred `update` and `undo` do not start a job. Combine related operations because ribbon reads may still show the published layer.

Use `action='rebuild_cache'` with `entity_name` when an entity's UCI `ribbonclientmetadata` is stale (for example, rendering fallback `LabelText` or a puzzle icon after importing a managed `ApplicationRibbon` solution on an entity with no unmanaged `ribbondiff`). It requires no JS web resource: it saves a standard `.ribbon.json` backup (`backupPath`), imports a minimal temporary `<LocLabel>` marker and publishes the entity ribbon to force recompilation, then restores the exact original `RibbonDiffXml` and triggers final `PublishAll` asynchronously. Supports server-level dry-run; if restore fails after the marker import, run `action='undo'` with the returned `backupPath`.

## `ribbon_js` — Pre-check JS functions and parameter mapping

For `manage_commanding(resource='ribbon')` operations see `operation_contract`. For preload libraries see `ribbon_dependencies`. Dynamic flyouts use different click and populate defaults. Check `dynamic_flyout` for both handlers.

For buttons, split buttons and static flyouts, before adding or changing JS handlers:
1. Verify the JS web resource exists and inspect its JS source (from the local workspace if present, or via `manage_assets(resource='webresource', action='detail')`) to confirm both the click `function` and `enable_function` exist with exact spelling/namespace.
2. Inspect each function's parameter list and body separately (click vs enable) and pass explicit `parameters` and `enable_parameters` matching the actual signature:
   - 0-argument function `()` → pass `[]` explicitly (omitting falls back to Smart Defaults: `["PrimaryControl"]` on `form`, `["SelectedControl","SelectedControlSelectedItemIds"]` on `main_grid`/`sub_grid`).
   - Map each argument to the matching `CrmParameter` (`"PrimaryControl"` for `formContext`/`primaryControl`, `"SelectedControl"` for `gridControl`, `"SelectedControlSelectedItemIds"` for GUID array, `"SelectedControlSelectedItemReferences"` for `{Id, Name, TypeName}` array, `"SelectedControlSelectedItemCount"` for count, `"PrimaryEntityTypeName"`/`"SelectedEntityTypeName"` for table name, `"FirstPrimaryItemId"`/`"FirstSelectedItemId"` for single record ID) or typed static object (`{"string":...}`, `{"bool":...}`, `{"int":...}`, `{"decimal":...}`).
   - If the click and enable functions take different arguments, specify `parameters` and `enable_parameters` independently.
3. If the JS is minified or a static parameter value cannot be inferred safely, ask the user before calling `update`.

## `ribbon_rules` — Structured rules, platform rules and translations

See `operation_contract` for ribbon operations and `ribbon_js` for handler checks.

- `platform_enable_rules`: array of OOB App Ribbon enable rule IDs (`"Mscrm.ShowOnGridAndQuickAction"`, `"Mscrm.ShowOnGrid"`, `"Mscrm.ShowOnQuickAction"`).
- `enable_rules` / `display_rules`: arrays of structured rule objects with `kind` (and optional `default` / `invert` booleans). Supported kinds:
  - `FormStateRule` (Enable & Display): `state` (`Create`, `Existing`, `ReadOnly`, `Disabled`, `BulkEdit`)
  - `ValueRule` (Enable & Display): `field`, `value`
  - `EntityPrivilegeRule` (Display-only): `privilege_type` (`Create|Read|Write|Delete|Assign|Share|Append|AppendTo`), `privilege_depth` (`None|Basic|Local|Deep|Global`), optional `entity_name`, `applies_to` (`PrimaryEntity|SelectedEntity`)
  - `RecordPrivilegeRule` (Enable-only): `privilege_type`, optional `applies_to` (`PrimaryEntity`)
  - `SelectionCountRule` (Enable-only): `minimum`, `maximum`, optional `applies_to`
  - `CustomRule` (Enable-only): `library`, `function`, optional `parameters`
  - `PageRule` (Enable & Display): `address`, optional `default`/`invert`
  - `CrmClientTypeRule` (Enable & Display): `type` (`Web|Outlook`), optional `default`/`invert`
  - `EntityPropertyRule` (Display-only): `property_name`, `property_value` (bool), optional `entity_name`, `applies_to`, `default`/`invert`
  - `MiscellaneousPrivilegeRule` (Display-only): `privilege_name`, optional `privilege_depth`, `default`/`invert`
  - `OrRule` (Enable & Display): `or` array of >= 2 branches for newly created rules (each a rule object or non-empty array of rule objects; nested `OrRule` is rejected with exact path; untouched legacy 1-branch `OrRule` in existing XML is preserved)
- `translations` (plus `tooltip_title_translations`, `tooltip_description_translations`): JSON object mapping positive integer LCID strings to localized text (e.g. `{"1033":"Approve","1066":"Duyệt"}`). On `update_button`, `update_split_button`, and `update_flyout_static`, existing LCID titles are preserved and merged.
- For conditional hiding/gating of OOB buttons (e.g. hiding OOB `Run Report` only in specific apps), use `add_oob_enable_rule` with `command_id` (from `action='buttons'` `command` field) or `button_id`, `enable_library`+`enable_function`, `default: true`, and `preload: true` when the JS library is not loaded on the form/grid yet. Use `remove_oob_enable_rule` or `uncustomise_button` to revert cleanly.

## `ribbon_dependencies` — JavaScript dependency libraries

For ribbon operation fields see `operation_contract`. Verify handlers using `ribbon_js`.

For `add_oob_enable_rule`, set `preload` to `true` to load `enable_library` before evaluating the enable conditions. DevKit emits the dependency rules first, then the preload rule `<CustomRule FunctionName="isNaN" Library="$webresource:<enable_library>" Default="true" />`, followed by the structured rules and the enable handler. The preload rule uses `Default="true"` independently of the handler's `default` setting.

Set `dependency_libraries` to an ordered array of existing JavaScript web resource display names or unique names. Unique names can be passed with or without the `$webresource:` prefix. Each distinct library produces an `isNaN` `CustomRule` with `Default="true"` and an `isNaN` `JavaScriptFunction` before the main handlers. List prerequisite libraries first. Set the array separately for each split button action or menu item that needs dependencies. This lets a `main_grid` or `sub_grid` button load dependencies when no form has been opened.

On updates, supplying `dependency_libraries` replaces the current preload list. Omit the field to keep that list, or supply `[]` to clear it.
## `dynamic_flyout` — Dynamic FlyoutAnchor and Global ApplicationRibbon

Use `operation_contract` for the update envelope, placement and publishing. Verify the populate, click and any enable functions against their JavaScript signatures before changing handlers.

`add_flyout_dynamic` and `update_flyout_dynamic` work identically on **any single entity** (`entity_name="account"`, `"cr_invoice"`, etc. — default choice for table-specific dynamic menus) **and** on the **global `ApplicationRibbon`** (`entity_name="applicationribbon"` or `"global"` — use when one dynamic menu should appear across multiple tables, e.g. Dynamic Reports).

- `add_flyout_dynamic`: dynamic `FlyoutAnchor` (`PopulateDynamically="true"` + `PopulateQueryCommand`) with an automatic UCI fallback `<Menu>` button registering the click command so Unified Interface enables dynamically generated items. Required: `surface`, `label`, `populate_library`, `populate_function` (populates `CommandProperties.PopulationXML`), `library`, `function` (runs when a generated menu item is clicked). Optional: `enable_library`+`enable_function` (paired), `enable_default` (boolean for CustomRule `Default`), `enable_parameters`, `populate_parameters` (default `["CommandProperties","PrimaryControl","PrimaryEntityTypeName"]` on `form`, `["CommandProperties","SelectedControl","SelectedEntityTypeName"]` on grids), `parameters` (click params; default `["CommandProperties","PrimaryControl","PrimaryEntityTypeName","PrimaryItemIds"]` on `form`, `["CommandProperties","SelectedControl","SelectedEntityTypeName","SelectedControlSelectedItemIds"]` on grids), `enable_rules`, `display_rules`, `platform_enable_rules`, `dependency_libraries` (preloaded on enable rule, populate command, and click command), `populate_only_once` (boolean; default `false`), `run_command_id` (optional explicit click command ID; default `devkit.<scope>.<slug>.<surface>.Run.Command`), `group`, `location`, `template_alias`, `modern_image`, `tooltip_title`, `tooltip_description`, `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `sequence` (default 85). **UCI note**: in `populate_function`, prefix each dynamic `<Button Command="...">` with the 3-part UCI scope prefix from `commandProperties.SourceControlId` (`parts[0]|parts[1]|parts[2]|<run_command_id>`), otherwise UCI marks generated items hidden.
- `update_flyout_dynamic`: identify an existing dynamic flyout by `flyout_id` or `label`. With `flyout_id`, `label` is the new label; when identifying by `label`, use `new_label` to rename. Accepts `translations`, `tooltip_title_translations`, `tooltip_description_translations`, `modern_image`, `tooltip_title`, `tooltip_description`, `sequence`, `template_alias`, `populate_only_once`, `populate_library`, `populate_function`, `populate_parameters`, `library`, `function`, `parameters`, `enable_library`, `enable_function`, `enable_parameters`, `enable_rules`, `display_rules`, `platform_enable_rules`, and `dependency_libraries`.

### Global ApplicationRibbon (`entity_name="applicationribbon"`)

- Uses solution component type `50` (`schemaName=":RibbonDiffXml"`, `behavior="0"`) and root `<ImportExportXml><RibbonDiffXml>` with empty `<Entities />`.
- Locations automatically expand to `{!EntityLogicalName}` (e.g. `Mscrm.Form.{!EntityLogicalName}.MainTab.ExportData.Controls._children`), while generated IDs use scope `App` (`devkit.App.<Slug>.<Surface>.*`).
- Always scope global buttons via `enable_library` + `enable_function` (checking `Xrm.Utility.getGlobalContext().getCurrentAppProperties().uniqueName`) so the button only renders in the intended Model-Driven App(s).
- On Form, to show the button on **Inactive / Read-only** records too, use `display_rules: [{"kind":"FormStateRule","state":"Create","invert":true}]` instead of `state:"Existing"`.
- Passing a non-default OOB `group` (`ExportData`, `Management`, `Collaborate`, `Workflow`) automatically defaults `template_alias` to `"o1"` (default `Save`/`Actions` keep `"isv"`).

### Why no hidden dummy button is needed

Unified Interface (UCI) only loads `CommandDefinition` entries referenced by a static control at page load. `add_flyout_dynamic` automatically embeds a static fallback `<Menu><Button Command="<run_command_id>" /></Menu>` inside `<FlyoutAnchor PopulateDynamically="true">`, which registers `run_command_id` cleanly in UCI's Command Catalog and is completely replaced at runtime by `PopulationXML`.

### JSON Example (works for entity `"account"` or `"applicationribbon"`)

```json
{
  "resource": "ribbon",
  "action": "update",
  "entity_name": "applicationribbon",
  "payload": {
    "operations": [
      {
        "action": "add_flyout_dynamic",
        "surface": "form",
        "label": "Reports",
        "group": "ExportData",
        "sequence": 35,
        "modern_image": "prefix_/images/report.svg",
        "dependency_libraries": ["prefix_/lib/shared.js"],
        "enable_library": "prefix_/lib/shared.js",
        "enable_function": "Shared.CanShowDynamicReports",
        "enable_default": false,
        "enable_parameters": ["PrimaryControl", "PrimaryEntityTypeName", { "string": "form" }],
        "display_rules": [{ "kind": "FormStateRule", "state": "Create", "invert": true }],
        "populate_library": "prefix_/lib/shared.js",
        "populate_function": "Shared.PopulateDynamicReports",
        "populate_parameters": ["CommandProperties", "PrimaryControl", "PrimaryEntityTypeName", { "string": "form" }],
        "library": "prefix_/lib/shared.js",
        "function": "Shared.ClickDynamicReport",
        "parameters": ["CommandProperties", "PrimaryControl", "PrimaryEntityTypeName", "PrimaryItemIds", { "string": "form" }],
        "run_command_id": "prefix.App.Reports.Form.Run.Command"
      }
    ]
  }
}
```

On `main_grid` and `sub_grid`, add `"enable_rules": [{"kind":"SelectionCountRule","applies_to":"SelectedEntity","minimum":1,"maximum":1}]` (evaluated before the async JS enable rule for fast short-circuit) and pass `SelectedControl`, `SelectedEntityTypeName`, `SelectedControlSelectedItemIds`. When `enable_rules` includes a `SelectionCountRule` on `main_grid` or `sub_grid`, `add_flyout_dynamic` and `update_flyout_dynamic` automatically attach the `StructuredEnableRule` reference to `run_command_id`'s `<EnableRules>` as well (and remove it if `enable_rules` clears it) so UCI treats dynamically generated child items as item-level commands instead of hiding them when rows are selected.

### JavaScript UCI Golden Pattern (`SourceControlId` + `CommandValueId`)

In `populate_function`, every dynamic `<Button Command="...">` **MUST** include the 3-part UCI scope prefix from `commandProperties.SourceControlId` (`parts[0]|parts[1]|parts[2]|<run_command_id>`), otherwise UCI marks all generated items `(hidden)` and hangs on `Loading...`:

```javascript
async function canShowDynamic(control, entityName, surface) {
  const app = await Xrm.Utility.getGlobalContext().getCurrentAppProperties();
  if (app?.uniqueName?.toLowerCase() !== "my_app_unique_name") return false;
  const items = await loadItemsForEntity(entityName);
  return items.length > 0; // warm short cache so populate is instant
}

function populateDynamic(commandProperties, control, entityName, surface) {
  const baseCmd = "prefix.App.Reports.Form.Run.Command"; // matches run_command_id (or default devkit.<scope>.<slug>.<surface>.Run.Command)
  const parts = String(commandProperties?.SourceControlId || "").split("|");
  const scopedCmd = parts.length > 3 ? `${parts[0]}|${parts[1]}|${parts[2]}|${baseCmd}` : baseCmd;
  return loadItemsForEntity(entityName).then(items => {
    const btns = items.map((it, i) =>
      `<Button Id="prefix.Dyn.${i}" Command="${scopedCmd}" CommandValueId="${it.id}" LabelText="${escapeXml(it.name)}" Sequence="${(i + 1) * 10}" />`
    ).join("");
    commandProperties.PopulationXML = `<Menu Id="prefix.Dyn.Menu"><MenuSection Id="prefix.Dyn.Sec" Sequence="10" DisplayMode="Menu16"><Controls Id="prefix.Dyn.Ctrls">${btns}</Controls></MenuSection></Menu>`;
  });
}

function clickDynamic(commandProperties, control, entityName, selectedIds, surface) {
  const itemId = commandProperties?.CommandValueId;
  const recordId = (control?.data?.entity?.getId?.() || selectedIds?.[0] || "").replace(/[{}]/g, "");
  // Execute action using itemId + recordId
}
```
