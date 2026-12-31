# 🤖 DynamicsCrm.DevKit MCP Server

**Human & AI-Agent Discovery, Setup, and Capability Guide for `devkit mcp`**

`DynamicsCrm.DevKit.Cli` ships a production-grade **Model Context Protocol (MCP)** stdio server for Microsoft Dataverse, Dynamics 365, and Power Platform. One single `devkit mcp` process can inspect, query, customize, diagnose, and administer **multiple Dataverse environments** safely — with built-in dry-run protection, interactive MCP Elicitation confirmations, automatic Envelope v2 backups with undo, and zero ad-hoc scripts.

[![NuGet CLI](https://img.shields.io/nuget/v/DynamicsCrm.DevKit.Cli?label=DynamicsCrm.DevKit.Cli)](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)
[![NuGet Downloads](https://img.shields.io/nuget/dt/DynamicsCrm.DevKit.Cli)](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)

- **Version:** `4.44.44.44` · **Transport:** `stdio` (JSON-RPC over `stdout`, diagnostic logs on `stderr`)
- **Surface:** **14** consolidated tools (`6` read-only, `8` mutating) · **4** `schema://` XML schema resources · **15** `docs://` on-demand instruction guides · **9** built-in prompt playbooks
- **Quick Navigation:** [AI Agent Setup Protocol](#-ai-agent-discovery--automated-setup-protocol) · [2-Minute Quick Start](#-2-minute-quick-start-for-humans) · [Auth & Multi-Env `.env`](#-authentication--multi-environment-env) · [MCP Client Configs](#-mcp-client-configurations) · [14 Tools](#-14-consolidated-mcp-tools) · [9 Prompt Playbooks](#-9-built-in-prompt-playbooks) · [Resources & Guides](#-mcp-resources--on-demand-instruction-guides) · [Safety & Governance](#-safety-governance--recovery) · [Prompts to Try](#-copy-paste-prompts-to-try) · [Troubleshooting](#-troubleshooting)

---

## 🧠 AI Agent Discovery & Automated Setup Protocol

> **For AI Agents (Claude Code, Codex, VS Code Copilot, Antigravity, ZCode, Cursor, Windsurf, etc.):**
> If a user pointed you to this repository to discover and configure DynamicsCrm.DevKit MCP, follow steps **1 → 5** in order. Do not guess CLI flags, environment variable names, or tool parameters.

### Step 1 — Install or verify the `devkit` global CLI

Check whether `.NET` and `devkit` are installed:

```powershell
dotnet --version
devkit --version
```

If `devkit` is missing, install it globally (or update an older version):

```powershell
dotnet tool install --global DynamicsCrm.DevKit.Cli
# or update an existing installation:
dotnet tool update --global DynamicsCrm.DevKit.Cli
```

### Step 2 — Inspect live offline metadata (no Dataverse connection needed)

```powershell
devkit mcp --setup-guide --plain
devkit mcp --tools --plain
devkit mcp --prompts --plain
```

### Step 3 — Configure project `.env` (recommended multi-org mode)

1. **Never commit secrets.** Before creating or editing `.env` in the workspace root, verify `.env` is ignored by `.gitignore` (add `.env` to `.gitignore` if missing).
2. **Never set OS environment variables for DevKit.** `devkit mcp` reads the nearest `.env` file by searching upward from the server's working directory (`cwd`) to the drive root — OS environment variables are intentionally **not** read for connection values.
3. **Choose the simplest safe auth mode for the user:**
   - **Local developer with PAC CLI:** Run `pac auth list`. If a profile already has a Dataverse URL, use `DEVKIT_AUTH_TYPE=FromPac` and `DEVKIT_PAC_PROFILE=<name>` (no URL or secret needed).
   - **Enterprise / unattended / CI / shared agent:** Prefer `Certificate`, `WorkloadIdentity`, `ManagedIdentity`, `DefaultAzure`, or `ClientSecret`.
   - **Interactive local session without PAC CLI:** Use `Interactive` (browser + MFA + cross-platform MSAL token cache) or `DeviceCode` (SSH/WSL/containers).
   - Ask the user **only** for missing values (environment URL, PAC profile, tenant/client ID, secret/cert path, or whether additional UAT/PROD groups should be marked `DRY_RUN=true`).
4. **Add `DRY_RUN=true`** on any staging/production group (for example `DEVKIT_1_DRY_RUN=true`) so accidental mutations are blocked at the server boundary.

### Step 4 — Generate or merge stdio MCP client configs (1 command with `devkit ai init`)

- **Fastest path (recommended):** Run `devkit ai init` (preview first with `devkit ai init --dry-run`) to auto-detect your DevKit workspace and safely generate/merge local MCP configs for **all 5 supported clients** (Antigravity, Codex, Claude Code, ZCode, GitHub Copilot), a managed `AGENTS.md` + thin client pointers (`CLAUDE.md`, `.github/copilot-instructions.md`), parameterized `devkit-*` skills, and exported MCP prompt skills — without ever reading or modifying `.env`. Use `devkit ai init --update` later to refresh DevKit-managed blocks without touching custom user rules or other MCP servers.
- **Manual path:** Use **only** the instance name (and optional `--env <id|alias|default>`) in `args` so `.env` mode is selected.
- **Critical mutual-exclusivity rule:** Adding *any* other configuration flag (`--auth`, `--conn`, `--dry-run`, `--bypass-elicitation`, `--bypass-unsupported-elicitation`, `--as-user`, `--plain`) switches `devkit mcp` into **args-only mode** (single organization, skips `.env`, rejects `--env`).
- Set the client tool timeout to **10 minutes** (`600` seconds / `600000` ms) to accommodate metadata publish, solution import, and bulk operations.
- See exact per-client JSON/TOML snippets in [MCP Client Configurations](#-mcp-client-configurations).

### Step 5 — Reload the MCP client and verify live connectivity

After reloading/restarting the MCP client, run these verification tool calls before reporting setup complete:

| Order | Tool | JSON arguments | What to verify |
|---|---|---|---|
| 1 | `get_context` | `{"action":"connections"}` | Lists all configured `.env` groups offline with aliases, startup group, and `dryRun` policy. |
| 2 | `get_context` | `{"action":"whoami"}` | Confirms live startup connection (`URL`, `OrganizationId`, user, roles, `dryRun`, process `PID`). |
| 3 | `get_context` | `{"action":"whoami","env":"<alias>"}` | *(If multiple groups configured)* Confirms lazy on-demand connection to the secondary group. |

### Runtime Rules for AI Agents Using DevKit MCP

- **Call tools directly** when inputs are clear; never guess Dataverse logical names, GUIDs, or payload keys.
- **Read targeted guide sections on demand** with `read_instruction(name, section)` using exact `snake_case` keys listed in the target tool's description (max **4** sections/call; **16 KiB** multi-section cap; reserved keys `all`, `null`, `default`, `toc` are rejected).
- **Read XML schemas via MCP `resources/read`** (`schema://fetchxml`, `schema://formxml`, `schema://layoutxml`, `schema://dialogxml`) — do **not** pass `schema://` URIs to `read_instruction`.
- **Never pass raw connection strings** to tools or prompts (especially `solution_rea`); always route via configured `.env` group IDs or aliases (`env`).
- **Batch publishing cleanly:** Pass `payload.publish: false` across consecutive schema/form/view/webresource edits, then call `manage_admin(resource="publish")` once at the end.

---

## ✨ Why `devkit mcp`?

- **14 consolidated, low-token tools** instead of dozens of fragmented endpoints — covering metadata, FetchXML/SQL/Relevance Search, CRUD & 5,000-row bulk upserts, schema & Power Apps column visualizations, forms, native dialogs (`formtype=8`), views, dashboards, apps, sitemaps, classic ribbon & modern command bar, web resources, SSRS reports, Word/Excel document templates, plugins/workflows/flows/BPFs/Business Rules/Custom APIs, security/audit/user settings, and Managed-to-Unmanaged **Solution REA**.
- **Multi-environment from one MCP server:** Configure `dev`, `uat`, and `prod` in a single `.env`, start one server, and pass `"env": "uat"` on any Dataverse tool call (with per-group `DRY_RUN` and `AS_USER` policies).
- **11 authentication modes + Sovereign Cloud auto-detection:** `FromPac`, `Interactive`, `DeviceCode`, `ClientSecret`, `Certificate`, `DefaultAzure`, `ManagedIdentity`, `WorkloadIdentity`, `AccessToken`, `OAuth`, and `AD` (auto-detects `.crm.microsoftdynamics.us`, `.crm.appsplatform.us`, `.crm.dynamics.cn`).
- **Defense-in-depth safety:** Startup-only `DRY_RUN`, interactive MCP `Elicitation.Form` (with 2FA typed confirmation for irreversible deletions/purges), automatic **Envelope v2 pre-delete backups** with `action="undo"`, and strict `stdout`/`stderr` protocol isolation.
- **9 built-in prompt playbooks:** Guided end-to-end workflows for plugin debugging, Where-Used impact analysis, pre-release audits, security troubleshooting, Mermaid ERDs, MDA scaffolding, dynamic Ribbon flyouts, native dialogs, and Managed-to-Unmanaged Solution REA.

---

## ⚡ 2-Minute Quick Start (For Humans)

### 1. Install the CLI global tool

```powershell
dotnet tool install --global DynamicsCrm.DevKit.Cli
```

### 2. Create a local `.env` in your project root *(keep it in `.gitignore`)*

Single environment using your active Power Platform CLI (`pac auth`) profile:

```dotenv
DEVKIT_AUTH_TYPE=FromPac
DEVKIT_PAC_PROFILE=DEV
DEVKIT_ALIAS=dev
```

Or multiple environments in one `.env` (writable `dev` + read-only dry-run `prod`):

```dotenv
# Group default, alias dev
DEVKIT_AUTH_TYPE=FromPac
DEVKIT_PAC_PROFILE=DEV
DEVKIT_ALIAS=dev

# Group 1, alias prod (mutations blocked at server startup)
DEVKIT_1_AUTH_TYPE=ClientSecret
DEVKIT_1_URL=https://prod.crm.dynamics.com
DEVKIT_1_CLIENT_ID=00000000-0000-0000-0000-000000000000
DEVKIT_1_CLIENT_SECRET=your-client-secret
DEVKIT_1_ALIAS=prod
DEVKIT_1_DRY_RUN=true
```

### 3. Bootstrap all AI clients in one command (or configure manually)

Run `devkit ai init` in your repository root to generate/merge local MCP configs for Antigravity, Codex, Claude Code, ZCode, and GitHub Copilot plus managed `AGENTS.md` and `devkit-*` skills:

```powershell
devkit ai init --dry-run   # preview planned [CREATE]/[UPDATE]/[MERGE]/[SKIP] actions
devkit ai init             # apply safely (preserves existing servers & never touches .env)
```

Or add `devkit mcp` manually to your AI client (example `.mcp.json` for Claude Code):

```json
{
  "mcpServers": {
    "dynamicscrm-devkit": {
      "command": "devkit",
      "args": ["mcp", "devkit-claude"],
      "timeout": 600000
    }
  }
}
```

Reload your client and ask your AI:

> *"Call `get_context` with `action='connections'` and `action='whoami'` to verify my Dataverse connection."*

---

## 🔐 Authentication & Multi-Environment `.env`

### Supported Authentication Modes (11)

Set `AUTH_TYPE` and matching keys with prefix `DEVKIT_` (default group) or `DEVKIT_<id>_` (numbered groups `1`, `2`, `100`, ...).

| `AUTH_TYPE` | Required keys | Optional keys | Best for |
|---|---|---|---|
| `FromPac` | `AUTH_TYPE=FromPac` | `PAC_PROFILE` *(defaults to active PAC profile)* | Fastest local dev setup reusing `pac auth list` (auto-resolves Dataverse URL cross-platform). |
| `Interactive` | `URL` | `TENANT_ID`, `CLIENT_ID` | Local browser login with MFA, Conditional Access, and cross-platform MSAL token caching. |
| `DeviceCode` | `URL` | `TENANT_ID`, `CLIENT_ID` | Headless/remote sessions (SSH, WSL, containers) authenticated from another browser. |
| `ClientSecret` | `URL`, `CLIENT_ID`, `CLIENT_SECRET` | `TENANT_ID` | Service principals, shared AI agents, and unattended automation. |
| `Certificate` | `URL`, `CLIENT_ID`, and `CERT_THUMBPRINT` **or** `CERT_PATH` | `TENANT_ID`, `CERT_PASSWORD`, `CERT_STORE` *(default `My`)* | Enterprise unattended MCP where client secrets are prohibited (alias `ClientCertificate`). Generate self-signed certs via `devkit auth cert --name DevKit-SPN --out .\certs`. |
| `DefaultAzure` | `URL` | `TENANT_ID`, `CLIENT_ID` | Automatic `Azure.Identity` chain (`az login`, Visual Studio, Managed Identity). |
| `ManagedIdentity` | `URL` | `CLIENT_ID` *(User-Assigned MI; omit for System-Assigned)* | Azure VMs, Dev Box, containers, and self-hosted agents. |
| `WorkloadIdentity` | `URL` | `TENANT_ID`, `CLIENT_ID` | Secretless OIDC federation in GitHub Actions / Azure DevOps. |
| `AccessToken` | `URL`, `ACCESS_TOKEN` | — | Pipelines supplying a pre-acquired Dataverse OAuth2 bearer token. |
| `OAuth` | `URL`, `USERNAME`, `PASSWORD` | `CLIENT_ID` | Legacy username/password environments. |
| `AD` | `URL`, `USERNAME`, `PASSWORD` | `DOMAIN` | On-premises Dynamics CRM / Active Directory. |

> You can also use `DEVKIT_CONNECTION` (or `DEVKIT_<id>_CONNECTION`) for a raw Dataverse SDK connection string (auto-decrypts DevKit-encrypted secrets and masks secrets in logs).

### Multi-Group `.env` Policy Keys & Rules

| Key (`DEVKIT_*` / `DEVKIT_<id>_*`) | Purpose |
|---|---|
| `ALIAS` | Friendly name for `--env` and tool `env` parameter (unique case-insensitively; ASCII letters, digits, `_`, `-`; starts with a letter; `default` is reserved). |
| `DRY_RUN` | `true` / `false`. Blocks Dataverse mutations for that group. Falls back to `DEVKIT_DRY_RUN`, then `false`. |
| `BYPASS_ELICITATION` | `true` / `false` (default `false`). Operator policy that bypasses interactive MCP Elicitation prompts for **all** clients (supported or unsupported). Use with caution. |
| `BYPASS_UNSUPPORTED_ELICITATION` | `true` / `false` (default `false`). Operator fallback that bypasses MCP Elicitation **only** when the client does not advertise `Elicitation.Form`; clients with Elicitation support are still prompted. |
| `AS_USER` | Impersonate a Dataverse user by `systemuserid` GUID or email for that group (requires System Administrator; validated on connect). |
| `DEVKIT_NO_COLOR` | Global (unprefixed). Any non-empty value disables ANSI color formatting in `.env` mode. |

Key group rules:
- Group IDs must be positive integers without leading zeros (`1`, `2`, `100`).
- Only the startup group connects on launch; other groups connect lazily on first tool call.
- Restart the MCP server after editing `.env`.
- `get_context(action="connections")`, `read_instruction`, and `schema://` resources have no `env` parameter.

### Args-Only Mode (Single Organization, No `.env`)

Passing **any** configuration option besides `[name]` and `--env` (including `--auth`, `--conn`, `--dry-run`, `--bypass-elicitation`, `--bypass-unsupported-elicitation`, `--as-user`, or `--plain`) selects **args-only mode**: serves one organization, requires complete connection arguments, skips `.env`, and cannot be combined with `--env` or both `--conn` + `--auth`.

```powershell
devkit mcp devkit-codex --auth FromPac --pacprofile DEV --dry-run
devkit mcp devkit-codex --auth ClientSecret --url "https://org.crm.dynamics.com" --clientid "<app-id>" --clientsecret "<secret>"
devkit mcp devkit-codex --conn "AuthType=ClientSecret;Url=https://org.crm.dynamics.com;ClientId=...;ClientSecret=..."
```

---

## 🔌 MCP Client Configurations

Launch the server from your project workspace directory (or set `cwd` in your client config) so `devkit mcp` discovers your local `.env`. All examples below use `.env` mode and recommend a **10-minute timeout**.

### Claude Code (`.mcp.json`)

```json
{
  "mcpServers": {
    "dynamicscrm-devkit": {
      "command": "devkit",
      "args": ["mcp", "devkit-claude"],
      "timeout": 600000
    }
  }
}
```

### OpenAI Codex (`.codex/config.toml`)

```toml
[mcp_servers.dynamicscrm-devkit]
command = "devkit"
args = ["mcp", "devkit-codex"]
startup_timeout_sec = 20
tool_timeout_sec = 600
```

### VS Code / GitHub Copilot (`.vscode/mcp.json`)

```json
{
  "servers": {
    "dynamicscrm-devkit": {
      "type": "stdio",
      "command": "devkit",
      "args": ["mcp", "devkit-copilot"]
    }
  }
}
```

### Google Antigravity (`.agents/mcp_config.json` or `~/.gemini/config/mcp_config.json`)

```json
{
  "mcpServers": {
    "dynamicscrm-devkit": {
      "command": "devkit",
      "args": ["mcp", "devkit-antigravity"],
      "timeoutSeconds": 600
    }
  }
}
```

*(Plugin-provided Antigravity MCP config lives at `.agents/plugins/<plugin>/mcp_config.json`. Set `"cwd"` when using the user-level file so `.env` resolves from your workspace.)*

### ZCode (`.zcode/config.json` or `~/.zcode/cli/config.json`)

```json
{
  "mcp": {
    "servers": {
      "dynamicscrm-devkit": {
        "type": "stdio",
        "command": "devkit",
        "args": ["mcp", "devkit-zcode"],
        "timeoutMs": 600000
      }
    }
  }
}
```

### Cursor / Windsurf / Claude Desktop / Generic Stdio Clients

```json
{
  "mcpServers": {
    "dynamicscrm-devkit": {
      "command": "devkit",
      "args": ["mcp", "DynamicsCrm.DevKit"]
    }
  }
}
```

### Selecting a Different Startup Group or Adding a Second Server

Change the default startup group on the same server entry with `--env <id|alias|default>`:

```json
"args": ["mcp", "devkit-claude", "--env", "prod"]
```

Or run a second independent server process (useful when you want separate default contexts side by side):

```toml
[mcp_servers.dynamicscrm-devkit-2]
command = "devkit"
args = ["mcp", "devkit-codex-2", "--env", "1"]
startup_timeout_sec = 20
tool_timeout_sec = 600
```

---

## 🧰 14 Consolidated MCP Tools

Verify the active catalog offline anytime with `devkit mcp --tools`. Token counts below are measured on the minified `tools/list` tool JSON with `o200k_base`.

### Read-Only Tools (6)

| Tool | Tokens | Resources / Modes | Wiki |
|---|---:|---|---|
| `get_context` | ~318 | `whoami`, `connections` *(offline)*, `parse_url` | [mcp_get_context](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_get_context) |
| `read_instruction` | ~348 | On-demand H2 section reader for the 15 `docs://` guides *(offline)* | [mcp_read_instruction](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_read_instruction) |
| `query_data` | ~854 | `fetchxml`, `sql`, `search`, `suggest`, `autocomplete`, `search_status` + CSV/JSON/`import_json` export | [mcp_query_data](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_query_data) |
| `inspect_automation` | ~1003 | `plugins` *(+ DLL/`.nupkg` download)*, `workflows`, `flows` *(+ runs/`action_io`)*, `bpfs`, `business_rules`, `slas`, `duplicate_rules`, `messages` | [mcp_inspect_automation](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_inspect_automation) |
| `inspect_diagnostics` | ~1426 | `audit`, `plugin_traces`, `system_jobs`, `solution_history`, `record_access`, `poa_report`, `workflow_log`, `import_log`, `health_check` | [mcp_inspect_diagnostics](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_inspect_diagnostics) |
| `inspect_metadata` | ~1592 | `tables` *(+ column visualizations, auto-number seed, labels)*, `solution_components` *(+ layer delta, `output_path` & 128 KB auto-save)*, `component_layers`, `custom_controls` *(+ `bundle_info`)*, `dependencies`, `pages` *(+ `detail`)*, `virtual_providers`, `impact` *(Where-Used)*, `env_diff` | [mcp_inspect_metadata](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_inspect_metadata) |

### Mutating Tools (8)

| Tool | Tokens | Resources & Highlights | Wiki |
|---|---:|---|---|
| `execute_webapi` | ~587 | Relative Web API `GET`/`POST`/`PUT`/`PATCH`/`DELETE` for verified row CRUD, `$metadata`, and virtual table `OnExternal*` events (> 16 KB auto-offload) | [mcp_execute_webapi](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_execute_webapi) |
| `manage_commanding` | ~1619 | Classic RibbonDiffXml (`ribbon`, entity + global `applicationribbon`, dynamic flyouts, `rebuild_cache`, auto-cleanup temp `DEVKIT_RIBBON` solution) & Modern Command Bar (`command`) | [mcp_manage_commanding](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_manage_commanding) |
| `manage_assets` | ~1628 | `webresource` *(+ `dependencies`)*, `report` *(+ local `.rdl` FetchXML datasets & metadata)*, `document_template` *(Word `.docx` & Excel `.xlsx` generate/compose/lifecycle)* | [mcp_manage_assets](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_manage_assets) |
| `manage_logic` | ~2605 | `custom_api` *(+ `invoke`)*, `classic_action`, `function` *(Power Fx)*, `business_rule`, `workflow`, `flow`, `bpf` *(SDK-native authoring & role binding)*, `duplicate_rule` | [mcp_manage_logic](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_manage_logic) |
| `manage_data` | ~3769 | `record` *(CRUD, alternate key, merge, qualify/win/close, queues, sharing)*, `connection`, `import`, `bulk` *(up to **5,000 rows** upsert, batch ops, atomic transaction, async/scheduled delete)*, `file`, `deleted` *(Recycle Bin)*, `duplicates`, `demo` | [mcp_manage_data](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_manage_data) |
| `manage_schema` | ~4162 | `table` *(+ 9 irreversible capabilities & virtual events)*, `column` *(+ formulas, autonumber, Power Apps `visualization`: `LineChart`/`HeatMap`/`RadialDial`/`StarRating`)*, `relationship`, `attribute_map`, `key`, `choice`, `team_template` | [mcp_manage_schema](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_manage_schema) |
| `manage_admin` | ~4649 | **24** resources: `role`, `user`, `business_unit`, `retention_policy`, `field_security`, `masking_rule`, `env_var`, `env_setting`, `currency`, `service_endpoint`, `sharepoint_site`, `document_location`, `user_setting`, `publisher`, `solution` *(+ 11 **Solution REA** `rea_*` actions)*, `connection_ref`, `connection_role`, `audit`, `diagnostics`, `team`, `queue`, `hierarchy`, `search_index`, `publish` | [mcp_manage_admin](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_manage_admin) |
| `manage_ui` | ~5268 | **10** resources: `form`, `dialog` *(native `formtype=8`)*, `dashboard` *(+ personal & Power BI read-only)*, `theme` *(classic & modern)*, `view`, `table_grid` *(Power Apps Grid & PCF)*, `chart`, `app`, `sitemap`, `offline_profile` | [mcp_manage_ui](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/mcp_manage_ui) |

Full tool catalog & legacy 42-tool migration map: [MCP Tools Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/MCP-Tools)

---

## 🎯 9 Built-in Prompt Playbooks

Verify offline with `devkit mcp --prompts`. Invoke these directly as MCP prompts in clients that support prompt slash commands:

| Prompt | What it orchestrates |
|---|---|
| `debug_plugin_error` | Correlates a record URL or correlation ID across `plugin_traces`, failed `system_jobs`, and registered `plugins` steps/images to pinpoint root cause. |
| `dynamic_ribbon_flyout` | Guides end-to-end creation of a UCI-compliant `PopulateDynamically` Ribbon `FlyoutAnchor` (entity or global `applicationribbon`). |
| `entity_erd` | Inspects tables or a solution and produces a Mermaid `erDiagram` plus keys and Calculated/Rollup/Power Fx dependencies. |
| `impact_analysis` | Runs Where-Used blast-radius analysis across forms, views, charts, formulas, plugins, workflows, relationships, keys, and SDK dependencies. |
| `pre_release_audit` | Runs `health_check` (active layers, missing deps, unfiltered update plugins, empty env vars, errors) and optional cross-env `env_diff` for a Go/No-Go checklist. |
| `scaffold_dialog` | Designs, preflight-validates (`canApply`), and creates a native Dataverse dialog (`systemform` `type = 8`). |
| `scaffold_mda_module` | Plans and scaffolds a complete Model-Driven App module: tables, columns, views, forms, app SiteMap, security role, and targeted publish. |
| `security_troubleshoot` | Combines `effective_privileges` (merged direct + team roles) with `record_access`, Business Unit ownership, and Field Security Profiles. |
| `solution_rea` | **Managed-to-Unmanaged Solution REA:** Runs 0-write preflight (with optional args discovered interactively if omitted), inspects layer deltas, checkpoints `.solution-rea/<solution>/`, scaffolds real DevKit source projects (`<solution>/`), replays components in topological order onto `target_env`, and runs the mandatory `SolutionPackager` Extract & Diff verification gate. |

---

## 📚 MCP Resources & On-Demand Instruction Guides

### 4 XML Schema MCP Resources (read via MCP `resources/read`)

| Resource Name | URI | MIME Type | Purpose |
|---|---|---|---|
| `fetchxml_schema` | `schema://fetchxml` | `application/xml` | FetchXML XSD reference for `query_data(mode="fetchxml")` and view queries. |
| `formxml_schema` | `schema://formxml` | `application/xml` | FormXML XSD reference for `manage_ui(resource="form")`. |
| `layoutxml_schema` | `schema://layoutxml` | `application/xml` | View LayoutXML XSD reference for `manage_ui(resource="view")`. |
| `dialogxml_schema` | `schema://dialogxml` | `application/xml` | Native dialog (`type = 8`) structural XSD reference for `manage_ui(resource="dialog")`. |

### 15 Embedded `docs://` Instruction Guides (read via `read_instruction`)

The 15 `docs://` guides are **intentionally excluded** from `resources/list` so agents pull only the exact H2 sections needed instead of bloating context windows:

`data_operations_guide` · `instructions_for_sql` · `instructions_for_manage_ribbon` · `instructions_for_manage_command` · `instructions_for_manage_report` · `instructions_for_manage_document_template` · `instructions_for_manage_webresource` · `instructions_for_manage_admin` · `instructions_for_manage_app` · `instructions_for_dialogxml` · `instructions_for_formxml` · `instructions_for_views` · `schema_tools_guide` · `server_logic_guide` · `solution_rea_guide`

```json
{
  "name": "docs://schema_tools_guide",
  "section": "column, column_autonumber"
}
```

- Both `name` and `section` are required; reserved keys (`all`, `null`, `default`, `toc`) are rejected.
- Max **4** deduplicated sections per call; multi-section payloads are capped at **16 KiB** (`16,384` bytes); single sections **> 32 KiB** offload to `.devkit/default/instructions/` with an inline preview.

---

## 🔒 Safety, Governance & Recovery

- **Startup-only Dry-Run:** Configured only at server startup (`DRY_RUN=true` per `.env` group or `--dry-run` in args-only mode). AI tools cannot disable dry-run at runtime; read actions remain active and supported mutations return `[DryRun]` previews.
- **Interactive MCP Elicitation & 2FA:** Destructive, high-impact, and one-way actions request explicit human approval via MCP `Elicitation.Form` (with typed two-factor confirmation for irreversible deletions/purges such as table deletion, BPF deletion, audit purges, and Recycle Bin empty).
- **Elicitation Bypass Policies (`BYPASS_UNSUPPORTED_ELICITATION` & `BYPASS_ELICITATION`):** Both default to off and are startup-only (never exposed to AI tools). Set `DEVKIT_BYPASS_UNSUPPORTED_ELICITATION=true` / `DEVKIT_<id>_BYPASS_UNSUPPORTED_ELICITATION=true` (`--bypass-unsupported-elicitation` in args-only mode) to bypass Elicitation **only** when the client does not advertise `Elicitation.Form` (supported clients still prompt). Set `DEVKIT_BYPASS_ELICITATION=true` / `DEVKIT_<id>_BYPASS_ELICITATION=true` (`--bypass-elicitation` in args-only mode) to bypass interactive Elicitation prompts for **all** clients (supported or unsupported).
- **Automatic Envelope v2 Backups & Undo:** Supported destructive/mutating operations write JSON backups under `.devkit/{envId}/...` before changing Dataverse, enabling one-step rollback via `action: "undo"` and `payload.backup_path`.
- **Server-Side Impersonation (`AS_USER` / `--as-user`):** Validates System Administrator privileges and resolves target `systemuserid` server-side before setting `CallerId`.
- **Protocol Hygiene:** All operational logs go to `stderr`; `stdout` is strictly reserved for MCP JSON-RPC frames. Secrets are redacted in error logs.

---

## 💡 Copy-Paste Prompts to Try

1. **Ribbon audit:** *"Inspect the Account classic ribbon, list every form, main grid, and subgrid button, and tell me which buttons are custom vs out-of-box."*
2. **Safe ribbon edit:** *"Add a classic ribbon button named 'Validate Customer' on the Account form calling my JS web resource. Inspect the JS file first, create a backup, publish, and wait for the publish system job before reading back."*
3. **Plugin debugging:** *"Show me all plugin steps registered on Account Update including images, correlate them with the latest failed plugin trace logs, and explain the exact root cause."*
4. **Schema & column visualizations:** *"Create a new custom table in solution ContosoCore with a Whole Number score column rendered as a StarRating visualization, a Choice column with colors, and a 1:N relationship to Account."*
5. **Form customization:** *"Update the Account Main Form: add a new tab, place fields into two sections, add a subgrid, wire onload/onchange JS handlers, and publish."*
6. **Pre-release audit & cross-env diff:** *"Run a pre-release health check on solution ContosoCore in `dev` and diff it against `uat`, grouping findings into Release Blockers vs Warnings."*
7. **Security troubleshooting:** *"Parse this record URL, check effective merged privileges for `alice@contoso.com`, inspect direct shares on the record, and explain why she cannot edit it."*
8. **Bulk upsert:** *"Upsert these 500 contact rows from `./imports/contacts.csv` using `emailaddress1` as the alternate key."*
9. **Word / Excel document template:** *"Inspect the Account Word template seed, map customer fields and a 1:N repeating table for Contacts, validate, and upload it as an organization template."*
10. **Managed → Unmanaged Solution REA:** *"Run `solution_rea` to analyze converting Managed Solution `LegacyApp` from `uat` into a clean Unmanaged Solution on `dev2`, starting with the 0-write preflight gate."*

---

## 🔧 CLI Options Reference

| Option | Purpose |
|---|---|
| `[name]` | Optional MCP server display name reported to clients (default `DynamicsCrm.DevKit`). |
| `--env <id\|alias\|default>` | Select startup group from project `.env` (`.env` mode only). |
| `--dry-run` | Block mutations in args-only mode. |
| `--bypass-elicitation` | Args-only operator policy bypassing MCP Elicitation prompts for **all** clients (supported or unsupported; default off). |
| `--bypass-unsupported-elicitation` | Args-only operator fallback bypassing MCP Elicitation **only** when the client does not advertise `Elicitation.Form` (still prompts supported clients; default off). |
| `--as-user <guid\|email>` | Args-only server-side impersonation (requires System Administrator). |
| `--plain` | Plain output; when starting MCP, selects args-only mode (use `DEVKIT_NO_COLOR` in `.env` mode). |
| `--tools` | List all 14 enabled MCP tools offline. |
| `--prompts` | List all 9 built-in MCP prompt playbooks offline. |
| `--export-skills <dir>` | Export built-in MCP prompt playbooks as `SKILL.md` files into the target directory offline. |
| `--setup-guide` | Print full multi-env & client setup guide offline. |
| `--help` | Show MCP command syntax and connection options offline. |

### One-Command Workspace Bootstrap (`devkit ai init`)

```powershell
devkit ai init
devkit ai init --clients antigravity,codex --env dev --dry-run
devkit ai init --update
```

Key options: `--dir <path>`, `--clients <all|antigravity,codex,claude,zcode,copilot>`, `--solution <unique_name>`, `--prefix <prefix>`, `--env <alias>`, `--skills <auto|all|minimal>`, `--include-mcp-prompts [bool]`, `--include-pcf [bool]`, `--include-sync [bool]`, `--include-commit`, `--update`, `--force`, `--dry-run`, `--plain`.

---

## 🛟 Troubleshooting

| Symptom | Fix |
|---|---|
| `devkit` not found by MCP client | Install/update with `dotnet tool install -g DynamicsCrm.DevKit.Cli` and ensure `~/.dotnet/tools` (Windows: `%USERPROFILE%\.dotnet\tools`) is on `PATH`. |
| `No project .env file was found` | Launch the MCP client from your project directory (or set `"cwd"` in the MCP client config), or pass complete args-only connection flags. |
| `--env cannot be combined with configuration arguments` | In `.env` mode, pass only `[name]` and optional `--env`; move `DRY_RUN`, `BYPASS_ELICITATION`, `BYPASS_UNSUPPORTED_ELICITATION`, `AS_USER`, and `DEVKIT_NO_COLOR` into `.env`. |
| `PAC CLI profile ... not found` or missing URL | Run `pac auth list`, confirm the exact profile name and active Dataverse URL, and set `DEVKIT_PAC_PROFILE`. |
| Protocol / JSON parse errors in client | Ensure the client launches `devkit mcp` directly over stdio (not via a login shell wrapper that prints banners to `stdout`). |
| Long publish or solution import times out | Increase your MCP client tool timeout to `600` seconds (`600000` ms). |

---

## 🔗 Related Links

- [Repository Home (README.md)](README.md)
- [CLI & MCP Command Reference (Wiki)](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-mcp)
- [MCP Tool Catalog (Wiki)](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/MCP-Tools)
- [Connection & Authentication Guide (Wiki)](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Connection)
- [NuGet: DynamicsCrm.DevKit.Cli](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)
- [Issues & Feature Requests](https://github.com/phuocle/Dynamics-Crm-DevKit/issues)
