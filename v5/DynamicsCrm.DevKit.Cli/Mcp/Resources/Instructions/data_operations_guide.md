# Data Operations Guide

Reference for `manage_data`, `query_data`, and record access diagnostics.

## `record_access` — inspect_diagnostics(resource='record_access')

```json
{"resource":"record_access","entity_name":"account","record_id":"11111111-1111-1111-1111-111111111111","options":{"user_id":"22222222-2222-2222-2222-222222222222"}}
```

Pass the table display or logical name and the record GUID. Supply one Dataverse `options.user_id` (systemuserid) or `options.team_id` (teamid) for effective rights, or omit both to list direct shares only.

`effectiveAccess` describes what the selected principal can do on this record. `directShares` lists principals explicitly granted access and their granted rights. Roles, ownership, or team membership can contribute effective access independently of a direct share. Each entry includes a numeric access mask and a list of named rights. `max_records` limits the number of shares returned (default 50, range 1–500). Use `directShareCount` and `sharesTruncated` to check the total and whether the list was capped.

## `record_share` — manage_data(resource='record') -- Share or unshare

```json
{"resource":"record","action":"share","entity_name":"account","record_id":"11111111-1111-1111-1111-111111111111","payload":{"user_id":"22222222-2222-2222-2222-222222222222","access_rights":["Read","Write"]}}
```

```json
{"resource":"record","action":"unshare","entity_name":"account","record_id":"11111111-1111-1111-1111-111111111111","payload":{"team_id":"33333333-3333-3333-3333-333333333333"}}
```

For either action, pass a user- or team-owned table and exactly one recipient GUID in `payload.user_id` or `payload.team_id`. `share` adds rights to the recipient's existing direct share by default (`payload.replace=true` replaces exact direct rights instead). `set_share` explicitly replaces the recipient's direct share (`ModifyAccessRequest` / `GrantAccessRequest`; pass `[]` or `["None"]` to revoke direct access via `RevokeAccessRequest`) and returns `directAccessRights` separately from `effectiveAccessRights` (role/team rights are never removed). `access_rights` defaults to `["Read"]` for `share`; allowed values are `Read`, `Write`, `Append`, `AppendTo`, `Delete`, `Assign`, `Share` (and `None` for `set_share`). `unshare` revokes the selected recipient's direct share in full. Dataverse can cascade the change to related records according to relationship settings. Use `inspect_diagnostics(resource='record_access')` to check direct shares and effective rights.

For Access Team or Queue membership cleanup on a record:
- `action='remove_from_access_team'`: removes a user from a record-scoped Access Team via `RemoveUserFromRecordTeamRequest` (`entity_name`, `record_id`, `payload.user_id`, `payload.team_template_id`; requires MCP Elicitation).
- `action='remove_from_queue'`: removes a `queueitem` from its queue via `RemoveFromQueueRequest` (`record_id` = queueitem GUID; preserves the underlying record; requires MCP Elicitation).

Server dry-run returns the current and proposed direct rights with `status="not_executed"` when a change would be made. Repeating an already applied action returns `status="no_changes"`.

## `record_extended` — manage_data(resource='record') -- Alternate key, assign, merge, lifecycle & email

