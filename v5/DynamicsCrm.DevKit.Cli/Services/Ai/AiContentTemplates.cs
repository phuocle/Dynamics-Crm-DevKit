#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.Services.Ai
{
    public sealed record GeneratedSkillFile(string SkillName, string Markdown);

    /// <summary>
    /// Parameterized templates for <c>AGENTS.md</c>, client pointer files, and core
    /// <c>devkit-*</c> skills. Contains zero hardcoded org/company names or secrets.
    /// </summary>
    internal static class AiContentTemplates
    {
        internal const string AgentsDefaultTrailingSection =
            """
            ## Project-Specific Rules

            <!-- Add project-specific conventions, environment aliases, and team workflows below. -->
            """;

        internal static string BuildAgentsManagedBody(DetectedWorkspace ws)
        {
            var solutionDisplay = string.IsNullOrWhiteSpace(ws.SolutionUniqueName)
                ? "`<solution_unique_name>` (pass `--solution` to set)"
                : $"`{ws.SolutionUniqueName}`";
            var prefixDisplay = string.IsNullOrWhiteSpace(ws.PublisherPrefix)
                ? "`<prefix>` (pass `--prefix` to set)"
                : $"`{ws.PublisherPrefix}_`";

            var serverDisplay = ws.ServerProjects.Count > 0
                ? string.Join(", ", ws.ServerProjects.Select(s => $"`{s.RelativeFolder}`" + (s.IsDependentAssembly ? " (`.nupkg`)" : " (`.dll`)")))
                : "_(none detected)_";

            var wrDisplay = ws.WebResourceProject != null
                ? $"`{ws.WebResourceProject.RelativeFolder}`" + (ws.WebResourceProject.UsesMergedBundles ? " (merged bundles)" : " (individual JS)")
                : "_(none detected)_";

            var spDisplay = ws.SolutionPackagerProject != null
                ? $"`{ws.SolutionPackagerProject.RelativeFolder}`"
                : "_(none detected)_";

            var testParts = new List<string>();
            if (ws.CSharpTestProjects.Count > 0)
                testParts.Add("C#: " + string.Join(", ", ws.CSharpTestProjects.Select(t => $"`{t.RelativeFolder}`")));
            if (ws.JsTestProjects.Count > 0)
                testParts.Add("JS: " + string.Join(", ", ws.JsTestProjects.Select(t => $"`{t.RelativeFolder}`")));
            if (ws.PcfProjects.Count > 0)
                testParts.Add("PCF: " + string.Join(", ", ws.PcfProjects.Select(p => $"`{p.RelativeFolder}`")));
            var testDisplay = testParts.Count > 0 ? string.Join("; ", testParts) : "_(none detected)_";

            var cliConfigDisplay = ws.CliJsonRelativePath != null ? $"`{ws.CliJsonRelativePath}`" : "_(none detected)_";

            return $$"""
                # Dataverse Workspace Rules (DynamicsCrm.DevKit)

                ## Safety
                - Never run Git write commands (`git add`, `git commit`, `git push`) or execute test suites / browser automation unless the user explicitly asks.
                - Never stage or commit `.env` or any credentials; never use `git add .` or `git add -A` (always stage explicit file paths).

                ## MCP Discipline
                - Always read tool schemas and call `read_instruction` for the target resource before calling `dynamicscrm-devkit` MCP tools.
                - Call `get_context(action="connections")` before targeting any non-default environment (`env`).
                - Call `get_context(action="prompts")` when a task matches a built-in DevKit workflow playbook, and fetch playbooks via `get_context(action="prompts", input="<name>", arguments={...})`.
                - Never read `.env` directly as a workaround. If an MCP tool lacks a capability or fails, stop and report the exact MCP call, parameters, and error evidence.

                ## Dataverse Metadata & UI
                - Always read live metadata, forms, views, ribbons, and sitemaps via MCP (`inspect_metadata`, `manage_ui`, `query_data`) — never trust stale SolutionPackager XML on disk.
                - Use `snake_case` logical and schema names with publisher prefix {{prefixDisplay}}, and verify created/updated components immediately via MCP readback.
                - Keep internal views (`Subgrid*`, `Chart*`, `Dashboard*`) hidden from Model-Driven App view pickers by explicitly registering only user-facing views with `manage_ui(resource="app", action="add_components", ...)`.
                - Run `devkit-deploy-webresource` after editing any entity form or client script so generated `*.form.js` / `*.webapi.js` typings and deployed bundles stay in sync.

                ## DevKit CLI & Coding Conventions
                - **Scaffolding**: Check `devkit --help`, `devkit new-project`, `devkit new-item --type LateBound`, and `devkit dataversetest` (via `devkit new-project --type DataverseTest` / `devkit new-item --type DataverseTest`) before hand-rolling boilerplate.
                - **C# Plugins & Custom APIs**:
                  - Use generated LateBound classes in `Entities/*.cs` — never raw `new Entity("...")` or magic attribute strings.
                  - Reference column names via `<Entity>.Fields.<Field>` inside `[CrmPluginRegistration(...)]`.
                  - Never check `context.Depth` to guard recursion.
                  - Organize handler logic as `[DocumentMethod(...)]` static methods in `PreValidation.cs`, `Pre.cs`, `Post.cs`, and `PostAsync.cs`.
                  - Query Dataverse with FetchXML only — never `QueryExpression`, and never put `top='...'` on FetchXML passed to `RetrieveMultiple<T>`.
                - **JS WebResources**:
                  - Follow `devkit.js` + `*.form.js` / `*.webapi.js` (or merged bundles when configured).
                  - Keep `onLoad` minimal and initialize UI handlers inside `UiAddLoaded`.
                  - For async `OnSave` handlers, call `DisableAsyncTimeout()` and `SetPreventDefault()`.
                  - Follow `form<Entity>_Ribbon` naming with `Can_*` enable rules and `Click_*` command handlers.
                - **Deployment**: Always use existing DevKit `.bat` scripts and `devkit-*` skills rather than ad-hoc deploy commands.

                ## Detected Workspace Summary

                | Component | Detected Value |
                |---|---|
                | Solution | {{solutionDisplay}} |
                | Publisher Prefix | {{prefixDisplay}} |
                | CLI Config | {{cliConfigDisplay}} |
                | Server Projects | {{serverDisplay}} |
                | WebResource Project | {{wrDisplay}} |
                | SolutionPackager | {{spDisplay}} |
                | Unit Tests / PCF | {{testDisplay}} |
                | Docs Output | `{{ws.DocsRelativeFolder}}` |
                """;
        }

        internal static string BuildClaudePointerBody() =>
            """
            # Claude Code Instructions

            Read and follow [AGENTS.md](./AGENTS.md) as the single source of truth for all Dataverse, DynamicsCrm.DevKit CLI, MCP, and repository rules.
            """;

        internal static string BuildCopilotPointerBody() =>
            """
            # GitHub Copilot Instructions

            Read and follow [AGENTS.md](../AGENTS.md) as the single source of truth for all Dataverse, DynamicsCrm.DevKit CLI, MCP, and repository rules.
            """;

        internal static GeneratedSkillFile BuildDeployServerSkill(DetectedWorkspace ws)
        {
            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("name: devkit-deploy-server");
            sb.AppendLine("description: Build Debug server plugin/Custom API projects and deploy them via DevKit deploy.debug.bat (full) or deploy.debug.only.bat (assembly-only).");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("# DevKit Deploy Server");
            sb.AppendLine();
            sb.AppendLine("Build and deploy Dataverse server projects (`.dll` plugin assemblies and `.nupkg` dependent-assembly plugin packages) using DevKit's generated deployment scripts.");
            sb.AppendLine();
            sb.AppendLine("## Detected Server Projects");
            sb.AppendLine();

            if (ws.ServerProjects.Count > 0)
            {
                sb.AppendLine("| Project | Folder | Packaging | Full Deploy | Assembly-Only |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var s in ws.ServerProjects)
                {
                    var pkg = s.IsDependentAssembly ? "Dependent Assembly (`.nupkg`)" : "Standard (`.dll`)";
                    var full = s.HasDeployDebugBat ? "`deploy.debug.bat`" : "`devkit server`";
                    var only = s.HasDeployDebugOnlyBat ? "`deploy.debug.only.bat`" : "`devkit server -o`";
                    sb.AppendLine($"| `{s.Name}` | `{s.RelativeFolder}` | {pkg} | {full} | {only} |");
                }
            }
            else
            {
                sb.AppendLine("- No server `.csproj` was detected yet. Once scaffolded (`devkit new-project`), run `deploy.debug.bat` (or `deploy.debug.only.bat`) inside each server project folder.");
            }

            sb.AppendLine();
            sb.AppendLine("## Workflow");
            sb.AppendLine();
            sb.AppendLine("1. **Build `Debug` first** for each affected server project (use `dotnet build <project.csproj> -c Debug` for SDK-style projects, or Visual Studio MSBuild for legacy `.csproj`).");
            sb.AppendLine("2. **Choose deploy mode**:");
            sb.AppendLine("   - **Full registration (`deploy.debug.bat`)**: use when adding/changing `[CrmPluginRegistration(...)]` attributes, steps, images, or Custom APIs.");
            sb.AppendLine("   - **Assembly-only (`deploy.debug.only.bat`)**: use when only method bodies changed (faster, skips step/image reconciliation).");
            sb.AppendLine("3. **Run from inside the project folder**:");
            sb.AppendLine("   ```powershell");
            var exampleFolder = ws.ServerProjects.FirstOrDefault()?.RelativeFolder ?? "<ServerProjectFolder>";
            sb.AppendLine($"   Push-Location \"{exampleFolder}\"");
            sb.AppendLine("   try { .\\deploy.debug.bat } finally { Pop-Location }");
            sb.AppendLine("   ```");
            sb.AppendLine("4. **Shared-project fan-out**: If a shared `.shproj` or shared code project changed, rebuild and deploy **every** server project that imports or references it.");
            sb.AppendLine("5. Verify exit code `0` and report deployed assemblies/packages and any registration changes.");

            return new GeneratedSkillFile("devkit-deploy-server", sb.ToString());
        }

        internal static GeneratedSkillFile BuildDeployWebResourceSkill(DetectedWorkspace ws)
        {
            var wrFolder = ws.WebResourceProject?.RelativeFolder ?? "<WebResourceFolder>";
            var mergeScript = ws.WebResourceProject?.GenAndMergeScriptRelativePath ?? "scripts/gen-and-merge.ps1";
            var usesMerged = ws.WebResourceProject?.UsesMergedBundles == true;

            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("name: devkit-deploy-webresource");
            sb.AppendLine("description: Regenerate DevKit JS form/webapi files, optionally bundle/minify merged web resources, and deploy via deploy.debug.bat.");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("# DevKit Deploy WebResource");
            sb.AppendLine();
            sb.AppendLine("Regenerate DevKit client code after form/metadata changes and deploy WebResources from the detected WebResource project.");
            sb.AppendLine();
            sb.AppendLine("## Workspace Configuration");
            sb.AppendLine();
            sb.AppendLine($"- **WebResource folder**: `{wrFolder}`");
            sb.AppendLine($"- **Bundle mode**: {(usesMerged ? $"Merged bundles (uses `{mergeScript}` + `devkit tool nuglify`)" : "Individual JS files (`devkit generator` + `deploy.debug.bat`)")}");
            if (ws.WebResourceProfiles.Count > 0)
                sb.AppendLine($"- **Detected CLI profiles**: {string.Join(", ", ws.WebResourceProfiles.Select(p => $"`{p}`"))}");
            sb.AppendLine();
            sb.AppendLine("## Workflow");
            sb.AppendLine();
            if (usesMerged)
            {
                sb.AppendLine($"1. **Generate & merge bundles** using the parameterized `{mergeScript}` script (`devkit generator` + `devkit tool nuglify`):");
                sb.AppendLine("   ```powershell");
                sb.AppendLine($"   & \"{mergeScript}\" -Entities \"<entity1,entity2>\"");
                sb.AppendLine("   ```");
                sb.AppendLine($"   *(If `{mergeScript}` is not present yet, run `devkit generator` for changed entities and minify merged targets with `devkit tool nuglify --source <in.js> --destination <out.min.js>`.)*");
            }
            else
            {
                sb.AppendLine("1. **Regenerate form/WebAPI definitions** when Dataverse form XML or table columns changed:");
                sb.AppendLine("   ```powershell");
                sb.AppendLine($"   Push-Location \"{wrFolder}\"");
                sb.AppendLine("   try { devkit generator --json ..\\DynamicsCrm.DevKit.Cli.json --profile <ProfileName> } finally { Pop-Location }");
                sb.AppendLine("   ```");
            }
            sb.AppendLine($"2. **Deploy WebResources** from inside `{wrFolder}`:");
            sb.AppendLine("   ```powershell");
            sb.AppendLine($"   Push-Location \"{wrFolder}\"");
            sb.AppendLine("   try { .\\deploy.debug.bat } finally { Pop-Location }");
            sb.AppendLine("   ```");
            sb.AppendLine("3. Verify exit code `0` and confirm changed web resources were uploaded and published.");

            return new GeneratedSkillFile("devkit-deploy-webresource", sb.ToString());
        }

        internal static GeneratedSkillFile BuildDocumentsSkill(DetectedWorkspace ws)
        {
            var solution = string.IsNullOrWhiteSpace(ws.SolutionUniqueName) ? "<solution_unique_name>" : ws.SolutionUniqueName;
            var docsOut = ws.DocsRelativeFolder;
            var codeFolders = ws.ServerProjects.Count > 0
                ? string.Join(";", ws.ServerProjects.Select(s => s.BinDebugRelativePath.Replace('/', '\\')))
                : "<ServerProject>\\bin\\Debug";

            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("name: devkit-documents");
            sb.AppendLine("description: Build Debug server projects and regenerate Dataverse solution and code Markdown documentation via devkit tool doc.");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("# DevKit Documents");
            sb.AppendLine();
            sb.AppendLine("Generate unified Dataverse solution metadata + `[DocumentMethod]` server code documentation in Markdown.");
            sb.AppendLine();
            sb.AppendLine("## Workflow");
            sb.AppendLine();
            sb.AppendLine("1. **Build detected Server projects (`Debug`)** so compiled assemblies are up to date:");
            if (ws.ServerProjects.Count > 0)
            {
                foreach (var s in ws.ServerProjects)
                    sb.AppendLine($"   - `{s.CsprojRelativePath}` -> `{s.BinDebugRelativePath}`");
            }
            else
            {
                sb.AppendLine("   - Build each Server `.csproj` in `Debug` configuration.");
            }
            sb.AppendLine("2. **Run `devkit tool doc`** from the repository root:");
            sb.AppendLine("   ```powershell");
            sb.AppendLine($"   devkit tool doc --solutions \"{solution}\" --out \"{docsOut}\" --code-folders \"{codeFolders}\" --plain");
            sb.AppendLine("   ```");
            sb.AppendLine("3. Verify exit code `0` and report generated Markdown files under `" + docsOut + "`.");

            return new GeneratedSkillFile("devkit-documents", sb.ToString());
        }

        internal static GeneratedSkillFile BuildSolutionPackagerSkill(DetectedWorkspace ws)
        {
            var spFolder = ws.SolutionPackagerProject?.RelativeFolder ?? "<SolutionPackagerFolder>";

            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("name: devkit-solution-packager");
            sb.AppendLine("description: Extract or pack Dataverse solutions using Extract-Both.bat or Pack-Both.bat from inside the SolutionPackager folder.");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("# DevKit Solution Packager");
            sb.AppendLine();
            sb.AppendLine("Export/extract or pack Dataverse solutions using the SolutionPackager batch scripts.");
            sb.AppendLine();
            sb.AppendLine("## Rules");
            sb.AppendLine();
            sb.AppendLine($"- **ALWAYS** change working directory into `{spFolder}` before executing `Extract-Both.bat` or `Pack-Both.bat` — **never** run them from the repository root (relative paths in the `.bat` scripts depend on the folder CWD).");
            if (ws.SolutionPackagerProfiles.Count > 0)
                sb.AppendLine($"- Detected `solutionpackagers` CLI profiles: {string.Join(", ", ws.SolutionPackagerProfiles.Select(p => $"`{p}`"))}.");
            sb.AppendLine();
            sb.AppendLine("## Commands");
            sb.AppendLine();
            sb.AppendLine("### Extract from Dataverse");
            sb.AppendLine("```powershell");
            sb.AppendLine($"Push-Location \"{spFolder}\"");
            sb.AppendLine("try { .\\Extract-Both.bat } finally { Pop-Location }");
            sb.AppendLine("```");
            sb.AppendLine();
            sb.AppendLine("### Pack local solution files");
            sb.AppendLine("```powershell");
            sb.AppendLine($"Push-Location \"{spFolder}\"");
            sb.AppendLine("try { .\\Pack-Both.bat } finally { Pop-Location }");
            sb.AppendLine("```");

            return new GeneratedSkillFile("devkit-solution-packager", sb.ToString());
        }

        internal static GeneratedSkillFile BuildUnitTestSkill(DetectedWorkspace ws)
        {
            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("name: devkit-unit-test");
            sb.AppendLine("description: Run detected C#, JS WebResource, and PCF unit test suites with code coverage and output a structured pass/fail and coverage summary.");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("# DevKit Unit Tests");
            sb.AppendLine();
            sb.AppendLine("Run the repository's automated test suites and collect line/branch coverage.");
            sb.AppendLine();
            sb.AppendLine("## Detected Test Suites");
            sb.AppendLine();

            if (ws.CSharpTestProjects.Count > 0)
            {
                sb.AppendLine("### C# Unit Tests (`dotnet build` + `dotnet-coverage` + `reportgenerator`)");
                foreach (var t in ws.CSharpTestProjects)
                {
                    sb.AppendLine($"- `{t.CsprojRelativePath}`" + (t.IsDataverseTest ? " (DataverseTest / FakeXrmEasy)" : ""));
                }
                sb.AppendLine("```powershell");
                foreach (var t in ws.CSharpTestProjects)
                {
                    sb.AppendLine($"dotnet build \"{t.CsprojRelativePath}\" -c Debug");
                    sb.AppendLine($"dotnet-coverage collect \"dotnet test '{t.CsprojRelativePath}' --no-build\" -f xml -o \"TestResults/{t.Name}.coverage.xml\"");
                }
                sb.AppendLine("reportgenerator -reports:\"TestResults/*.coverage.xml\" -targetdir:\"TestResults/CoverageReport\" -reporttypes:\"Html;TextSummary\"");
                sb.AppendLine("```");
                sb.AppendLine();
            }

            if (ws.JsTestProjects.Count > 0)
            {
                sb.AppendLine("### JS WebResource Tests");
                foreach (var js in ws.JsTestProjects)
                {
                    var cmd = js.HasTestCovScript ? "npm run test:cov" : "npm test";
                    sb.AppendLine($"- `{js.RelativeFolder}`: `{cmd}`");
                }
                sb.AppendLine("```powershell");
                foreach (var js in ws.JsTestProjects)
                {
                    var cmd = js.HasTestCovScript ? "npm run test:cov" : "npm test";
                    sb.AppendLine($"Push-Location \"{js.RelativeFolder}\"; try {{ {cmd} }} finally {{ Pop-Location }}");
                }
                sb.AppendLine("```");
                sb.AppendLine();
            }

            if (ws.PcfProjects.Count > 0)
            {
                sb.AppendLine("### PCF Control Tests (Jest text-only coverage)");
                foreach (var pcf in ws.PcfProjects)
                    sb.AppendLine($"- `{pcf.RelativeFolder}`: `npx jest --coverage --coverageReporters=text`");
                sb.AppendLine();
            }

            if (ws.CSharpTestProjects.Count == 0 && ws.JsTestProjects.Count == 0 && ws.PcfProjects.Count == 0)
            {
                sb.AppendLine("- No test projects were auto-detected yet. Run `dotnet test` / `dotnet-coverage` + `reportgenerator` for C# projects, `npm run test:cov` for JS WebResource suites, and `npx jest --coverage --coverageReporters=text` for PCF controls.");
                sb.AppendLine();
            }

            sb.AppendLine("## Reporting");
            sb.AppendLine();
            sb.AppendLine("Report a concise table with Suite, Pass/Fail counts, Line %, Branch %, and any failing test names.");

            return new GeneratedSkillFile("devkit-unit-test", sb.ToString());
        }

        internal static GeneratedSkillFile BuildDeployPcfSkill(DetectedWorkspace ws)
        {
            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("name: devkit-deploy-pcf");
            sb.AppendLine("description: Verify PAC auth profile (-CheckOnly), select PCF controls, and run lint -> test -> build -> pac pcf push.");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("# DevKit Deploy PCF");
            sb.AppendLine();
            sb.AppendLine("Validate the target PAC CLI profile and deploy one or more PCF custom controls.");
            sb.AppendLine();
            sb.AppendLine("## Detected PCF Controls");
            sb.AppendLine();
            if (ws.PcfProjects.Count > 0)
            {
                foreach (var p in ws.PcfProjects)
                    sb.AppendLine($"- `{p.Name}` (`{p.RelativeFolder}`)");
            }
            else
            {
                sb.AppendLine("- No PCF controls detected yet (folders containing `ControlManifest.Input.xml` and `package.json`).");
            }

            var prefix = string.IsNullOrWhiteSpace(ws.PublisherPrefix) ? "<publisher_prefix>" : ws.PublisherPrefix;
            sb.AppendLine();
            sb.AppendLine("## Workflow");
            sb.AppendLine();
            sb.AppendLine("1. **Verify PAC auth profile first** (`-CheckOnly` / `pac auth list` — confirm active org URL matches target environment before pushing).");
            sb.AppendLine("2. **Select target PCF control(s)** (one control or all changed controls when multiple exist).");
            sb.AppendLine("3. For each selected control folder, run sequentially (fail-fast):");
            sb.AppendLine("   ```powershell");
            sb.AppendLine("   npm run lint   # if defined in package.json");
            sb.AppendLine("   npm test       # if defined in package.json");
            sb.AppendLine("   npm run build");
            sb.AppendLine($"   pac pcf push --publisher-prefix {prefix}");
            sb.AppendLine("   ```");
            sb.AppendLine("4. Report per-control status (Lint / Test / Build / Push).");

            return new GeneratedSkillFile("devkit-deploy-pcf", sb.ToString());
        }

        internal static GeneratedSkillFile BuildSyncSkill(DetectedWorkspace ws, IReadOnlyList<string> enabledSkillNames)
        {
            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine("name: devkit-sync");
            sb.AppendLine("description: Sequential fail-fast orchestrator over DevKit deploy/extract/docs skills with smart-skip based on git status.");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine("# DevKit Sync Orchestrator");
            sb.AppendLine();
            sb.AppendLine("Synchronize local changes with Dataverse in a deterministic, fail-fast sequence, skipping unaffected steps based on `git status --short --untracked-files=all`.");
            sb.AppendLine();
            sb.AppendLine("## Steps");
            sb.AppendLine();
            sb.AppendLine("1. Run `git status --short --untracked-files=all` to inspect changed files.");
            sb.AppendLine("2. Execute applicable generated skills sequentially (stop immediately on first non-zero exit):");

            var orderedCandidates = new (string Name, string Trigger)[]
            {
                ("devkit-deploy-server", "Run when any C# Server or Shared project file changed."),
                ("devkit-deploy-webresource", "Run when any WebResource JS/TS/HTML/CSS file or entity form changed."),
                ("devkit-deploy-pcf", "Run when any PCF control folder changed."),
                ("devkit-solution-packager", "Run `Extract-Both.bat` when Dataverse metadata/customizations changed."),
                ("devkit-documents", "Run when Dataverse metadata or `[DocumentMethod]` server code changed.")
            };

            var stepNum = 1;
            foreach (var (name, trigger) in orderedCandidates)
            {
                if (!enabledSkillNames.Contains(name, StringComparer.OrdinalIgnoreCase))
                    continue;
                sb.AppendLine($"   {stepNum++}. `{name}` — {trigger}");
            }

            if (stepNum == 1)
            {
                sb.AppendLine("   - No component deploy/doc skills were enabled in this workspace yet. Add skills with `devkit ai init --skills all --update`.");
            }

            sb.AppendLine("3. Print a compact summary table (`Step | Status (Ran / Skipped / Failed) | Notes`).");

            return new GeneratedSkillFile("devkit-sync", sb.ToString());
        }

        internal static GeneratedSkillFile BuildCommitSkill()
        {
            return new GeneratedSkillFile(
                "devkit-commit",
                """
                ---
                name: devkit-commit
                description: Safe local-only Git commit workflow using explicit file paths, protected-branch guard, secret check, and temp commit message file.
                ---

                # DevKit Commit (Local Only)

                Prepare and create a clean local Git commit without ever pushing unless the user explicitly asks.

                ## Rules
                1. **Protected branch guard**: Check `git branch --show-current`. Warn and confirm before committing directly on `main`, `master`, or `release/*`.
                2. **Inspect everything**: Run `git status --short --untracked-files=all` and review staged/unstaged diffs.
                3. **Never stage secrets or `.env`**: Reject `.env`, `*.pfx`, `*.key`, credentials, or local secret files.
                4. **Explicit paths only**: Never use `git add .` or `git add -A`. Always stage explicit file paths (`git add -- <path1> <path2>`).
                5. **Commit message file**: Write the Conventional Commit message (`<type>(<scope>): <imperative subject <= 72 chars>`) to `$env:TEMP\devkit-commit-msg.txt` and run:
                   ```powershell
                   git commit -F "$env:TEMP\devkit-commit-msg.txt"
                   ```
                6. **Local only**: Never run `git push` unless the user explicitly requests a push.
                7. Verify with `git show --stat HEAD` and `git status --short`.
                """);
        }
    }
}
