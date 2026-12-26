#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SolutionPackaging
{
    internal sealed record CustomConnectorExtractResult(
        Guid ConnectorId,
        string Name,
        string DisplayName,
        string OpenApiDefinitionJson,
        string? ConnectionParametersJson,
        string? PolicyTemplateInstancesJson,
        bool IsManaged,
        string? ConnectionParameterSetsJson = null,
        string? CustomCodeBlobContent = null,
        string? ScriptOperationsJson = null,
        string? IconBlob = null,
        string? IconBrandColor = null,
        string? CapabilitiesJson = null);

    internal sealed record CustomConnectorDeployResult(
        bool Success,
        string ConnectorName,
        MiniSolutionImportResult ImportResult,
        string[] PostDeployChecklist);

    internal sealed record ConfigReplayTableResult(
        string EntityLogicalName,
        int SourceCount,
        int CreatedCount,
        int PreservedGuidCount,
        int RemappedGuidCount,
        int ActivatedCount,
        string[] Warnings,
        int SkippedExistingCount = 0);

    internal sealed record TableMetadataPolicy(
        string PrimaryIdAttribute,
        HashSet<string>? ValidForCreateAttributes);

    /// <summary>
    /// Phase 8 (Solution REA):
    /// 1. Custom Connector (componenttype=372) extract &amp; Unmanaged deploy via MiniSolutionZipBuilder + auto-delete temp solution.
    /// 2. Metadata-aware, idempotent parent-before-child replay for Enterprise Config tables
    ///    (queue, template, sla/slaitem, routingrule/item, convertrule/item) and optional custom seed tables
    ///    with GUID preservation and dependency-ordered activation (items created before parent activation).
    /// </summary>
    internal static class EnterpriseConfigReplayHelper
    {
        public static readonly string[] CanonicalEnterpriseConfigOrder =
        [
            "queue",
            "template",
            "sla",
            "slaitem",
            "routingrule",
            "routingruleitem",
            "convertrule",
            "convertruleitem"
        ];

        // Parent tables whose child items must be created while parent is Draft, then parent activated after children.
        private static readonly Dictionary<string, (string ChildTable, int ActiveState, int ActiveStatus)> DeferredActivationParents =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["sla"] = ("slaitem", 1, 2),
                ["routingrule"] = ("routingruleitem", 1, 2),
                ["convertrule"] = ("convertruleitem", 1, 2)
            };

        private static readonly HashSet<string> ReadOnlySystemAttributes = new(StringComparer.OrdinalIgnoreCase)
        {
            "createdon",
            "createdby",
            "createdonbehalfby",
            "modifiedon",
            "modifiedby",
            "modifiedonbehalfby",
            "versionnumber",
            "overriddencreatedon",
            "importsequencenumber",
            "utcconversiontimezonecode",
            "timezoneruleversionnumber",
            "owningbusinessunit",
            "owningteam",
            "owninguser",
            "ownerid",
            "statecode",
            "statuscode",
            "ismanaged",
            "componentstate",
            "solutionid",
            "overwritetime"
        };

        public static CustomConnectorExtractResult ExtractCustomConnector(IOrganizationService orgService, Guid connectorId)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (connectorId == Guid.Empty)
                throw new ArgumentException("connectorId cannot be empty.", nameof(connectorId));

            // P2-08: Include extended connector columns (fallback to core columns if an older org lacks optional columns)
            Entity? row;
            try
            {
                row = orgService.Retrieve(
                    "connector",
                    connectorId,
                    new ColumnSet(
                        "connectorid", "name", "displayname", "openapidefinition",
                        "connectionparameters", "connectionparametersets", "policytemplateinstances",
                        "customcodeblobcontent", "scriptoperations", "iconblob", "iconbrandcolor",
                        "capabilities", "ismanaged"));
            }
            catch
            {
                row = orgService.Retrieve(
                    "connector",
                    connectorId,
                    new ColumnSet("connectorid", "name", "displayname", "openapidefinition", "connectionparameters", "policytemplateinstances", "ismanaged"));
            }

            if (row == null)
                throw new InvalidOperationException($"Custom Connector '{connectorId:D}' was not found.");

            var name = row.GetAttributeValue<string>("name")?.Trim() ?? connectorId.ToString("D");
            var displayName = row.GetAttributeValue<string>("displayname")?.Trim() ?? name;
            var openApi = row.GetAttributeValue<string>("openapidefinition") ?? "";

            return new CustomConnectorExtractResult(
                ConnectorId: row.Id,
                Name: name,
                DisplayName: displayName,
                OpenApiDefinitionJson: openApi,
                ConnectionParametersJson: row.GetAttributeValue<string>("connectionparameters"),
                PolicyTemplateInstancesJson: row.GetAttributeValue<string>("policytemplateinstances"),
                IsManaged: row.GetAttributeValue<bool>("ismanaged"),
                ConnectionParameterSetsJson: row.GetAttributeValue<string>("connectionparametersets"),
                CustomCodeBlobContent: row.GetAttributeValue<string>("customcodeblobcontent"),
                ScriptOperationsJson: row.GetAttributeValue<string>("scriptoperations"),
                IconBlob: row.GetAttributeValue<string>("iconblob"),
                IconBrandColor: row.GetAttributeValue<string>("iconbrandcolor"),
                CapabilitiesJson: row.GetAttributeValue<string>("capabilities"));
        }

        public static async Task<CustomConnectorDeployResult> DeployCustomConnectorAsync(
            McpExecutionContext context,
            IOrganizationService targetOrgService,
            CustomConnectorExtractResult extracted,
            MiniSolutionPublisher targetPublisher,
            string targetSolutionUniqueName,
            CancellationToken cancellationToken = default,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(extracted);
            ArgumentNullException.ThrowIfNull(targetPublisher);
            if (string.IsNullOrWhiteSpace(targetSolutionUniqueName))
                throw new ArgumentException("targetSolutionUniqueName is required.", nameof(targetSolutionUniqueName));

            var tempSolutionName = MiniSolutionZipBuilder.GenerateTempSolutionUniqueName();
            var metadata = new MiniSolutionMetadata(
                UniqueName: tempSolutionName,
                DisplayName: $"DevKit REA Temp Connector ({extracted.Name})",
                Version: "1.0.0.0",
                Publisher: targetPublisher);

            var zipBytes = MiniSolutionZipBuilder.BuildCustomConnectorZip(
                metadata: metadata,
                connectorName: extracted.Name,
                displayName: extracted.DisplayName,
                openApiDefinitionJson: extracted.OpenApiDefinitionJson,
                connectionParametersJson: extracted.ConnectionParametersJson,
                policyTemplateInstancesJson: extracted.PolicyTemplateInstancesJson);

            var importResult = await MiniSolutionImporter.ImportAsync(
                context: context,
                orgService: targetOrgService,
                zipBytes: zipBytes,
                tempSolutionUniqueName: tempSolutionName,
                targetSolutionUniqueName: targetSolutionUniqueName,
                cancellationToken: cancellationToken,
                askUser: askUser).ConfigureAwait(false);

            var checklist = new List<string>
            {
                $"Re-enter OAuth 2.0 Client Secret / API Key for Custom Connector '{extracted.DisplayName}' ({extracted.Name}) on env_target (secrets cannot be read from env_source).",
                $"Create and authorize a Connection for '{extracted.DisplayName}' on env_target before activating dependent Cloud Flows or Canvas Apps."
            };

            // P2-08: Explicitly surface extended connector metadata gaps that require review/re-upload
            if (!string.IsNullOrWhiteSpace(extracted.CustomCodeBlobContent) || !string.IsNullOrWhiteSpace(extracted.ScriptOperationsJson))
                checklist.Add($"Custom Connector '{extracted.Name}' contains custom C# script code (customcodeblobcontent/scriptoperations); verify and re-upload custom code in Power Apps maker portal.");
            if (!string.IsNullOrWhiteSpace(extracted.ConnectionParameterSetsJson))
                checklist.Add($"Custom Connector '{extracted.Name}' uses multi-auth connectionparametersets; verify security tabs on env_target.");
            if (!string.IsNullOrWhiteSpace(extracted.IconBlob) || !string.IsNullOrWhiteSpace(extracted.IconBrandColor))
                checklist.Add($"Custom Connector '{extracted.Name}' has custom icon/brand color metadata; verify icon appearance in maker portal.");
            if (!string.IsNullOrWhiteSpace(extracted.CapabilitiesJson))
                checklist.Add($"Custom Connector '{extracted.Name}' declares capabilities JSON; verify connector capabilities on env_target.");

            return new CustomConnectorDeployResult(
                Success: importResult.Success,
                ConnectorName: extracted.Name,
                ImportResult: importResult,
                PostDeployChecklist: checklist.ToArray());
        }

        internal static TableMetadataPolicy ResolveTableMetadataPolicy(IOrganizationService orgService, string entityLogicalName)
        {
            var fallbackPk = $"{entityLogicalName}id";
            try
            {
                var resp = DataverseMutationExecutor.ExecuteReadOnly(
                    orgService,
                    new RetrieveEntityRequest
                    {
                        LogicalName = entityLogicalName,
                        EntityFilters = EntityFilters.Attributes
                    }) as RetrieveEntityResponse;

                var meta = resp?.EntityMetadata;
                if (meta != null)
                {
                    var pk = string.IsNullOrWhiteSpace(meta.PrimaryIdAttribute) ? fallbackPk : meta.PrimaryIdAttribute;
                    HashSet<string>? validForCreate = null;
                    if (meta.Attributes is { Length: > 0 })
                    {
                        validForCreate = new HashSet<string>(
                            meta.Attributes
                                .Where(a => a.IsValidForCreate == true && !string.IsNullOrWhiteSpace(a.LogicalName))
                                .Select(a => a.LogicalName!),
                            StringComparer.OrdinalIgnoreCase);
                    }
                    return new TableMetadataPolicy(pk, validForCreate);
                }
            }
            catch
            {
                // Mocked or minimal services without RetrieveEntityRequest fall back cleanly
            }

            return new TableMetadataPolicy(fallbackPk, null);
        }

        /// <summary>
        /// Clones a source config/seed-data record for creation on env_target:
        /// uses metadata PrimaryIdAttribute &amp; IsValidForCreate when available (P1-08),
        /// strips read-only system attributes, remaps EntityReference GUIDs via IdMapStore,
        /// and preserves the original record GUID when available.
        /// </summary>
        public static Entity PrepareTargetRecord(
            IOrganizationService targetOrgService,
            Entity sourceRecord,
            IdMapStore? idMap,
            out GuidPreservationDecision guidDecision,
            TableMetadataPolicy? metadataPolicy = null)
        {
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(sourceRecord);

            var policy = metadataPolicy ?? ResolveTableMetadataPolicy(targetOrgService, sourceRecord.LogicalName);
            var primaryKeyAttr = policy.PrimaryIdAttribute;
            var clone = new Entity(sourceRecord.LogicalName);

            foreach (var attr in sourceRecord.Attributes)
            {
                if (ReadOnlySystemAttributes.Contains(attr.Key) ||
                    string.Equals(attr.Key, primaryKeyAttr, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (policy.ValidForCreateAttributes != null && !policy.ValidForCreateAttributes.Contains(attr.Key))
                    continue;

                if (attr.Value is EntityReference er && idMap != null && idMap.TryResolve(er.Id, out var mappedId))
                {
                    clone[attr.Key] = new EntityReference(er.LogicalName, mappedId);
                }
                else
                {
                    clone[attr.Key] = attr.Value;
                }
            }

            guidDecision = GuidPreservationHelper.ApplyCreateId(targetOrgService, clone, sourceRecord.Id);
            return clone;
        }

        /// <summary>
        /// Replays a list of config or seed-data records for one table onto env_target,
        /// preserving original GUIDs where possible, skipping already-present records for idempotency (P1-08),
        /// and recording any remapped GUIDs in IdMapStore.
        /// </summary>
        public static ConfigReplayTableResult ReplayTableRecords(
            McpExecutionContext context,
            IOrganizationService targetOrgService,
            string entityLogicalName,
            IReadOnlyList<Entity> sourceRecords,
            IdMapStore? idMap = null,
            bool activateAfterCreate = false,
            int activeStateCode = 1,
            int activeStatusCode = 2,
            bool skipExistingOnTarget = true,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(sourceRecords);

            var policy = ResolveTableMetadataPolicy(targetOrgService, entityLogicalName);
            var createdCount = 0;
            var skippedExistingCount = 0;
            var preservedCount = 0;
            var remappedCount = 0;
            var activatedCount = 0;
            var warnings = new List<string>();

            foreach (var src in sourceRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // P1-08: Idempotent re-run guard — if already mapped in IdMapStore or already exists on target, skip creating duplicate
                    if (skipExistingOnTarget)
                    {
                        if (idMap != null && idMap.TryResolve(src.Id, out _))
                        {
                            skippedExistingCount++;
                            continue;
                        }
                        if (src.Id != Guid.Empty && RecordExistsOnTarget(targetOrgService, entityLogicalName, src.Id, policy.PrimaryIdAttribute))
                        {
                            skippedExistingCount++;
                            continue;
                        }
                    }

                    var target = PrepareTargetRecord(targetOrgService, src, idMap, out var decision, policy);
                    var createdId = DataverseMutationExecutor.Create(context, targetOrgService, target);
                    createdCount++;

                    if (decision.Preserve && createdId == src.Id)
                    {
                        preservedCount++;
                    }
                    else if (GuidPreservationHelper.RecordIfChanged(idMap, src.Id, createdId, entityLogicalName))
                    {
                        remappedCount++;
                    }

                    if (activateAfterCreate)
                    {
                        try
                        {
                            DataverseMutationExecutor.Execute(
                                context,
                                targetOrgService,
                                new SetStateRequest
                                {
                                    EntityMoniker = new EntityReference(entityLogicalName, createdId),
                                    State = new OptionSetValue(activeStateCode),
                                    Status = new OptionSetValue(activeStatusCode)
                                });
                            activatedCount++;
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            warnings.Add($"Created {entityLogicalName} '{createdId:D}' but activation failed: {ex.Message}");
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    warnings.Add($"Failed to replay {entityLogicalName} '{src.Id:D}': {ex.Message}");
                }
            }

            return new ConfigReplayTableResult(
                EntityLogicalName: entityLogicalName,
                SourceCount: sourceRecords.Count,
                CreatedCount: createdCount,
                PreservedGuidCount: preservedCount,
                RemappedGuidCount: remappedCount,
                ActivatedCount: activatedCount,
                Warnings: warnings.ToArray(),
                SkippedExistingCount: skippedExistingCount);
        }

        /// <summary>
        /// Orchestrates multi-table Enterprise Config replay strictly in <see cref="CanonicalEnterpriseConfigOrder"/>:
        /// queue -> template -> sla -> slaitem -> (activate sla) -> routingrule -> routingruleitem -> (activate routingrule)
        /// -> convertrule -> convertruleitem -> (activate convertrule) -> any additional custom seed tables (P1-08).
        /// </summary>
        public static IReadOnlyList<ConfigReplayTableResult> ReplayEnterpriseConfigBundle(
            McpExecutionContext context,
            IOrganizationService targetOrgService,
            IReadOnlyDictionary<string, IReadOnlyList<Entity>> recordsByTable,
            IdMapStore? idMap = null,
            bool activateParentsAfterChildren = true,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(recordsByTable);

            var results = new List<ConfigReplayTableResult>();
            var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var createdParentIds = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);

            foreach (var table in CanonicalEnterpriseConfigOrder)
            {
                if (!recordsByTable.TryGetValue(table, out var rows) || rows == null || rows.Count == 0)
                    continue;

                processed.Add(table);
                var res = ReplayTableRecords(
                    context,
                    targetOrgService,
                    table,
                    rows,
                    idMap: idMap,
                    activateAfterCreate: false,
                    skipExistingOnTarget: true,
                    cancellationToken: cancellationToken);
                results.Add(res);

                if (DeferredActivationParents.ContainsKey(table))
                {
                    createdParentIds[table] = rows
                        .Select(r => idMap != null && idMap.TryResolve(r.Id, out var mapped) ? mapped : r.Id)
                        .Where(id => id != Guid.Empty)
                        .ToList();
                }

                // After creating a child item table, activate its parent table records
                if (activateParentsAfterChildren)
                {
                    foreach (var kv in DeferredActivationParents)
                    {
                        if (string.Equals(kv.Value.ChildTable, table, StringComparison.OrdinalIgnoreCase) &&
                            createdParentIds.TryGetValue(kv.Key, out var parentIds))
                        {
                            ActivateParentRecords(context, targetOrgService, kv.Key, parentIds, kv.Value.ActiveState, kv.Value.ActiveStatus, cancellationToken);
                            createdParentIds.Remove(kv.Key);
                        }
                    }
                }
            }

            // Activate any remaining parent tables that had no child items
            if (activateParentsAfterChildren)
            {
                foreach (var kv in createdParentIds)
                {
                    var policy = DeferredActivationParents[kv.Key];
                    ActivateParentRecords(context, targetOrgService, kv.Key, kv.Value, policy.ActiveState, policy.ActiveStatus, cancellationToken);
                }
            }

            // Replay any additional custom seed-data tables
            foreach (var kv in recordsByTable)
            {
                if (processed.Contains(kv.Key) || kv.Value == null || kv.Value.Count == 0)
                    continue;
                results.Add(ReplayTableRecords(
                    context,
                    targetOrgService,
                    kv.Key,
                    kv.Value,
                    idMap: idMap,
                    activateAfterCreate: false,
                    skipExistingOnTarget: true,
                    cancellationToken: cancellationToken));
            }

            return results;
        }

        private static void ActivateParentRecords(
            McpExecutionContext context,
            IOrganizationService targetOrgService,
            string parentEntity,
            List<Guid> parentIds,
            int activeState,
            int activeStatus,
            CancellationToken cancellationToken)
        {
            foreach (var pid in parentIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    DataverseMutationExecutor.Execute(
                        context,
                        targetOrgService,
                        new SetStateRequest
                        {
                            EntityMoniker = new EntityReference(parentEntity, pid),
                            State = new OptionSetValue(activeState),
                            Status = new OptionSetValue(activeStatus)
                        });
                }
                catch
                {
                    // Best-effort activation; partial errors are non-fatal
                }
            }
        }

        private static bool RecordExistsOnTarget(IOrganizationService targetOrgService, string entityLogicalName, Guid id, string primaryIdAttr)
        {
            try
            {
                var existing = targetOrgService.Retrieve(entityLogicalName, id, new ColumnSet(primaryIdAttr));
                return existing != null && existing.Id != Guid.Empty;
            }
            catch
            {
                return false;
            }
        }
    }
}
