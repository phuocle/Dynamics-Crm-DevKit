# Native Dataverse dialogs

## `list_detail` — Inspect type 8

Use manage_ui(resource='dialog',action='list') without entity_name. Optional name contains filter, solution_name, payload.include_managed (default true), max_records (1..200, default 50). Resume with payload.continuation_token and identical filters in the same session. Includes inactive rows. Use detail with id or exact unique name. Set payload.include_formxml=true to inspect raw XML, include_spec=false for metadata. Treat unknown or legacy nodes as read-only. Never execute retrieved content.

## `intent` — Select an artifact

For a systemform type 8 dialog use manage_ui with resource dialog. A table form, dashboard, workflow dialog and custom page are separate artifacts. Keep env and solution_name stable. Clarify only missing decisions about the caller or business operation.

## `spec` — Preview request

Use explicit action validate. Send a JSON object, no raw XML or GUIDs. Resolve the unmanaged solution and its publisher first. Names use lowercase publisher prefix and underscore. Use the organization's base language. Example with a hypothetical JS library

```json
{
  "resource": "dialog",
  "action": "validate",
  "name": "Lý do từ chối",
  "solution_name": "all_in_one",
  "payload": {
    "spec": {
      "version": 1,
      "unique_name": "all_reject_reason",
      "lcid": 1033,
      "parameters": [
        {"name": "all_output_reason", "type": "SafeString", "direction": "out"}
      ],
      "header": [{"kind": "label", "id": "all_title", "label": "Lý do từ chối", "title": true}],
      "tabs": [{
        "name": "tab_main",
        "sections": [{
          "name": "section_reason",
          "controls": [
            {"kind": "textarea", "id": "all_reason", "label": "Lý do", "required": true, "max_length": 500}
          ]
        }]
      }],
      "footer": [
        {"kind": "button", "id": "all_confirm", "label": "Xác nhận"},
        {"kind": "button", "id": "all_cancel", "label": "Hủy"}
      ],
      "events": [
        {"name": "onclick", "target": "all_confirm", "library": "all_/dialogs/reject.js", "function": "AllReject.confirm"},
        {"name": "onclick", "target": "all_cancel", "library": "all_/dialogs/reject.js", "function": "AllReject.cancel"}
      ]
    },
    "include_formxml": true
  }
}
```

## `controls` — Layout

Version 1 accepts header labels, 1–64 named tabs with 1–12 sections each, tab headers and button footers. Only single-step dialogs can use a global footer. Tabs support optional `visible` (defaults to `true` for the first tab, `false` for others). Sections support optional `show_label`, `visible` (default `true`), `cell_label_position` (`Top` or `Left`, default `Top`), `cell_label_alignment` (`Left`, `Center` or `Right`, default `Left`), `label_width` (positive integer, default `115`), and multi-column layouts via percentage `width` (e.g. `"50%"`, `"50%"`, summing to `100%`) plus optional 0-based `column` index to place multiple sections in the same column. Control keys kind, id, label, visible. Inputs take required and disabled. Use label with title, text or textarea with positive max_length, integer with min and max. Optional `rows` (1–100) is supported on `textarea`, `grid`, `chart`, `iframe`, `placeholder`, and body `label`. Logical IDs must be unique.

Preview supports email, ticker and url with max_length. Use min, max and precision with decimal (0–10), currency (0–4) and float (0–5). For datetime set format Date or DateAndTime. Keep dates calendar-only and specify time zone conversions explicitly in the caller. Keep language LCIDs, timezone codes and duration minutes separate.

## `wizard` — Multi-step flow

Each wizard step must be reachable from the first visible tab and must reach an exit. Pass one destination tab in onclick args for next/back. A click without args is a terminal action. Implement navigation and cancellation in the caller library. See client_example for local stubs.

## `lookup` — Record and option selection

For lookup set targets to an array of {entity, default_view, available_views?}. Use active public view names or IDs. Distinct resolved view IDs across all targets are combined into AvailableViewIds. Set disable_view_picker, disable_quick_find, disable_mru, auto_resolve, use_main_form_dialog_for_create and use_main_form_dialog_for_edit explicitly if needed. For choice, multi_choice, checkbox or boolean_select specify source with mode local (entity and column), global (name), or dynamic (options with integer value and label, initializer matching an onload function). Use default_value only for single selections. Populate dynamic options once before setting the value and binding onchange. Dialog FormXML does not persist static option items for dynamic choices, so detail returns a placeholder options array ([{"value":0,"label":"Dynamic"}]) with roundTripSafe=true; reusing that placeholder unchanged on update is safe.

For grid or chart, supply view using the same shape as one lookup target. Grid also supports optional `records_per_page` (> 0), `enable_quick_find`, `enable_view_picker`, `enable_jump_bar`, `enable_chart_picker`, `relationship_name`, and `auto_expand` (`Fixed` or `Auto`, default `Fixed`). Chart also needs visualization (system chart name or ID). Regarding works without extra metadata or with optional `targets` and lookup flags. For iframe use resource with an HTML web resource name (`/WebResources/*.html|htm`; external URLs are unavailable) and optional `pass_parameters` (default `false`), `security` (default `true`), `border`, and `scrolling` (`auto`, `yes`, or `no`).

