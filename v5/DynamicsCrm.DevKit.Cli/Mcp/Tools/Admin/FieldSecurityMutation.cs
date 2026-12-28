#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class FieldSecurityMutation
    {
        internal sealed record Permission(string Entity, string Attribute, bool Read, bool Create, bool Update, int? CanReadUnmasked = null);
        internal sealed record Request(string? Name, string? Description, bool DryRun, Permission[] Permissions);

        internal static Request Parse(string action, JsonObject? payload)
        {
            payload ??= new JsonObject();
            var dryRun = false;
            string? Text(string key, int maxLength)
            {
                if (!payload.TryGetPropertyValue(key, out var node)) return null;
                if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || text.Length > maxLength)
                    throw new ArgumentException($"payload.{key} must be a string of at most {maxLength} characters.");
                return text;
            }
            var name = Text("name", 100)?.Trim();
            var description = Text("description", 2000);
            if ((action == "create" || name != null) && string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("payload.name must be a non-empty profile name.");
            if (action == "update" && name == null && description == null)
                throw new ArgumentException("Provide payload.name or payload.description for update.");
            var permissions = new List<Permission>();
            if (action == "set_permissions")
            {
                if (payload["permissions"] is not JsonArray items || items.Count is < 1 or > 100)
                    throw new ArgumentException("payload.permissions must contain 1 to 100 column permission objects.");
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var node in items)
                {
                    if (node is not JsonObject item || item.Count is < 5 or > 6 ||
                        item.Any(pair => pair.Key is not ("entity_name" or "attribute_name" or "can_read" or "can_create" or "can_update" or "can_read_unmasked")))
                        throw new ArgumentException("Each permission requires entity_name, attribute_name, can_read, can_create, can_update (and optional can_read_unmasked).");
                    string LogicalName(string key)
                    {
                        if (item[key] is not JsonValue value || !value.TryGetValue<string>(out var text) ||
                            string.IsNullOrWhiteSpace(text) || text.Length > 128 ||
                            text.Trim().Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
                            throw new ArgumentException($"permissions.{key} must be a table or column logical name.");
                        return text.Trim().ToLowerInvariant();
                    }
                    bool Grant(string key)
                    {
                        if (item[key] is not JsonValue value || !value.TryGetValue<bool>(out var grant))
                            throw new ArgumentException($"permissions.{key} must be a JSON Boolean.");
                        return grant;
                    }
                    int? ReadUnmasked()
                    {
                        if (!item.TryGetPropertyValue("can_read_unmasked", out var raw) || raw == null)
                            return null;
                        if (raw is JsonValue val)
                        {
                            if (val.TryGetValue<int>(out var intCode) && intCode is 0 or 1 or 3)
                                return intCode;
                            if (val.TryGetValue<string>(out var strVal) && !string.IsNullOrWhiteSpace(strVal))
                            {
                                return strVal.Trim().ToLowerInvariant() switch
                                {
                                    "0" or "notallowed" or "not_allowed" or "not allowed" => 0,
                                    "1" or "onerecord" or "one_record" or "one record" => 1,
                                    "3" or "allrecords" or "all_records" or "all records" => 3,
                                    _ => throw new ArgumentException($"Invalid permissions.can_read_unmasked '{strVal}'. Valid values: 'NotAllowed' (0), 'OneRecord' (1), or 'AllRecords' (3).")
                                };
                            }
                        }
                        throw new ArgumentException("permissions.can_read_unmasked must be 'NotAllowed' (0), 'OneRecord' (1), or 'AllRecords' (3).");
                    }
                    var permission = new Permission(LogicalName("entity_name"), LogicalName("attribute_name"),
                        Grant("can_read"), Grant("can_create"), Grant("can_update"), ReadUnmasked());
                    if (!seen.Add(permission.Entity + "." + permission.Attribute))
                        throw new ArgumentException("Each column may occur only once in payload.permissions.");
                    permissions.Add(permission);
                }
            }
            return new Request(name, description, dryRun, permissions.ToArray());
        }

        private const int FieldSecurityProfileComponentType = 70;

        internal static CallToolResult Run(ConnectionBundle connection, string action, Guid profileId, Request request,
            CancellationToken cancellationToken, string? solutionName = null)
        {
            var orgService = connection.OrgService;
            var applied = false;
            var changes = new List<object>();
            string? solutionUniqueName = null;
            var addedToSolution = false;
            object Details(string status) => solutionUniqueName == null
                ? new { resource = "field_security", action, status, profileId,
                    env = connection.EnvFolderName, changes = changes.ToArray() }
                : new { resource = "field_security", action, status, profileId,
                    env = connection.EnvFolderName, solutionUniqueName, addedToSolution, changes = changes.ToArray() };
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                SolutionResolveResult? resolvedSolution = null;
                if (action == "create" && !string.IsNullOrWhiteSpace(solutionName))
                {
                    resolvedSolution = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                    if (!resolvedSolution.IsSuccess)
                        return McpToolResults.Error(resolvedSolution.Error,
                            "Use inspect_metadata(resource='solution_components') to find an unmanaged solution.");
                    solutionUniqueName = resolvedSolution.UniqueName;
                }
                Entity? profile = null;
                if (action != "create")
                {
                    profile = orgService.Retrieve("fieldsecurityprofile", profileId, new ColumnSet("name", "description", "ismanaged", "versionnumber"));
                    if (IsProtected(profile))
                        return McpToolResults.Error("The Field Security Profile is managed or protected.", details: Details("blocked_protected"));
                }
                var transaction = new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection(), ReturnResponses = false };
                var expected = new List<Entity>();
                if (action is "create" or "update")
                {
                    var target = new Entity("fieldsecurityprofile", action == "create" ? Guid.NewGuid() : profileId);
                    if (request.Name != null && request.Name != profile?.GetAttributeValue<string>("name")) target["name"] = request.Name;
                    if (request.Description != null && request.Description != (profile?.GetAttributeValue<string>("description") ?? "")) target["description"] = request.Description;
                    changes.Add(new { previous = profile == null ? null : new { name = profile.GetAttributeValue<string>("name"), description = profile.GetAttributeValue<string>("description") },
                        requested = new { name = request.Name ?? profile?.GetAttributeValue<string>("name"), description = request.Description ?? profile?.GetAttributeValue<string>("description") } });
                    if (action == "create")
                    {
                        profileId = target.Id;
                        transaction.Requests.Add(new CreateRequest { Target = target });
                    }
                    else if (target.Attributes.Count > 0) transaction.Requests.Add(Update(target, profile!));
                    expected.Add(target);
                }
                else
                {
                    foreach (var permission in request.Permissions)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var metadata = ((RetrieveAttributeResponse)orgService.Execute(new RetrieveAttributeRequest
                        { EntityLogicalName = permission.Entity, LogicalName = permission.Attribute, RetrieveAsIfPublished = false })).AttributeMetadata;
                        if (metadata.IsSecured != true || (permission.Read && metadata.CanBeSecuredForRead != true) ||
                            (permission.Create && metadata.CanBeSecuredForCreate != true) || (permission.Update && metadata.CanBeSecuredForUpdate != true))
                            return McpToolResults.Error($"Column '{permission.Entity}.{permission.Attribute}' is not secured or does not support a requested permission.");
                        var query = new QueryExpression("fieldpermission")
                        { ColumnSet = new ColumnSet("canread", "cancreate", "canupdate", "canreadunmasked", "versionnumber"), TopCount = 2 };
                        query.Criteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);
                        query.Criteria.AddCondition("entityname", ConditionOperator.Equal, permission.Entity);
                        query.Criteria.AddCondition("attributelogicalname", ConditionOperator.Equal, permission.Attribute);
                        var current = orgService.RetrieveMultiple(query).Entities.SingleOrDefault();
                        var target = new Entity("fieldpermission", current?.Id ?? Guid.NewGuid())
                        {
                            ["canread"] = new OptionSetValue(permission.Read ? 4 : 0),
                            ["cancreate"] = new OptionSetValue(permission.Create ? 4 : 0),
                            ["canupdate"] = new OptionSetValue(permission.Update ? 4 : 0)
                        };
                        if (permission.CanReadUnmasked.HasValue)
                            target["canreadunmasked"] = new OptionSetValue(permission.CanReadUnmasked.Value);
                        changes.Add(new { entityName = permission.Entity, attributeName = permission.Attribute,
                            previous = current == null ? null : new { canRead = Code(current, "canread"), canCreate = Code(current, "cancreate"), canUpdate = Code(current, "canupdate"), canReadUnmasked = Code(current, "canreadunmasked") },
                            requested = new { canRead = Code(target, "canread"), canCreate = Code(target, "cancreate"), canUpdate = Code(target, "canupdate"), canReadUnmasked = permission.CanReadUnmasked ?? Code(current, "canreadunmasked") } });
                        if (current == null)
                        {
                            target["fieldsecurityprofileid"] = new EntityReference("fieldsecurityprofile", profileId);
                            target["entityname"] = permission.Entity;
                            target["attributelogicalname"] = permission.Attribute;
                            transaction.Requests.Add(new CreateRequest { Target = target });
                        }
                        else if (target.Attributes.Any(pair => Code(current, pair.Key) != Code(target, pair.Key)))
                            transaction.Requests.Add(Update(target, current));
                        expected.Add(target);
                    }
                }
                if (transaction.Requests.Count == 0)
                    return McpToolResults.Success("The profile already matches the requested configuration.", Details("no_changes"));
                if (request.DryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        solutionUniqueName != null
                            ? $"Would apply the displayed profile changes and add the profile to solution '{solutionUniqueName}'."
                            : "Would apply the displayed profile changes.",
                        Details("not_executed"));
                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate) return gate;
                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Execute(connection.Context, orgService, transaction);
                applied = true;
                foreach (var target in expected)
                {
                    var after = orgService.Retrieve(target.LogicalName, target.Id, new ColumnSet(target.Attributes.Keys.ToArray()));
                    if (target.Attributes.Any(pair => !Matches(pair.Key, pair.Value, after.GetAttributeValue<object>(pair.Key))))
                        return McpToolResults.Partial("The transaction completed but readback differed from the requested configuration.", Details("updated_readback_mismatch"));
                }
                if (resolvedSolution != null)
                {
                    var addResult = SolutionComponentCreateHelper.AddExistingComponent(
                        connection.Context,
                        orgService,
                        profileId,
                        FieldSecurityProfileComponentType,
                        resolvedSolution.UniqueName,
                        addRequiredComponents: false,
                        doNotIncludeSubcomponents: false);
                    if (!addResult.IsAddToSolution)
                        return McpToolResults.Partial(
                            $"Created the Field Security Profile, but could not add it to solution '{resolvedSolution.UniqueName}': {addResult.AddToSolutionWarning}",
                            Details("created_solution_add_failed"));
                    if (!SolutionComponentCreateHelper.IsComponentInSolution(orgService, resolvedSolution.SolutionId, profileId, FieldSecurityProfileComponentType))
                        return McpToolResults.Partial(
                            $"Created the Field Security Profile and requested adding it to solution '{resolvedSolution.UniqueName}', but the solutioncomponent record was not found on readback.",
                            Details("created_solution_verify_failed"));
                    addedToSolution = true;
                    return McpToolResults.Success(
                        $"Created and verified the Field Security Profile and added it to solution '{resolvedSolution.UniqueName}'.",
                        Details("created"));
                }
                return McpToolResults.Success("Applied and verified the profile configuration.", Details(action == "create" ? "created" : "updated"));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return applied ? McpToolResults.Partial($"The transaction completed but readback failed: {ex.Message}", Details("updated_readback_failed"))
                    : McpToolResults.Error($"Could not change the Field Security Profile: {ex.Message}");
            }
        }

        private static int? Code(Entity? row, string name) => row?.GetAttributeValue<OptionSetValue>(name)?.Value;

        internal static CallToolResult Copy(ConnectionBundle connection, Guid sourceProfileId, string? newName,
            string? newDescription, bool includeMembers, string? solutionName, CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (string.IsNullOrWhiteSpace(newName) || newName.Trim().Length > 100)
                return McpToolResults.Error("payload.name must be a non-empty profile name of at most 100 characters.");
            var trimmedName = newName.Trim();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = orgService.Retrieve("fieldsecurityprofile", sourceProfileId, new ColumnSet("name", "description"));
                var sourceName = source.GetAttributeValue<string>("name") ?? sourceProfileId.ToString("D");
                var description = newDescription ?? source.GetAttributeValue<string>("description");

                string? resolvedSolution = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var sol = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                    if (!sol.IsSuccess)
                        return McpToolResults.Error(sol.Error, "Use inspect_metadata(resource='solution_components') to find an unmanaged solution.");
                    resolvedSolution = sol.UniqueName;
                }

                var permQuery = new QueryExpression("fieldpermission")
                {
                    ColumnSet = new ColumnSet("entityname", "attributelogicalname", "canread", "cancreate", "canupdate", "canreadunmasked")
                };
                permQuery.Criteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, sourceProfileId);
                var sourcePerms = orgService.RetrieveMultiple(permQuery)?.Entities?.ToList() ?? [];

                var userIds = includeMembers ? RetrieveMemberIds(orgService, "systemuser", "systemuserprofiles", "systemuserid", sourceProfileId) : [];
                var teamIds = includeMembers ? RetrieveMemberIds(orgService, "team", "teamprofiles", "teamid", sourceProfileId) : [];

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                {
                    return McpToolResults.DryRun(
                        $"Would COPY Field Security Profile '{sourceName}' to '{trimmedName}' with {sourcePerms.Count} column permission(s)" +
                        (includeMembers ? $" and {userIds.Count} user(s), {teamIds.Count} team(s)." : " (memberships NOT copied)."),
                        new
                        {
                            resource = "field_security",
                            action = "copy",
                            status = "not_executed",
                            sourceProfileId,
                            sourceName,
                            name = trimmedName,
                            description,
                            permissionCount = sourcePerms.Count,
                            includeMembers,
                            userCount = userIds.Count,
                            teamCount = teamIds.Count,
                            solution = resolvedSolution
                        });
                }

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate) return gate;

                var newProfile = new Entity("fieldsecurityprofile") { ["name"] = trimmedName };
                if (!string.IsNullOrEmpty(description)) newProfile["description"] = description;
                var newProfileId = DataverseMutationExecutor.Create(connection.Context, orgService, newProfile);

                var copiedPerms = 0;
                var warnings = new List<string>();
                foreach (var srcPerm in sourcePerms)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var copyPerm = new Entity("fieldpermission")
                    {
                        ["fieldsecurityprofileid"] = new EntityReference("fieldsecurityprofile", newProfileId),
                        ["entityname"] = srcPerm.GetAttributeValue<string>("entityname"),
                        ["attributelogicalname"] = srcPerm.GetAttributeValue<string>("attributelogicalname"),
                        ["canread"] = srcPerm.GetAttributeValue<OptionSetValue>("canread") ?? new OptionSetValue(0),
                        ["cancreate"] = srcPerm.GetAttributeValue<OptionSetValue>("cancreate") ?? new OptionSetValue(0),
                        ["canupdate"] = srcPerm.GetAttributeValue<OptionSetValue>("canupdate") ?? new OptionSetValue(0)
                    };
                    if (srcPerm.GetAttributeValue<OptionSetValue>("canreadunmasked") is { } unmasked)
                        copyPerm["canreadunmasked"] = new OptionSetValue(unmasked.Value);
                    try
                    {
                        DataverseMutationExecutor.Create(connection.Context, orgService, copyPerm);
                        copiedPerms++;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Failed to copy permission {copyPerm["entityname"]}.{copyPerm["attributelogicalname"]}: {ex.Message}");
                    }
                }

                var membersCopied = 0;
                if (includeMembers)
                {
                    if (userIds.Count > 0)
                    {
                        var rel = new EntityReferenceCollection(userIds.Select(id => new EntityReference("systemuser", id)).ToList());
                        DataverseMutationExecutor.Associate(connection.Context, orgService, "fieldsecurityprofile", newProfileId, new Relationship("systemuserprofiles_association"), rel);
                        membersCopied += userIds.Count;
                    }
                    if (teamIds.Count > 0)
                    {
                        var rel = new EntityReferenceCollection(teamIds.Select(id => new EntityReference("team", id)).ToList());
                        DataverseMutationExecutor.Associate(connection.Context, orgService, "fieldsecurityprofile", newProfileId, new Relationship("teamprofiles_association"), rel);
                        membersCopied += teamIds.Count;
                    }
                }

                bool? addedToSolution = null;
                if (!string.IsNullOrWhiteSpace(resolvedSolution))
                {
                    var addResult = SolutionComponentCreateHelper.AddExistingComponent(connection.Context, orgService, newProfileId, FieldSecurityProfileComponentType, resolvedSolution, addRequiredComponents: false, doNotIncludeSubcomponents: false);
                    addedToSolution = addResult.IsAddToSolution;
                    if (!addResult.IsAddToSolution) warnings.Add($"Solution attach warning: {addResult.AddToSolutionWarning}");
                }

                var payload = new
                {
                    resource = "field_security",
                    action = "copy",
                    status = warnings.Count > 0 ? "created_partial" : "created",
                    sourceProfileId,
                    sourceName,
                    profileId = newProfileId,
                    name = trimmedName,
                    permissionsCopied = copiedPerms,
                    permissionsTotal = sourcePerms.Count,
                    includeMembers,
                    membersCopied,
                    addedToSolution,
                    warnings = warnings.Count > 0 ? warnings : null
                };
                var summary = $"Copied Field Security Profile '{sourceName}' to '{trimmedName}' ({newProfileId:D}) with {copiedPerms}/{sourcePerms.Count} permission(s) and {membersCopied} member(s).";
                return warnings.Count > 0 ? McpToolResults.Partial(summary, payload) : McpToolResults.Success(summary, payload);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not copy Field Security Profile: {ex.Message}");
            }
        }

        internal static CallToolResult RemovePermissions(ConnectionBundle connection, Guid profileId,
            JsonObject? payloadObj, CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            if (payloadObj?["permissions"] is not JsonArray items || items.Count is < 1 or > 100)
                return McpToolResults.Error("payload.permissions must contain 1 to 100 objects with entity_name and attribute_name.");

            var targets = new List<(string Entity, string Attribute)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in items)
            {
                if (node is not JsonObject obj ||
                    obj["entity_name"] is not JsonValue ev || !ev.TryGetValue<string>(out var entity) || string.IsNullOrWhiteSpace(entity) ||
                    obj["attribute_name"] is not JsonValue av || !av.TryGetValue<string>(out var attr) || string.IsNullOrWhiteSpace(attr))
                    return McpToolResults.Error("Each item in payload.permissions must specify non-empty entity_name and attribute_name.");
                var e = entity.Trim().ToLowerInvariant();
                var a = attr.Trim().ToLowerInvariant();
                if (seen.Add($"{e}.{a}")) targets.Add((e, a));
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var profile = orgService.Retrieve("fieldsecurityprofile", profileId, new ColumnSet("name", "ismanaged"));
                var profileName = profile.GetAttributeValue<string>("name") ?? profileId.ToString("D");
                if (IsProtected(profile))
                    return McpToolResults.Error("The Field Security Profile is managed or protected.",
                        details: new { resource = "field_security", action = "remove_permissions", status = "blocked_protected", profileId, profileName });

                var toDelete = new List<(string Entity, string Attribute, Guid PermId)>();
                var notFound = new List<string>();
                foreach (var (entity, attr) in targets)
                {
                    var query = new QueryExpression("fieldpermission") { ColumnSet = new ColumnSet("fieldpermissionid"), TopCount = 1 };
                    query.Criteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);
                    query.Criteria.AddCondition("entityname", ConditionOperator.Equal, entity);
                    query.Criteria.AddCondition("attributelogicalname", ConditionOperator.Equal, attr);
                    var existing = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
                    if (existing == null) notFound.Add($"{entity}.{attr}");
                    else toDelete.Add((entity, attr, existing.Id));
                }

                if (toDelete.Count == 0)
                    return McpToolResults.Success($"None of the requested column permissions exist on profile '{profileName}' (no changes).",
                        new { resource = "field_security", action = "remove_permissions", status = "no_changes", profileId, profileName, removedCount = 0, notFound });

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would REMOVE {toDelete.Count} column permission(s) from profile '{profileName}' (profile itself is preserved).",
                        new { resource = "field_security", action = "remove_permissions", status = "not_executed", profileId, profileName, plannedRemovals = toDelete.Select(x => $"{x.Entity}.{x.Attribute}").ToArray(), notFound });

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate) return gate;

                var removed = new List<string>();
                var errors = new List<string>();
                foreach (var (entity, attr, permId) in toDelete)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        DataverseMutationExecutor.Delete(connection.Context, orgService, "fieldpermission", permId);
                        removed.Add($"{entity}.{attr}");
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{entity}.{attr}: {ex.Message}");
                    }
                }

                var resultPayload = new
                {
                    resource = "field_security",
                    action = "remove_permissions",
                    status = errors.Count > 0 ? "partial" : "updated",
                    profileId,
                    profileName,
                    removedCount = removed.Count,
                    removed,
                    notFound = notFound.Count > 0 ? notFound : null,
                    errors = errors.Count > 0 ? errors : null
                };
                var summary = $"Removed {removed.Count} column permission(s) from profile '{profileName}' (profile preserved).";
                return errors.Count > 0 ? McpToolResults.Partial(summary, resultPayload) : McpToolResults.Success(summary, resultPayload);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Could not remove permissions from Field Security Profile: {ex.Message}");
            }
        }

        private static List<Guid> RetrieveMemberIds(IOrganizationService orgService, string table, string intersect, string primaryId, Guid profileId)
        {
            var query = new QueryExpression(table) { ColumnSet = new ColumnSet(false) };
            var link = query.AddLink(intersect, primaryId, primaryId);
            link.LinkCriteria.AddCondition("fieldsecurityprofileid", ConditionOperator.Equal, profileId);
            return orgService.RetrieveMultiple(query)?.Entities?.Select(e => e.Id).ToList() ?? [];
        }
        internal static bool IsProtected(Entity profile) => profile.GetAttributeValue<bool>("ismanaged") ||
            string.Equals(profile.GetAttributeValue<string>("name"), "System Administrator", StringComparison.OrdinalIgnoreCase);
        private static bool Matches(string name, object expected, object? actual) =>
            name == "description" ? string.Equals((string)expected, (string?)actual ?? "", StringComparison.Ordinal) : Equals(expected, actual);
        private static UpdateRequest Update(Entity target, Entity previous)
        {
            target.RowVersion = previous.RowVersion ?? previous.GetAttributeValue<long?>("versionnumber")?.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(target.RowVersion))
                throw new InvalidOperationException("Dataverse did not return a row version for the update.");
            return new UpdateRequest { Target = target, ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches };
        }
    }
}
