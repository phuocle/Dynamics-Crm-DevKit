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
using System.ServiceModel;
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
        string? CapabilitiesJson = null,
        bool ExtendedMetadataFallback = false,
        string? FallbackWarning = null);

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
        int SkippedExistingCount = 0,
        int CollisionCount = 0,
        int FailedCount = 0,
        IReadOnlyList<Guid>? CreatedIds = null,
        IReadOnlyList<Guid>? BlockedSourceIds = null,
        IReadOnlyList<Guid>? VerifiedExistingIds = null);

    internal sealed record TableMetadataPolicy(
        string PrimaryIdAttribute,
        HashSet<string>? ValidForCreateAttributes);

    /// <summary>
    /// Phase 8 (Solution REA):
    /// 1. Custom Connector (componenttype=372) extract &amp; Unmanaged deploy via MiniSolutionZipBuilder + auto-delete temp solution.
    /// 2. Metadata-aware, idempotent parent-before-child replay for Enterprise Config tables
    ///    (queue, template, sla/slaitem, routingrule/item, convertrule/item) and optional custom seed tables
    ///    with GUID preservation, collision separation (R2-04), strict NotFound detection (R2-10),
    ///    and dependency-ordered activation ONLY for newly created parents whose children succeeded.
    /// </summary>
    internal static class EnterpriseConfigReplayHelper
    {
        private const int ObjectDoesNotExistErrorCode = -2147220969;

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
        private static readonly Dictionary<string, (string ChildTable, string ParentLookupAttr, int ActiveState, int ActiveStatus)> DeferredActivationParents =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["sla"] = ("slaitem", "slaid", 1, 2),
                ["routingrule"] = ("routingruleitem", "routingruleid", 1, 2),
                ["convertrule"] = ("convertruleitem", "convertruleid", 1, 2)
            };

        // R4-05: Internal managed parent tables that MUST have verified table-scoped provenance in IdMapStore
        // before any child record may reference them (fail closed across batches, child-only replay, or restarts).
        private static readonly HashSet<string> ManagedParentTables = new(StringComparer.OrdinalIgnoreCase)
        {
            "sla",
            "routingrule",
            "convertrule"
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

            // P2-08 / R2-08: Include extended connector columns and report fallback explicitly if optional columns fail
            Entity? row;
            var extendedFallback = false;
            string? fallbackWarning = null;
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
            catch (Exception ex)
            {
                extendedFallback = true;
                fallbackWarning = $"Extended connector columns could not be retrieved ({ex.Message}); fell back to core columns. Extended metadata (connectionparametersets, customcodeblobcontent, scriptoperations, iconblob, iconbrandcolor, capabilities) was NOT extracted.";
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

            // R2-08: Dataverse connector.iconblob is an Image column (byte[]); convert to Base64 string when serializing
            string? iconBlobBase64 = null;
            if (row.Attributes.TryGetValue("iconblob", out var rawIcon) && rawIcon != null)
            {
                if (rawIcon is byte[] iconBytes)
                    iconBlobBase64 = iconBytes.Length > 0 ? Convert.ToBase64String(iconBytes) : null;
                else if (rawIcon is string iconStr && !string.IsNullOrWhiteSpace(iconStr))
                    iconBlobBase64 = iconStr;
            }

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
                IconBlob: iconBlobBase64,
                IconBrandColor: row.GetAttributeValue<string>("iconbrandcolor"),
                CapabilitiesJson: row.GetAttributeValue<string>("capabilities"),
                ExtendedMetadataFallback: extendedFallback,
                FallbackWarning: fallbackWarning);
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

            if (extracted.ExtendedMetadataFallback && !string.IsNullOrWhiteSpace(extracted.FallbackWarning))
                checklist.Add(extracted.FallbackWarning!);

            // P2-08 / R2-08: Explicitly surface extended connector metadata fields not packaged in minimal connector ZIP
            if (!string.IsNullOrWhiteSpace(extracted.CustomCodeBlobContent) || !string.IsNullOrWhiteSpace(extracted.ScriptOperationsJson))
                checklist.Add($"Custom Connector '{extracted.Name}' contains custom C# script code (customcodeblobcontent/scriptoperations); verify and re-upload custom code in Power Apps maker portal.");
            if (!string.IsNullOrWhiteSpace(extracted.ConnectionParameterSetsJson))
                checklist.Add($"Custom Connector '{extracted.Name}' uses multi-auth connectionparametersets; verify security tabs on env_target.");
            if (!string.IsNullOrWhiteSpace(extracted.IconBlob) || !string.IsNullOrWhiteSpace(extracted.IconBrandColor))
                checklist.Add($"Custom Connector '{extracted.Name}' has custom icon/brand color metadata (iconblob/iconbrandcolor); verify icon appearance in maker portal.");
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
            ArgumentNullException.ThrowIfNull(orgService);
            var fallbackPk = $"{entityLogicalName}id";

            var resp = DataverseMutationExecutor.ExecuteReadOnly(
                orgService,
                new RetrieveEntityRequest
                {
                    LogicalName = entityLogicalName,
                    EntityFilters = EntityFilters.Attributes
                }) as RetrieveEntityResponse;

            var meta = resp?.EntityMetadata;
            if (meta == null)
                throw new InvalidOperationException(
                    $"Cannot verify IsValidForCreate metadata policy for '{entityLogicalName}': RetrieveEntityRequest returned null EntityMetadata.");

            if (meta.Attributes == null || meta.Attributes.Length == 0)
                throw new InvalidOperationException(
                    $"Cannot verify IsValidForCreate metadata policy for '{entityLogicalName}': EntityMetadata returned no attributes.");

            var pk = string.IsNullOrWhiteSpace(meta.PrimaryIdAttribute) ? fallbackPk : meta.PrimaryIdAttribute;
            var validForCreate = new HashSet<string>(
                meta.Attributes
                    .Where(a => a.IsValidForCreate == true && !string.IsNullOrWhiteSpace(a.LogicalName))
                    .Select(a => a.LogicalName!),
                StringComparer.OrdinalIgnoreCase);

            return new TableMetadataPolicy(pk, validForCreate);
        }

        /// <summary>
        /// Clones a source config/seed-data record for creation on env_target:
        /// uses metadata PrimaryIdAttribute &amp; IsValidForCreate when available (P1-08),
        /// strips read-only system attributes, remaps EntityReference GUIDs via IdMapStore,
        /// and applies GuidPreservationHelper so record GUIDs are preserved when safe.
        /// </summary>
        public static Entity PrepareTargetRecord(
            IOrganizationService targetOrgService,
            Entity sourceRecord,
            IdMapStore? idMap,
            out GuidPreservationDecision decision,
            TableMetadataPolicy? metadataPolicy = null,
            IReadOnlyDictionary<string, HashSet<Guid>>? blockedSourceIdsByTable = null)
        {
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(sourceRecord);

            var entityName = sourceRecord.LogicalName;
            var effectivePolicy = metadataPolicy ?? ResolveTableMetadataPolicy(targetOrgService, entityName);
            if (effectivePolicy.ValidForCreateAttributes == null)
                throw new InvalidOperationException(
                    $"Cannot prepare target record for '{entityName}': missing verified IsValidForCreate attribute allowlist.");

            var primaryIdAttr = effectivePolicy.PrimaryIdAttribute;
            var validForCreate = effectivePolicy.ValidForCreateAttributes;
            var target = new Entity(entityName);

            foreach (var kv in sourceRecord.Attributes)
            {
                if (ReadOnlySystemAttributes.Contains(kv.Key))
                    continue;
                if (string.Equals(kv.Key, primaryIdAttr, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!validForCreate.Contains(kv.Key))
                    continue;

                if (kv.Value is EntityReference er)
                {
                    // R3-02: Block linking a child record to any parent that collided or failed on target
                    if (er.Id != Guid.Empty &&
                        !string.IsNullOrWhiteSpace(er.LogicalName) &&
                        blockedSourceIdsByTable != null &&
                        blockedSourceIdsByTable.TryGetValue(er.LogicalName, out var blockedParents) &&
                        blockedParents.Contains(er.Id))
                    {
                        throw new InvalidOperationException(
                            $"Blocked lookup '{kv.Key}' on '{entityName}': referenced parent {er.LogicalName} '{er.Id:D}' collided or failed on target and has no verified provenance.");
                    }

                    // R3-02 / R4-05: Resolve EntityReference strictly by (table, sourceGuid) provenance.
                    // Internal managed parent tables (sla, routingrule, convertrule) MUST have verified table-scoped
                    // provenance in IdMapStore across batches and restarts; legitimate external lookups remain preserved.
                    var mappedId = er.Id;
                    if (er.Id != Guid.Empty)
                    {
                        if (!string.IsNullOrWhiteSpace(er.LogicalName))
                        {
                            if (idMap != null && idMap.TryResolveForTable(er.LogicalName, er.Id, out var tableMapped))
                            {
                                mappedId = tableMapped;
                            }
                            else if (ManagedParentTables.Contains(er.LogicalName))
                            {
                                throw new InvalidOperationException(
                                    $"Unverified parent provenance for lookup '{kv.Key}' on '{entityName}': referenced managed parent {er.LogicalName} '{er.Id:D}' has no verified table-scoped entry in IdMapStore. Replay '{er.LogicalName}' first or restore id-map.json before replaying '{entityName}'.");
                            }
                        }
                        else if (idMap != null)
                        {
                            if (idMap.IsAmbiguous(er.Id))
                            {
                                throw new InvalidOperationException(
                                    $"Ambiguous lookup '{kv.Key}' on '{entityName}': untyped GUID '{er.Id:D}' maps to multiple distinct target GUIDs across tables in IdMapStore.");
                            }
                            if (idMap.TryResolve(er.Id, out var fallbackMapped))
                                mappedId = fallbackMapped;
                        }
                    }
                    target[kv.Key] = new EntityReference(er.LogicalName, mappedId);
                }
                else
                {
                    target[kv.Key] = kv.Value;
                }
            }

            decision = GuidPreservationHelper.ApplyCreateId(targetOrgService, target, sourceRecord.Id);
            return target;
        }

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
            CancellationToken cancellationToken = default,
            IReadOnlyDictionary<string, HashSet<Guid>>? blockedSourceIdsByTable = null)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(targetOrgService);
            ArgumentNullException.ThrowIfNull(sourceRecords);

            var warnings = new List<string>();
            TableMetadataPolicy policy;
            try
            {
                policy = ResolveTableMetadataPolicy(targetOrgService, entityLogicalName);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warnings.Add($"Failed to retrieve metadata for '{entityLogicalName}': {ex.Message}");
                return new ConfigReplayTableResult(
                    EntityLogicalName: entityLogicalName,
                    SourceCount: sourceRecords.Count,
                    CreatedCount: 0,
                    PreservedGuidCount: 0,
                    RemappedGuidCount: 0,
                    ActivatedCount: 0,
                    Warnings: warnings.ToArray(),
                    SkippedExistingCount: 0,
                    CollisionCount: 0,
                    FailedCount: sourceRecords.Count,
                    CreatedIds: [],
                    BlockedSourceIds: sourceRecords.Select(r => r.Id).Where(id => id != Guid.Empty).ToList());
            }

            var createdCount = 0;
            var skippedExistingCount = 0;
            var collisionCount = 0;
            var failedCount = 0;
            var preservedCount = 0;
            var remappedCount = 0;
            var activatedCount = 0;
            var createdIds = new List<Guid>();
            var blockedSourceIds = new List<Guid>();
            var verifiedExistingIds = new List<Guid>();

            foreach (var src in sourceRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // R2-04 / R3-02 / R5-02: Separate table-scoped verified prior replay (IdMapStore provenance) from target GUID collision
                    if (skipExistingOnTarget)
                    {
                        if (idMap != null && idMap.TryResolveForTable(entityLogicalName, src.Id, out var existingTargetId))
                        {
                            skippedExistingCount++;
                            if (existingTargetId != Guid.Empty)
                                verifiedExistingIds.Add(existingTargetId);
                            continue;
                        }
                        if (src.Id != Guid.Empty && RecordExistsOnTarget(targetOrgService, entityLogicalName, src.Id, policy.PrimaryIdAttribute))
                        {
                            collisionCount++;
                            skippedExistingCount++;
                            blockedSourceIds.Add(src.Id);
                            warnings.Add(
                                $"GUID collision: {entityLogicalName} '{src.Id:D}' already exists on target without verified table-scoped IdMapStore provenance; skipped without overwriting or activating.");
                            continue;
                        }
                    }

                    var target = PrepareTargetRecord(targetOrgService, src, idMap, out var decision, policy, blockedSourceIdsByTable);
                    var createdId = DataverseMutationExecutor.Create(context, targetOrgService, target);
                    createdCount++;
                    createdIds.Add(createdId);

                    if (decision.Preserve && createdId == src.Id)
                    {
                        preservedCount++;
                        // Record preserved mapping with table provenance so subsequent re-runs know exact table origin
                        idMap?.Record(src.Id, createdId, entityLogicalName);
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
                            failedCount++;
                            warnings.Add($"Created {entityLogicalName} '{createdId:D}' but activation failed: {ex.Message}");
                        }
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failedCount++;
                    if (src.Id != Guid.Empty)
                        blockedSourceIds.Add(src.Id);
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
                SkippedExistingCount: skippedExistingCount,
                CollisionCount: collisionCount,
                FailedCount: failedCount,
                CreatedIds: createdIds,
                BlockedSourceIds: blockedSourceIds,
                VerifiedExistingIds: verifiedExistingIds);
        }

        /// <summary>
        /// Orchestrates multi-table Enterprise Config replay strictly in <see cref="CanonicalEnterpriseConfigOrder"/>:
        /// queue -> template -> sla -> slaitem -> (activate newly created sla) -> routingrule -> routingruleitem -> (activate newly created routingrule)
        /// -> convertrule -> convertruleitem -> (activate newly created convertrule) -> any additional custom seed tables.
        /// R2-04 / R3-02: NEVER activates skipped, collided, failed, or child-incomplete/child-collided parent records,
        /// and NEVER associates child records with unverified or collided parent records.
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
            var resultIndexByTable = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var processed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // R2-04: Track parent IDs genuinely CREATED in this run
            var newlyCreatedParentIds = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
            // R5-02: Track parent IDs with verified IdMapStore provenance so failed activations are retried (only if still Draft on target)
            var verifiedExistingParentIds = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
            // R3-02: Track collided/failed source IDs per table so child lookups cannot silently link to unverified parents
            var blockedSourceIdsByTable = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);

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
                    cancellationToken: cancellationToken,
                    blockedSourceIdsByTable: blockedSourceIdsByTable);
                resultIndexByTable[table] = results.Count;
                results.Add(res);

                if (res.BlockedSourceIds is { Count: > 0 })
                    blockedSourceIdsByTable[table] = new HashSet<Guid>(res.BlockedSourceIds);

                if (DeferredActivationParents.ContainsKey(table))
                {
                    if (res.CreatedIds is { Count: > 0 })
                        newlyCreatedParentIds[table] = res.CreatedIds.Where(id => id != Guid.Empty).ToList();
                    if (res.VerifiedExistingIds is { Count: > 0 })
                        verifiedExistingParentIds[table] = res.VerifiedExistingIds.Where(id => id != Guid.Empty).ToList();
                }

                // After creating a child item table, activate newly created parents AND any verified-provenance Draft parents
                // ONLY when child replay succeeded with 0 failures and 0 collisions
                if (activateParentsAfterChildren)
                {
                    foreach (var kv in DeferredActivationParents)
                    {
                        if (!string.Equals(kv.Value.ChildTable, table, StringComparison.OrdinalIgnoreCase))
                            continue;

                        var hasNew = newlyCreatedParentIds.TryGetValue(kv.Key, out var newParentIds) && newParentIds.Count > 0;
                        var hasExisting = verifiedExistingParentIds.TryGetValue(kv.Key, out var existingParentIds) && existingParentIds.Count > 0;
                        if (!hasNew && !hasExisting)
                            continue;

                        if (res.FailedCount > 0 || res.CollisionCount > 0)
                        {
                            // R2-04 / R3-02 / R5-02: Do not activate parents when child replay had failures OR unresolved collisions
                            var pendingCount = (newParentIds?.Count ?? 0) + (existingParentIds?.Count ?? 0);
                            AppendParentWarning(
                                results,
                                resultIndexByTable,
                                kv.Key,
                                $"Skipped activating {pendingCount} '{kv.Key}' parent(s) because child table '{table}' had {res.FailedCount} failure(s) and {res.CollisionCount} collision(s).",
                                incrementFailed: false);
                        }
                        else
                        {
                            if (hasNew)
                            {
                                ActivateParentRecords(
                                    context, targetOrgService, kv.Key, newParentIds!,
                                    kv.Value.ActiveState, kv.Value.ActiveStatus,
                                    results, resultIndexByTable, cancellationToken, onlyIfNotAlreadyActive: false);
                            }
                            if (hasExisting)
                            {
                                ActivateParentRecords(
                                    context, targetOrgService, kv.Key, existingParentIds!,
                                    kv.Value.ActiveState, kv.Value.ActiveStatus,
                                    results, resultIndexByTable, cancellationToken, onlyIfNotAlreadyActive: true);
                            }
                        }
                        newlyCreatedParentIds.Remove(kv.Key);
                        verifiedExistingParentIds.Remove(kv.Key);
                    }
                }
            }

            // Activate any remaining parent tables that had no child items in recordsByTable
            if (activateParentsAfterChildren)
            {
                foreach (var kv in newlyCreatedParentIds)
                {
                    var policy = DeferredActivationParents[kv.Key];
                    ActivateParentRecords(
                        context, targetOrgService, kv.Key, kv.Value,
                        policy.ActiveState, policy.ActiveStatus,
                        results, resultIndexByTable, cancellationToken, onlyIfNotAlreadyActive: false);
                }
                foreach (var kv in verifiedExistingParentIds)
                {
                    var policy = DeferredActivationParents[kv.Key];
                    ActivateParentRecords(
                        context, targetOrgService, kv.Key, kv.Value,
                        policy.ActiveState, policy.ActiveStatus,
                        results, resultIndexByTable, cancellationToken, onlyIfNotAlreadyActive: true);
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
                    cancellationToken: cancellationToken,
                    blockedSourceIdsByTable: blockedSourceIdsByTable));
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
            List<ConfigReplayTableResult> results,
            Dictionary<string, int> resultIndexByTable,
            CancellationToken cancellationToken,
            bool onlyIfNotAlreadyActive = false)
        {
            var activated = 0;
            var activationErrors = new List<string>();
            foreach (var pid in parentIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (onlyIfNotAlreadyActive)
                    {
                        var existing = targetOrgService.Retrieve(parentEntity, pid, new ColumnSet("statecode"));
                        if (existing == null)
                        {
                            activationErrors.Add($"Verified parent {parentEntity} '{pid:D}' was not found on target during activation readback.");
                            continue;
                        }
                        var currentState = existing.GetAttributeValue<OptionSetValue>("statecode")?.Value;
                        if (currentState == activeState)
                            continue; // Already Active — 0 unnecessary mutations
                    }

                    DataverseMutationExecutor.Execute(
                        context,
                        targetOrgService,
                        new SetStateRequest
                        {
                            EntityMoniker = new EntityReference(parentEntity, pid),
                            State = new OptionSetValue(activeState),
                            Status = new OptionSetValue(activeStatus)
                        });
                    activated++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    activationErrors.Add($"Failed to activate {parentEntity} '{pid:D}': {ex.Message}");
                }
            }

            if (resultIndexByTable.TryGetValue(parentEntity, out var idx))
            {
                var current = results[idx];
                results[idx] = current with
                {
                    ActivatedCount = current.ActivatedCount + activated,
                    FailedCount = current.FailedCount + activationErrors.Count,
                    Warnings = activationErrors.Count > 0
                        ? current.Warnings.Concat(activationErrors).ToArray()
                        : current.Warnings
                };
            }
        }

        private static void AppendParentWarning(
            List<ConfigReplayTableResult> results,
            Dictionary<string, int> resultIndexByTable,
            string parentEntity,
            string warning,
            bool incrementFailed)
        {
            if (!resultIndexByTable.TryGetValue(parentEntity, out var idx))
                return;
            var current = results[idx];
            results[idx] = current with
            {
                FailedCount = incrementFailed ? current.FailedCount + 1 : current.FailedCount,
                Warnings = current.Warnings.Append(warning).ToArray()
            };
        }

        private static bool RecordExistsOnTarget(IOrganizationService targetOrgService, string entityLogicalName, Guid id, string primaryIdAttr)
        {
            try
            {
                var existing = targetOrgService.Retrieve(entityLogicalName, id, new ColumnSet(primaryIdAttr));
                return existing != null && existing.Id != Guid.Empty;
            }
            catch (FaultException<OrganizationServiceFault> fault) when (IsNotFoundFault(fault))
            {
                return false;
            }
        }

        private static bool IsNotFoundFault(FaultException<OrganizationServiceFault> fault) =>
            // R4-08: ONLY treat Dataverse ObjectDoesNotExist (-2147220969) as record absent
            fault.Detail?.ErrorCode == ObjectDoesNotExistErrorCode;
    }
}