- `action='read_by_key'`: read-only lookup by single or composite alternate key (`payload.keys` or `payload.key_values`, optional `payload.columns`). Do not combine with `record_id`. Attribute types are resolved from table metadata so string values like `"001"` stay strings (never coerced to `1`). Distinguishes `record_not_found` from `invalid_key`.
- `action='assign'`: updates `ownerid` (`payload.owner_id`, `payload.owner_type`: `systemuser` or `team`, optional `payload.bypass_custom_logic`), enforces `ProtectedSystemTables`, verifies owner existence, supports dry-run, and reads back `ownerid` after update.
- `action='merge'`: executes `MergeRequest` only for `account`, `contact`, `lead`, or `incident`. `payload.target_id` (or `record_id`) and `payload.subordinate_id` must be distinct GUIDs. Sets `payload.perform_parenting_checks` (default `true`) and optional `payload.update_content` object (ignored for `incident`, where Dataverse runs under caller privileges). Requires confirmation, reads back both record statuses, and never deletes the subordinate record.
- `action='qualify_lead'`, `action='win_opportunity'`, `action='close_incident'`: pre-checks exact logical table names (`lead`; `opportunity`+`opportunityclose`; `incident`+`incidentresolution`) and exact `sdkmessage` catalog entries (`QualifyLead`, `WinOpportunity`, `CloseIncident`) before any write — cleanly blocks on environments without those Sales/Service tables/messages. Verifies Open/Active source state, requires confirmation, supports dry-run, and re-queries closed record + related activity (`opportunityclose` / `incidentresolution`) or returns `CreatedEntities` (`qualify_lead`). Payload keys: `qualify_lead` (`create_account`, `create_contact`, `create_opportunity`, `opportunity_currency_id`, `opportunity_customer_id`, `opportunity_customer_type` [`account`|`contact`], `source_campaign_id`); `win_opportunity` (`subject`, `description`, `actual_revenue`, `actual_end`); `close_incident` (`subject`, `description`, `time_spent`, `status`).
- `action='send_email'`: verifies `email` (`record_id` or `payload.email_id`, optional `payload.tracking_token`) is Draft (`statecode=0, statuscode=1`), checks non-empty `from` and `to` activity parties, blocks duplicate/non-Draft sends, requires confirmation, sends `SendEmailRequest(IssueSend=true)` once without automatic retry, and reads back status to distinguish `pending` (`PendingSend`/`Sending`) vs `sent`.
- `action='calculate_rollup'`: verifies target attribute (`payload.field_name`) has `SourceType=2` (Rollup) and executes `CalculateRollupFieldRequest` for the specified `entity_name` + `record_id` (returns calculated value/state without calling `Update`; dry-run previews with 0 calculate/write calls).
- Queue & Access Team record actions: `add_to_queue` (`AddToQueueRequest`: `destination_queue_id`, optional `source_queue_id`, `queue_item_id`), `pick_from_queue`/`pick` (`PickFromQueueRequest`: `queue_item_id`, `worker_id`, `remove_queue_item` default `false`, detects concurrent pick conflicts), `release_to_queue`/`release` (`ReleaseToQueueRequest`: `queue_item_id`), `route_to_queue`/`route` (`RouteToRequest`: `queue_item_id`, `endpoint_id`, `destination_queue_id`), and `add_to_access_team` (`AddUserToRecordTeamRequest`: `user_id`, `team_template_id`, checks `AutoCreateAccessTeams` and template `objecttypecode`).
- `resource='connection'`: CRUD for Dataverse `connection` records (distinct from `connection_ref`), validates `IsConnectionsEnabled`, role compatibility, `effective_start <= effective_end`, blocks reverse duplicates, and deduplicates bidirectional queries. Payload keys: `connection_id`, `record1_entity`, `record1_id`, `record1_role_id`, `record2_entity`, `record2_id`, `record2_role_id`, `effective_start`, `effective_end`, `description`, `max_records`.
- `resource='import'` + `inspect_diagnostics(resource='import_log')`: `importmap` CRUD (`replace_mappings` uses Delete+Create because `columnmapping` has no Update), `validate`, `submit` (`ParseImport` → `TransformImport` → `ImportRecordsImport`), `status` (read-only), paged PII-redacted `import_log`, and read-only `list_dataflows`/`detail_dataflow` (blocks private `CreateDataflow`/`RefreshDataflow`). Payload keys: `import_map_id`, `import_id`, `import_file_id`, `dataflow_id`, `mappings` (`[{source_attribute_name, target_attribute_name}]`), `csv_content`, `file_path`, `target_entity_name`, `description`, `max_records`.

## `bulk_batch` — manage_data(resource='bulk') -- Batch update_only, set_state, assign, associate, disassociate

All batch actions below enforce `ProtectedSystemTables`, cap batch size at 500 items, support `payload.dry_run`, and execute via `ExecuteMultipleRequest(ReturnResponses=true, ContinueOnError=true)` — **non-atomic** (succeeded items are not rolled back if other items fail; errors are reported per input `index` / `RequestIndex`).
- `action='update_only'`: partial update strictly via `UpdateRequest` (never `UpsertRequest`, so missing records are reported as errors and never created). Supports `row_version` (`ConcurrencyBehavior.IfRowVersionMatches`), alternate `key_fields`, and rejects duplicate targets within the same batch.
- `action='set_state'` / `action='assign'`: sends per-item `UpdateRequest` containing only `statecode`/`statuscode` or `ownerid` (`systemuser`/`team`), distinct from `upsert`'s follow-up `stateUpdate`.
- `action='associate'` / `action='disassociate'`: batch `AssociateRequest`/`DisassociateRequest` using `payload.items` (`[{id, relationship, related_entity, related_id}]`) or `payload.records` with defaults `payload.relationship`, `payload.related_entity`, and optional `payload.primary_entity_role` (`Referencing`/`Referenced` for self-referencing N:N). Duplicate links or missing records isolate errors to the failing row.

