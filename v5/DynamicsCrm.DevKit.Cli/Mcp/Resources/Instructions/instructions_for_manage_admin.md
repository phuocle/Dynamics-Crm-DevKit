# Roles, environment variables, and publishing with `manage_admin`

## Role

For `list`, optional payload filters are `role_name` (contains), `business_unit_id`, and integer `max_records`. For `detail`, select a role by GUID or name in `target` and optionally filter its privileges by `entity_name`. For `user`, pass an email or GUID in `payload.user_id` and optionally filter by `entity_name`. The router uses `payload.role_id` as a fallback when `target` is empty.

Create

```json
{"resource":"role","action":"create","solution_name":"MySolution","payload":{"role_name":"Ticket Reviewer"}}
```

Optional `payload.business_unit_id` is a GUID string and defaults to the root business unit.

Update

```json
{"resource":"role","action":"update","target":"11111111-1111-1111-1111-111111111111",
 "payload":{"privileges":[{"entity":"account","right":"Read","depth":"User"}]}}
```

`right`: `Create`, `Read`, `Write`, `Delete`, `Append`, `AppendTo`, `Assign`, `Share`, or `*`. `depth`: `User`, `BusinessUnit`, `Parent:ChildBU`, `Organization`, or `None` to remove the privilege. Use `payload.role_name` to rename.

Delete

```json
{"resource":"role","action":"delete","target":"11111111-1111-1111-1111-111111111111"}
```

Role mutations require System Administrator. For `assign` or `unassign`, pass the role GUID in `target` and select the user or team in `payload.user_id` or `payload.team_id`. For `copy`, use the source role GUID as `target` and the new name in `payload.role_name`. For `restore`, pass the update or delete result's `backupPath` in `payload.backup_path`.

## Environment variable

For `list`, use optional `solution_name` and integer `payload.max_records`. For `detail`, `update`, `delete`, or `clear`, select the variable in `target` or `payload.variable_name`. `clear` removes the current value so the default can take effect. Optional `payload.description` is a string on create or update.

Create

```json
{"resource":"env_var","action":"create","solution_name":"MySolution",
 "payload":{"display_name":"Review Enabled","type":"boolean","default_value":"false","value":"true"}}
```

`type`: `string`, `number`, `boolean`, `json`, `datasource`, `secret`. Use strings for `default_value` and `value`. The schema name is derived from the solution publisher prefix and display name.

Update

```json
{"resource":"env_var","action":"update","target":"prefix_ReviewEnabled","payload":{"value":"false"}}
```

Delete

```json
{"resource":"env_var","action":"delete","target":"prefix_ReviewEnabled"}
```

## Publish

Use `resource='publish'` with `action='publish'` or omit the action. Payload target lists (`entities`, `optionset_names`, `dashboards`, `webresources`, `appmodules`) are comma-separated strings. `include_ribbons`, `include_global_optionset`, and `include_sitemap` are booleans. With no targets, the tool runs PublishAll.

```json
{"resource":"publish","target":"account,contact","payload":{"webresources":"prefix_/review.js"}}
```
