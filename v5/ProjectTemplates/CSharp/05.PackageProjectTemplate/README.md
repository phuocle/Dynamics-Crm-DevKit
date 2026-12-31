```text
  ____                              _           ____                  ____             _  ___ _     ____ _ _
 |  _ \ _   _ _ __   __ _ _ __ ___ (_) ___ ___ / ___|_ __ _ __ ___   |  _ \  _____   _| |/ (_) |_  / ___| (_)
 | | | | | | | '_ \ / _` | '_ ` _ \| |/ __/ __| |   | '__| '_ ` _ \  | | | |/ _ \ \ / / ' /| | __|| |   | | |
 | |_| | |_| | | | | (_| | | | | | | | (__\__ \ |___| |  | | | | | |_| |_| |  __/\ V /| . \| | |_ | |___| | |
 |____/ \__, |_| |_|\__,_|_| |_| |_|_|\___|___/\____|_|  |_| |_| |_(_)____/ \___| \_/ |_|\_\_|\__(_)____|_|_|
        |___/            https://github.com/phuocle/Dynamics-Crm-DevKit 4.44.44.44 Build: xxxx.yy.zz HH.mm.ss

```

# DynamicsCrm.DevKit Package Project

Enables Dataverse plugin development with dependent assemblies using NuGet packages, allowing you to leverage third-party libraries and manage dependencies efficiently for complex plugin scenarios.

## Features

* NuGet package support for dependent assemblies
* Pre-configured for .NET Framework 4.6.2
* Automated deployment scripts (deploy.debug.bat (Windows) / deploy.debug.sh (Linux/macOS), deploy.debug.only.bat (Windows) / deploy.debug.only.sh (Linux/macOS))
* Support for plugins with external dependencies
* Reference to Shared Project for common code
* DynamicsCrm.DevKit.Analyzers for code quality

## Requirements

Before creating this project, ensure you have:

1. **DynamicsCrm.DevKit Shared Project** - Optional (imported automatically if present for shared code)
2. **DynamicsCrm.DevKit CLI** - Required for deployment

## Package Dependencies

* Microsoft.CrmSdk.CoreAssemblies
* Microsoft.PowerApps.MSBuild.Plugin
* Microsoft.NETFramework.ReferenceAssemblies
* DynamicsCrm.DevKit.Analyzers

## Key Components

* **deploy.debug.bat (Windows) / deploy.debug.sh (Linux/macOS)** - Deploy the built plugin package (`.nupkg`) and register/update steps
* **deploy.debug.only.bat (Windows) / deploy.debug.only.sh (Linux/macOS)** - Update the plugin package only (`--onlyupdateassembly`) without changing step registrations
* **README.md** - This file (included in NuGet package metadata)

## Usage

Add your NuGet package dependencies in the `.csproj` file. Building the project produces a Dataverse plugin package (`.nupkg`) containing your plugin assembly and its dependent assemblies.

Windows:

```bat
rem Deploy plugin package and register/update steps
deploy.debug.bat

rem Update plugin package only
deploy.debug.only.bat
```

Linux/macOS:

```bash
# Deploy plugin package and register/update steps
./deploy.debug.sh

# Update plugin package only
./deploy.debug.only.sh
```

## References

* [Package Project Template Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Package-Project-Template)
* [Dependent Assembly plug-ins](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/dependent-assembly-plug-ins)
* [Build and package plug-in code](https://learn.microsoft.com/en-us/power-apps/developer/data-platform/build-and-package)
