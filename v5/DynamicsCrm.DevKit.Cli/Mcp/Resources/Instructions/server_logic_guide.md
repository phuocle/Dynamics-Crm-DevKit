# Server-Side Logic Guide

Reference for automation inspection and activation, Custom APIs, and Power Fx functions.

## `tool_overview` — Tool Overview

| Tool | What It Inspects | Dataverse Entity | Category Filter |
|------|-----------------|------------------|-----------------|
| inspect_automation(resource='plugins') | Plugin assemblies, types, steps, images | pluginassembly, plugintype, sdkmessageprocessingstep | N/A |
| inspect_automation(resource='workflows') | Classic workflows (background + realtime) | workflow | category=0 |
| manage_logic(resource='custom_api') | Custom API definitions, request parameters, response properties (list/detail/create/update/delete) | customapi | N/A |
| manage_logic(resource='function') | Power Fx functions (list/detail/validate/invoke) | customapi + fxexpression | N/A |
| inspect_automation(resource='flows') | Power Automate cloud flows + run history | workflow + flowrun | category=5 |
| inspect_automation(resource='bpfs') | BPF definitions + stages | workflow | category=4 |
| inspect_automation(resource='business_rules') | Business rules | workflow | category=2 |
| inspect_automation(resource='messages') | SDK messages and legacy Custom Actions | sdkmessage + workflow | category=3 for Custom Actions |

## `list_vs_detail` — Common Pattern: List vs Detail

These tools support list and detail modes, but their identifiers differ:

| Mode | When | What You Get |
|------|------|-------------|
| List | Omit the tool's detail identifier | Summary of matching items |
| Detail | Supply the tool's identifier or a supported name match | Details of one item |

An unambiguous top-level `name` can select one result for plugins, workflows, or BPFs. Business rules require `entity_name` in both modes.

## `set_state` — Activate, deactivate, or delete automation

Use `manage_logic` with `flow` (solution-aware Cloud Flow), `workflow` (Classic Workflow), `business_rule`, or `bpf`. Pass the definition `workflowid` from `inspect_automation` in top-level `id`. Each call targets one GUID in the selected `env`.

```json
{"resource":"flow","action":"activate","id":"11111111-1111-1111-1111-111111111111"}
```

```json
{"resource":"business_rule","action":"deactivate","id":"11111111-1111-1111-1111-111111111111"}
```

```json
{"resource":"flow","action":"delete","id":"11111111-1111-1111-1111-111111111111"}
```

Server-level dry-run previews the current and requested state and status reason without writing. Live `activate`/`deactivate` checks the definition's category, rejects suspended processes, and verifies the state and status reason after applying. An already matching state returns `no_changes`.

Live `delete` fast-fails on category mismatch, non-definition rows (`type != 1`), managed processes, `canbedeleted=false`, non-Draft state (must call `deactivate` first), and `RetrieveDependenciesForDelete` blockers (component type `29`). It follows the MCP Elicitation confirmation policy (requiring two-factor typing of `confirmProcessName` for `bpf` because deleting a BPF destroys its stage tracking table and history), saves a fail-closed JSON backup containing `clientdata`/`xaml` (`backupPath`), and emits MCP progress notifications.

Activation can enable triggers and can provision the instance table for a BPF. Deactivation changes the definition state. It does not cancel runs already in progress or update existing BPF instances.

## `plugins` — inspect_automation(resource='plugins')

### Three Modes
1. No filters: List all plugin assemblies with type counts
2. `name` matching one assembly: Assembly detail with all types + steps + images
3. entity_name: All plugin steps on that entity across all assemblies

### Filter Parameters
| Parameter | Description | List Mode | Detail Mode |
|-----------|------------|-----------|-------------|
| name | Assembly name (contains) | Yes | Yes |
| entity_name | Entity logical name | No | Yes (shows all steps) |
| options.message_name | SDK message (Create, Update, Delete) | No | Yes |
| options.type_name | Plugin type name (contains) | No | Yes |
| options.stage | prevalidation, preoperation, postoperation, mainoperation | No | Yes |
| options.mode | sync or async | No | Yes |
| options.active_only | Only active steps (default true) | No | Yes |
| options.include_images | Include pre/post images (default true) | No | Yes |
| options.include_config | Include step configuration (default false) | No | Yes |