## `bulk_schedule_transaction` — manage_data(resource='bulk') -- Count, recurring delete schedules & bounded transactions

- `action='count'`: read-only `RetrieveTotalRecordCountRequest` for `payload.entities` / `payload.entity_names` (or `entity_name`, max 100 tables). Returns per-table snapshot counts with freshness/limitation notes; 0 writes.
- `action='schedule_delete'`: creates a recurring `BulkDeleteRequest` with mandatory filter (`fetchxml`/`fetch_xml`/`filter`), validated `recurrence_pattern` (e.g. `FREQ=DAILY;INTERVAL=1;`), UTC-converted `start_date_time` (with optional `time_zone`), optional `job_name`, `to_recipients`, `cc_recipients`, record count preview, duplicate active schedule detection, `ProtectedSystemTables` guard, `dry_run`, and confirmation.
- `action='list_schedules'`: read-only listing of recurring bulk delete jobs from `bulkdeleteoperation` + `asyncoperation` (optional `payload.include_completed`, default `false`).
- `action='cancel_schedule'`: cancels an open/waiting bulk delete schedule (`record_id` or `payload.async_operation_id`) via `UpdateRequest` (`statecode=3, statuscode=32`) — never deletes the job record and never claims to restore previously deleted data.
- `action='transaction'`: bounded single `ExecuteTransactionRequest` (max 50 operations in `payload.operations` `[{operation, entity, id, fields_json, ...}]` or `payload.operations_json`, never split) restricted to allowlisted operations (`create`, `update`, `delete`, `associate`, `disassociate`, `set_state`, `assign`). Pre-flight validates all items before item 0: blocks `ProtectedSystemTables`, **Elastic tables** (`TableType='Elastic'` / Elastic provider / `flowrun` / `elasticfileattachment`), Virtual/external providers, nested batches, and duplicate associate links. Supports `row_version`, `dry_run`, confirmation, and reports `ExecuteTransactionFault.FaultedRequestIndex` rollback with external side-effect warnings.

## `poa_report` — inspect_diagnostics(resource='poa_report')

```json
{"resource":"poa_report","entity_name":"email","record_id":"11111111-1111-1111-1111-111111111111"}
{"resource":"poa_report","entity_name":"account","max_records":5000,"options":{"scope":"table"}}
{"resource":"poa_report","max_records":5000,"options":{"scope":"organization","top_n":20}}
```

Counts PrincipalObjectAccess (POA) rows with three scopes (strictly read-only):
- **Activity (default when `scope` is omitted and `entity_name` is empty or an Activity table)**: Counts POA rows by Activity type, including code `4200` resolved via `activitypointer.activityid`. Preserves legacy behavior unchanged.
- **`scope='table'` (or any non-Activity regular table in `entity_name`)**: Bounded POA scan (`max_records`, default 5000, max 50000) with `options.cursor` paging. Rejects unsupported tables (virtual, org-owned, intersect, `principalobjectaccess`, `activitypointer`). Distinguishes permission denied from zero rows and reports `completeness` (`complete`/`partial`), `isTruncated`, and `warnings`.
- **`scope='organization'`**: Org-wide top POA ranking by `options.top_n` (1–100, default 20) over bounded POA scan with `options.cursor`. Distinguishes `table` vs `activity` (`tableKind`), uses stable tie-breaking (`poaRows` desc, then `entity` asc), and reports `completeness`/`isTruncated`/`warnings`.

`poaRows` is the sum of four disjoint counts: `directOnlyRows`, `inheritedOnlyRows`, `bothRows`, and `noRightsRows`.

## `workflow_log` — inspect_diagnostics(resource='workflow_log')

```json
{"resource":"workflow_log","options":{"action":"steps","instance_id":"11111111-1111-1111-1111-111111111111"}}
{"resource":"workflow_log","options":{"action":"list","workflow_id":"22222222-2222-2222-2222-222222222222","status":"failed"}}
{"resource":"workflow_log","record_id":"33333333-3333-3333-3333-333333333333","options":{"action":"detail"}}
```

