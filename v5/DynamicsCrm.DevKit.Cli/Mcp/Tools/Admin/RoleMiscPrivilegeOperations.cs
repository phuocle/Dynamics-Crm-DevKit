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
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class RoleMiscPrivilegeOperations
    {
        internal sealed record MiscPrivilegeSpec(
            string Name,
            bool IsDeprecated,
            string Category,
            string Notes);

        private sealed record RequestedMiscChange(
            MiscPrivilegeSpec Spec,
            bool IsGrant,
            PrivilegeDepth? RequestedDepth);

        private sealed record PrivilegeMetadataRow(
            Guid PrivilegeId,
            string Name,
            bool? CanBeBasic,
            bool? CanBeLocal,
            bool? CanBeDeep,
            bool? CanBeGlobal);

        internal static readonly IReadOnlyDictionary<string, MiscPrivilegeSpec> AllowedMiscPrivileges =
            new Dictionary<string, MiscPrivilegeSpec>(StringComparer.OrdinalIgnoreCase)
            {
                ["prvExportToExcel"] = new(
                    "prvExportToExcel",
                    IsDeprecated: false,
                    Category: "Miscellaneous",
                    Notes: "Export data to Microsoft Excel."),
                ["prvBulkDelete"] = new(
                    "prvBulkDelete",
                    IsDeprecated: false,
                    Category: "Miscellaneous",
                    Notes: "Create and run Bulk Delete system jobs."),
                ["prvPublishCustomization"] = new(
                    "prvPublishCustomization",
                    IsDeprecated: true,
                    Category: "Customization",
                    Notes: "Deprecated in Dataverse. Read status and revoke are allowed; granting is blocked by default.")
            };

        private static readonly string[] DefaultInspectOrder =
        [
            "prvExportToExcel",
            "prvBulkDelete",
            "prvPublishCustomization"
        ];

        internal static CallToolResult HandleGet(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var requestedNames = ParseInspectNames(payload, out var nameError);
            if (nameError != null)
                return nameError;

            var resolved = RoleGovernanceOperations.ResolveRole(
                orgService, target, payload, "get_misc_privileges", "exact", allowFamilyRootCollapse: false, cancellationToken);
            if (resolved.Error != null)
                return resolved.Error;

            var role = resolved.Role!;
            var roleId = RoleGovernanceOperations.GetRoleId(role);
            var roleName = role.GetAttributeValue<string>("name") ?? roleId.ToString("D");

            var metadataByName = QueryPrivilegeMetadata(orgService, requestedNames, cancellationToken);
            var rolePrivileges = RetrieveRolePrivileges(orgService, roleId);
            var roleDepthByPrivId = rolePrivileges
                .GroupBy(p => p.PrivilegeId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => DepthRank(p.Depth)).First().Depth);

            var items = new List<object>();
            var assignedCount = 0;
            foreach (var name in requestedNames)
            {
                var spec = AllowedMiscPrivileges[name];
                var found = metadataByName.TryGetValue(spec.Name, out var meta);
                PrivilegeDepth? depthValue = found && roleDepthByPrivId.TryGetValue(meta!.PrivilegeId, out var currentDepth)
                    ? currentDepth
                    : null;
                var assigned = depthValue.HasValue;
                if (assigned) assignedCount++;

                items.Add(new
                {
                    name = spec.Name,
                    privilegeId = found ? meta!.PrivilegeId.ToString("D") : null,
                    foundInOrg = found,
                    assigned,
                    depth = depthValue.HasValue ? FormatDepthLabel(depthValue.Value) : null,
                    depthEnum = depthValue?.ToString(),
                    allowedDepths = found ? GetAllowedDepthLabels(meta!) : Array.Empty<string>(),
                    category = spec.Category,
                    deprecated = spec.IsDeprecated,
                    grantBlockedByDefault = spec.IsDeprecated,
                    notes = spec.Notes
                });
            }

            var buRef = role.GetAttributeValue<EntityReference>("businessunitid");
            return McpToolResults.Success(
                $"Role '{roleName}' ({roleId:D}): {assignedCount}/{items.Count} allowlisted miscellaneous privilege(s) assigned.",
                new
                {
                    action = "get_misc_privileges",
                    roleId = roleId.ToString("D"),
                    roleName,
                    businessUnitId = buRef?.Id.ToString("D"),
                    businessUnitName = buRef?.Name,
                    allowlistedPrivileges = DefaultInspectOrder,
                    assignedCount,
                    totalChecked = items.Count,
                    privileges = items.ToArray()
                });
        }

        internal static async Task<CallToolResult> HandleSetAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var changes = ParseRequestedChanges(payload, out var parseError);
            if (parseError != null)
                return parseError;

            // Block granting deprecated privileges before any Dataverse write or confirmation
            var blockedDeprecated = changes
                .Where(c => c.IsGrant && c.Spec.IsDeprecated)
                .Select(c => c.Spec.Name)
                .ToArray();
            if (blockedDeprecated.Length > 0)
            {
                return McpToolResults.Error(
                    $"Granting deprecated miscellaneous privilege(s) is blocked by default: {string.Join(", ", blockedDeprecated)}.",
                    "Deprecated privileges such as prvPublishCustomization can only be inspected (get_misc_privileges) or revoked (operation='revoke'). No changes were made.",
                    new
                    {
                        action = "set_misc_privileges",
                        status = "blocked_deprecated",
                        executed = false,
                        blockedPrivileges = blockedDeprecated
                    });
            }

            var resolved = RoleGovernanceOperations.ResolveRole(
                conn.OrgService, target, payload, "set_misc_privileges", "exact", allowFamilyRootCollapse: false, cancellationToken);
            if (resolved.Error != null)
                return resolved.Error;

            var role = resolved.Role!;
            var roleId = RoleGovernanceOperations.GetRoleId(role);
            var roleName = role.GetAttributeValue<string>("name") ?? roleId.ToString("D");

            var isCustomizable = role.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value ?? true;
            if (!isCustomizable)
                return McpToolResults.Error(
                    $"Role '{roleName}' ({roleId:D}) is not customizable and its privileges cannot be modified.",
                    "Copy the role into a custom role before modifying privileges.");

            var parentRoleRef = role.GetAttributeValue<EntityReference>("parentroleid");
            if (parentRoleRef != null && parentRoleRef.Id != Guid.Empty)
            {
                var rootId = RoleGovernanceOperations.GetRootRoleId(role);
                return McpToolResults.Error(
                    $"Role '{roleName}' ({roleId:D}) is a Business Unit child role. Privileges must be modified on the root role ({rootId:D}).",
                    $"Re-call with target='{rootId:D}'.");
            }

            // Lookup privilege metadata by exact name
            var requestedNames = changes.Select(c => c.Spec.Name).ToArray();
            var metadataByName = QueryPrivilegeMetadata(conn.OrgService, requestedNames, cancellationToken);
            var missingInOrg = requestedNames.Where(n => !metadataByName.ContainsKey(n)).ToArray();
            if (missingInOrg.Length > 0)
                return McpToolResults.Error(
                    $"Privilege(s) not found in Dataverse privilege metadata: {string.Join(", ", missingInOrg)}.",
                    "Verify the target environment supports these privileges. No changes were made.");

            // Validate requested grant depths against privilege metadata
            var resolvedGrants = new List<(MiscPrivilegeSpec Spec, PrivilegeMetadataRow Meta, PrivilegeDepth Depth)>();
            var resolvedRevokes = new List<(MiscPrivilegeSpec Spec, PrivilegeMetadataRow Meta)>();
            foreach (var change in changes)
            {
                var meta = metadataByName[change.Spec.Name];
                if (change.IsGrant)
                {
                    var targetDepth = change.RequestedDepth ?? GetDefaultGrantDepth(meta);
                    if (!IsDepthAllowed(meta, targetDepth))
                    {
                        var allowed = GetAllowedDepthLabels(meta);
                        return McpToolResults.Error(
                            $"Depth '{FormatDepthLabel(targetDepth)}' is not valid for privilege '{change.Spec.Name}'.",
                            $"Allowed depth(s) for '{change.Spec.Name}': {(allowed.Length > 0 ? string.Join(", ", allowed) : "Organization")}. No changes were made.");
                    }
                    resolvedGrants.Add((change.Spec, meta, targetDepth));
                }
                else
                {
                    resolvedRevokes.Add((change.Spec, meta));
                }
            }

            // Read current privileges on the role via RetrieveRolePrivilegesRoleRequest
            var currentPrivileges = RetrieveRolePrivileges(conn.OrgService, roleId);
            var currentDepthByPrivId = currentPrivileges
                .GroupBy(p => p.PrivilegeId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => DepthRank(p.Depth)).First().Depth);

            var toGrant = new List<(MiscPrivilegeSpec Spec, PrivilegeMetadataRow Meta, PrivilegeDepth TargetDepth, PrivilegeDepth? PreviousDepth)>();
            var toRevoke = new List<(MiscPrivilegeSpec Spec, PrivilegeMetadataRow Meta, PrivilegeDepth PreviousDepth)>();
            var skipped = new List<object>();

            foreach (var (spec, meta, depth) in resolvedGrants)
            {
                if (currentDepthByPrivId.TryGetValue(meta.PrivilegeId, out var existingDepth))
                {
                    if (existingDepth == depth)
                    {
                        skipped.Add(new { name = spec.Name, operation = "grant", reason = $"already_assigned_at_{FormatDepthLabel(depth)}" });
                        continue;
                    }
                    toGrant.Add((spec, meta, depth, existingDepth));
                }
                else
                {
                    toGrant.Add((spec, meta, depth, null));
                }
            }

            foreach (var (spec, meta) in resolvedRevokes)
            {
                if (!currentDepthByPrivId.TryGetValue(meta.PrivilegeId, out var existingDepth))
                {
                    skipped.Add(new { name = spec.Name, operation = "revoke", reason = "not_currently_assigned" });
                    continue;
                }
                toRevoke.Add((spec, meta, existingDepth));
            }

            if (toGrant.Count == 0 && toRevoke.Count == 0)
            {
                return McpToolResults.Success(
                    $"Role '{roleName}' ({roleId:D}) already matches the requested miscellaneous privileges (no changes).",
                    new
                    {
                        action = "set_misc_privileges",
                        status = "no_changes",
                        roleId = roleId.ToString("D"),
                        roleName,
                        granted = Array.Empty<object>(),
                        revoked = Array.Empty<object>(),
                        skipped = skipped.ToArray()
                    });
            }

            // Check caller privileges before dry-run/confirmation/write — never allow privilege escalation
            var callerCheckError = ValidateCallerPrivileges(conn.OrgService, roleId, roleName, toGrant, toRevoke);
            if (callerCheckError != null)
                return callerCheckError;

            var plannedGrants = toGrant.Select(g => new
            {
                name = g.Spec.Name,
                privilegeId = g.Meta.PrivilegeId.ToString("D"),
                depth = FormatDepthLabel(g.TargetDepth),
                depthEnum = g.TargetDepth.ToString(),
                previousDepth = g.PreviousDepth.HasValue ? FormatDepthLabel(g.PreviousDepth.Value) : null
            }).ToArray();

            var plannedRevokes = toRevoke.Select(r => new
            {
                name = r.Spec.Name,
                privilegeId = r.Meta.PrivilegeId.ToString("D"),
                previousDepth = FormatDepthLabel(r.PreviousDepth),
                deprecated = r.Spec.IsDeprecated
            }).ToArray();

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would update miscellaneous privileges on role '{roleName}' ({roleId:D}): grant {plannedGrants.Length}, revoke {plannedRevokes.Length}, skipped {skipped.Count}.",
                    new
                    {
                        action = "set_misc_privileges",
                        status = "not_executed",
                        dryRun = true,
                        roleId = roleId.ToString("D"),
                        roleName,
                        plannedGrants,
                        plannedRevokes,
                        skipped = skipped.ToArray()
                    });
            }

            var grantSummary = plannedGrants.Length > 0
                ? $"Grant: {string.Join(", ", plannedGrants.Select(g => $"{g.name} ({g.depth})"))}"
                : null;
            var revokeSummary = plannedRevokes.Length > 0
                ? $"Revoke: {string.Join(", ", plannedRevokes.Select(r => r.name))}"
                : null;
            var changeLines = string.Join("\n", new[] { grantSummary, revokeSummary }.Where(s => s != null).Select(s => $"• {s}"));

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Update miscellaneous privileges on role \"{roleName}\" ({roleId:D}) in {conn.EnvFolderName}?\n{changeLines}\n• Uses targeted AddPrivilegesRole / RemovePrivilegeRole (never replaces all role privileges).",
                "confirmSetMiscPrivileges",
                "Yes, update role privileges",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"set_misc_privileges on role {roleName}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
            {
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Updating miscellaneous privileges on role '{roleName}'",
                    new
                    {
                        action = "set_misc_privileges",
                        roleId = roleId.ToString("D"),
                        roleName,
                        plannedGrants,
                        plannedRevokes
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Execute targeted SDK requests ONLY — NEVER ReplacePrivilegesRoleRequest
            if (toGrant.Count > 0)
            {
                var addRequest = new AddPrivilegesRoleRequest
                {
                    RoleId = roleId,
                    Privileges = toGrant.Select(g => new RolePrivilege
                    {
                        PrivilegeId = g.Meta.PrivilegeId,
                        Depth = g.TargetDepth
                    }).ToArray()
                };
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, addRequest);
            }

            foreach (var item in toRevoke)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var removeRequest = new RemovePrivilegeRoleRequest
                {
                    RoleId = roleId,
                    PrivilegeId = item.Meta.PrivilegeId
                };
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, removeRequest);
            }

            return McpToolResults.Success(
                $"Updated miscellaneous privileges on role '{roleName}' ({roleId:D}): granted {plannedGrants.Length}, revoked {plannedRevokes.Length}, skipped {skipped.Count}.",
                new
                {
                    action = "set_misc_privileges",
                    status = "updated",
                    roleId = roleId.ToString("D"),
                    roleName,
                    granted = plannedGrants,
                    revoked = plannedRevokes,
                    skipped = skipped.ToArray()
                });
        }

        private static CallToolResult? ValidateCallerPrivileges(
            IOrganizationService orgService,
            Guid roleId,
            string roleName,
            List<(MiscPrivilegeSpec Spec, PrivilegeMetadataRow Meta, PrivilegeDepth TargetDepth, PrivilegeDepth? PreviousDepth)> toGrant,
            List<(MiscPrivilegeSpec Spec, PrivilegeMetadataRow Meta, PrivilegeDepth PreviousDepth)> toRevoke)
        {
            var whoResponse = (WhoAmIResponse)orgService.Execute(new WhoAmIRequest());
            var callerUserId = whoResponse.UserId;

            var callerPrivResponse = (RetrieveUserPrivilegesResponse)orgService.Execute(
                new RetrieveUserPrivilegesRequest { UserId = callerUserId });
            var callerDepthByPrivId = (callerPrivResponse?.RolePrivileges ?? [])
                .GroupBy(p => p.PrivilegeId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => DepthRank(p.Depth)).First().Depth);

            var escalations = new List<object>();
            foreach (var (spec, meta, targetDepth, _) in toGrant)
            {
                if (!callerDepthByPrivId.TryGetValue(meta.PrivilegeId, out var callerDepth))
                {
                    escalations.Add(new
                    {
                        privilege = spec.Name,
                        privilegeId = meta.PrivilegeId.ToString("D"),
                        requestedDepth = FormatDepthLabel(targetDepth),
                        callerDepth = (string?)null,
                        reason = "caller_missing_privilege"
                    });
                }
                else if (DepthRank(callerDepth) < DepthRank(targetDepth))
                {
                    escalations.Add(new
                    {
                        privilege = spec.Name,
                        privilegeId = meta.PrivilegeId.ToString("D"),
                        requestedDepth = FormatDepthLabel(targetDepth),
                        callerDepth = FormatDepthLabel(callerDepth),
                        reason = "caller_depth_lower_than_requested"
                    });
                }
            }

            if (escalations.Count > 0)
            {
                return McpToolResults.Error(
                    $"Caller privilege escalation blocked on role '{roleName}' ({roleId:D}): the calling user ({callerUserId:D}) cannot grant privileges or depths exceeding their own effective privileges.",
                    "Request a lower depth or execute as a user who holds the required privilege at or above the requested depth. No changes were made.",
                    new
                    {
                        action = "set_misc_privileges",
                        status = "blocked_privilege_escalation",
                        executed = false,
                        roleId = roleId.ToString("D"),
                        roleName,
                        callerUserId = callerUserId.ToString("D"),
                        violations = escalations.ToArray()
                    });
            }

            var missingForRevoke = new List<object>();
            foreach (var (spec, meta, _) in toRevoke)
            {
                if (!callerDepthByPrivId.ContainsKey(meta.PrivilegeId))
                {
                    missingForRevoke.Add(new
                    {
                        privilege = spec.Name,
                        privilegeId = meta.PrivilegeId.ToString("D"),
                        reason = "caller_missing_privilege_to_revoke"
                    });
                }
            }

            if (missingForRevoke.Count > 0)
            {
                return McpToolResults.Error(
                    $"Caller lacks privilege(s) required to revoke from role '{roleName}' ({roleId:D}).",
                    "Dataverse requires the calling user to hold a privilege in order to revoke it from a role. No changes were made.",
                    new
                    {
                        action = "set_misc_privileges",
                        status = "blocked_insufficient_caller_privilege",
                        executed = false,
                        roleId = roleId.ToString("D"),
                        roleName,
                        callerUserId = callerUserId.ToString("D"),
                        violations = missingForRevoke.ToArray()
                    });
            }

            return null;
        }

        private static string[] ParseInspectNames(McpPayload payload, out CallToolResult? error)
        {
            error = null;
            var raw = payload.GetStringArray("privilege_names");
            if (raw == null || raw.Length == 0)
                return DefaultInspectOrder;

            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var disallowed = new List<string>();

            foreach (var entry in raw)
            {
                var trimmed = entry?.Trim() ?? "";
                if (string.IsNullOrEmpty(trimmed))
                {
                    error = McpToolResults.Error("payload.privilege_names cannot contain empty values.");
                    return [];
                }
                if (!AllowedMiscPrivileges.TryGetValue(trimmed, out var spec))
                {
                    disallowed.Add(trimmed);
                    continue;
                }
                if (seen.Add(spec.Name))
                    result.Add(spec.Name);
            }

            if (disallowed.Count > 0)
            {
                error = McpToolResults.Error(
                    $"Privilege(s) not in miscellaneous privilege allowlist: {string.Join(", ", disallowed)}.",
                    $"Allowlisted miscellaneous privileges: {string.Join(", ", DefaultInspectOrder)}.");
                return [];
            }

            return result.ToArray();
        }

        private static List<RequestedMiscChange> ParseRequestedChanges(McpPayload payload, out CallToolResult? error)
        {
            error = null;
            JsonArray? items = null;

            if (payload.TryGetNode("misc_privileges", out var node) && node != null)
            {
                items = CoerceJsonArray(node, "misc_privileges", out error);
                if (error != null) return [];
            }
            else if (payload.TryGetNode("privileges", out var fallbackNode) && fallbackNode != null)
            {
                items = CoerceJsonArray(fallbackNode, "privileges", out error);
                if (error != null) return [];
            }

            if (items == null || items.Count == 0)
            {
                error = McpToolResults.Error(
                    "payload.misc_privileges must be a non-empty JSON array of miscellaneous privilege changes.",
                    "Example: [{\"name\":\"prvExportToExcel\",\"operation\":\"grant\",\"depth\":\"Organization\"},{\"name\":\"prvBulkDelete\",\"operation\":\"revoke\"}]");
                return [];
            }

            var changes = new List<RequestedMiscChange>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var itemNode in items)
            {
                if (itemNode is not JsonObject obj)
                {
                    error = McpToolResults.Error("Each entry in payload.misc_privileges must be a JSON object with 'name' and 'operation' (or 'depth').");
                    return [];
                }

                var rawName = GetObjectString(obj, "name") ?? GetObjectString(obj, "privilege");
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    error = McpToolResults.Error("Each entry in payload.misc_privileges requires a non-empty 'name'.");
                    return [];
                }
                var trimmedName = rawName.Trim();
                if (!AllowedMiscPrivileges.TryGetValue(trimmedName, out var spec))
                {
                    error = McpToolResults.Error(
                        $"Privilege '{trimmedName}' is not in the miscellaneous privilege allowlist.",
                        $"Allowlisted miscellaneous privileges: {string.Join(", ", DefaultInspectOrder)}. No changes were made.");
                    return [];
                }
                if (!seen.Add(spec.Name))
                {
                    error = McpToolResults.Error($"Duplicate privilege '{spec.Name}' in payload.misc_privileges.");
                    return [];
                }

                var rawOp = GetObjectString(obj, "operation")?.Trim().ToLowerInvariant();
                var rawDepth = GetObjectString(obj, "depth")?.Trim();

                bool isGrant;
                PrivilegeDepth? parsedDepth = null;

                if (!string.IsNullOrEmpty(rawOp))
                {
                    if (rawOp is "grant" or "add")
                    {
                        isGrant = true;
                        if (!string.IsNullOrEmpty(rawDepth))
                        {
                            if (!TryParseDepth(rawDepth, out var d))
                            {
                                error = McpToolResults.Error(
                                    $"Invalid depth '{rawDepth}' for privilege '{spec.Name}'.",
                                    "Valid depths: User (Basic), BusinessUnit (Local), Parent:ChildBU (Deep), Organization (Global).");
                                return [];
                            }
                            parsedDepth = d;
                        }
                    }
                    else if (rawOp is "revoke" or "remove")
                    {
                        isGrant = false;
                    }
                    else
                    {
                        error = McpToolResults.Error(
                            $"Invalid operation '{rawOp}' for privilege '{spec.Name}'.",
                            "Valid operations: 'grant' (or 'add') and 'revoke' (or 'remove').");
                        return [];
                    }
                }
                else if (!string.IsNullOrEmpty(rawDepth))
                {
                    if (string.Equals(rawDepth, "none", StringComparison.OrdinalIgnoreCase))
                    {
                        isGrant = false;
                    }
                    else if (TryParseDepth(rawDepth, out var d))
                    {
                        isGrant = true;
                        parsedDepth = d;
                    }
                    else
                    {
                        error = McpToolResults.Error(
                            $"Invalid depth '{rawDepth}' for privilege '{spec.Name}'.",
                            "Valid depths: User, BusinessUnit, Parent:ChildBU, Organization, or None (to revoke).");
                        return [];
                    }
                }
                else
                {
                    error = McpToolResults.Error(
                        $"Entry for privilege '{spec.Name}' must specify 'operation' ('grant'|'revoke') or 'depth'.");
                    return [];
                }

                changes.Add(new RequestedMiscChange(spec, isGrant, parsedDepth));
            }

            return changes;
        }

        private static JsonArray? CoerceJsonArray(JsonNode node, string keyName, out CallToolResult? error)
        {
            error = null;
            if (node is JsonArray arr)
                return arr;
            if (node is JsonValue v && v.TryGetValue<string>(out var rawJson) && !string.IsNullOrWhiteSpace(rawJson))
            {
                try
                {
                    if (JsonNode.Parse(rawJson) is JsonArray parsed)
                        return parsed;
                }
                catch (JsonException ex)
                {
                    error = McpToolResults.Error($"payload.{keyName} contains invalid JSON: {ex.Message}");
                    return null;
                }
            }
            error = McpToolResults.Error($"payload.{keyName} must be a JSON array.");
            return null;
        }

        private static string? GetObjectString(JsonObject obj, string key)
        {
            foreach (var pair in obj)
            {
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase) &&
                    pair.Value is JsonValue v &&
                    v.TryGetValue<string>(out var s))
                    return s;
            }
            return null;
        }

        private static Dictionary<string, PrivilegeMetadataRow> QueryPrivilegeMetadata(
            IOrganizationService orgService,
            string[] privilegeNames,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = new QueryExpression("privilege")
            {
                ColumnSet = new ColumnSet("privilegeid", "name", "canbebasic", "canbelocal", "canbedeep", "canbeglobal"),
                TopCount = Math.Max(10, privilegeNames.Length * 2)
            };
            query.Criteria.AddCondition("name", ConditionOperator.In, privilegeNames.Cast<object>().ToArray());

            var result = orgService.RetrieveMultiple(query);
            var map = new Dictionary<string, PrivilegeMetadataRow>(StringComparer.OrdinalIgnoreCase);
            if (result?.Entities != null)
            {
                foreach (var e in result.Entities)
                {
                    var name = e.GetAttributeValue<string>("name");
                    var id = e.Id != Guid.Empty ? e.Id : e.GetAttributeValue<Guid>("privilegeid");
                    if (string.IsNullOrWhiteSpace(name) || id == Guid.Empty)
                        continue;
                    map[name] = new PrivilegeMetadataRow(
                        PrivilegeId: id,
                        Name: name,
                        CanBeBasic: e.GetAttributeValue<bool?>("canbebasic"),
                        CanBeLocal: e.GetAttributeValue<bool?>("canbelocal"),
                        CanBeDeep: e.GetAttributeValue<bool?>("canbedeep"),
                        CanBeGlobal: e.GetAttributeValue<bool?>("canbeglobal"));
                }
            }
            return map;
        }

        private static RolePrivilege[] RetrieveRolePrivileges(IOrganizationService orgService, Guid roleId)
        {
            var response = (RetrieveRolePrivilegesRoleResponse)orgService.Execute(
                new RetrieveRolePrivilegesRoleRequest { RoleId = roleId });
            return response?.RolePrivileges ?? [];
        }

        private static PrivilegeDepth GetDefaultGrantDepth(PrivilegeMetadataRow meta)
        {
            if (meta.CanBeGlobal == true) return PrivilegeDepth.Global;
            if (meta.CanBeDeep == true) return PrivilegeDepth.Deep;
            if (meta.CanBeLocal == true) return PrivilegeDepth.Local;
            if (meta.CanBeBasic == true) return PrivilegeDepth.Basic;
            return PrivilegeDepth.Global;
        }

        private static bool IsDepthAllowed(PrivilegeMetadataRow meta, PrivilegeDepth depth)
        {
            // If none of the capability flags were populated (e.g. minimal metadata), permit standard depths.
            if (meta.CanBeBasic == null && meta.CanBeLocal == null && meta.CanBeDeep == null && meta.CanBeGlobal == null)
                return true;

            return depth switch
            {
                PrivilegeDepth.Basic => meta.CanBeBasic == true,
                PrivilegeDepth.Local => meta.CanBeLocal == true,
                PrivilegeDepth.Deep => meta.CanBeDeep == true,
                PrivilegeDepth.Global => meta.CanBeGlobal == true,
                _ => false
            };
        }

        private static string[] GetAllowedDepthLabels(PrivilegeMetadataRow meta)
        {
            var list = new List<string>();
            if (meta.CanBeBasic == true) list.Add("User");
            if (meta.CanBeLocal == true) list.Add("BusinessUnit");
            if (meta.CanBeDeep == true) list.Add("Parent:ChildBU");
            if (meta.CanBeGlobal == true) list.Add("Organization");
            return list.ToArray();
        }

        private static bool TryParseDepth(string raw, out PrivilegeDepth depth)
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "user" or "basic":
                    depth = PrivilegeDepth.Basic;
                    return true;
                case "businessunit" or "bu" or "local":
                    depth = PrivilegeDepth.Local;
                    return true;
                case "parent:childbu" or "parentchildbu" or "deep":
                    depth = PrivilegeDepth.Deep;
                    return true;
                case "organization" or "org" or "global":
                    depth = PrivilegeDepth.Global;
                    return true;
                default:
                    depth = PrivilegeDepth.Basic;
                    return false;
            }
        }

        internal static string FormatDepthLabel(PrivilegeDepth depth) => depth switch
        {
            PrivilegeDepth.Basic => "User",
            PrivilegeDepth.Local => "BusinessUnit",
            PrivilegeDepth.Deep => "Parent:ChildBU",
            PrivilegeDepth.Global => "Organization",
            _ => depth.ToString()
        };

        internal static int DepthRank(PrivilegeDepth depth) => depth switch
        {
            PrivilegeDepth.Basic => 1,
            PrivilegeDepth.Local => 2,
            PrivilegeDepth.Deep => 3,
            PrivilegeDepth.Global => 4,
            _ => 0
        };
    }
}
