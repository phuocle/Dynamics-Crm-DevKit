#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Plugin
{
    internal sealed record NugetDependency(string Id, string Version);

    internal sealed record PluginStepImageSpec(
        Guid ImageId,
        string Name,
        string EntityAlias,
        int ImageType,
        string ImageTypeName,
        string? Attributes);

    internal sealed record PluginStepSpec(
        Guid StepId,
        string Name,
        string MessageName,
        string PrimaryEntity,
        string? SecondaryEntity,
        int Stage,
        string StageName,
        int Mode,
        string ExecutionModeName,
        int Rank,
        string? FilteringAttributes,
        string? UnsecureConfiguration,
        int StateCode,
        IReadOnlyList<PluginStepImageSpec> Images);

    internal sealed record PluginTypeRegistration(
        Guid PluginTypeId,
        string TypeName,
        string ShortClassName,
        bool IsWorkflowActivity,
        string? WorkflowActivityGroupName,
        IReadOnlyList<PluginStepSpec> Steps);

    internal sealed record PluginExtractResult(
        Guid AssemblyId,
        string Name,
        string? Version,
        int SourceType,
        bool IsPackage,
        int IsolationMode,
        byte[] PrimaryDllBytes,
        string PrimaryDllFileName,
        byte[]? NupkgBytes,
        IReadOnlyList<NugetDependency> NugetDependencies,
        IReadOnlyList<PluginTypeRegistration> Types);

    internal sealed record PluginScaffoldPlan(
        string ProjectCommand,
        IReadOnlyList<string> ItemCommands,
        IReadOnlyDictionary<string, IReadOnlyList<string>> RegistrationAttributesByType);

    /// <summary>
    /// Extracts legacy Plugin Assemblies (sourcetype=0, .dll) and modern Plugin Packages
    /// (sourcetype=2, .nupkg with .nuspec dependencies), matches plugintype.typename to
    /// sdkmessageprocessingstep + sdkmessageprocessingstepimage, and generates exact
    /// DevKit CLI scaffold commands (devkit new-project / devkit new-item) + [CrmPluginRegistration] attributes.
    /// </summary>
    internal static class PluginReversePipeline
    {
        public static PluginExtractResult ExtractAssembly(
            IOrganizationService orgService,
            Guid pluginAssemblyId,
            IReadOnlySet<Guid>? allowedStepIds = null)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (pluginAssemblyId == Guid.Empty)
                throw new ArgumentException("pluginAssemblyId cannot be empty.", nameof(pluginAssemblyId));

            var assembly = orgService.Retrieve(
                "pluginassembly",
                pluginAssemblyId,
                new ColumnSet("pluginassemblyid", "name", "version", "sourcetype", "isolationmode", "content", "packageid"))
                ?? throw new InvalidOperationException($"PluginAssembly '{pluginAssemblyId:D}' was not found.");

            var name = assembly.GetAttributeValue<string>("name")?.Trim() ?? pluginAssemblyId.ToString("D");
            var version = assembly.GetAttributeValue<string>("version");
            var sourceType = assembly.GetAttributeValue<OptionSetValue>("sourcetype")?.Value ?? 0;
            var isolationMode = assembly.GetAttributeValue<OptionSetValue>("isolationmode")?.Value ?? 2;
            var packageRef = assembly.GetAttributeValue<EntityReference>("packageid");

            byte[] primaryDllBytes;
            string primaryDllFileName;
            byte[]? nupkgBytes = null;
            IReadOnlyList<NugetDependency> nugetDeps = [];

            if (sourceType == 2 && packageRef != null && packageRef.Id != Guid.Empty)
            {
                var pkg = orgService.Retrieve("pluginpackage", packageRef.Id, new ColumnSet("pluginpackageid", "name", "content", "version"));
                var pkgBase64 = pkg?.GetAttributeValue<string>("content") ?? "";
                nupkgBytes = string.IsNullOrWhiteSpace(pkgBase64) ? [] : Convert.FromBase64String(pkgBase64);
                var unpacked = UnpackNupkg(nupkgBytes, name);
                primaryDllBytes = unpacked.PrimaryDllBytes;
                primaryDllFileName = unpacked.PrimaryDllFileName;
                nugetDeps = unpacked.Dependencies;
            }
            else
            {
                var dllBase64 = assembly.GetAttributeValue<string>("content") ?? "";
                primaryDllBytes = string.IsNullOrWhiteSpace(dllBase64) ? [] : Convert.FromBase64String(dllBase64);
                primaryDllFileName = $"{name}.dll";
            }

            var types = LoadPluginTypesWithSteps(orgService, pluginAssemblyId, allowedStepIds);

            return new PluginExtractResult(
                AssemblyId: pluginAssemblyId,
                Name: name,
                Version: version,
                SourceType: sourceType,
                IsPackage: sourceType == 2,
                IsolationMode: isolationMode,
                PrimaryDllBytes: primaryDllBytes,
                PrimaryDllFileName: primaryDllFileName,
                NupkgBytes: nupkgBytes,
                NugetDependencies: nugetDeps,
                Types: types);
        }

        /// <summary>
        /// Pure-C# extraction of a Dataverse Plugin Package (.nupkg ZIP):
        /// parses .nuspec &lt;dependency&gt; elements and extracts the primary plugin .dll from lib/.
        /// </summary>
        public static (byte[] PrimaryDllBytes, string PrimaryDllFileName, IReadOnlyList<NugetDependency> Dependencies) UnpackNupkg(
            byte[] nupkgBytes,
            string? expectedAssemblyName = null)
        {
            if (nupkgBytes == null || nupkgBytes.Length == 0)
                throw new ArgumentException("nupkgBytes cannot be empty.", nameof(nupkgBytes));

            using var archive = new ZipArchive(new MemoryStream(nupkgBytes), ZipArchiveMode.Read);
            var deps = new List<NugetDependency>();
            var seenDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var nuspecEntry = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
            if (nuspecEntry != null)
            {
                using var stream = nuspecEntry.Open();
                var doc = XDocument.Load(stream);
                foreach (var dep in doc.Descendants().Where(e => e.Name.LocalName == "dependency"))
                {
                    var id = dep.Attribute("id")?.Value?.Trim();
                    var ver = dep.Attribute("version")?.Value?.Trim() ?? "";
                    if (!string.IsNullOrWhiteSpace(id) && seenDeps.Add(id))
                        deps.Add(new NugetDependency(id, ver));
                }
            }

            var libDlls = archive.Entries
                .Where(e => e.FullName.Replace('\\', '/').StartsWith("lib/", StringComparison.OrdinalIgnoreCase) &&
                            e.FullName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .ToList();

            ZipArchiveEntry? primaryDll = null;
            if (!string.IsNullOrWhiteSpace(expectedAssemblyName))
            {
                primaryDll = libDlls.FirstOrDefault(e =>
                    string.Equals(Path.GetFileNameWithoutExtension(e.Name), expectedAssemblyName.Trim(), StringComparison.OrdinalIgnoreCase));
            }
            primaryDll ??= libDlls.FirstOrDefault();

            if (primaryDll == null)
                return ([], $"{expectedAssemblyName ?? "plugin"}.dll", deps);

            using var dllStream = primaryDll.Open();
            using var ms = new MemoryStream();
            dllStream.CopyTo(ms);
            return (ms.ToArray(), primaryDll.Name, deps);
        }

        public static PluginScaffoldPlan GenerateScaffoldPlan(
            PluginExtractResult extracted,
            string solutionPath,
            string outputDirectory)
        {
            ArgumentNullException.ThrowIfNull(extracted);

            var projectType = extracted.IsPackage ? "Package" : "Server";
            var projectCmd = $"devkit new-project --type {projectType} --name \"{extracted.Name}\" --solution \"{solutionPath}\" --out \"{outputDirectory}\"";

            var itemCommands = new List<string>();
            var attrsByType = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var type in extracted.Types)
            {
                if (type.IsWorkflowActivity)
                {
                    itemCommands.Add($"devkit new-item --type Workflow --name \"{type.ShortClassName}\"");
                    var groupName = string.IsNullOrWhiteSpace(type.WorkflowActivityGroupName) ? extracted.Name : type.WorkflowActivityGroupName!;
                    attrsByType[type.TypeName] =
                    [
                        $"[CrmPluginRegistration(\"{EscapeCSharp(type.ShortClassName)}\", \"{EscapeCSharp(type.ShortClassName)}\", \"\", \"{EscapeCSharp(groupName)}\", IsolationModeEnum.Sandbox)]"
                    ];
                    continue;
                }

                var attrs = new List<string>();
                foreach (var step in type.Steps)
                {
                    itemCommands.Add(
                        $"devkit new-item --type Plugin --name \"{type.ShortClassName}\" --entity \"{step.PrimaryEntity}\" --message \"{step.MessageName}\" --stage {step.StageName} --execution {step.ExecutionModeName} --order {step.Rank}");
                    attrs.Add(BuildCrmPluginRegistrationAttribute(step, extracted.IsolationMode));
                }

                if (attrs.Count > 0)
                    attrsByType[type.TypeName] = attrs;
            }

            return new PluginScaffoldPlan(projectCmd, itemCommands, attrsByType);
        }

        public static string BuildCrmPluginRegistrationAttribute(PluginStepSpec step, int isolationMode = 2)
        {
            var args = new List<string>
            {
                $"\"{EscapeCSharp(step.MessageName)}\"",
                $"\"{EscapeCSharp(step.PrimaryEntity)}\"",
                $"StageEnum.{step.StageName}",
                $"ExecutionModeEnum.{step.ExecutionModeName}",
                $"\"{EscapeCSharp(step.FilteringAttributes ?? "")}\"",
                $"\"{EscapeCSharp(step.Name)}\"",
                step.Rank.ToString(),
                isolationMode == 1 ? "IsolationModeEnum.None" : "IsolationModeEnum.Sandbox"
            };

            if (!string.IsNullOrWhiteSpace(step.UnsecureConfiguration))
                args.Add($"UnSecureConfiguration = \"{EscapeCSharp(step.UnsecureConfiguration!)}\"");

            if (step.StateCode == 1)
                args.Add("Action = PluginStepOperationEnum.Deactivate");

            for (var i = 0; i < Math.Min(step.Images.Count, 2); i++)
            {
                var img = step.Images[i];
                var idx = i + 1;
                args.Add($"Image{idx}Name = \"{EscapeCSharp(img.EntityAlias)}\"");
                args.Add($"Image{idx}Attributes = \"{EscapeCSharp(img.Attributes ?? "")}\"");
                args.Add($"Image{idx}Type = ImageTypeEnum.{img.ImageTypeName}");
            }

            return $"[CrmPluginRegistration({string.Join(", ", args)})]";
        }

        public static string SaveReverseWorkspace(
            PluginExtractResult extracted,
            string workspaceDirectory,
            string solutionPath)
        {
            ArgumentNullException.ThrowIfNull(extracted);
            Directory.CreateDirectory(workspaceDirectory);

            if (extracted.PrimaryDllBytes.Length > 0)
                File.WriteAllBytes(Path.Combine(workspaceDirectory, extracted.PrimaryDllFileName), extracted.PrimaryDllBytes);

            if (extracted.NupkgBytes is { Length: > 0 })
                File.WriteAllBytes(Path.Combine(workspaceDirectory, $"{extracted.Name}.nupkg"), extracted.NupkgBytes);

            var plan = GenerateScaffoldPlan(extracted, solutionPath, workspaceDirectory);
            var planJsonPath = Path.Combine(workspaceDirectory, "registration-plan.json");
            File.WriteAllText(planJsonPath, JsonSerializer.Serialize(new
            {
                extracted.AssemblyId,
                extracted.Name,
                extracted.Version,
                extracted.IsPackage,
                extracted.PrimaryDllFileName,
                extracted.NugetDependencies,
                extracted.Types,
                plan
            }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

            var md = new StringBuilder();
            md.AppendLine($"# Plugin Reverse Plan — `{extracted.Name}`");
            md.AppendLine();
            md.AppendLine($"- **Source Type:** {(extracted.IsPackage ? "Plugin Package (.nupkg)" : "Plugin Assembly (.dll)")}");
            md.AppendLine($"- **Primary DLL:** `{extracted.PrimaryDllFileName}` ({extracted.PrimaryDllBytes.Length} bytes)");
            md.AppendLine($"- **Types:** {extracted.Types.Count}");
            if (extracted.NugetDependencies.Count > 0)
                md.AppendLine($"- **NuGet Dependencies (.nuspec):** {string.Join(", ", extracted.NugetDependencies.Select(d => $"{d.Id} ({d.Version})"))}");
            md.AppendLine();
            md.AppendLine("## Steps");
            md.AppendLine($"1. Decompile: `ilspycmd -p -o decompiled \"{extracted.PrimaryDllFileName}\"`");
            md.AppendLine($"2. Scaffold project: `{plan.ProjectCommand}`");
            if (plan.ItemCommands.Count > 0)
            {
                md.AppendLine("3. Scaffold items:");
                foreach (var cmd in plan.ItemCommands)
                    md.AppendLine($"   - `{cmd}`");
            }
            md.AppendLine("4. Copy decompiled logic + `[CrmPluginRegistration]` attributes, run `SmartGuidScanner`, re-sign with a new `.snk` key, `dotnet build`, and deploy with `devkit server`.");

            var mdPath = Path.Combine(workspaceDirectory, "REA-PLUGIN-PLAN.md");
            File.WriteAllText(mdPath, md.ToString(), new UTF8Encoding(false));
            return mdPath;
        }

        private static List<PluginTypeRegistration> LoadPluginTypesWithSteps(
            IOrganizationService orgService,
            Guid assemblyId,
            IReadOnlySet<Guid>? allowedStepIds)
        {
            var typeQuery = new QueryExpression("plugintype")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("plugintypeid", "typename", "friendlyname", "isworkflowactivity", "workflowactivitygroupname"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("pluginassemblyid", ConditionOperator.Equal, assemblyId) }
                }
            };
            var typeEntities = orgService.RetrieveMultiple(typeQuery)?.Entities ?? new DataCollection<Entity>(0);
            if (typeEntities.Count == 0)
                return [];

            var typeIds = typeEntities.Select(t => (object)t.Id).ToArray();
            var stepQuery = new QueryExpression("sdkmessageprocessingstep")
            {
                NoLock = true,
                ColumnSet = new ColumnSet(
                    "sdkmessageprocessingstepid", "plugintypeid", "name", "stage", "mode",
                    "rank", "filteringattributes", "configuration", "statecode", "sdkmessageid", "sdkmessagefilterid"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("plugintypeid", ConditionOperator.In, typeIds) }
                }
            };
            var msgLink = stepQuery.AddLink("sdkmessage", "sdkmessageid", "sdkmessageid", JoinOperator.LeftOuter);
            msgLink.Columns = new ColumnSet("name");
            msgLink.EntityAlias = "msg";

            var filterLink = stepQuery.AddLink("sdkmessagefilter", "sdkmessagefilterid", "sdkmessagefilterid", JoinOperator.LeftOuter);
            filterLink.Columns = new ColumnSet("primaryobjecttypecode", "secondaryobjecttypecode");
            filterLink.EntityAlias = "flt";

            var allStepEntities = orgService.RetrieveMultiple(stepQuery)?.Entities ?? new DataCollection<Entity>(0);
            var stepEntities = allowedStepIds != null
                ? allStepEntities.Where(s => allowedStepIds.Contains(s.Id)).ToList()
                : allStepEntities.ToList();
            var imagesByStep = LoadImagesByStep(orgService, stepEntities.Select(s => s.Id).ToArray());

            var stepsByType = new Dictionary<Guid, List<PluginStepSpec>>();
            foreach (var s in stepEntities)
            {
                var ptId = s.GetAttributeValue<EntityReference>("plugintypeid")?.Id ?? Guid.Empty;
                if (ptId == Guid.Empty) continue;

                var stage = s.GetAttributeValue<OptionSetValue>("stage")?.Value ?? 40;
                var mode = s.GetAttributeValue<OptionSetValue>("mode")?.Value ?? 0;
                var messageName = s.GetAttributeValue<AliasedValue>("msg.name")?.Value as string
                    ?? s.GetAttributeValue<EntityReference>("sdkmessageid")?.Name
                    ?? "Update";
                var primaryEntity = s.GetAttributeValue<AliasedValue>("flt.primaryobjecttypecode")?.Value as string ?? "none";
                var secondaryEntity = s.GetAttributeValue<AliasedValue>("flt.secondaryobjecttypecode")?.Value as string;

                var spec = new PluginStepSpec(
                    StepId: s.Id,
                    Name: s.GetAttributeValue<string>("name") ?? $"{messageName} of {primaryEntity}",
                    MessageName: messageName,
                    PrimaryEntity: primaryEntity,
                    SecondaryEntity: secondaryEntity,
                    Stage: stage,
                    StageName: MapStageName(stage),
                    Mode: mode,
                    ExecutionModeName: mode == 1 ? "Asynchronous" : "Synchronous",
                    Rank: s.GetAttributeValue<int?>("rank") ?? 1,
                    FilteringAttributes: s.GetAttributeValue<string>("filteringattributes"),
                    UnsecureConfiguration: s.GetAttributeValue<string>("configuration"),
                    StateCode: s.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0,
                    Images: imagesByStep.TryGetValue(s.Id, out var imgs) ? imgs : []);

                if (!stepsByType.TryGetValue(ptId, out var list))
                {
                    list = [];
                    stepsByType[ptId] = list;
                }
                list.Add(spec);
            }

            return typeEntities
                .Select(t =>
                {
                    var fullName = t.GetAttributeValue<string>("typename")?.Trim() ?? t.Id.ToString("D");
                    var shortName = fullName.Contains('.') ? fullName[(fullName.LastIndexOf('.') + 1)..] : fullName;
                    return new PluginTypeRegistration(
                        PluginTypeId: t.Id,
                        TypeName: fullName,
                        ShortClassName: shortName,
                        IsWorkflowActivity: t.GetAttributeValue<bool>("isworkflowactivity"),
                        WorkflowActivityGroupName: t.GetAttributeValue<string>("workflowactivitygroupname"),
                        Steps: stepsByType.TryGetValue(t.Id, out var list) ? list : []);
                })
                .OrderBy(t => t.TypeName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static Dictionary<Guid, List<PluginStepImageSpec>> LoadImagesByStep(IOrganizationService orgService, Guid[] stepIds)
        {
            var result = new Dictionary<Guid, List<PluginStepImageSpec>>();
            if (stepIds.Length == 0)
                return result;

            var imgQuery = new QueryExpression("sdkmessageprocessingstepimage")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("sdkmessageprocessingstepimageid", "sdkmessageprocessingstepid", "name", "entityalias", "imagetype", "attributes"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("sdkmessageprocessingstepid", ConditionOperator.In, stepIds.Cast<object>().ToArray()) }
                }
            };

            var images = orgService.RetrieveMultiple(imgQuery)?.Entities;
            if (images == null) return result;

            foreach (var img in images)
            {
                var stepId = img.GetAttributeValue<EntityReference>("sdkmessageprocessingstepid")?.Id ?? Guid.Empty;
                if (stepId == Guid.Empty) continue;

                var imgType = img.GetAttributeValue<OptionSetValue>("imagetype")?.Value ?? 0;
                var spec = new PluginStepImageSpec(
                    ImageId: img.Id,
                    Name: img.GetAttributeValue<string>("name") ?? "Image",
                    EntityAlias: img.GetAttributeValue<string>("entityalias") ?? "PreImage",
                    ImageType: imgType,
                    ImageTypeName: imgType switch { 0 => "PreImage", 1 => "PostImage", 2 => "Both", _ => "PreImage" },
                    Attributes: img.GetAttributeValue<string>("attributes"));

                if (!result.TryGetValue(stepId, out var list))
                {
                    list = [];
                    result[stepId] = list;
                }
                list.Add(spec);
            }

            return result;
        }

        private static string MapStageName(int stage) => stage switch
        {
            10 => "PreValidation",
            20 => "PreOperation",
            40 => "PostOperation",
            _ => "PostOperation"
        };

        private static string EscapeCSharp(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
    }
}