Read-only inspection of Classic Workflow (`workflow.category=0`, `asyncoperation.operationtype=10`) execution step logs (`workflowlog`):
- **`action='list'`**: Lists classic workflow log entries filtered by `workflow_id`, `instance_id`/`asyncoperation_id`, `status`, `from_date`, `to_date`, `minutes_ago`, `correlation_id`.
- **`action='steps'`**: Returns ordered steps for a workflow instance (`startedon`, `completedon`, `stepName`, `workflowLogId` tie-breaking), `durationMs`, and redacted error messages (Bearer/Basic tokens, secrets, passwords, API keys, SAS signatures masked with `messageRedacted=true`). Cursor paging (`options.cursor`) is bound to `action`/`instance_id`/`workflow_id` so instances are never mixed.
- **`action='detail'`**: Returns one `workflowlog` entry by `record_id` (`workflowlogid`) with duration and redacted message.
- Cloud Flows (`category=5`) and non-workflow system jobs (`operationtype!=10`) are rejected with guidance to use `inspect_automation(resource='flows')` or `inspect_diagnostics(resource='system_jobs')`.

## `bulk_upsert` — manage_data(resource='bulk') -- Batch create and upsert
- Each `action="upsert"` call accepts up to **5,000 rows**. Choose one input source: an inline array in `payload.records_json` or the path to a local `.json` or `.csv` file in `payload.records_file_path`.
- Successful rows remain committed if other rows fail. Check `items` before retrying. If a row was saved but its follow-up state update failed, use the saved record ID when retrying that state change.
- Per-record execution mode:
  - Without primary key (`<entity>id`) and without `key_fields`: runs `CreateRequest` (Dataverse generates the GUID and stamps the shared `importSequenceNumber`).
  - With primary key (`<entity>id` as a GUID string): runs `UpsertRequest` with `Entity(logicalName, id)` to create with that exact GUID or update if the record already exists. Duplicate primary keys in one batch are rejected per item.
  - With `key_fields` as an array of column logical names, the tool runs `UpsertRequest` using `KeyAttributeCollection`. Each record must include all specified alternate key fields.
- Supply `statecode` and `statuscode` as integers or labels from the destination table (in JSON or CSV). For example, `{"accountid":"b2235a9f-2f65-49b2-9f84-548344f98c6a","name":"Contoso","statecode":"Inactive"}` upserts the account with its GUID and applies the Inactive state in step 2. The tool uses the state's default status reason when only a state is supplied; if only an inactive status reason is supplied, the tool uses its associated state.
- Records that require a non-active state or status change are updated in a follow-up parallel `ExecuteMultiple` `UpdateRequest` batch using the same `max_parallelism` and `bypass_custom_logic`. Check `items[].stateUpdate.status`, `items[].stateUpdate.error`, and top-level `stateUpdated` for the outcome. If step 2 fails, the step 1 record stays committed and the batch reports `partial`.
- Activity party fields use arrays of `{ "id": "<guid>", "type": "<entity>" }`; a single object is wrapped automatically. Do not supply `participationtypemask`.
- Pure-create records are stamped with the batch `importsequencenumber`, calculated as `max(999990, maxInTable+1)` and returned as `importSequenceNumber`. A value explicitly provided for a record wins without duplicate checking. Use the returned value to find the batch.
- `bypass_custom_logic=true` bypasses custom sync and async plugins/workflows (`CustomSync,CustomAsync`), requires System Administrator, and is false by default.
- Structured result includes `created`, `updated` (from `UpsertResponse.RecordCreated`), `succeeded`, `failed`, `stateUpdated`, `durationSeconds`, and per-row `items`.

## `bulk_delete` — manage_data(resource='bulk', action='delete') — Confirmed batch deletion

```json
{"resource":"bulk","action":"delete","entity_name":"account","payload":{"importsequencenumber":999990,"preview":true}}
```

Use an exact table logical name and at least one selector. `importsequencenumber` is a positive integer, such as the `importSequenceNumber` from a completed pure-create upsert. `record_ids` is an array of distinct record GUIDs. When supplied together, every supplied GUID must match that import sequence. Import sequence values can be reused, so review the matched records. Protected system tables are blocked. The limit is 100 directly selected records. This synchronous transactional action is intended for selections of up to 100 records. For larger sets, use `action='delete_job'` to create a native asynchronous job without passing GUIDs through the client.

Preview defaults to `true`. Review the environment, table, matched count, records, and cascade risk before requesting execution with `preview:false`. If the client advertises form support, the server opens one MCP Elicitation form with the definitive GUIDs, environment, and table. When `matched >= 20` or cascade delete relationships exist, the form also requires two-factor typing of the exact table logical name (`confirmTableName`; a mismatch returns `status="confirmation_text_mismatch"`). The user responds in the client. Chat replies and tool arguments cannot supply the form approval. Clients without form support can preview by default. Operator-set startup policies can bypass elicitation either when form support is absent (`--bypass-unsupported-elicitation` / `DEVKIT_*_BYPASS_UNSUPPORTED_ELICITATION=true`) or for all clients (`--bypass-elicitation` / `DEVKIT_*_BYPASS_ELICITATION=true`). Report a blocked, declined, or cancelled confirmation and stop.

