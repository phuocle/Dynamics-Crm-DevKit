```text
  ____                              _           ____                  ____             _  ___ _     ____ _ _
 |  _ \ _   _ _ __   __ _ _ __ ___ (_) ___ ___ / ___|_ __ _ __ ___   |  _ \  _____   _| |/ (_) |_  / ___| (_)
 | | | | | | | '_ \ / _` | '_ ` _ \| |/ __/ __| |   | '__| '_ ` _ \  | | | |/ _ \ \ / / ' /| | __|| |   | | |
 | |_| | |_| | | | | (_| | | | | | | | (__\__ \ |___| |  | | | | | |_| |_| |  __/\ V /| . \| | |_ | |___| | |
 |____/ \__, |_| |_|\__,_|_| |_| |_|_|\___|___/\____|_|  |_| |_| |_(_)____/ \___| \_/ |_|\_\_|\__(_)____|_|_|
        |___/            https://github.com/phuocle/Dynamics-Crm-DevKit 4.44.44.44 Build: xxxx.yy.zz HH.mm.ss

```

# DynamicsCrm.DevKit UI Test Project

Accelerates Dataverse UI automation testing with the EasyRepro framework, enabling automated testing of model-driven apps, forms, business processes, and user workflows in a browser environment.

## Features

* Pre-configured with EasyRepro framework
* MSTest integration for test execution
* TestSettings class for browser options configuration
* `<ProjectName>.runsettings` for MSTest execution settings (serial by default: `MaxCpuCount=1`)
* App.cs connection helper (`App.config` and project `.env` fallback)
* Browser automation support (Chrome, Edge, Firefox)

## Requirements

Before creating this project, ensure you have:

1. **Web browser drivers** - ChromeDriver, EdgeDriver, or GeckoDriver
2. **Dataverse test environment** - Required for UI testing
3. **Valid test credentials** - User accounts with appropriate permissions

## Package Dependencies

* Dynamics365.UIAutomation.Api
* Microsoft.PowerPlatform.Dataverse.Client
* Selenium.WebDriver
* Selenium.WebDriver.ChromeDriver
* Selenium.Support
* MSTest.TestAdapter
* MSTest.TestFramework
* DynamicsCrm.DevKit.Analyzers

## Key Components

* **App.cs** - Static `ServiceClient` connection helper (reads `App.config` and falls back to project `.env`; EasyRepro requires `OAuth` user credentials)
* **TestSettings.cs** - `BrowserOptions` configuration (browser type, headless mode, remote hub, timeouts)
* **&lt;ProjectName&gt;.runsettings** - MSTest execution settings (`MaxCpuCount=1`)
* **App.config** - Application configuration (URL and credentials)

## References

* [UI Test Project Template Wiki](https://github.com/phuocle/Dynamics-Crm-DevKit/wiki/Ui-Test-Project-Template)
* [EasyRepro](https://github.com/microsoft/EasyRepro)
