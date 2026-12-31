#nullable enable
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Spectre.Console;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Tasks
{
    public enum UnregisterTargetType
    {
        Image,
        Step,
        Assembly,
        Package
    }

    public sealed class UnregisterRequest
    {
        public string TargetType { get; set; } = string.Empty;
        public string Id { get; set; } = string.Empty;
        public bool DryRun { get; set; }
        public bool CascadeChildren { get; set; } = true;
    }

    public sealed class UnregisterPlanItem
    {
        public string TargetType { get; set; } = string.Empty;
        public string LogicalName { get; set; } = string.Empty;
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public bool IsManaged { get; set; }
        public Guid? ParentId { get; set; }
    }

    public sealed class UnregisterSecureConfigInfo
    {
        public Guid SecureConfigId { get; set; }
        public bool IsShared { get; set; }
        public bool WillDelete { get; set; }
        public List<Guid> ReferencedByPlannedSteps { get; } = new();
        public List<Guid> ReferencedByExternalSteps { get; } = new();
    }

    public sealed class UnregisterExternalDependency
    {
        public Guid RequiredObjectId { get; set; }
        public string RequiredLogicalName { get; set; } = string.Empty;
        public Guid? DependentObjectId { get; set; }
        public int? DependentComponentType { get; set; }
        public string DependentComponentTypeName { get; set; } = string.Empty;
    }

    public sealed class UnregisterSolutionImpact
    {
        public Guid SolutionId { get; set; }
        public string UniqueName { get; set; } = string.Empty;
        public string FriendlyName { get; set; } = string.Empty;
        public bool IsManaged { get; set; }
    }

    public sealed class UnregisterPlan
    {
        public UnregisterTargetType? ParsedTargetType { get; set; }
        public string TargetType { get; set; } = string.Empty;
        public string TargetLogicalName { get; set; } = string.Empty;
        public Guid TargetId { get; set; }
        public string TargetName { get; set; } = string.Empty;
        public bool TargetFound { get; set; }
        public bool TargetIsManaged { get; set; }
        public bool HasSecureConfig => SecureConfigs.Count > 0;
        public bool HasSharedSecureConfig => SecureConfigs.Any(c => c.IsShared);

        public List<UnregisterPlanItem> AffectedPackages { get; } = new();
        public List<UnregisterPlanItem> AffectedAssemblies { get; } = new();
        public List<UnregisterPlanItem> AffectedPluginTypes { get; } = new();
        public List<UnregisterPlanItem> AffectedSteps { get; } = new();
        public List<UnregisterPlanItem> AffectedImages { get; } = new();
        public List<UnregisterSecureConfigInfo> SecureConfigs { get; } = new();
        public List<UnregisterExternalDependency> ExternalDependencies { get; } = new();
        public List<UnregisterSolutionImpact> AffectedSolutions { get; } = new();
        public List<UnregisterPlanItem> DeleteOrder { get; } = new();
        public List<UnregisterPlanItem> CascadeDeletedByDataverse { get; } = new();
        public List<string> Blockers { get; } = new();
        public List<string> Warnings { get; } = new();

        public bool CanDelete => TargetFound && Blockers.Count == 0 && DeleteOrder.Count > 0;
    }

    public sealed class UnregisterResult
    {
        public UnregisterPlan Plan { get; set; } = new();
        public bool Succeeded { get; set; }
        public bool DryRun { get; set; }
        public bool Cancelled { get; set; }
        public List<UnregisterPlanItem> DeletedItems { get; } = new();
        public List<string> Errors { get; } = new();
    }

    /// <summary>
    /// Scoped unregister handler for 'devkit server --type unregister' (L399.2 / L573.2).
    /// Supports previewing dependencies and unregistering an individual image, step,
    /// assembly, or package by ID in strict reverse hierarchy order without expanding
    /// to siblings, referenced types, or shared secure configurations.
    /// </summary>
    public sealed class TaskServerUnregister
    {
        private const int ComponentTypePluginType = 90;
        private const int ComponentTypePluginAssembly = 91;
        private const int ComponentTypeSdkMessageProcessingStep = 92;
        private const int ComponentTypeSdkMessageProcessingStepImage = 93;

        private readonly IOrganizationService _orgService;

        public TaskServerUnregister(IOrganizationService orgService)
        {
            _orgService = orgService ?? throw new ArgumentNullException(nameof(orgService));
        }

        public static bool TryParseTargetType(string? raw, out UnregisterTargetType targetType, out string logicalName)
        {
            var normalized = (raw ?? string.Empty).Trim().ToLowerInvariant();
            switch (normalized)
            {
                case "image":
                case "sdkmessageprocessingstepimage":
                    targetType = UnregisterTargetType.Image;
                    logicalName = "sdkmessageprocessingstepimage";
                    return true;
                case "step":
                case "sdkmessageprocessingstep":
                    targetType = UnregisterTargetType.Step;
                    logicalName = "sdkmessageprocessingstep";
                    return true;
                case "assembly":
                case "pluginassembly":
                    targetType = UnregisterTargetType.Assembly;
                    logicalName = "pluginassembly";
                    return true;
                case "package":
                case "pluginpackage":
                    targetType = UnregisterTargetType.Package;
                    logicalName = "pluginpackage";
                    return true;
                default:
                    targetType = default;
                    logicalName = string.Empty;
                    return false;
            }
        }

        public UnregisterPlan BuildPlan(UnregisterRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            var plan = new UnregisterPlan
            {
                TargetType = (request.TargetType ?? string.Empty).Trim().ToLowerInvariant()
            };

            if (!TryParseTargetType(request.TargetType, out var targetType, out var logicalName))
            {
                plan.Blockers.Add($"Unsupported --target-type '{request.TargetType}'. Supported values: image, step, assembly, package.");
                return plan;
            }

            plan.ParsedTargetType = targetType;
            plan.TargetType = targetType.ToString().ToLowerInvariant();
            plan.TargetLogicalName = logicalName;

            if (!Guid.TryParse(request.Id, out var targetId) || targetId == Guid.Empty)
            {
                plan.Blockers.Add($"Invalid --id '{request.Id}'. A non-empty GUID is required.");
                return plan;
            }

            plan.TargetId = targetId;

            switch (targetType)
            {
                case UnregisterTargetType.Image:
                    BuildImagePlan(plan, targetId);
                    break;
                case UnregisterTargetType.Step:
                    BuildStepPlan(plan, targetId, request.CascadeChildren);
                    break;
                case UnregisterTargetType.Assembly:
                    BuildAssemblyPlan(plan, targetId, request.CascadeChildren);
                    break;
                case UnregisterTargetType.Package:
                    BuildPackagePlan(plan, targetId, request.CascadeChildren);
                    break;
            }

            if (plan.TargetFound)
            {
                PopulateAffectedSolutions(plan);
            }

            return plan;
        }

        public UnregisterResult Execute(UnregisterRequest request, Func<UnregisterPlan, bool>? confirm = null)
        {
            var plan = BuildPlan(request);
            var result = new UnregisterResult
            {
                Plan = plan,
                DryRun = request.DryRun
            };

            if (!plan.CanDelete)
            {
                result.Succeeded = false;
                result.Errors.AddRange(plan.Blockers);
                return result;
            }

            if (request.DryRun)
            {
                result.Succeeded = true;
                return result;
            }

            if (confirm != null && !confirm(plan))
            {
                result.Succeeded = false;
                result.Cancelled = true;
                return result;
            }

            foreach (var item in plan.DeleteOrder)
            {
                try
                {
                    _orgService.Execute(new DeleteRequest
                    {
                        Target = new EntityReference(item.LogicalName, item.Id)
                    });
                    result.DeletedItems.Add(item);
                }
                catch (Exception ex)
                {
                    result.Succeeded = false;
                    result.Errors.Add($"Failed to delete {item.TargetType} '{item.Name}' ({item.Id:D}): {ex.Message}");
                    return result;
                }
            }

            result.Succeeded = true;
            return result;
        }

        private void BuildImagePlan(UnregisterPlan plan, Guid imageId)
        {
            var image = QuerySingleById(
                "sdkmessageprocessingstepimage",
                "sdkmessageprocessingstepimageid",
                imageId,
                "sdkmessageprocessingstepimageid", "name", "entityalias", "sdkmessageprocessingstepid", "ismanaged");

            if (image == null)
            {
                plan.Blockers.Add($"Image with ID '{imageId:D}' was not found.");
                return;
            }

            plan.TargetFound = true;
            var item = ToPlanItem("image", "sdkmessageprocessingstepimage", image,
                image.GetAttributeValue<string>("name") ?? image.GetAttributeValue<string>("entityalias") ?? imageId.ToString("D"),
                image.GetAttributeValue<EntityReference>("sdkmessageprocessingstepid")?.Id);
            plan.TargetName = item.Name;
            plan.TargetIsManaged = item.IsManaged;
            plan.AffectedImages.Add(item);

            if (item.IsManaged)
            {
                plan.Blockers.Add($"Image '{item.Name}' ({item.Id:D}) is managed and cannot be unregistered.");
            }

            var plannedIds = new HashSet<Guid> { item.Id };
            CheckDependenciesForDelete(plan, ComponentTypeSdkMessageProcessingStepImage, item.Id, item.LogicalName, plannedIds);

            if (plan.Blockers.Count == 0)
            {
                // Strictly scoped to this single image — never expand to step, type, assembly, package, or sibling images.
                plan.DeleteOrder.Add(item);
            }
        }

        private void BuildStepPlan(UnregisterPlan plan, Guid stepId, bool cascadeChildren)
        {
            var step = QuerySingleById(
                "sdkmessageprocessingstep",
                "sdkmessageprocessingstepid",
                stepId,
                "sdkmessageprocessingstepid", "name", "plugintypeid", "sdkmessageprocessingstepsecureconfigid", "ismanaged");

            if (step == null)
            {
                plan.Blockers.Add($"Step with ID '{stepId:D}' was not found.");
                return;
            }

            plan.TargetFound = true;
            var stepItem = ToPlanItem("step", "sdkmessageprocessingstep", step,
                step.GetAttributeValue<string>("name") ?? stepId.ToString("D"),
                step.GetAttributeValue<EntityReference>("plugintypeid")?.Id);
            plan.TargetName = stepItem.Name;
            plan.TargetIsManaged = stepItem.IsManaged;
            plan.AffectedSteps.Add(stepItem);

            if (stepItem.IsManaged)
            {
                plan.Blockers.Add($"Step '{stepItem.Name}' ({stepItem.Id:D}) is managed and cannot be unregistered.");
            }

            var childImages = QueryImagesByStepIds(new[] { stepId });
            foreach (var img in childImages)
            {
                var imgItem = ToPlanItem("image", "sdkmessageprocessingstepimage", img,
                    img.GetAttributeValue<string>("name") ?? img.GetAttributeValue<string>("entityalias") ?? img.Id.ToString("D"),
                    stepId);
                plan.AffectedImages.Add(imgItem);
                if (imgItem.IsManaged)
                {
                    plan.Blockers.Add($"Child image '{imgItem.Name}' ({imgItem.Id:D}) is managed and blocks unregistering step '{stepItem.Name}'.");
                }
            }

            if (!cascadeChildren && plan.AffectedImages.Count > 0)
            {
                plan.Blockers.Add($"Step '{stepItem.Name}' ({stepItem.Id:D}) still has {plan.AffectedImages.Count} child image(s) outside the deletion plan.");
            }

            AnalyzeSecureConfigs(plan, new[] { step });

            var plannedIds = new HashSet<Guid> { stepItem.Id };
            if (cascadeChildren)
            {
                foreach (var img in plan.AffectedImages) plannedIds.Add(img.Id);
            }

            foreach (var img in plan.AffectedImages)
            {
                CheckDependenciesForDelete(plan, ComponentTypeSdkMessageProcessingStepImage, img.Id, img.LogicalName, plannedIds);
            }
            CheckDependenciesForDelete(plan, ComponentTypeSdkMessageProcessingStep, stepItem.Id, stepItem.LogicalName, plannedIds);

            if (plan.Blockers.Count == 0)
            {
                // Reverse order: images -> step -> unshared secure configs.
                plan.DeleteOrder.AddRange(plan.AffectedImages);
                plan.DeleteOrder.Add(stepItem);
                AppendUnsharedSecureConfigsToDeleteOrder(plan);
            }
        }

        private void BuildAssemblyPlan(UnregisterPlan plan, Guid assemblyId, bool cascadeChildren)
        {
            var assembly = QuerySingleById(
                "pluginassembly",
                "pluginassemblyid",
                assemblyId,
                "pluginassemblyid", "name", "version", "packageid", "ismanaged");

            if (assembly == null)
            {
                plan.Blockers.Add($"Assembly with ID '{assemblyId:D}' was not found.");
                return;
            }

            plan.TargetFound = true;
            var assemblyItem = ToPlanItem("assembly", "pluginassembly", assembly,
                assembly.GetAttributeValue<string>("name") ?? assemblyId.ToString("D"),
                assembly.GetAttributeValue<EntityReference>("packageid")?.Id);
            plan.TargetName = assemblyItem.Name;
            plan.TargetIsManaged = assemblyItem.IsManaged;
            plan.AffectedAssemblies.Add(assemblyItem);

            if (assemblyItem.IsManaged)
            {
                plan.Blockers.Add($"Assembly '{assemblyItem.Name}' ({assemblyItem.Id:D}) is managed and cannot be unregistered.");
            }

            if (assemblyItem.ParentId.HasValue && assemblyItem.ParentId.Value != Guid.Empty)
            {
                plan.Blockers.Add(
                    $"Assembly '{assemblyItem.Name}' ({assemblyItem.Id:D}) belongs to plugin package '{assemblyItem.ParentId.Value:D}' and cannot be deleted directly. " +
                    $"Run instead: devkit server --type unregister --target-type package --id {assemblyItem.ParentId.Value:D}");
                return;
            }

            var pluginTypes = QueryPluginTypesByAssemblyIds(new[] { assemblyId });
            var typeIds = new List<Guid>();
            foreach (var pt in pluginTypes)
            {
                var ptItem = ToPlanItem("plugintype", "plugintype", pt,
                    pt.GetAttributeValue<string>("typename") ?? pt.GetAttributeValue<string>("name") ?? pt.Id.ToString("D"),
                    assemblyId);
                plan.AffectedPluginTypes.Add(ptItem);
                typeIds.Add(ptItem.Id);
                if (ptItem.IsManaged)
                {
                    plan.Blockers.Add($"Child plugin type '{ptItem.Name}' ({ptItem.Id:D}) is managed and blocks unregistering assembly '{assemblyItem.Name}'.");
                }
            }

            var steps = QueryStepsByPluginTypeIds(typeIds);
            var stepIds = new List<Guid>();
            foreach (var step in steps)
            {
                var stepItem = ToPlanItem("step", "sdkmessageprocessingstep", step,
                    step.GetAttributeValue<string>("name") ?? step.Id.ToString("D"),
                    step.GetAttributeValue<EntityReference>("plugintypeid")?.Id);
                plan.AffectedSteps.Add(stepItem);
                stepIds.Add(stepItem.Id);
                if (stepItem.IsManaged)
                {
                    plan.Blockers.Add($"Child step '{stepItem.Name}' ({stepItem.Id:D}) is managed and blocks unregistering assembly '{assemblyItem.Name}'.");
                }
            }

            var images = QueryImagesByStepIds(stepIds);
            foreach (var img in images)
            {
                var imgItem = ToPlanItem("image", "sdkmessageprocessingstepimage", img,
                    img.GetAttributeValue<string>("name") ?? img.GetAttributeValue<string>("entityalias") ?? img.Id.ToString("D"),
                    img.GetAttributeValue<EntityReference>("sdkmessageprocessingstepid")?.Id);
                plan.AffectedImages.Add(imgItem);
                if (imgItem.IsManaged)
                {
                    plan.Blockers.Add($"Child image '{imgItem.Name}' ({imgItem.Id:D}) is managed and blocks unregistering assembly '{assemblyItem.Name}'.");
                }
            }

            if (!cascadeChildren && (plan.AffectedPluginTypes.Count > 0 || plan.AffectedSteps.Count > 0 || plan.AffectedImages.Count > 0))
            {
                plan.Blockers.Add($"Assembly '{assemblyItem.Name}' ({assemblyItem.Id:D}) still has child components ({plan.AffectedPluginTypes.Count} type(s), {plan.AffectedSteps.Count} step(s), {plan.AffectedImages.Count} image(s)) outside the deletion plan.");
            }

            AnalyzeSecureConfigs(plan, steps);

            var plannedIds = CollectPlannedIds(plan, cascadeChildren, assemblyItem.Id);

            foreach (var img in plan.AffectedImages)
                CheckDependenciesForDelete(plan, ComponentTypeSdkMessageProcessingStepImage, img.Id, img.LogicalName, plannedIds);
            foreach (var st in plan.AffectedSteps)
                CheckDependenciesForDelete(plan, ComponentTypeSdkMessageProcessingStep, st.Id, st.LogicalName, plannedIds);
            foreach (var pt in plan.AffectedPluginTypes)
                CheckDependenciesForDelete(plan, ComponentTypePluginType, pt.Id, pt.LogicalName, plannedIds);
            CheckDependenciesForDelete(plan, ComponentTypePluginAssembly, assemblyItem.Id, assemblyItem.LogicalName, plannedIds);

            if (plan.Blockers.Count == 0)
            {
                // Reverse order: images -> steps -> unshared secure configs -> plugin types -> assembly.
                plan.DeleteOrder.AddRange(plan.AffectedImages);
                plan.DeleteOrder.AddRange(plan.AffectedSteps);
                AppendUnsharedSecureConfigsToDeleteOrder(plan);
                plan.DeleteOrder.AddRange(plan.AffectedPluginTypes);
                plan.DeleteOrder.Add(assemblyItem);
            }
        }

        private void BuildPackagePlan(UnregisterPlan plan, Guid packageId, bool cascadeChildren)
        {
            var package = QuerySingleById(
                "pluginpackage",
                "pluginpackageid",
                packageId,
                "pluginpackageid", "name", "version", "ismanaged");

            if (package == null)
            {
                plan.Blockers.Add($"Package with ID '{packageId:D}' was not found.");
                return;
            }

            plan.TargetFound = true;
            var packageItem = ToPlanItem("package", "pluginpackage", package,
                package.GetAttributeValue<string>("name") ?? packageId.ToString("D"),
                null);
            plan.TargetName = packageItem.Name;
            plan.TargetIsManaged = packageItem.IsManaged;
            plan.AffectedPackages.Add(packageItem);

            if (packageItem.IsManaged)
            {
                plan.Blockers.Add($"Package '{packageItem.Name}' ({packageItem.Id:D}) is managed and cannot be unregistered.");
            }

            var assemblies = QueryAssembliesByPackageId(packageId);
            var assemblyIds = new List<Guid>();
            foreach (var asm in assemblies)
            {
                var asmItem = ToPlanItem("assembly", "pluginassembly", asm,
                    asm.GetAttributeValue<string>("name") ?? asm.Id.ToString("D"),
                    packageId);
                plan.AffectedAssemblies.Add(asmItem);
                assemblyIds.Add(asmItem.Id);
                if (asmItem.IsManaged)
                {
                    plan.Blockers.Add($"Child assembly '{asmItem.Name}' ({asmItem.Id:D}) is managed and blocks unregistering package '{packageItem.Name}'.");
                }
            }

            var pluginTypes = QueryPluginTypesByAssemblyIds(assemblyIds);
            var typeIds = new List<Guid>();
            foreach (var pt in pluginTypes)
            {
                var ptItem = ToPlanItem("plugintype", "plugintype", pt,
                    pt.GetAttributeValue<string>("typename") ?? pt.GetAttributeValue<string>("name") ?? pt.Id.ToString("D"),
                    pt.GetAttributeValue<EntityReference>("pluginassemblyid")?.Id);
                plan.AffectedPluginTypes.Add(ptItem);
                typeIds.Add(ptItem.Id);
                if (ptItem.IsManaged)
                {
                    plan.Blockers.Add($"Child plugin type '{ptItem.Name}' ({ptItem.Id:D}) is managed and blocks unregistering package '{packageItem.Name}'.");
                }
            }

            var steps = QueryStepsByPluginTypeIds(typeIds);
            var stepIds = new List<Guid>();
            foreach (var step in steps)
            {
                var stepItem = ToPlanItem("step", "sdkmessageprocessingstep", step,
                    step.GetAttributeValue<string>("name") ?? step.Id.ToString("D"),
                    step.GetAttributeValue<EntityReference>("plugintypeid")?.Id);
                plan.AffectedSteps.Add(stepItem);
                stepIds.Add(stepItem.Id);
                if (stepItem.IsManaged)
                {
                    plan.Blockers.Add($"Child step '{stepItem.Name}' ({stepItem.Id:D}) is managed and blocks unregistering package '{packageItem.Name}'.");
                }
            }

            var images = QueryImagesByStepIds(stepIds);
            foreach (var img in images)
            {
                var imgItem = ToPlanItem("image", "sdkmessageprocessingstepimage", img,
                    img.GetAttributeValue<string>("name") ?? img.GetAttributeValue<string>("entityalias") ?? img.Id.ToString("D"),
                    img.GetAttributeValue<EntityReference>("sdkmessageprocessingstepid")?.Id);
                plan.AffectedImages.Add(imgItem);
                if (imgItem.IsManaged)
                {
                    plan.Blockers.Add($"Child image '{imgItem.Name}' ({imgItem.Id:D}) is managed and blocks unregistering package '{packageItem.Name}'.");
                }
            }

            if (!cascadeChildren && (plan.AffectedAssemblies.Count > 0 || plan.AffectedPluginTypes.Count > 0 || plan.AffectedSteps.Count > 0 || plan.AffectedImages.Count > 0))
            {
                plan.Blockers.Add($"Package '{packageItem.Name}' ({packageItem.Id:D}) still has child components ({plan.AffectedAssemblies.Count} assembly(ies), {plan.AffectedPluginTypes.Count} type(s), {plan.AffectedSteps.Count} step(s), {plan.AffectedImages.Count} image(s)) outside the deletion plan.");
            }

            AnalyzeSecureConfigs(plan, steps);

            var plannedIds = CollectPlannedIds(plan, cascadeChildren, packageItem.Id);

            foreach (var img in plan.AffectedImages)
                CheckDependenciesForDelete(plan, ComponentTypeSdkMessageProcessingStepImage, img.Id, img.LogicalName, plannedIds);
            foreach (var st in plan.AffectedSteps)
                CheckDependenciesForDelete(plan, ComponentTypeSdkMessageProcessingStep, st.Id, st.LogicalName, plannedIds);
            foreach (var pt in plan.AffectedPluginTypes)
                CheckDependenciesForDelete(plan, ComponentTypePluginType, pt.Id, pt.LogicalName, plannedIds);
            foreach (var asm in plan.AffectedAssemblies)
                CheckDependenciesForDelete(plan, ComponentTypePluginAssembly, asm.Id, asm.LogicalName, plannedIds);

            var packageComponentType = TryResolveDynamicComponentType("pluginpackage");
            if (packageComponentType.HasValue)
            {
                CheckDependenciesForDelete(plan, packageComponentType.Value, packageItem.Id, packageItem.LogicalName, plannedIds);
            }

            if (plan.Blockers.Count == 0)
            {
                // Dataverse forbids directly deleting child plugintypes or pluginassemblies that belong to a pluginpackage;
                // deleting the pluginpackage automatically cascades removal of its child assemblies and plugin types.
                // Reverse order: images -> steps -> unshared secure configs -> package.
                plan.DeleteOrder.AddRange(plan.AffectedImages);
                plan.DeleteOrder.AddRange(plan.AffectedSteps);
                AppendUnsharedSecureConfigsToDeleteOrder(plan);
                plan.DeleteOrder.Add(packageItem);

                plan.CascadeDeletedByDataverse.AddRange(plan.AffectedPluginTypes);
                plan.CascadeDeletedByDataverse.AddRange(plan.AffectedAssemblies);
            }
        }

        private void AnalyzeSecureConfigs(UnregisterPlan plan, IReadOnlyCollection<Entity> plannedSteps)
        {
            var plannedStepIds = new HashSet<Guid>(plannedSteps.Select(s => s.Id));
            var configToPlannedSteps = new Dictionary<Guid, List<Guid>>();

            foreach (var step in plannedSteps)
            {
                var configRef = step.GetAttributeValue<EntityReference>("sdkmessageprocessingstepsecureconfigid");
                if (configRef == null || configRef.Id == Guid.Empty) continue;

                if (!configToPlannedSteps.TryGetValue(configRef.Id, out var list))
                {
                    list = new List<Guid>();
                    configToPlannedSteps[configRef.Id] = list;
                }
                list.Add(step.Id);
            }

            // Never query or expose the 'secureconfig' secret text column.
            foreach (var kvp in configToPlannedSteps)
            {
                var configId = kvp.Key;
                var info = new UnregisterSecureConfigInfo
                {
                    SecureConfigId = configId
                };
                info.ReferencedByPlannedSteps.AddRange(kvp.Value);

                var allReferencingSteps = QueryStepsBySecureConfigId(configId);
                foreach (var refStep in allReferencingSteps)
                {
                    if (!plannedStepIds.Contains(refStep.Id))
                    {
                        info.ReferencedByExternalSteps.Add(refStep.Id);
                    }
                }

                info.IsShared = info.ReferencedByExternalSteps.Count > 0;
                info.WillDelete = !info.IsShared;
                if (info.IsShared)
                {
                    plan.Warnings.Add($"Secure configuration ({configId:D}) is shared by {info.ReferencedByExternalSteps.Count} other step(s) outside the plan and will NOT be deleted.");
                }
                plan.SecureConfigs.Add(info);
            }
        }

        private static void AppendUnsharedSecureConfigsToDeleteOrder(UnregisterPlan plan)
        {
            foreach (var cfg in plan.SecureConfigs)
            {
                if (!cfg.IsShared && cfg.WillDelete)
                {
                    plan.DeleteOrder.Add(new UnregisterPlanItem
                    {
                        TargetType = "secureconfig",
                        LogicalName = "sdkmessageprocessingstepsecureconfig",
                        Id = cfg.SecureConfigId,
                        Name = $"SecureConfig ({cfg.SecureConfigId:D})",
                        IsManaged = false
                    });
                }
            }
        }

        private static HashSet<Guid> CollectPlannedIds(UnregisterPlan plan, bool cascadeChildren, Guid rootId)
        {
            var ids = new HashSet<Guid> { rootId };
            if (!cascadeChildren) return ids;

            foreach (var item in plan.AffectedPackages) ids.Add(item.Id);
            foreach (var item in plan.AffectedAssemblies) ids.Add(item.Id);
            foreach (var item in plan.AffectedPluginTypes) ids.Add(item.Id);
            foreach (var item in plan.AffectedSteps) ids.Add(item.Id);
            foreach (var item in plan.AffectedImages) ids.Add(item.Id);
            return ids;
        }

        private void CheckDependenciesForDelete(UnregisterPlan plan, int componentType, Guid objectId, string logicalName, HashSet<Guid> plannedIds)
        {
            OrganizationResponse response;
            try
            {
                response = _orgService.Execute(new RetrieveDependenciesForDeleteRequest
                {
                    ComponentType = componentType,
                    ObjectId = objectId
                });
            }
            catch (Exception ex)
            {
                plan.Blockers.Add($"Dependency check failed for {logicalName} ({objectId:D}): {ex.Message}");
                return;
            }

            var dependencies = (response as RetrieveDependenciesForDeleteResponse)?.EntityCollection;
            if (dependencies == null || dependencies.Entities.Count == 0) return;

            foreach (var dep in dependencies.Entities)
            {
                var dependentId = dep.GetAttributeValue<Guid?>("dependentcomponentobjectid");
                if (dependentId.HasValue && plannedIds.Contains(dependentId.Value))
                {
                    continue;
                }

                var depType = dep.GetAttributeValue<OptionSetValue>("dependentcomponenttype")?.Value;
                var depTypeName = dep.FormattedValues.TryGetValue("dependentcomponenttype", out var label)
                    ? label
                    : (depType?.ToString() ?? "Unknown");

                var extDep = new UnregisterExternalDependency
                {
                    RequiredObjectId = objectId,
                    RequiredLogicalName = logicalName,
                    DependentObjectId = dependentId,
                    DependentComponentType = depType,
                    DependentComponentTypeName = depTypeName
                };
                plan.ExternalDependencies.Add(extDep);
                plan.Blockers.Add($"External dependency prevents deleting {logicalName} ({objectId:D}): dependent component '{depTypeName}' ({dependentId?.ToString("D") ?? "unknown"}).");
            }
        }

        private int? TryResolveDynamicComponentType(string primaryEntityName)
        {
            try
            {
                var query = new QueryExpression("solutioncomponentdefinition")
                {
                    ColumnSet = new ColumnSet("solutioncomponenttype", "primaryentityname"),
                    TopCount = 1
                };
                query.Criteria.AddCondition("primaryentityname", ConditionOperator.Equal, primaryEntityName);
                var result = _orgService.RetrieveMultiple(query);
                if (result?.Entities.Count > 0)
                {
                    return result.Entities[0].GetAttributeValue<int?>("solutioncomponenttype");
                }
            }
            catch
            {
                // Best-effort lookup for dynamic component types.
            }
            return null;
        }

        private void PopulateAffectedSolutions(UnregisterPlan plan)
        {
            var objectIds = new HashSet<Guid>();
            if (plan.TargetId != Guid.Empty) objectIds.Add(plan.TargetId);
            foreach (var item in plan.AffectedPackages) objectIds.Add(item.Id);
            foreach (var item in plan.AffectedAssemblies) objectIds.Add(item.Id);
            foreach (var item in plan.AffectedPluginTypes) objectIds.Add(item.Id);
            foreach (var item in plan.AffectedSteps) objectIds.Add(item.Id);
            foreach (var item in plan.AffectedImages) objectIds.Add(item.Id);

            if (objectIds.Count == 0) return;

            try
            {
                var query = new QueryExpression("solutioncomponent")
                {
                    ColumnSet = new ColumnSet("solutionid", "objectid")
                };
                query.Criteria.AddCondition("objectid", ConditionOperator.In, objectIds.Cast<object>().ToArray());
                var link = query.AddLink("solution", "solutionid", "solutionid", JoinOperator.Inner);
                link.EntityAlias = "sol";
                link.Columns = new ColumnSet("uniquename", "friendlyname", "ismanaged");

                var rows = _orgService.RetrieveMultiple(query);
                if (rows == null) return;

                var seen = new HashSet<Guid>();
                foreach (var row in rows.Entities)
                {
                    var solRef = row.GetAttributeValue<EntityReference>("solutionid");
                    var solId = solRef?.Id ?? Guid.Empty;
                    if (solId == Guid.Empty || !seen.Add(solId)) continue;

                    plan.AffectedSolutions.Add(new UnregisterSolutionImpact
                    {
                        SolutionId = solId,
                        UniqueName = row.GetAttributeValue<AliasedValue>("sol.uniquename")?.Value?.ToString() ?? solRef?.Name ?? string.Empty,
                        FriendlyName = row.GetAttributeValue<AliasedValue>("sol.friendlyname")?.Value?.ToString() ?? string.Empty,
                        IsManaged = row.GetAttributeValue<AliasedValue>("sol.ismanaged")?.Value as bool? ?? false
                    });
                }
            }
            catch
            {
                // Solution impact listing is informational; do not block unregister if unavailable.
            }
        }

        private Entity? QuerySingleById(string entityName, string idAttribute, Guid id, params string[] columns)
        {
            var query = new QueryExpression(entityName)
            {
                ColumnSet = new ColumnSet(columns),
                TopCount = 1
            };
            query.Criteria.AddCondition(idAttribute, ConditionOperator.Equal, id);
            var rows = _orgService.RetrieveMultiple(query);
            return rows?.Entities.FirstOrDefault();
        }

        private List<Entity> QueryAssembliesByPackageId(Guid packageId)
        {
            var query = new QueryExpression("pluginassembly")
            {
                ColumnSet = new ColumnSet("pluginassemblyid", "name", "version", "packageid", "ismanaged")
            };
            query.Criteria.AddCondition("packageid", ConditionOperator.Equal, packageId);
            return _orgService.RetrieveMultiple(query)?.Entities.ToList() ?? new List<Entity>();
        }

        private List<Entity> QueryPluginTypesByAssemblyIds(IReadOnlyCollection<Guid> assemblyIds)
        {
            if (assemblyIds.Count == 0) return new List<Entity>();
            var query = new QueryExpression("plugintype")
            {
                ColumnSet = new ColumnSet("plugintypeid", "name", "typename", "pluginassemblyid", "ismanaged")
            };
            query.Criteria.AddCondition("pluginassemblyid", ConditionOperator.In, assemblyIds.Cast<object>().ToArray());
            return _orgService.RetrieveMultiple(query)?.Entities.ToList() ?? new List<Entity>();
        }

        private List<Entity> QueryStepsByPluginTypeIds(IReadOnlyCollection<Guid> pluginTypeIds)
        {
            if (pluginTypeIds.Count == 0) return new List<Entity>();
            var query = new QueryExpression("sdkmessageprocessingstep")
            {
                ColumnSet = new ColumnSet("sdkmessageprocessingstepid", "name", "plugintypeid", "sdkmessageprocessingstepsecureconfigid", "ismanaged")
            };
            query.Criteria.AddCondition("plugintypeid", ConditionOperator.In, pluginTypeIds.Cast<object>().ToArray());
            return _orgService.RetrieveMultiple(query)?.Entities.ToList() ?? new List<Entity>();
        }

        private List<Entity> QueryImagesByStepIds(IReadOnlyCollection<Guid> stepIds)
        {
            if (stepIds.Count == 0) return new List<Entity>();
            var query = new QueryExpression("sdkmessageprocessingstepimage")
            {
                ColumnSet = new ColumnSet("sdkmessageprocessingstepimageid", "name", "entityalias", "sdkmessageprocessingstepid", "ismanaged")
            };
            query.Criteria.AddCondition("sdkmessageprocessingstepid", ConditionOperator.In, stepIds.Cast<object>().ToArray());
            return _orgService.RetrieveMultiple(query)?.Entities.ToList() ?? new List<Entity>();
        }

        private List<Entity> QueryStepsBySecureConfigId(Guid secureConfigId)
        {
            var query = new QueryExpression("sdkmessageprocessingstep")
            {
                ColumnSet = new ColumnSet("sdkmessageprocessingstepid", "name", "sdkmessageprocessingstepsecureconfigid")
            };
            query.Criteria.AddCondition("sdkmessageprocessingstepsecureconfigid", ConditionOperator.Equal, secureConfigId);
            return _orgService.RetrieveMultiple(query)?.Entities.ToList() ?? new List<Entity>();
        }

        private static UnregisterPlanItem ToPlanItem(string targetType, string logicalName, Entity entity, string name, Guid? parentId)
        {
            return new UnregisterPlanItem
            {
                TargetType = targetType,
                LogicalName = logicalName,
                Id = entity.Id,
                Name = name,
                IsManaged = entity.GetAttributeValue<bool?>("ismanaged") ?? false,
                ParentId = parentId
            };
        }

        public static Task RunCliAsync(ServerCommandArgs settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var handler = new TaskServerUnregister(settings.ServiceClient);
            var request = new UnregisterRequest
            {
                TargetType = settings.TargetType ?? string.Empty,
                Id = settings.Id ?? string.Empty,
                DryRun = settings.DryRun
            };

            Func<UnregisterPlan, bool>? confirm = null;
            if (!settings.DryRun && !settings.Yes)
            {
                confirm = plan =>
                {
                    RenderPlan(plan, dryRun: false);
                    return AnsiConsole.Confirm($"Proceed to delete {plan.DeleteOrder.Count} component(s) in reverse order?", defaultValue: false);
                };
            }

            var result = handler.Execute(request, confirm);
            if (settings.DryRun || settings.Yes || !result.Plan.CanDelete)
            {
                RenderPlan(result.Plan, settings.DryRun);
            }

            if (result.Cancelled)
            {
                SpectreLog.ActionWithLevel1(CliAction.DO_NOTHING, "Unregister", "Cancelled by user");
                return Task.CompletedTask;
            }

            if (!result.Succeeded)
            {
                foreach (var error in result.Errors)
                {
                    SpectreLog.ActionError(error);
                }
                throw new DevKitDeploymentException(result.Errors.FirstOrDefault() ?? "Unregister failed.");
            }

            if (result.DryRun)
            {
                SpectreLog.ActionWithLevel1(CliAction.FLAG, "DryRun", $"Planned {result.Plan.DeleteOrder.Count} deletion(s); 0 executed.");
                return Task.CompletedTask;
            }

            foreach (var deleted in result.DeletedItems)
            {
                SpectreLog.ActionWithLevel1(CliAction.DELETED, deleted.TargetType, $"{deleted.Name} ({deleted.Id:D})");
            }

            return Task.CompletedTask;
        }

        private static void RenderPlan(UnregisterPlan plan, bool dryRun)
        {
            SpectreLog.WriteLine();
            SpectreLog.WriteHighLight("Unregister Plan: ", $"{plan.TargetType} {plan.TargetId:D}", dryRun ? " (DRY-RUN)" : "");
            SpectreLog.ActionWithLevel1("Target", $"{plan.TargetName} (managed={plan.TargetIsManaged})");
            SpectreLog.ActionWithLevel1("Impact",
                $"packages={plan.AffectedPackages.Count}, assemblies={plan.AffectedAssemblies.Count}, types={plan.AffectedPluginTypes.Count}, steps={plan.AffectedSteps.Count}, images={plan.AffectedImages.Count}, secureConfigs={plan.SecureConfigs.Count} (shared={plan.HasSharedSecureConfig})");

            if (plan.AffectedSolutions.Count > 0)
            {
                var solNames = string.Join(", ", plan.AffectedSolutions.Select(s => s.UniqueName));
                SpectreLog.ActionWithLevel1("Solutions", solNames);
            }

            foreach (var warning in plan.Warnings)
            {
                SpectreLog.ActionWithLevel1("Warning", warning);
            }

            foreach (var blocker in plan.Blockers)
            {
                SpectreLog.ActionError(blocker);
            }

            if (plan.DeleteOrder.Count > 0)
            {
                var stepIndex = 1;
                foreach (var item in plan.DeleteOrder)
                {
                    SpectreLog.ActionWithLevel2($"{stepIndex++}.", item.TargetType, $"{item.Name} ({item.Id:D})");
                }
            }

            if (plan.CascadeDeletedByDataverse.Count > 0)
            {
                SpectreLog.ActionWithLevel1("Cascade",
                    $"{plan.CascadeDeletedByDataverse.Count} child component(s) will be automatically cascade-deleted by Dataverse when '{plan.TargetName}' is deleted:");
                foreach (var item in plan.CascadeDeletedByDataverse)
                {
                    SpectreLog.ActionWithLevel2("cascade", item.TargetType, $"{item.Name} ({item.Id:D})");
                }
            }
        }
    }
}