Preview and server dry-run submit zero deletes. Once approved, the tool splits the approved GUIDs into batches of up to `batch_size` records (default 25, range 1–100) and sends up to `max_parallelism` batches concurrently (default 4, range 1–4). Each batch is one Dataverse transaction of row-version-checked deletes. A rejected row rolls back its batch. Other batches commit independently. Use `batch_size:100` when all approved records must share one transaction. Pass `bypass_custom_logic:true` (JSON Boolean, default `false`; requires System Administrator / `prvBypassCustomBusinessLogic`) to attach `BypassBusinessLogicExecution=CustomSync,CustomAsync` to every `DeleteRequest` in the batch.

Tables without row-version checks are blocked for standard SQL tables. For **Elastic Tables** (`TableType='Elastic'`), bulk delete executes via Dataverse `DeleteMultiple` without SQL row-version checks and supports optional `payload.partition_id` (attached to each `EntityReference.KeyAttributes["partitionid"]`). Cascade rules and plug-ins can affect related records outside the selected set. The returned `matched` and `deleted` counts cover direct targets. Check each entry in `batches` for status and record IDs. If an outcome is unknown, read the listed records before requesting another deletion.

## `bulk_delete_job` — manage_data(resource='bulk', action='delete_job') — Asynchronous Bulk Delete

Use the native Dataverse `BulkDeleteRequest` for more than 100 records, including filtered selections and table-wide deletions (100,000+). The selection stays in Dataverse as a `QueryExpression`; record GUIDs are not returned to the MCP client. Use `delete` above for small, explicit GUID sets that need synchronous transaction and row-version guarantees. Note: `BulkDeleteRequest` queues an asynchronous server job and does not accept `bypass_custom_logic`.

```json
{"resource":"bulk","action":"delete_job","entity_name":"account","payload":{"preview":true}}
```

Pass the exact lowercase logical name as top-level `entity_name`. Protected system tables are blocked. Use `payload.fetchxml` to restrict the selection. Omitting it, supplying no conditions, or supplying conditions only under outer joins is treated as a full-table request for confirmation. `job_name` defaults to `MCP Bulk Delete - <entity> - <UTC yyyyMMdd-HHmmss>`. `send_email` defaults to false.

Preview is the default. It validates the table/query, estimates matching rows, returns up to five sample IDs and primary names, and lists relationships configured to cascade deletes. For an unfiltered table, the estimate uses Dataverse's `RetrieveTotalRecordCountRequest`; this table statistic may be cached. For filtered FetchXML, the query's returned total count is capped at 5,000, with `countExceeded5000` indicating when the cap was exceeded. Preview and server dry-run submit no jobs and return `status="preview"` with `confirmationRequired=true`.

To request submission, pass `payload.preview:false`. When the estimated match count is `0` (and not capped), the tool fast-fails with `status="no_matches"` before opening Elicitation. Otherwise the MCP Elicitation form shows the environment, host, table, filter scope, estimated count, matching samples when available, job name, and cascade risk. For a full-table job or when `payload.bypass_recycle_bin:true`, the user also types the exact table logical name in the form (`confirmTableName`; mismatch returns `status="confirmation_text_mismatch"`). Setting `payload.bypass_recycle_bin:true` requires the System Administrator role and submits `POST BulkDelete` with `Options.CanRecoverDeletedRecords=false` so matching records are permanently purged without Recycle Bin storage. With the default startup policy, a client without form support returns `status="elicitation_unsupported"`. A declined or cancelled form stops submission. Submitted jobs return `status="submitted"` and `jobId` (the asyncoperation ID).

Check progress with `action='delete_job_status'` and pass the job GUID in top-level `record_id`. The response includes normalized `status`, `statusReason`, `successCount`, `failureCount`, `startedOn`, `completedOn`, and `errorMessage` when present.

```json
{"resource":"bulk","action":"delete_job_status","record_id":"11111111-1111-1111-1111-111111111111"}
```

## `file_backup` — Back up and restore a file or image column

`manage_data(resource='file', action='delete')` clears one column on one record. DevKit checks the existing value, then asks for confirmation. Before submitting the deletion, it saves the original binary and its Envelope v2 `.meta.json` sidecar under `.devkit/{env}/file/{entity_name}/`. For images it downloads the full-size version. If the full-size image is unavailable or DevKit cannot read, download, or save the backup, deletion stops. Dry-run shows the intended deletion without writing backup files.

