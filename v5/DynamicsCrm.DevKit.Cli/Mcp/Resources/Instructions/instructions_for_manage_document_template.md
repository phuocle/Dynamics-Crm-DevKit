# Dataverse Document Template Management Instructions

Use `manage_assets(resource='document_template')` to inspect, generate, validate, list, download, create, update, delete, and undo Word (`.docx`) and Excel (`.xlsx`) templates.

## `actions` — Scope and actions

- `payload.scope` is **required** on every call: `'organization'` (`documenttemplate`) or `'personal'` (`personaldocumenttemplate`). Never fall back across scopes.
- `payload.document_type` is `'word'` (choice `2`, `.docx`) or `'excel'` (choice `1`, `.xlsx`).
- Do **not** pass `solution_name` (blocked with 0 writes for both `organization` and `personal` templates because Word/Excel document templates have no standard public Dataverse solution component type code — never substitute Email Template or ObjectTypeCode), `publish`, `force`, `include_content`, `type`, `language`, `fetchxml`, `dry_run`, `ownerid`, `content`, or `clientdata`.
- Top-level `id` must be a non-empty GUID (`detail`, `download`, `update`, `delete`, `activate`, `deactivate`, `share`, `unshare`). Top-level `name` is used for `list` substring filter, `create` required name, or `update` rename.
- Actions:
  - `list`: optional top-level `name`; optional `document_type`, `entity_name`, `language_code`, `max_records` (1–200, default 50).
  - `detail` / `download`: requires `id` + `payload.scope`. `download` saves to `.devkit/{env}/document_template/{scope}/downloads/` with a `.source.json` manifest.
  - `inspect`: requires `file_path`, `document_type`. Returns `fileKind`, `inputSha256`, `anchors`, `bindings`, `warnings`, `issues`.
  - `generate`: requires `mode` (`blank` | `compose`), `document_type`, `entity_name`, `language_code`. Writes output + `.source.json` under `.devkit/{env}/document_template/{scope}/generated/` with `jobId`.
  - `validate`: requires `file_path`, `document_type`; optional `entity_name`, `source_host`, `source_path`. Checks package safety, bindings, and origin without calling Dataverse CRUD.
  - `create`: requires top-level `name`, `file_path`, `document_type`, `entity_name`, `language_code`; optional `description`, `source_host`, `source_path`.
  - `update`: requires `id` + at least one of `name`, `description`, `file_path`; optional `source_host`, `source_path`. Creates an Envelope v2 backup before writing.
  - `delete`: requires `id`. Saves an Envelope v2 backup (metadata + binary file) before deleting.
  - `undo`: requires `backup_path` (`.meta.json` only) matching the active host and `scope`. Restores `update` or re-creates `delete` (reusing original GUID when allowed).
  - `activate` / `deactivate`: requires `id` + `payload.scope` (`organization` or `personal`). Patches only the Boolean `status` column via `UpdateRequest` (`false`=Activated, `true`=Draft; never `SetState`), preserving the binary content hash (`contentUnchanged=true`) and supporting dry-run and idempotent `no_changes`.
  - `share` / `unshare`: requires `id` + `payload.scope='personal'` (blocked for `organization` with 0 writes) + exactly one of `payload.user_id` or `payload.team_id`; `share` accepts `payload.access_rights` (default `["Read"]`) and `payload.replace` (default `false`). Uses `GrantAccessRequest` / `ModifyAccessRequest` / `RevokeAccessRequest`, reads back `directAccessRights` and `effectiveAccessRights` (noting role/team access may remain), and supports dry-run.

```json
{
  "resource": "document_template",
  "action": "list",
  "name": "Account",
  "payload": {
    "scope": "organization",
    "document_type": "word",
    "entity_name": "account",
    "language_code": 1033,
    "max_records": 20
  }
}
```

## `local_files` — Paths, limits and origin

