```text
  ____                              _           ____                  ____             _  ___ _     ____ _ _
 |  _ \ _   _ _ __   __ _ _ __ ___ (_) ___ ___ / ___|_ __ _ __ ___   |  _ \  _____   _| |/ (_) |_  / ___| (_)
 | | | | | | | '_ \ / _` | '_ ` _ \| |/ __/ __| |   | '__| '_ ` _ \  | | | |/ _ \ \ / / ' /| | __|| |   | | |
 | |_| | |_| | | | | (_| | | | | | | | (__\__ \ |___| |  | | | | | |_| |_| |  __/\ V /| . \| | |_ | |___| | |
 |____/ \__, |_| |_|\__,_|_| |_| |_|_|\___|___/\____|_|  |_| |_| |_(_)____/ \___| \_/ |_|\_\_|\__(_)____|_|_|
        |___/            https://github.com/phuocle/Dynamics-Crm-DevKit 4.56.78.90 Build: xxxx.yy.zz HH.mm.ss

```

# DynamicsCrm.DevKit Solution Packager Project

Streamlines Dataverse solution management for Application Lifecycle Management (ALM) scenarios, providing automated extraction and packing of solutions with customizable mapping for source control integration.

## Features

* Extract-Both.bat (Windows) / Extract-Both.sh (Linux/macOS) for unpacking solutions
* Pack-Both.bat (Windows) / Pack-Both.sh (Linux/macOS) for packing solutions
* mapping.xml for customizing file mappings
* Pre-configured for both managed and unmanaged solutions
* Integration with source control systems
* Support for solution layering and segmentation

## Requirements

Before creating this project, ensure you have:

1. **DynamicsCrm.DevKit CLI** - Required for solution operations (`devkit solution`)
2. **Power Platform CLI (`pac`)** - Used by `devkit solution` to unpack and pack solutions
3. **Dataverse connection** - Configured via CLI options or project `.env`

## Folder Structure

After extraction and packing with the default `Extract-Both` / `Pack-Both` profiles (`solutiontype: "Both"`), the configured profile folder contains:
* **Both/** - Extracted solution files (both managed and unmanaged layers when using `solutiontype: "Both"`; custom profiles with `"Managed"` or `"Unmanaged"` use **Managed/** or **Unmanaged/** instead)
* **Solutions-Extract/** - Solution `.zip` files exported from Dataverse
* **Solutions-Pack/** - Repacked solution `.zip` files ready for deployment

## Key Components

* **mapping.xml** - Customizes how solution components map to files and folders
* **Extract-Both.bat (Windows) / Extract-Both.sh (Linux/macOS)** - Exports and extracts both managed and unmanaged solutions from Dataverse
* **Pack-Both.bat (Windows) / Pack-Both.sh (Linux/macOS)** - Packs both managed and unmanaged solutions from extracted source files

## Usage

1. Run `Extract-Both.bat (Windows) / Extract-Both.sh (Linux/macOS)` to export and extract solution components to source control
2. Review or modify solution components as needed
3. Run `Pack-Both.bat (Windows) / Pack-Both.sh (Linux/macOS)` to repack solutions for deployment

## References

* [Solution Packager Project Template Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Solution-Packager-Project-Template)
* [SolutionPackager tool](https://learn.microsoft.com/en-us/power-platform/alm/solution-packager-tool)
* [Use source control with solution files](https://learn.microsoft.com/en-us/power-platform/alm/use-source-control-solution-files)