```json
{"resource":"file","action":"delete","entity_name":"account","record_id":"11111111-1111-1111-1111-111111111111","payload":{"column_name":"new_document"}}
```

Keep both `backupPath` (the binary) and `metaBackupPath` (the sidecar) returned in `[Detail]`. Use either path for `payload.backup_path` and keep the pair in the same directory. Undo checks the Dataverse environment host and the stored SHA-256, then uploads the saved bytes under the original filename to the original record and column. An undo can replace the column's current value. When Dataverse omits the original image filename, DevKit uses the same column-based filename as `file / download`.

```json
{"resource":"file","action":"undo","payload":{"backup_path":".devkit/default/file/account/11111111-1111-1111-1111-111111111111-20261211123000-new_document-example.pdf.meta.json"}}
```

For deleted records, use `manage_data(resource='deleted', action='list'|'detail'|'undo')` (`payload.name_filter`, `max_records`, `record_ids`, `name_prefix` default `"[RESTORE] "`) when the records are available in Dataverse Recycle Bin. For `resource='file'`, `info`/`upload`/`download` use `payload.column_name`, `file_path` (local path or `http(s)://` URL) or inline `content_base64` (`< 1 MB`, requires `file_name`), and `full_size` (boolean, image download). For `resource='demo', action='generate'`, pass `entity_name`, `payload.from_date` & `payload.to_date` (ISO 8601, ask if missing), optional `count` (`1–500`, default `10`), `fields` (CSV logical names), `seed` (int), and `field_overrides` (`[{logicalname, operator: 'eq'|'in'|'startswith'|'endswith'|'contains'|'regex', values: [...]}]`).

## `field_formats` — manage_data(resource='record') -- Field Type Formats

With `action='create'`, set `solution_name` to the display or unique name of an unmanaged solution to include a supported component record. Examples include `connectionreference`, `workflow` (cloud flow), and `role`. Supply the record fields in `fields_json` as usual.

For single-record mutations (`create`, `update`, `delete`, `associate`, `disassociate`), set `payload.bypass_custom_logic:true` (default `false`) to attach `BypassBusinessLogicExecution=CustomSync,CustomAsync` and bypass custom synchronous and asynchronous plugins/workflows (requires the System Administrator role / `prvBypassCustomBusinessLogic`).

With `action='add_to_solution'`, pass `entity_name` (`connectionreference`, `workflow`, or `role`), the existing `record_id`, and the unmanaged `solution_name`. Dry run previews the component and destination. The action adds the specified record with automatic dependency inclusion disabled.

With `action='remove_from_solution'`, pass the same three arguments to remove the record's membership in that unmanaged solution. The record remains in Dataverse. Dry run previews the component and solution.

With `action='list_solutions'`, pass `entity_name` and `record_id` to see the record's managed and unmanaged solution memberships. This read-only action returns the `solutions` array in normal and dry-run mode.

With `action='add_solution_component'`, pass the component's GUID or metadata ID in `record_id`, its name or integer `typeId` in `component_type`, and a custom unmanaged `solution_name`. Omit `entity_name`. Use `workflow` or `29` for a cloud flow, `role` or `20` for a security role, and `connectionreference` or the current environment's dynamic type ID for a connection reference. The action validates the component and solution, excludes automatic inclusion of dependencies and subcomponents, and supports dry-run.

### fields_json Format by Type

| Field Type | JSON Value Format | Example |
|-----------|------------------|---------|
| String/Memo | "value" | {"name": "Contoso Ltd"} |
| Integer | 42 | {"numberofemployees": 250} |
| Decimal/Money | 99.50 | {"revenue": 1000000.00} |
| Boolean | true or false | {"isprimary": true} |
| DateTime | "YYYY-MM-DD" or "YYYY-MM-DDTHH:mm:ssZ" | {"createdon": "2025-01-15"} |
| Lookup | GUID string | {"primarycontactid": "a1b2c3d4-..."} |
| Picklist/Status | integer value | {"statuscode": 1} |
| MultiSelect | [int, int, ...] | {"preferences": [100000001, 100000002]} |
| Clear a field | null | {"fax": null} |

### Polymorphic Lookup Syntax
For fields that can point to multiple entity types (e.g., customerid -> Account or Contact):

Key format: "fieldname@targetentity". Example: "customerid@account": "a1b2c3d4-e5f6-7890-abcd-ef1234567890"

