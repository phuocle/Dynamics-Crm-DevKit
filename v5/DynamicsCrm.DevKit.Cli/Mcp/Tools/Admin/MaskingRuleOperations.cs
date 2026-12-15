#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    /// <summary>
    /// Handler for manage_admin(resource="masking_rule"):
    /// - list | detail | create | update | delete | test (maskingrule)
    /// - bind (alias assign_column) | unbind (alias unassign_column) | list_bindings (attributemaskingrule)
    /// - undo (restore deleted/updated masking rules or unbound attribute masking rules from Envelope v2 backup)
    /// </summary>
    internal static class MaskingRuleOperations
    {
        private const string RuleEntity = "maskingrule";
        private const string BindingEntity = "attributemaskingrule";
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

        private static readonly string[] RuleColumns =
        [
            "maskingruleid", "name", "displayname", "description",
            "regularexpression", "maskedcharacter", "ismanaged"
        ];

        private static readonly string[] BindingColumns =
        [
            "attributemaskingruleid", "uniquename", "entityname",
            "attributelogicalname", "maskingruleid", "ismanaged"
        ];

        private static readonly Regex UniqueNameRegex = new("^[a-z][a-z0-9_]{1,99}$", RegexOptions.Compiled);

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var normalized = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
            try
            {
                return normalized switch
                {
                    "list" => HandleList(conn, payload, cancellationToken),
                    "detail" => HandleDetail(conn, target, payload, cancellationToken),
                    "create" => HandleCreate(conn, target, solutionName, payload, cancellationToken),
                    "update" => await HandleUpdateAsync(conn, target, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "delete" => await HandleDeleteAsync(conn, target, payload, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "test" => HandleTest(conn, target, payload, cancellationToken),
                    "bind" or "assign_column" => HandleBind(conn, target, entityName, solutionName, payload, cancellationToken),
                    "unbind" or "unassign_column" => await HandleUnbindAsync(conn, target, entityName, payload, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "list_bindings" => HandleListBindings(conn, target, entityName, payload, cancellationToken),
                    "undo" => await HandleUndoAsync(conn, solutionName, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for resource 'masking_rule'.",
                        "Valid actions: 'list', 'detail', 'create', 'update', 'delete', 'test', 'bind' (alias 'assign_column'), 'unbind' (alias 'unassign_column'), 'list_bindings', 'undo'.")
                };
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

        // ────────────────────────────────────────────────────────────────────────
        // list / detail / test
        // ────────────────────────────────────────────────────────────────────────

        private static CallToolResult HandleList(ConnectionBundle conn, McpPayload payload, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var filter = payload.GetString("filter");
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);

            var query = new QueryExpression(RuleEntity)
            {
                ColumnSet = new ColumnSet(RuleColumns),
                TopCount = maxRecords
            };
            query.AddOrder("name", OrderType.Ascending);

            var rows = conn.OrgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            if (!string.IsNullOrWhiteSpace(filter))
            {
                var needle = filter.Trim();
                rows = rows.Where(r =>
                    (r.GetAttributeValue<string>("name") ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                    (r.GetAttributeValue<string>("displayname") ?? "").Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var items = rows.Select(FormatRule).ToArray();
            return McpToolResults.Success(
                $"Found {items.Length} secured masking rule(s).",
                new
                {
                    resource = "masking_rule",
                    action = "list",
                    env = conn.EnvFolderName,
                    totalCount = items.Length,
                    rules = items
                });
        }

        private static CallToolResult HandleDetail(ConnectionBundle conn, string? target, McpPayload payload, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selector = FirstNonEmpty(target, payload.GetString("unique_name"), payload.GetString("rule"));
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target (masking rule GUID or uniquename) is required for masking_rule detail.");

            var rule = ResolveRule(conn.OrgService, selector);
            if (rule == null)
                return McpToolResults.Error($"Secured masking rule '{selector}' was not found.");

            var bindings = RetrieveBindings(conn.OrgService, ruleId: rule.Id, entityLogicalName: null, maxRecords: 500);
            var formattedBindings = bindings.Select(FormatBinding).ToArray();
            var uniqueName = rule.GetAttributeValue<string>("name") ?? rule.Id.ToString("D");

            return McpToolResults.Success(
                $"Read secured masking rule '{uniqueName}' with {formattedBindings.Length} bound column(s).",
                new
                {
                    resource = "masking_rule",
                    action = "detail",
                    env = conn.EnvFolderName,
                    rule = FormatRule(rule),
                    bindings = formattedBindings,
                    bindingCount = formattedBindings.Length
                });
        }

        private static CallToolResult HandleTest(ConnectionBundle conn, string? target, McpPayload payload, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var regexPattern = payload.GetNullableString("regular_expression");
            var maskedChar = payload.GetNullableString("masked_character");
            string? resolvedRuleName = null;

            if (string.IsNullOrWhiteSpace(regexPattern))
            {
                var selector = FirstNonEmpty(target, payload.GetString("unique_name"), payload.GetString("rule"));
                if (string.IsNullOrWhiteSpace(selector))
                    return McpToolResults.Error(
                        "Provide payload.regular_expression or target (existing rule GUID/uniquename) for masking_rule test.");

                var rule = ResolveRule(conn.OrgService, selector);
                if (rule == null)
                    return McpToolResults.Error($"Secured masking rule '{selector}' was not found.");

                regexPattern = rule.GetAttributeValue<string>("regularexpression");
                maskedChar ??= rule.GetAttributeValue<string>("maskedcharacter");
                resolvedRuleName = rule.GetAttributeValue<string>("name");
            }

            var regexError = ValidateRegex(regexPattern);
            if (regexError != null)
                return McpToolResults.Error(regexError);

            var effectiveMaskChar = string.IsNullOrEmpty(maskedChar) ? "*" : maskedChar;
            if (effectiveMaskChar.Length != 1)
                return McpToolResults.Error("payload.masked_character must be a single character (default '*').");

            var samples = new List<string>();
            var singleSample = payload.GetNullableString("sample_input");
            if (singleSample != null)
                samples.Add(singleSample);
            var multiSamples = payload.GetStringArray("sample_inputs");
            if (multiSamples != null)
                samples.AddRange(multiSamples);

            if (samples.Count == 0)
                return McpToolResults.Error("Provide payload.sample_input or payload.sample_inputs (array of strings) to test masking.");

            var regex = new Regex(regexPattern!, RegexOptions.None, RegexTimeout);
            var maskChar = effectiveMaskChar[0];
            var results = new List<object>();
            foreach (var sample in samples)
            {
                var masked = regex.Replace(sample, m => new string(maskChar, m.Length));
                results.Add(new { input = sample, masked });
            }

            return McpToolResults.Success(
                $"Tested masking regex against {results.Count} sample(s).",
                new
                {
                    resource = "masking_rule",
                    action = "test",
                    rule = resolvedRuleName,
                    regularExpression = regexPattern,
                    maskedCharacter = effectiveMaskChar,
                    results = results.ToArray()
                });
        }

        // ────────────────────────────────────────────────────────────────────────
        // create / update / delete (maskingrule)
        // ────────────────────────────────────────────────────────────────────────

        private static CallToolResult HandleCreate(
            ConnectionBundle conn,
            string? target,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uniqueName = FirstNonEmpty(payload.GetString("unique_name"), target)?.Trim().ToLowerInvariant();
            var displayName = payload.GetString("display_name")?.Trim();
            var description = payload.GetNullableString("description");
            var regexPattern = payload.GetNullableString("regular_expression");
            var maskedChar = payload.GetNullableString("masked_character") ?? "*";
            var publish = payload.GetBool("publish", true);

            if (string.IsNullOrWhiteSpace(uniqueName))
                return McpToolResults.Error("payload.unique_name (or target) is required for masking_rule create (prefixed snake_case, e.g. 'dev_mask_first4').");
            if (!UniqueNameRegex.IsMatch(uniqueName) || !uniqueName.Contains('_'))
                return McpToolResults.Error($"Invalid unique_name '{uniqueName}'. Use prefixed snake_case (lowercase letters, digits, underscores, e.g. 'dev_mask_first4').");
            if (string.IsNullOrWhiteSpace(displayName))
                return McpToolResults.Error("payload.display_name is required for masking_rule create.");
            if (displayName.Length > 100)
                return McpToolResults.Error("payload.display_name must be at most 100 characters.");
            var effectiveDescription = string.IsNullOrWhiteSpace(description) ? displayName : description.Trim();
            if (effectiveDescription.Length > 500)
                return McpToolResults.Error("payload.description must be at most 500 characters.");

            var regexError = ValidateRegex(regexPattern);
            if (regexError != null)
                return McpToolResults.Error(regexError);
            if (regexPattern!.Length > 500)
                return McpToolResults.Error("payload.regular_expression must be at most 500 characters.");

            if (maskedChar.Length != 1)
                return McpToolResults.Error("payload.masked_character must be a single character (default '*').");

            string? resolvedSolution = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(conn.OrgService, solutionName.Trim(), requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return McpToolResults.Error(sol.Error.Split("\r\n")[0]);
                resolvedSolution = sol.UniqueName;
            }

            var existing = ResolveRule(conn.OrgService, uniqueName);
            if (existing != null)
                return McpToolResults.Error($"Secured masking rule '{uniqueName}' ({existing.Id:D}) already exists. Use action='update' to modify it.");

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE secured masking rule '{uniqueName}' ('{displayName}', regex='{regexPattern}', maskedCharacter='{maskedChar}').",
                    new
                    {
                        resource = "masking_rule",
                        action = "create",
                        status = "not_executed",
                        uniqueName,
                        displayName,
                        description = effectiveDescription,
                        regularExpression = regexPattern,
                        maskedCharacter = maskedChar,
                        solutionName = resolvedSolution
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var entity = new Entity(RuleEntity)
            {
                ["name"] = uniqueName,
                ["displayname"] = displayName,
                ["description"] = effectiveDescription,
                ["regularexpression"] = regexPattern,
                ["maskedcharacter"] = maskedChar
            };

            var ruleId = CreateEntity(conn, entity, resolvedSolution);
            var solutionNote = TryAddToSolution(conn, RuleEntity, ruleId, resolvedSolution);

            return McpToolResults.Success(
                $"Created secured masking rule '{uniqueName}' ({ruleId:D})." + (solutionNote != null ? $" {solutionNote}" : ""),
                new
                {
                    resource = "masking_rule",
                    action = "create",
                    status = "created",
                    id = ruleId,
                    uniqueName,
                    displayName,
                    description = effectiveDescription,
                    regularExpression = regexPattern,
                    maskedCharacter = maskedChar,
                    solutionName = resolvedSolution,
                    publishRequested = publish
                });
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle conn,
            string? target,
            string? solutionName,
            McpPayload payload,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selector = FirstNonEmpty(target, payload.GetString("unique_name"), payload.GetString("rule"));
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target (masking rule GUID or uniquename) is required for masking_rule update.");

            var existing = ResolveRule(conn.OrgService, selector);
            if (existing == null)
                return McpToolResults.Error($"Secured masking rule '{selector}' was not found.");
            if (existing.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed secured masking rule '{existing.GetAttributeValue<string>("name")}' cannot be updated.");

            var newDisplayName = payload.GetNullableString("display_name")?.Trim();
            var newDescription = payload.HasKey("description") ? payload.GetNullableString("description") : null;
            var newRegex = payload.GetNullableString("regular_expression");
            var newMaskedChar = payload.GetNullableString("masked_character");
            var publish = payload.GetBool("publish", true);

            if (!string.IsNullOrWhiteSpace(newDisplayName) &&
                !string.Equals(newDisplayName, existing.GetAttributeValue<string>("displayname"), StringComparison.Ordinal))
            {
                return McpToolResults.Error(
                    "maskingrule.displayname is create-only in Dataverse (IsValidForUpdate=false) and cannot be updated after creation.",
                    "Omit payload.display_name on update (only description, regular_expression, and masked_character are updatable), or delete and recreate the rule.");
            }
            if (newDescription != null && newDescription.Length > 500)
                return McpToolResults.Error("payload.description must be at most 500 characters.");
            if (newRegex != null)
            {
                var regexError = ValidateRegex(newRegex);
                if (regexError != null)
                    return McpToolResults.Error(regexError);
                if (newRegex.Length > 500)
                    return McpToolResults.Error("payload.regular_expression must be at most 500 characters.");
            }
            if (newMaskedChar != null && newMaskedChar.Length != 1)
                return McpToolResults.Error("payload.masked_character must be a single character.");

            var update = new Entity(RuleEntity, existing.Id);
            if (payload.HasKey("description") && (newDescription ?? "") != (existing.GetAttributeValue<string>("description") ?? ""))
                update["description"] = newDescription ?? "";
            if (newRegex != null && newRegex != existing.GetAttributeValue<string>("regularexpression"))
                update["regularexpression"] = newRegex;
            if (newMaskedChar != null && newMaskedChar != existing.GetAttributeValue<string>("maskedcharacter"))
                update["maskedcharacter"] = newMaskedChar;

            var uniqueName = existing.GetAttributeValue<string>("name") ?? existing.Id.ToString("D");
            if (update.Attributes.Count == 0)
            {
                return McpToolResults.Success(
                    $"Secured masking rule '{uniqueName}' already matches the requested values (no changes).",
                    new { resource = "masking_rule", action = "update", status = "no_changes", id = existing.Id, uniqueName });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE secured masking rule '{uniqueName}' ({existing.Id:D}) — fields: {string.Join(", ", update.Attributes.Keys)}.",
                    new
                    {
                        resource = "masking_rule",
                        action = "update",
                        status = "not_executed",
                        id = existing.Id,
                        uniqueName,
                        updatedFields = update.Attributes.Keys.ToArray()
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                conn.EnvFolderName,
                McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost),
                tool: "manage_admin",
                resource: "masking_rule",
                action: "update",
                objectId: existing.Id,
                objectName: uniqueName,
                undoSupported: true,
                suffixWithExt: "update.maskingrule.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    kind = "rule",
                    rule = FormatRule(existing)
                });

            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(conn.OrgService, solutionName.Trim(), requireUnmanaged: true);
                if (sol.IsSuccess)
                    TryAddToSolution(conn, RuleEntity, existing.Id, sol.UniqueName);
            }

            var publishedEntities = new List<string>();
            if (publish)
            {
                var bindings = RetrieveBindings(conn.OrgService, ruleId: existing.Id, entityLogicalName: null, maxRecords: 100);
                foreach (var ent in bindings.Select(b => b.GetAttributeValue<string>("entityname"))
                    .Where(e => !string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (PublishHelper.PublishEntity(conn.Context, conn.OrgService, ent!))
                        publishedEntities.Add(ent!);
                }
            }

            return McpToolResults.Success(
                $"Updated secured masking rule '{uniqueName}' ({existing.Id:D}). Backup: {backupPath}",
                new
                {
                    resource = "masking_rule",
                    action = "update",
                    status = "updated",
                    id = existing.Id,
                    uniqueName,
                    updatedFields = update.Attributes.Keys.ToArray(),
                    publishedEntities = publishedEntities.ToArray(),
                    backupPath
                });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selector = FirstNonEmpty(target, payload.GetString("unique_name"), payload.GetString("rule"));
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target (masking rule GUID or uniquename) is required for masking_rule delete.");

            var existing = ResolveRule(conn.OrgService, selector);
            if (existing == null)
                return McpToolResults.Error($"Secured masking rule '{selector}' was not found.");

            var uniqueName = existing.GetAttributeValue<string>("name") ?? existing.Id.ToString("D");
            var displayName = existing.GetAttributeValue<string>("displayname") ?? uniqueName;
            if (existing.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed secured masking rule '{uniqueName}' cannot be deleted.");

            var bindings = RetrieveBindings(conn.OrgService, ruleId: existing.Id, entityLogicalName: null, maxRecords: 50);
            if (bindings.Count > 0)
            {
                var boundCols = string.Join(", ", bindings.Take(5).Select(b =>
                    $"{b.GetAttributeValue<string>("entityname")}.{b.GetAttributeValue<string>("attributelogicalname")}"));
                return McpToolResults.Error(
                    $"Secured masking rule '{uniqueName}' is still bound to {bindings.Count} column(s) ({boundCols}) and cannot be deleted.",
                    "Unbind all columns first using manage_admin(resource='masking_rule', action='unbind').");
            }

            var componentType = McpDeletePipeline.TryResolveDynamicComponentType(conn.OrgService, RuleEntity);
            if (componentType.HasValue)
            {
                var depCheck = McpDeletePipeline.CheckDependenciesForDelete(conn.OrgService, componentType.Value, existing.Id);
                if (depCheck.HasBlockers)
                    return McpDeletePipeline.BuildDependencyBlockedError($"Secured masking rule '{uniqueName}' ({existing.Id:D})", depCheck);
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE secured masking rule '{uniqueName}' ('{displayName}', {existing.Id:D}). Bound columns: 0.",
                    new
                    {
                        resource = "masking_rule",
                        action = "delete",
                        status = "not_executed",
                        id = existing.Id,
                        uniqueName,
                        displayName
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Delete secured masking rule \"{displayName}\" ({uniqueName}) in {envName}?\n" +
                "Backup saved automatically. Cannot be undone.",
                "confirmDeleteMaskingRule",
                "Yes, delete masking rule",
                $"Deleting secured masking rule '{uniqueName}'",
                cancelledResult: new { resource = "masking_rule", action = "delete", status = "not_confirmed", id = existing.Id, uniqueName },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                conn.EnvFolderName,
                McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost),
                tool: "manage_admin",
                resource: "masking_rule",
                action: "delete",
                objectId: existing.Id,
                objectName: uniqueName,
                undoSupported: true,
                suffixWithExt: "delete.maskingrule.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    kind = "rule",
                    rule = FormatRule(existing)
                });

            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, RuleEntity, existing.Id);

            return McpToolResults.Success(
                $"Deleted secured masking rule '{uniqueName}' ({existing.Id:D}). Backup: {backupPath}",
                new
                {
                    resource = "masking_rule",
                    action = "delete",
                    status = "deleted",
                    id = existing.Id,
                    uniqueName,
                    displayName,
                    backupPath
                });
        }

        // ────────────────────────────────────────────────────────────────────────
        // bind / unbind / list_bindings (attributemaskingrule)
        // ────────────────────────────────────────────────────────────────────────

        private static CallToolResult HandleBind(
            ConnectionBundle conn,
            string? target,
            string? entityName,
            string? solutionName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ruleSelector = FirstNonEmpty(target, payload.GetString("rule"));
            var rawEntity = FirstNonEmpty(entityName, payload.GetString("entity_name"));
            var rawAttr = payload.GetString("attribute_name")?.Trim();
            var publish = payload.GetBool("publish", true);

            if (string.IsNullOrWhiteSpace(ruleSelector))
                return McpToolResults.Error("target (or payload.rule — masking rule GUID or uniquename) is required for masking_rule bind.");
            if (string.IsNullOrWhiteSpace(rawEntity))
                return McpToolResults.Error("entity_name (or payload.entity_name) is required for masking_rule bind.");
            if (string.IsNullOrWhiteSpace(rawAttr))
                return McpToolResults.Error("payload.attribute_name is required for masking_rule bind.");

            var rule = ResolveRule(conn.OrgService, ruleSelector);
            if (rule == null)
                return McpToolResults.Error($"Secured masking rule '{ruleSelector}' was not found.");

            var entityResolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, rawEntity.Trim(), "manage_admin(masking_rule)");
            if (!entityResolved.IsSuccess)
                return McpToolResults.Error(entityResolved.Error ?? $"Table '{rawEntity}' not found.");
            var entityLogical = entityResolved.Value.LogicalName;
            var attrLogical = rawAttr.ToLowerInvariant();

            Microsoft.Xrm.Sdk.Metadata.AttributeMetadata attrMeta;
            try
            {
                attrMeta = ((RetrieveAttributeResponse)conn.OrgService.Execute(new RetrieveAttributeRequest
                {
                    EntityLogicalName = entityLogical,
                    LogicalName = attrLogical,
                    RetrieveAsIfPublished = true
                })).AttributeMetadata;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Column '{entityLogical}.{attrLogical}' was not found: {ex.Message}");
            }

            if (attrMeta.IsSecured != true)
            {
                return McpToolResults.Error(
                    $"Column '{entityLogical}.{attrLogical}' does not have column-level security enabled (IsSecured=false).",
                    $"Enable column security first with manage_schema(resource='column', action='update', entity_name='{entityLogical}', name='{attrLogical}', payload={{\"is_secured\":true}}).");
            }

            var existingBinding = RetrieveBindings(conn.OrgService, ruleId: null, entityLogicalName: entityLogical, maxRecords: 500)
                .FirstOrDefault(b => string.Equals(b.GetAttributeValue<string>("attributelogicalname"), attrLogical, StringComparison.OrdinalIgnoreCase));
            if (existingBinding != null)
            {
                var existingRuleRef = existingBinding.GetAttributeValue<EntityReference>("maskingruleid");
                return McpToolResults.Error(
                    $"Column '{entityLogical}.{attrLogical}' is already bound to masking rule '{existingRuleRef?.Name ?? existingRuleRef?.Id.ToString("D")}' (binding id: {existingBinding.Id:D}).",
                    "Unbind the existing rule first with manage_admin(resource='masking_rule', action='unbind').");
            }

            string? resolvedSolution = null;
            string? publisherPrefix = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(conn.OrgService, solutionName.Trim(), requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return McpToolResults.Error(sol.Error.Split("\r\n")[0]);
                resolvedSolution = sol.UniqueName;
                publisherPrefix = sol.Prefix;
            }

            var ruleUniqueName = rule.GetAttributeValue<string>("name") ?? "";
            var bindingUniqueName = payload.GetString("unique_name")?.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(bindingUniqueName))
            {
                var prefix = !string.IsNullOrWhiteSpace(publisherPrefix)
                    ? publisherPrefix
                    : (ruleUniqueName.Contains('_') ? ruleUniqueName.Split('_')[0] : "new");
                bindingUniqueName = $"{prefix}_{entityLogical}_{attrLogical}";
                if (bindingUniqueName.Length > 100)
                    bindingUniqueName = bindingUniqueName[..100];
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would BIND masking rule '{ruleUniqueName}' ({rule.Id:D}) to secured column '{entityLogical}.{attrLogical}' (unique_name='{bindingUniqueName}').",
                    new
                    {
                        resource = "masking_rule",
                        action = "bind",
                        status = "not_executed",
                        uniqueName = bindingUniqueName,
                        entityName = entityLogical,
                        attributeName = attrLogical,
                        ruleId = rule.Id,
                        ruleUniqueName,
                        solutionName = resolvedSolution
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var binding = new Entity(BindingEntity)
            {
                ["uniquename"] = bindingUniqueName,
                ["entityname"] = entityLogical,
                ["attributelogicalname"] = attrLogical,
                ["maskingruleid"] = new EntityReference(RuleEntity, rule.Id)
            };

            var bindingId = CreateEntity(conn, binding, resolvedSolution);
            var solutionNote = TryAddToSolution(conn, BindingEntity, bindingId, resolvedSolution);
            var published = publish && PublishHelper.PublishEntity(conn.Context, conn.OrgService, entityLogical);

            return McpToolResults.Success(
                $"Bound masking rule '{ruleUniqueName}' to '{entityLogical}.{attrLogical}' (binding id: {bindingId:D}, published={(published ? "yes" : "no")})." +
                (solutionNote != null ? $" {solutionNote}" : ""),
                new
                {
                    resource = "masking_rule",
                    action = "bind",
                    status = "bound",
                    id = bindingId,
                    uniqueName = bindingUniqueName,
                    entityName = entityLogical,
                    attributeName = attrLogical,
                    ruleId = rule.Id,
                    ruleUniqueName,
                    solutionName = resolvedSolution,
                    published
                });
        }

        private static async Task<CallToolResult> HandleUnbindAsync(
            ConnectionBundle conn,
            string? target,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Entity? binding = null;
            if (Guid.TryParse(target, out var bindingGuid) && bindingGuid != Guid.Empty)
            {
                try
                {
                    binding = conn.OrgService.Retrieve(BindingEntity, bindingGuid, new ColumnSet(BindingColumns));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    binding = null;
                }
            }
            else
            {
                var rawEntity = FirstNonEmpty(entityName, payload.GetString("entity_name"));
                var rawAttr = payload.GetString("attribute_name")?.Trim();
                if (string.IsNullOrWhiteSpace(rawEntity) || string.IsNullOrWhiteSpace(rawAttr))
                    return McpToolResults.Error(
                        "Provide target (attributemaskingrule GUID) or both entity_name and payload.attribute_name for masking_rule unbind.");

                var entityResolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, rawEntity.Trim(), "manage_admin(masking_rule)");
                if (!entityResolved.IsSuccess)
                    return McpToolResults.Error(entityResolved.Error ?? $"Table '{rawEntity}' not found.");

                binding = RetrieveBindings(conn.OrgService, ruleId: null, entityLogicalName: entityResolved.Value.LogicalName, maxRecords: 500)
                    .FirstOrDefault(b => string.Equals(b.GetAttributeValue<string>("attributelogicalname"), rawAttr, StringComparison.OrdinalIgnoreCase));
            }

            if (binding == null)
                return McpToolResults.Error("Attribute masking rule binding was not found.");

            var boundEntity = binding.GetAttributeValue<string>("entityname") ?? "";
            var boundAttr = binding.GetAttributeValue<string>("attributelogicalname") ?? "";
            var bindingUniqueName = binding.GetAttributeValue<string>("uniquename") ?? binding.Id.ToString("D");
            if (binding.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error($"Managed attribute masking rule binding '{bindingUniqueName}' ({boundEntity}.{boundAttr}) cannot be removed.");

            var publish = payload.GetBool("publish", true);

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UNBIND masking rule from '{boundEntity}.{boundAttr}' (binding '{bindingUniqueName}', {binding.Id:D}).",
                    new
                    {
                        resource = "masking_rule",
                        action = "unbind",
                        status = "not_executed",
                        id = binding.Id,
                        uniqueName = bindingUniqueName,
                        entityName = boundEntity,
                        attributeName = boundAttr
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Unbind masking rule from \"{boundEntity}.{boundAttr}\" in {envName}?\n" +
                "Backup saved automatically.",
                "confirmUnbindMaskingRule",
                "Yes, unbind column",
                $"Unbinding masking rule from '{boundEntity}.{boundAttr}'",
                cancelledResult: new { resource = "masking_rule", action = "unbind", status = "not_confirmed", id = binding.Id, entityName = boundEntity, attributeName = boundAttr },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                conn.EnvFolderName,
                McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost),
                tool: "manage_admin",
                resource: "masking_rule",
                action: "unbind",
                objectId: binding.Id,
                objectName: bindingUniqueName,
                undoSupported: true,
                suffixWithExt: "unbind.maskingrule.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    kind = "binding",
                    binding = FormatBinding(binding)
                });

            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, BindingEntity, binding.Id);
            var published = publish && !string.IsNullOrWhiteSpace(boundEntity)
                && PublishHelper.PublishEntity(conn.Context, conn.OrgService, boundEntity);

            return McpToolResults.Success(
                $"Unbound masking rule from '{boundEntity}.{boundAttr}' (published={(published ? "yes" : "no")}). Backup: {backupPath}",
                new
                {
                    resource = "masking_rule",
                    action = "unbind",
                    status = "unbound",
                    id = binding.Id,
                    uniqueName = bindingUniqueName,
                    entityName = boundEntity,
                    attributeName = boundAttr,
                    published,
                    backupPath
                });
        }

        private static CallToolResult HandleListBindings(
            ConnectionBundle conn,
            string? target,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var rawEntity = FirstNonEmpty(entityName, payload.GetString("entity_name"));
            string? entityLogical = null;
            if (!string.IsNullOrWhiteSpace(rawEntity))
            {
                var entityResolved = DisplayNameFirstResolver.ResolveEntity(conn.OrgService, rawEntity.Trim(), "manage_admin(masking_rule)");
                if (!entityResolved.IsSuccess)
                    return McpToolResults.Error(entityResolved.Error ?? $"Table '{rawEntity}' not found.");
                entityLogical = entityResolved.Value.LogicalName;
            }

            Guid? ruleId = null;
            var ruleSelector = FirstNonEmpty(target, payload.GetString("rule"));
            if (!string.IsNullOrWhiteSpace(ruleSelector))
            {
                var rule = ResolveRule(conn.OrgService, ruleSelector);
                if (rule == null)
                    return McpToolResults.Error($"Secured masking rule '{ruleSelector}' was not found.");
                ruleId = rule.Id;
            }

            var bindings = RetrieveBindings(conn.OrgService, ruleId, entityLogical, maxRecords)
                .Select(FormatBinding).ToArray();

            return McpToolResults.Success(
                $"Found {bindings.Length} attribute masking rule binding(s).",
                new
                {
                    resource = "masking_rule",
                    action = "list_bindings",
                    env = conn.EnvFolderName,
                    totalCount = bindings.Length,
                    bindings
                });
        }

        // ────────────────────────────────────────────────────────────────────────
        // undo
        // ────────────────────────────────────────────────────────────────────────

        private static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle conn,
            string? solutionName,
            McpPayload payload,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var backupPathInput = payload.GetNullableString("backup_path");
            if (string.IsNullOrWhiteSpace(backupPathInput))
                return McpToolResults.Error("payload.backup_path is required for masking_rule undo.",
                    "Pass the .maskingrule.json backup path returned by a previous update, delete, or unbind.");

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var currentHost = McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspace,
                expectedResource: "masking_rule",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".maskingrule.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var kind = McpUndoPipeline.GetString(data, "kind") ?? "";
            var publish = payload.GetBool("publish", true);

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UNDO masking_rule '{loaded.Envelope.Action}' ({kind}) from '{loaded.ResolvedPath}'.",
                    new { resource = "masking_rule", action = "undo", status = "not_executed", kind, backupPath = loaded.ResolvedPath });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            string? resolvedSolution = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(conn.OrgService, solutionName.Trim(), requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return McpToolResults.Error(sol.Error.Split("\r\n")[0]);
                resolvedSolution = sol.UniqueName;
            }

            if (string.Equals(kind, "binding", StringComparison.OrdinalIgnoreCase))
            {
                if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "binding", out var bEl) || bEl.ValueKind != JsonValueKind.Object)
                    return McpToolResults.Error($"Backup file '{loaded.ResolvedPath}' is missing 'binding' object.");

                var bUniqueName = McpUndoPipeline.GetString(bEl, "uniqueName") ?? "";
                var bEntity = McpUndoPipeline.GetString(bEl, "entityName") ?? McpUndoPipeline.GetString(bEl, "entityLogicalName") ?? "";
                var bAttr = McpUndoPipeline.GetString(bEl, "attributeLogicalName") ?? "";
                var bRuleId = McpUndoPipeline.GetGuid(bEl, "maskingRuleId") ?? Guid.Empty;
                if (string.IsNullOrWhiteSpace(bEntity) || string.IsNullOrWhiteSpace(bAttr) || bRuleId == Guid.Empty)
                    return McpToolResults.Error($"Backup file '{loaded.ResolvedPath}' is missing required binding fields.");

                var restored = new Entity(BindingEntity)
                {
                    ["uniquename"] = bUniqueName,
                    ["entityname"] = bEntity,
                    ["attributelogicalname"] = bAttr,
                    ["maskingruleid"] = new EntityReference(RuleEntity, bRuleId)
                };
                var restoredId = CreateEntity(conn, restored, resolvedSolution);
                TryAddToSolution(conn, BindingEntity, restoredId, resolvedSolution);
                var published = publish && PublishHelper.PublishEntity(conn.Context, conn.OrgService, bEntity);

                return McpToolResults.Success(
                    $"Restored masking rule binding '{bUniqueName}' on '{bEntity}.{bAttr}' ({restoredId:D}).",
                    new { resource = "masking_rule", action = "undo", status = "undone", kind = "binding", id = restoredId, entityName = bEntity, attributeName = bAttr, published, backupPath = loaded.ResolvedPath });
            }

            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "rule", out var rEl) || rEl.ValueKind != JsonValueKind.Object)
                return McpToolResults.Error($"Backup file '{loaded.ResolvedPath}' is missing 'rule' object.");

            var ruleId = McpUndoPipeline.GetGuid(rEl, "id") ?? Guid.Empty;
            var rUniqueName = McpUndoPipeline.GetString(rEl, "name") ?? McpUndoPipeline.GetString(rEl, "uniqueName") ?? "";
            var rDisplayName = McpUndoPipeline.GetString(rEl, "displayName") ?? rUniqueName;
            var rDesc = McpUndoPipeline.GetString(rEl, "description") ?? rDisplayName;
            var rRegex = McpUndoPipeline.GetString(rEl, "regularExpression") ?? "";
            var rMaskChar = McpUndoPipeline.GetString(rEl, "maskedCharacter") ?? "*";

            if (string.Equals(loaded.Envelope.Action, "update", StringComparison.OrdinalIgnoreCase) && ruleId != Guid.Empty)
            {
                var restoreUpdate = new Entity(RuleEntity, ruleId)
                {
                    ["description"] = rDesc,
                    ["regularexpression"] = rRegex,
                    ["maskedcharacter"] = rMaskChar
                };
                DataverseMutationExecutor.Update(conn.Context, conn.OrgService, restoreUpdate);
                return McpToolResults.Success(
                    $"Restored previous values of secured masking rule '{rUniqueName}' ({ruleId:D}).",
                    new { resource = "masking_rule", action = "undo", status = "undone", kind = "rule", id = ruleId, uniqueName = rUniqueName, backupPath = loaded.ResolvedPath });
            }

            var recreate = new Entity(RuleEntity)
            {
                ["name"] = rUniqueName,
                ["displayname"] = rDisplayName,
                ["description"] = string.IsNullOrWhiteSpace(rDesc) ? rDisplayName : rDesc,
                ["regularexpression"] = rRegex,
                ["maskedcharacter"] = rMaskChar
            };
            var newRuleId = CreateEntity(conn, recreate, resolvedSolution);
            TryAddToSolution(conn, RuleEntity, newRuleId, resolvedSolution);
            return McpToolResults.Success(
                $"Re-created secured masking rule '{rUniqueName}' ({newRuleId:D}).",
                new { resource = "masking_rule", action = "undo", status = "undone", kind = "rule", id = newRuleId, uniqueName = rUniqueName, backupPath = loaded.ResolvedPath });
        }

        // ────────────────────────────────────────────────────────────────────────
        // Helpers
        // ────────────────────────────────────────────────────────────────────────

        internal static string? ValidateRegex(string? pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern))
                return "payload.regular_expression is required.";
            try
            {
                _ = new Regex(pattern, RegexOptions.None, RegexTimeout);
                return null;
            }
            catch (ArgumentException ex)
            {
                return $"Invalid .NET regular_expression '{pattern}': {ex.Message}";
            }
        }

        private static Entity? ResolveRule(IOrganizationService orgService, string selector)
        {
            var trimmed = selector.Trim();
            if (Guid.TryParse(trimmed, out var id) && id != Guid.Empty)
            {
                try
                {
                    return orgService.Retrieve(RuleEntity, id, new ColumnSet(RuleColumns));
                }
                catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
                {
                    return null;
                }
            }

            var query = new QueryExpression(RuleEntity)
            {
                ColumnSet = new ColumnSet(RuleColumns),
                TopCount = 2
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, trimmed);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static List<Entity> RetrieveBindings(IOrganizationService orgService, Guid? ruleId, string? entityLogicalName, int maxRecords)
        {
            var query = new QueryExpression(BindingEntity)
            {
                ColumnSet = new ColumnSet(BindingColumns),
                TopCount = maxRecords
            };
            if (ruleId.HasValue && ruleId.Value != Guid.Empty)
                query.Criteria.AddCondition("maskingruleid", ConditionOperator.Equal, ruleId.Value);
            if (!string.IsNullOrWhiteSpace(entityLogicalName))
                query.Criteria.AddCondition("entityname", ConditionOperator.Equal, entityLogicalName);
            query.AddOrder("entityname", OrderType.Ascending);
            query.AddOrder("attributelogicalname", OrderType.Ascending);
            return orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
        }

        private static Guid CreateEntity(ConnectionBundle conn, Entity entity, string? solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(solutionUniqueName))
                return DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);

            var request = new CreateRequest { Target = entity };
            SolutionComponentCreateHelper.ApplySolutionUniqueName(request, solutionUniqueName);
            return ((CreateResponse)DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, request)).id;
        }

        private static string? TryAddToSolution(ConnectionBundle conn, string entityLogicalName, Guid objectId, string? solutionUniqueName)
        {
            if (string.IsNullOrWhiteSpace(solutionUniqueName)) return null;
            var compType = McpDeletePipeline.TryResolveDynamicComponentType(conn.OrgService, entityLogicalName);
            if (!compType.HasValue)
                return $"Could not resolve dynamic solution component type for '{entityLogicalName}'; add to solution '{solutionUniqueName}' manually if needed.";
            var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                conn.Context,
                conn.OrgService,
                objectId,
                compType.Value,
                solutionUniqueName,
                addRequiredComponents: false,
                doNotIncludeSubcomponents: false);
            return assoc.AddToSolutionWarning != null ? $"Solution warning: {assoc.AddToSolutionWarning}" : null;
        }

        private static object FormatRule(Entity row) => new
        {
            id = row.Id,
            name = row.GetAttributeValue<string>("name"),
            uniqueName = row.GetAttributeValue<string>("name"),
            displayName = row.GetAttributeValue<string>("displayname"),
            description = row.GetAttributeValue<string>("description"),
            regularExpression = row.GetAttributeValue<string>("regularexpression"),
            maskedCharacter = row.GetAttributeValue<string>("maskedcharacter"),
            isManaged = row.GetAttributeValue<bool?>("ismanaged") ?? false
        };

        private static object FormatBinding(Entity row)
        {
            var ruleRef = row.GetAttributeValue<EntityReference>("maskingruleid");
            var entityName = row.GetAttributeValue<string>("entityname");
            return new
            {
                id = row.Id,
                uniqueName = row.GetAttributeValue<string>("uniquename"),
                entityName,
                entityLogicalName = entityName,
                attributeLogicalName = row.GetAttributeValue<string>("attributelogicalname"),
                maskingRuleId = ruleRef?.Id,
                maskingRuleName = ruleRef?.Name,
                isManaged = row.GetAttributeValue<bool?>("ismanaged") ?? false
            };
        }

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
    }
}
