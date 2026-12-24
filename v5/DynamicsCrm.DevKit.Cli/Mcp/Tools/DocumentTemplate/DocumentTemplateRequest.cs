#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate
{
    internal enum DocumentTemplateScope
    {
        Organization,
        Personal
    }

    internal enum DocumentTemplateType
    {
        Excel = 1,
        Word = 2
    }

    internal sealed record DocumentTemplateScopeDescriptor(
        DocumentTemplateScope Scope,
        string ScopeName,
        string LogicalName,
        string EntitySetName,
        string PrimaryIdAttribute,
        bool IsPersonal);

    internal sealed record DocumentTemplateMapping(
        string Anchor,
        string Field,
        string? Relationship,
        string? RepeatGroup);

    internal sealed class DocumentTemplateRequest
    {
        internal const string GuideUri = "docs://instructions_for_manage_document_template";
        internal const int DefaultMaxRecords = 50;
        internal const int MinMaxRecords = 1;
        internal const int MaxMaxRecords = 200;

        private static readonly string[] TopLevelKeys = ["resource", "action", "id", "name", "solution_name", "env"];

        private static readonly string[] ValidActions =
        [
            "list", "detail", "download", "inspect", "generate", "validate",
            "create", "update", "delete", "undo",
            "activate", "deactivate", "share", "unshare"
        ];

        private static readonly Dictionary<string, AccessRights> ShareAccessRightsMap = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Read"] = AccessRights.ReadAccess,
            ["Write"] = AccessRights.WriteAccess,
            ["Delete"] = AccessRights.DeleteAccess,
            ["Append"] = AccessRights.AppendAccess,
            ["AppendTo"] = AccessRights.AppendToAccess,
            ["Assign"] = AccessRights.AssignAccess,
            ["Share"] = AccessRights.ShareAccess
        };

        private static readonly Dictionary<string, string[]> AllowedPayloadKeysByAction = new(StringComparer.OrdinalIgnoreCase)
        {
            ["list"] = ["scope", "document_type", "entity_name", "language_code", "max_records"],
            ["detail"] = ["scope"],
            ["download"] = ["scope"],
            ["inspect"] = ["scope", "document_type", "file_path"],
            ["generate"] =
            [
                "scope", "mode", "document_type", "entity_name", "language_code",
                "file_path", "input_sha256", "seed_path", "source_host",
                "mappings", "relationships", "view_id", "is_personal_view", "columns"
            ],
            ["validate"] = ["scope", "document_type", "file_path", "entity_name", "source_host", "source_path"],
            ["create"] = ["scope", "document_type", "entity_name", "language_code", "file_path", "description", "source_host", "source_path"],
            ["update"] = ["scope", "file_path", "description", "source_host", "source_path"],
            ["delete"] = ["scope"],
            ["undo"] = ["scope", "backup_path"],
            ["activate"] = ["scope"],
            ["deactivate"] = ["scope"],
            ["share"] = ["scope", "user_id", "team_id", "access_rights", "replace"],
            ["unshare"] = ["scope", "user_id", "team_id"]
        };

        private static readonly HashSet<string> AllowedMappingKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "anchor", "field", "relationship", "repeat_group"
        };

        private static readonly Regex LogicalNameRegex = new("^[a-z][a-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex HexSha256Regex = new("^[0-9a-f]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex BareHostRegex = new(@"^[a-z0-9](?:[a-z0-9\-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9\-]{0,61}[a-z0-9])?)*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static readonly DocumentTemplateScopeDescriptor OrganizationDescriptor = new(
            DocumentTemplateScope.Organization, "organization", "documenttemplate", "documenttemplates", "documenttemplateid", false);

        internal static readonly DocumentTemplateScopeDescriptor PersonalDescriptor = new(
            DocumentTemplateScope.Personal, "personal", "personaldocumenttemplate", "personaldocumenttemplates", "personaldocumenttemplateid", true);

        internal string Action { get; init; } = "";
        internal DocumentTemplateScopeDescriptor Scope { get; init; } = OrganizationDescriptor;
        internal Guid? Id { get; init; }
        internal string? Name { get; init; }
        internal bool HasDescription { get; init; }
        internal string? Description { get; init; }
        internal DocumentTemplateType? DocumentType { get; init; }
        internal string? EntityName { get; init; }
        internal int? LanguageCode { get; init; }
        internal int MaxRecords { get; init; } = DefaultMaxRecords;
        internal string? FilePath { get; init; }
        internal string? SeedPath { get; init; }
        internal string? SourcePath { get; init; }
        internal string? SourceHost { get; init; }
        internal string? BackupPath { get; init; }
        internal string? Mode { get; init; }
        internal string? InputSha256 { get; init; }
        internal Guid? ViewId { get; init; }
        internal bool IsPersonalView { get; init; }
        internal string[]? Columns { get; init; }
        internal string[]? Relationships { get; init; }
        internal DocumentTemplateMapping[]? Mappings { get; init; }
        internal Guid? UserId { get; init; }
        internal Guid? TeamId { get; init; }
        internal AccessRights? RequestedAccessRights { get; init; }
        internal bool ReplaceAccessRights { get; init; }

        internal static DocumentTemplateScopeDescriptor GetScopeDescriptor(DocumentTemplateScope scope) =>
            scope == DocumentTemplateScope.Personal ? PersonalDescriptor : OrganizationDescriptor;

        internal static string GetExtension(DocumentTemplateType type) =>
            type == DocumentTemplateType.Word ? ".docx" : ".xlsx";

        internal static string GetTypeName(DocumentTemplateType type) =>
            type == DocumentTemplateType.Word ? "word" : "excel";

        internal static DocumentTemplateType? FromOptionValue(int? value) => value switch
        {
            1 => DocumentTemplateType.Excel,
            2 => DocumentTemplateType.Word,
            _ => null
        };

        internal static (DocumentTemplateRequest? Request, CallToolResult? Error) Parse(
            string? action,
            string? id,
            string? name,
            string? solutionName,
            JsonObject? payloadObj)
        {
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                return (null, BuildSolutionNameBlockedError(action, solutionName, payloadObj));
            }

            if (string.IsNullOrWhiteSpace(action))
            {
                return (null, McpToolResults.Error(
                    "action is required for manage_assets(resource='document_template').",
                    $"Valid actions: {string.Join(", ", ValidActions)}.",
                    new { code = "action_required" }));
            }

            var normalizedAction = action.Trim().ToLowerInvariant();
            if (!AllowedPayloadKeysByAction.TryGetValue(normalizedAction, out var allowedKeys))
            {
                return (null, McpToolResults.Error(
                    $"Invalid action '{action.Trim()}' for manage_assets(resource='document_template').",
                    $"Valid actions: {string.Join(", ", ValidActions)}.",
                    new { code = "invalid_action", action = normalizedAction }));
            }

            var p = McpPayload.From(payloadObj);

            // Reject duplicate normalized keys (e.g. filePath + file_path).
            if (payloadObj != null)
            {
                foreach (var kvp in payloadObj)
                {
                    if (p.HasDuplicateKey(kvp.Key))
                    {
                        return (null, McpToolResults.Error(
                            $"Duplicate payload key matching '{kvp.Key}' (snake_case/camelCase conflict).",
                            "Pass each payload key only once using canonical snake_case.",
                            new { code = "duplicate_payload_key", key = kvp.Key }));
                    }
                }
            }

            var keyError = p.ValidateAllowedKeys(allowedKeys, $"manage_assets(document_template:{normalizedAction})", GuideUri, TopLevelKeys);
            if (keyError != null)
                return (null, keyError);

            // Reject explicit JSON null for any supplied payload key.
            foreach (var key in allowedKeys)
            {
                if (p.TryGetNode(key, out var node) && (node == null || node.GetValueKind() == JsonValueKind.Null))
                {
                    return (null, McpToolResults.Error(
                        $"payload.{key} cannot be null.",
                        $"Omit payload.{key} instead of passing null (to clear description on update, pass \"\").",
                        new { code = "null_payload_value", key }));
                }
            }

            // Required scope on every document_template action.
            var (scopeRaw, scopeErr) = ReadOptionalStrictString(p, "scope");
            if (scopeErr != null) return (null, scopeErr);
            if (string.IsNullOrWhiteSpace(scopeRaw))
            {
                return (null, McpToolResults.Error(
                    "payload.scope is required for manage_assets(resource='document_template').",
                    "Pass payload.scope='organization' (documenttemplate) or 'personal' (personaldocumenttemplate).",
                    new { code = "scope_required" }));
            }

            var scopeNormalized = scopeRaw.Trim().ToLowerInvariant();
            var scope = scopeNormalized switch
            {
                "organization" => OrganizationDescriptor,
                "personal" => PersonalDescriptor,
                _ => null
            };
            if (scope == null)
            {
                return (null, McpToolResults.Error(
                    $"Invalid payload.scope '{scopeRaw.Trim()}'.",
                    "Valid values: 'organization', 'personal'.",
                    new { code = "invalid_scope", scope = scopeRaw.Trim() }));
            }

            // Validate top-level id and name rules per action.
            var requiresId = normalizedAction is "detail" or "download" or "update" or "delete" or "activate" or "deactivate" or "share" or "unshare";
            var allowsName = normalizedAction is "list" or "create" or "update";
            var requiresName = normalizedAction == "create";

            Guid? parsedId = null;
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!requiresId)
                {
                    return (null, McpToolResults.Error(
                        $"Top-level id is not accepted for document_template action '{normalizedAction}'.",
                        "Omit id for this action.",
                        new { code = "unexpected_id", action = normalizedAction }));
                }
                if (!Guid.TryParse(id.Trim(), out var g) || g == Guid.Empty)
                {
                    return (null, McpToolResults.Error(
                        $"id '{id.Trim()}' must be a non-empty GUID.",
                        "Pass the template GUID returned by list or create.",
                        new { code = "invalid_id" }));
                }
                parsedId = g;
            }
            else if (requiresId)
            {
                return (null, McpToolResults.Error(
                    $"Top-level id (GUID) is required for document_template action '{normalizedAction}'.",
                    "Use manage_assets(resource='document_template', action='list', payload={scope:...}) to find the template GUID.",
                    new { code = "id_required", action = normalizedAction }));
            }

            string? parsedName = null;
            if (name != null)
            {
                var trimmedName = name.Trim();
                if (!allowsName && trimmedName.Length > 0)
                {
                    return (null, McpToolResults.Error(
                        $"Top-level name is not accepted for document_template action '{normalizedAction}'.",
                        "Omit name for this action.",
                        new { code = "unexpected_name", action = normalizedAction }));
                }
                if (trimmedName.Length > 0)
                {
                    if (normalizedAction is "create" or "update" && trimmedName.Length > 256)
                    {
                        return (null, McpToolResults.Error(
                            $"Template name exceeds 256 characters ({trimmedName.Length}).",
                            "Provide a template name of 256 characters or fewer.",
                            new { code = "name_too_long", length = trimmedName.Length, maxLength = 256 }));
                    }
                    parsedName = trimmedName;
                }
            }
            if (requiresName && string.IsNullOrWhiteSpace(parsedName))
            {
                return (null, McpToolResults.Error(
                    "Top-level name is required for document_template action 'create'.",
                    "Pass the template name in the top-level name parameter.",
                    new { code = "name_required" }));
            }

            // Parse optional/required common payload fields with strict types.
            var (docType, docTypeErr) = ReadOptionalDocumentType(p);
            if (docTypeErr != null) return (null, docTypeErr);

            var (entityName, entityErr) = ReadOptionalLogicalName(p, "entity_name");
            if (entityErr != null) return (null, entityErr);

            var (langCode, langErr) = ReadOptionalPositiveInt(p, "language_code");
            if (langErr != null) return (null, langErr);

            var (maxRecordsVal, maxErr) = ReadOptionalPositiveInt(p, "max_records");
            if (maxErr != null) return (null, maxErr);
            var maxRecords = DefaultMaxRecords;
            if (maxRecordsVal.HasValue)
            {
                if (maxRecordsVal.Value < MinMaxRecords || maxRecordsVal.Value > MaxMaxRecords)
                {
                    return (null, McpToolResults.Error(
                        $"payload.max_records ({maxRecordsVal.Value}) must be between {MinMaxRecords} and {MaxMaxRecords}.",
                        $"Pass an integer between {MinMaxRecords} and {MaxMaxRecords}.",
                        new { code = "invalid_max_records" }));
                }
                maxRecords = maxRecordsVal.Value;
            }

            var (filePath, filePathErr) = ReadOptionalNonEmptyString(p, "file_path");
            if (filePathErr != null) return (null, filePathErr);

            var (seedPath, seedPathErr) = ReadOptionalNonEmptyString(p, "seed_path");
            if (seedPathErr != null) return (null, seedPathErr);

            var (sourcePath, sourcePathErr) = ReadOptionalNonEmptyString(p, "source_path");
            if (sourcePathErr != null) return (null, sourcePathErr);

            var (sourceHost, sourceHostErr) = ReadOptionalBareHost(p, "source_host");
            if (sourceHostErr != null) return (null, sourceHostErr);

            var (backupPath, backupPathErr) = ReadOptionalNonEmptyString(p, "backup_path");
            if (backupPathErr != null) return (null, backupPathErr);

            var hasDescription = p.HasKey("description");
            string? description = null;
            if (hasDescription)
            {
                var (descVal, descErr) = ReadOptionalStrictString(p, "description");
                if (descErr != null) return (null, descErr);
                description = descVal ?? "";
                if (description.Length > 100)
                {
                    return (null, McpToolResults.Error(
                        $"payload.description exceeds 100 characters ({description.Length}).",
                        "Provide a description of 100 characters or fewer (or \"\" on update to clear).",
                        new { code = "description_too_long", length = description.Length, maxLength = 100 }));
                }
            }

            var (modeRaw, modeErr) = ReadOptionalNonEmptyString(p, "mode");
            if (modeErr != null) return (null, modeErr);
            string? mode = null;
            if (modeRaw != null)
            {
                mode = modeRaw.Trim().ToLowerInvariant();
                if (mode is not ("blank" or "compose"))
                {
                    return (null, McpToolResults.Error(
                        $"Invalid payload.mode '{modeRaw}'.",
                        "Valid values: 'blank', 'compose'.",
                        new { code = "invalid_mode" }));
                }
            }

            var (inputSha, shaErr) = ReadOptionalNonEmptyString(p, "input_sha256");
            if (shaErr != null) return (null, shaErr);
            if (inputSha != null)
            {
                inputSha = inputSha.Trim().ToLowerInvariant();
                if (!HexSha256Regex.IsMatch(inputSha))
                {
                    return (null, McpToolResults.Error(
                        "payload.input_sha256 must be a 64-character lowercase hex SHA-256 digest.",
                        "Pass the inputSha256 value returned by action='inspect'.",
                        new { code = "invalid_input_sha256" }));
                }
            }

            var (viewIdStr, viewIdStrErr) = ReadOptionalNonEmptyString(p, "view_id");
            if (viewIdStrErr != null) return (null, viewIdStrErr);
            Guid? viewId = null;
            if (viewIdStr != null)
            {
                if (!Guid.TryParse(viewIdStr, out var vg) || vg == Guid.Empty)
                {
                    return (null, McpToolResults.Error(
                        $"payload.view_id '{viewIdStr}' must be a non-empty GUID.",
                        "Pass a valid view GUID from manage_ui(resource='view', action='list').",
                        new { code = "invalid_view_id" }));
                }
                viewId = vg;
            }

            var (isPersonalView, personalViewErr) = ReadOptionalStrictBool(p, "is_personal_view", false);
            if (personalViewErr != null) return (null, personalViewErr);

            var (columns, colErr) = ReadOptionalStrictStringArray(p, "columns", logicalNamesOnly: true);
            if (colErr != null) return (null, colErr);

            var (relationships, relErr) = ReadOptionalStrictStringArray(p, "relationships", logicalNamesOnly: false);
            if (relErr != null) return (null, relErr);

            var (mappings, mapErr) = ReadOptionalMappings(p);
            if (mapErr != null) return (null, mapErr);

            var (userId, userIdErr) = ReadOptionalGuid(p, "user_id");
            if (userIdErr != null) return (null, userIdErr);

            var (teamId, teamIdErr) = ReadOptionalGuid(p, "team_id");
            if (teamIdErr != null) return (null, teamIdErr);

            var (accessRights, accessRightsErr) = ReadOptionalAccessRights(p);
            if (accessRightsErr != null) return (null, accessRightsErr);

            var (replaceAccessRights, replaceErr) = ReadOptionalStrictBool(p, "replace", false);
            if (replaceErr != null) return (null, replaceErr);

            // Action-specific contract validation.
            var actionValidationError = ValidateActionContract(
                normalizedAction, scope, parsedName, hasDescription, docType, entityName, langCode,
                filePath, seedPath, sourcePath, sourceHost, backupPath, mode, inputSha,
                viewId, columns, relationships, mappings, userId, teamId);
            if (actionValidationError != null)
                return (null, actionValidationError);

            return (new DocumentTemplateRequest
            {
                Action = normalizedAction,
                Scope = scope,
                Id = parsedId,
                Name = parsedName,
                HasDescription = hasDescription,
                Description = description,
                DocumentType = docType,
                EntityName = entityName,
                LanguageCode = langCode,
                MaxRecords = maxRecords,
                FilePath = filePath,
                SeedPath = seedPath,
                SourcePath = sourcePath,
                SourceHost = sourceHost,
                BackupPath = backupPath,
                Mode = mode,
                InputSha256 = inputSha,
                ViewId = viewId,
                IsPersonalView = isPersonalView,
                Columns = columns,
                Relationships = relationships,
                Mappings = mappings,
                UserId = userId,
                TeamId = teamId,
                RequestedAccessRights = accessRights,
                ReplaceAccessRights = replaceAccessRights
            }, null);
        }

        private static CallToolResult BuildSolutionNameBlockedError(string? action, string solutionName, JsonObject? payloadObj)
        {
            string? rawScope = null;
            if (payloadObj != null)
            {
                var p = McpPayload.From(payloadObj);
                if (p.TryGetNode("scope", out var scopeNode) && scopeNode != null && scopeNode.GetValueKind() == JsonValueKind.String)
                    rawScope = scopeNode.GetValue<string>()?.Trim().ToLowerInvariant();
            }

            var normalizedAction = string.IsNullOrWhiteSpace(action) ? null : action.Trim().ToLowerInvariant();
            var trimmedSolution = solutionName.Trim();

            if (rawScope == "personal")
            {
                return McpToolResults.Error(
                    "solution_name is not supported for personal Word/Excel document templates (personaldocumenttemplate): personal templates are user-owned records and have no public Dataverse solution component type code (do not substitute Email Template component codes or ObjectTypeCode).",
                    "Omit solution_name when managing personal document templates.",
                    new
                    {
                        code = "solution_name_not_supported",
                        scope = "personal",
                        logicalName = PersonalDescriptor.LogicalName,
                        action = normalizedAction,
                        solutionName = trimmedSolution
                    });
            }

            if (rawScope == "organization")
            {
                return McpToolResults.Error(
                    "solution_name is not supported for organization Word/Excel document templates (documenttemplate): Dataverse does not define a public solution component type code for Word/Excel document templates (do not substitute Email Template component codes or ObjectTypeCode).",
                    "Omit solution_name when managing organization document templates.",
                    new
                    {
                        code = "solution_name_not_supported",
                        scope = "organization",
                        logicalName = OrganizationDescriptor.LogicalName,
                        action = normalizedAction,
                        solutionName = trimmedSolution
                    });
            }

            return McpToolResults.Error(
                "solution_name is not supported for manage_assets(resource='document_template'): neither organization (documenttemplate) nor personal (personaldocumenttemplate) Word/Excel document templates have a public Dataverse solution component type code (do not substitute Email Template component codes or ObjectTypeCode).",
                "Word/Excel document templates are not added to solutions through this resource. Omit solution_name.",
                new
                {
                    code = "solution_name_not_supported",
                    action = normalizedAction,
                    solutionName = trimmedSolution
                });
        }

        private static CallToolResult? ValidateActionContract(
            string action,
            DocumentTemplateScopeDescriptor scope,
            string? name,
            bool hasDescription,
            DocumentTemplateType? docType,
            string? entityName,
            int? langCode,
            string? filePath,
            string? seedPath,
            string? sourcePath,
            string? sourceHost,
            string? backupPath,
            string? mode,
            string? inputSha,
            Guid? viewId,
            string[]? columns,
            string[]? relationships,
            DocumentTemplateMapping[]? mappings,
            Guid? userId,
            Guid? teamId)
        {
            switch (action)
            {
                case "inspect":
                    if (docType == null)
                        return RequiredError("payload.document_type", "Pass 'word' or 'excel'.");
                    if (filePath == null)
                        return RequiredError("payload.file_path", "Pass the workspace path of the .docx or .xlsx file to inspect.");
                    break;

                case "validate":
                    if (docType == null)
                        return RequiredError("payload.document_type", "Pass 'word' or 'excel'.");
                    if (filePath == null)
                        return RequiredError("payload.file_path", "Pass the workspace path of the template file to validate.");
                    break;

                case "generate":
                    if (mode == null)
                        return RequiredError("payload.mode", "Pass 'blank' or 'compose'.");
                    if (docType == null)
                        return RequiredError("payload.document_type", "Pass 'word' or 'excel'.");
                    if (entityName == null)
                        return RequiredError("payload.entity_name", "Pass the target table logical name (e.g. 'account').");
                    if (langCode == null)
                        return RequiredError("payload.language_code", "Pass a provisioned LCID integer (e.g. 1033).");

                    if (sourceHost != null && seedPath == null)
                    {
                        return McpToolResults.Error(
                            "payload.source_host on generate requires payload.seed_path.",
                            "Provide payload.seed_path when declaring payload.source_host, or omit source_host.",
                            new { code = "source_host_without_seed" });
                    }

                    if (mode == "blank")
                    {
                        if (filePath != null || mappings != null || inputSha != null)
                        {
                            return McpToolResults.Error(
                                "mode='blank' does not accept file_path, mappings, or input_sha256.",
                                "Use mode='compose' to bind an existing layout file, or omit file_path/mappings/input_sha256 for blank.",
                                new { code = "invalid_blank_arguments" });
                        }
                    }
                    else // compose
                    {
                        if (filePath != null)
                        {
                            if (inputSha == null)
                                return RequiredError("payload.input_sha256", "Run action='inspect' first and pass its inputSha256.");
                            if (mappings == null || mappings.Length == 0)
                                return RequiredError("payload.mappings", "Pass at least one {anchor, field} mapping for compose with file_path.");
                        }
                        else
                        {
                            if (inputSha != null || mappings != null)
                            {
                                return McpToolResults.Error(
                                    "mode='compose' without file_path does not accept mappings or input_sha256.",
                                    "Pass payload.columns to build a layout from scratch, or pass file_path + input_sha256 + mappings.",
                                    new { code = "compose_without_file_conflict" });
                            }
                            if (columns == null || columns.Length == 0)
                                return RequiredError("payload.columns", "Pass ordered column logical names when composing without file_path.");
                        }
                    }

                    if (docType == DocumentTemplateType.Excel)
                    {
                        if (viewId == null)
                            return RequiredError("payload.view_id", "Excel generate requires a view_id GUID from manage_ui(resource='view', action='list').");
                        if (columns == null || columns.Length == 0)
                            return RequiredError("payload.columns", "Excel generate requires ordered column logical names.");
                        if (relationships != null && relationships.Length > 0)
                        {
                            return McpToolResults.Error(
                                "payload.relationships is only supported for Word templates.",
                                "Omit payload.relationships when document_type='excel'.",
                                new { code = "excel_relationships_not_supported" });
                        }
                        if (mappings != null && mappings.Any(m => !string.IsNullOrWhiteSpace(m.Relationship) || !string.IsNullOrWhiteSpace(m.RepeatGroup)))
                        {
                            return McpToolResults.Error(
                                "Excel mappings do not support relationship or repeat_group.",
                                "Use column anchor + field only for Excel compose mappings.",
                                new { code = "excel_mapping_unsupported_property" });
                        }
                    }
                    else // Word
                    {
                        if (viewId != null)
                        {
                            return McpToolResults.Error(
                                "payload.view_id is only supported for Excel templates.",
                                "Omit payload.view_id when document_type='word'.",
                                new { code = "word_view_not_supported" });
                        }
                    }
                    break;

                case "create":
                    if (docType == null)
                        return RequiredError("payload.document_type", "Pass 'word' or 'excel'.");
                    if (entityName == null)
                        return RequiredError("payload.entity_name", "Pass the target table logical name.");
                    if (langCode == null)
                        return RequiredError("payload.language_code", "Pass a provisioned LCID integer (e.g. 1033).");
                    if (filePath == null)
                        return RequiredError("payload.file_path", "Pass the workspace path of the template file to upload.");
                    break;

                case "update":
                    if (name == null && !hasDescription && filePath == null)
                    {
                        return McpToolResults.Error(
                            "update requires at least one of top-level name, payload.description, or payload.file_path.",
                            "Specify the field(s) to update and retry.",
                            new { code = "no_update_fields" });
                    }
                    if (filePath == null && (sourceHost != null || sourcePath != null))
                    {
                        return McpToolResults.Error(
                            "payload.source_host and payload.source_path require payload.file_path on update.",
                            "Omit source_host/source_path when updating metadata only.",
                            new { code = "source_without_file" });
                    }
                    break;

                case "undo":
                    if (backupPath == null)
                        return RequiredError("payload.backup_path", "Pass the .meta.json backupPath returned by a previous update or delete.");
                    break;

                case "share":
                case "unshare":
                    if (!scope.IsPersonal)
                    {
                        return McpToolResults.Error(
                            $"document_template action '{action}' is only supported for scope='personal' (personaldocumenttemplate). Organization templates (documenttemplate) do not support principal-level sharing.",
                            "Pass payload.scope='personal' with a personaldocumenttemplate GUID.",
                            new { code = "organization_template_share_not_supported", action, scope = scope.ScopeName });
                    }
                    if (userId.HasValue == teamId.HasValue)
                    {
                        return McpToolResults.Error(
                            $"document_template action '{action}' requires exactly one of payload.user_id or payload.team_id.",
                            "Provide either payload.user_id (systemuser GUID) or payload.team_id (team GUID), not both.",
                            new { code = "invalid_principal", action });
                    }
                    break;
            }

            return null;
        }

        private static (Guid? Value, CallToolResult? Error) ReadOptionalGuid(McpPayload p, string key)
        {
            var (raw, err) = ReadOptionalNonEmptyString(p, key);
            if (err != null) return (null, err);
            if (raw == null) return (null, null);
            if (!Guid.TryParse(raw, out var g) || g == Guid.Empty)
            {
                return (null, McpToolResults.Error(
                    $"payload.{key} '{raw}' must be a non-empty GUID.",
                    $"Pass a valid non-empty GUID for payload.{key}.",
                    new { code = "invalid_principal_id", key }));
            }
            return (g, null);
        }

        private static (AccessRights? Value, CallToolResult? Error) ReadOptionalAccessRights(McpPayload p)
        {
            if (!p.TryGetNode("access_rights", out var node)) return (null, null);
            if (node is not JsonArray arr)
            {
                return (null, McpToolResults.Error(
                    "payload.access_rights must be a JSON array of access right names.",
                    "Pass an array containing one or more of: Read, Write, Delete, Append, AppendTo, Assign, Share.",
                    new { code = "invalid_argument_type", key = "access_rights", expectedType = "array" }));
            }
            if (arr.Count == 0)
            {
                return (null, McpToolResults.Error(
                    "payload.access_rights must contain at least one right when supplied.",
                    "Pass one or more of: Read, Write, Delete, Append, AppendTo, Assign, Share (or use action='unshare' to revoke).",
                    new { code = "empty_access_rights" }));
            }

            var mask = AccessRights.None;
            for (var i = 0; i < arr.Count; i++)
            {
                var item = arr[i];
                if (item == null || item.GetValueKind() != JsonValueKind.String)
                {
                    return (null, McpToolResults.Error(
                        $"payload.access_rights[{i}] must be a non-empty string.",
                        "Use Read, Write, Delete, Append, AppendTo, Assign, or Share.",
                        new { code = "invalid_access_right", index = i }));
                }
                var raw = item.GetValue<string>().Trim();
                if (!ShareAccessRightsMap.TryGetValue(raw, out var flag))
                {
                    return (null, McpToolResults.Error(
                        $"Unsupported access right '{raw}' in payload.access_rights[{i}].",
                        "Use Read, Write, Delete, Append, AppendTo, Assign, or Share.",
                        new { code = "invalid_access_right", index = i, value = raw }));
                }
                mask |= flag;
            }

            return (mask, null);
        }

        private static CallToolResult RequiredError(string param, string hint) =>
            McpToolResults.Error($"{param} is required.", hint, new { code = "missing_required_parameter", parameter = param });

        private static (string? Value, CallToolResult? Error) ReadOptionalStrictString(McpPayload p, string key)
        {
            if (!p.TryGetNode(key, out var node)) return (null, null);
            if (node == null || node.GetValueKind() != JsonValueKind.String)
            {
                return (null, McpToolResults.Error(
                    $"payload.{key} must be a JSON string.",
                    $"Pass a string value for payload.{key}.",
                    new { code = "invalid_argument_type", key, expectedType = "string" }));
            }
            return (node.GetValue<string>(), null);
        }

        private static (string? Value, CallToolResult? Error) ReadOptionalNonEmptyString(McpPayload p, string key)
        {
            var (val, err) = ReadOptionalStrictString(p, key);
            if (err != null) return (null, err);
            if (val == null) return (null, null);
            var trimmed = val.Trim();
            if (trimmed.Length == 0)
            {
                return (null, McpToolResults.Error(
                    $"payload.{key} cannot be empty.",
                    $"Pass a non-empty string for payload.{key} or omit it.",
                    new { code = "empty_string", key }));
            }
            return (trimmed, null);
        }

        private static (int? Value, CallToolResult? Error) ReadOptionalPositiveInt(McpPayload p, string key)
        {
            if (!p.TryGetNode(key, out var node)) return (null, null);
            if (node == null || node.GetValueKind() != JsonValueKind.Number || !node.AsValue().TryGetValue<int>(out var intVal))
            {
                return (null, McpToolResults.Error(
                    $"payload.{key} must be a JSON integer (not a string).",
                    $"Pass a positive integer for payload.{key}.",
                    new { code = "invalid_argument_type", key, expectedType = "integer" }));
            }
            if (intVal <= 0)
            {
                return (null, McpToolResults.Error(
                    $"payload.{key} must be a positive integer.",
                    $"Pass an integer greater than 0 for payload.{key}.",
                    new { code = "invalid_integer_range", key }));
            }
            return (intVal, null);
        }

        private static (bool Value, CallToolResult? Error) ReadOptionalStrictBool(McpPayload p, string key, bool defaultValue)
        {
            if (!p.TryGetNode(key, out var node)) return (defaultValue, null);
            if (node == null || node.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            {
                return (defaultValue, McpToolResults.Error(
                    $"payload.{key} must be a JSON boolean (true or false).",
                    $"Pass true or false for payload.{key}.",
                    new { code = "invalid_argument_type", key, expectedType = "boolean" }));
            }
            return (node.GetValue<bool>(), null);
        }

        private static (DocumentTemplateType? Value, CallToolResult? Error) ReadOptionalDocumentType(McpPayload p)
        {
            var (raw, err) = ReadOptionalNonEmptyString(p, "document_type");
            if (err != null) return (null, err);
            if (raw == null) return (null, null);
            return raw.ToLowerInvariant() switch
            {
                "word" => (DocumentTemplateType.Word, null),
                "excel" => (DocumentTemplateType.Excel, null),
                _ => (null, McpToolResults.Error(
                    $"Invalid payload.document_type '{raw}'.",
                    "Valid values: 'word', 'excel'.",
                    new { code = "invalid_document_type", documentType = raw }))
            };
        }

        private static (string? Value, CallToolResult? Error) ReadOptionalLogicalName(McpPayload p, string key)
        {
            var (raw, err) = ReadOptionalNonEmptyString(p, key);
            if (err != null) return (null, err);
            if (raw == null) return (null, null);
            var normalized = raw.ToLowerInvariant();
            if (!LogicalNameRegex.IsMatch(normalized))
            {
                return (null, McpToolResults.Error(
                    $"payload.{key} '{raw}' must be a valid Dataverse logical name.",
                    "Use lowercase letters, digits, and underscores (e.g. 'account').",
                    new { code = "invalid_logical_name", key, value = raw }));
            }
            return (normalized, null);
        }

        private static (string? Value, CallToolResult? Error) ReadOptionalBareHost(McpPayload p, string key)
        {
            var (raw, err) = ReadOptionalNonEmptyString(p, key);
            if (err != null) return (null, err);
            if (raw == null) return (null, null);
            var lowered = raw.ToLowerInvariant();
            if (lowered.Contains("://", StringComparison.Ordinal) ||
                lowered.Contains('/') ||
                lowered.Contains('@') ||
                lowered.Contains(':') ||
                !BareHostRegex.IsMatch(lowered))
            {
                return (null, McpToolResults.Error(
                    $"payload.{key} '{raw}' must be a bare DNS host name (not a URL or credential).",
                    "Pass only the host name, e.g. 'org.crm.dynamics.com'.",
                    new { code = "invalid_source_host" }));
            }
            return (lowered, null);
        }

        private static (string[]? Value, CallToolResult? Error) ReadOptionalStrictStringArray(McpPayload p, string key, bool logicalNamesOnly)
        {
            if (!p.TryGetNode(key, out var node)) return (null, null);
            if (node is not JsonArray arr)
            {
                return (null, McpToolResults.Error(
                    $"payload.{key} must be a JSON array of strings.",
                    $"Pass an array of strings for payload.{key}.",
                    new { code = "invalid_argument_type", key, expectedType = "array" }));
            }

            var list = new List<string>(arr.Count);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < arr.Count; i++)
            {
                var item = arr[i];
                if (item == null || item.GetValueKind() != JsonValueKind.String)
                {
                    return (null, McpToolResults.Error(
                        $"payload.{key}[{i}] must be a non-empty string.",
                        $"Every element of payload.{key} must be a string.",
                        new { code = "invalid_array_item", key, index = i }));
                }
                var val = item.GetValue<string>().Trim();
                if (val.Length == 0)
                {
                    return (null, McpToolResults.Error(
                        $"payload.{key}[{i}] cannot be empty.",
                        $"Remove empty items from payload.{key}.",
                        new { code = "empty_array_item", key, index = i }));
                }
                if (logicalNamesOnly)
                {
                    val = val.ToLowerInvariant();
                    if (!LogicalNameRegex.IsMatch(val))
                    {
                        return (null, McpToolResults.Error(
                            $"payload.{key}[{i}] '{val}' must be a valid Dataverse column logical name.",
                            "Use lowercase logical names such as 'accountnumber', 'name', 'revenue'.",
                            new { code = "invalid_logical_name", key, index = i, value = val }));
                    }
                    if (!seen.Add(val))
                    {
                        return (null, McpToolResults.Error(
                            $"Duplicate column '{val}' in payload.{key}.",
                            "Provide each column logical name only once.",
                            new { code = "duplicate_column", column = val }));
                    }
                }
                else
                {
                    if (!seen.Add(val))
                        continue;
                }
                list.Add(val);
            }

            return (list.ToArray(), null);
        }

        private static (DocumentTemplateMapping[]? Value, CallToolResult? Error) ReadOptionalMappings(McpPayload p)
        {
            if (!p.TryGetNode("mappings", out var node)) return (null, null);
            if (node is not JsonArray arr)
            {
                return (null, McpToolResults.Error(
                    "payload.mappings must be a JSON array of mapping objects.",
                    "Pass an array of objects: [{anchor, field, relationship?, repeat_group?}].",
                    new { code = "invalid_argument_type", key = "mappings", expectedType = "array" }));
            }

            var list = new List<DocumentTemplateMapping>(arr.Count);
            var seenAnchors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject obj)
                {
                    return (null, McpToolResults.Error(
                        $"payload.mappings[{i}] must be a JSON object.",
                        "Each mapping entry must be an object with 'anchor' and 'field'.",
                        new { code = "invalid_mapping_entry", index = i }));
                }

                foreach (var kvp in obj)
                {
                    if (!AllowedMappingKeys.Contains(kvp.Key))
                    {
                        return (null, McpToolResults.Error(
                            $"Unknown key '{kvp.Key}' in payload.mappings[{i}].",
                            "Allowed mapping keys: anchor, field, relationship, repeat_group.",
                            new { code = "unknown_mapping_key", index = i, key = kvp.Key }));
                    }
                    if (kvp.Value == null || kvp.Value.GetValueKind() != JsonValueKind.String)
                    {
                        return (null, McpToolResults.Error(
                            $"payload.mappings[{i}].{kvp.Key} must be a non-null string.",
                            "Every mapping property must be a string.",
                            new { code = "invalid_mapping_property", index = i, key = kvp.Key }));
                    }
                }

                var anchor = obj["anchor"]?.GetValue<string>()?.Trim();
                var field = obj["field"]?.GetValue<string>()?.Trim().ToLowerInvariant();
                var relationship = obj["relationship"]?.GetValue<string>()?.Trim();
                var repeatGroup = obj["repeat_group"]?.GetValue<string>()?.Trim();

                if (string.IsNullOrWhiteSpace(anchor))
                {
                    return (null, McpToolResults.Error(
                        $"payload.mappings[{i}].anchor is required.",
                        "Pass the anchor ID returned by action='inspect' (e.g. 'W01').",
                        new { code = "missing_mapping_anchor", index = i }));
                }
                if (!seenAnchors.Add(anchor))
                {
                    return (null, McpToolResults.Error(
                        $"Duplicate anchor '{anchor}' in payload.mappings.",
                        "Each anchor can only be mapped once.",
                        new { code = "duplicate_mapping_anchor", anchor }));
                }
                if (string.IsNullOrWhiteSpace(field) || !LogicalNameRegex.IsMatch(field))
                {
                    return (null, McpToolResults.Error(
                        $"payload.mappings[{i}].field '{field ?? ""}' must be a valid column logical name.",
                        "Pass a Dataverse attribute logical name (e.g. 'name', 'telephone1').",
                        new { code = "invalid_mapping_field", index = i }));
                }
                if (relationship != null && relationship.Length == 0) relationship = null;
                if (repeatGroup != null && repeatGroup.Length == 0) repeatGroup = null;

                list.Add(new DocumentTemplateMapping(anchor, field, relationship, repeatGroup));
            }

            return (list.ToArray(), null);
        }
    }
}
