# DynamicsCrm.DevKit MCP — Full 14-Tool Live Test Report (TestAllMcpCall3)

> Historical live test results recorded at the build under test. See the [current MCP tool catalog](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/MCP-Tools) for the current contract and supported arguments.

- **Generated:** 2026-12-03 11:00:30
- **Environments:** `mcp-0` (Fresh Live), `mcp-1` & `mcp-2` (Dry-Run)
- **Total Duration (Sum of 14 Suites):** 1614.9s

| # | Tool / Suite | PASS | FAIL | Total | Time (s) | Capture |
|---|---|---:|---:|---:|---:|---|
| 01 | **get_context (whoami, connections, parse_url)** | 6 | 0 | 6 | 7.8 | [1.get_context.md](./1.get_context.md) (PASS) |
| 02 | **inspect_automation (plugins, workflows, flows, bpfs, business_rules, messages — list + detail)** | 8 | 0 | 8 | 11.7 | [2.inspect_automation.md](./2.inspect_automation.md) (PASS) |
| 03 | **inspect_diagnostics (audit, plugin_traces, system_jobs, record_access, poa_report, health_check)** | 7 | 0 | 7 | 12.5 | [3.inspect_diagnostics.md](./3.inspect_diagnostics.md) (PASS) |
| 04 | **inspect_metadata (tables, solution_components, component_layers, custom_controls, dependencies, pages, impact, env_diff)** | 8 | 0 | 8 | 38.9 | [4.inspect_metadata.md](./4.inspect_metadata.md) (PASS) |
| 05 | **query_data (fetchxml, sql, search, search_status)** | 5 | 0 | 5 | 11.8 | [5.query_data.md](./5.query_data.md) (PASS) |
| 06 | **read_instruction (catalog, Auto-TOC, section filters, full 100% resource sweep)** | 4 | 0 | 4 | 1.4 | [6.read_instruction.md](./6.read_instruction.md) (PASS) |
| 07 | **execute_webapi (GET, POST/PATCH/DELETE live, redirect guards, dry-run block)** | 4 | 0 | 4 | 6.4 | [7.execute_webapi.md](./7.execute_webapi.md) (PASS) |
| 08 | **manage_data (record CRUD/set_state/associate/share, bulk/delete_job, file/image, deleted, demo)** | 6 | 0 | 6 | 106.6 | [8.manage_data.md](./8.manage_data.md) (PASS) |
| 09 | **manage_schema (table, capabilities, 12 column types + update, relationships 1:N/N:N + update, global choice, alternate key)** | 5 | 0 | 5 | 522.3 | [9.manage_schema.md](./9.manage_schema.md) (PASS) |
| 10 | **manage_ui (form, view, chart, dashboard, theme, app)** | 9 | 0 | 9 | 491.1 | [10.manage_ui.md](./10.manage_ui.md) (PASS) |
| 11 | **manage_commanding (classic ribbon & modern command bar appaction deep lifecycle)** | 6 | 0 | 6 | 202.1 | [11.manage_commanding.md](./11.manage_commanding.md) (PASS) |
| 12 | **manage_logic (custom_api CRUD, function list/detail, automation state validation)** | 3 | 0 | 3 | 13.1 | [12.manage_logic.md](./12.manage_logic.md) (PASS) |
| 13 | **manage_assets (webresource CRUD & SSRS report list/detail/download/create/add_dataset/update_dataset)** | 4 | 0 | 4 | 18.8 | [13.manage_assets.md](./13.manage_assets.md) (PASS) |
| 14 | **manage_admin (role, field_security, env_var, org_setting, publisher, solution, audit, publish)** | 5 | 0 | 5 | 170.4 | [14.manage_admin.md](./14.manage_admin.md) (PASS) |
| **ALL** | **TOTAL** | **80** | **0** | **80** | **1614.9** | — |
