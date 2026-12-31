```text
  ____                              _           ____                  ____             _  ___ _ __     __   _
 |  _ \ _   _ _ __   __ _ _ __ ___ (_) ___ ___ / ___|_ __ _ __ ___   |  _ \  _____   _| |/ (_) |\ \   / /__(_)_  __
 | | | | | | | '_ \ / _` | '_ ` _ \| |/ __/ __| |   | '__| '_ ` _ \  | | | |/ _ \ \ / / ' /| | __\ \ / / __| \ \/ /
 | |_| | |_| | | | | (_| | | | | | | | (__\__ \ |___| |  | | | | | |_| |_| |  __/\ V /| . \| | |_ \ V /\__ \ |>  <
 |____/ \__, |_| |_|\__,_|_| |_| |_|_|\___|___/\____|_|  |_| |_| |_(_)____/ \___| \_/ |_|\_\_|\__(_)_/ |___/_/_/\_\
        |___/                  https://github.com/phuocle/Dynamics-Crm-DevKit 4.44.44.44 Build: xxxx.yy.zz HH.mm.ss
```
# 🧩 DynamicsCrm.DevKit Visual Studio Extension

DynamicsCrm.DevKit Visual Studio Extension is the VSIX package for Dataverse, Dynamics 365, and Power Platform development inside Visual Studio. It provides project templates, item templates, guided wizards, and context-menu commands for generating, registering, and deploying Dataverse components without leaving the IDE.

[![Visual Studio Marketplace](https://img.shields.io/visual-studio-marketplace/v/PhuocLe.DynamicsCrmDevKit?label=VS%20Marketplace&logo=visualstudio)](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit)

## ✨ Highlights

- 14 Visual Studio project templates for server-side, client-side, ALM, report, test, and utility projects.
- 17 numbered Visual Studio item templates, plus the separate DevKit Report item.
- Connection dialog supports **Use project .env** so private `DEVKIT_*` values can live in a solution-level `.env` file while `DynamicsCrm.DevKit.json` stores only the connection marker.
- Wizard-driven project and item creation with Dataverse-specific metadata prompts.
- Context-menu commands for deploying web resources and reports, managing report datasets, producing TypeScript release output, and adding plugin registration attributes.
- Connection UI and shared DevKit configuration support for deployment and generation workflows.

## 📦 Install

Supports **Visual Studio 2022** and **Visual Studio 2026** (`amd64` and `arm64`). For legacy Visual Studio 2019 SSRS report upload support, install the separate lightweight `DynamicsCrm.DevKit.2019` VSIX from [GitHub Releases](https://github.com/phuocle/Dynamics-Crm-DevKit/releases) (see [DynamicsCrm.DevKit.2019 README](https://github.com/phuocle/Dynamics-Crm-DevKit/blob/master/v5/DynamicsCrm.DevKit.Vsix.2019/README.md)).

Install the main extension from Visual Studio Marketplace:

[Download DynamicsCrm.DevKit](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit)

You can also install it from Visual Studio through `Extensions` > `Manage Extensions`, then search for `DynamicsCrm.DevKit`.

## 🧱 Project Templates

The template names below match the display names shown by Visual Studio.

| Visual Studio display name | Purpose | Wiki |
|---|---|---|
| 01. Shared Project | Shared Dataverse code, generated entity helpers, and reusable project items. | [Shared Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Shared-Project-Template) |
| 02. Console Project | .NET Framework console utility project for Dataverse operations. | [Console Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Console-Project-Template) |
| 03. Console Core Project | .NET console utility project using `Microsoft.PowerPlatform.Dataverse.Client`. | [Console Core Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Console-Core-Project-Template) |
| 04. Server Project | Plugins, workflows, custom actions, custom APIs, and data providers. | [Server Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Server-Project-Template) |
| 05. Package Project | Dataverse plugin package project with NuGet dependency support. | [Package Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Package-Project-Template) |
| 06. WebResource Project | JavaScript, HTML, CSS, image, resource, and helper web resources. | [WebResource Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/WebResource-Project-Template) |
| 07. Shared Test Project | Shared test support project with Dataverse test helpers. | [Shared Test Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Shared-Test-Project-Template) |
| 08. ProxyTypes Project | Early-bound proxy type generation project. | [ProxyTypes Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/ProxyTypes-Project-Template) |
| 09. Test Project | Unit test project for Dataverse server-side code. | [Test Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Test-Project-Template) |
| 10. Ui Test Project | UI automation project using Dataverse UI test patterns. | [Ui Test Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Ui-Test-Project-Template) |
| 11. Solution Packager Project | Dataverse solution extract/pack automation. | [Solution Packager Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Solution-Packager-Project-Template) |
| 12. Report Project | Dataverse SSRS report project. | [Report Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Report-Project-Template) |
| 13. WebResource TypeScript Project | TypeScript web resource project with generated typings and build output. | [WebResource TypeScript Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/WebResource-TypeScript-Project-Template) |
| 14. Dataverse Test Project | MSTest project for DevKit Server components using DataverseFakes.Community. | [Dataverse Test Project Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Dataverse-Test-Project-Template) |

For template 14, open a saved solution with Server, production Shared, and ProxyTypes projects. Connect to Dataverse in the DevKit dialog. The suggested name is `<SolutionName>.DataverseTests`. Use **Name** to add a qualifier or **Edit** to set the full name. Select the Server project if prompted, then select **OK**. [Dataverse Test Project](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Dataverse-Test-Project-Template)

Project template catalog: [Project Templates](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Project-Templates)

## 🧩 Item Templates

The item template names below match the display names shown by Visual Studio.

| Visual Studio display name | Purpose | Wiki |
|---|---|---|
| 01. C# Late Bound Class | Late-bound Dataverse entity class scaffold. | [CSharp Late Bound Class Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Late-Bound-Class-Item-Template) |
| 02. Javascript Form | JavaScript form script, typings, and form helper file. | [JavaScript Form Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/JavaScript-Form-Item-Template) |
| 03. Javascript WebApi | JavaScript Web API script, typings, and Web API helper file. | [JavaScript WebApi Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/JavaScript-WebApi-Item-Template) |
| 04. C# Plugin Class | Dataverse `IPlugin` class scaffold. | [CSharp Plugin Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Plugin-Item-Template) |
| 05. C# Custom Action Class | Custom action handler scaffold. | [CSharp Custom Action Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Custom-Action-Item-Template) |
| 06. C# Custom Api Class | Custom API handler scaffold. | [CSharp Custom Api Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Custom-Api-Item-Template) |
| 07. C# Workflow Class | Custom workflow activity scaffold. | [CSharp Workflow Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Workflow-Item-Template) |
| 08. C# Data Provider Class | Virtual table data provider operations: Retrieve, RetrieveMultiple, Create, Update, Delete, CreateMultiple, UpdateMultiple, DeleteMultiple, Upsert, and UpsertMultiple. | [CSharp Data Provider Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Data-Provider-Item-Template) |
| 09. C# Test Class | Server-side unit test scaffold. | [CSharp Test Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Test-Item-Template) |
| 10. C# Ui Test Class | UI automation test scaffold. | [CSharp Ui Test Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Ui-Test-Item-Template) |
| 11. Resource String | Dataverse localization resource file. | [Resource String Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Resource-String-Item-Template) |
| 12. DevKit files | DevKit support files, batch files, helpers, and managed identity setup files. | [DevKit File Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/DevKit-File-Item-Template) |
| 13. TypeScript Form | TypeScript form script with generated form typings. | [TypeScript Form Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/TypeScript-Form-Item-Template) |
| 14. TypeScript WebApi | TypeScript Web API script with typed interfaces. | [TypeScript WebApi Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/TypeScript-WebApi-Item-Template) |
| 15. TypeScript Dialog | TypeScript dialog script with typed dialog interfaces. | [TypeScript Dialog Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/TypeScript-Dialog-Item-Template) |
| 16. JavaScript Dialog | JavaScript dialog script with typed dialog interfaces. | [JavaScript Dialog Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/JavaScript-Dialog-Item-Template) |
| 17. C# Dataverse Test Class | Test scaffold for a selected Server class in a DataverseTest project. | [C# Dataverse Test Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Dataverse-Test-Item-Template) |
| DevKit Report | Entity-aware FetchXML report for a Reporting Services project. | [DevKit Report Item Template](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/DevKit-Report-Item-Template) |

Use item 17 in a DataverseTest project. The wizard discovers Server classes from project references and offers the built-in and named T4 templates. The same scaffold is available through the CLI using `--type DataverseTest`. The CLI catalog lists it at row 18 and lists Report at row 17. [C# Dataverse Test Class](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/CSharp-Dataverse-Test-Item-Template)

Item template catalog: [Item Templates](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Item-Templates)

## 🖥️ Visual Studio Commands

| Command | Available from |
|---|---|
| Deploy WebResource | Solution Explorer, code editor, HTML editor, CSS editor |
| Deploy New WebResource | Solution Explorer |
| Deploy TypeScript (Release) | Solution Explorer, code editor |
| Deploy New TypeScript (Release) | Solution Explorer |
| Add CrmPluginRegistration | Code editor |
| Deploy Report | Solution Explorer, `.rdl` files |
| Deploy New Report | Solution Explorer, `.rdl` files |
| Manage Datasets... | Solution Explorer, `.rdl` files |

## 🔗 Links

- [Repository README](https://github.com/phuocle/Dynamics-Crm-DevKit)
- [Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=PhuocLe.DynamicsCrmDevKit)
- [Project template docs](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Project-Templates)
- [Item template docs](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Item-Templates)
- [Issues](https://github.com/phuocle/Dynamics-Crm-DevKit/issues)
