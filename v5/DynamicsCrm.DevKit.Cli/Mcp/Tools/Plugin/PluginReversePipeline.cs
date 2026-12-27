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
        string? Attributes,
        string? MessagePropertyName = null);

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
        IReadOnlyList<PluginStepImageSpec> Images,
        bool HasSecureConfiguration = false,
        Guid? SecureConfigurationId = null,
        Guid? ImpersonatingUserId = null,
        string? ImpersonatingUserName = null,
        IReadOnlyList<string>? ManualReviewNotes = null);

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
    /// Extracts Dataverse Plugin Assemblies (Database/Normal) and Plugin Packages (FileStore / packageid .nupkg),
    /// matches every plugintype to its sdkmessageprocessingstep &amp; sdkmessageprocessingstepimage graph
    /// (scoped to solutioncomponent type=92 when provided), and generates exact DevKit CLI scaffold commands
    /// + [CrmPluginRegistration] attributes without leaking secure config secrets.
    /// </summary>
    internal static class PluginReversePipeline
    {
        public const int SourceTypeDatabase = 0;
        public const int SourceTypeDisk = 1;
        public const int SourceTypeNormal = 2;
        public const int SourceTypeAzureWebApp = 3;
        public const int SourceTypeFileStore = 4;
        public const int SdkMessageProcessingStepComponentType = 92;
        public const int MaxUnpackedDllBytes = 50 * 1024 * 1024; // 50 MB safety cap (P2-07)

        /// <summary>
        /// Loads the exact set of SdkMessageProcessingStep IDs (componenttype=92) belonging to a solution.
        /// Returns an empty set (non-null) when the solution owns zero steps so callers distinguish
        /// "no filter" (null) from "solution owns 0 steps" (empty set).
        /// </summary>
        public static HashSet<Guid> LoadSolutionStepIds(IOrganizationService orgService, Guid solutionId)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (solutionId == Guid.Empty)
                throw new ArgumentException("solutionId cannot be empty.", nameof(solutionId));

            var query = new QueryExpression("solutioncomponent")
            {
                NoLock = true,
                ColumnSet = new ColumnSet("objectid"),
                PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 },
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("solutionid", ConditionOperator.Equal, solutionId),
                        new ConditionExpression("componenttype", ConditionOperator.Equal, SdkMessageProcessingStepComponentType)
                    }
                }
            };

            var ids = new HashSet<Guid>();
            while (true)
            {
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                {
                    foreach (var row in page.Entities)
                    {
                        var objId = row.GetAttributeValue<Guid>("objectid");
                        if (objId != Guid.Empty)
                            ids.Add(objId);
                    }
                }
                if (page == null || !page.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return ids;
        }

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
            var sourceType = assembly.GetAttributeValue<OptionSetValue>("sourcetype")?.Value ?? SourceTypeDatabase;
            var isolationMode = assembly.GetAttributeValue<OptionSetValue>("isolationmode")?.Value ?? 2;
            var packageRef = assembly.GetAttributeValue<EntityReference>("packageid");

            // P1-03: Distinguish storage (SourceType: 0=Database, 2=Normal, 4=FileStore) from package association (packageid).
            var hasPackageRef = packageRef != null && packageRef.Id != Guid.Empty;
            var isPackage = hasPackageRef || sourceType == SourceTypeFileStore;

            byte[] primaryDllBytes;
            string primaryDllFileName;
            byte[]? nupkgBytes = null;
            IReadOnlyList<NugetDependency> nugetDeps = [];

            if (isPackage)
            {
                if (!hasPackageRef)
                    throw new InvalidOperationException(
                        $"PluginAssembly '{name}' has sourcetype={sourceType} (FileStore/Package) but is missing packageid reference.");

                var pkg = orgService.Retrieve("pluginpackage", packageRef!.Id, new ColumnSet("pluginpackageid", "name", "content", "version"))
                    ?? throw new InvalidOperationException($"Referenced pluginpackage '{packageRef.Id:D}' for assembly '{name}' was not found.");
                var pkgBase64 = pkg.GetAttributeValue<string>("content") ?? "";
                if (string.IsNullOrWhiteSpace(pkgBase64))
                    throw new InvalidOperationException($"PluginPackage '{packageRef.Id:D}' for assembly '{name}' has empty content.");

                nupkgBytes = Convert.FromBase64String(pkgBase64);
                var unpacked = UnpackNupkg(nupkgBytes, name);
                primaryDllBytes = unpacked.PrimaryDllBytes;
                primaryDllFileName = unpacked.PrimaryDllFileName;
                nugetDeps = unpacked.Dependencies;
            }
            else
            {
                var dllBase64 = assembly.GetAttributeValue<string>("content") ?? "";
                if (string.IsNullOrWhiteSpace(dllBase64))
                    throw new InvalidOperationException($"PluginAssembly '{name}' ({pluginAssemblyId:D}) has empty binary content.");
                primaryDllBytes = Convert.FromBase64String(dllBase64);
                primaryDllFileName = $"{SanitizeArtifactFileName(name)}.dll";
            }

            var types = LoadPluginTypesWithSteps(orgService, pluginAssemblyId, allowedStepIds);

            return new PluginExtractResult(
                AssemblyId: pluginAssemblyId,
                Name: name,
                Version: version,
                SourceType: sourceType,
                IsPackage: isPackage,
                IsolationMode: isolationMode,
                PrimaryDllBytes: primaryDllBytes,
                PrimaryDllFileName: primaryDllFileName,
                NupkgBytes: nupkgBytes,
                NugetDependencies: nugetDeps,
                Types: types);
        }

        /// <summary>
        /// Pure-C# extraction of a Dataverse Plugin Package (.nupkg ZIP):
        /// parses .nuspec &lt;dependency&gt; elements and extracts the primary plugin .dll from lib/
        /// with ambiguity detection (P1-03) and decompressed size limit (P2-07).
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
                // R2-11: Cap .nuspec decompressed size (5 MB) before XML parsing
                var nuspecBytes = ReadEntryWithCap(nuspecEntry, 5 * 1024 * 1024);
                using var ms = new MemoryStream(nuspecBytes, writable: false);
                var doc = XDocument.Load(ms);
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

            // R2-09: Never silently return an empty DLL when the package contains 0 DLLs under lib/
            if (libDlls.Count == 0)
                throw new InvalidOperationException(
                    $"Plugin package for '{expectedAssemblyName ?? "(unknown)"}' contains no DLL entries under lib/.");

            ZipArchiveEntry? primaryDll = null;
            if (!string.IsNullOrWhiteSpace(expectedAssemblyName))
            {
                var matched = libDlls
                    .Where(e => string.Equals(Path.GetFileNameWithoutExtension(e.Name), expectedAssemblyName.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (matched.Count == 1)
                {
                    primaryDll = matched[0];
                }
                else if (matched.Count > 1)
                {
                    // R2-09: Deterministic TFM preference for Dataverse plug-ins (net462 -> net472 -> net48 -> netstandard2.0 -> net46)
                    primaryDll = SelectPreferredTfmEntry(matched);
                    if (primaryDll == null)
                    {
                        var names = string.Join(", ", matched.Select(d => d.FullName));
                        throw new InvalidOperationException(
                            $"Ambiguous multi-TFM plugin package: multiple '{expectedAssemblyName}' DLLs found ({names}) with no preferred Dataverse target framework.");
                    }
                }
            }

            if (primaryDll == null)
            {
                if (libDlls.Count == 1)
                {
                    primaryDll = libDlls[0];
                }
                else
                {
                    var names = string.Join(", ", libDlls.Select(d => d.FullName));
                    throw new InvalidOperationException(
                        $"Ambiguous plugin package: {libDlls.Count} DLLs found under lib/ ({names}) and none matched expected assembly '{expectedAssemblyName ?? "(none)"}'.");
                }
            }

            var safeFileName = SanitizeArtifactFileName(Path.GetFileName(primaryDll.Name));
            var dllBytes = ReadEntryWithCap(primaryDll, MaxUnpackedDllBytes);
            return (dllBytes, safeFileName, deps);
        }

        private static readonly string[] PreferredPluginTfms = ["net462", "net472", "net48", "netstandard2.0", "net46"];

        private static ZipArchiveEntry? SelectPreferredTfmEntry(List<ZipArchiveEntry> candidates)
        {
            foreach (var tfm in PreferredPluginTfms)
            {
                var matches = candidates.Where(e =>
                {
                    var parts = e.FullName.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                    return parts.Length >= 3 &&
                           string.Equals(parts[0], "lib", StringComparison.OrdinalIgnoreCase) &&
                           string.Equals(parts[1], tfm, StringComparison.OrdinalIgnoreCase);
                }).ToList();
                if (matches.Count == 1)
                    return matches[0];
            }
            return null;
        }

        public static PluginScaffoldPlan GenerateScaffoldPlan(
            PluginExtractResult extracted,
            string solutionPath,
            string outputDirectory)
        {
            ArgumentNullException.ThrowIfNull(extracted);

            var projectType = extracted.IsPackage ? "Package" : "Server";
            var projectName = extracted.Name;
            var projectCmd = $"devkit new-project --type {projectType} --name \"{projectName}\" --solution \"{solutionPath}\" --out \"{outputDirectory}\"";

            var itemCommands = new List<string>();
            var attrsByType = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var type in extracted.Types)
            {
                if (type.IsWorkflowActivity)
                {
                    // P1-04: Always include --project so non-interactive devkit new-item succeeds
                    itemCommands.Add($"devkit new-item --type Workflow --name \"{type.ShortClassName}\" --project \"{projectName}\"");
                    var groupName = string.IsNullOrWhiteSpace(type.WorkflowActivityGroupName) ? projectName : type.WorkflowActivityGroupName!;
                    attrsByType[type.TypeName] =
                    [
                        $"[CrmPluginRegistration(\"{EscapeCSharp(type.ShortClassName)}\", \"{EscapeCSharp(type.ShortClassName)}\", \"\", \"{EscapeCSharp(groupName)}\", IsolationModeEnum.Sandbox)]"
                    ];
                    continue;
                }

                var attrs = new List<string>();
                foreach (var step in type.Steps)
                {
                    // R2-09: Skip CLI command and [CrmPluginRegistration] for unrecognized stages (TaskNewItem rejects non-standard stages)
                    if (step.Stage is not (10 or 20 or 40))
                        continue;

                    // P1-04: Always include --project matching NewItemCommandArgs.Project
                    itemCommands.Add(
                        $"devkit new-item --type Plugin --name \"{type.ShortClassName}\" --project \"{projectName}\" --entity \"{step.PrimaryEntity}\" --message \"{step.MessageName}\" --stage {step.StageName} --execution {step.ExecutionModeName} --order {step.Rank}");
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
            if (string.IsNullOrWhiteSpace(workspaceDirectory))
                throw new ArgumentException("workspaceDirectory is required.", nameof(workspaceDirectory));

            var canonicalRoot = Path.GetFullPath(workspaceDirectory);
            Directory.CreateDirectory(canonicalRoot);

            var safeDllName = SanitizeArtifactFileName(extracted.PrimaryDllFileName);
            var safeAsmName = SanitizeArtifactFileName(extracted.Name);

            if (extracted.PrimaryDllBytes.Length > 0)
            {
                if (extracted.PrimaryDllBytes.Length > MaxUnpackedDllBytes)
                    throw new InvalidOperationException($"Primary DLL '{safeDllName}' exceeds max allowed size ({MaxUnpackedDllBytes} bytes).");
                File.WriteAllBytes(ResolveCanonicalChildPath(canonicalRoot, safeDllName), extracted.PrimaryDllBytes);
            }

            if (extracted.NupkgBytes is { Length: > 0 })
            {
                if (extracted.NupkgBytes.Length > MaxUnpackedDllBytes)
                    throw new InvalidOperationException($"Plugin package '{safeAsmName}.nupkg' exceeds max allowed size ({MaxUnpackedDllBytes} bytes).");
                File.WriteAllBytes(ResolveCanonicalChildPath(canonicalRoot, $"{safeAsmName}.nupkg"), extracted.NupkgBytes);
            }

            var plan = GenerateScaffoldPlan(extracted, solutionPath, canonicalRoot);
            var planJsonPath = ResolveCanonicalChildPath(canonicalRoot, "registration-plan.json");
            File.WriteAllText(planJsonPath, JsonSerializer.Serialize(new
            {
                extracted.AssemblyId,
                extracted.Name,
                extracted.Version,
                extracted.SourceType,
                extracted.IsPackage,
                PrimaryDllFileName = safeDllName,
                extracted.NugetDependencies,
                extracted.Types,
                plan
            }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

            var md = new StringBuilder();
            md.AppendLine($"# Plugin Reverse Plan — `{extracted.Name}`");
            md.AppendLine();
            md.AppendLine($"- **Source Type:** {(extracted.IsPackage ? $"Plugin Package (.nupkg, sourcetype={extracted.SourceType})" : $"Plugin Assembly (.dll, sourcetype={extracted.SourceType})")}");
            md.AppendLine($"- **Primary DLL:** `{safeDllName}` ({extracted.PrimaryDllBytes.Length} bytes)");
            md.AppendLine($"- **Types:** {extracted.Types.Count}");
            if (extracted.NugetDependencies.Count > 0)
                md.AppendLine($"- **NuGet Dependencies (.nuspec):** {string.Join(", ", extracted.NugetDependencies.Select(d => $"{d.Id} ({d.Version})"))}");
            md.AppendLine();
            md.AppendLine("## Steps");
            md.AppendLine($"1. Decompile: `ilspycmd -p -o decompiled \"{safeDllName}\"`");
            md.AppendLine($"2. Scaffold project: `{plan.ProjectCommand}`");
            if (plan.ItemCommands.Count > 0)
            {
                md.AppendLine("3. Scaffold items:");
                foreach (var cmd in plan.ItemCommands)
                    md.AppendLine($"   - `{cmd}`");
            }
            md.AppendLine("4. Copy decompiled logic + `[CrmPluginRegistration]` attributes, run `SmartGuidScanner`, re-sign with a new `.snk` key, `dotnet build`, and deploy with `devkit server`.");

            var reviewNotes = extracted.Types
                .SelectMany(t => t.Steps)
                .SelectMany(s => (s.ManualReviewNotes ?? []).Select(n => $"- `{s.Name}`: {n}"))
                .ToList();
            if (reviewNotes.Count > 0)
            {
                md.AppendLine();
                md.AppendLine("## Manual Review Required");
                foreach (var note in reviewNotes)
                    md.AppendLine(note);
            }

            var mdPath = ResolveCanonicalChildPath(canonicalRoot, "REA-PLUGIN-PLAN.md");
            File.WriteAllText(mdPath, md.ToString(), new UTF8Encoding(false));
            return mdPath;
        }

        internal static string SanitizeArtifactFileName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
                throw new ArgumentException("Artifact filename cannot be empty.", nameof(rawName));
            var trimmed = rawName.Trim();
            if (trimmed.Contains('/') || trimmed.Contains('\\') || trimmed.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(trimmed))
                throw new InvalidOperationException($"Unsafe artifact filename '{rawName}'.");
            return trimmed;
        }

        internal static string ResolveCanonicalChildPath(string canonicalRoot, string fileName)
        {
            var safe = SanitizeArtifactFileName(fileName);
            var full = Path.GetFullPath(Path.Combine(canonicalRoot, safe));
            var prefix = canonicalRoot.EndsWith(Path.DirectorySeparatorChar)
                ? canonicalRoot
                : canonicalRoot + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Path '{full}' escapes workspace root '{canonicalRoot}'.");
            return full;
        }

        private static byte[] ReadEntryWithCap(ZipArchiveEntry entry, int maxBytes)
        {
            using var stream = entry.Open();
            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > maxBytes)
                    throw new InvalidOperationException($"Unpacked ZIP entry '{entry.FullName}' exceeds maximum allowed size ({maxBytes} bytes).");
                ms.Write(buffer, 0, read);
            }
            return ms.ToArray();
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
            var typeEntities = RetrieveAllPagesWithDedupe(orgService, typeQuery);
            if (typeEntities.Count == 0)
                return [];

            var typeIds = typeEntities.Select(t => (object)t.Id).ToArray();
            var stepQuery = new QueryExpression("sdkmessageprocessingstep")
            {
                NoLock = true,
                ColumnSet = new ColumnSet(
                    "sdkmessageprocessingstepid", "plugintypeid", "name", "stage", "mode",
                    "rank", "filteringattributes", "configuration", "statecode",
                    "sdkmessageid", "sdkmessagefilterid",
                    "sdkmessageprocessingstepsecureconfigid", "impersonatinguserid"),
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

            var allStepEntities = RetrieveAllPagesWithDedupe(orgService, stepQuery);
            var stepEntities = allowedStepIds != null
                ? allStepEntities.Where(s => allowedStepIds.Contains(s.Id)).ToList()
                : allStepEntities;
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

                var secureConfigRef = s.GetAttributeValue<EntityReference>("sdkmessageprocessingstepsecureconfigid");
                var impersonatingRef = s.GetAttributeValue<EntityReference>("impersonatinguserid");
                var reviewNotes = new List<string>();

                var stageName = MapStageName(stage, out var isKnownStage);
                if (!isKnownStage)
                    reviewNotes.Add($"Unrecognized stage value ({stage}); verify pipeline stage manually before registration.");
                if (secureConfigRef != null && secureConfigRef.Id != Guid.Empty)
                    reviewNotes.Add($"Step has Secure Configuration ({secureConfigRef.Id:D}); secret value is intentionally omitted and must be re-entered manually on target.");
                if (impersonatingRef != null && impersonatingRef.Id != Guid.Empty)
                    reviewNotes.Add($"Step impersonates user '{impersonatingRef.Name ?? impersonatingRef.Id.ToString("D")}'; re-map impersonating user on target.");

                var spec = new PluginStepSpec(
                    StepId: s.Id,
                    Name: s.GetAttributeValue<string>("name") ?? $"{messageName} of {primaryEntity}",
                    MessageName: messageName,
                    PrimaryEntity: primaryEntity,
                    SecondaryEntity: secondaryEntity,
                    Stage: stage,
                    StageName: stageName,
                    Mode: mode,
                    ExecutionModeName: mode == 1 ? "Asynchronous" : "Synchronous",
                    Rank: s.GetAttributeValue<int?>("rank") ?? 1,
                    FilteringAttributes: s.GetAttributeValue<string>("filteringattributes"),
                    UnsecureConfiguration: s.GetAttributeValue<string>("configuration"),
                    StateCode: s.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0,
                    Images: imagesByStep.TryGetValue(s.Id, out var imgs) ? imgs : [],
                    HasSecureConfiguration: secureConfigRef != null && secureConfigRef.Id != Guid.Empty,
                    SecureConfigurationId: secureConfigRef?.Id,
                    ImpersonatingUserId: impersonatingRef?.Id,
                    ImpersonatingUserName: impersonatingRef?.Name,
                    ManualReviewNotes: reviewNotes.Count > 0 ? reviewNotes : null);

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
                ColumnSet = new ColumnSet(
                    "sdkmessageprocessingstepimageid", "sdkmessageprocessingstepid",
                    "name", "entityalias", "imagetype", "attributes", "messagepropertyname"),
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("sdkmessageprocessingstepid", ConditionOperator.In, stepIds.Cast<object>().ToArray()) }
                }
            };

            var images = RetrieveAllPagesWithDedupe(orgService, imgQuery);
            if (images.Count == 0) return result;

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
                    Attributes: img.GetAttributeValue<string>("attributes"),
                    MessagePropertyName: img.GetAttributeValue<string>("messagepropertyname"));

                if (!result.TryGetValue(stepId, out var list))
                {
                    list = [];
                    result[stepId] = list;
                }
                list.Add(spec);
            }

            return result;
        }

        private static List<Entity> RetrieveAllPagesWithDedupe(IOrganizationService orgService, QueryExpression query)
        {
            var all = new List<Entity>();
            var seen = new HashSet<Guid>();
            query.PageInfo = new PagingInfo { PageNumber = 1, Count = 5000 };

            while (true)
            {
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities is { Count: > 0 })
                {
                    foreach (var row in page.Entities)
                    {
                        if (row.Id == Guid.Empty || seen.Add(row.Id))
                            all.Add(row);
                    }
                }
                if (page == null || !page.MoreRecords)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            return all;
        }

        private static string MapStageName(int stage, out bool isKnown)
        {
            switch (stage)
            {
                case 10: isKnown = true; return "PreValidation";
                case 20: isKnown = true; return "PreOperation";
                case 40: isKnown = true; return "PostOperation";
                default: isKnown = false; return $"UnknownStage_{stage}";
            }
        }

        private static string EscapeCSharp(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n");
    }
}
