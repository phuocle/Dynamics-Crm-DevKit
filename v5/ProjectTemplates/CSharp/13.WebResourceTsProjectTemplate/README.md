```text
  ____                              _           ____                  ____             _  ___ _     ____ _ _
 |  _ \ _   _ _ __   __ _ _ __ ___ (_) ___ ___ / ___|_ __ _ __ ___   |  _ \  _____   _| |/ (_) |_  / ___| (_)
 | | | | | | | '_ \ / _` | '_ ` _ \| |/ __/ __| |   | '__| '_ ` _ \  | | | |/ _ \ \ / / ' /| | __|| |   | | |
 | |_| | |_| | | | | (_| | | | | | | | (__\__ \ |___| |  | | | | | |_| |_| |  __/\ V /| . \| | |_ | |___| | |
 |____/ \__, |_| |_|\__,_|_| |_| |_|_|\___|___/\____|_|  |_| |_| |_(_)____/ \___| \_/ |_|\_\_|\__(_)____|_|_|
        |___/            https://github.com/phuocle/Dynamics-Crm-DevKit 4.44.44.44 Build: xxxx.yy.zz HH.mm.ss

```

# DynamicsCrm.DevKit WebResource TypeScript Project

Modern web resource development template using TypeScript, esbuild bundler, and devkit.ts library for type-safe Dataverse form scripting with automated build, bundling, and deployment workflows.

## Features

* TypeScript for type-safe development
* devkit.ts library with full TypeScript support
* `lib/devkit.d.ts` TypeScript definitions
* esbuild for fast bundling and minification
* Form code generator (generator.form.bat (Windows) / generator.form.sh (Linux/macOS))
* Web API code generator (generator.webapi.bat (Windows) / generator.webapi.sh (Linux/macOS))
* Automated deployment scripts (deploy.debug.bat (Windows) / deploy.debug.sh (Linux/macOS), deploy.release.bat (Windows) / deploy.release.sh (Linux/macOS))
* Pre-configured folder structure (entities, lib, build, html, css, images, resources)
* tsconfig.json for TypeScript compilation
* package.json with build scripts
* build.js for custom build configuration

## Requirements

Before creating this project, ensure you have:

1. **Node.js and npm** - Required for package management and build tools
2. **TypeScript** - Installed globally or via package.json
3. **DynamicsCrm.DevKit CLI** - Required for code generation and deployment

## Folder Structure

* **entities/** - Generated form and Web API code
* **lib/** - devkit.ts library and TypeScript definitions
* **build/** - Compiled and bundled output files
* **html/** - HTML web resources
* **css/** - CSS stylesheets
* **images/** - Image resources
* **resources/** - Other resources (RESX, data files)

## Key Components

* **lib/devkit.ts** - Core TypeScript library for Dataverse form scripting
* **lib/devkit.d.ts** - TypeScript definitions for IntelliSense and type checking
* **build.js** - esbuild configuration for bundling
* **tsconfig.json** - TypeScript compiler configuration
* **.eslintrc.json** - ESLint configuration for TypeScript linting
* **generator.form.bat (Windows) / generator.form.sh (Linux/macOS)** - Generate typed form code
* **generator.webapi.bat (Windows) / generator.webapi.sh (Linux/macOS)** - Generate Web API client code
* **deploy.debug.bat (Windows) / deploy.debug.sh (Linux/macOS)** - Deploy compiled `build/entities/*.js` and web resources using CLI profile `DEBUGTS` (run `npm run debug` first)
* **deploy.release.bat (Windows) / deploy.release.sh (Linux/macOS)** - Deploy compiled `build/entities/*.js` and web resources using CLI profile `DEBUGTS` (run `npm run release` first to produce minified release bundles; or use single-file `devkit webresource --file entities/<Entity>.ts --build release --webresource <name>` to build and deploy in one step)

## Build Process

```bash
# Install dependencies
npm install

# Build TypeScript files (debug mode)
npm run debug

# Build TypeScript files (release/minified mode)
npm run release

# Run TypeScript type checking
npm run check
```

## References

* [WebResource TypeScript Project Template Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/WebResource-TypeScript-Project-Template)
* [Client API Best Practices](https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/client-scripting-best-practices)
* [Client API Reference](https://learn.microsoft.com/en-us/power-apps/developer/model-driven-apps/clientapi/reference)