The @ separator tells the system which entity type the GUID belongs to.

Common polymorphic lookups:
- customerid -> account, contact
- regardingobjectid -> multiple entities (context-dependent)
- ownerid -> systemuser, team

### Delete Considerations
- Protected system tables (including `publisher`, `report`, `solution`, `systemform`, `savedquery`, `webresource`, `role`, etc.) cannot be deleted via `manage_data` or `execute_webapi`.
- Single-record `delete` fast-fails on non-existent records (404) before opening MCP Elicitation, and discloses cascade/restrict delete relationships in the confirmation prompt.
- For **Elastic Tables** with custom partition keys, pass `payload.partition_id` on `manage_data(resource='record', action='delete')` (attached as `Parameters["partitionId"]` on both the pre-delete `RetrieveRequest` and `DeleteRequest`).
- For org-wide Recycle Bin configuration, use `manage_data(resource='deleted', action='status')`, `action='turn'` (`turn='on'|'off'`, optional `retention_days` 1–30), or `action='set_retention'` (`payload.retention_days` 1–30 to adjust retention while Recycle Bin is already ON). For org-wide Recycle Bin cleanup, `manage_data(resource='deleted', action='empty')` calls `EmptyRecycleBin` after checking Recycle Bin is enabled, enforcing System Administrator (`RoleGate`), and requiring strict 2FA confirmation (typing `EMPTY_RECYCLE_BIN`), returning `deletedCount` when reported by Dataverse.
- Some records fail to delete due to dependencies (child records, required lookups)
- Deleting a parent record may cascade-delete child records depending on relationship cascade config
- Use `inspect_metadata(resource='tables', name='<entity>')` to check relationships before deleting parent records

---

## `fetchxml_query` — query_data(mode='fetchxml') -- Curated Reference

### Basic Structure
```xml
<fetch>
  <entity name='account'>
    <attribute name='name' />
    <attribute name='accountid' />
    <filter type='and'>
      <condition attribute='statecode' operator='eq' value='0' />
    </filter>
    <order attribute='name' descending='false' />
  </entity>
</fetch>
```

For distinct results or aggregates, add the appropriate `distinct='true'` or `aggregate='true'` attribute to `<fetch>`.

### Common Operators
| Operator | Meaning | Example |
|----------|---------|---------|
| eq | Equals | value='0' |
| ne | Not equals | value='1' |
| gt, ge, lt, le | Greater/less than | value='2025-01-01' |
| like | Wildcard match | value='%contoso%' |
| null | Is null | (no value attr) |
| not-null | Is not null | (no value attr) |
| in | In list | <value>1</value><value>2</value> |
| between | Range | <value>1</value><value>100</value> |
| today | Today's date | (no value attr) |
| last-x-days | Last N days | value='30' |

### Relationship Joins (link-entity)

N:1 (Many-to-One): child -> parent
<link-entity name='contact' from='contactid' to='primarycontactid' link-type='inner' alias='c'>
  <attribute name='fullname' />
</link-entity>

1:N (One-to-Many): parent -> children
<link-entity name='contact' from='parentcustomerid' to='accountid' link-type='inner' alias='c'>
  <attribute name='fullname' />
</link-entity>

N:N (Many-to-Many): through intersect entity
<link-entity name='accountleads' from='accountid' to='accountid' link-type='inner'>
  <link-entity name='lead' from='leadid' to='leadid' link-type='inner' alias='l'>
    <attribute name='fullname' />
  </link-entity>
</link-entity>

### Aggregation
<fetch aggregate='true'>
  <entity name='opportunity'>
    <attribute name='estimatedvalue' alias='total_value' aggregate='sum' />
    <attribute name='statuscode' alias='status' groupby='true' />
  </entity>
</fetch>

Functions: count, sum, avg, min, max. Use groupby='true' for grouping.

### Rules
- Use lowercase logical names for everything
- Use inspect_metadata(resource='tables') to discover entity/attribute names if unsure
- DO NOT use top/count/page/paging-cookie in <fetch> -- use max_records, get_all, or continuation_token instead (the tool rejects these fetch attributes)
- Cursor paging: when `get_all=false` (default) and `hasMore=true`, the response includes `page` and an opaque HMAC-signed `continuationToken` (`fx1.`) bound to the normalized query, environment, and TTL. Pass it back in `continuation_token` with the same FetchXML to read the next page (cannot combine with `get_all=true`; raw `<cookie>` values and tampered/expired/cross-env tokens are rejected). Check `pagingWarning` if the query has no `<order>` element or the source returned no paging cookie.
- For advanced syntax, read schema://fetchxml