### Download a Plugin DLL

Call `inspect_automation(resource='plugins')` with `options.download=true` and either top-level `name` (must match exactly one assembly) or `id` (the assembly GUID from list mode). Choose one selector and omit entity/step filters. `max_records` does not bypass download disambiguation.

The DLL is saved to `{workspace}/.devkit/{envId}/plugin/{assemblyId:N}/{assemblyName}_{timestamp}.dll`. Workspace resolves from MCP roots, then the server working directory. Names are sanitized and previous downloads are never overwritten. The result has `mode="download"`, assembly metadata, `savedPath`, `fileName`, `sizeBytes`, and `sha256`; binary/Base64 content is not returned in the response.

Database assembly content is decoded directly. For package assemblies without direct content, the tool reads the related NuGet package (content or file storage) and copies only the matching DLL. Missing/inaccessible content or ambiguous package DLLs return an error. Disk/external/system assemblies may not expose a downloadable DLL. The tool remains read-only in Dataverse.

### Download the Original Plugin Package (.nupkg)

Use `options.download=true` with `options.package_name` (contains, exactly one match) or `options.package_id` (the `packageId` from `packages` in list mode). Choose one selector and omit entity/step filters. `max_records=1` cannot bypass disambiguation.

This downloads the original NuGet package bytes, including all DLLs, dependencies and NuGet metadata. It does not extract or repack the archive. Files are saved to `{workspace}/.devkit/{envId}/plugin/packages/{packageId:N}/{packageName}_{timestamp}.nupkg`. The result has `mode="download"`, `packages`, `savedPath`, `fileName`, `sizeBytes`, and `sha256`. Missing content or an invalid archive returns an error before writing a file. For just one DLL, use an assembly selector instead.

### Stage Values
| Stage | Value | When |
|-------|-------|------|
| PreValidation | 10 | Before validation, can cancel |
| PreOperation | 20 | Before DB write, can modify values |
| MainOperation | 30 | Custom API / DataProvider only |
| PostOperation | 40 | After DB write, most common |

### Image Types
| Type | Value | Content |
|------|-------|---------|
| PreImage | 0 | Record state BEFORE the operation |
| PostImage | 1 | Record state AFTER the operation |
| Both | 2 | Both pre and post states |

## `workflows` — inspect_automation(resource='workflows')

### Filter Parameters
| Parameter | Description |
|-----------|------------|
| entity_name | Entity logical name (e.g., 'account') |
| options.mode | 'background' (async) or 'realtime' (sync) |
| id | GUID for detail mode |
| status | active (default), draft, or all |
| options.trigger_field | Filter by update trigger field (contains, e.g., 'statecode') |
| name | Filter by workflow name (contains). One match triggers detail. |

### Key Concepts
- mode: Background=async (always PostOperation), Realtime=sync (Pre or Post)
- scope: 1=User, 2=BusinessUnit, 3=Parent:ChildBU, 4=Organization
- runas: 0=Owner (of workflow), 1=Caller (triggering user)
- triggeronupdateattributelist: comma-separated field names that trigger on Update

## `custom_api` — manage_logic(resource='custom_api')

### Actions
- `list`: Filter by top-level `entity_name` and payload keys `status` (active/inactive/all), `include_microsoft` (default: false), and `max_records` (1-500).
- `detail`: Pass top-level `name` (Display Name, unique name, or GUID) to inspect metadata, plugin binding, request parameters, and response properties.
- `invoke`: Execute a Custom API via SDK `OrganizationRequest` with typed arguments and receive all declared `responseProperties` under `outputs`.

### Create

Supply an unmanaged `solution_name` and `payload.display_name`. Omit `name` to derive it, or use the solution's publisher prefix. Omit `entity_name` for `Global`; supply the bound table for `Entity` or `EntityCollection`.