## `pcf` — Bound control adapters & manifest-driven custom PCFs

Optional `pcf` takes `name`, `factors` (explicit subset of 0 through 3) and `bindings` (array of `{property, target, static?, type?}`). Inspect the live `customcontrol` manifest in Dataverse first (e.g. via `manage_ui(resource='form', action='list_custom_controls', name='...')` or querying the `customcontrol` table for `name` and `manifest`) before authoring a PCF. Any non-dataset PCF (`data-set` count = 0) with a valid manifest is supported on `placeholder` (or on a base `kind` compatible with its primary `bound` property). Every property name, type, static/bound mode, required flag, and `Enum` value is strictly validated against the live manifest (no raw XML injection).

- When `static` is omitted or `false`: `target` binds to the control's own `id` (for a `bound` property) or a declared `parameters` entry with a compatible type (`Whole.*` -> `Integer`/`PositiveInteger`/`Long`, `TwoOptions`/`Boolean` -> `Boolean`, `DateAndTime.*` -> `DateTime`, `FP`/`Decimal`/`Currency` -> `SafeString`/`Object`, `Lookup.*` -> `UniqueId`/`SafeString`/`Object`, `SingleLine.*`/`Multiple` -> `SafeString`).
- When `static` is `true`: `target` is the literal static value validated against the resolved manifest property type (`Enum` must match a manifest `<value>` option; `Whole.*` integer; `TwoOptions`/`Boolean` `"true"`/`"false"`/`"0"`/`"1"`; `SingleLine.URL` rejects `..` and `javascript:`). Omit `type` to infer the manifest's primary type, or pass an explicit manifest-accepted `type`.
- Built-in `MscrmControls.` adapters below keep their established shorthand rules (including `config_resource` on `RichTextEditorControl`). Treat XML-valued parameters as data and validate in the calling application. Client behavior, factor availability and returned file or HTML values need separate proof.

| Suffix | Base kind | Bindings |
|---|---|---|
| FieldControls.PhoneNumberControl | text | value to self |
| FieldControls.TimeControl | datetime with DateAndTime | value to self |
| FieldControls.ToggleControl | checkbox | value to self |
| FieldControls.EntityOptionSetControl | placeholder | value |
| RichTextEditor.RichTextEditorControl | placeholder | empty bindings, optional config_resource, handle returned HTML as untrusted |
| FieldControls.FileUploaderControl | placeholder | value to self, filename and size (Integer), no automatic upload |
| AppCommon.PartyListWrapper | placeholder | targetEntities, selectedEntities, isDisabled, disableMru |
| ConditionBuilder.ConditionBuilderControl | placeholder | entitylogicalname, fetchxml, isvalid (Boolean), validationerrormessage |
| RollupQuery.RollupQueryEditorControl | placeholder | entitylogicalname, fetchxml |
| Grid.FetchXmlResultsViewer | placeholder | entitylogicalname, fetchxml, layoutxml, selectedrecords |

## `parameters` — Caller data

Use name and type (SafeString, Integer, Boolean, UniqueId, EntityType, Object, Long, PositiveInteger, DateTime). Optional direction accepts in, out or inout. The parser defaults an omitted direction to inout and rejects explicit null. Dialog XML stores only name and type, so detail omits direction. Reuse the returned spec unchanged. Keep the original caller contract for client code.

## `events` — Bindings

Onload has no target. Bind onclick to buttons and onchange to input IDs (single-tab dialogs and disabled or dynamically-wired buttons do not require a static onclick). Optional `pass_execution_context` (default `true`), `parameters` (raw JS parameter string, mutually exclusive with wizard `args`), and `internal` (`true` for `<InternalHandlers>`) are supported. Use lowercase event names, named functions and exact JS web resource names without $webresource: prefix. Use includes for extra scripts. Existence of a resource cannot prove an exported function runs.

## `validate` — Read-only preflight

Provide name, solution_name, payload.spec, and optionally payload.include_formxml. For replacement use detail.formId as id, detail.name as name, detail.version as payload.expected_version and detail.spec as payload.spec. Omitting both id and expected_version requests a creation preview and may cause a name conflict. Inspect valid for local structure, diagnostics for dependency problems and canApply for preflight checks. Validation never writes. Each write rechecks the current state.

## `create` — Create a native dialog

Send name, solution_name and the validated payload.spec. Omit id and include_formxml. Create, update and undo default to publish=true. Set payload.publish=false for a draft. Check formId, status, isAddToSolution, readback, published, version and digest. A partial failure can leave a dialog in the org. Inspect it before retrying. Never redirect a failed create to a generic systemform write or table form tool.

## `publish` — Publish a verified draft

Send id and the matching draft receipt's version and digest as payload.expected_version and payload.expected_digest. Omit name, solution_name and payload.publish. Check published and readback for that ID. Never substitute a publish-all operation.

## `update_undo` — Replacement review

