#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SiteMap
{
    /// <summary>
    /// Shared SiteMap live-app reference check and safe, elicitation-gated orphan SiteMap deletion.
    /// </summary>
    internal static class SiteMapDelete
    {
        private const int SiteMapComponentType = 62;
        private const int AppModuleChunkSize = 500;

        /// <summary>
        /// Finds live <c>appmodule</c> records (published or unpublished) referencing <paramref name="siteMapId"/>
        /// via <c>appmodulecomponent</c>. Stale <c>appmodulecomponent</c> rows whose <c>appmoduleidunique</c>
        /// no longer exists in <c>appmodule</c> are ignored.
        /// </summary>
        internal static List<Entity> FindLiveReferencingApps(
            IOrganizationService orgService,
            Guid siteMapId,
            Guid? excludeAppModuleIdUnique = null)
        {
            var componentQuery = new QueryExpression("appmodulecomponent")
            {
                ColumnSet = new ColumnSet("appmoduleidunique"),
                Distinct = true,
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("componenttype", ConditionOperator.Equal, SiteMapComponentType),
                        new ConditionExpression("objectid", ConditionOperator.Equal, siteMapId)
                    }
                }
            };
            if (excludeAppModuleIdUnique.HasValue)
                componentQuery.Criteria.AddCondition("appmoduleidunique", ConditionOperator.NotEqual, excludeAppModuleIdUnique.Value);

            var candidateIds = new HashSet<Guid>();
            foreach (var row in orgService.RetrieveMultiple(componentQuery).Entities)
            {
                var appUniqueId = ExtractGuid(row, "appmoduleidunique");
                if (!appUniqueId.HasValue || appUniqueId.Value == Guid.Empty)
                    continue;
                if (excludeAppModuleIdUnique.HasValue && appUniqueId.Value == excludeAppModuleIdUnique.Value)
                    continue;
                candidateIds.Add(appUniqueId.Value);
            }

            if (candidateIds.Count == 0)
                return [];

            var liveById = new Dictionary<Guid, Entity>();
            var idList = candidateIds.ToList();
            for (var i = 0; i < idList.Count; i += AppModuleChunkSize)
            {
                var chunk = idList.GetRange(i, Math.Min(AppModuleChunkSize, idList.Count - i));
                var appQuery = new QueryExpression("appmodule")
                {
                    ColumnSet = new ColumnSet("appmoduleid", "appmoduleidunique", "name", "uniquename"),
                    Criteria = new FilterExpression
                    {
                        Conditions =
                        {
                            new ConditionExpression("appmoduleidunique", ConditionOperator.In, chunk.Cast<object>().ToArray())
                        }
                    }
                };

                foreach (var entity in orgService.RetrieveMultiple(appQuery).Entities)
                    RecordIfMatchesCandidate(entity, candidateIds, liveById);

                try
                {
                    var unpublished = (RetrieveUnpublishedMultipleResponse)orgService.Execute(new RetrieveUnpublishedMultipleRequest
                    {
                        Query = appQuery
                    });
                    foreach (var entity in unpublished.EntityCollection.Entities)
                        RecordIfMatchesCandidate(entity, candidateIds, liveById);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Some environments or mocks do not support unpublished reads; published results are still valid.
                    System.Diagnostics.Debug.WriteLine($"SiteMapDelete: unpublished appmodule read skipped: {ex.Message}");
                }
            }

            return liveById.Values.ToList();
        }

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            Guid siteMapId,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser)
        {
            var progress = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(progress, 10, $"Resolving SiteMap '{siteMapId:D}'...", cancellationToken).ConfigureAwait(false);

            var siteMap = RetrieveSiteMap(conn.OrgService, siteMapId);
            if (siteMap == null)
                return McpToolResults.Error($"SiteMap '{siteMapId:D}' not found.");

            var name = siteMap.GetAttributeValue<string>("sitemapname");
            var uniqueName = siteMap.GetAttributeValue<string>("sitemapnameunique");
            var isManaged = siteMap.GetAttributeValue<bool?>("ismanaged");
            var isAppAware = siteMap.GetAttributeValue<bool?>("isappaware");
            var siteMapXml = siteMap.GetAttributeValue<string>("sitemapxml");
            var displayLabel = !string.IsNullOrWhiteSpace(name)
                ? name
                : (!string.IsNullOrWhiteSpace(uniqueName) ? uniqueName : siteMapId.ToString("D"));

            if (isManaged != false)
                return McpToolResults.Error($"SiteMap '{displayLabel}' ({siteMapId:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be deleted.");

            if (string.IsNullOrWhiteSpace(uniqueName) ||
                uniqueName.Equals("SiteMap", StringComparison.OrdinalIgnoreCase) ||
                uniqueName.Equals("Default", StringComparison.OrdinalIgnoreCase))
            {
                return McpToolResults.Error($"SiteMap '{displayLabel}' ({siteMapId:D}) is the default or unnamed organization SiteMap and cannot be deleted.");
            }

            await McpDeletePipeline.ReportStageAsync(progress, 25, $"Checking live app references for SiteMap '{uniqueName}'...", cancellationToken).ConfigureAwait(false);

            var liveApps = FindLiveReferencingApps(conn.OrgService, siteMapId);
            if (liveApps.Count > 0)
            {
                var appSummary = string.Join(", ", liveApps.Select(FormatAppLabel));
                return McpToolResults.Error(
                    $"SiteMap '{uniqueName}' ({siteMapId:D}) is still referenced by {liveApps.Count} live model-driven app(s) ({appSummary}) and cannot be deleted.",
                    "Delete or detach the referencing app(s) first using manage_ui(resource='app').");
            }

            await McpDeletePipeline.ReportStageAsync(progress, 35, $"Checking deletion dependencies for SiteMap '{uniqueName}'...", cancellationToken).ConfigureAwait(false);

            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(conn.OrgService, SiteMapComponentType, siteMapId);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError($"SiteMap '{uniqueName}' ({siteMapId:D})", depCheck);

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE unmanaged, unreferenced SiteMap '{displayLabel}' ({uniqueName}, {siteMapId:D}). Live apps referencing it: 0. Dependencies: 0 blocker(s).",
                    new
                    {
                        action = "delete",
                        status = "not_executed",
                        siteMapId = siteMapId.ToString("D"),
                        name,
                        uniqueName,
                        published = false
                    });
            }

            await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting 2FA confirmation to delete SiteMap '{uniqueName}'...", cancellationToken).ConfigureAwait(false);

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Permanently delete unmanaged, unreferenced SiteMap '{displayLabel}' (uniqueName: '{uniqueName}', id: {siteMapId:D}) in '{envName}'?\n" +
                $"Live apps referencing it: 0. Deletion dependencies verified: 0 blocker(s).\n" +
                $"A full JSON backup (including SiteMap XML) will be saved before deletion. This action is irreversible.\n" +
                $"To confirm, check the box and type '{uniqueName}' exactly.",
                "confirmDeleteSiteMap",
                $"Confirm permanent deletion of SiteMap '{uniqueName}'",
                $"Deleting SiteMap '{uniqueName}'",
                cancelledResult: new
                {
                    action = "delete",
                    status = "not_confirmed",
                    siteMapId = siteMapId.ToString("D"),
                    name,
                    uniqueName,
                    published = false
                },
                requiredTextField: "confirmSiteMapName",
                requiredTextTitle: $"Type '{uniqueName}' to confirm",
                expectedTextValue: uniqueName,
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of SiteMap '{uniqueName}'...", cancellationToken).ConfigureAwait(false);

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpDeletePipeline.SaveJsonBackup(
                workspace,
                conn.EnvFolderName,
                McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost),
                tool: "manage_ui",
                resourceFolder: "sitemap",
                action: "delete",
                objectId: siteMapId,
                objectName: displayLabel,
                undoSupported: false,
                suffixWithExt: "delete.sitemap.json",
                snapshot: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    siteMapId,
                    name,
                    uniqueName,
                    isManaged,
                    isAppAware,
                    siteMapXml
                });

            await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting SiteMap '{uniqueName}' from Dataverse...", cancellationToken).ConfigureAwait(false);

            using (progress.StartHeartbeat($"Deleting SiteMap '{uniqueName}'", 80, 92))
            {
                DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "sitemap", siteMapId);
            }

            await McpDeletePipeline.ReportStageAsync(progress, 95, $"Publishing SiteMap customizations...", cancellationToken).ConfigureAwait(false);

            var published = PublishHelper.PublishSiteMap(conn.Context, conn.OrgService);

            await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted SiteMap '{uniqueName}'.", cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Deleted SiteMap '{displayLabel}' ({uniqueName}, {siteMapId:D}){(published ? " and published" : ". Publishing failed")}. Backup: {backupPath}",
                new
                {
                    action = "delete",
                    status = published ? "deleted" : "deleted_publish_failed",
                    siteMapId = siteMapId.ToString("D"),
                    name,
                    uniqueName,
                    backupPath,
                    published,
                    nextStep = published ? null : "Run manage_admin(resource='publish', payload={\"include_sitemap\":true}) to finish publishing."
                });
        }

        private static Entity? RetrieveSiteMap(IOrganizationService orgService, Guid siteMapId)
        {
            var query = new QueryExpression("sitemap")
            {
                ColumnSet = new ColumnSet("sitemapid", "sitemapname", "sitemapnameunique", "ismanaged", "isappaware", "sitemapxml"),
                TopCount = 1,
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("sitemapid", ConditionOperator.Equal, siteMapId)
                    }
                }
            };

            var found = orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
            if (found != null)
                return found;

            try
            {
                var unpublished = (RetrieveUnpublishedMultipleResponse)orgService.Execute(new RetrieveUnpublishedMultipleRequest
                {
                    Query = query
                });
                return unpublished.EntityCollection.Entities.FirstOrDefault();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"SiteMapDelete: unpublished sitemap read skipped: {ex.Message}");
                return null;
            }
        }

        private static void RecordIfMatchesCandidate(
            Entity entity,
            HashSet<Guid> candidateIds,
            Dictionary<Guid, Entity> liveById)
        {
            var appUniqueId = entity.GetAttributeValue<Guid?>("appmoduleidunique");
            if (appUniqueId.HasValue && candidateIds.Contains(appUniqueId.Value))
                liveById[entity.Id] = entity;
        }

        private static Guid? ExtractGuid(Entity entity, string attributeName)
        {
            if (!entity.Attributes.TryGetValue(attributeName, out var raw) || raw == null)
                return null;

            return raw switch
            {
                Guid guid => guid,
                EntityReference reference => reference.Id,
                string text when Guid.TryParse(text, out var parsed) => parsed,
                _ => null
            };
        }

        private static string FormatAppLabel(Entity app)
        {
            var appName = app.GetAttributeValue<string>("name");
            var uniqueName = app.GetAttributeValue<string>("uniquename");
            if (!string.IsNullOrWhiteSpace(appName) && !string.IsNullOrWhiteSpace(uniqueName))
                return $"{appName} ({uniqueName}, {app.Id:D})";
            if (!string.IsNullOrWhiteSpace(uniqueName))
                return $"{uniqueName} ({app.Id:D})";
            if (!string.IsNullOrWhiteSpace(appName))
                return $"{appName} ({app.Id:D})";
            return app.Id.ToString("D");
        }
    }
}