```json
{"resource":"custom_api","action":"create","name":"prefix_MyApi","solution_name":"MySolution",
 "payload":{"display_name":"My API","description":"Example API","binding_type":"Global",
 "is_function":false,"is_private":false,"allowed_custom_processing_step_type":"None","workflow_sdk_step_enabled":true,
 "request_parameters":[{"name":"prefix_Input","display_name":"Input","type":"String","is_optional":true}],
 "response_properties":[{"name":"prefix_Output","display_name":"Output","type":"String"}]}}
```

- `binding_type`: `Global`, `Entity`, `EntityCollection`.
- `allowed_custom_processing_step_type`: `None`, `AsyncOnly`, `SyncAndAsync`.
- Item `type`: `String`, `Boolean`, `Integer`, `Decimal`, `Float`, `DateTime`, `Guid`, `Entity`, `EntityReference`, `EntityCollection`, `Picklist`, `Money`, `StringArray`.

Both item arrays accept optional string fields `description` and `logical_entity_name`. Only request parameters use boolean `is_optional`. The API payload also accepts the optional string `execute_privilege_name`.

### Update

```json
{"resource":"custom_api","action":"update","name":"prefix_MyApi",
 "payload":{"description":"Revised API","is_private":true,
 "request_parameters":[{"action":"update","name":"prefix_Input","display_name":"New input"}],
 "response_properties":[{"action":"add","name":"prefix_Succeeded","type":"Boolean"}]}}
```

Mutable API fields are `display_name`, `description`, `is_private`, and `execute_privilege_name`. Item actions are `add`, `update`, and `remove`. For `add`, include `type` and optionally top-level `solution_name`. For `update`, change `display_name` or `description`. For `remove`, supply the item's `name`.

### Delete

Live deletion fast-fails on managed APIs, APIs backing Power Fx functions, SDK deletion dependencies, and registered `sdkmessageprocessingstep` plugin steps. Both `delete` and `update` calls that remove request parameters or response properties follow the MCP Elicitation confirmation policy, save a fail-closed JSON backup (`backupPath`) before deleting, and emit MCP progress notifications on `delete`.

```json
{"resource":"custom_api","action":"delete","name":"prefix_MyApi"}
```

`update` and `delete` are blocked for managed APIs and APIs backing Power Fx functions. Power Fx function authoring through `resource='function'` is gated for all three actions.

Changes involving multiple records run in one Dataverse transaction. Dry-run returns `status: "not_executed"` for the planned mutation.

### Invoke

Pass top-level `name` (Custom API unique name, Display Name, or GUID), optional `entity_name` (when needed to disambiguate a bound `Entity`/`EntityCollection` API), optional `payload.arguments_json` (object mapping `CustomAPIRequestParameter.uniquename` to typed values), optional `payload.record_id` (GUID, required when `bindingtype = Entity`), and optional `payload.redact_fields` (`true` to redact sensitive output fields by name, or an array of specific output property names to replace with `[REDACTED]`).

```json
{"resource":"custom_api","action":"invoke","name":"abiz_custom_api",
 "payload":{"arguments_json":{"f":"NumberToVietnameseWords","input":"{\"number\":1000000}"}}}
```

- Missing required request parameters (`isoptional = false`) and unknown parameter names are rejected with the valid parameter list.
- Supports all 13 parameter types: `Boolean`, `DateTime`, `Decimal`, `Float`, `Integer`, `String`, `StringArray`, `Guid`, `Picklist` (int or `{"value": n}`), `Money` (number or `{"value": n}`), `EntityReference` (`{"id","logicalName","name"}` or bare GUID when `logicalentityname` is declared), `Entity` (JSON object), and `EntityCollection` (array of Entity objects or `{"entities": [...]}`).
- Returns `outputs` (all declared response properties), `uniqueName`, `bindingType`, `isFunction`, and `elapsedMs`.
- Actions (`isfunction = false`) are blocked on dry-run connections (`status: "not_executed"`); functions (`isfunction = true`) execute read-only. Raw input and output values are never echoed in summary text or error messages.

### Key Fields Returned
- uniqueName, displayName, bindingType (Global, Entity, EntityCollection)
- isPrivate, processingType, workflowSdkStepEnabled, executePrivilegeName
- requestParameters, responseProperties (with type, isOptional)
- pluginType (backing implementation)

