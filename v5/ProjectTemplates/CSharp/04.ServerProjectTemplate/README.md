```text
  ____                              _           ____                  ____             _  ___ _     ____ _ _
 |  _ \ _   _ _ __   __ _ _ __ ___ (_) ___ ___ / ___|_ __ _ __ ___   |  _ \  _____   _| |/ (_) |_  / ___| (_)
 | | | | | | | '_ \ / _` | '_ ` _ \| |/ __/ __| |   | '__| '_ ` _ \  | | | |/ _ \ \ / / ' /| | __|| |   | | |
 | |_| | |_| | | | | (_| | | | | | | | (__\__ \ |___| |  | | | | | |_| |_| |  __/\ V /| . \| | |_ | |___| | |
 |____/ \__, |_| |_|\__,_|_| |_| |_|_|\___|___/\____|_|  |_| |_| |_(_)____/ \___| \_/ |_|\_\_|\__(_)____|_|_|
        |___/            https://github.com/phuocle/Dynamics-Crm-DevKit 4.44.44.44 Build: xxxx.yy.zz HH.mm.ss

```

# DynamicsCrm.DevKit Server Project

Accelerates Dataverse server-side development for plugins, workflows, custom actions, custom API, and data providers with pre-configured project structure, automated deployment scripts, and strong-name key signing.

## Features

* Pre-configured for .NET Framework 4.6.2
* Strong-name key (SNK) file for assembly signing
* Automated deployment scripts (deploy.debug.bat (Windows) / deploy.debug.sh (Linux/macOS), deploy.debug.only.bat (Windows) / deploy.debug.only.sh (Linux/macOS))
* Support for plugins, workflows, custom actions
* Support for custom API and data providers
* Reference to Shared Project for common code
* DynamicsCrm.DevKit.Analyzers for code quality

## Requirements

Before creating this project, ensure you have:

1. **DynamicsCrm.DevKit Shared Project** - Required for shared code
2. **DynamicsCrm.DevKit CLI** - Required for deployment

## Package Dependencies

* Microsoft.CrmSdk.CoreAssemblies
* Microsoft.CrmSdk.Workflow
* DynamicsCrm.DevKit.Analyzers

## Key Components

* **&lt;ProjectName&gt;.snk** - Strong-name key for assembly signing
* **deploy.debug.bat (Windows) / deploy.debug.sh (Linux/macOS)** - Deploy assembly and register/update server-side steps
* **deploy.debug.only.bat (Windows) / deploy.debug.only.sh (Linux/macOS)** - Update assembly only (`--onlyupdateassembly`) without changing step registrations

## Deployment

Windows:

```bat
rem Deploy assembly and register/update steps
deploy.debug.bat

rem Update assembly only
deploy.debug.only.bat
```

Linux/macOS:

```bash
# Deploy assembly and register/update steps
./deploy.debug.sh

# Update assembly only
./deploy.debug.only.sh
```

## References

* [Server Project Template Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Server-Project-Template)
* [Write a plug-in](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/plug-ins)
* [Workflow extensions](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/workflow/workflow-extensions)