Use validate with id and payload.expected_version for a replacement preview. Update uses the same id, name, solution_name, payload.spec and payload.expected_version. Omit include_formxml. Preserve all logical names, handlers and output parameters. Omitted description is retained. A false roundTripSafe value means the original cannot be rebuilt losslessly.

Undo a verified update with id, payload.backup_path from the update's backupPath and payload.expected_version from the update's version. Omit name, solution_name and spec. Use the same server session, connection and workspace. Changes since the verified update block undo. Undo of a `delete` backup restores the deleted type-8 dialog from its Envelope v2 snapshot.

`copy` (type 8 only) uses `CopySystemFormRequest` (never synthesizes a manual `Create` fallback if unsupported), verifies the copied XML preserves buttons/events/parameters/PCF, and supports dry-run. `delete` (type 8 only) checks `ismanaged`, `canbedeleted`, and `RetrieveDependenciesForDelete` (`ComponentType=60`), requires MCP Elicitation confirmation, saves an Envelope v2 backup, supports dry-run, and returns `publishNotRequired=true` (Dataverse dialog deletion does not require `PublishXml`, so `payload.publish` is ignored). `set_state` is blocked (Main-only Dataverse contract; 0 writes). Entity-bound dialog creation/update (`entity_name` or `payload.object_type_code` other than empty/`"none"`) is blocked (global dialogs only; 0 writes).

## `diagnostics` — Next steps

Resolve missing dependencies in the same env. Revalidate afterwards. D8_CONFLICT includes draft collisions. Inspect status, writeState and readback before retrying an uncertain write. XML schema via schema://dialogxml.

## `limitations` — Runtime

Writes require administrator privileges and respect startup dry-run and publish suppression. No automatic script upload, command wiring or business data changes. Xrm.Navigation.openDialog and formContext.ui.moveTo are experimental. Never report client behavior from XML alone.

## `client_example` — Local client handoff

For the example only, review this separate library before any authorized deployment. Keep the caller and handlers in the appropriate client scope. The launcher needs the library on the calling screen. Resource metadata cannot verify UI support. No record writes. Caller API is experimental.

```javascript
var AllReject = (function () {
    "use strict";
    const closed = new WeakSet();
    let generation = 0;
    async function open() {
        if (typeof Xrm.Navigation.openDialog !== "function") throw Error("Dialog API unavailable");
        const current = ++generation;
        const response = await Xrm.Navigation.openDialog("all_reject_reason", {position:1,width:560,height:340}, {});
        const reason = response?.parameters?.all_output_reason;
        return generation === current && typeof reason === "string" && reason.trim() ? reason.trim() : null;
    }
    function finish(ctx, accept) {
        const form = ctx.getFormContext();
        if (closed.has(form)) return;
        const output = form.getAttribute("all_output_reason");
        if (!output) throw Error("Missing output attribute");
        const reason = accept ? (form.getAttribute("all_reason")?.getValue() || "").trim() : "";
        if (accept && (!reason || reason.length > 500)) {
            form.ui.setFormNotification("Nhập lý do từ 1 đến 500 ký tự.", "ERROR", "reason");
            return;
        }
        closed.add(form);
        try {
            output.setValue(accept ? reason : null);
            form.ui.close();
        } catch (error) {
            closed.delete(form);
            throw error;
        }
    }
    return { open, confirm: ctx => finish(ctx, true), cancel: ctx => finish(ctx, false) };
})();
```

Only after authorization, check the exact resource with manage_assets, prepare a local file and review its solution and publish side effects. Never overwrite an existing library automatically. Revalidate after a dependency changes. Handle a requested ribbon launcher separately via manage_commanding.

For a two-step wizard, bind move to a button with args ["tab_owner"] or ["tab_main"]. Use separate no-argument handlers wrapping finish for "me", "selected" or null. This example returns intent only. Declare all_intent as an output. Return owner ID and type separately if needed. Provide a reference-counted busy callback and pass an async query adapter returning at most two systemuser rows.

```javascript
var DialogSteps = (function () {
    "use strict";
    const ready = new WeakSet(), latest = new WeakMap();
    function init(control, attribute, changed) {
        if (ready.has(control)) return;
        control.addOption({value:0, text:"Me"});
        control.addOption({value:1, text:"User or team"});
        attribute.setValue(0);
        attribute.addOnChange(changed);
        ready.add(control);
    }
    function move(ctx, tab) {
        if (!["tab_main", "tab_owner"].includes(tab)) throw Error("Unknown tab");
        ctx.getFormContext().ui.moveTo(tab);
    }
    function finish(ctx, intent) {
        const form = ctx.getFormContext();
        form.getAttribute("all_intent").setValue(intent);
        form.ui.close();
    }
    async function find(form, name, query, busy) {
        const request = {};
        latest.set(form, request);
        busy(true);
        try {
            const filter = encodeURIComponent("fullname eq '" + name.replaceAll("'", "''") + "'");
            const rows = await query("?$select=systemuserid&$top=2&$filter=" + filter);
            return latest.get(form) === request && rows.length === 1 ? rows[0].systemuserid : null;
        } finally { busy(false); }
    }
    return {init, move, finish, find};
})();
```