## `function` — manage_logic(resource='function')

| Action | Arguments |
| --- | --- |
| `list` | Optional top-level `solution_name`, integer `payload.max_records` (default 50, max 500), boolean `payload.include_managed` (default false). |
| `detail` | Top-level `name` (display name, unique name, or GUID). |
| `validate` | Top-level `name` and optional `payload.definition_json` object. Checks structure and metadata. It does not compile the formula. |
| `invoke` | Top-level `name` and `payload.arguments_json` object keyed by input name when passing arguments. For an entity-bound function, also pass `payload.record_id` as a GUID string. |

```json
{"resource":"function","action":"validate","name":"prefix_Total",
 "payload":{"definition_json":{"displayName":"Total","formula":"{ Total: 1 }",
 "outputs":[{"name":"Total","type":"integer"}]}}}
```

The definition uses `displayName` and `formula` strings, optional `description`, `inputs` and `outputs` arrays of `{name,type,description}` objects, and `tableReferences` with up to five table logical names. Definition types are `boolean`, `datetime`, `decimal`, `float`, `integer`, and `string`. Invoke uses the existing function's signature. Author functions in the maker portal or through solution ALM.

## `flows` — inspect_automation(resource='flows')

### Three Modes
1. Omit `id` and set `options.action='list'` (default) to list cloud flows.
2. Supply `id` with the default action to read flow detail and the last five runs.
3. Supply `id` and `options.action='runs'` for extended run history.

### Read a Cloud Flow definition

```json
{"resource":"flows","id":"11111111-1111-1111-1111-111111111111","options":{"include_definition":true}}
```

This opt-in detail reads `workflow.clientdata` for one definition GUID and adds `flows[0].definitionStatus` and, when available, `flows[0].definition`. The definition includes named triggers and actions, nested branches, `runAfter` dependencies, connector operations, connection references, parameters, and environment variable schema names declared in parameter metadata. It omits raw inputs, connection instance identifiers, and parameter values.

`definitionStatus` is `available`, `missing_clientdata`, `missing_definition`, `invalid_json`, or `unsupported_compression`. Definition status is independent from the flow state and recent runs.

### Filter Parameters
| Parameter | List Mode | Runs Mode |
|-----------|-----------|-----------|
| name | Yes (contains) | No |
| options.owner_filter | Yes (contains) | No |
| status | active/draft/suspended/all | No |
| options.status_filter | No | succeeded/failed/running/cancelled/waiting/paused/skipped/suspended |
| options.minutes_ago | No | Last N minutes (default 1440 = 24h) |

### Run Status Values
NotSpecified(0), Paused(1), Running(2), Waiting(3), Succeeded(4), Skipped(5), Suspended(6), Cancelled(7), Failed(8)

### Run History Source Note (`flowrun` vs `flowsession`)
`options.action='runs'` (and recent runs in detail mode) queries Dataverse's Elastic `flowrun` table (filtered by `workflow`, `starttime`, and `status`) and returns `sourceEntity: "flowrun"`, Power Automate `runId`, and `runHistoryNote`. An empty result does **not** prove a cloud flow never ran: check `flow_run_ttl_seconds` retention, `prvReadflowrun` read permissions, and sync delay. Desktop flows use `flowsession` and are not merged with cloud flow runs.

## `bpfs` — inspect_automation(resource='bpfs')

### Filter Parameters
| Parameter | Description |
|-----------|------------|
| id | GUID for detail mode |
| name | Name contains. One match triggers detail. |
| entity_name | Primary entity logical name |
| status | active, draft, or all (default) |
| options.include_stages | Include stages in list mode. Detail always includes them. |

### Detail Includes
- Ordered stage IDs, names, categories, and primary entities
- Definition metadata, including status and primary entity

## `business_rules` — inspect_automation(resource='business_rules')

### Filter Parameters
| Parameter | Description |
|-----------|------------|
| entity_name | Entity logical name (REQUIRED) |
| id | GUID for detail (shows parsed conditions and actions) |
| status | active, draft, inactivedraft, or canceled; empty returns all |

