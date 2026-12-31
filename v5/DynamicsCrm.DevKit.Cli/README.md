```text
  ____                              _           ____                  ____             _  ___ _     ____ _ _
 |  _ \ _   _ _ __   __ _ _ __ ___ (_) ___ ___ / ___|_ __ _ __ ___   |  _ \  _____   _| |/ (_) |_  / ___| (_)
 | | | | | | | '_ \ / _` | '_ ` _ \| |/ __/ __| |   | '__| '_ ` _ \  | | | |/ _ \ \ / / ' /| | __|| |   | | |
 | |_| | |_| | | | | (_| | | | | | | | (__\__ \ |___| |  | | | | | |_| |_| |  __/\ V /| . \| | |_ | |___| | |
 |____/ \__, |_| |_|\__,_|_| |_| |_|_|\___|___/\____|_|  |_| |_| |_(_)____/ \___| \_/ |_|\_\_|\__(_)____|_|_|
        |___/            https://github.com/phuocle/Dynamics-Crm-DevKit 4.44.44.44 Build: xxxx.yy.zz HH.mm.ss
```
# ⚙️ DynamicsCrm.DevKit CLI

DynamicsCrm.DevKit CLI is the `devkit` .NET global tool for Dataverse deployment automation, code generation, solution packaging, web resource operations, report operations, and MCP hosting for AI-assisted Dataverse work.

[![NuGet](https://img.shields.io/nuget/v/DynamicsCrm.DevKit.Cli?label=NuGet)](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)
[![NuGet Downloads](https://img.shields.io/nuget/dt/DynamicsCrm.DevKit.Cli)](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)

## ✨ Highlights

- One command-line surface for project and item scaffolding, server deployments, web resources, reports, generated code, modelbuilder output, and solution packaging.
- Modern Spectre.Console CLI with `devkit <command> --option value` syntax and compatibility with legacy `/option:value` arguments.
- Connection support through `--conn` (raw SDK passthrough), explicit `--auth` options (including `Certificate`, `DefaultAzure`, `ManagedIdentity`, `WorkloadIdentity`, `AccessToken`, `FromPac`, `Interactive`, `DeviceCode`, `ClientSecret`, `OAuth`, `AD`), Sovereign Cloud auto-detection, cross-platform token caching, and project `.env`.
- MCP server built into the CLI, exposing 14 consolidated tools, 4 XML schema resources, 15 embedded `docs://` instruction guides, and 9 built-in prompt playbooks for Dataverse data, metadata, customization, Solution REA, and administration.
- One-command multi-client AI workspace setup via `devkit ai init` (generates/merges local MCP configs for Antigravity, Codex, Claude Code, ZCode, and GitHub Copilot, managed `AGENTS.md` + client pointers, and parameterized `devkit-*` skills).
- Single-file web resource deployment using `--file` with `--webresource` or `--webresourceid` (`-wid`), including TypeScript `--build debug | release` output deployment when project build scripts are present.

## 📦 Install

```powershell
dotnet tool install --global DynamicsCrm.DevKit.Cli
```

Update an existing installation:

```powershell
dotnet tool update --global DynamicsCrm.DevKit.Cli
```

## 🧭 Commands

| Command | Status | Purpose |
|---|---|---|
| `generator` | Active | Generate JavaScript, TypeScript, and C# code from Dataverse metadata. |
| `server` | Active | Deploy server assemblies, plugin packages, workflows, custom APIs, custom actions, and data providers (supports `Unregister = true` in `[CrmPluginRegistration(...)]` to unregister/rename on deploy); create data source entities (`--type datasources`); unregister components (`--type unregister`); manage plugin managed identities (`--type managedidentity`). |
| `webresource` | Active | Deploy web resources (default `--type upload`) or download them from a solution (`--type download`). |
| `modelbuilder` | Active | Generate early-bound classes using PAC ModelBuilder. |
| `solution` | Active | Extract and pack Dataverse solutions using Power Platform CLI. |
| `pcf` | Active | Build, package, deploy, or safely remove PCF custom controls (`build` \| `package` \| `deploy` \| `remove`; supports `--dry-run`). [Command reference](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-pcf) |
| `report` | Active | Report operations selected by `--type`: `dataset` (manage FetchXML datasets in a .rdl), `upload` (use `--create` to create a new unmanaged SSRS report), `download`. |
| `new-project` | Active | Create a DevKit project in an existing solution. [Command reference](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-new-project) |
| `new-item` | Active | Create a DevKit item in an existing project. [Command reference](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-new-item) |
| `downloadreport` | Compatibility | Redirects to `report --type download`. |
| `uploadreport` | Compatibility | Redirects to `report --type upload`. |
| `downloadwebresource` | Compatibility | Redirects to `webresource --type download`. |
| `datasource` | Compatibility | Redirects to `server --type datasources`. |
| `auth` | Active | Authentication utilities (`devkit auth cert` to generate self-signed `.cer`/`.pfx` certificates for `Certificate` auth). [Command reference](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-auth) |
| `tool` | Active | Utility tools (`doc`, `doc-code`, `nuglify`, `coverage-to-xml`, `solution-layer`). [Command reference](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Tools) |
| `ai` | Active | Bootstrap an AI-ready Dataverse workspace (`devkit ai init`): local MCP configs for Antigravity, Codex, Claude Code, ZCode, and GitHub Copilot, managed `AGENTS.md` + thin client pointers, and parameterized `devkit-*` skills. |
| `mcp` | Active | Start the MCP server for Dataverse-aware AI agents. |
| `plugin` | Compatibility | Redirects to server deployment behavior for plugin profiles. |
| `workflow` | Compatibility | Redirects to server deployment behavior for workflow profiles. |
| `dataprovider` | Compatibility | Redirects to server deployment behavior for data provider profiles. |
| `proxytype` | Compatibility | Redirects to `modelbuilder`. |
| `legacy-solution` | Compatibility | Redirects to `solution`. |

## 🔐 Authentication

Normal commands use explicit CLI connection options and fill missing values from the project `.env`. MCP selects its connection source as a mode. See [MCP Authentication](#-mcp-authentication).

| Option | Project `.env` key | Purpose |
|---|---|---|
| `--env` | `DEVKIT_<id>_*` / `DEVKIT_<id>_ALIAS` | Select a numbered group ID, alias, or `default` from project `.env` (works on both normal CLI commands and `devkit mcp`). |
| `--conn` | `DEVKIT_CONNECTION` | Raw Dataverse SDK connection string (passed through to `ServiceClient`, with DevKit secret decryption and log masking). |
| `--auth` | `DEVKIT_AUTH_TYPE` | `FromPac`, `Interactive`, `DeviceCode`, `ClientSecret`, `Certificate` (alias `ClientCertificate`), `DefaultAzure`, `ManagedIdentity`, `WorkloadIdentity`, `AccessToken`, `OAuth`, or `AD`. |
| `--url` | `DEVKIT_URL` | Dataverse environment URL (Sovereign Clouds `.crm.microsoftdynamics.us`, `.crm.appsplatform.us`, `.crm.dynamics.cn` are auto-detected). |
| `--clientid` | `DEVKIT_CLIENT_ID` | Microsoft Entra ID application (client) ID (or User-Assigned Managed Identity client ID). |
| `--clientsecret` | `DEVKIT_CLIENT_SECRET` | Microsoft Entra ID client secret. |
| `--accesstoken` | `DEVKIT_ACCESS_TOKEN` | Pre-acquired Dataverse OAuth2 bearer access token (for `--auth AccessToken`). |
| `--tenantid` | `DEVKIT_TENANT_ID` | Optional Microsoft Entra ID tenant ID (useful for single-tenant apps, B2B guests, and `DefaultAzure`/`WorkloadIdentity`). |
| `--certthumbprint` | `DEVKIT_CERT_THUMBPRINT` | X.509 certificate thumbprint in the OS certificate store (for `--auth Certificate`). |
| `--certpath` | `DEVKIT_CERT_PATH` | Path to a `.pfx`/`.p12` or `.pem` certificate file (cross-platform, for `--auth Certificate`). |
| `--certpassword` | `DEVKIT_CERT_PASSWORD` | Optional password for `.pfx`/`.p12` certificate file (supports DevKit encryption; redacted in logs). |
| `--certstore` | `DEVKIT_CERT_STORE` | Optional OS certificate store name when using `--certthumbprint` (default: `My`). |
| `--pacprofile` | `DEVKIT_PAC_PROFILE` | PAC CLI profile name or 1-based index for `FromPac` authentication. |
| `--username` | `DEVKIT_USERNAME` | Username for legacy `OAuth` / `AD` auth flows. |
| `--password` | `DEVKIT_PASSWORD` | Password for legacy `OAuth` / `AD` auth flows. |
| `--domain` | `DEVKIT_DOMAIN` | On-premises AD domain. |

For normal CLI commands, DevKit searches upward from the resolved `--json` directory (falling back to the current working directory if the `--json` directory tree has no `.env`) or, when no JSON file is resolved, from the working directory. Pass `--env <id|alias|default>` to select a specific `.env` group. VSIX-created projects also create `.env.example` beside `.env`. Commit `.env.example` and keep `.env` local because it can contain secrets. When DevKit creates `.env`, it adds the absolute `.env` path to the nearest `.gitignore` if one exists.

`Interactive` and `DeviceCode` persist MSAL tokens using cross-platform `MsalCacheHelper` (Windows DPAPI, macOS Keychain, Linux LibSecret/keyring with safe fallback for headless containers). To generate a self-signed certificate for `--auth Certificate`, run:

```powershell
devkit auth cert --name DevKit-SPN --out .\certs --password "StrongPassword!"
```

## 🚀 Usage

```powershell
devkit server --conn "AuthType=OAuth;..." --json "DynamicsCrm.DevKit.Cli.json" --profile DEBUG
devkit webresource --conn "AuthType=OAuth;..." --file ".\js\account.js" --webresource "new_/js/account.js"
devkit generator --auth FromPac --pacprofile DEV --json "DynamicsCrm.DevKit.Cli.json" --profile Account
devkit modelbuilder --auth FromPac --pacprofile DEV --json "DynamicsCrm.DevKit.Cli.json" --profile ALL
devkit solution --auth FromPac --pacprofile DEV --json "DynamicsCrm.DevKit.Cli.json" --profile Extract-Both
```

### Project and item scaffolding

```powershell
devkit new-project list
devkit new-item list
devkit new-project --help
devkit new-item --help
```

Listing templates and viewing help work offline. Both creation commands connect to Dataverse through CLI connection options or the project `.env`. Scaffolding works without `--json` or `--profile`. Use `--plain` and supply all required options for scripts or CI.

### Dataverse server tests

Run from the directory containing `Contoso.slnx`, a DevKit Server project, its production Shared project, and ProxyTypes. This example assumes `Contoso.Server.OnUpdate` is a discoverable Server class and the project `.env` already has a connection.

```powershell
devkit new-project --type DataverseTest --name Contoso.DataverseTests --solution Contoso.slnx --plain
devkit new-item --type DataverseTest --project Contoso.DataverseTests --test-target Contoso.Server.OnUpdate --plain
dotnet test .\Contoso.DataverseTests\Contoso.DataverseTests.csproj
```

The project references Server and ProxyTypes, imports production Shared code, and includes its own `Framework/` helpers. `SharedTest` belongs to the FakeXrmEasy `Test` workflow. The generated MSTest tests run in memory on Windows x64 with .NET Framework 4.6.2 and DataverseFakes.Community.

- The project prompt suggests `<SolutionName>.DataverseTests`. Use `--server-project` to select a specific Server by absolute path or by path relative to the solution. Project `--out` selects the parent directory and defaults to the solution directory. [Dataverse Test Project](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Dataverse-Test-Project-Template)
- Use a full class name for `--test-target`. The test name defaults from the target. Use `--name` to customize it, `--out` to choose a source folder within the test project, or `--template` / `--t4` to select a custom T4 source. Replace the generated `_01` inconclusive assertion with a test of your application behavior. [C# Dataverse Test Class](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Dataverse-Test-Item-Template)

## 🤖 MCP Server

> **Full MCP Guide (Human & AI-Agent Discovery):** See [README.MCP.md](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/master/README.MCP.md) for the complete automated setup protocol, multi-environment `.env` patterns, per-client snippets (Claude Code, Codex, VS Code Copilot, Antigravity, ZCode), and full 14-tool / 9-prompt catalog.

The `mcp` command turns `devkit` into a stdio MCP server for AI agents that need to inspect, operate, and safely customize Dataverse environments. The server writes operational logs to `stderr` and reserves `stdout` for the MCP protocol, which is the expected behavior for stdio MCP clients.

```powershell
devkit mcp --auth FromPac --pacprofile DEV
devkit mcp "DynamicsCrm.DevKit" --auth FromPac --pacprofile DEV
```

Dry-run is set at server startup. Use `--dry-run` in args-only mode or set `DEVKIT_DRY_RUN=true` / `DEVKIT_<id>_DRY_RUN=true` for the selected project `.env` group. Read actions remain available. Some write actions return a preview. Each group uses its own value, falling back to `DEVKIT_DRY_RUN` and then to `false`.

Destructive and one-way actions can request approval through MCP Elicitation forms. See the [MCP confirmation policy](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-mcp#dry-run-and-confirmation) for client requirements.

`FromPac` is supported by the MCP command through `FromPacConnectionBuilder`. It uses the active PAC CLI auth profile when no profile is specified and does not require `--url`; the environment URL is resolved cross-platform from `%LOCALAPPDATA%\Microsoft\PowerAppsCLI\authprofiles_v2.json` on Windows or `$XDG_DATA_HOME/Microsoft/PowerAppsCLI/authprofiles_v2.json` (`$HOME/.local/share/Microsoft/PowerAppsCLI/authprofiles_v2.json`) on Linux/macOS. For PAC SPN profiles backed by a certificate, Managed Identity, or Federated/OIDC credential, use DevKit native `--auth Certificate`, `--auth ManagedIdentity`, or `--auth WorkloadIdentity` directly.

### 🧠 AI Agent Bootstrap

When an AI agent reads this repository and needs to configure MCP, use this sequence:

1. Install or update the CLI with `dotnet tool install --global DynamicsCrm.DevKit.Cli` or `dotnet tool update --global DynamicsCrm.DevKit.Cli`.
2. Choose an auth mode. `FromPac` is the simplest local developer setup when a PAC CLI profile already exists and has an active Dataverse environment; `ClientSecret` is the best unattended setup for a service principal.
3. Configure the connection in the project `.env`. Add the MCP client entry with `command: "devkit"` and `args: ["mcp", "DynamicsCrm.DevKit"]` and launch it from the project directory.
4. Start the client. Call `get_context` with `{"action":"connections"}` to list configured groups, then with `{"action":"whoami"}` to verify the startup organization. Pass its ID or alias as `env` to check another group.
5. Read the `schema://` XML schemas with MCP `resources/read`, and read `docs://` instruction sections with `read_instruction` (`name` and `section` are both listed in each tool's description) before editing Dataverse metadata.

### AI workspace setup (`devkit ai init`)

Bootstrap local MCP configs (Antigravity, Codex, Claude Code, ZCode, GitHub Copilot), a managed `AGENTS.md` + thin client pointers, and parameterized `devkit-*` skills in one command (safe JSON/TOML merging; never reads or modifies `.env`):

```powershell
devkit ai init --dry-run
devkit ai init
devkit ai init --clients antigravity,codex --env dev
devkit ai init --update
```

Quick checks that do not connect to Dataverse:

```powershell
devkit mcp --setup-guide
devkit mcp --tools
devkit mcp --prompts
devkit mcp --export-skills ".agents/plugins/devkit/skills"
```

### 🔌 MCP Client Config

Most MCP clients use one of these JSON shapes. Launch the server from the project directory and keep connection secrets in the Git-ignored project `.env`. For example, `FromPac` uses `DEVKIT_AUTH_TYPE=FromPac` and `DEVKIT_PAC_PROFILE=DEV` in `.env` and resolves the URL from the PAC CLI profile.

`mcpServers` style:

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

`servers` style:

```json
{
  "servers": {
    "dynamicscrm-devkit": {
      "type": "stdio",
      "command": "devkit",
      "args": ["mcp", "DynamicsCrm.DevKit"]
    }
  }
}
```

Service-principal settings in project `.env`:

```dotenv
DEVKIT_AUTH_TYPE=ClientSecret
DEVKIT_URL=https://org.crm.dynamics.com
DEVKIT_CLIENT_ID=00000000-0000-0000-0000-000000000000
DEVKIT_CLIENT_SECRET=client-secret
```

### 🔐 MCP Authentication

An instance name with optional `--env <id|alias|default>` selects the startup group in the nearest project `.env`, found by searching upward from the launch directory. Other groups connect on first use. Any other explicit configuration flag selects args-only mode for one organization and requires complete connection arguments. Use one of `--auth` and `--conn` in this mode.

| Mode | Required values | Best for |
|---|---|---|
| `FromPac` | `DEVKIT_AUTH_TYPE=FromPac`, optional `DEVKIT_PAC_PROFILE=DEV` | Local AI-assisted development using an existing PAC CLI user or ClientSecret profile with an active Dataverse environment. |
| `Certificate` | `DEVKIT_AUTH_TYPE=Certificate`, `DEVKIT_URL`, `DEVKIT_CLIENT_ID`, and `DEVKIT_CERT_THUMBPRINT` or `DEVKIT_CERT_PATH` (optional `DEVKIT_TENANT_ID`, `DEVKIT_CERT_PASSWORD`, `DEVKIT_CERT_STORE`) | Enterprise unattended automation and MCP servers where client secrets are prohibited (alias: `ClientCertificate`). |
| `DefaultAzure` | `DEVKIT_AUTH_TYPE=DefaultAzure`, `DEVKIT_URL`, optional `DEVKIT_TENANT_ID`, `DEVKIT_CLIENT_ID` | Seamless credential discovery across local `az login` / Visual Studio and Azure-hosted environments. |
| `ManagedIdentity` | `DEVKIT_AUTH_TYPE=ManagedIdentity`, `DEVKIT_URL`, optional `DEVKIT_CLIENT_ID` | Azure VM, Dev Box, container, and self-hosted build agents with System- or User-Assigned Managed Identity (CLI/MCP only). |
| `WorkloadIdentity` | `DEVKIT_AUTH_TYPE=WorkloadIdentity`, `DEVKIT_URL`, optional `DEVKIT_TENANT_ID`, `DEVKIT_CLIENT_ID` | Secretless CI/CD via GitHub Actions or Azure DevOps OIDC federated credentials (CLI/MCP only). |
| `AccessToken` | `DEVKIT_AUTH_TYPE=AccessToken`, `DEVKIT_URL`, `DEVKIT_ACCESS_TOKEN` | External or custom OAuth2 token acquisition pipelines where a bearer token is already obtained (CLI/MCP only). |
| `Interactive` | `DEVKIT_AUTH_TYPE=Interactive`, `DEVKIT_URL=https://org.crm.dynamics.com`, optional `DEVKIT_TENANT_ID` | One-off local sessions where a browser login is acceptable. |
| `DeviceCode` | `DEVKIT_AUTH_TYPE=DeviceCode`, `DEVKIT_URL=https://org.crm.dynamics.com`, optional `DEVKIT_TENANT_ID` | Headless local sessions (SSH, WSL, Docker) where the user can complete device-code login. |
| `ClientSecret` | `DEVKIT_AUTH_TYPE=ClientSecret`, `DEVKIT_URL`, `DEVKIT_CLIENT_ID`, `DEVKIT_CLIENT_SECRET`, optional `DEVKIT_TENANT_ID` | CI, shared AI agents, service accounts, and unattended hosts. |
| `OAuth` / `AD` | Legacy connection fields or `--conn` | Existing legacy deployments and on-premises environments. |

For `FromPac`, run `pac auth list` first and use the profile name shown there. If the selected profile does not contain a Dataverse environment URL, select an environment with PAC CLI before starting MCP.

Equivalent command-line form:

```powershell
devkit mcp "DynamicsCrm.DevKit" --auth FromPac --pacprofile DEV
devkit mcp "DynamicsCrm.DevKit" --auth ClientSecret --url "https://org.crm.dynamics.com" --clientid "<app-id>" --clientsecret "<secret>"
devkit mcp "DynamicsCrm.DevKit" --conn "AuthType=OAuth;..."
```

### 🧰 Tool Catalog

Run `devkit mcp --tools` to list the enabled tools and their titles without opening a Dataverse connection. The [MCP tool catalog](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/MCP-Tools) documents each tool and maps older tool names to the current routes.

For bulk upserts, call `manage_data(resource="bulk", action="upsert")` with up to **5,000 rows per call**. Supply inline rows in `payload.records_json` or a local JSON or CSV path in `payload.records_file_path`.

For example, discover installed PCF controls with `inspect_metadata(resource='custom_controls')`. Use `manage_ui(resource='form', action='update')` with `manage_custom_control` operations in `payload.operations` to bind, update, or unbind a control on a field or subgrid.

### 📚 MCP Resources and Instructions

XML schemas are MCP resources. Read them with `resources/read`:

| Resource URI | Purpose |
|---|---|
| `schema://fetchxml` | FetchXML schema reference for `query_data(mode='fetchxml')` and view FetchXML. |
| `schema://formxml` | FormXML schema reference for `manage_ui(resource='form')`. |
| `schema://layoutxml` | LayoutXML schema reference for `manage_ui(resource='view')`. |
| `schema://dialogxml` | Native dialog structural schema reference for `manage_ui(resource='dialog')`. |

The 15 `docs://` instruction guides are not resources. Each tool's description ends with an index of the guide sections relevant to that tool. Read those sections with `read_instruction`, which requires both arguments:

- `name`: the guide from the tool's description, for example `docs://schema_tools_guide` or `schema_tools_guide`.
- `section`: one or more exact section keys from the same index, separated by space, comma, or semicolon, for example `column` or `table, column` (max 4 sections per call; multi-section responses are capped at 16 KiB, and single sections over 32 KiB offload to a workspace file).

```json
{"name":"docs://schema_tools_guide","section":"column_autonumber"}
```

There is no full-guide, catalog, or table-of-contents mode. An unknown, invalid, or reserved key (`all`, `null`, `default`, `toc`) returns an error with no content.

### ⚙️ MCP Options

| Option | Purpose |
|---|---|
| `[name]` | Optional display name reported to MCP clients, for example `DynamicsCrm.DevKit`. |
| `--env <id\|alias\|default>` | Select the startup group in project `.env`. |
| `--dry-run` | Enable mutation protection in args-only mode. |
| `--bypass-elicitation` | Args-only operator policy bypassing MCP Elicitation prompts for ALL clients (supported or unsupported). In `.env` mode use `DEVKIT_BYPASS_ELICITATION` / `DEVKIT_<id>_BYPASS_ELICITATION`. Defaults to off. |
| `--bypass-unsupported-elicitation` | Args-only operator policy bypassing MCP Elicitation ONLY when the client does not support `Elicitation.Form` (still prompts when supported). In `.env` mode use `DEVKIT_BYPASS_UNSUPPORTED_ELICITATION` / `DEVKIT_<id>_BYPASS_UNSUPPORTED_ELICITATION`. Defaults to off. |
| `--as-user` | Args-only impersonation by systemuserid or email. In `.env` mode use `DEVKIT_AS_USER` / `DEVKIT_<id>_AS_USER`. Requires System Administrator. |
| `--plain` | Plain output without ANSI formatting; when starting MCP, selects args-only mode (use `DEVKIT_NO_COLOR` in `.env` mode). |
| `--tools` | Lists available MCP tools without connecting to Dataverse. |
| `--prompts` | Lists built-in MCP prompt playbooks without connecting. |
| `--export-skills <DIR>` | Exports built-in MCP prompt playbooks as `SKILL.md` files into `<DIR>` without connecting. |
| `--help` | Shows MCP command options and examples without connecting to Dataverse. |
| `--setup-guide` | Prints the runtime setup guide without connecting to Dataverse. |

### 🛟 MCP Troubleshooting

| Symptom | Fix |
|---|---|
| `devkit` is not found by the MCP client | Install/update the global tool and make sure the .NET global tools folder is on `PATH`. |
| `--auth or --conn is required for MCP server` | For project `.env` mode, use only the instance name and optional `--env`, and configure the selected group. For args-only mode, supply complete `--auth` arguments or `--conn`. |
| `--url is required for modern authentication` | Add `DEVKIT_URL`, except when using `FromPac`. |
| `PAC CLI profile ... not found` | Run `pac auth list`, confirm the profile name, and set `DEVKIT_PAC_PROFILE`. |
| The MCP client shows protocol or JSON errors | Confirm the client starts `devkit mcp` through stdio and does not wrap the command in a shell that writes extra text to `stdout`. |

## 🔗 Links

- [Repository README](https://github.com/phuocle/Dynamics-Crm-DevKit)
- [MCP Server Guide (Human & AI Discovery)](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/master/README.MCP.md)
- [GitHub Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki)
- [NuGet package](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)
- [Visual Studio extension](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit)
- [Issues](https://github.com/phuocle/Dynamics-Crm-DevKit/issues)
