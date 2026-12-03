# DynamicsCrm.DevKit MCP — Full 14-Tool Live Test Report (TestAllMcpCall3)

- **Generated:** 2026-12-03 07:43:24
- **Environments:** `mcp-0` (Fresh Live), `mcp-1` & `mcp-2` (Dry-Run)
- **Total Duration:** 803.6s (sum of 14 suites)

| # | Tool / Suite | PASS | FAIL | Total | Time (s) | Capture |
|---|---|---:|---:|---:|---:|---|
| 01 | **get_context (whoami, connections, parse_url)** | 6 | 0 | 6 | 7.8 | [1.get_context.md](./1.get_context.md) (PASS) |
| 02 | **inspect_automation (plugins, workflows, flows, bpfs, business_rules, messages)** | 7 | 0 | 7 | 10.2 | [2.inspect_automation.md](./2.inspect_automation.md) (PASS) |
| 03 | **inspect_diagnostics (audit, plugin_traces, system_jobs, record_access, poa_report, health_check)** | 7 | 0 | 7 | 9.6 | [3.inspect_diagnostics.md](./3.inspect_diagnostics.md) (PASS) |
| 04 | **inspect_metadata (tables, solution_components, component_layers, custom_controls, dependencies, pages, impact, env_diff)** | 8 | 0 | 8 | 18.6 | [4.inspect_metadata.md](./4.inspect_metadata.md) (PASS) |
| 05 | **query_data (fetchxml, sql, search, search_status)** | 4 | 0 | 4 | 3.3 | [5.query_data.md](./5.query_data.md) (PASS) |
| 06 | **read_instruction (catalog, Auto-TOC, section filters, schemas)** | 4 | 0 | 4 | 1.3 | [6.read_instruction.md](./6.read_instruction.md) (PASS) |
| 07 | **execute_webapi (GET, POST/PATCH/DELETE live, redirect guards, dry-run block)** | 4 | 0 | 4 | 6.4 | [7.execute_webapi.md](./7.execute_webapi.md) (PASS) |
| 08 | **manage_data (record CRUD/set_state/associate/share, bulk, file, deleted, demo)** | 6 | 0 | 6 | 68.7 | [8.manage_data.md](./8.manage_data.md) (PASS) |
| 09 | **manage_schema (table, capabilities, all column types, relationships 1:N & N:N, global choice, alternate key)** | 5 | 0 | 5 | 425.5 | [9.manage_schema.md](./9.manage_schema.md) (PASS) |
| 10 | **manage_ui (form, view, chart, dashboard, theme, app)** | 5 | 0 | 5 | 141.8 | [10.manage_ui.md](./10.manage_ui.md) (PASS) |
| 11 | **manage_commanding (ribbon & modern command bar appaction)** | 3 | 0 | 3 | 30.2 | [11.manage_commanding.md](./11.manage_commanding.md) (PASS) |
| 12 | **manage_logic (custom_api CRUD, function list/detail, automation state validation)** | 3 | 0 | 3 | 12.8 | [12.manage_logic.md](./12.manage_logic.md) (PASS) |
| 13 | **manage_assets (webresource CRUD, report list/detail)** | 3 | 0 | 3 | 19.1 | [13.manage_assets.md](./13.manage_assets.md) (PASS) |
| 14 | **manage_admin (role, field_security, env_var, org_setting, publisher, solution, audit, publish)** | 5 | 0 | 5 | 48.3 | [14.manage_admin.md](./14.manage_admin.md) (PASS) |
| **ALL** | **TOTAL** | **70** | **0** | **70** | **803.6** | — |
