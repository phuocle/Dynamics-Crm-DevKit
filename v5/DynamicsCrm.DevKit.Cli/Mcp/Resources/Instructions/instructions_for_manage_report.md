# manage_assets(resource='report'): SSRS reports and RDL datasets

## `actions` — Actions, reading Dataverse and deployment

Distinguish the three report authoring/deployment paths:
- **Create local RDL file only**: `manage_assets(resource='report', action='create')` (plus `list_datasets` / `validate_dataset` / `add_dataset` / `update_dataset` / `delete_dataset`) operates on local `.rdl` files only and does **not** create or modify a Dataverse `report` record.
- **Create a new live unmanaged SSRS report in Dataverse**: use the CLI opt-in flag `devkit report --type upload --create --file "<path.rdl>" [--report "<name>"] [--language <lcid|name>] [--solution "<unmanagedSolution>"] [--visibility reports_area,form,list] [--entities account,contact] [--parent "<parentReport>"]` (or VSIX). The CLI validates the RDL, checks for duplicate report names in the same locale, creates an organization-owned (`ispersonal=false`) unmanaged `report` record in `--solution` (passing `SolutionUniqueName` on `CreateRequest` and verifying component type `31` membership), prints the new report GUID, and returns a non-zero exit code on any failure. To complete solution registration for an already-created report without creating a duplicate, run `devkit report --type upload --reportid "<guid>" --solution "<unmanagedSolution>"`. Generic CRUD (`manage_data(resource='record', action='create', entity_name='report')`) remains blocked by policy.
- **Update an existing unmanaged report**: use `manage_assets(resource='report', action='update')` or `devkit report --type upload --file "<path.rdl>" --report "<name>"` / `--reportid "<guid>"` (no publish needed).

`list`, `detail`, and `download` read Dataverse. `update` and `delete` mutate an existing unmanaged report.

For `list`, use optional `name` or `payload.name_filter` as a contains filter, top-level `solution_name`, and integer `payload.max_records`. For `detail`, `download`, and `delete`, use top-level `id` (GUID, name, or RDL file name).

Live `delete` fast-fails on managed reports, parent reports with child sub-reports (`parentreportid`), and `RetrieveDependenciesForDelete` blockers (component type `31`), follows the MCP Elicitation confirmation policy, saves a fail-closed `.rdl` + `.meta.json` backup (`backupPath`), and emits MCP progress notifications.

## `local_files` — Local files

```json
{"resource":"report","action":"create","name":"Sales Summary","payload":{"output_folder":"reports"}}
```

- `create` uses the embedded ReportTemplate.rdl normalized for the connected organization, or the contents of `payload.file_path`. The output name defaults to `name`, then the file name, then `Report Template`. Existing output files cause an error. Default folder: `.devkit/{envId}/report/`.
- `download` saves the report body to `.devkit/{envId}/report/downloads/{languageCode}/{report}.rdl` and returns its path and SHA-256.
- `output_folder` overrides the default for create/download. If it contains exactly one `.rptproj`, the RDL is added as a Report item when missing; with zero or multiple project files no project is changed. Relative paths resolve from the MCP workspace.

## `update_language` — Update and language

```json
{"resource":"report","action":"update","id":"11111111-1111-1111-1111-111111111111",
 "payload":{"file_path":"reports/Sales Summary.rdl","description":"Updated sales summary"}}
```