### Notes
- Business rules are entity-specific (no global list without entity_name)
- Detail mode returns concise DSL (`ruleText`), trigger scope (`triggerScope` / `formId` / `formName`), and `xamlParseStatus` — raw XAML is never returned.
- Business rules execute client-side (form) or server-side depending on scope

## `business_rule_authoring` — manage_logic(resource='business_rule')

Author, validate, and update Dataverse Business Rules from structured JSON definitions (`validate`, `create`, `update`) alongside lifecycle actions (`activate`, `deactivate`, `delete`, `undo`).

### Actions

| Action | Required Arguments | Optional Arguments |
|---|---|---|
| `validate` | `entity_name`, `payload.definition` (or `definition_json`) | `name` |
| `create` | `entity_name`, `payload.definition` (or `definition_json`) | `name`, `solution_name`, `payload.activate` (default `true`) |
| `update` | `id` (definition GUID), `payload.definition` (or `definition_json`) | `entity_name`, `name`, `solution_name`, `payload.activate` (default preserve state), `payload.expected_version` |

### JSON Definition Schema

```json
{
  "name": "Account VIP Discount Check",
  "description": "Optional rule description",
  "scope": "all_forms",
  "branches": [
    {
      "name": "High value check",
      "logic": "and",
      "conditions": [
        { "field": "creditonhold", "operator": "equal", "value": true },
        { "field": "revenue", "operator": "greater_than", "formula": { "field": "creditlimit", "op": "add", "value": 1000 } }
      ],
      "actions": [
        { "type": "set_required", "field": "description" },
        { "type": "lock", "field": "revenue" },
        { "type": "show_error", "field": "revenue", "message": "Revenue exceeds allowed limit" }
      ]
    },
    {
      "is_else": true,
      "actions": [
        { "type": "unlock", "field": "revenue" },
        { "type": "clear", "field": "description" }
      ]
    }
  ]
}
```

### Supported Values & Rules
- **Scopes:** `entity` (`processtriggerscope=2`, generates server-side `type=2` Activation), `all_forms` (`processtriggerscope=1`), `form` (`processtriggerscope=1` + `form` Main form name or GUID).
- **Flat chains only:** Dataverse Business Rules do not support nested IFs; flatten into ordered top-level `IF / ELSE IF / ELSE` branches (`is_else: true` only on the last branch).
- **Condition operators:** `equal`, `not_equal`, `greater_than`, `greater_or_equal`, `less_than`, `less_or_equal`, `contains`, `does_not_contain`, `begins_with`, `does_not_begin_with`, `ends_with`, `does_not_end_with`, `null`, `not_null`.
- **Condition operands:** `value` (scalar, choice label or code, ISO date), `compare_field` (same table), `lookup` (`{"entity","id","name"?}` — display name resolved & encoded automatically), or `formula` (`{"field","op":"add|subtract|multiply|divide","value"|"value_field"|timespan}`).
- **Action types:** `lock`, `unlock`, `show`, `hide`, `set_required`, `set_optional`, `set_value` (`value` | `source_field` | `lookup` | `formula`), `clear`, `set_default`, `show_error` (`message`), `recommendation` (`title`, optional `details`, child `actions` with `set_value`/`clear`).
- **Limits & guardrails:** `name` max 100 chars; Multi-select and File columns rejected; Image allowed only with `null`/`not_null`; dot-path related fields (e.g. `primarycontactid.emailaddress1`) return `RELATED_FIELD_NOT_SUPPORTED` with the 2-step Power Fx / Calculated column workaround.
- **Lifecycle safety:** `create` rolls back the draft if activation fails; `update` saves a JSON backup, deactivates if active, updates XAML, re-activates as requested, and attempts automatic restore on failure. Both return the decompiled `ruleText` DSL preview.

## `messages` — inspect_automation(resource='messages')

For list mode, omit `name`. Use optional `entity_name` (omitted or `none` for global), integer `max_records` (default 100), and `options.include_custom_actions=false` for SDK messages only. Pass top-level `name` for detail. Inspect and convert one legacy Custom Action at a time.
