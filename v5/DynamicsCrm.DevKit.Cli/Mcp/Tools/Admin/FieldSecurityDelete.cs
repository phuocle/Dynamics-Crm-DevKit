#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class FieldSecurityDelete
    {
        private const int FieldSecurityProfileComponentType = 70;
        internal static readonly Guid SystemAdminProfileId = new("572329c1-a042-4e22-be47-367c6374ea45");

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            Guid profileId,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var progress = McpProgressContext.Current;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await McpDeletePipeline.ReportStageAsync(progress, 10, $"Loading Field Security Profile '{profileId:D}'...", cancellationToken).ConfigureAwait(false);

                Entity profile;
                try
                {
                    profile = orgService.Retrieve("fieldsecurityprofile", profileId,
                        new ColumnSet("name", "description", "ismanaged"));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return McpToolResults.Error(
                        $"Field Security Profile '{profileId:D}' was not found.",
                        "Use manage_admin(resource='field_security', action='list') to discover available profiles.");
                }

                var name = profile.GetAttributeValue<string>("name") ?? profileId.ToString("D");
                var description = profile.GetAttributeValue<string>("description");
                var isManaged = profile.GetAttributeValue<bool?>("ismanaged");

                if (profileId == SystemAdminProfileId ||
                    string.Equals(name.Trim(), "System Administrator", StringComparison.OrdinalIgnoreCase))
                {
                    return McpToolResults.Error(
                        $"Field Security Profile '{name}' ({profileId:D}) is the built-in System Administrator profile and cannot be deleted.");
                }

                if (isManaged != false)
                {
                    return McpToolResults.Error(
                        $"Field Security Profile '{name}' ({profileId:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be deleted.");
                }

                await McpDeletePipeline.ReportStageAsync(progress, 30, $"Checking deletion dependencies for Field Security Profile '{name}'...", cancellationToken).ConfigureAwait(false);

                var depCheck = McpDeletePipeline.CheckDependenciesForDelete(orgService, FieldSecurityProfileComponentType, profileId);
                if (depCheck.HasBlockers)
                    return McpDeletePipeline.BuildDependencyBlockedError($"Field Security Profile '{name}' ({profileId:D})", depCheck);

                var (permissions, canReadUnmaskedCaptured) = RetrievePermissions(orgService, profileId);
                var users = RetrieveMembers(orgService, "systemuser", "systemuserprofiles", "systemuserid", "fullname", profileId);
                var teams = RetrieveMembers(orgService, "team", "teamprofiles", "teamid", "name", profileId);
                var totalAssigned = users.Length + teams.Length;

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would DELETE Field Security Profile '{name}' ({profileId:D}). Permissions: {permissions.Length}. Assigned users: {users.Length}, teams: {teams.Length}. Dependencies: 0 blocker(s).",
                        new
                        {
                            resource = "field_security",
                            action = "delete",
                            status = "not_executed",
                            profileId,
                            name,
                            description,
                            permissionCount = permissions.Length,
                            userCount = users.Length,
                            teamCount = teams.Length,
                            env = connection.EnvFolderName
                        });
                }

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } roleGateError)
                    return roleGateError;

                await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting confirmation to delete Field Security Profile '{name}'...", cancellationToken).ConfigureAwait(false);

                var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
                var requireTwoFactor = totalAssigned > 0;
                var message = requireTwoFactor
                    ? $"Delete Field Security Profile \"{name}\" in {envName}?\n" +
                      $"• {users.Length} user(s) and {teams.Length} team(s) will lose {permissions.Length} column permission(s).\n" +
                      "Backup saved automatically."
                    : $"Delete Field Security Profile \"{name}\" ({permissions.Length} permission(s)) in {envName}?\n" +
                      "Backup saved automatically. Cannot be undone.";

                var blocked = await InteractiveConfirmation.ConfirmAsync(
                    askUser,
                    connection.Context.BypassElicitation,
                    message,
                    "confirmDeleteFieldSecurityProfile",
                    "Yes, delete profile",
                    $"Deleting Field Security Profile '{name}'",
                    cancelledResult: new
                    {
                        resource = "field_security",
                        action = "delete",
                        status = "not_confirmed",
                        profileId,
                        name,
                        permissionCount = permissions.Length,
                        userCount = users.Length,
                        teamCount = teams.Length,
                        env = envName
                    },
                    requiredTextField: requireTwoFactor ? "confirmProfileName" : null,
                    requiredTextTitle: requireTwoFactor ? $"Type '{name}' to confirm" : null,
                    expectedTextValue: requireTwoFactor ? name : null,
                    treatFalseAsDeclined: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (blocked != null) return blocked;
                cancellationToken.ThrowIfCancellationRequested();

                await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of Field Security Profile '{name}'...", cancellationToken).ConfigureAwait(false);

                var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
                var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                    workspace,
                    connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                    tool: "manage_admin",
                    resource: "field_security",
                    action: "delete",
                    objectId: profileId,
                    objectName: name,
                    undoSupported: true,
                    suffixWithExt: "delete.fieldsecurity.json",
                    data: new
                    {
                        schemaVersion = 2,
                        backedUpAtUtc = DateTime.UtcNow,
                        profileId,
                        name,
                        description,
                        isManaged,
                        canReadUnmaskedCaptured,
                        permissions,
                        users,
                        teams
                    });

                await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting Field Security Profile '{name}' from Dataverse...", cancellationToken).ConfigureAwait(false);

                using (progress.StartHeartbeat($"Deleting Field Security Profile '{name}'", 85, 100))
                {
                    DataverseMutationExecutor.Delete(connection.Context, orgService, "fieldsecurityprofile", profileId);
                }

                await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted Field Security Profile '{name}'.", cancellationToken).ConfigureAwait(false);

                return McpToolResults.Success(
                    $"Deleted Field Security Profile '{name}' ({profileId:D}). Backup: {backupPath}",
                    new
                    {
                        resource = "field_security",
                        action = "delete",
                        status = "deleted",
                        profileId,
                        name,
                        permissionCount = permissions.Length,
                        userCount = users.Length,
                        teamCount = teams.Length,
                        backupPath,
                        env = envName
                    });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"Could not delete Field Security Profile '{profileId:D}': {ex.Message}");
            }
        }

        internal static async Task<CallToolResult> UndoAsync(
            ConnectionBundle connection,
            string? backupPathInput,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
                var currentHost = McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost);
                var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                    backupPathInput,
                    workspace,
                    expectedResource: "field_security",
                    currentEnvironmentHost: currentHost,
                    requiredExtension: ".fieldsecurity.json");
                if (loadError != null || loaded == null)
                    return loadError!;

                var data = loaded.Envelope.Data;
                var backupProfileId = McpUndoPipeline.GetGuid(data, "profileId") ?? Guid.Empty;
                var name = McpUndoPipeline.GetString(data, "name") ?? "Restored Field Security Profile";
                var description = McpUndoPipeline.GetString(data, "description");

                var permItems = new List<System.Text.Json.JsonElement>();
                if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "permissions", out var permsEl) &&
                    permsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var p in permsEl.EnumerateArray())
                        permItems.Add(p);
                }

                var legacyMissingUnmaskedCount = 0;
                var invalidUnmaskedCount = 0;
                foreach (var perm in permItems)
                {
                    if (!McpUndoPipeline.TryGetPropertyIgnoreCase(perm, "canReadUnmasked", out var unmaskedProp))
                    {
                        legacyMissingUnmaskedCount++;
                    }
                    else if (unmaskedProp.ValueKind != System.Text.Json.JsonValueKind.Null)
                    {
                        if (!unmaskedProp.TryGetInt32(out var code) || code is not (0 or 1 or 3))
                            invalidUnmaskedCount++;
                    }
                }

                if (invalidUnmaskedCount > 0)
                    return McpToolResults.Error(
                        $"Backup file '{loaded.ResolvedPath}' contains {invalidUnmaskedCount} permission(s) with an invalid canReadUnmasked code (valid: 0, 1, 3, or null). Refusing unsafe restore.");

                var userCount = McpUndoPipeline.TryGetPropertyIgnoreCase(data, "users", out var usersEl) &&
                                usersEl.ValueKind == System.Text.Json.JsonValueKind.Array ? usersEl.GetArrayLength() : 0;
                var teamCount = McpUndoPipeline.TryGetPropertyIgnoreCase(data, "teams", out var teamsEl) &&
                                teamsEl.ValueKind == System.Text.Json.JsonValueKind.Array ? teamsEl.GetArrayLength() : 0;

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    var legacyDryNote = legacyMissingUnmaskedCount > 0
                        ? $" WARNING: {legacyMissingUnmaskedCount} permission(s) in this legacy backup omit canReadUnmasked; undo will NOT infer broader unmasked read rights (defaults to NotAllowed/0) and will require review."
                        : "";
                    return McpToolResults.DryRun(
                        $"Would UNDO delete (re-create) Field Security Profile '{name}' ({backupProfileId:D}) with {permItems.Count} column permission(s) from '{loaded.ResolvedPath}'. " +
                        $"Users ({userCount}) and teams ({teamCount}) will NOT be auto-reassigned.{legacyDryNote}",
                        new
                        {
                            resource = "field_security",
                            action = "undo",
                            status = "not_executed",
                            profileId = backupProfileId,
                            name,
                            permissionCount = permItems.Count,
                            legacyMissingUnmaskedCount,
                            backedUpUserCount = userCount,
                            backedUpTeamCount = teamCount,
                            restoredFromBackup = loaded.ResolvedPath
                        });
                }

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } roleGateError)
                    return roleGateError;

                var profileEntity = new Entity("fieldsecurityprofile") { ["name"] = name };
                if (!string.IsNullOrEmpty(description))
                    profileEntity["description"] = description;

                var createdProfileId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                    connection.Context, orgService, profileEntity, backupProfileId,
                    out var reusedOriginalGuid, out var fallbackWarning);

                var warnings = new List<string>();
                if (!string.IsNullOrWhiteSpace(fallbackWarning))
                    warnings.Add(fallbackWarning);
                if (legacyMissingUnmaskedCount > 0)
                    warnings.Add($"Legacy backup omitted canReadUnmasked for {legacyMissingUnmaskedCount} permission(s); restored without escalating unmasked read rights (NotAllowed/0). Review and set can_read_unmasked explicitly via set_permissions.");

                var restoredPermissions = 0;
                var unmaskedUnsupportedCount = 0;
                foreach (var perm in permItems)
                {
                    var entityName = McpUndoPipeline.GetString(perm, "entityName");
                    var attrName = McpUndoPipeline.GetString(perm, "attributeLogicalName");
                    if (string.IsNullOrWhiteSpace(entityName) || string.IsNullOrWhiteSpace(attrName))
                        continue;

                    var permId = McpUndoPipeline.GetGuid(perm, "id") ?? Guid.Empty;
                    var canRead = McpUndoPipeline.GetInt(perm, "canRead") ?? 0;
                    var canCreate = McpUndoPipeline.GetInt(perm, "canCreate") ?? 0;
                    var canUpdate = McpUndoPipeline.GetInt(perm, "canUpdate") ?? 0;
                    int? canReadUnmasked = null;
                    if (McpUndoPipeline.TryGetPropertyIgnoreCase(perm, "canReadUnmasked", out var unmaskedEl) &&
                        unmaskedEl.ValueKind == System.Text.Json.JsonValueKind.Number &&
                        unmaskedEl.TryGetInt32(out var unmaskedCode))
                    {
                        canReadUnmasked = unmaskedCode;
                    }

                    try
                    {
                        var permEntity = new Entity("fieldpermission")
                        {
                            ["fieldsecurityprofileid"] = new EntityReference("fieldsecurityprofile", createdProfileId),
                            ["entityname"] = entityName,
                            ["attributelogicalname"] = attrName,
                            ["canread"] = new OptionSetValue(canRead),
                            ["cancreate"] = new OptionSetValue(canCreate),
                            ["canupdate"] = new OptionSetValue(canUpdate)
                        };
                        if (canReadUnmasked.HasValue)
                            permEntity["canreadunmasked"] = new OptionSetValue(canReadUnmasked.Value);

                        try
                        {
                            DevKitWorkspaceHelper.TryCreateWithOriginalGuid(connection.Context, orgService, permEntity, permId, out _, out _);
                            restoredPermissions++;
                        }
                        catch (Exception ex) when (canReadUnmasked.HasValue && IsUnsupportedUnmaskedError(ex))
                        {
                            unmaskedUnsupportedCount++;
                            if (canReadUnmasked.Value == 0)
                            {
                                permEntity.Attributes.Remove("canreadunmasked");
                                DevKitWorkspaceHelper.TryCreateWithOriginalGuid(connection.Context, orgService, permEntity, permId, out _, out _);
                                restoredPermissions++;
                                warnings.Add($"Environment does not support canreadunmasked; restored {entityName}.{attrName} without canreadunmasked (value was 0/NotAllowed).");
                            }
                            else
                            {
                                warnings.Add($"Environment does not support canreadunmasked; skipped setting canreadunmasked={canReadUnmasked.Value} on {entityName}.{attrName}. Restored base permissions only.");
                                permEntity.Attributes.Remove("canreadunmasked");
                                DevKitWorkspaceHelper.TryCreateWithOriginalGuid(connection.Context, orgService, permEntity, permId, out _, out _);
                                restoredPermissions++;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Failed to restore field permission {entityName}.{attrName}: {ex.Message}");
                    }
                }

                var guidSummary = reusedOriginalGuid
                    ? $"original ID ({createdProfileId:D}) preserved"
                    : $"assigned NEW ID ({createdProfileId:D}; original {backupProfileId:D} fallback)";
                var membershipNote = (userCount > 0 || teamCount > 0)
                    ? $" Backup listed {userCount} user(s) and {teamCount} team(s) — NOT auto-reassigned for security; re-assign manually via action='assign'."
                    : "";

                var needsReview = legacyMissingUnmaskedCount > 0 || unmaskedUnsupportedCount > 0 || restoredPermissions < permItems.Count;
                var resultPayload = new
                {
                    resource = "field_security",
                    action = "undo",
                    status = needsReview ? "undone_partial" : "undone",
                    profileId = createdProfileId,
                    originalProfileId = backupProfileId,
                    reusedOriginalGuid,
                    name,
                    permissionsRestored = restoredPermissions,
                    permissionsTotal = permItems.Count,
                    legacyMissingUnmaskedCount,
                    unmaskedUnsupportedCount,
                    backedUpUserCount = userCount,
                    backedUpTeamCount = teamCount,
                    warnings = warnings.Count > 0 ? warnings : null,
                    restoredFromBackup = loaded.ResolvedPath
                };

                var msg = $"Undid delete — re-created Field Security Profile '{name}' ({guidSummary}) with {restoredPermissions}/{permItems.Count} permission(s) from '{loaded.ResolvedPath}'.{membershipNote}";
                return needsReview
                    ? McpToolResults.Partial(msg + " Review warnings before treating restore as fully equivalent.", resultPayload)
                    : McpToolResults.Success(msg, resultPayload);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not undo Field Security Profile backup: {ex.Message}");
            }
        }

        private static (object[] Permissions, bool CanReadUnmaskedCaptured) RetrievePermissions(IOrganizationService orgService, Guid profileId)
        {
            var query = new QueryExpression("fieldpermission")
            {
                ColumnSet = new ColumnSet("entityname", "attributelogicalname", "canread", "cancreate", "canupdate", "canreadunmasked")
            };
            query.Criteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);

            List<Entity> rows;
            var capturedUnmasked = true;
            try
            {
                rows = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            }
            catch (Exception ex) when (IsUnsupportedUnmaskedError(ex))
            {
                capturedUnmasked = false;
                query.ColumnSet = new ColumnSet("entityname", "attributelogicalname", "canread", "cancreate", "canupdate");
                rows = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            }

            var items = rows.Select(row => (object)new
            {
                id = row.Id,
                entityName = row.GetAttributeValue<string>("entityname"),
                attributeLogicalName = row.GetAttributeValue<string>("attributelogicalname"),
                canRead = row.GetAttributeValue<OptionSetValue>("canread")?.Value,
                canCreate = row.GetAttributeValue<OptionSetValue>("cancreate")?.Value,
                canUpdate = row.GetAttributeValue<OptionSetValue>("canupdate")?.Value,
                canReadUnmasked = capturedUnmasked ? row.GetAttributeValue<OptionSetValue>("canreadunmasked")?.Value : null
            }).ToArray();
            return (items, capturedUnmasked);
        }

        private static bool IsUnsupportedUnmaskedError(Exception ex)
        {
            var msg = ex.Message ?? "";
            return msg.Contains("canreadunmasked", StringComparison.OrdinalIgnoreCase) &&
                   (msg.Contains("doesn't contain attribute", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("does not contain attribute", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                    msg.Contains("invalid", StringComparison.OrdinalIgnoreCase));
        }

        private static object[] RetrieveMembers(IOrganizationService orgService, string table, string intersect,
            string primaryId, string nameAttr, Guid profileId)
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(nameAttr) };
            var link = query.AddLink(intersect, primaryId, primaryId);
            link.LinkCriteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);
            var rows = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            return rows.Select(row => (object)new
            {
                id = row.Id,
                name = row.GetAttributeValue<string>(nameAttr)
            }).ToArray();
        }
    }
}
