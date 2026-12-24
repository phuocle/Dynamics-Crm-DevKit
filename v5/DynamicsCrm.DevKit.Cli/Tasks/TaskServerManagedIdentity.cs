#nullable enable
using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.Models;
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
    public enum ManagedIdentityAction
    {
        List,
        Detail,
        Create,
        Update,
        Bind,
        Unbind,
        Delete
    }

    public sealed class ManagedIdentityRequest
    {
        public string Action { get; set; } = string.Empty;
        public string? Id { get; set; }
        public string? TenantId { get; set; }
        public string? ExpectedTenantId { get; set; }
        public string? ApplicationId { get; set; }
        public string? Name { get; set; }
        public string? TargetType { get; set; }
        public string? TargetId { get; set; }
        public string? Solution { get; set; }
        public bool DryRun { get; set; }
    }

    public sealed class ManagedIdentityBinding
    {
        public string TargetType { get; set; } = string.Empty;
        public string LogicalName { get; set; } = string.Empty;
        public Guid TargetId { get; set; }
        public string TargetName { get; set; } = string.Empty;
        public bool IsManaged { get; set; }
        public string? PublicKeyToken { get; set; }
    }

    public sealed class ManagedIdentitySummary
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public Guid? TenantId { get; set; }
        public Guid? ApplicationId { get; set; }
        public int? CredentialSource { get; set; }
        public int? SubjectScope { get; set; }
        public int? Version { get; set; }
        public bool IsManaged { get; set; }
        public List<ManagedIdentityBinding> Bindings { get; } = new();
        public int BindingCount => Bindings.Count;
    }

    public sealed class ManagedIdentityBindingChange
    {
        public string TargetType { get; set; } = string.Empty;
        public string TargetLogicalName { get; set; } = string.Empty;
        public Guid TargetId { get; set; }
        public string TargetName { get; set; } = string.Empty;
        public Guid? PreviousIdentityId { get; set; }
        public Guid? NewIdentityId { get; set; }
        public Guid? VerifiedIdentityId { get; set; }
        public bool Verified { get; set; }
    }

    public sealed class ManagedIdentityResult
    {
        public string Action { get; set; } = string.Empty;
        public bool Succeeded { get; set; }
        public bool DryRun { get; set; }
        public bool Cancelled { get; set; }
        public bool Deleted { get; set; }
        public Guid? IdentityId { get; set; }
        public Guid? ExistingIdentityId { get; set; }
        public ManagedIdentitySummary? Identity { get; set; }
        public List<ManagedIdentitySummary> Identities { get; } = new();
        public ManagedIdentityBindingChange? BindingChange { get; set; }
        public List<ManagedIdentityBinding> RemainingBindings { get; } = new();
        public List<ManagedIdentityBinding> BlockingBindings { get; } = new();
        public List<string> Warnings { get; } = new();
        public List<string> Errors { get; } = new();
    }

    /// <summary>
    /// Standalone managed identity lifecycle handler for 'devkit server --type managedidentity' (L575.2).
    /// Supports list, detail, create, update, bind, unbind, and delete without redeploying binaries,
    /// without altering CLI authentication configuration, and without logging private keys or credentials.
    /// </summary>
    public sealed class TaskServerManagedIdentity
    {
        private readonly IOrganizationService _orgService;

        public TaskServerManagedIdentity(IOrganizationService orgService)
        {
            _orgService = orgService ?? throw new ArgumentNullException(nameof(orgService));
        }

        public static bool TryParseAction(string? raw, out ManagedIdentityAction action)
        {
            switch ((raw ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "list":
                    action = ManagedIdentityAction.List;
                    return true;
                case "detail":
                case "get":
                    action = ManagedIdentityAction.Detail;
                    return true;
                case "create":
                    action = ManagedIdentityAction.Create;
                    return true;
                case "update":
                    action = ManagedIdentityAction.Update;
                    return true;
                case "bind":
                    action = ManagedIdentityAction.Bind;
                    return true;
                case "unbind":
                    action = ManagedIdentityAction.Unbind;
                    return true;
                case "delete":
                    action = ManagedIdentityAction.Delete;
                    return true;
                default:
                    action = default;
                    return false;
            }
        }

        public static bool TryParseTargetType(string? raw, out string normalizedType, out string logicalName, out string idAttribute)
        {
            switch ((raw ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "assembly":
                case "pluginassembly":
                    normalizedType = "assembly";
                    logicalName = "pluginassembly";
                    idAttribute = "pluginassemblyid";
                    return true;
                case "package":
                case "pluginpackage":
                    normalizedType = "package";
                    logicalName = "pluginpackage";
                    idAttribute = "pluginpackageid";
                    return true;
                default:
                    normalizedType = string.Empty;
                    logicalName = string.Empty;
                    idAttribute = string.Empty;
                    return false;
            }
        }

        public ManagedIdentityResult Execute(ManagedIdentityRequest request, Func<string, bool>? confirm = null)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            var result = new ManagedIdentityResult
            {
                Action = (request.Action ?? string.Empty).Trim().ToLowerInvariant(),
                DryRun = request.DryRun
            };

            if (!TryParseAction(request.Action, out var action))
            {
                result.Errors.Add($"Unsupported --action '{request.Action}'. Supported actions: list, detail, create, update, bind, unbind, delete.");
                return result;
            }

            result.Action = action.ToString().ToLowerInvariant();

            switch (action)
            {
                case ManagedIdentityAction.List:
                    ExecuteList(request, result);
                    break;
                case ManagedIdentityAction.Detail:
                    ExecuteDetail(request, result);
                    break;
                case ManagedIdentityAction.Create:
                    ExecuteCreate(request, result, confirm);
                    break;
                case ManagedIdentityAction.Update:
                    ExecuteUpdate(request, result, confirm);
                    break;
                case ManagedIdentityAction.Bind:
                    ExecuteBind(request, result, confirm);
                    break;
                case ManagedIdentityAction.Unbind:
                    ExecuteUnbind(request, result, confirm);
                    break;
                case ManagedIdentityAction.Delete:
                    ExecuteDelete(request, result, confirm);
                    break;
            }

            return result;
        }

        private void ExecuteList(ManagedIdentityRequest request, ManagedIdentityResult result)
        {
            Guid? tenantFilter = null;
            if (!string.IsNullOrWhiteSpace(request.TenantId))
            {
                if (!Guid.TryParse(request.TenantId, out var parsed) || parsed == Guid.Empty)
                {
                    result.Errors.Add($"Invalid --identity-tenant-id '{request.TenantId}'.");
                    return;
                }
                tenantFilter = parsed;
            }

            Guid? appFilter = null;
            if (!string.IsNullOrWhiteSpace(request.ApplicationId))
            {
                if (!Guid.TryParse(request.ApplicationId, out var parsed) || parsed == Guid.Empty)
                {
                    result.Errors.Add($"Invalid --application-id '{request.ApplicationId}'.");
                    return;
                }
                appFilter = parsed;
            }

            var query = new QueryExpression("managedidentity")
            {
                ColumnSet = new ColumnSet("managedidentityid", "name", "tenantid", "applicationid", "credentialsource", "subjectscope", "version", "ismanaged")
            };
            if (tenantFilter.HasValue)
                query.Criteria.AddCondition("tenantid", ConditionOperator.Equal, tenantFilter.Value);
            if (appFilter.HasValue)
                query.Criteria.AddCondition("applicationid", ConditionOperator.Equal, appFilter.Value);
            if (!string.IsNullOrWhiteSpace(request.Name))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{request.Name.Trim()}%");

            var rows = _orgService.RetrieveMultiple(query)?.Entities;
            var allBindings = QueryAllBindingsGroupedByIdentity();

            if (rows != null)
            {
                foreach (var row in rows)
                {
                    var summary = ToSummary(row);
                    if (allBindings.TryGetValue(summary.Id, out var bindings))
                    {
                        summary.Bindings.AddRange(bindings);
                    }
                    result.Identities.Add(summary);
                }
            }

            result.Succeeded = true;
        }

        private void ExecuteDetail(ManagedIdentityRequest request, ManagedIdentityResult result)
        {
            Entity? entity = null;

            if (!string.IsNullOrWhiteSpace(request.Id))
            {
                if (!Guid.TryParse(request.Id, out var id) || id == Guid.Empty)
                {
                    result.Errors.Add($"Invalid --id '{request.Id}'.");
                    return;
                }
                entity = QueryIdentityById(id);
            }
            else if (!string.IsNullOrWhiteSpace(request.TenantId) && !string.IsNullOrWhiteSpace(request.ApplicationId))
            {
                if (!Guid.TryParse(request.TenantId, out var tenantId) || tenantId == Guid.Empty)
                {
                    result.Errors.Add($"Invalid --identity-tenant-id '{request.TenantId}'.");
                    return;
                }
                if (!Guid.TryParse(request.ApplicationId, out var appId) || appId == Guid.Empty)
                {
                    result.Errors.Add($"Invalid --application-id '{request.ApplicationId}'.");
                    return;
                }
                entity = QueryIdentityByTenantAndApp(tenantId, appId).FirstOrDefault();
            }
            else
            {
                result.Errors.Add("Specify --id or both --identity-tenant-id and --application-id for 'detail'.");
                return;
            }

            if (entity == null)
            {
                result.Errors.Add("Managed identity not found.");
                return;
            }

            var summary = ToSummary(entity);
            summary.Bindings.AddRange(QueryBindingsForIdentity(summary.Id));
            result.IdentityId = summary.Id;
            result.Identity = summary;
            result.Succeeded = true;
        }

        private void ExecuteCreate(ManagedIdentityRequest request, ManagedIdentityResult result, Func<string, bool>? confirm)
        {
            if (!Guid.TryParse(request.TenantId, out var tenantId) || tenantId == Guid.Empty)
            {
                result.Errors.Add($"Invalid or missing --identity-tenant-id '{request.TenantId}'. A non-empty GUID is required.");
                return;
            }

            if (!Guid.TryParse(request.ApplicationId, out var applicationId) || applicationId == Guid.Empty)
            {
                result.Errors.Add($"Invalid or missing --application-id '{request.ApplicationId}'. A non-empty GUID is required.");
                return;
            }

            if (!ValidateExpectedTenant(tenantId, request.ExpectedTenantId, result))
            {
                return;
            }

            var existing = QueryIdentityByTenantAndApp(tenantId, applicationId);
            if (existing.Count > 0)
            {
                var first = existing[0];
                result.ExistingIdentityId = first.Id;
                result.IdentityId = first.Id;
                result.Identity = ToSummary(first);
                result.Identity.Bindings.AddRange(QueryBindingsForIdentity(first.Id));
                result.Errors.Add($"Managed identity already exists for tenant '{tenantId:D}' and application '{applicationId:D}' (ID: {first.Id:D}).");
                return;
            }

            var name = string.IsNullOrWhiteSpace(request.Name)
                ? $"ManagedIdentity-{applicationId:D}".ToUpperInvariant()
                : request.Name.Trim();

            if (request.DryRun)
            {
                result.Succeeded = true;
                result.Warnings.Add($"Dry-run: would create managedidentity '{name}' for tenant '{tenantId:D}', application '{applicationId:D}'.");
                return;
            }

            if (confirm != null && !confirm($"Create managed identity '{name}' (tenant={tenantId:D}, application={applicationId:D})?"))
            {
                result.Cancelled = true;
                return;
            }

            var entity = new Entity("managedidentity")
            {
                ["managedidentityid"] = Guid.NewGuid(),
                ["tenantid"] = tenantId,
                ["applicationid"] = applicationId,
                ["credentialsource"] = new OptionSetValue(2),
                ["subjectscope"] = new OptionSetValue(1),
                ["name"] = name,
                ["version"] = 2
            };

            var createRequest = new CreateRequest { Target = entity };
            if (!string.IsNullOrWhiteSpace(request.Solution))
            {
                createRequest.Parameters.Add("SolutionUniqueName", request.Solution.Trim());
            }

            var response = (CreateResponse)_orgService.Execute(createRequest);
            result.IdentityId = response.id;
            result.Identity = new ManagedIdentitySummary
            {
                Id = response.id,
                Name = name,
                TenantId = tenantId,
                ApplicationId = applicationId,
                CredentialSource = 2,
                SubjectScope = 1,
                Version = 2,
                IsManaged = false
            };
            result.Succeeded = true;
        }

        private void ExecuteUpdate(ManagedIdentityRequest request, ManagedIdentityResult result, Func<string, bool>? confirm)
        {
            if (!Guid.TryParse(request.Id, out var id) || id == Guid.Empty)
            {
                result.Errors.Add($"Invalid or missing --id '{request.Id}'. A non-empty GUID is required.");
                return;
            }

            var existing = QueryIdentityById(id);
            if (existing == null)
            {
                result.Errors.Add($"Managed identity '{id:D}' was not found.");
                return;
            }

            if (existing.GetAttributeValue<bool?>("ismanaged") == true)
            {
                result.Errors.Add($"Managed identity '{id:D}' is managed and cannot be updated.");
                return;
            }

            var currentTenant = existing.GetAttributeValue<Guid?>("tenantid");
            var currentApp = existing.GetAttributeValue<Guid?>("applicationid");
            var newTenant = currentTenant;
            var newApp = currentApp;

            var update = new Entity("managedidentity", id);

            if (!string.IsNullOrWhiteSpace(request.Name))
            {
                update["name"] = request.Name.Trim();
            }

            if (!string.IsNullOrWhiteSpace(request.TenantId))
            {
                if (!Guid.TryParse(request.TenantId, out var parsedTenant) || parsedTenant == Guid.Empty)
                {
                    result.Errors.Add($"Invalid --identity-tenant-id '{request.TenantId}'.");
                    return;
                }
                if (!ValidateExpectedTenant(parsedTenant, request.ExpectedTenantId, result))
                {
                    return;
                }
                newTenant = parsedTenant;
                if (parsedTenant != currentTenant)
                {
                    update["tenantid"] = parsedTenant;
                }
            }

            if (!string.IsNullOrWhiteSpace(request.ApplicationId))
            {
                if (!Guid.TryParse(request.ApplicationId, out var parsedApp) || parsedApp == Guid.Empty)
                {
                    result.Errors.Add($"Invalid --application-id '{request.ApplicationId}'.");
                    return;
                }
                newApp = parsedApp;
                if (parsedApp != currentApp)
                {
                    update["applicationid"] = parsedApp;
                }
            }

            if (newTenant.HasValue && newApp.HasValue && (newTenant != currentTenant || newApp != currentApp))
            {
                var duplicates = QueryIdentityByTenantAndApp(newTenant.Value, newApp.Value)
                    .Where(e => e.Id != id)
                    .ToList();
                if (duplicates.Count > 0)
                {
                    result.ExistingIdentityId = duplicates[0].Id;
                    result.Errors.Add($"Another managed identity ({duplicates[0].Id:D}) already exists for tenant '{newTenant.Value:D}' and application '{newApp.Value:D}'.");
                    return;
                }
            }

            if (update.Attributes.Count == 0)
            {
                result.IdentityId = id;
                result.Identity = ToSummary(existing);
                result.Warnings.Add("No changes specified for update.");
                result.Succeeded = true;
                return;
            }

            if (request.DryRun)
            {
                result.IdentityId = id;
                result.Succeeded = true;
                result.Warnings.Add($"Dry-run: would update managedidentity '{id:D}' ({string.Join(", ", update.Attributes.Keys)}).");
                return;
            }

            if (confirm != null && !confirm($"Update managed identity '{id:D}'?"))
            {
                result.Cancelled = true;
                return;
            }

            var updateRequest = new UpdateRequest { Target = update };
            if (!string.IsNullOrWhiteSpace(request.Solution))
            {
                updateRequest.Parameters.Add("SolutionUniqueName", request.Solution.Trim());
            }

            _orgService.Execute(updateRequest);
            result.IdentityId = id;
            result.Succeeded = true;
        }

        private void ExecuteBind(ManagedIdentityRequest request, ManagedIdentityResult result, Func<string, bool>? confirm)
        {
            if (!Guid.TryParse(request.Id, out var identityId) || identityId == Guid.Empty)
            {
                result.Errors.Add($"Invalid or missing --id '{request.Id}'. Managed identity GUID is required.");
                return;
            }

            if (!TryParseTargetType(request.TargetType, out var targetType, out var logicalName, out var idAttribute))
            {
                result.Errors.Add($"Invalid or missing --target-type '{request.TargetType}'. Supported values: assembly, package.");
                return;
            }

            if (!Guid.TryParse(request.TargetId, out var targetId) || targetId == Guid.Empty)
            {
                result.Errors.Add($"Invalid or missing --target-id '{request.TargetId}'. A non-empty GUID is required.");
                return;
            }

            var identity = QueryIdentityById(identityId);
            if (identity == null)
            {
                result.Errors.Add($"Managed identity '{identityId:D}' was not found.");
                return;
            }

            var identityTenant = identity.GetAttributeValue<Guid?>("tenantid");
            if (identityTenant.HasValue && !ValidateExpectedTenant(identityTenant.Value, request.ExpectedTenantId, result))
            {
                return;
            }

            var target = QueryTarget(logicalName, idAttribute, targetId);
            if (target == null)
            {
                result.Errors.Add($"Target {targetType} '{targetId:D}' was not found.");
                return;
            }

            var targetName = target.GetAttributeValue<string>("name") ?? targetId.ToString("D");
            if (target.GetAttributeValue<bool?>("ismanaged") == true)
            {
                result.Errors.Add($"Target {targetType} '{targetName}' ({targetId:D}) is managed and cannot change managed identity binding.");
                return;
            }

            if (targetType == "assembly")
            {
                var publicKeyToken = target.GetAttributeValue<string>("publickeytoken");
                if (string.IsNullOrWhiteSpace(publicKeyToken))
                {
                    result.Errors.Add($"Assembly '{targetName}' ({targetId:D}) is unsigned (missing publickeytoken) and cannot be bound to a managed identity.");
                    return;
                }
            }

            if (!IsManagedIdentityLookupUpdatable(logicalName, result))
            {
                return;
            }

            var previousIdentityId = target.GetAttributeValue<EntityReference>("managedidentityid")?.Id;
            result.IdentityId = identityId;
            result.BindingChange = new ManagedIdentityBindingChange
            {
                TargetType = targetType,
                TargetLogicalName = logicalName,
                TargetId = targetId,
                TargetName = targetName,
                PreviousIdentityId = previousIdentityId,
                NewIdentityId = identityId
            };

            if (previousIdentityId == identityId)
            {
                result.BindingChange.VerifiedIdentityId = identityId;
                result.BindingChange.Verified = true;
                result.Warnings.Add($"Target {targetType} '{targetName}' is already bound to managed identity '{identityId:D}'.");
                result.Succeeded = true;
                return;
            }

            if (previousIdentityId.HasValue)
            {
                result.Warnings.Add($"Replacing existing managed identity binding '{previousIdentityId.Value:D}' with '{identityId:D}' on {targetType} '{targetName}'.");
            }

            if (request.DryRun)
            {
                result.Succeeded = true;
                return;
            }

            if (confirm != null && !confirm($"Bind managed identity '{identityId:D}' to {targetType} '{targetName}' ({targetId:D})?"))
            {
                result.Cancelled = true;
                return;
            }

            var update = new Entity(logicalName)
            {
                [idAttribute] = targetId,
                ["managedidentityid"] = new EntityReference("managedidentity", identityId)
            };
            var updateRequest = new UpdateRequest { Target = update };
            if (!string.IsNullOrWhiteSpace(request.Solution))
            {
                updateRequest.Parameters.Add("SolutionUniqueName", request.Solution.Trim());
            }

            _orgService.Execute(updateRequest);

            // Re-read target to verify binding before/after.
            var verifiedTarget = _orgService.Retrieve(logicalName, targetId, new ColumnSet("managedidentityid", "name"));
            var verifiedId = verifiedTarget?.GetAttributeValue<EntityReference>("managedidentityid")?.Id;
            result.BindingChange.VerifiedIdentityId = verifiedId;
            result.BindingChange.Verified = verifiedId == identityId;
            if (!result.BindingChange.Verified)
            {
                result.Errors.Add($"Post-bind verification failed on {targetType} '{targetName}': expected '{identityId:D}', observed '{verifiedId?.ToString("D") ?? "null"}'.");
                return;
            }

            result.Succeeded = true;
        }

        private void ExecuteUnbind(ManagedIdentityRequest request, ManagedIdentityResult result, Func<string, bool>? confirm)
        {
            if (!TryParseTargetType(request.TargetType, out var targetType, out var logicalName, out var idAttribute))
            {
                result.Errors.Add($"Invalid or missing --target-type '{request.TargetType}'. Supported values: assembly, package.");
                return;
            }

            if (!Guid.TryParse(request.TargetId, out var targetId) || targetId == Guid.Empty)
            {
                result.Errors.Add($"Invalid or missing --target-id '{request.TargetId}'. A non-empty GUID is required.");
                return;
            }

            Guid? expectedIdentityId = null;
            if (!string.IsNullOrWhiteSpace(request.Id))
            {
                if (!Guid.TryParse(request.Id, out var parsed) || parsed == Guid.Empty)
                {
                    result.Errors.Add($"Invalid --id '{request.Id}'.");
                    return;
                }
                expectedIdentityId = parsed;
            }

            var target = QueryTarget(logicalName, idAttribute, targetId);
            if (target == null)
            {
                result.Errors.Add($"Target {targetType} '{targetId:D}' was not found.");
                return;
            }

            var targetName = target.GetAttributeValue<string>("name") ?? targetId.ToString("D");
            if (target.GetAttributeValue<bool?>("ismanaged") == true)
            {
                result.Errors.Add($"Target {targetType} '{targetName}' ({targetId:D}) is managed and cannot be unbound.");
                return;
            }

            var previousIdentityId = target.GetAttributeValue<EntityReference>("managedidentityid")?.Id;
            result.IdentityId = previousIdentityId;
            result.BindingChange = new ManagedIdentityBindingChange
            {
                TargetType = targetType,
                TargetLogicalName = logicalName,
                TargetId = targetId,
                TargetName = targetName,
                PreviousIdentityId = previousIdentityId,
                NewIdentityId = null
            };

            if (!previousIdentityId.HasValue)
            {
                result.BindingChange.VerifiedIdentityId = null;
                result.BindingChange.Verified = true;
                result.Warnings.Add($"Target {targetType} '{targetName}' is not bound to any managed identity.");
                result.Succeeded = true;
                return;
            }

            if (expectedIdentityId.HasValue && previousIdentityId.Value != expectedIdentityId.Value)
            {
                result.Errors.Add($"Target {targetType} '{targetName}' is bound to '{previousIdentityId.Value:D}', not '{expectedIdentityId.Value:D}'.");
                return;
            }

            if (!IsManagedIdentityLookupUpdatable(logicalName, result))
            {
                return;
            }

            // Inspect sibling bindings to report what remains bound (never touch other bindings and never delete the identity).
            var allBindings = QueryBindingsForIdentity(previousIdentityId.Value);
            foreach (var binding in allBindings)
            {
                if (!(binding.LogicalName == logicalName && binding.TargetId == targetId))
                {
                    result.RemainingBindings.Add(binding);
                }
            }

            if (result.RemainingBindings.Count > 0)
            {
                result.Warnings.Add($"Managed identity '{previousIdentityId.Value:D}' remains bound to {result.RemainingBindings.Count} other target(s) and will NOT be deleted.");
            }
            else
            {
                result.Warnings.Add($"Unbind only clears the lookup on {targetType} '{targetName}'; managed identity '{previousIdentityId.Value:D}' will NOT be deleted.");
            }

            if (request.DryRun)
            {
                result.Succeeded = true;
                return;
            }

            if (confirm != null && !confirm($"Unbind managed identity '{previousIdentityId.Value:D}' from {targetType} '{targetName}' ({targetId:D})?"))
            {
                result.Cancelled = true;
                return;
            }

            var update = new Entity(logicalName)
            {
                [idAttribute] = targetId,
                ["managedidentityid"] = null
            };
            var updateRequest = new UpdateRequest { Target = update };
            if (!string.IsNullOrWhiteSpace(request.Solution))
            {
                updateRequest.Parameters.Add("SolutionUniqueName", request.Solution.Trim());
            }

            _orgService.Execute(updateRequest);

            var verifiedTarget = _orgService.Retrieve(logicalName, targetId, new ColumnSet("managedidentityid", "name"));
            var verifiedId = verifiedTarget?.GetAttributeValue<EntityReference>("managedidentityid")?.Id;
            result.BindingChange.VerifiedIdentityId = verifiedId;
            result.BindingChange.Verified = verifiedId == null;
            if (!result.BindingChange.Verified)
            {
                result.Errors.Add($"Post-unbind verification failed on {targetType} '{targetName}': expected null, observed '{verifiedId?.ToString("D")}'.");
                return;
            }

            result.Succeeded = true;
        }

        private void ExecuteDelete(ManagedIdentityRequest request, ManagedIdentityResult result, Func<string, bool>? confirm)
        {
            if (!Guid.TryParse(request.Id, out var id) || id == Guid.Empty)
            {
                result.Errors.Add($"Invalid or missing --id '{request.Id}'. Managed identity GUID is required.");
                return;
            }

            var existing = QueryIdentityById(id);
            if (existing == null)
            {
                result.Errors.Add($"Managed identity '{id:D}' was not found.");
                return;
            }

            var summary = ToSummary(existing);
            var bindings = QueryBindingsForIdentity(id);
            summary.Bindings.AddRange(bindings);
            result.IdentityId = id;
            result.Identity = summary;

            if (summary.IsManaged)
            {
                result.Errors.Add($"Managed identity '{summary.Name}' ({id:D}) is managed and cannot be deleted.");
                return;
            }

            if (bindings.Count > 0)
            {
                result.BlockingBindings.AddRange(bindings);
                var bindingSummary = string.Join(", ", bindings.Select(b => $"{b.TargetType}:{b.TargetName}({b.TargetId:D})"));
                result.Errors.Add($"Cannot delete managed identity '{summary.Name}' ({id:D}) because it is still bound to {bindings.Count} target(s): {bindingSummary}.");
                return;
            }

            if (request.DryRun)
            {
                result.Succeeded = true;
                result.Warnings.Add($"Dry-run: managed identity '{summary.Name}' ({id:D}) has 0 bindings and can be deleted.");
                return;
            }

            if (confirm != null && !confirm($"Delete managed identity '{summary.Name}' ({id:D})?"))
            {
                result.Cancelled = true;
                return;
            }

            _orgService.Execute(new DeleteRequest
            {
                Target = new EntityReference("managedidentity", id)
            });

            result.Deleted = true;
            result.Succeeded = true;
        }

        private static bool ValidateExpectedTenant(Guid tenantId, string? expectedTenantIdRaw, ManagedIdentityResult result)
        {
            if (string.IsNullOrWhiteSpace(expectedTenantIdRaw)) return true;

            if (!Guid.TryParse(expectedTenantIdRaw, out var expectedTenantId) || expectedTenantId == Guid.Empty)
            {
                result.Errors.Add($"Invalid --expected-tenant-id '{expectedTenantIdRaw}'.");
                return false;
            }

            if (tenantId != expectedTenantId)
            {
                result.Errors.Add($"Tenant mismatch: provided tenant '{tenantId:D}' does not match expected environment tenant '{expectedTenantId:D}'.");
                return false;
            }

            return true;
        }

        private bool IsManagedIdentityLookupUpdatable(string targetLogicalName, ManagedIdentityResult result)
        {
            try
            {
                var response = _orgService.Execute(new RetrieveAttributeRequest
                {
                    EntityLogicalName = targetLogicalName,
                    LogicalName = "managedidentityid",
                    RetrieveAsIfPublished = true
                });

                if (response is RetrieveAttributeResponse attrResponse && attrResponse.AttributeMetadata != null)
                {
                    if (attrResponse.AttributeMetadata.IsValidForUpdate == false)
                    {
                        result.Errors.Add($"Attribute '{targetLogicalName}.managedidentityid' does not allow update in this organization.");
                        return false;
                    }
                }
            }
            catch
            {
                // If attribute metadata check is unavailable in the caller's environment, allow UpdateRequest to enforce platform rules.
            }

            return true;
        }

        private Entity? QueryIdentityById(Guid id)
        {
            var query = new QueryExpression("managedidentity")
            {
                ColumnSet = new ColumnSet("managedidentityid", "name", "tenantid", "applicationid", "credentialsource", "subjectscope", "version", "ismanaged"),
                TopCount = 1
            };
            query.Criteria.AddCondition("managedidentityid", ConditionOperator.Equal, id);
            return _orgService.RetrieveMultiple(query)?.Entities.FirstOrDefault();
        }

        private List<Entity> QueryIdentityByTenantAndApp(Guid tenantId, Guid applicationId)
        {
            var query = new QueryExpression("managedidentity")
            {
                ColumnSet = new ColumnSet("managedidentityid", "name", "tenantid", "applicationid", "credentialsource", "subjectscope", "version", "ismanaged")
            };
            query.Criteria.AddCondition("tenantid", ConditionOperator.Equal, tenantId);
            query.Criteria.AddCondition("applicationid", ConditionOperator.Equal, applicationId);
            return _orgService.RetrieveMultiple(query)?.Entities.ToList() ?? new List<Entity>();
        }

        private Entity? QueryTarget(string logicalName, string idAttribute, Guid targetId)
        {
            var columns = logicalName == "pluginassembly"
                ? new ColumnSet("pluginassemblyid", "name", "managedidentityid", "publickeytoken", "ismanaged")
                : new ColumnSet("pluginpackageid", "name", "managedidentityid", "ismanaged");

            var query = new QueryExpression(logicalName)
            {
                ColumnSet = columns,
                TopCount = 1
            };
            query.Criteria.AddCondition(idAttribute, ConditionOperator.Equal, targetId);
            return _orgService.RetrieveMultiple(query)?.Entities.FirstOrDefault();
        }

        private List<ManagedIdentityBinding> QueryBindingsForIdentity(Guid identityId)
        {
            var bindings = new List<ManagedIdentityBinding>();

            var assemblyQuery = new QueryExpression("pluginassembly")
            {
                ColumnSet = new ColumnSet("pluginassemblyid", "name", "managedidentityid", "publickeytoken", "ismanaged")
            };
            assemblyQuery.Criteria.AddCondition("managedidentityid", ConditionOperator.Equal, identityId);
            var assemblies = _orgService.RetrieveMultiple(assemblyQuery)?.Entities;
            if (assemblies != null)
            {
                foreach (var asm in assemblies)
                {
                    bindings.Add(new ManagedIdentityBinding
                    {
                        TargetType = "assembly",
                        LogicalName = "pluginassembly",
                        TargetId = asm.Id,
                        TargetName = asm.GetAttributeValue<string>("name") ?? asm.Id.ToString("D"),
                        IsManaged = asm.GetAttributeValue<bool?>("ismanaged") ?? false,
                        PublicKeyToken = asm.GetAttributeValue<string>("publickeytoken")
                    });
                }
            }

            var packageQuery = new QueryExpression("pluginpackage")
            {
                ColumnSet = new ColumnSet("pluginpackageid", "name", "managedidentityid", "ismanaged")
            };
            packageQuery.Criteria.AddCondition("managedidentityid", ConditionOperator.Equal, identityId);
            var packages = _orgService.RetrieveMultiple(packageQuery)?.Entities;
            if (packages != null)
            {
                foreach (var pkg in packages)
                {
                    bindings.Add(new ManagedIdentityBinding
                    {
                        TargetType = "package",
                        LogicalName = "pluginpackage",
                        TargetId = pkg.Id,
                        TargetName = pkg.GetAttributeValue<string>("name") ?? pkg.Id.ToString("D"),
                        IsManaged = pkg.GetAttributeValue<bool?>("ismanaged") ?? false
                    });
                }
            }

            return bindings;
        }

        private Dictionary<Guid, List<ManagedIdentityBinding>> QueryAllBindingsGroupedByIdentity()
        {
            var map = new Dictionary<Guid, List<ManagedIdentityBinding>>();

            var assemblyQuery = new QueryExpression("pluginassembly")
            {
                ColumnSet = new ColumnSet("pluginassemblyid", "name", "managedidentityid", "publickeytoken", "ismanaged")
            };
            assemblyQuery.Criteria.AddCondition("managedidentityid", ConditionOperator.NotNull);
            var assemblies = _orgService.RetrieveMultiple(assemblyQuery)?.Entities;
            if (assemblies != null)
            {
                foreach (var asm in assemblies)
                {
                    var miId = asm.GetAttributeValue<EntityReference>("managedidentityid")?.Id ?? Guid.Empty;
                    if (miId == Guid.Empty) continue;
                    if (!map.TryGetValue(miId, out var list))
                    {
                        list = new List<ManagedIdentityBinding>();
                        map[miId] = list;
                    }
                    list.Add(new ManagedIdentityBinding
                    {
                        TargetType = "assembly",
                        LogicalName = "pluginassembly",
                        TargetId = asm.Id,
                        TargetName = asm.GetAttributeValue<string>("name") ?? asm.Id.ToString("D"),
                        IsManaged = asm.GetAttributeValue<bool?>("ismanaged") ?? false,
                        PublicKeyToken = asm.GetAttributeValue<string>("publickeytoken")
                    });
                }
            }

            var packageQuery = new QueryExpression("pluginpackage")
            {
                ColumnSet = new ColumnSet("pluginpackageid", "name", "managedidentityid", "ismanaged")
            };
            packageQuery.Criteria.AddCondition("managedidentityid", ConditionOperator.NotNull);
            var packages = _orgService.RetrieveMultiple(packageQuery)?.Entities;
            if (packages != null)
            {
                foreach (var pkg in packages)
                {
                    var miId = pkg.GetAttributeValue<EntityReference>("managedidentityid")?.Id ?? Guid.Empty;
                    if (miId == Guid.Empty) continue;
                    if (!map.TryGetValue(miId, out var list))
                    {
                        list = new List<ManagedIdentityBinding>();
                        map[miId] = list;
                    }
                    list.Add(new ManagedIdentityBinding
                    {
                        TargetType = "package",
                        LogicalName = "pluginpackage",
                        TargetId = pkg.Id,
                        TargetName = pkg.GetAttributeValue<string>("name") ?? pkg.Id.ToString("D"),
                        IsManaged = pkg.GetAttributeValue<bool?>("ismanaged") ?? false
                    });
                }
            }

            return map;
        }

        private static ManagedIdentitySummary ToSummary(Entity entity)
        {
            return new ManagedIdentitySummary
            {
                Id = entity.Id,
                Name = entity.GetAttributeValue<string>("name") ?? entity.Id.ToString("D"),
                TenantId = entity.GetAttributeValue<Guid?>("tenantid"),
                ApplicationId = entity.GetAttributeValue<Guid?>("applicationid"),
                CredentialSource = entity.GetAttributeValue<OptionSetValue>("credentialsource")?.Value,
                SubjectScope = entity.GetAttributeValue<OptionSetValue>("subjectscope")?.Value,
                Version = entity.GetAttributeValue<int?>("version"),
                IsManaged = entity.GetAttributeValue<bool?>("ismanaged") ?? false
            };
        }

        public static Task RunCliAsync(ServerCommandArgs settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            var handler = new TaskServerManagedIdentity(settings.ServiceClient);
            var request = new ManagedIdentityRequest
            {
                Action = settings.Action ?? string.Empty,
                Id = settings.Id,
                TenantId = settings.IdentityTenantId,
                ExpectedTenantId = settings.ExpectedTenantId,
                ApplicationId = settings.ApplicationId,
                Name = settings.Name,
                TargetType = settings.TargetType,
                TargetId = settings.TargetId,
                Solution = settings.Solution,
                DryRun = settings.DryRun
            };

            Func<string, bool>? confirm = null;
            if (!settings.DryRun && !settings.Yes)
            {
                confirm = prompt => AnsiConsole.Confirm(prompt, defaultValue: false);
            }

            var result = handler.Execute(request, confirm);
            RenderResult(result);

            if (result.Cancelled)
            {
                SpectreLog.ActionWithLevel1(CliAction.DO_NOTHING, "ManagedIdentity", "Cancelled by user");
                return Task.CompletedTask;
            }

            if (!result.Succeeded)
            {
                throw new DevKitDeploymentException(result.Errors.FirstOrDefault() ?? $"ManagedIdentity action '{result.Action}' failed.");
            }

            return Task.CompletedTask;
        }

        private static void RenderResult(ManagedIdentityResult result)
        {
            SpectreLog.WriteLine();
            SpectreLog.WriteHighLight("ManagedIdentity: ", result.Action, result.DryRun ? " (DRY-RUN)" : "");

            foreach (var warning in result.Warnings)
            {
                SpectreLog.ActionWithLevel1("Warning", warning);
            }

            foreach (var error in result.Errors)
            {
                SpectreLog.ActionError(error);
            }

            if (result.Identities.Count > 0)
            {
                foreach (var mi in result.Identities)
                {
                    SpectreLog.ActionWithLevel1("Identity", $"{mi.Name} ({mi.Id:D}) tenant={mi.TenantId:D} app={mi.ApplicationId:D} bindings={mi.BindingCount}");
                }
            }

            if (result.Identity != null && result.Identities.Count == 0)
            {
                var mi = result.Identity;
                SpectreLog.ActionWithLevel1("Identity", $"{mi.Name} ({mi.Id:D}) tenant={mi.TenantId:D} app={mi.ApplicationId:D} managed={mi.IsManaged}");
                foreach (var b in mi.Bindings)
                {
                    SpectreLog.ActionWithLevel2("Binding", b.TargetType, $"{b.TargetName} ({b.TargetId:D})");
                }
            }

            if (result.BindingChange != null)
            {
                var bc = result.BindingChange;
                SpectreLog.ActionWithLevel1("BindingChange",
                    $"{bc.TargetType} '{bc.TargetName}' ({bc.TargetId:D}): {bc.PreviousIdentityId?.ToString("D") ?? "none"} -> {bc.NewIdentityId?.ToString("D") ?? "none"} (verified={bc.Verified})");
            }
        }
    }
}
