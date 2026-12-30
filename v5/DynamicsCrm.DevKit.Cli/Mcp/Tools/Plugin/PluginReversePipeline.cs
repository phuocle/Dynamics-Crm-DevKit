#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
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

    internal sealed record ManagedIdentitySpec(
        Guid Id,
        string Name,
        Guid? TenantId,
        Guid? ApplicationId,
        string TargetType);

    internal sealed record CustomApiBindingSpec(
        Guid CustomApiId,
        string UniqueName,
        string BoundEntityLogicalName);

    internal sealed record DataProviderBindingSpec(
        Guid EntityDataProviderId,
        string DataSourceLogicalName,
        string EventName);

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
        IReadOnlyList<PluginStepSpec> Steps,
        IReadOnlyList<CustomApiBindingSpec>? CustomApis = null,
        IReadOnlyList<DataProviderBindingSpec>? DataProviderBindings = null);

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
        IReadOnlyList<PluginTypeRegistration> Types,
        ManagedIdentitySpec? ManagedIdentity = null);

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
                new ColumnSet("pluginassemblyid", "name", "version", "sourcetype", "isolationmode", "content", "packageid", "managedidentityid"))
                ?? throw new InvalidOperationException($"PluginAssembly '{pluginAssemblyId:D}' was not found.");

            var name = assembly.GetAttributeValue<string>("name")?.Trim() ?? pluginAssemblyId.ToString("D");
            var version = assembly.GetAttributeValue<string>("version");
            var sourceType = assembly.GetAttributeValue<OptionSetValue>("sourcetype")?.Value ?? SourceTypeDatabase;
            var isolationMode = assembly.GetAttributeValue<OptionSetValue>("isolationmode")?.Value ?? 2;
            var packageRef = assembly.GetAttributeValue<EntityReference>("packageid");
            var assemblyManagedIdentityRef = assembly.GetAttributeValue<EntityReference>("managedidentityid");

            // P1-03: Distinguish storage (SourceType: 0=Database, 2=Normal, 4=FileStore) from package association (packageid).
            var hasPackageRef = packageRef != null && packageRef.Id != Guid.Empty;
            var isPackage = hasPackageRef || sourceType == SourceTypeFileStore;

            byte[] primaryDllBytes;
            string primaryDllFileName;
            byte[]? nupkgBytes = null;
            IReadOnlyList<NugetDependency> nugetDeps = [];
            EntityReference? packageManagedIdentityRef = null;

            if (isPackage)
            {
                if (!hasPackageRef)
                    throw new InvalidOperationException(
                        $"PluginAssembly '{name}' has sourcetype={sourceType} (FileStore/Package) but is missing packageid reference.");

                nupkgBytes = ReadPluginPackageBytes(orgService, packageRef!.Id, name, out packageManagedIdentityRef);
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

            ManagedIdentitySpec? managedIdentity = null;
            if (packageManagedIdentityRef != null && packageManagedIdentityRef.Id != Guid.Empty)
                managedIdentity = TryResolveManagedIdentity(orgService, packageManagedIdentityRef, "package");
            else if (assemblyManagedIdentityRef != null && assemblyManagedIdentityRef.Id != Guid.Empty)
                managedIdentity = TryResolveManagedIdentity(orgService, assemblyManagedIdentityRef, "assembly");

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
                Types: types,
                ManagedIdentity: managedIdentity);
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

        /// <summary>
        /// Reads the .nupkg bytes for a Dataverse pluginpackage record.
        /// Prefers pluginpackage.content (base64); when null/empty, falls back to downloading the File
        /// attribute pluginpackage.package (and pluginpackage.fileid if populated) via
        /// InitializeFileBlocksDownloadRequest / DownloadBlockRequest.
        /// Throws with exact diagnostic details only when both content and file-stream download fail or return empty.
        /// </summary>
        internal static byte[] ReadPluginPackageBytes(IOrganizationService orgService, Guid packageId, string assemblyName) =>
            ReadPluginPackageBytes(orgService, packageId, assemblyName, out _);

        internal static byte[] ReadPluginPackageBytes(
            IOrganizationService orgService,
            Guid packageId,
            string assemblyName,
            out EntityReference? managedIdentityRef)
        {
            var pkg = orgService.Retrieve(
                "pluginpackage",
                packageId,
                new ColumnSet("pluginpackageid", "name", "content", "version", "package", "fileid", "managedidentityid"))
                ?? throw new InvalidOperationException($"Referenced pluginpackage '{packageId:D}' for assembly '{assemblyName}' was not found.");

            managedIdentityRef = pkg.GetAttributeValue<EntityReference>("managedidentityid");

            var diagnostics = new List<string>();
            var pkgBase64 = pkg.GetAttributeValue<string>("content") ?? "";
            if (!string.IsNullOrWhiteSpace(pkgBase64))
            {
                try
                {
                    var decoded = Convert.FromBase64String(pkgBase64);
                    if (decoded.Length > 0)
                        return decoded;
                    diagnostics.Add("pluginpackage.content decoded to 0 bytes");
                }
                catch (FormatException ex)
                {
                    diagnostics.Add($"pluginpackage.content is not valid Base64 ({ex.Message})");
                }
            }
            else
            {
                diagnostics.Add("pluginpackage.content is null/empty");
            }

            var targetRef = new EntityReference("pluginpackage", packageId);
            if (TryDownloadPackageFileAttribute(orgService, targetRef, "package", out var packageBytes, out var packageError))
                return packageBytes;
            diagnostics.Add($"File attribute 'package' download failed: {packageError}");

            var fileId = pkg.GetAttributeValue<Guid>("fileid");
            if (fileId != Guid.Empty)
            {
                if (TryDownloadPackageFileAttribute(orgService, targetRef, "fileid", out var fileIdBytes, out var fileIdError))
                    return fileIdBytes;
                diagnostics.Add($"File attribute 'fileid' download failed: {fileIdError}");
            }

            throw new InvalidOperationException(
                $"PluginPackage '{packageId:D}' for assembly '{assemblyName}' is unreadable: {string.Join("; ", diagnostics)}.");
        }

        private static ManagedIdentitySpec TryResolveManagedIdentity(
            IOrganizationService orgService,
            EntityReference miRef,
            string targetType)
        {
            var fallbackName = miRef.Name?.Trim() ?? "";
            try
            {
                var mi = orgService.Retrieve(
                    "managedidentity",
                    miRef.Id,
                    new ColumnSet("managedidentityid", "name", "tenantid", "applicationid"));
                if (mi != null)
                {
                    var name = mi.GetAttributeValue<string>("name")?.Trim();
                    var tenantId = mi.GetAttributeValue<Guid?>("tenantid");
                    var appId = mi.GetAttributeValue<Guid?>("applicationid");
                    return new ManagedIdentitySpec(
                        Id: miRef.Id,
                        Name: !string.IsNullOrWhiteSpace(name) ? name : fallbackName,
                        TenantId: tenantId == Guid.Empty ? null : tenantId,
                        ApplicationId: appId == Guid.Empty ? null : appId,
                        TargetType: targetType);
                }
            }
            catch
            {
                // Degrade gracefully when caller mock or permissions do not expose managedidentity details.
            }

            return new ManagedIdentitySpec(miRef.Id, fallbackName, null, null, targetType);
        }

        private static bool TryDownloadPackageFileAttribute(
            IOrganizationService orgService,
            EntityReference targetRef,
            string attributeLogicalName,
            out byte[] data,
            out string error)
        {
            try
            {
                var (downloaded, _) = FileColumnTransferHelper.Download(orgService, targetRef, attributeLogicalName);
                if (downloaded is { Length: > 0 })
                {
                    data = downloaded;
                    error = string.Empty;
                    return true;
                }
                data = [];
                error = "returned 0 bytes";
                return false;
            }
            catch (Exception ex)
            {
                data = [];
                error = ex.Message;
                return false;
            }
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

            // Track (entityFolder, shortClassName) -> set of distinct PluginTypeNames to detect same-entity collisions
            var typesPerEntityAndClass = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var type in extracted.Types)
            {
                if (type.IsWorkflowActivity) continue;
                foreach (var step in type.Steps)
                {
                    if (step.Stage is not (10 or 20 or 40)) continue;
                    var key = $"{SanitizeFolderSegment(step.PrimaryEntity, "Global")}|{type.ShortClassName}";
                    if (!typesPerEntityAndClass.TryGetValue(key, out var set))
                    {
                        set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        typesPerEntityAndClass[key] = set;
                    }
                    set.Add(type.TypeName);
                }
            }

            // Collect DataProvider bindings across all types so we emit one --type DataProvider command per distinct datasource
            var dataProvidersBySource = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var seenStandardItemCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var type in extracted.Types)
            {
                if (type.IsWorkflowActivity)
                {
                    // P1-04: Always include --project so non-interactive devkit new-item succeeds
                    itemCommands.Add($"devkit new-item --type Workflow --name \"{type.ShortClassName}\" --project \"{projectName}\" --out \"{projectName}/Workflows\"");
                    var groupName = string.IsNullOrWhiteSpace(type.WorkflowActivityGroupName) ? projectName : type.WorkflowActivityGroupName!;
                    attrsByType[type.TypeName] =
                    [
                        $"[CrmPluginRegistration(\"{EscapeCSharp(type.ShortClassName)}\", \"{EscapeCSharp(type.ShortClassName)}\", \"\", \"{EscapeCSharp(groupName)}\", IsolationModeEnum.Sandbox)]"
                    ];
                    continue;
                }

                var attrs = new List<string>();

                // 1. Custom API bindings
                if (type.CustomApis is { Count: > 0 })
                {
                    foreach (var api in type.CustomApis)
                    {
                        var boundEntity = string.IsNullOrWhiteSpace(api.BoundEntityLogicalName) ? "none" : api.BoundEntityLogicalName.Trim();
                        itemCommands.Add(
                            $"devkit new-item --type CustomApi --name \"{type.ShortClassName}\" --project \"{projectName}\" --entity \"{boundEntity}\" --message \"{api.UniqueName}\" --out \"{projectName}/CustomApis\"");
                        var entityArg = string.Equals(boundEntity, "none", StringComparison.OrdinalIgnoreCase)
                            ? ""
                            : $", EntityLogicalName = \"{EscapeCSharp(boundEntity)}\"";
                        attrs.Add(
                            $"[CrmPluginRegistration(\"{EscapeCSharp(type.ShortClassName)}\", \"{EscapeCSharp(api.UniqueName)}\", PluginType.CustomApi{entityArg})]");
                    }
                }

                // 2. Virtual Entity Data Provider bindings
                if (type.DataProviderBindings is { Count: > 0 })
                {
                    foreach (var dp in type.DataProviderBindings)
                    {
                        var ds = dp.DataSourceLogicalName.Trim();
                        if (!dataProvidersBySource.TryGetValue(ds, out var events))
                        {
                            events = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            dataProvidersBySource[ds] = events;
                        }
                        events.Add(dp.EventName);

                        var dsFolder = SanitizeFolderSegment(ds, "DataSource");
                        attrs.Add(
                            $"[CrmPluginRegistration(\"{EscapeCSharp(projectName)}.DataProviders.{EscapeCSharp(dsFolder)}.{EscapeCSharp(dp.EventName)}\", \"{EscapeCSharp(dp.EventName)}\", PluginType.DataProvider, DataSource = \"{EscapeCSharp(ds)}\")]");
                    }
                }

                // 3. Standard Plugin steps (grouped/namespaced per entity folder to prevent filename/namespace collisions)
                foreach (var step in type.Steps)
                {
                    // R2-09: Skip CLI command and [CrmPluginRegistration] for unrecognized stages (TaskNewItem rejects non-standard stages)
                    if (step.Stage is not (10 or 20 or 40))
                        continue;

                    var entityFolder = SanitizeFolderSegment(step.PrimaryEntity, "Global");
                    var collisionKey = $"{entityFolder}|{type.ShortClassName}";
                    var targetFolder = entityFolder;
                    if (typesPerEntityAndClass.TryGetValue(collisionKey, out var collidingTypes) && collidingTypes.Count > 1)
                    {
                        var nsSegment = ExtractDisambiguatingNamespaceSegment(type.TypeName, projectName);
                        if (!string.IsNullOrWhiteSpace(nsSegment) &&
                            !string.Equals(nsSegment, entityFolder, StringComparison.OrdinalIgnoreCase))
                        {
                            targetFolder = $"{entityFolder}/{nsSegment}";
                        }
                    }

                    // P1-04: Always include --project matching NewItemCommandArgs.Project
                    var cmd =
                        $"devkit new-item --type Plugin --name \"{type.ShortClassName}\" --project \"{projectName}\" --entity \"{step.PrimaryEntity}\" --message \"{step.MessageName}\" --stage {step.StageName} --execution {step.ExecutionModeName} --order {step.Rank} --out \"{projectName}/{targetFolder}\"";
                    if (seenStandardItemCommands.Add(cmd))
                        itemCommands.Add(cmd);

                    attrs.Add(BuildCrmPluginRegistrationAttribute(step, extracted.IsolationMode));
                }

                if (attrs.Count > 0)
                    attrsByType[type.TypeName] = attrs;
            }

            // Emit one DataProvider scaffold command per distinct DataSource logical name
            foreach (var (dataSource, events) in dataProvidersBySource.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                var needsAllEvents = events.Any(e =>
                    e.Equals("Upsert", StringComparison.OrdinalIgnoreCase) ||
                    e.EndsWith("Multiple", StringComparison.OrdinalIgnoreCase) && !e.Equals("RetrieveMultiple", StringComparison.OrdinalIgnoreCase));
                var allEventsFlag = needsAllEvents ? " --all-events" : "";
                var dsFolder = SanitizeFolderSegment(dataSource, "DataSource");
                itemCommands.Add(
                    $"devkit new-item --type DataProvider --project \"{projectName}\" --datasource \"{dataSource}\"{allEventsFlag} --out \"{projectName}/DataProviders/{dsFolder}\"");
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
            string solutionPath,
            string? targetEnv = null,
            string? targetSolutionName = null)
        {
            ArgumentNullException.ThrowIfNull(extracted);
            if (string.IsNullOrWhiteSpace(workspaceDirectory))
                throw new ArgumentException("workspaceDirectory is required.", nameof(workspaceDirectory));

            var canonicalRoot = Path.GetFullPath(workspaceDirectory);
            Directory.CreateDirectory(canonicalRoot);

            var safeDllName = SanitizeArtifactFileName(extracted.PrimaryDllFileName);
            var safeAsmName = SanitizeArtifactFileName(extracted.Name);
            var effectiveTargetEnv = string.IsNullOrWhiteSpace(targetEnv) ? "<target_env>" : targetEnv.Trim();
            var effectiveTargetSol = string.IsNullOrWhiteSpace(targetSolutionName) ? "<target_solution_name>" : targetSolutionName.Trim();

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
            var managedIdentityDto = extracted.ManagedIdentity == null
                ? null
                : new
                {
                    id = extracted.ManagedIdentity.Id,
                    name = extracted.ManagedIdentity.Name,
                    tenantId = extracted.ManagedIdentity.TenantId,
                    applicationId = extracted.ManagedIdentity.ApplicationId,
                    targetType = extracted.ManagedIdentity.TargetType
                };
            File.WriteAllText(planJsonPath, JsonSerializer.Serialize(new
            {
                extracted.AssemblyId,
                extracted.Name,
                extracted.Version,
                extracted.SourceType,
                extracted.IsPackage,
                PrimaryDllFileName = safeDllName,
                extracted.NugetDependencies,
                managedIdentity = managedIdentityDto,
                extracted.Types,
                plan
            }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

            var standardPluginCmds = plan.ItemCommands.Where(c => c.Contains("--type Plugin ", StringComparison.Ordinal)).ToList();
            var customApiCmds = plan.ItemCommands.Where(c => c.Contains("--type CustomApi ", StringComparison.Ordinal)).ToList();
            var workflowCmds = plan.ItemCommands.Where(c => c.Contains("--type Workflow ", StringComparison.Ordinal)).ToList();
            var dataProviderCmds = plan.ItemCommands.Where(c => c.Contains("--type DataProvider ", StringComparison.Ordinal)).ToList();

            var md = new StringBuilder();
            md.AppendLine($"# Plugin Reverse Plan — `{extracted.Name}`");
            md.AppendLine();
            md.AppendLine($"- **Source Type:** {(extracted.IsPackage ? $"Plugin Package (.nupkg, sourcetype={extracted.SourceType})" : $"Plugin Assembly (.dll, sourcetype={extracted.SourceType})")}");
            md.AppendLine($"- **Primary DLL:** `{safeDllName}` ({extracted.PrimaryDllBytes.Length} bytes)");
            md.AppendLine($"- **Types:** {extracted.Types.Count}");
            if (extracted.NugetDependencies.Count > 0)
                md.AppendLine($"- **NuGet Dependencies (.nuspec):** {string.Join(", ", extracted.NugetDependencies.Select(d => $"{d.Id} ({d.Version})"))}");
            if (extracted.ManagedIdentity != null)
            {
                var mi = extracted.ManagedIdentity;
                md.AppendLine($"- **Managed Identity (`componenttype=10034`):** `{mi.Name}` (`{mi.Id:D}`, targetType=`{mi.TargetType}`, source tenantId=`{mi.TenantId?.ToString("D") ?? "(unknown)"}`, source applicationId=`{mi.ApplicationId?.ToString("D") ?? "(unknown)"}`)");
            }
            md.AppendLine();
            md.AppendLine("## 1. Decompile");
            md.AppendLine($"- `ilspycmd -p -o decompiled \"{safeDllName}\"`");
            md.AppendLine();
            md.AppendLine("## 2. Scaffold Project");
            if (!extracted.IsPackage)
            {
                var solutionStem = Path.GetFileNameWithoutExtension(solutionPath);
                var sharedProjectName = string.IsNullOrWhiteSpace(solutionStem) ? $"{extracted.Name}.Shared" : $"{solutionStem}.Shared";
                var sharedProjectCmd = $"devkit new-project --type Shared --name \"{sharedProjectName}\" --solution \"{solutionPath}\" --out \"{canonicalRoot}\"";
                md.AppendLine("- **Strong-Name Key (`.snk`):** `devkit new-project --type Server` automatically generates a fresh `<ProjectName>.snk` strong-name key via `SigningService.GenerateKeyFile` (requires a `Shared` project in the solution first). No manual `sn -k` step is required.");
                md.AppendLine($"- Create Shared project first (skip if already present in `{solutionPath}`): `{sharedProjectCmd}`");
                md.AppendLine($"- Create Server project: `{plan.ProjectCommand}`");
            }
            else
            {
                md.AppendLine("- **Plugin Package (`.nupkg`, `componenttype=10041`):** `devkit new-project --type Package` scaffolds a NuGet-packaged plugin project (no `.snk` strong-name key required) and deploys via `devkit server`.");
                md.AppendLine($"- **Avoid duplicate `.dll` + `.nupkg` deployment:** Add `\"{extracted.Name}.dll\"` to `excludefiles` in `DynamicsCrm.DevKit.Cli.json` (e.g. `\"excludefiles\": [\"{extracted.Name}.dll\"]`) so `devkit server` deploys ONLY `.nupkg`.");
                md.AppendLine($"- `{plan.ProjectCommand}`");
            }

            if (extracted.ManagedIdentity != null)
            {
                var mi = extracted.ManagedIdentity;
                md.AppendLine();
                md.AppendLine("## 2b. Scaffold Plugin Managed Identity Setup");
                md.AppendLine($"- Source `{mi.TargetType}` is bound to Managed Identity `{mi.Name}` (`{mi.Id:D}`).");
                md.AppendLine($"- Scaffold the Managed Identity setup bundle into `{extracted.Name}`:");
                md.AppendLine($"  - `devkit new-item --type BatFile --name Plugin-Managed-Identity.ps1 --project \"{extracted.Name}\" --env \"{effectiveTargetEnv}\" --plain`");
                md.AppendLine("- Optionally pre-fill non-secret fields in `Plugin-Managed-Identity-Config.json` (`EnvironmentIds` with the target Environment ID, suggested `AppName`), keeping `CertificatePassword` empty for the user to supply.");
                md.AppendLine("- **Never** blindly copy source `ApplicationId`/`TenantId` across environments or run `az` scripts automatically without user confirmation.");
                md.AppendLine($"- Record Managed Identity `{mi.Id:D}` and bound project `{extracted.Name}` in `99-diff-and-gap-report.md` Bucket (B) with instructions to run `Plugin-Managed-Identity.ps1` (or `devkit server --type managedidentity --action create|bind` if reusing an existing Entra App/FIC), then rebuild and run `devkit server`.");
            }

            if (plan.ItemCommands.Count > 0)
            {
                md.AppendLine();
                md.AppendLine("## 3. Scaffold Items (Collision-Free)");
                if (standardPluginCmds.Count > 0)
                {
                    md.AppendLine("### Standard Plugins (grouped per entity folder)");
                    foreach (var cmd in standardPluginCmds)
                        md.AppendLine($"- `{cmd}`");
                }
                if (customApiCmds.Count > 0)
                {
                    md.AppendLine("### Custom APIs");
                    foreach (var cmd in customApiCmds)
                        md.AppendLine($"- `{cmd}`");
                }
                if (workflowCmds.Count > 0)
                {
                    md.AppendLine("### Custom Workflow Activities");
                    foreach (var cmd in workflowCmds)
                        md.AppendLine($"- `{cmd}`");
                }
                if (dataProviderCmds.Count > 0)
                {
                    md.AppendLine("### Virtual Entity Data Providers");
                    foreach (var cmd in dataProviderCmds)
                        md.AppendLine($"- `{cmd}`");
                }
            }

            // Section 4: Exact Registration Specs (filteringAttributes, preImage/postImage, [CrmPluginRegistration])
            md.AppendLine();
            md.AppendLine("## 4. Registration Specs (`filteringAttributes`, `preImage` / `postImage`, `[CrmPluginRegistration]`)");
            var anyRegistrationSpec = false;
            foreach (var type in extracted.Types)
            {
                var hasSteps = type.Steps.Count > 0;
                var hasApis = type.CustomApis is { Count: > 0 };
                var hasDataProviders = type.DataProviderBindings is { Count: > 0 };
                if (!hasSteps && !hasApis && !hasDataProviders && !type.IsWorkflowActivity)
                    continue;

                anyRegistrationSpec = true;
                md.AppendLine($"### `{type.TypeName}`");

                if (type.IsWorkflowActivity)
                {
                    md.AppendLine($"- **Workflow Activity Group:** `{type.WorkflowActivityGroupName ?? extracted.Name}`");
                }

                if (hasApis)
                {
                    foreach (var api in type.CustomApis!)
                        md.AppendLine($"- **Custom API:** `{api.UniqueName}` (bound entity: `{api.BoundEntityLogicalName}`)");
                }

                if (hasDataProviders)
                {
                    foreach (var dp in type.DataProviderBindings!)
                        md.AppendLine($"- **Data Provider:** `{dp.EventName}` on DataSource `{dp.DataSourceLogicalName}`");
                }

                foreach (var step in type.Steps)
                {
                    var filterDisplay = string.IsNullOrWhiteSpace(step.FilteringAttributes) ? "(all attributes)" : $"`{step.FilteringAttributes}`";
                    md.AppendLine($"- **Step:** `{step.Name}` — `{step.MessageName}` on `{step.PrimaryEntity}` (`{step.StageName}`, `{step.ExecutionModeName}`, order `{step.Rank}`, state `{step.StateCode}`)");
                    md.AppendLine($"  - `filteringAttributes`: {filterDisplay}");
                    if (!string.IsNullOrWhiteSpace(step.UnsecureConfiguration))
                        md.AppendLine($"  - `unsecureConfiguration`: `{step.UnsecureConfiguration}`");
                    if (step.Images.Count > 0)
                    {
                        foreach (var img in step.Images)
                        {
                            var imgAttrs = string.IsNullOrWhiteSpace(img.Attributes) ? "(all attributes)" : $"`{img.Attributes}`";
                            var msgProp = string.IsNullOrWhiteSpace(img.MessagePropertyName) ? "" : $", messagePropertyName=`{img.MessagePropertyName}`";
                            md.AppendLine($"  - `{img.ImageTypeName}` (`{img.EntityAlias}` / `{img.Name}`): attributes={imgAttrs}{msgProp}");
                        }
                    }
                    else
                    {
                        md.AppendLine("  - Images: none");
                    }
                }

                if (plan.RegistrationAttributesByType.TryGetValue(type.TypeName, out var attrs) && attrs.Count > 0)
                {
                    md.AppendLine("```csharp");
                    foreach (var attr in attrs)
                        md.AppendLine(attr);
                    md.AppendLine("```");
                }
            }
            if (!anyRegistrationSpec)
                md.AppendLine("- No registered steps, Custom APIs, workflows, or Data Provider bindings found in scope.");

            // Section 5: Port, Scan GUIDs, Build & Deploy
            var hasAnyCustomApi = extracted.Types.Any(t => t.CustomApis is { Count: > 0 });
            md.AppendLine();
            md.AppendLine("## 5. Port Logic, Scan GUIDs, Build & Deploy");
            md.AppendLine("1. Copy decompiled logic from `decompiled/` into the scaffolded `.cs` files and apply the exact `[CrmPluginRegistration]` attributes above (preserving `FilteringAttributes`, `ExecutionOrder`, `Images`, and `UnsecureConfiguration`).");
            md.AppendLine($"2. Scan and remap any hardcoded GUIDs via `manage_admin(resource='solution', action='rea_scan_guids', payload={{\"directory\":\"{canonicalRoot.Replace("\\", "/")}/{extracted.Name}\",\"id_map_path\":\"<checkpoint_dir>/id-map.json\",\"rewrite\":false|true}})`.");
            md.AppendLine($"3. Build the assembly{(extracted.IsPackage ? " / NuGet package" : " (signed with the `.snk` generated by `devkit new-project --type Server`)")}:");
            md.AppendLine($"   - `dotnet build \"{extracted.Name}/{extracted.Name}.csproj\" -c Release`");
            md.AppendLine($"4. Configure `DynamicsCrm.DevKit.Cli.json` with `\"solution\": \"{effectiveTargetSol}\"`{(extracted.IsPackage ? $" and add `\"{extracted.Name}.dll\"` to `excludefiles` (deploy `.nupkg` only, never duplicate `.dll` + `.nupkg`)" : "")} and deploy to `{effectiveTargetEnv}`:");
            md.AppendLine($"   - `devkit server --type servers --json \"DynamicsCrm.DevKit.Cli.json\" --profile \"DEBUG\" --env \"{effectiveTargetEnv}\"` (uses project `.env` group `{effectiveTargetEnv}`; omit `--env` for default `DEVKIT_*`)");
            if (hasAnyCustomApi)
            {
                md.AppendLine($"5. Verify `CustomAPI.PluginTypeId` binding on `{effectiveTargetEnv}` (auto-bound by `devkit server` when `[CrmPluginRegistration(..., PluginType.CustomApi)]` is present; otherwise update `customapi.plugintypeid` to the newly registered `plugintypeid`).");
                md.AppendLine($"6. Verify all registered steps, images, and filtering attributes on `{effectiveTargetEnv}` via `inspect_automation(resource='plugins', assembly_name='{extracted.Name}', env='{effectiveTargetEnv}')`.");
            }
            else
            {
                md.AppendLine($"5. Verify all registered steps, images, and filtering attributes on `{effectiveTargetEnv}` via `inspect_automation(resource='plugins', assembly_name='{extracted.Name}', env='{effectiveTargetEnv}')`.");
            }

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

        private static string SanitizeFolderSegment(string? raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw.Trim(), "none", StringComparison.OrdinalIgnoreCase))
                return fallback;
            var sb = new StringBuilder(raw.Length);
            foreach (var ch in raw.Trim())
                sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
            var cleaned = sb.ToString().Trim('_');
            return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
        }

        private static string? ExtractDisambiguatingNamespaceSegment(string fullTypeName, string assemblyName)
        {
            var lastDot = fullTypeName.LastIndexOf('.');
            if (lastDot <= 0) return null;
            var ns = fullTypeName[..lastDot];
            if (ns.StartsWith(assemblyName + ".", StringComparison.OrdinalIgnoreCase))
                ns = ns[(assemblyName.Length + 1)..];
            var segments = ns.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0) return null;
            return SanitizeFolderSegment(segments[^1], "");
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

            var customApisByType = LoadCustomApisByPluginType(orgService, typeIds);
            var dataProvidersByType = LoadDataProviderBindingsByPluginType(orgService, typeEntities.Select(t => t.Id).ToHashSet());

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
                        Steps: stepsByType.TryGetValue(t.Id, out var list) ? list : [],
                        CustomApis: customApisByType.TryGetValue(t.Id, out var apis) && apis.Count > 0 ? apis : null,
                        DataProviderBindings: dataProvidersByType.TryGetValue(t.Id, out var dps) && dps.Count > 0 ? dps : null);
                })
                .OrderBy(t => t.TypeName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static Dictionary<Guid, List<CustomApiBindingSpec>> LoadCustomApisByPluginType(
            IOrganizationService orgService,
            object[] typeIds)
        {
            var result = new Dictionary<Guid, List<CustomApiBindingSpec>>();
            if (typeIds.Length == 0)
                return result;

            try
            {
                var query = new QueryExpression("customapi")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("customapiid", "uniquename", "name", "boundentitylogicalname", "plugintypeid"),
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("plugintypeid", ConditionOperator.In, typeIds) }
                    }
                };
                var rows = RetrieveAllPagesWithDedupe(orgService, query);
                foreach (var row in rows)
                {
                    var ptId = row.GetAttributeValue<EntityReference>("plugintypeid")?.Id ?? Guid.Empty;
                    if (ptId == Guid.Empty) continue;
                    var uniqueName = row.GetAttributeValue<string>("uniquename")?.Trim()
                        ?? row.GetAttributeValue<string>("name")?.Trim();
                    if (string.IsNullOrWhiteSpace(uniqueName)) continue;
                    var boundEntity = row.GetAttributeValue<string>("boundentitylogicalname")?.Trim();
                    if (string.IsNullOrWhiteSpace(boundEntity))
                        boundEntity = "none";

                    if (!result.TryGetValue(ptId, out var list))
                    {
                        list = [];
                        result[ptId] = list;
                    }
                    list.Add(new CustomApiBindingSpec(row.Id, uniqueName, boundEntity));
                }
            }
            catch
            {
                // Older orgs or restricted permissions may not expose customapi; degrade gracefully.
            }

            return result;
        }

        private static readonly (string ColumnName, string EventName)[] DataProviderPluginColumns =
        [
            ("retrieveplugin", "Retrieve"),
            ("retrievemultipleplugin", "RetrieveMultiple"),
            ("createplugin", "Create"),
            ("updateplugin", "Update"),
            ("deleteplugin", "Delete"),
            ("upsertplugin", "Upsert"),
            ("createmultipleplugin", "CreateMultiple"),
            ("updatemultipleplugin", "UpdateMultiple"),
            ("deletemultipleplugin", "DeleteMultiple"),
            ("upsertmultipleplugin", "UpsertMultiple")
        ];

        private static Dictionary<Guid, List<DataProviderBindingSpec>> LoadDataProviderBindingsByPluginType(
            IOrganizationService orgService,
            HashSet<Guid> typeIdSet)
        {
            var result = new Dictionary<Guid, List<DataProviderBindingSpec>>();
            if (typeIdSet.Count == 0)
                return result;

            try
            {
                var query = new QueryExpression("entitydataprovider")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet(true)
                };
                var rows = RetrieveAllPagesWithDedupe(orgService, query);
                foreach (var row in rows)
                {
                    var dataSource = row.GetAttributeValue<string>("datasourcelogicalname")?.Trim();
                    if (string.IsNullOrWhiteSpace(dataSource))
                        dataSource = row.GetAttributeValue<string>("name")?.Trim() ?? row.Id.ToString("D");

                    foreach (var (colName, eventName) in DataProviderPluginColumns)
                    {
                        if (!row.Attributes.TryGetValue(colName, out var rawVal) || rawVal == null)
                            continue;
                        var ptId = rawVal switch
                        {
                            Guid g => g,
                            EntityReference er => er.Id,
                            _ => Guid.Empty
                        };
                        if (ptId == Guid.Empty || !typeIdSet.Contains(ptId))
                            continue;

                        if (!result.TryGetValue(ptId, out var list))
                        {
                            list = [];
                            result[ptId] = list;
                        }
                        list.Add(new DataProviderBindingSpec(row.Id, dataSource, eventName));
                    }
                }
            }
            catch
            {
                // Older orgs or restricted permissions may not expose entitydataprovider; degrade gracefully.
            }

            return result;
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