- `update` replaces RDL `bodytext`, `description`, `parentreportid` (`payload.parent_report`), and/or categorization metadata (`payload.visibility`, `payload.related_entities`, `payload.categories` / `payload.category_codes`) of an existing unmanaged report; it does not need publish. Managed reports cannot be updated. `categories`/`category_codes` accepts codes `1` (Sales Reports), `2` (Service Reports), `3` (Marketing Reports), `4` (Administrative Reports) or their standard names, computes a minimal `reportcategory` diff (only deleting removed codes and creating added codes without touching kept categories, visibility, parent, or RDL), omits/`null` to keep existing, and accepts `[]` to clear all. Pass top-level `solution_name` on `update` for an organization-owned (`ispersonal=false`) report to add it to an unmanaged solution (`ComponentType=31`, checking `(objectid, solutionid)` membership; personal reports and managed solutions are rejected; partial status is reported if report update succeeds but solution addition fails). `parent_report` accepts a parent report GUID, exact name, or filename (pass `""` or `"none"` to clear `parentreportid`; prevents self-parent and cycles); when updated, Dataverse resolves `reportlink.linkedreportid` for subreports and the tool returns `parentReportId`, `parentReportName`, and any `reportLinks`. `visibility` accepts `reports_area` (`1`), `form` (`2`), `list` (`3`) (or `[]` to clear); `related_entities` accepts table logical names (or `[]` to clear). Omitted fields are left unchanged; `detail` returns current `parentReportId`, `parentReportName`, `reportLinks`, `visibility`, `relatedEntities`, `categories`, and `categoryCodes`.
- Before applying a server `update`, the tool automatically saves a pre-change backup (`{reportId:N}-{yyyyMMddHHmmss}-update.report.json`, containing previous `bodyText`, `description`, `defaultFilter`, and `parentReportId`/`parentReportName`) under `.devkit/{envId}/report/` and returns `backupPath` (restorable via `action='undo'`).
- When top-level `id` is a name, `payload.language` chooses the language copy. The default is the organization's base language. Language is ignored for a GUID.
- If the supplied RDL contains a ReportFilter, update synchronizes `report.defaultfilter` with it. New reports require VSIX/CLI deployment.

## `local_datasets` — Local datasets
- `list_datasets` inspects datasets in a local `payload.file_path` (fields, parameters, pre-filter summary, references) without touching Dataverse.
- `validate_dataset` validates `payload.fetchxml` (or the current `CommandText` of `payload.dataset_name` when `fetchxml` is omitted) against the connected organization without modifying `payload.file_path`.
- `add_dataset` and `update_dataset` require `payload.file_path`, `payload.dataset_name`, and `payload.fetchxml`. When `fetchxml` is a system view name, set `payload.entity_name` too. Both actions save a pre-change backup under `.devkit/{envId}/report/`.
- `delete_dataset` removes a dataset from a local `payload.file_path` (requires `payload.dataset_name`; optional `payload.force`, default `false`). Refuses when `<DataSetName>` references remain unless `force=true`, saves a pre-change backup under `.devkit/{envId}/report/` (reversible via `action='undo'`), and supports server-level dry-run. Never touches Dataverse.
- Deleting a dataset (`delete_dataset` or CLI `devkit report --type dataset --action delete`) or disabling pre-filtering via `update_dataset` automatically removes orphaned `CRM_Filtered*` `<ReportParameter>` elements, their matching `<CellDefinition>` entries in `<ReportParametersLayout>`, and matching `<ReportEntity>` entries in `<CustomProperties>` (`ReportFilter`); if `ReportFilter` becomes empty, the empty `Custom` `<CustomProperty>`/`<CustomProperties>` is removed as well. Non-prefilter `CRM_*` parameters (e.g. `CRM_UILanguageId`, `CRM_URL`) are preserved.
- FetchXML supports explicit or `<all-attributes/>` fields, aggregate/group-by aliases, nested linked entities with explicit aliases, and FetchXML parameters. MSCRMFETCH does not support MultiSelectPicklist, File, or Image attributes. Generated fields include formatted strings and typed companions.
- `prefilter` applies to the root entity only, not linked entities. Note: Chromium 158+ / Edge 159+ removed browser `XSLTProcessor`, causing Dataverse OOB pre-filtered reports (`enableprefiltering="1"`) to fail in `viewer.aspx` (`ActiveXObject is not defined`). For modern Chromium/Edge compatibility, omit pre-filtering (`prefilter=false`, keep `defaultfilter` empty), use a hidden `@RecordId` FetchXML parameter, and launch reports via a dynamic Ribbon flyout (`read_instruction(name='docs://instructions_for_manage_ribbon', section='dynamic_flyout')`).