### Output Shape and Lookup Fields
- `query_data(mode='fetchxml')` returns rows under `records` (each row includes `_entity` and `_id`, plus flattened join keys such as `u.fullname`). By contrast, `query_data(mode='sql')` returns rows under `rows` (see `docs://instructions_for_sql`).
- Lookup and polymorphic fields (`EntityReference`, including `link-entity` aliased lookups) keep their display/formatted text under `<field>` and emit companion keys `_<field>_value` (target GUID in `D` format) and `_<field>_logicalname` (target entity logical name, when present) in inline JSON output, JSON/auto exports, and CSV exports. For aliased lookups (`alias.field`), the companion keys are `alias._field_value` and `alias._field_logicalname`.
- `export_format='import_json'` reads raw entities directly and continues emitting `<field>@<logicalname>: "<guid>"` for `manage_data(resource='bulk', action='upsert')`.

---

## `search_syntax` — query_data(mode='search') -- Search Syntax

### Search Operators
| Operator | Meaning | Example |
|----------|---------|---------|
| (default) | OR between words | john smith -> john OR smith |
| + | AND | hotel+wifi -> both required |
| `\|` | OR (explicit) | `wifi\|luxury` |
| - | NOT | -pool -> exclude pool |
| * | Trailing wildcard | Alp* -> Alpine, Alpha, etc. |
| (quotes) | Exact phrase | use double quotes around phrase |
| () | Grouping | hotel+(wifi|luxury) |

### Prerequisite
Relevance Search must be enabled in Power Platform admin center:
1. Go to https://admin.powerplatform.microsoft.com
2. Select environment -> Settings -> Product -> Features
3. Under 'Dataverse Search', select 'On'
4. Save and wait for indexing to complete

### Advanced Search, Suggest & Autocomplete
- **`mode='search'`**: Supports `skip` (0–1000 for multi-page paging), `facets` (CSV/semicolon or JSON array, e.g. `address1_city,count:5;industrycode`), and `orderby` (e.g. `name asc, createdon desc`). Omitting these preserves the default output shape. Never triggers `RetrieveTotalRecordCount` (use `manage_data` bulk delete/count for exact table counts).
- **`mode='suggest'`**: Calls `searchsuggest` and returns `suggestions: [{ text, entity, recordId, objectTypeCode, attributes }]` (supports `entities`, `filter`, `orderby`, `fuzzy`, `max_records`; rejects `skip`/`facets`).
- **`mode='autocomplete'`**: Calls `searchautocomplete` and returns `value` + `completedQuery` (supports `entities`, `filter`, `fuzzy`; rejects `skip`/`facets`/`orderby`).
- Search errors are categorized (`search_disabled`, `index_not_ready`, `throttled` for HTTP 429, `invalid_field`).

### Limitations
- Max 100 results per query
- For larger datasets or precise filtering, use query_data(mode='fetchxml')
- Only searches fields indexed by Relevance Search (use query_data(mode='search_status') to check)

### OData Filter Syntax
Use the `filter` parameter to pass an OData filter to the search request:
- statecode eq 0 -- active records only
- createdon gt 2024-01-01 -- created after date
- Operators: eq, ne, gt, ge, lt, le, and, or, not

## `duplicates` — manage_data(resource='duplicates')

```json
{"resource":"duplicates","action":"retrieve","entity_name":"account","record_id":"11111111-1111-1111-1111-111111111111"}
{"resource":"duplicates","action":"bulk_detect","entity_name":"account","payload":{"job_name":"Detect Account Duplicates"}}
{"resource":"duplicates","action":"results","record_id":"22222222-2222-2222-2222-222222222222","payload":{"max_records":50}}
```

- **`retrieve`**: Runs `RetrieveDuplicatesRequest` for one record (by `record_id` or `payload.fields_json`) after checking org/table duplicate detection flags and published rules. Supports `page`/`max_records`/`cursor`. Never merges or deletes source records.
- **`bulk_detect`**: Submits `BulkDetectDuplicatesRequest` for `entity_name` (optional `payload.fetchxml`, `job_name`, `send_email`, `recurrence_pattern`, `recurrence_start_time`), returns `jobId`. Dry-run performs zero writes.
- **`results`**: Checks `asyncoperation` status for `record_id` (job GUID; reports `job_failed` on failure) and pages `duplicaterecord` pairs (`baseRecordId`, `duplicateRecordId`, `duplicateRuleId`) with `page`/`cursor`/`max_records`. Never modifies source records.
