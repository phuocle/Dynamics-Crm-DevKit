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
- Connection support through `--conn`, explicit auth options, project `.env`, PAC profiles, and client secrets.
- MCP server built into the CLI, exposing 14 tools for Dataverse data, metadata, customization, and administration.
- Single-file web resource deployment using `--file` and `--webresource`, including TypeScript release output deployment when project build scripts are present.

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
| `server` | Active | Deploy server assemblies, plugin packages, workflows, custom APIs, custom actions, and data providers; create data source entities (`--type datasources`). |
| `webresource` | Active | Deploy web resources (default `--type upload`) or download them from a solution (`--type download`). |
| `modelbuilder` | Active | Generate early-bound classes using PAC ModelBuilder. |
| `solution` | Active | Extract and pack Dataverse solutions using Power Platform CLI. |
| `report` | Active | Report operations selected by `--type`: `dataset` (manage FetchXML datasets in a .rdl), `upload`, `download`. |
| `new-project` | Active | Create a DevKit project in an existing solution. [Command reference](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-new-project) |
| `new-item` | Active | Create a DevKit item in an existing project. [Command reference](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-new-item) |
| `downloadreport` | Compatibility | Redirects to `report --type download`. |
| `uploadreport` | Compatibility | Redirects to `report --type upload`. |
| `downloadwebresource` | Compatibility | Redirects to `webresource --type download`. |
| `datasource` | Compatibility | Redirects to `server --type datasources`. |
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
| `--conn` | `DEVKIT_CONNECTION` | Dataverse connection string. |
| `--auth` | `DEVKIT_AUTH_TYPE` | `Interactive`, `DeviceCode`, `ClientSecret`, `FromPac`, `OAuth`, or `AD`. |
| `--url` | `DEVKIT_URL` | Dataverse environment URL. |
| `--clientid` | `DEVKIT_CLIENT_ID` | Azure AD application client ID. |
| `--clientsecret` | `DEVKIT_CLIENT_SECRET` | Azure AD client secret. |
| `--pacprofile` | `DEVKIT_PAC_PROFILE` | PAC CLI profile name for `FromPac` authentication. |
| `--username` | `DEVKIT_USERNAME` | Username for legacy auth flows. |
| `--password` | `DEVKIT_PASSWORD` | Password for legacy auth flows. |
| `--domain` | `DEVKIT_DOMAIN` | On-premises AD domain. |

For normal CLI commands, DevKit searches upward from the resolved `--json` directory or, when no JSON file is resolved, from the working directory. VSIX-created projects also create `.env.example` beside `.env`. Commit `.env.example` and keep `.env` local because it can contain secrets. When DevKit creates `.env`, it adds the absolute `.env` path to the nearest `.gitignore` if one exists.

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

The `mcp` command turns `devkit` into a stdio MCP server for AI agents that need to inspect, operate, and safely customize Dataverse environments. The server writes operational logs to `stderr` and reserves `stdout` for the MCP protocol, which is the expected behavior for stdio MCP clients.

```powershell
devkit mcp --auth FromPac --pacprofile DEV
devkit mcp "DynamicsCrm.DevKit" --auth FromPac --pacprofile DEV
```

Dry-run is set at server startup. Use `--dry-run` in args-only mode or set `DRY_RUN=true` for the selected project `.env` group. Read actions remain available. Some write actions return a preview. Each group uses its own value, falling back to `DEVKIT_DRY_RUN` and then to `false`.

