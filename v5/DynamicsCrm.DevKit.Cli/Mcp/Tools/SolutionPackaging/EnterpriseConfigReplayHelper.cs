#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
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
        bool IsManaged);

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
        string[] Warnings);

    /// <summary>
    /// Phase 8 (Solution REA):
    /// 1. Custom Connector (componenttype=372) extract &amp; Unmanaged deploy via MiniSolutionZipBuilder + auto-delete temp solution.
    /// 2. Parent-before-child replay for Enterprise Config tables (queue, template, sla/slaitem, routingrule/item, convertrule/item)
    ///    and optional custom Configuration / Seed Data tables with original record GUID preservation.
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

            var row = orgService.Retrieve(
                "connector",
                connectorId,
                new ColumnSet("connectorid", "name", "displayname", "openapidefinition", "connectionparameters", "policytemplateinstances", "ismanaged"))
                ?? throw new InvalidOperationException($"Custom Connector '{connectorId:D}' was not found.");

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
                IsManaged: row.GetAttributeValue<bool>("ismanaged"));
        }

        public static async Task<CustomConnectorDeployResult> DeployCustomConnectorAsync(
            McpExecutionContext context,
            IOrganizationService targetOrgService,
            CustomConnectorExtractResult extracted,
            MiniSolutionPublisher targetPublisher,
            string targetSolutionUniqueName,
            CancellationToken cancellationToken = default)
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
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var checklist = new[]
            {
                $"Re-enter OAuth 2.0 Client Secret / API Key for Custom Connector '{extracted.DisplayName}' ({extracted.Name}) on env_target (secrets cannot be read from env_source).",
                $"Create and authorize a Connection for '{extracted.DisplayName}' on env_target before activating dependent Cloud Flows or Canvas Apps."
            };

            return new CustomConnectorDeployResult(
                Success: importResult.Success,
                ConnectorName: extracted.Name,
                ImportResult: importResult,
                PostDeployChecklist: checklist);
        }

        /// <summary>
        /// Clones a source config/seed-data record for creation on env_target:
        /// strips read-only system attributes, remaps EntityReference GUIDs via IdMapStore,
        /// and preserves the original record GUID when available.
        /// </summary>
        public static Entity PrepareTargetRecord(
            IOrganizationService targetOrgService,
            Entity sourceRecord,
            IdMapStore? idMap,
            out GuidPreservationDecision guidDecision)
        {
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(sourceRecord);

            var primaryKeyAttr = $"{sourceRecord.LogicalName}id";
            var clone = new Entity(sourceRecord.LogicalName);

            foreach (var attr in sourceRecord.Attributes)
            {
                if (ReadOnlySystemAttributes.Contains(attr.Key) ||
                    string.Equals(attr.Key, primaryKeyAttr, StringComparison.OrdinalIgnoreCase))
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
        /// preserving original GUIDs where possible and recording any remapped GUIDs in IdMapStore.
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
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(sourceRecords);

            var createdCount = 0;
            var preservedCount = 0;
            var remappedCount = 0;
            var activatedCount = 0;
            var warnings = new List<string>();

            foreach (var src in sourceRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var target = PrepareTargetRecord(targetOrgService, src, idMap, out var decision);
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
                Warnings: warnings.ToArray());
        }
    }
}