- `file_path`, `seed_path`, `source_path`, and `backup_path` must stay inside the workspace root; UNC paths, URLs, alternate data streams, and symlinks/junctions escaping the workspace are rejected.
- Package limits: 10 MiB compressed, 100 MiB total uncompressed, 2,000 ZIP entries, 16 MiB per XML part, 1 MiB source manifest. Macros/VBA, DTDs, external entities, and corrupt/encrypted packages are rejected.
- Origin resolution uses the companion `.source.json` (or explicit `source_path`) and optional `source_host` (bare DNS host, never a URL):
  - `manifest_match` / `declared_match`: matches active connection host.
  - `unknown`: manually provided file with no manifest and no `source_host` — allowed on `create`/`update` with a warning.
  - `mismatch`: points to a different Dataverse host — **blocked** on `create`/`update`.
- Multi-turn handoff: return the absolute `filePath` and `jobId` from `generate`/`download`. When the user uploads an edited file (even renamed), pass `source_path` to correlate with the original manifest. Use `create` for a new blank/generated template and `update` (by GUID) for an existing saved template.
- Report status honestly: `draft_ready` (local file ready), `synced` (written & read back), `render_verified` (only after verifying rendered output in the app), or `blocked`.

## `word` — Word mappings

- `generate(mode='blank')` builds a valid `.docx` directly from Dataverse metadata with Custom XML namespace `urn:microsoft-crm/document-template/{logicalName}/{OTC}/`, `itemProps1.xml`, and optional `relationships` (1:N or N:1 schema names).
- `generate(mode='compose')`:
  - With `file_path`: pass `input_sha256` from `inspect` and `mappings` (`[{anchor, field, relationship?, repeat_group?}]`). Preserves styles, media, headers/footers, and replaces only mapped anchors with `w:sdt` Plain Text Content Controls + `w:dataBinding`. Use `repeat_group` for 1:N repeating table rows (max 100 related records in Dataverse).
  - Without `file_path`: pass `columns` (logical names) to generate a clean bound summary document.
- Picture content controls and nested repeating sections are reported as `unsupported` in `mappingReport`.
- Uploading a Word template (`create`/`update`) requires a valid CRM Custom XML part (`urn:microsoft-crm/document-template/`); plain `.docx` files without CRM mapping are blocked.

```json
{
  "resource": "document_template",
  "action": "generate",
  "payload": {
    "scope": "organization",
    "document_type": "word",
    "entity_name": "account",
    "language_code": 1033,
    "mode": "compose",
    "file_path": "in/Account.docx",
    "input_sha256": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
    "mappings": [
      { "anchor": "W01", "field": "name" },
      { "anchor": "W02", "field": "telephone1" }
    ]
  }
}
```

## `excel` — Excel columns and privacy

- Excel `generate` requires `view_id` (GUID) and `columns` (ordered logical names); `is_personal_view` defaults to `false` (independent of `payload.scope`). Use `manage_ui(resource='view', action='list'|'detail')` to inspect views first.
- With `seed_path`: preserves the native seed's data worksheet, Excel Table, and hidden mapping sheet (`X0` blank sanitizes sample rows/cached strings; `X1` compose adds/merges analysis layout & basic formulas such as structured references `SUM(TableName[Column])`).
- Without `seed_path`: generates an experimental metadata-based workbook (`X2`) with Table + `veryHidden` mapping sheet, returning `bindingStatus='unverified'` until verified on the target org.
- Privacy & safety: strip sample rows, unused shared strings, and comments when sanitizing; warn on pivot caches, external links, or unsupported complex charts/slicers. Never log cell data or embed Base64 in MCP output.

```json
{
  "resource": "document_template",
  "action": "generate",
  "payload": {
    "scope": "personal",
    "document_type": "excel",
    "entity_name": "account",
    "language_code": 1033,
    "view_id": "22222222-2222-4222-8222-222222222222",
    "is_personal_view": false,
    "columns": ["accountnumber", "name", "revenue"],
    "mode": "blank"
  }
}
```
