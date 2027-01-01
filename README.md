# 🚀 DynamicsCrm.DevKit

DynamicsCrm.DevKit is an integrated development toolkit for Microsoft Dataverse, Dynamics 365, and Power Platform engineering. It combines a Visual Studio extension, project and item templates, one-click deployment workflows, a .NET global CLI, an MCP server for AI-assisted Dataverse operations, and Roslyn analyzers for production-grade server-side code.

[![Visual Studio Marketplace Version](https://img.shields.io/visual-studio-marketplace/v/PhuocLe.DynamicsCrmDevKit?label=VS%20Marketplace)](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit)
[![Visual Studio Marketplace Downloads](https://img.shields.io/visual-studio-marketplace/d/PhuocLe.DynamicsCrmDevKit)](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit)
[![Visual Studio Marketplace Rating](https://img.shields.io/visual-studio-marketplace/r/PhuocLe.DynamicsCrmDevKit)](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit)
[![NuGet CLI](https://img.shields.io/nuget/v/DynamicsCrm.DevKit.Cli?label=CLI)](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)
[![NuGet Analyzers](https://img.shields.io/nuget/v/DynamicsCrm.DevKit.Analyzers?label=Analyzers)](https://www.nuget.org/packages/DynamicsCrm.DevKit.Analyzers)

> **🤖 Setting up DynamicsCrm.DevKit MCP (for Humans & AI Agents)?**
> Start with **[README.MCP.md](README.MCP.md)** — the dedicated human + AI-agent discovery guide with automated setup steps, multi-environment `.env` config, copy-paste configs for Claude Code / Codex / VS Code Copilot / Antigravity / ZCode, all 14 MCP tools, 9 built-in prompt playbooks, and verification checks.

## 📌 Current Release

- Version: `4.56.78.90`
- Build: `31.12.2026 23.59.59`

## ✨ Highlights

- Visual Studio extension for Dataverse projects, with 14 project templates, 17 numbered item templates, and a separate DevKit Report item.
- One-click deployment from Visual Studio for server assemblies, plugin packages, web resources, TypeScript web resources, and reports.
- `devkit` CLI for project and item scaffolding, deployment, code generation, solution packaging, PCF lifecycle, report and web resource operations, utility tools (`doc`, `doc-code`, `nuglify`, `coverage-to-xml`, `solution-layer`), certificate generation (`auth cert`), one-command multi-client AI workspace setup (`ai init`), and MCP hosting.
- MCP server for AI-assisted Dataverse inspection, CRUD, metadata, forms, dialogs, views, ribbon, modern commands, apps, document templates, column visualizations, security, audit, plugins, workflows, Solution REA (Managed-to-Unmanaged conversion), and Web API scenarios.
- Roslyn analyzer package with 21 diagnostics, `DEVKIT1001` through `DEVKIT1021`, focused on Dataverse plugin, workflow, data provider, and integration safety.
- TypeScript and JavaScript client scaffolding for form scripts, Web API modules, dialog scripts, generated typings, and deployable web resources.
- Dataverse server test scaffolding with MSTest and DataverseFakes.Community in Visual Studio and the CLI.

## 📦 Install

| Component                             | Install                                                                                                               |
| ------------------------------------- | --------------------------------------------------------------------------------------------------------------------- |
| Visual Studio extension (2022 & 2026) | [Download from Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit) |
| Visual Studio 2019 report upload VSIX | [Download from GitHub Releases](https://github.com/phuocle/Dynamics-Crm-DevKit/releases) and install manually            |
| CLI global tool                       | `dotnet tool install -g DynamicsCrm.DevKit.Cli`                                                                     |
| Roslyn analyzers                      | `<PackageReference Include="DynamicsCrm.DevKit.Analyzers" Version="*" PrivateAssets="all" />`                       |

## 📚 Component README

| Component                             | README                                                              |
| ------------------------------------- | ------------------------------------------------------------------- |
| Visual Studio extension               | [Visual Studio extension README](v5/DynamicsCrm.DevKit.Vsix/README.md) |
| Visual Studio 2019 report upload VSIX | [DynamicsCrm.DevKit.2019 README](v5/DynamicsCrm.DevKit.Vsix.2019/README.md) |
| CLI and MCP server                    | [CLI README](v5/DynamicsCrm.DevKit.Cli/README.md)                      |
| MCP Server (Human & AI Setup Guide)   | [MCP README](README.MCP.md)                                            |
| Roslyn analyzers                      | [Analyzers README](v5/DynamicsCrm.DevKit.Analyzers/README.md)          |

## 🧩 What Is Included

| Area                           | Current capability                                                                                                                                                                                                   |
| ------------------------------ | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Visual Studio extension        | Project templates, item templates, wizards, context-menu commands, and editor commands for Dataverse development.                                                                                                    |
| Visual Studio 2019 report VSIX | Lightweight `DynamicsCrm.DevKit.2019` extension for uploading SSRS reports from Visual Studio 2019.                                                                                                                 |
| CLI                            | `generator`, `server`, `webresource`, `modelbuilder`, `solution`, `pcf`, `report`, `new-project`, `new-item`, `auth`, `tool`, `ai`, `mcp`, and compatibility commands for older task names. |
| MCP server                     | Stdio MCP host with 14 consolidated tools, 4 XML schema resources, 15 embedded instruction guides, 9 built-in prompt playbooks, multi-environment routing, and startup dry-run/elicitation policies. |
| Code generation                | JavaScript/TypeScript forms, Web APIs, and dialogs, C# late-bound classes, and `ModelBuilderLib`-backed early-bound classes.                                                                                         |
| Deployment                     | Server assemblies, plugin packages, managed identity metadata, web resources, compiled TypeScript web resources, PCF controls, reports, and solution pack/unpack automation.                                         |
| Analyzers                      | Compile-time diagnostics for filtering attributes, plugin images, stateless plugins, parallel execution, HTTP calls, tracing, file IO, data providers, and common Dataverse runtime risks.                           |

## 🖥️ Visual Studio Workflows

### 🚀 Deploy server projects

Deploy plugins, workflows, custom actions, custom APIs, and data providers from Visual Studio.

![Deploy Server](v5/images/deploy.server.gif)

> The animated GIF above shows the older deployment experience. The screenshots below show the current, up-to-date `devkit server` CLI log.

When there are no server-side changes to deploy, DevKit completes the deployment without reporting unnecessary updates.

![Deploy Server - No Changes](v5/images/deployed.server.png)

When any plugin changes are detected, the CLI log clearly shows what changed during deployment. This change-aware output is one of DevKit's practical advantages over many other Dataverse deployment tools: you can see exactly whether a plugin was unchanged or updated, instead of treating every deploy as an opaque publish step.

![Deploy Server - Plugin Changes](v5/images/deployed.server.update.png)

### 🧠 Form IntelliSense

Generate client-side form helpers and work with typed form APIs directly in the editor.

![Form IntelliSense](v5/images/form.gif)

### 🌐 Deploy web resources

Deploy JavaScript, TypeScript output, HTML, CSS, images, XML, RESX, SVG, and related Dataverse web resource files.

![WebResource Deployment](v5/images/webresource.gif)

### 📊 Deploy reports

Upload and download Dataverse SSRS report definitions from the development project.

![Report Deployment](v5/images/report.gif)

The main Visual Studio extension includes the **DevKit Report** item template, **Manage Datasets...**, **Deploy Report**, and **Deploy New Report** commands for `.rdl` files without needing legacy extensions. For teams that still design SSRS reports in Visual Studio 2019 with the Dynamics 365 Report Authoring Extension, DevKit also provides a small `DynamicsCrm.DevKit.2019` VSIX for quick `.rdl` upload directly from Visual Studio 2019.

This Visual Studio 2019 VSIX is not planned for Visual Studio Marketplace publishing. Download it from [GitHub Releases](https://github.com/phuocle/Dynamics-Crm-DevKit/releases) and install it manually when you need report upload support in Visual Studio 2019.

## 🧱 Project Templates

The template names below match the display names shown by Visual Studio.

| Visual Studio display name         | Purpose                                                                         | Wiki                                                                                                                                |
| ---------------------------------- | ------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------- |
| 01. Shared Project                 | Shared Dataverse code, generated entity helpers, and reusable project items.    | [Shared Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Shared-Project-Template)                                 |
| 02. Console Project                | .NET Framework console utility project for Dataverse operations.                | [Console Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Console-Project-Template)                               |
| 03. Console Core Project           | .NET console utility project using `Microsoft.PowerPlatform.Dataverse.Client`. | [Console Core Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Console-Core-Project-Template)                     |
| 04. Server Project                 | Plugins, workflows, custom actions, custom APIs, and data providers.            | [Server Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Server-Project-Template)                                 |
| 05. Package Project                | Dataverse plugin package project with NuGet dependency support.                 | [Package Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Package-Project-Template)                               |
| 06. WebResource Project            | JavaScript, HTML, CSS, image, resource, and helper web resources.               | [WebResource Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/WebResource-Project-Template)                       |
| 07. Shared Test Project            | Shared test support project with Dataverse test helpers.                        | [Shared Test Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Shared-Test-Project-Template)                       |
| 08. ProxyTypes Project             | Early-bound proxy type generation project.                                      | [ProxyTypes Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/ProxyTypes-Project-Template)                         |
| 09. Test Project                   | Unit test project for Dataverse server-side code.                               | [Test Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Test-Project-Template)                                     |
| 10. Ui Test Project                | UI automation project using Dataverse UI test patterns.                         | [Ui Test Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Ui-Test-Project-Template)                               |
| 11. Solution Packager Project      | Dataverse solution extract/pack automation.                                     | [Solution Packager Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Solution-Packager-Project-Template)           |
| 12. Report Project                 | Dataverse SSRS report project.                                                  | [Report Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Report-Project-Template)                                 |
| 13. WebResource TypeScript Project | TypeScript web resource project with generated typings and build output.        | [WebResource TypeScript Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/WebResource-TypeScript-Project-Template) |
| 14. Dataverse Test Project | MSTest project for DevKit Server components using DataverseFakes.Community. | [Dataverse Test Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Dataverse-Test-Project-Template) |

Project template catalog: [Project Templates](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Project-Templates)

## 🧩 Item Templates

The item template names below match the display names shown by Visual Studio.

| Visual Studio display name | Purpose                                                                                      | Wiki                                                                                                                            |
| -------------------------- | -------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------- |
| 01. C# Late Bound Class    | Late-bound Dataverse entity class scaffold.                                                  | [CSharp Late Bound Class Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Late-Bound-Class-Item-Template) |
| 02. Javascript Form        | JavaScript form script, typings, and form helper file.                                       | [JavaScript Form Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/JavaScript-Form-Item-Template)                 |
| 03. Javascript WebApi      | JavaScript Web API script, typings, and Web API helper file.                                 | [JavaScript WebApi Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/JavaScript-WebApi-Item-Template)             |
| 04. C# Plugin Class        | Dataverse `IPlugin` class scaffold.                                                         | [CSharp Plugin Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Plugin-Item-Template)                     |
| 05. C# Custom Action Class | Custom action handler scaffold.                                                              | [CSharp Custom Action Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Custom-Action-Item-Template)       |
| 06. C# Custom Api Class    | Custom API handler scaffold.                                                                 | [CSharp Custom Api Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Custom-Api-Item-Template)             |
| 07. C# Workflow Class      | Custom workflow activity scaffold.                                                           | [CSharp Workflow Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Workflow-Item-Template)                 |
| 08. C# Data Provider Class | Virtual table data provider operations: Retrieve, RetrieveMultiple, Create, Update, Delete, CreateMultiple, UpdateMultiple, DeleteMultiple, Upsert, and UpsertMultiple. | [CSharp Data Provider Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Data-Provider-Item-Template)       |
| 09. C# Test Class          | Server-side unit test scaffold.                                                              | [CSharp Test Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Test-Item-Template)                         |
| 10. C# Ui Test Class       | UI automation test scaffold.                                                                 | [CSharp Ui Test Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Ui-Test-Item-Template)                   |
| 11. Resource String        | Dataverse localization resource file.                                                        | [Resource String Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Resource-String-Item-Template)                 |
| 12. DevKit files           | DevKit support files, batch files, helpers, and managed identity setup files.                | [DevKit File Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/DevKit-File-Item-Template)                         |
| 13. TypeScript Form        | TypeScript form script with generated form typings.                                          | [TypeScript Form Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/TypeScript-Form-Item-Template)                 |
| 14. TypeScript WebApi      | TypeScript Web API script with typed interfaces.                                             | [TypeScript WebApi Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/TypeScript-WebApi-Item-Template)             |
| 15. TypeScript Dialog      | TypeScript dialog script with typed dialog interfaces.                                       | [TypeScript Dialog Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/TypeScript-Dialog-Item-Template)             |
| 16. JavaScript Dialog      | JavaScript dialog script with typed dialog interfaces.                                       | [JavaScript Dialog Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/JavaScript-Dialog-Item-Template)             |
| 17. C# Dataverse Test Class | Test scaffold for a Server component in a DataverseTest project. | [C# Dataverse Test Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Dataverse-Test-Item-Template) |
| DevKit Report | Entity-aware FetchXML report for a Reporting Services project. | [DevKit Report Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/DevKit-Report-Item-Template) |

Item template catalog: [Item Templates](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Item-Templates)

## ⚙️ CLI

`DynamicsCrm.DevKit.Cli` is distributed as the `devkit` .NET global tool. It accepts modern `--option` arguments and keeps compatibility with older `/option:value` style arguments.

```powershell
devkit server --auth FromPac --pacprofile DEV --json "DynamicsCrm.DevKit.Cli.json" --profile DEBUG
devkit webresource --auth FromPac --pacprofile DEV --file ".\js\account.js" --webresource "new_/js/account.js"
devkit generator --auth FromPac --pacprofile DEV --json "DynamicsCrm.DevKit.Cli.json" --profile Account
devkit solution --auth FromPac --pacprofile DEV --json "DynamicsCrm.DevKit.Cli.json" --profile Extract-Both
devkit tool doc --solutions "MySolution" --out ".\docs"
devkit ai init --dry-run
devkit new-project list
devkit new-item list
```

The two catalogs list template IDs without a Dataverse connection. Create projects with `devkit new-project` and add items with `devkit new-item`. Supply connection arguments or use the project `.env` when scaffolding. See the command references and the DataverseFakes.Community walkthrough. [CLI Commands](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CLI-Commands) · [Dataverse server tests](v5/DynamicsCrm.DevKit.Cli/README.md#dataverse-server-tests)

## 🤖 MCP Server

The CLI hosts 14 consolidated MCP tools, 4 XML schema resources, 15 embedded `docs://` instruction guides, and 9 built-in prompt playbooks for Dataverse. Start with an instance name and optional `--env` to load project `.env` connection groups, or pass complete connection arguments for one organization. Each Dataverse call can select a configured group with `env`. **[Full Human & AI Setup Guide (README.MCP.md)](README.MCP.md)** · [Setup and policy](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/cli-mcp) · [Tool catalog](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/MCP-Tools)

```powershell
devkit ai init
devkit mcp --setup-guide
devkit mcp --tools
devkit mcp --prompts
devkit mcp --export-skills ".agents/plugins/devkit/skills"
devkit mcp devkit-codex
devkit mcp devkit-codex --auth FromPac --pacprofile DEV --dry-run
```

After startup, use `get_context` with `{"action":"connections"}` to list groups, then `{"action":"whoami","env":"dev"}` to verify a configured group named `dev`.

For bulk upserts, use `manage_data` with `resource="bulk"` and `action="upsert"`. Each call accepts up to **5,000 rows**.

Copy/paste prompts to try with the MCP server:

1. `Inspect the Account classic ribbon, list every form, main grid, and subgrid button, then tell me which buttons are custom and which ones are out-of-box.`
2. `Add a classic ribbon button named "Validate Customer" on the Account form that calls my JavaScript web resource. Resolve the web resource by display name, create a backup, publish, and wait for the publish system job before reading back.`
3. `Hide the out-of-box Deactivate button on Contact only after you inspect the current ribbon and confirm the exact button id. Keep a rollback path.`
4. `Create a split button on the Opportunity main grid with "Approve", "Reject", and "Request Info" actions, each using its own JavaScript function and enable rule.`
5. `Show me all plugin steps registered on Account Update, include images, then compare them with the latest plugin trace logs and explain which step is failing.`
6. `For this record URL, parse the table and record id, load the record, then show me the recent audit history for only fields that changed in the last 24 hours.`
7. `Find every component in my unmanaged solution, group them by type, and point out missing dependencies I should check before export.`
8. `Create a new Dataverse table with the correct publisher prefix from my solution, add required columns, choices with colors, and a relationship to Account.`
9. `Update the main Account form: add a new tab, place fields into sections, add a subgrid, wire the JavaScript onload/onchange handlers, then publish the form.`
10. `Inspect a model-driven app navigation structure, add a new area/group/subarea for my custom table, then publish only the affected app and sitemap changes.`

## 🛡️ Code Quality

`DynamicsCrm.DevKit.Analyzers` adds Dataverse-specific Roslyn diagnostics to C# projects. The rule set covers high-impact issues such as missing filtering attributes, unsafe `ColumnSet(true)`, invalid plugin images, stateful plugin instances, parallel execution, HTTP timeout configuration, invalid exception patterns, file IO in sandboxed code, data provider setup, and tracing gaps.

## 🔗 Project Links

- [GitHub Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki)
- [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit)
- [NuGet: DynamicsCrm.DevKit.Cli](https://www.nuget.org/packages/DynamicsCrm.DevKit.Cli)
- [NuGet: DynamicsCrm.DevKit.Analyzers](https://www.nuget.org/packages/DynamicsCrm.DevKit.Analyzers)

## 📄 License

This project is licensed under the terms specified in [LICENSE](LICENSE).
