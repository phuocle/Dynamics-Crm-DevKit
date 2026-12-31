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
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    /// <summary>
    /// DEVKIT-QUEUE-001 (L550.2): Access Team Template (<c>teamtemplate</c>) CRUD operations
    /// (<c>list</c>, <c>detail</c>, <c>create</c>, <c>update</c>, <c>delete</c>) for
    /// <c>manage_schema(resource='team_template')</c>.
    /// Validates <c>AutoCreateAccessTeams</c>, <c>ObjectTypeCode</c>, <c>DefaultAccessRightsMask</c>,
    /// and blocks deletion while any <c>team</c> still references the template.
    /// </summary>
    internal static class TeamTemplateOperations
    {
        private const int ValidAccessTeamRightsMask =
            (int)(AccessRights.ReadAccess |
                  AccessRights.WriteAccess |
                  AccessRights.AppendAccess |
                  AccessRights.AppendToAccess |
                  AccessRights.DeleteAccess |
                  AccessRights.ShareAccess |
                  AccessRights.AssignAccess);

        private static readonly (string Name, AccessRights Flag)[] NamedAccessRights =
        [
            ("Read", AccessRights.ReadAccess),
            ("Write", AccessRights.WriteAccess),
            ("Append", AccessRights.AppendAccess),
            ("AppendTo", AccessRights.AppendToAccess),
            ("Delete", AccessRights.DeleteAccess),
            ("Share", AccessRights.ShareAccess),
            ("Assign", AccessRights.AssignAccess)
        ];

        internal static readonly string[] AllowedKeys =
        [
            "team_template_id",
            "name",
            "description",
            "access_rights",
            "default_access_rights_mask",
            "name_filter",
            "max_records"
        ];

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? entityName,
            string? name,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken,
            string? solutionName = null)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, entityName, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, name, payload),
                    "create" => HandleCreate(conn, entityName, name, payload, cancellationToken, solutionName),
                    "update" => HandleUpdate(conn, name, payload, cancellationToken),
                    "delete" => await HandleDeleteAsync(conn, name, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_schema(resource='team_template').",
                        "Valid actions: 'list' (default), 'detail', 'create', 'update', 'delete'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(
            IOrganizationService orgService,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var nameFilter = payload.GetNullableString("name_filter")?.Trim();

            int? objectTypeCodeFilter = null;
            string? resolvedLogicalName = null;
            if (!string.IsNullOrWhiteSpace(entityName))
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(orgService, entityName.Trim(), "manage_schema(resource='team_template')");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found.");
                var meta = EnsureEntityMetadata(orgService, resolved.Value);
                if (!meta.ObjectTypeCode.HasValue)
                    return McpToolResults.Error($"Could not determine ObjectTypeCode for table '{meta.LogicalName}'.");
                objectTypeCodeFilter = meta.ObjectTypeCode.Value;
                resolvedLogicalName = meta.LogicalName;
            }

            var query = new QueryExpression("teamtemplate")
            {
                ColumnSet = TemplateColumns(),
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("teamtemplatename", OrderType.Ascending);

            if (objectTypeCodeFilter.HasValue)
                query.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, objectTypeCodeFilter.Value);
            if (!string.IsNullOrEmpty(nameFilter))
                query.Criteria.AddCondition("teamtemplatename", ConditionOperator.Like, $"%{nameFilter}%");

            var all = new List<Entity>();
            var hasMore = false;
            while (all.Count < maxRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities == null || page.Entities.Count == 0) break;
                all.AddRange(page.Entities);
                hasMore = page.MoreRecords;
                if (!page.MoreRecords) break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            var items = all.Take(maxRecords).Select(FormatTemplate).ToArray();
            return McpToolResults.Success(
                $"Found {items.Length} team template(s){(resolvedLogicalName != null ? $" for '{resolvedLogicalName}'" : "")}.",
                new
                {
                    action = "list",
                    entity = resolvedLogicalName,
                    objectTypeCode = objectTypeCodeFilter,
                    totalCount = items.Length,
                    hasMore = hasMore || all.Count > maxRecords,
                    teamTemplates = items
                });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? name, McpPayload payload)
        {
            if (!TryResolveTemplate(orgService, name, payload, out var template, out var err))
                return err!;

            var referencingTeams = QueryReferencingTeams(orgService, template!.Id, 50);
            var templateName = template.GetAttributeValue<string>("teamtemplatename") ?? template.Id.ToString("D");

            return McpToolResults.Success(
                $"Read team template '{templateName}' ({template.Id:D}, referencingTeams={referencingTeams.Count}).",
                new
                {
                    action = "detail",
                    teamTemplate = FormatTemplate(template),
                    referencingTeamCount = referencingTeams.Count,
                    referencingTeams = referencingTeams.Select(FormatTeamRef).ToArray()
                });
        }

        private static CallToolResult HandleCreate(
            ConnectionBundle conn,
            string? entityName,
            string? name,
            McpPayload payload,
            CancellationToken cancellationToken,
            string? solutionName = null)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error("entity_name is required for team_template create.");

            var templateName = !string.IsNullOrWhiteSpace(payload.GetNullableString("name"))
                ? payload.GetNullableString("name")!.Trim()
                : name?.Trim();
            if (string.IsNullOrWhiteSpace(templateName))
                return McpToolResults.Error("Template name (name or payload.name) is required for team_template create.");

            var resolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, entityName.Trim(), "manage_schema(resource='team_template')");
            if (!resolved.IsSuccess)
                return McpToolResults.Error(resolved.Error ?? $"Table '{entityName}' not found.");
            var meta = EnsureEntityMetadata(conn.OrgService, resolved.Value);

            if (meta.OwnershipType == OwnershipTypes.OrganizationOwned)
            {
                return McpToolResults.Error(
                    $"Table '{meta.LogicalName}' is Organization-owned and does not support Access Team Templates.",
                    details: new { errorKind = "unsupported_ownership_type", entity = meta.LogicalName });
            }

            if (meta.AutoCreateAccessTeams != true)
            {
                return McpToolResults.Error(
                    $"Table '{meta.LogicalName}' does not have AutoCreateAccessTeams enabled.",
                    "Enable Access Teams on the table schema before creating a TeamTemplate.",
                    new { errorKind = "access_teams_not_enabled", entity = meta.LogicalName });
            }

            if (!meta.ObjectTypeCode.HasValue || meta.ObjectTypeCode.Value <= 0)
            {
                return McpToolResults.Error(
                    $"Could not determine ObjectTypeCode for table '{meta.LogicalName}'.",
                    details: new { errorKind = "missing_object_type_code", entity = meta.LogicalName });
            }

            if (!TryParseAccessRightsMask(payload, required: true, out var mask, out var maskErr))
                return maskErr!;

            var description = payload.GetNullableString("description");

            // Guard duplicate template name on the same table
            var dupQuery = new QueryExpression("teamtemplate") { ColumnSet = new ColumnSet("teamtemplateid"), TopCount = 1 };
            dupQuery.Criteria.AddCondition("teamtemplatename", ConditionOperator.Equal, templateName);
            dupQuery.Criteria.AddCondition("objecttypecode", ConditionOperator.Equal, meta.ObjectTypeCode.Value);
            if (conn.OrgService.RetrieveMultiple(dupQuery)?.Entities?.Count > 0)
                return McpToolResults.Error($"A team template named '{templateName}' already exists for table '{meta.LogicalName}'.");

            var rightsNames = DecodeAccessRights(mask!.Value);
            var trimmedSolutionName = solutionName?.Trim();
            var hasSolutionName = !string.IsNullOrWhiteSpace(trimmedSolutionName);
            var nonSolutionWarning = hasSolutionName
                ? $"Access Team Templates (teamtemplate) are environment-level records (not solution-aware components in Dataverse) and are not added to solution '{trimmedSolutionName}'. Migrate them across environments via Data Migration / Configuration Migration Tool (CMT) instead."
                : null;

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                object dryRunPayload = hasSolutionName
                    ? new
                    {
                        action = "create",
                        status = "not_executed",
                        dryRun = true,
                        name = templateName,
                        description,
                        entity = meta.LogicalName,
                        objectTypeCode = meta.ObjectTypeCode.Value,
                        defaultAccessRightsMask = mask.Value,
                        accessRights = rightsNames,
                        solutionName = trimmedSolutionName,
                        isAddToSolution = false,
                        addToSolutionWarning = nonSolutionWarning
                    }
                    : new
                    {
                        action = "create",
                        status = "not_executed",
                        dryRun = true,
                        name = templateName,
                        description,
                        entity = meta.LogicalName,
                        objectTypeCode = meta.ObjectTypeCode.Value,
                        defaultAccessRightsMask = mask.Value,
                        accessRights = rightsNames
                    };
                var dryRunSummary = hasSolutionName
                    ? $"Would CREATE team template '{templateName}' for table '{meta.LogicalName}' (ObjectTypeCode={meta.ObjectTypeCode.Value}, rights=[{string.Join(", ", rightsNames)}]) in '{conn.EnvFolderName}'. Note: {nonSolutionWarning}"
                    : $"Would CREATE team template '{templateName}' for table '{meta.LogicalName}' (ObjectTypeCode={meta.ObjectTypeCode.Value}, rights=[{string.Join(", ", rightsNames)}]) in '{conn.EnvFolderName}'.";
                return McpToolResults.DryRun(dryRunSummary, dryRunPayload);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var entity = new Entity("teamtemplate")
            {
                ["teamtemplatename"] = templateName,
                ["objecttypecode"] = meta.ObjectTypeCode.Value,
                ["defaultaccessrightsmask"] = mask.Value
            };
            if (description != null)
                entity["description"] = description;

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            object createdPayload = hasSolutionName
                ? new
                {
                    action = "create",
                    status = "created",
                    teamTemplateId = createdId.ToString("D"),
                    name = templateName,
                    description,
                    entity = meta.LogicalName,
                    objectTypeCode = meta.ObjectTypeCode.Value,
                    defaultAccessRightsMask = mask.Value,
                    accessRights = rightsNames,
                    solutionName = trimmedSolutionName,
                    isAddToSolution = false,
                    addToSolutionWarning = nonSolutionWarning
                }
                : new
                {
                    action = "create",
                    status = "created",
                    teamTemplateId = createdId.ToString("D"),
                    name = templateName,
                    description,
                    entity = meta.LogicalName,
                    objectTypeCode = meta.ObjectTypeCode.Value,
                    defaultAccessRightsMask = mask.Value,
                    accessRights = rightsNames
                };
            return McpToolResults.Success(
                $"Created team template '{templateName}' ({createdId:D}) for table '{meta.LogicalName}' (rights=[{string.Join(", ", rightsNames)}]).",
                createdPayload,
                hint: nonSolutionWarning);
        }

        private static CallToolResult HandleUpdate(
            ConnectionBundle conn,
            string? name,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolveTemplate(conn.OrgService, name, payload, out var template, out var err))
                return err!;

            var updateEntity = new Entity("teamtemplate", template!.Id);
            var updatedFields = new List<string>();

            if (payload.HasKey("name"))
            {
                var newName = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(newName))
                    return McpToolResults.Error("payload.name cannot be empty.");
                updateEntity["teamtemplatename"] = newName;
                updatedFields.Add("teamtemplatename");
            }

            if (payload.HasKey("description"))
            {
                updateEntity["description"] = payload.GetNullableString("description") ?? "";
                updatedFields.Add("description");
            }

            int? newMask = null;
            if (payload.HasKey("access_rights") || payload.HasKey("default_access_rights_mask"))
            {
                if (!TryParseAccessRightsMask(payload, required: true, out newMask, out var maskErr))
                    return maskErr!;
                updateEntity["defaultaccessrightsmask"] = newMask!.Value;
                updatedFields.Add("defaultaccessrightsmask");
            }

            if (updatedFields.Count == 0)
                return McpToolResults.Error(
                    "No updatable fields were supplied for team_template update.",
                    "Provide at least one of: name, description, access_rights, default_access_rights_mask.");

            var currentName = template.GetAttributeValue<string>("teamtemplatename") ?? template.Id.ToString("D");
            var effectiveMask = newMask ?? template.GetAttributeValue<int?>("defaultaccessrightsmask") ?? 0;
            var effectiveRights = DecodeAccessRights(effectiveMask);

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE team template '{currentName}' ({template.Id:D}) fields [{string.Join(", ", updatedFields)}] in '{conn.EnvFolderName}'.",
                    new
                    {
                        action = "update",
                        status = "not_executed",
                        dryRun = true,
                        teamTemplateId = template.Id.ToString("D"),
                        name = currentName,
                        updatedFields,
                        defaultAccessRightsMask = effectiveMask,
                        accessRights = effectiveRights
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateEntity);

            return McpToolResults.Success(
                $"Updated team template '{currentName}' ({template.Id:D}) fields [{string.Join(", ", updatedFields)}].",
                new
                {
                    action = "update",
                    status = "updated",
                    teamTemplateId = template.Id.ToString("D"),
                    name = updateEntity.Contains("teamtemplatename") ? updateEntity.GetAttributeValue<string>("teamtemplatename") : currentName,
                    updatedFields,
                    defaultAccessRightsMask = effectiveMask,
                    accessRights = effectiveRights
                });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? name,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveTemplate(conn.OrgService, name, payload, out var template, out var err))
                return err!;

            var templateName = template!.GetAttributeValue<string>("teamtemplatename") ?? template.Id.ToString("D");
            var otc = template.GetAttributeValue<int?>("objecttypecode");

            // Guard: list team records referencing this teamtemplateid; block delete with 0 writes when in use.
            var referencingTeams = QueryReferencingTeams(conn.OrgService, template.Id, 50);
            if (referencingTeams.Count > 0)
            {
                return McpToolResults.Error(
                    $"Cannot delete team template '{templateName}' ({template.Id:D}) because {referencingTeams.Count} access team(s) still reference it.",
                    "Remove all users from the referencing record access teams (or delete those teams) before deleting this template.",
                    new
                    {
                        errorKind = "team_template_in_use",
                        teamTemplateId = template.Id.ToString("D"),
                        name = templateName,
                        objectTypeCode = otc,
                        referencingTeamCount = referencingTeams.Count,
                        referencingTeams = referencingTeams.Take(10).Select(FormatTeamRef).ToArray()
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE team template '{templateName}' ({template.Id:D}) in '{conn.EnvFolderName}'.",
                    new
                    {
                        action = "delete",
                        status = "not_executed",
                        dryRun = true,
                        teamTemplateId = template.Id.ToString("D"),
                        name = templateName,
                        objectTypeCode = otc,
                        referencingTeamCount = 0
                    });
            }

            var confirmMessage =
                $"Delete Access Team Template \"{templateName}\" ({template.Id:D}) in {conn.EnvFolderName}?\n" +
                "This action cannot be undone.";
            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                confirmMessage,
                "confirmDeleteTeamTemplate",
                "Yes, delete team template",
                cancellationToken,
                conn.Context.ElicitationPolicy).ConfigureAwait(false);
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Deleting team template '{templateName}' ({template.Id:D})",
                    new
                    {
                        action = "delete",
                        teamTemplateId = template.Id.ToString("D"),
                        name = templateName
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, "teamtemplate", template.Id);

            return McpToolResults.Success(
                $"Deleted team template '{templateName}' ({template.Id:D}).",
                new
                {
                    action = "delete",
                    status = "deleted",
                    teamTemplateId = template.Id.ToString("D"),
                    name = templateName,
                    objectTypeCode = otc
                });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // Helpers
        // ─────────────────────────────────────────────────────────────────────────

        private static ColumnSet TemplateColumns() => new(
            "teamtemplateid",
            "teamtemplatename",
            "description",
            "objecttypecode",
            "defaultaccessrightsmask",
            "issystem");

        private static object FormatTemplate(Entity template)
        {
            var mask = template.GetAttributeValue<int?>("defaultaccessrightsmask") ?? 0;
            return new
            {
                teamTemplateId = template.Id.ToString("D"),
                name = template.GetAttributeValue<string>("teamtemplatename"),
                description = template.GetAttributeValue<string>("description"),
                objectTypeCode = template.GetAttributeValue<int?>("objecttypecode"),
                defaultAccessRightsMask = mask,
                accessRights = DecodeAccessRights(mask),
                isSystem = template.GetAttributeValue<bool?>("issystem") ?? false
            };
        }

        private static object FormatTeamRef(Entity team)
        {
            var regarding = team.GetAttributeValue<EntityReference>("regardingobjectid");
            return new
            {
                teamId = team.Id.ToString("D"),
                name = team.GetAttributeValue<string>("name"),
                regardingObjectLogicalName = regarding?.LogicalName,
                regardingObjectId = regarding?.Id.ToString("D")
            };
        }

        internal static string[] DecodeAccessRights(int mask)
        {
            var rights = new List<string>();
            foreach (var (name, flag) in NamedAccessRights)
            {
                if ((mask & (int)flag) != 0)
                    rights.Add(name);
            }
            return rights.ToArray();
        }

        private static bool TryParseAccessRightsMask(McpPayload payload, bool required, out int? mask, out CallToolResult? error)
        {
            mask = null;
            error = null;

            var hasMask = payload.HasKey("default_access_rights_mask");
            var hasNames = payload.HasKey("access_rights");
            if (!hasMask && !hasNames)
            {
                if (required)
                {
                    error = McpToolResults.Error(
                        "Provide payload.access_rights (e.g. ['Read', 'Write']) or payload.default_access_rights_mask.",
                        "Supported access rights: Read, Write, Append, AppendTo, Delete, Share, Assign.");
                    return false;
                }
                return true;
            }

            int? parsedFromInt = null;
            if (hasMask)
            {
                parsedFromInt = payload.GetInt("default_access_rights_mask", 0);
                if (parsedFromInt.Value <= 0 || (parsedFromInt.Value & ~ValidAccessTeamRightsMask) != 0)
                {
                    error = McpToolResults.Error(
                        $"Invalid default_access_rights_mask '{parsedFromInt.Value}'.",
                        "Mask must be a non-zero combination of record access rights: Read (1), Write (2), Append (4), AppendTo (16), Delete (65536), Share (262144), Assign (524288).",
                        new { errorKind = "invalid_access_rights_mask", mask = parsedFromInt.Value, validMask = ValidAccessTeamRightsMask });
                    return false;
                }
            }

            int? parsedFromNames = null;
            if (hasNames)
            {
                var rawList = payload.GetStringArray("access_rights");
                if (rawList == null || rawList.Length == 0)
                {
                    error = McpToolResults.Error("payload.access_rights must contain at least one access right.");
                    return false;
                }

                var tokens = rawList
                    .SelectMany(s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .ToArray();
                if (tokens.Length == 0)
                {
                    error = McpToolResults.Error("payload.access_rights must contain at least one access right.");
                    return false;
                }

                var combined = 0;
                foreach (var token in tokens)
                {
                    var normalized = token.Trim().Replace("Access", "", StringComparison.OrdinalIgnoreCase);
                    var match = NamedAccessRights.FirstOrDefault(r => string.Equals(r.Name, normalized, StringComparison.OrdinalIgnoreCase));
                    if (string.IsNullOrEmpty(match.Name))
                    {
                        error = McpToolResults.Error(
                            $"Unsupported access right '{token}' for Access Team Template.",
                            "Supported access rights: Read, Write, Append, AppendTo, Delete, Share, Assign.",
                            new { errorKind = "invalid_access_rights_mask", invalidRight = token });
                        return false;
                    }
                    combined |= (int)match.Flag;
                }
                parsedFromNames = combined;
            }

            if (parsedFromInt.HasValue && parsedFromNames.HasValue && parsedFromInt.Value != parsedFromNames.Value)
            {
                error = McpToolResults.Error(
                    $"payload.default_access_rights_mask ({parsedFromInt.Value}) and payload.access_rights ({parsedFromNames.Value}) do not match.");
                return false;
            }

            mask = parsedFromInt ?? parsedFromNames;
            return true;
        }

        private static bool TryResolveTemplate(IOrganizationService orgService, string? name, McpPayload payload, out Entity? template, out CallToolResult? error)
        {
            template = null;
            error = null;

            var rawId = payload.GetNullableString("team_template_id")?.Trim();
            var rawName = name?.Trim();
            var selector = !string.IsNullOrEmpty(rawId) ? rawId : rawName;

            if (string.IsNullOrWhiteSpace(selector))
            {
                error = McpToolResults.Error("A team template selector (name GUID/template name or payload.team_template_id) is required.");
                return false;
            }

            if (Guid.TryParse(selector, out var id) && id != Guid.Empty)
            {
                template = TryRetrieve(orgService, "teamtemplate", id, TemplateColumns());
                if (template == null)
                {
                    error = McpToolResults.Error($"TeamTemplate '{id:D}' was not found.");
                    return false;
                }
                return true;
            }

            var query = new QueryExpression("teamtemplate")
            {
                ColumnSet = TemplateColumns(),
                TopCount = 2
            };
            query.Criteria.AddCondition("teamtemplatename", ConditionOperator.Equal, selector);
            var matches = orgService.RetrieveMultiple(query)?.Entities;
            if (matches == null || matches.Count == 0)
            {
                error = McpToolResults.Error($"TeamTemplate '{selector}' was not found.");
                return false;
            }
            if (matches.Count > 1)
            {
                error = McpToolResults.Error(
                    $"Multiple team templates match name '{selector}'.",
                    "Specify the TeamTemplate GUID in name or payload.team_template_id.");
                return false;
            }

            template = matches[0];
            return true;
        }

        private static List<Entity> QueryReferencingTeams(IOrganizationService orgService, Guid templateId, int topCount)
        {
            var query = new QueryExpression("team")
            {
                ColumnSet = new ColumnSet("teamid", "name", "regardingobjectid"),
                TopCount = topCount
            };
            query.Criteria.AddCondition("teamtemplateid", ConditionOperator.Equal, templateId);
            var result = orgService.RetrieveMultiple(query);
            return result?.Entities?.ToList() ?? [];
        }

        private static EntityMetadata EnsureEntityMetadata(IOrganizationService orgService, EntityMetadata meta)
        {
            if (meta.AutoCreateAccessTeams.HasValue && meta.ObjectTypeCode.HasValue)
                return meta;

            try
            {
                var resp = orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = meta.LogicalName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                });
                if (resp is RetrieveEntityResponse rer && rer.EntityMetadata != null)
                    return rer.EntityMetadata;
                if (resp?.Results != null && resp.Results.Contains("EntityMetadata") && resp.Results["EntityMetadata"] is EntityMetadata em)
                    return em;
            }
            catch
            {
                // Fall back to catalog metadata.
            }
            return meta;
        }

        private static Entity? TryRetrieve(IOrganizationService orgService, string entityName, Guid id, ColumnSet columns)
        {
            try
            {
                return orgService.Retrieve(entityName, id, columns);
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                return null;
            }
        }
    }
}
