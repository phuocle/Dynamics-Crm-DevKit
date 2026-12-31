#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui
{
    internal static class TableGridControlOperations
    {
        private static readonly string[] UndoAllowedActions = ["bind_control", "update_control", "unbind_control"];

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string? action,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "detail" : action.Trim().ToLowerInvariant();
                if (effectiveAction is not ("detail" or "bind_control" or "update_control" or "unbind_control" or "undo"))
                    return McpToolResults.Error(
                        $"Invalid action '{action ?? ""}' for manage_ui(resource='table_grid').",
                        "Valid actions: 'detail' (default), 'bind_control', 'update_control', 'unbind_control', 'undo'.");

                if (effectiveAction == "undo")
                    return await HandleUndoAsync(connection, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false);

                if (string.IsNullOrWhiteSpace(entityName))
                    return McpToolResults.Error(
                        $"entity_name is required for manage_ui(resource='table_grid', action='{effectiveAction}').",
                        "Pass the table logical name in entity_name.");

                var (logicalName, objectTypeCode, entityMetadataId, isCustomizable) = ResolveEntityMetadata(orgService, entityName);
                var existing = RetrieveConfig(orgService, objectTypeCode);
                var currentXml = existing?.GetAttributeValue<string>("controldescriptionxml");

                if (effectiveAction == "detail")
                {
                    var controls = PowerAppsGridControlBuilder.ExtractCustomControls(currentXml);
                    var scopeNote = "Table-level customcontroldefaultconfig applies to both the table's Homepage Grid and its Associated Grid (Related tab) unless overridden on the Associated View.";
                    return McpToolResults.Success(
                        existing == null
                            ? $"No customcontroldefaultconfig record exists for '{logicalName}' (ObjectTypeCode={objectTypeCode}). {scopeNote}"
                            : $"Table grid config for '{logicalName}' ({existing.Id:D}, ObjectTypeCode={objectTypeCode}) — {controls.Count} custom control binding(s). {scopeNote}",
                        new
                        {
                            action = "detail",
                            exists = existing != null,
                            customControlDefaultConfigId = existing?.Id,
                            entity = logicalName,
                            objectTypeCode,
                            isManaged = existing?.GetAttributeValue<bool?>("ismanaged"),
                            customControls = controls,
                            controlDescriptionXml = currentXml
                        });
                }

                if (!isCustomizable)
                    return McpToolResults.Error($"Table '{logicalName}' is protected from customization.");

                var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
                var publish = payload.GetBool("publish", true);

                XDocument doc;
                if (string.IsNullOrWhiteSpace(currentXml))
                {
                    doc = new XDocument(new XElement("controlDescriptions"));
                }
                else
                {
                    try
                    {
                        doc = XDocument.Parse(currentXml, LoadOptions.PreserveWhitespace);
                    }
                    catch (Exception ex)
                    {
                        return McpToolResults.Error($"Failed to parse controldescriptionxml for '{logicalName}': {ex.Message}");
                    }
                }

                if (doc.Root == null || !string.Equals(doc.Root.Name.LocalName, "controlDescriptions", StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"controldescriptionxml for '{logicalName}' does not have a <controlDescriptions> root element.");

                string summary;
                string? effectiveControlName;
                int[] effectiveFormFactors;

                if (effectiveAction == "unbind_control")
                {
                    var factors = PowerAppsGridControlBuilder.ParseFormFactors(payload, defaultAll: false);
                    var (changed, unboundFactors) = PowerAppsGridControlBuilder.UnbindControlDescriptions(doc.Root, factors, keepEmptyRoot: true);
                    if (!changed)
                        return McpToolResults.Success(
                            $"No custom control bindings exist on table grid for '{logicalName}'.",
                            new
                            {
                                action = effectiveAction,
                                status = "no_changes",
                                customControlDefaultConfigId = existing?.Id,
                                entity = logicalName,
                                objectTypeCode,
                                customControls = Array.Empty<object>()
                            });

                    effectiveControlName = null;
                    effectiveFormFactors = unboundFactors;
                    summary = $"unbound custom control from table grid '{logicalName}'";
                }
                else
                {
                    var factors = PowerAppsGridControlBuilder.ParseFormFactors(payload, defaultAll: true)!;
                    var controlName = payload.GetNullableString("custom_control_name")?.Trim();

                    if (effectiveAction == "update_control")
                    {
                        var existingCtrl = doc.Root.Descendants("customControl")
                            .FirstOrDefault(c => c.Attribute("name") != null);
                        if (existingCtrl == null)
                            return McpToolResults.Error(
                                $"Table '{logicalName}' has no bound custom control in customcontroldefaultconfig. Use action='bind_control' first.");
                        controlName ??= existingCtrl.Attribute("name")?.Value;
                    }

                    effectiveControlName = string.IsNullOrWhiteSpace(controlName)
                        ? PowerAppsGridControlBuilder.PowerAppsOneGridName
                        : controlName!;
                    effectiveFormFactors = factors;

                    var manifest = PowerAppsGridControlBuilder.TryResolveManifest(orgService, effectiveControlName);
                    var newParams = PowerAppsGridControlBuilder.BuildParameterElements(payload, manifest);
                    PowerAppsGridControlBuilder.ApplyControlDescriptionsBinding(
                        doc.Root,
                        effectiveControlName,
                        effectiveFormFactors,
                        newParams,
                        mergeExisting: effectiveAction == "update_control");

                    summary = $"{(effectiveAction == "bind_control" ? "bound" : "updated")} '{effectiveControlName}' (form_factors=[{string.Join(",", effectiveFormFactors)}]) on table grid '{logicalName}'";
                }

                var updatedXml = doc.ToString(SaveOptions.DisableFormatting);
                var boundControls = PowerAppsGridControlBuilder.ExtractCustomControls(updatedXml);

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would {summary}.",
                        new
                        {
                            action = effectiveAction,
                            status = "not_executed",
                            customControlDefaultConfigId = existing?.Id,
                            entity = logicalName,
                            objectTypeCode,
                            customControlName = effectiveControlName,
                            formFactors = effectiveFormFactors,
                            customControls = boundControls
                        });
                }

                var workspaceFolder = await resolveWorkspace().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();

                var backupTargetId = existing?.Id ?? Guid.Empty;
                var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                    workspaceFolder,
                    connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                    tool: "manage_ui",
                    resource: "table_grid",
                    action: effectiveAction,
                    objectId: backupTargetId,
                    objectName: logicalName,
                    undoSupported: true,
                    suffixWithExt: "table_grid.json",
                    data: new
                    {
                        entity = logicalName,
                        objectTypeCode,
                        customControlDefaultConfigId = existing?.Id,
                        existedBefore = existing != null,
                        previousControlDescriptionXml = currentXml
                    },
                    subSegments: [logicalName]);

                Guid configId;
                if (existing == null)
                {
                    var create = new Entity("customcontroldefaultconfig")
                    {
                        ["primaryentitytypecode"] = objectTypeCode,
                        ["controldescriptionxml"] = updatedXml
                    };
                    configId = DataverseMutationExecutor.Create(connection.Context, orgService, create);
                }
                else
                {
                    var update = new Entity("customcontroldefaultconfig", existing.Id)
                    {
                        ["controldescriptionxml"] = updatedXml
                    };
                    DataverseMutationExecutor.Update(connection.Context, orgService, update);
                    configId = existing.Id;
                }

                var (addedToSolution, addToSolutionMethod, solutionWarning) = EnsureEntityInSolution(connection, entityMetadataId, solutionName);

                var publishSucceeded = !publish || PublishHelper.PublishEntity(connection.Context, orgService, logicalName);
                var published = publish && publishSucceeded;
                var status = publishSucceeded ? (existing == null ? "created" : "updated") : "updated_publish_failed";
                var details = new
                {
                    action = effectiveAction,
                    status,
                    customControlDefaultConfigId = configId,
                    entity = logicalName,
                    objectTypeCode,
                    customControlName = effectiveControlName,
                    formFactors = effectiveFormFactors,
                    customControls = boundControls,
                    published,
                    isAddToSolution = addedToSolution,
                    addToSolutionMethod,
                    solutionWarning,
                    backupPath
                };

                if (!publishSucceeded)
                    return McpToolResults.Partial($"Saved changes ({summary}), but publishing table '{logicalName}' failed.", details);

                return McpToolResults.Success($"Successfully {summary}{(publish ? " and published" : "")}.", details);
            }
            catch (InvalidOperationException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle connection,
            string? solutionName,
            McpPayload payload,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var workspaceFolder = await resolveWorkspace().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                payload.GetNullableString("backup_path"),
                workspaceFolder,
                expectedResource: "table_grid",
                McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                allowedActions: UndoAllowedActions);
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var logicalName = McpUndoPipeline.GetString(data, "entity") ?? loaded.Envelope.ObjectName;
            var objectTypeCode = McpUndoPipeline.GetInt(data, "objectTypeCode");
            var savedConfigId = McpUndoPipeline.GetGuid(data, "customControlDefaultConfigId");
            var previousXml = McpUndoPipeline.GetString(data, "previousControlDescriptionXml");
            var restoreXml = string.IsNullOrWhiteSpace(previousXml) ? "<controlDescriptions />" : previousXml!;

            if (string.IsNullOrWhiteSpace(logicalName) && !objectTypeCode.HasValue && !savedConfigId.HasValue)
                return McpToolResults.Error("Backup file does not contain target table or customcontroldefaultconfig metadata.");

            Guid? entityMetadataId = null;
            if (!string.IsNullOrWhiteSpace(logicalName) && (!objectTypeCode.HasValue || !string.IsNullOrWhiteSpace(solutionName)))
                (logicalName, objectTypeCode, entityMetadataId, _) = ResolveEntityMetadata(orgService, logicalName);

            var publish = payload.GetBool("publish", true);
            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would restore table grid controldescriptionxml for '{logicalName ?? savedConfigId?.ToString("D")}'.",
                    new
                    {
                        action = "undo",
                        status = "not_executed",
                        entity = logicalName,
                        objectTypeCode,
                        customControlDefaultConfigId = savedConfigId,
                        backupPath = loaded.ResolvedPath,
                        customControls = PowerAppsGridControlBuilder.ExtractCustomControls(restoreXml)
                    });
            }

            Entity? existing = null;
            if (savedConfigId.HasValue)
            {
                var q = new QueryExpression("customcontroldefaultconfig")
                {
                    ColumnSet = new ColumnSet("customcontroldefaultconfigid", "primaryentitytypecode"),
                    TopCount = 1
                };
                q.Criteria.AddCondition("customcontroldefaultconfigid", ConditionOperator.Equal, savedConfigId.Value);
                existing = orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
            }
            if (existing == null && objectTypeCode.HasValue)
                existing = RetrieveConfig(orgService, objectTypeCode.Value);

            Guid configId;
            if (existing != null)
            {
                DataverseMutationExecutor.Update(connection.Context, orgService,
                    new Entity("customcontroldefaultconfig", existing.Id) { ["controldescriptionxml"] = restoreXml });
                configId = existing.Id;
            }
            else if (objectTypeCode.HasValue)
            {
                configId = DataverseMutationExecutor.Create(connection.Context, orgService,
                    new Entity("customcontroldefaultconfig")
                    {
                        ["primaryentitytypecode"] = objectTypeCode.Value,
                        ["controldescriptionxml"] = restoreXml
                    });
            }
            else
            {
                return McpToolResults.Error("Unable to locate customcontroldefaultconfig record or ObjectTypeCode to restore.");
            }

            var (addedToSolution, addToSolutionMethod, solutionWarning) = EnsureEntityInSolution(connection, entityMetadataId, solutionName);
            var publishSucceeded = !publish || string.IsNullOrWhiteSpace(logicalName) || PublishHelper.PublishEntity(connection.Context, orgService, logicalName!);
            var published = publish && !string.IsNullOrWhiteSpace(logicalName) && publishSucceeded;
            var details = new
            {
                action = "undo",
                status = publishSucceeded ? "restored" : "restored_publish_failed",
                customControlDefaultConfigId = configId,
                entity = logicalName,
                objectTypeCode,
                published,
                isAddToSolution = addedToSolution,
                addToSolutionMethod,
                solutionWarning,
                backupPath = loaded.ResolvedPath,
                customControls = PowerAppsGridControlBuilder.ExtractCustomControls(restoreXml)
            };

            if (!publishSucceeded)
                return McpToolResults.Partial($"Restored table grid config for '{logicalName}', but publishing failed.", details);

            return McpToolResults.Success($"Restored table grid config for '{logicalName ?? configId.ToString("D")}'{(publish ? " and published" : "")}.", details);
        }

        private static (bool IsAddToSolution, string AddToSolutionMethod, string? SolutionWarning) EnsureEntityInSolution(
            ConnectionBundle connection,
            Guid? entityMetadataId,
            string? solutionName)
        {
            if (string.IsNullOrWhiteSpace(solutionName))
                return (false, "none", null);

            if (!entityMetadataId.HasValue || entityMetadataId.Value == Guid.Empty)
                return (false, "none", "Entity MetadataId is unavailable to associate with solution.");

            var orgService = connection.OrgService;
            var trimmed = solutionName.Trim();
            var solQuery = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "ismanaged"),
                TopCount = 1
            };
            var filter = solQuery.Criteria.AddFilter(LogicalOperator.Or);
            filter.AddCondition("uniquename", ConditionOperator.Equal, trimmed);
            filter.AddCondition("friendlyname", ConditionOperator.Equal, trimmed);

            var sol = orgService.RetrieveMultiple(solQuery)?.Entities?.FirstOrDefault();
            var targetSolutionName = trimmed;
            if (sol != null)
            {
                targetSolutionName = sol.GetAttributeValue<string>("uniquename") ?? trimmed;
                if (sol.GetAttributeValue<bool?>("ismanaged") == true)
                    return (false, "none", $"Solution '{targetSolutionName}' is managed and cannot be modified.");

                var compQuery = new QueryExpression("solutioncomponent")
                {
                    ColumnSet = new ColumnSet("solutioncomponentid", "rootcomponentbehavior"),
                    TopCount = 1
                };
                compQuery.Criteria.AddCondition("solutionid", ConditionOperator.Equal, sol.Id);
                compQuery.Criteria.AddCondition("componenttype", ConditionOperator.Equal, 1);
                compQuery.Criteria.AddCondition("objectid", ConditionOperator.Equal, entityMetadataId.Value);

                var existingComp = orgService.RetrieveMultiple(compQuery)?.Entities?.FirstOrDefault();
                if (existingComp != null)
                {
                    var behavior = existingComp.GetAttributeValue<OptionSetValue>("rootcomponentbehavior")?.Value;
                    if (behavior is null or 0 or 1)
                        return (true, "entity_in_solution", null);
                }
            }

            var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                connection.Context,
                orgService,
                entityMetadataId.Value,
                componentType: 1,
                targetSolutionName,
                addRequiredComponents: false,
                doNotIncludeSubcomponents: true);
            return (assoc.IsAddToSolution, "AddSolutionComponentRequest(Entity)", assoc.AddToSolutionWarning);
        }

        private static (string LogicalName, int ObjectTypeCode, Guid? MetadataId, bool IsCustomizable) ResolveEntityMetadata(IOrganizationService orgService, string entityName)
        {
            var requested = entityName.Trim().ToLowerInvariant();
            var response = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = requested,
                EntityFilters = EntityFilters.Entity
            });
            var meta = response.EntityMetadata;
            if (meta?.ObjectTypeCode == null)
                throw new InvalidOperationException($"Entity '{entityName}' could not be resolved or has no ObjectTypeCode.");
            return (meta.LogicalName ?? requested, meta.ObjectTypeCode.Value, meta.MetadataId, meta.IsCustomizable?.Value ?? true);
        }

        private static Entity? RetrieveConfig(IOrganizationService orgService, int objectTypeCode)
        {
            var query = new QueryExpression("customcontroldefaultconfig")
            {
                ColumnSet = new ColumnSet("customcontroldefaultconfigid", "primaryentitytypecode", "controldescriptionxml", "ismanaged"),
                TopCount = 1
            };
            query.Criteria.AddCondition("primaryentitytypecode", ConditionOperator.Equal, objectTypeCode);

            try
            {
                if (orgService.Execute(new RetrieveUnpublishedMultipleRequest { Query = query }) is RetrieveUnpublishedMultipleResponse unpublished &&
                    unpublished.EntityCollection?.Entities?.Count > 0)
                {
                    return unpublished.EntityCollection.Entities[0];
                }
            }
            catch
            {
                // Fall back to RetrieveMultiple when RetrieveUnpublishedMultipleRequest is unavailable (e.g., offline fakes).
            }

            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }
    }
}
