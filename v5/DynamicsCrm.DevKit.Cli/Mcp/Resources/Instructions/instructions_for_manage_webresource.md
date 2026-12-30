# Web resources with `manage_assets(resource='webresource')`

## `list_detail` — List and detail

For `list`, use optional top-level `name` (contains filter) and `solution_name`, plus `payload.type_filter`, integer `payload.max_records`, and boolean `payload.include_managed` (default `false`, unmanaged only; set `true` to include managed web resources). For `detail`, pass `id` and optionally set `payload.include_content=true` to save the decoded file locally and return its `contentPath`. `detail` also parses `dependencyxml` and returns `dependencies` (array of referenced web resource names) and `dependencyXml` when present.

## `create` — Create

```json
{"resource":"webresource","action":"create","name":"prefix_/review.js","solution_name":"MySolution",
 "payload":{"display_name":"Review script","file_path":"C:/customizations/review.js","type":"js"}}
```

`name` must start with the solution publisher's prefix followed by an underscore. `type`: `js`, `html`, `css`, `xml`, `png`, `jpg`, `gif`, `svg`, `ico`, `resx`, `xsl`, `xap`.

Use a path to an existing local file in `payload.file_path`. Optionally pass `payload.dependencies` (array of existing web resource unique names, e.g. `["prefix_/lib/shared.js"]`) to set Dataverse `dependencyxml`, and `payload.publish=false` (default `true`) to defer publishing during batched edits. Create adds the resource to the solution and publishes it unless `publish=false`.

## `update` — Update

```json
{"resource":"webresource","action":"update","id":"prefix_/review.js","payload":{"file_path":"C:/customizations/review.js"}}
```

Update accepts `file_path`, `display_name`, and `description` as strings, optional `payload.dependencies` (array of existing web resource unique names; omit/null keeps existing, `[]` clears `dependencyxml`), and optional `payload.publish=false` (default `true`). Use an existing GUID, display name, or unique name as `id`.

## `delete` — Delete

Live deletion fast-fails on all managed web resources (`ismanaged=true`, regardless of `iscustomizable`) and `RetrieveDependenciesForDelete` blockers (component type `61`), follows the MCP Elicitation confirmation policy, saves a fail-closed paired binary content + `.meta.json` backup (`backupPath`), and emits MCP progress notifications. To restore from a backup, call `action='undo'` with `payload.backup_path` (optional `payload.publish=false`).

```json
{"resource":"webresource","action":"delete","id":"prefix_/review.js"}
```
