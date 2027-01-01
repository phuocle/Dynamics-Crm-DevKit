```text
  ____                              _           ____                  ____             _  ___ _     ____ _ _
 |  _ \ _   _ _ __   __ _ _ __ ___ (_) ___ ___ / ___|_ __ _ __ ___   |  _ \  _____   _| |/ (_) |_  / ___| (_)
 | | | | | | | '_ \ / _` | '_ ` _ \| |/ __/ __| |   | '__| '_ ` _ \  | | | |/ _ \ \ / / ' /| | __|| |   | | |
 | |_| | |_| | | | | (_| | | | | | | | (__\__ \ |___| |  | | | | | |_| |_| |  __/\ V /| . \| | |_ | |___| | |
 |____/ \__, |_| |_|\__,_|_| |_| |_|_|\___|___/\____|_|  |_| |_| |_(_)____/ \___| \_/ |_|\_\_|\__(_)____|_|_|
        |___/            https://github.com/phuocle/Dynamics-Crm-DevKit 4.56.78.90 Build: xxxx.yy.zz HH.mm.ss

```

# DynamicsCrm.DevKit Test Project

Accelerates Dataverse development by providing a robust test project template, pre-configured with **FakeXrmEasy** for seamless unit testing and mocking of Dataverse plugins, workflows, and custom logic.

## Features

* Pre-configured with FakeXrmEasy v9 framework
* MSTest integration for unit testing
* Bogus library for test data generation
* NSubstitute for mocking
* Reference to ProxyTypes project
* Shared test project integration
* DynamicsCrm.DevKit.Analyzers for code quality

## Requirements

Before creating this project, ensure you have:

1. **DynamicsCrm.DevKit Shared Project** - Required for shared code
2. **DynamicsCrm.DevKit ProxyTypes Project** - Required for early-bound entities
3. **DynamicsCrm.DevKit Shared Test Project** - Required for shared test utilities

## Package Dependencies

* FakeXrmEasy.v9 (`2.*`)
* FakeXrmEasy.Abstractions.v9 (`2.*`)
* FakeXrmEasy.Core.v9 (`2.*`)
* FakeXrmEasy.Messages.v9 (`2.*`)
* FakeXrmEasy.Plugins.v9 (`2.*`)
* FakeXrmEasy.CodeActivities.v9 (`2.*`)
* Microsoft.CrmSdk.CoreAssemblies
* Microsoft.CrmSdk.Workflow
* MSTest.TestAdapter
* MSTest.TestFramework
* Bogus
* NSubstitute
* DynamicsCrm.DevKit.Analyzers

## References

* [Test Project Template Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Test-Project-Template)
* [Test automation](https://learn.microsoft.com/en-us/power-platform/alm/test-automation)
* [Unit testing best practices](https://learn.microsoft.com/en-us/dotnet/core/testing/unit-testing-best-practices)
