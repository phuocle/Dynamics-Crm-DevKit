#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.View
{
    internal static class ViewPersonalSharingOperations
    {
        private const int DefaultMaxRecords = 50;
        private const int MaxAllowedRecords = 500;
        private const string DirectVsEffectiveNote =
            "Direct shares reflect explicit principalobjectaccess grants on this userquery only. " +
            "Effective access for a user/team may additionally include ownership, team membership, inherited shares, and security role privileges.";

        internal static CallToolResult ListShares(
            ConnectionBundle connection,
            Guid viewId,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken = default)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var (view, viewError) = ResolvePersonalViewForSharing(orgService, viewId, entityName, "list_shares");
                if (viewError != null || view == null)
                    return viewError!;

                var maxRecords = DefaultMaxRecords;
                if (payload.HasKey("max_records"))
                {
                    var rawMax = payload.GetNullableLong("max_records");
                    if (!rawMax.HasValue || rawMax.Value < 1 || rawMax.Value > MaxAllowedRecords)
                        return McpToolResults.Error($"payload.max_records must be an integer between 1 and {MaxAllowedRecords}.");
                    maxRecords = checked((int)rawMax.Value);
                }

                var page = 1;
                if (payload.HasKey("page"))
                {
                    var rawPage = payload.GetNullableLong("page");
                    if (!rawPage.HasValue || rawPage.Value < 1)
                        return McpToolResults.Error("payload.page must be an integer >= 1.");
                    page = checked((int)rawPage.Value);
                }

                var viewName = view.GetAttributeValue<string>("name") ?? viewId.ToString("D");
                var actualEntity = view.GetAttributeValue<string>("returnedtypecode") ?? "";

                var allShares = ReadDirectShareEntries(orgService, view);
                var totalCount = allShares.Count;
                var userCount = allShares.Count(s => s.PrincipalType == "systemuser");
                var teamCount = allShares.Count(s => s.PrincipalType == "team");

                var skip = (page - 1) * maxRecords;
                var paged = skip < totalCount
                    ? allShares.Skip(skip).Take(maxRecords).ToList()
                    : new List<PersonalViewShareEntry>();
                var hasMore = skip + paged.Count < totalCount;

                var shareDtos = paged.Select(s => new
                {
                    principalId = s.PrincipalId.ToString("D"),
                    principalType = s.PrincipalType,
                    principalKind = s.PrincipalType == "team" ? "team" : "user",
                    principalName = s.PrincipalName,
                    directAccessRightsMask = s.DirectAccessRightsMask,
                    directAccessRights = FormatAccessRights((AccessRights)s.DirectAccessRightsMask),
                    inheritedAccessRightsMask = s.InheritedAccessRightsMask,
                    inheritedAccessRights = FormatAccessRights((AccessRights)s.InheritedAccessRightsMask),
                    accessScope = "direct_share"
                }).ToArray();

                var summary = totalCount == 0
                    ? $"Personal View '{viewName}' ({viewId:D}) on '{actualEntity}' has no direct shares."
                    : $"Personal View '{viewName}' ({viewId:D}) on '{actualEntity}' has {totalCount} direct share(s) ({userCount} user(s), {teamCount} team(s)); showing page {page} ({shareDtos.Length} record(s)).";

                return McpToolResults.Success(summary, new
                {
                    action = "list_shares",
                    status = "success",
                    entity = actualEntity,
                    viewId = viewId.ToString("D"),
                    viewName,
                    source = "personal",
                    isPersonalView = true,
                    totalCount,
                    userCount,
                    teamCount,
                    page,
                    maxRecords,
                    returnedCount = shareDtos.Length,
                    hasMore,
                    directVsEffectiveNote = DirectVsEffectiveNote,
                    shares = shareDtos
                });
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static CallToolResult ShareBatch(
            ConnectionBundle connection,
            Guid viewId,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken = default)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var (view, viewError) = ResolvePersonalViewForSharing(orgService, viewId, entityName, "share_batch");
                if (viewError != null || view == null)
                    return viewError!;

                var (rawRecipients, parseError) = ParseBatchRecipients(payload);
                if (parseError != null)
                    return McpToolResults.Error(parseError);

                var (dedupedRecipients, mergedDuplicates) = DeduplicateRecipients(rawRecipients);
                var duplicatesMergedCount = rawRecipients.Count - dedupedRecipients.Count;

                var viewName = view.GetAttributeValue<string>("name") ?? viewId.ToString("D");
                var actualEntity = view.GetAttributeValue<string>("returnedtypecode") ?? "";
                var owner = view.GetAttributeValue<EntityReference>("ownerid");
                var target = new EntityReference("userquery", viewId);
                var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;

                var existingMap = ReadExistingDirectAccessMap(orgService, target);

                var perPrincipalResults = new List<object>(dedupedRecipients.Count);
                var grantedCount = 0;
                var modifiedCount = 0;
                var noChangesCount = 0;
                var dryRunPendingCount = 0;
                var failedCount = 0;

                foreach (var item in dedupedRecipients)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var principalLogical = item.PrincipalType;
                    var principalKind = principalLogical == "team" ? "team" : "user";
                    var principalRef = new EntityReference(principalLogical, item.PrincipalId);
                    var duplicateOccurrencesMerged = item.Occurrences - 1;

                    try
                    {
                        if (owner != null && owner.Id == item.PrincipalId &&
                            string.Equals(owner.LogicalName, principalLogical, StringComparison.OrdinalIgnoreCase))
                        {
                            failedCount++;
                            perPrincipalResults.Add(new
                            {
                                principalId = item.PrincipalId.ToString("D"),
                                principalType = principalLogical,
                                principalKind,
                                principalName = (string?)null,
                                status = "error",
                                appliedOperation = "none",
                                previousAccessRights = (string?)null,
                                requestedAccessRights = item.AccessRights.ToString(),
                                duplicateOccurrencesMerged,
                                error = $"Principal '{item.PrincipalId:D}' owns Personal View '{viewName}' ({viewId:D}). Sharing applies to recipients other than the owner."
                            });
                            continue;
                        }

                        var principalEntity = DataverseSharingReader.FindRecipient(orgService, principalRef);
                        if (principalEntity == null)
                        {
                            failedCount++;
                            perPrincipalResults.Add(new
                            {
                                principalId = item.PrincipalId.ToString("D"),
                                principalType = principalLogical,
                                principalKind,
                                principalName = (string?)null,
                                status = "error",
                                appliedOperation = "none",
                                previousAccessRights = (string?)null,
                                requestedAccessRights = item.AccessRights.ToString(),
                                duplicateOccurrencesMerged,
                                error = $"{(principalLogical == "team" ? "Team" : "User")} '{item.PrincipalId:D}' was not found."
                            });
                            continue;
                        }

                        var principalName = principalEntity.GetAttributeValue<string>(principalLogical == "team" ? "name" : "fullname");
                        var previous = existingMap.TryGetValue((principalLogical, item.PrincipalId), out var existingAccess)
                            ? existingAccess
                            : AccessRights.None;
                        var requested = item.Replace ? item.AccessRights : (previous | item.AccessRights);

                        if (requested == previous)
                        {
                            noChangesCount++;
                            perPrincipalResults.Add(new
                            {
                                principalId = item.PrincipalId.ToString("D"),
                                principalType = principalLogical,
                                principalKind,
                                principalName,
                                status = "no_changes",
                                appliedOperation = "none",
                                previousAccessRights = previous.ToString(),
                                requestedAccessRights = requested.ToString(),
                                duplicateOccurrencesMerged,
                                error = (string?)null
                            });
                            continue;
                        }

                        var op = previous == AccessRights.None ? "grant" : "modify";
                        if (dryRun)
                        {
                            dryRunPendingCount++;
                            perPrincipalResults.Add(new
                            {
                                principalId = item.PrincipalId.ToString("D"),
                                principalType = principalLogical,
                                principalKind,
                                principalName,
                                status = "not_executed",
                                appliedOperation = op,
                                previousAccessRights = previous.ToString(),
                                requestedAccessRights = requested.ToString(),
                                duplicateOccurrencesMerged,
                                error = (string?)null
                            });
                            continue;
                        }

                        DataverseSharingWriter.SetDirectAccess(connection.Context, orgService, target, principalRef, previous, requested);
                        existingMap[(principalLogical, item.PrincipalId)] = requested;

                        if (op == "grant") grantedCount++;
                        else modifiedCount++;

                        perPrincipalResults.Add(new
                        {
                            principalId = item.PrincipalId.ToString("D"),
                            principalType = principalLogical,
                            principalKind,
                            principalName,
                            status = op == "grant" ? "granted" : "modified",
                            appliedOperation = op,
                            previousAccessRights = previous.ToString(),
                            requestedAccessRights = requested.ToString(),
                            duplicateOccurrencesMerged,
                            error = (string?)null
                        });
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        failedCount++;
                        perPrincipalResults.Add(new
                        {
                            principalId = item.PrincipalId.ToString("D"),
                            principalType = principalLogical,
                            principalKind,
                            principalName = (string?)null,
                            status = "error",
                            appliedOperation = "none",
                            previousAccessRights = (string?)null,
                            requestedAccessRights = item.AccessRights.ToString(),
                            duplicateOccurrencesMerged,
                            error = ex.Message
                        });
                    }
                }

                var succeededCount = grantedCount + modifiedCount + noChangesCount;
                var mergedDuplicateDtos = mergedDuplicates.Select(d => new
                {
                    principalId = d.PrincipalId.ToString("D"),
                    principalType = d.PrincipalType,
                    principalKind = d.PrincipalType == "team" ? "team" : "user",
                    occurrences = d.Occurrences,
                    mergedCount = d.Occurrences - 1
                }).ToArray();

                var status = dryRun
                    ? (failedCount > 0 ? "dry_run_with_errors" : "not_executed")
                    : failedCount == 0
                        ? "completed"
                        : (succeededCount > 0 ? "partial" : "failed");

                var details = new
                {
                    action = "share_batch",
                    status,
                    entity = actualEntity,
                    viewId = viewId.ToString("D"),
                    viewName,
                    source = "personal",
                    isPersonalView = true,
                    inputCount = rawRecipients.Count,
                    uniquePrincipalCount = dedupedRecipients.Count,
                    duplicatesMergedCount,
                    mergedDuplicates = mergedDuplicateDtos,
                    grantedCount,
                    modifiedCount,
                    noChangesCount,
                    dryRunPendingCount = dryRun ? dryRunPendingCount : 0,
                    succeededCount,
                    failedCount,
                    results = perPrincipalResults
                };

                var dupNote = duplicatesMergedCount > 0
                    ? $" (merged {duplicatesMergedCount} duplicate principal(s) from {rawRecipients.Count} input item(s))"
                    : "";

                if (dryRun)
                {
                    return McpToolResults.DryRun(
                        $"Would process batch share of Personal View '{viewName}' ({viewId:D}) for {dedupedRecipients.Count} unique principal(s){dupNote}: {dryRunPendingCount} pending, {noChangesCount} unchanged, {failedCount} invalid/error.",
                        details);
                }

                if (failedCount > 0 && succeededCount > 0)
                {
                    return McpToolResults.Partial(
                        $"Partially shared Personal View '{viewName}' ({viewId:D}) across {dedupedRecipients.Count} unique principal(s){dupNote}: {grantedCount} granted, {modifiedCount} modified, {noChangesCount} unchanged, {failedCount} failed.",
                        details);
                }

                if (failedCount > 0)
                {
                    return McpToolResults.Error(
                        $"Batch share of Personal View '{viewName}' ({viewId:D}) failed for all {failedCount} unique principal(s){dupNote}.",
                        "Inspect per-principal errors in structuredContent.results.",
                        details);
                }

                return McpToolResults.Success(
                    $"Shared Personal View '{viewName}' ({viewId:D}) across {dedupedRecipients.Count} unique principal(s){dupNote}: {grantedCount} granted, {modifiedCount} modified, {noChangesCount} unchanged.",
                    details);
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static (Entity? View, CallToolResult? Error) ResolvePersonalViewForSharing(
            IOrganizationService orgService,
            Guid viewId,
            string? entityName,
            string actionName)
        {
            if (viewId == Guid.Empty)
                return (null, McpToolResults.Error(
                    $"A valid Personal View (userquery) GUID is required for action='{actionName}'.",
                    "Use manage_ui(resource='view', action='list') with payload.is_personal_view=true, then pass its GUID as id."));

            var uqQuery = new QueryExpression("userquery")
            {
                ColumnSet = new ColumnSet("userqueryid", "name", "returnedtypecode", "ownerid"),
                TopCount = 1
            };
            uqQuery.Criteria.AddCondition("userqueryid", ConditionOperator.Equal, viewId);
            var view = orgService.RetrieveMultiple(uqQuery)?.Entities?.FirstOrDefault();
            if (view == null)
            {
                var sqQuery = new QueryExpression("savedquery")
                {
                    ColumnSet = new ColumnSet("savedqueryid", "name"),
                    TopCount = 1
                };
                sqQuery.Criteria.AddCondition("savedqueryid", ConditionOperator.Equal, viewId);
                var sysView = orgService.RetrieveMultiple(sqQuery)?.Entities?.FirstOrDefault();
                if (sysView != null)
                {
                    var sysName = sysView.GetAttributeValue<string>("name") ?? viewId.ToString("D");
                    return (null, McpToolResults.Error(
                        $"Action '{actionName}' is only supported for Personal Views (userquery); '{sysName}' ({viewId:D}) is a System View (savedquery).",
                        "Pass a Personal View (userquery) GUID in id."));
                }

                return (null, McpToolResults.Error(
                    $"Personal View '{viewId:D}' was not found.",
                    "Use manage_ui(resource='view', action='list') with payload.is_personal_view=true to find valid Personal View IDs."));
            }

            var actualEntity = view.GetAttributeValue<string>("returnedtypecode");
            if (!string.IsNullOrWhiteSpace(entityName))
            {
                var resolvedEntity = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "manage_ui(resource='view')");
                if (!resolvedEntity.IsSuccess || !string.Equals(resolvedEntity.Value.LogicalName, actualEntity, StringComparison.OrdinalIgnoreCase))
                    return (null, McpToolResults.Error(
                        $"Personal View '{viewId:D}' belongs to table '{actualEntity}', not '{entityName.Trim()}'.",
                        "Pass the view's table in entity_name or omit it to select by GUID."));
            }

            return (view, null);
        }

        private static List<PersonalViewShareEntry> ReadDirectShareEntries(IOrganizationService orgService, Entity view)
        {
            var viewId = view.Id != Guid.Empty ? view.Id : view.GetAttributeValue<Guid>("userqueryid");
            var entries = new List<PersonalViewShareEntry>();

            bool poaSucceeded = false;
            try
            {
                var poaQuery = new QueryExpression("principalobjectaccess")
                {
                    ColumnSet = new ColumnSet("principalobjectaccessid", "principalid", "principaltypecode", "accessrightsmask", "inheritedaccessrightsmask")
                };
                poaQuery.Criteria.AddCondition("objectid", ConditionOperator.Equal, viewId);
                var poaRows = orgService.RetrieveMultiple(poaQuery)?.Entities;
                if (poaRows != null)
                {
                    poaSucceeded = true;
                    foreach (var row in poaRows)
                    {
                        var directMask = row.GetAttributeValue<int?>("accessrightsmask") ?? 0;
                        if (directMask <= 0)
                            continue;

                        var principalId = row.GetAttributeValue<Guid?>("principalid") ?? Guid.Empty;
                        if (principalId == Guid.Empty)
                            continue;

                        var principalType = NormalizePrincipalType(row);
                        var inheritedMask = row.GetAttributeValue<int?>("inheritedaccessrightsmask") ?? 0;
                        entries.Add(new PersonalViewShareEntry(principalId, principalType, null, directMask, inheritedMask));
                    }
                }
            }
            catch
            {
                // Fallback below when caller lacks direct principalobjectaccess read privilege.
            }

            if (!poaSucceeded)
            {
                var target = new EntityReference("userquery", viewId);
                var directShares = DataverseSharingReader.ReadDirectShares(orgService, target);
                foreach (var pa in directShares)
                {
                    if (pa?.Principal == null || pa.Principal.Id == Guid.Empty || pa.AccessMask == AccessRights.None)
                        continue;
                    var principalType = string.Equals(pa.Principal.LogicalName, "team", StringComparison.OrdinalIgnoreCase)
                        ? "team"
                        : "systemuser";
                    entries.Add(new PersonalViewShareEntry(pa.Principal.Id, principalType, null, (int)pa.AccessMask, 0));
                }
            }

            // Merge any duplicate POA rows by (principalType, principalId) and enrich display names
            var merged = new Dictionary<(string PrincipalType, Guid PrincipalId), PersonalViewShareEntry>();
            foreach (var entry in entries)
            {
                var key = (entry.PrincipalType, entry.PrincipalId);
                if (merged.TryGetValue(key, out var existing))
                {
                    merged[key] = existing with
                    {
                        DirectAccessRightsMask = existing.DirectAccessRightsMask | entry.DirectAccessRightsMask,
                        InheritedAccessRightsMask = existing.InheritedAccessRightsMask | entry.InheritedAccessRightsMask
                    };
                }
                else
                {
                    merged[key] = entry;
                }
            }

            var result = new List<PersonalViewShareEntry>(merged.Count);
            foreach (var entry in merged.Values
                .OrderBy(e => e.PrincipalType, StringComparer.OrdinalIgnoreCase)
                .ThenBy(e => e.PrincipalId))
            {
                string? name = null;
                try
                {
                    var found = DataverseSharingReader.FindRecipient(orgService, new EntityReference(entry.PrincipalType, entry.PrincipalId));
                    name = found?.GetAttributeValue<string>(entry.PrincipalType == "team" ? "name" : "fullname");
                }
                catch
                {
                    // Best-effort principal display name enrichment.
                }

                result.Add(entry with { PrincipalName = name });
            }

            return result;
        }

        private static Dictionary<(string PrincipalType, Guid PrincipalId), AccessRights> ReadExistingDirectAccessMap(
            IOrganizationService orgService,
            EntityReference target)
        {
            var map = new Dictionary<(string PrincipalType, Guid PrincipalId), AccessRights>();
            try
            {
                var directShares = DataverseSharingReader.ReadDirectShares(orgService, target);
                foreach (var pa in directShares)
                {
                    if (pa?.Principal == null || pa.Principal.Id == Guid.Empty)
                        continue;
                    var type = string.Equals(pa.Principal.LogicalName, "team", StringComparison.OrdinalIgnoreCase)
                        ? "team"
                        : "systemuser";
                    var key = (type, pa.Principal.Id);
                    map[key] = map.TryGetValue(key, out var prev) ? prev | pa.AccessMask : pa.AccessMask;
                }
                return map;
            }
            catch
            {
                // Fallback to principalobjectaccess query if RetrieveSharedPrincipalsAndAccess is unavailable
                try
                {
                    var poaQuery = new QueryExpression("principalobjectaccess")
                    {
                        ColumnSet = new ColumnSet("principalid", "principaltypecode", "accessrightsmask")
                    };
                    poaQuery.Criteria.AddCondition("objectid", ConditionOperator.Equal, target.Id);
                    var rows = orgService.RetrieveMultiple(poaQuery)?.Entities;
                    if (rows != null)
                    {
                        foreach (var row in rows)
                        {
                            var mask = row.GetAttributeValue<int?>("accessrightsmask") ?? 0;
                            var principalId = row.GetAttributeValue<Guid?>("principalid") ?? Guid.Empty;
                            if (mask <= 0 || principalId == Guid.Empty)
                                continue;
                            var type = NormalizePrincipalType(row);
                            var key = (type, principalId);
                            map[key] = map.TryGetValue(key, out var prev) ? prev | (AccessRights)mask : (AccessRights)mask;
                        }
                    }
                }
                catch
                {
                    // Proceed with empty map; GrantAccess will still be attempted.
                }
                return map;
            }
        }

        private static string NormalizePrincipalType(Entity poaRow)
        {
            var rawStr = poaRow.GetAttributeValue<string>("principaltypecode");
            if (!string.IsNullOrWhiteSpace(rawStr))
            {
                if (string.Equals(rawStr, "team", StringComparison.OrdinalIgnoreCase) || rawStr == "9")
                    return "team";
                return "systemuser";
            }

            var rawInt = poaRow.GetAttributeValue<int?>("principaltypecode");
            if (rawInt == 9)
                return "team";

            var rawOption = poaRow.GetAttributeValue<OptionSetValue>("principaltypecode")?.Value;
            if (rawOption == 9)
                return "team";

            return "systemuser";
        }

        private static (List<BatchRecipientItem> Items, string? Error) ParseBatchRecipients(McpPayload payload)
        {
            var items = new List<BatchRecipientItem>();

            AccessRights defaultRights = AccessRights.ReadAccess;
            if (payload.HasKey("access_rights"))
            {
                var (parsedDefault, err) = ParseAccessRightsElement(payload.GetJsonElement("access_rights"), "payload.access_rights");
                if (err != null)
                    return (items, err);
                defaultRights = parsedDefault;
            }

            var defaultReplace = payload.GetBool("replace", false);

            if (payload.HasKey("recipients"))
            {
                var recipientsEl = payload.GetJsonElement("recipients");
                if (recipientsEl is not { ValueKind: JsonValueKind.Array })
                    return (items, "payload.recipients must be a JSON array of objects ({ user_id|team_id, access_rights?, replace? }).");

                var index = 0;
                foreach (var entry in recipientsEl.Value.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object)
                        return (items, $"payload.recipients[{index}] must be a JSON object.");

                    var userIdStr = TryGetStringProperty(entry, "user_id");
                    var teamIdStr = TryGetStringProperty(entry, "team_id");
                    var hasUser = !string.IsNullOrWhiteSpace(userIdStr);
                    var hasTeam = !string.IsNullOrWhiteSpace(teamIdStr);

                    if (hasUser == hasTeam)
                        return (items, $"payload.recipients[{index}] must specify exactly one of 'user_id' or 'team_id'.");

                    var key = hasUser ? "user_id" : "team_id";
                    var rawId = hasUser ? userIdStr! : teamIdStr!;
                    if (!Guid.TryParse(rawId.Trim(), out var principalId) || principalId == Guid.Empty)
                        return (items, $"payload.recipients[{index}].{key} must be a non-empty GUID.");

                    var rights = defaultRights;
                    if (entry.TryGetProperty("access_rights", out var rightsProp) && rightsProp.ValueKind != JsonValueKind.Null)
                    {
                        var (parsed, err) = ParseAccessRightsElement(rightsProp, $"payload.recipients[{index}].access_rights");
                        if (err != null)
                            return (items, err);
                        rights = parsed;
                    }

                    var replace = defaultReplace;
                    if (entry.TryGetProperty("replace", out var replaceProp) && replaceProp.ValueKind != JsonValueKind.Null)
                    {
                        if (replaceProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                            return (items, $"payload.recipients[{index}].replace must be a JSON boolean.");
                        replace = replaceProp.GetBoolean();
                    }

                    items.Add(new BatchRecipientItem(hasUser ? "systemuser" : "team", principalId, rights, replace, 1));
                    index++;
                }
            }

            if (payload.HasKey("user_ids"))
            {
                var err = ParseIdArray(payload.GetJsonElement("user_ids"), "payload.user_ids", "systemuser", defaultRights, defaultReplace, items);
                if (err != null)
                    return (items, err);
            }

            if (payload.HasKey("team_ids"))
            {
                var err = ParseIdArray(payload.GetJsonElement("team_ids"), "payload.team_ids", "team", defaultRights, defaultReplace, items);
                if (err != null)
                    return (items, err);
            }

            if (items.Count == 0)
                return (items, "Provide at least one recipient via payload.recipients or payload.user_ids / payload.team_ids.");

            return (items, null);
        }

        private static string? ParseIdArray(
            JsonElement? element,
            string label,
            string principalType,
            AccessRights rights,
            bool replace,
            List<BatchRecipientItem> target)
        {
            if (element is not { ValueKind: JsonValueKind.Array })
                return $"{label} must be a JSON array of GUID strings.";

            var idx = 0;
            foreach (var item in element.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString()?.Trim(), out var guid) || guid == Guid.Empty)
                    return $"{label}[{idx}] must be a non-empty GUID string.";
                target.Add(new BatchRecipientItem(principalType, guid, rights, replace, 1));
                idx++;
            }
            return null;
        }

        private static string? TryGetStringProperty(JsonElement obj, string propName)
        {
            if (!obj.TryGetProperty(propName, out var prop) || prop.ValueKind == JsonValueKind.Null)
                return null;
            return prop.ValueKind == JsonValueKind.String ? prop.GetString() : prop.GetRawText();
        }

        private static (AccessRights Rights, string? Error) ParseAccessRightsElement(JsonElement? element, string label)
        {
            if (element == null || element.Value.ValueKind == JsonValueKind.Null)
                return (AccessRights.ReadAccess, null);

            var el = element.Value;
            if (el.ValueKind == JsonValueKind.Number)
            {
                if (!el.TryGetInt32(out var mask) || mask <= 0)
                    return (AccessRights.None, $"{label} must be a positive AccessRights bitmask (use action='unshare' to revoke).");
                return ((AccessRights)mask, null);
            }

            if (el.ValueKind == JsonValueKind.String)
                return ParseAccessRightsTokens((el.GetString() ?? "").Split([',', '|', ';', ' '], StringSplitOptions.RemoveEmptyEntries), label);

            if (el.ValueKind == JsonValueKind.Array)
            {
                var tokens = new List<string>();
                foreach (var item in el.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String)
                        return (AccessRights.None, $"{label} array items must be strings (e.g. 'read', 'write', 'delete', 'assign', 'share').");
                    var s = item.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                        tokens.Add(s.Trim());
                }
                return ParseAccessRightsTokens(tokens, label);
            }

            return (AccessRights.None, $"{label} must be a string, string array, or integer bitmask.");
        }

        private static (AccessRights Rights, string? Error) ParseAccessRightsTokens(IEnumerable<string> tokens, string label)
        {
            var result = AccessRights.None;
            foreach (var raw in tokens)
            {
                var token = raw.Trim().ToLowerInvariant();
                var flag = token switch
                {
                    "read" or "readaccess" => AccessRights.ReadAccess,
                    "write" or "writeaccess" => AccessRights.WriteAccess,
                    "delete" or "deleteaccess" => AccessRights.DeleteAccess,
                    "append" or "appendaccess" => AccessRights.AppendAccess,
                    "appendto" or "appendtoaccess" => AccessRights.AppendToAccess,
                    "assign" or "assignaccess" => AccessRights.AssignAccess,
                    "share" or "shareaccess" => AccessRights.ShareAccess,
                    _ => AccessRights.None
                };
                if (flag == AccessRights.None)
                    return (AccessRights.None, $"{label} contains unsupported access right '{raw}'. Valid values: read, write, delete, append, appendto, assign, share.");
                result |= flag;
            }

            if (result == AccessRights.None)
                return (AccessRights.None, $"{label} must specify at least one access right (use action='unshare' to revoke).");

            return (result, null);
        }

        private static (List<BatchRecipientItem> Unique, List<BatchRecipientItem> Duplicates) DeduplicateRecipients(List<BatchRecipientItem> raw)
        {
            var unique = new List<BatchRecipientItem>();
            var indexByKey = new Dictionary<(string PrincipalType, Guid PrincipalId), int>();

            foreach (var item in raw)
            {
                var key = (item.PrincipalType, item.PrincipalId);
                if (indexByKey.TryGetValue(key, out var existingIdx))
                {
                    var existing = unique[existingIdx];
                    unique[existingIdx] = existing with
                    {
                        AccessRights = existing.AccessRights | item.AccessRights,
                        Replace = existing.Replace || item.Replace,
                        Occurrences = existing.Occurrences + 1
                    };
                }
                else
                {
                    indexByKey[key] = unique.Count;
                    unique.Add(item);
                }
            }

            var duplicates = unique.Where(u => u.Occurrences > 1).ToList();
            return (unique, duplicates);
        }

        private static string[] FormatAccessRights(AccessRights mask)
        {
            if (mask == AccessRights.None)
                return Array.Empty<string>();

            var rights = new List<string>();
            if (mask.HasFlag(AccessRights.ReadAccess)) rights.Add("Read");
            if (mask.HasFlag(AccessRights.WriteAccess)) rights.Add("Write");
            if (mask.HasFlag(AccessRights.DeleteAccess)) rights.Add("Delete");
            if (mask.HasFlag(AccessRights.AppendAccess)) rights.Add("Append");
            if (mask.HasFlag(AccessRights.AppendToAccess)) rights.Add("AppendTo");
            if (mask.HasFlag(AccessRights.AssignAccess)) rights.Add("Assign");
            if (mask.HasFlag(AccessRights.ShareAccess)) rights.Add("Share");
            return rights.ToArray();
        }

        private sealed record PersonalViewShareEntry(
            Guid PrincipalId,
            string PrincipalType,
            string? PrincipalName,
            int DirectAccessRightsMask,
            int InheritedAccessRightsMask);

        private sealed record BatchRecipientItem(
            string PrincipalType,
            Guid PrincipalId,
            AccessRights AccessRights,
            bool Replace,
            int Occurrences);
    }
}