Destructive and one-way actions can request approval through MCP Elicitation forms. See the [MCP confirmation policy](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-mcp#dry-run-and-confirmation) for client requirements.

`FromPac` is supported by the MCP command through `FromPacConnectionBuilder`. It uses the active PAC CLI auth profile when no profile is specified and does not require `--url`; the environment URL is resolved from `%LOCALAPPDATA%\Microsoft\PowerAppsCLI\authprofiles_v2.json`.

### 🧠 AI Agent Bootstrap

When an AI agent reads this repository and needs to configure MCP, use this sequence:

1. Install or update the CLI with `dotnet tool install --global DynamicsCrm.DevKit.Cli` or `dotnet tool update --global DynamicsCrm.DevKit.Cli`.
2. Choose an auth mode. `FromPac` is the simplest local developer setup when a PAC CLI profile already exists and has an active Dataverse environment; `ClientSecret` is the best unattended setup for a service principal.
3. Configure the connection in the project `.env`. Add the MCP client entry with `command: "devkit"` and `args: ["mcp", "DynamicsCrm.DevKit"]` and launch it from the project directory.
4. Start the client. Call `get_context` with `{"action":"connections"}` to list configured groups, then with `{"action":"whoami"}` to verify the startup organization. Pass its ID or alias as `env` to check another group.
5. Read MCP resources such as `schema://fetchxml`, `schema://formxml`, `docs://data_operations_guide`, `docs://schema_tools_guide`, `docs://instructions_for_formxml`, `docs://instructions_for_views`, and `docs://instructions_for_manage_app` before editing Dataverse metadata.

Quick checks that do not connect to Dataverse:

```powershell
devkit mcp --setup-guide
devkit mcp --tools
devkit mcp --prompts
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
| `FromPac` | `DEVKIT_AUTH_TYPE=FromPac`, optional `DEVKIT_PAC_PROFILE=DEV` | Local AI-assisted development using an existing PAC CLI profile with an active Dataverse environment. |
| `Interactive` | `DEVKIT_AUTH_TYPE=Interactive`, `DEVKIT_URL=https://org.crm.dynamics.com` | One-off local sessions where a browser login is acceptable. |
| `DeviceCode` | `DEVKIT_AUTH_TYPE=DeviceCode`, `DEVKIT_URL=https://org.crm.dynamics.com` | Headless local sessions where the user can complete device-code login. |
| `ClientSecret` | `DEVKIT_AUTH_TYPE=ClientSecret`, `DEVKIT_URL`, `DEVKIT_CLIENT_ID`, `DEVKIT_CLIENT_SECRET` | CI, shared AI agents, service accounts, and unattended hosts. |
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

### 📚 MCP Resources

Call `read_instruction` with no arguments to list the 12 guides and four XML schema resources. Pass the URI as `name` to read one. For large guides, use `section` with comma-separated keywords, `toc`, or `all`.

| Resource URI | Purpose |
|---|---|
| `schema://fetchxml` | FetchXML schema reference for `query_data(mode='fetchxml')` and view FetchXML. |
| `schema://formxml` | FormXML schema reference for `manage_ui(resource='form')`. |
| `schema://layoutxml` | LayoutXML schema reference for `manage_ui(resource='view')`. |
| `schema://sitemapxml` | Sitemap XML reference for model-driven app navigation work. |
| `docs://data_operations_guide` | Record payloads, lookup syntax, polymorphic lookups, and FetchXML data patterns. |
| `docs://schema_tools_guide` | Table, column, relationship, solution prefix, and publish guidance. |
| `docs://server_logic_guide` | Automation inspection, Custom APIs, Power Fx functions, and activation. |
| `docs://instructions_for_formxml` | Form operations, including PCF binding for entity form fields and subgrids. |
| `docs://instructions_for_views` | View FetchXML/LayoutXML synchronization rules and update workflow. |
| `docs://instructions_for_manage_app` | Model-driven app and navigation operation workflow. |

### ⚙️ MCP Options

| Option | Purpose |
|---|---|
| `[name]` | Optional display name reported to MCP clients, for example `DynamicsCrm.DevKit`. |
| `--env <id\|alias\|default>` | Select the startup group in project `.env`. |
| `--dry-run` | Enable mutation protection in args-only mode. |
| `--bypass-elicitation` | Args-only operator policy for clients without Elicitation form support. Defaults to off. |
| `--as-user` | Args-only impersonation by systemuserid or email. Requires System Administrator. |
| `--tools` | Lists available MCP tools without connecting to Dataverse. |
| `--prompts` | Lists built-in MCP prompt playbooks without connecting. |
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

- [Repository README](../../README.md)
- [NuGet package](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)
- [Visual Studio extension](../DynamicsCrm.DevKit.Vsix/README.md)
- [Companion tool](../DynamicsCrm.DevKit.Tool/README.md)
- [Issues](https://github.com/phuocle/Dynamics-Crm-DevKit/issues)
