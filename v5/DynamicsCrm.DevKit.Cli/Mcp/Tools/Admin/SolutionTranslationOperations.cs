#nullable enable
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
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class SolutionTranslationOperations
    {
        internal static readonly string[] AllowedPayloadKeys =
        [
            "output_path", "file_path", "entity_name", "attribute_name", "option_value", "labels", "lcids"
        ];

        private static readonly HashSet<string> ProtectedSystemSolutions = new(StringComparer.OrdinalIgnoreCase)
        {
            "Default", "Active", "Basic", "System"
        };

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            string? entityName,
            McpPayload payload,
            Func<Task<string>> getWorkspaceFolder,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var normalizedAction = (action ?? "").Trim().ToLowerInvariant();
            if (normalizedAction is not ("export_translation" or "validate_translation" or "import_translation" or "update_labels"))
                return McpToolResults.Error(
                    $"Invalid translation action '{action?.Trim()}'.",
                    "Valid translation actions: 'export_translation', 'validate_translation', 'import_translation', 'update_labels'.");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return normalizedAction switch
                {
                    "export_translation" => await HandleExportTranslationAsync(conn, target, payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false),
                    "validate_translation" => await HandleValidateTranslationAsync(conn, target, payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false),
                    "import_translation" => await HandleImportTranslationAsync(conn, target, payload, getWorkspaceFolder, askUser, cancellationToken).ConfigureAwait(false),
                    _ => await HandleUpdateLabelsAsync(conn, target, entityName, payload, askUser, cancellationToken).ConfigureAwait(false)
                };
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload types and retry.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        // ── export_translation (L580.2) ─────────────────────────────────────────

        private static async Task<CallToolResult> HandleExportTranslationAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<Task<string>> getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var selector = target?.Trim();
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error(
                    "target (solution GUID, unique name, or display name) is required for export_translation.",
                    "Pass the unmanaged solution name in target.");

            var (solution, resolveError) = ResolveSolution(conn.OrgService, selector);
            if (resolveError != null)
                return resolveError;

            var uniqueName = solution!.GetAttributeValue<string>("uniquename") ?? "";
            if (ProtectedSystemSolutions.Contains(uniqueName))
                return McpToolResults.Error($"System solution '{uniqueName}' cannot be exported for translations via MCP.");
            if (solution.GetAttributeValue<bool>("ismanaged"))
                return McpToolResults.Error($"Solution '{uniqueName}' is managed and cannot be exported for translations.");

            var workspace = await ResolveWorkspaceAsync(getWorkspaceFolder).ConfigureAwait(false);
            var requestedOutput = payload.GetNullableString("output_path");
            string filePath;
            if (!string.IsNullOrWhiteSpace(requestedOutput))
            {
                var (resolvedPath, pathError) = ResolveWorkspacePath(workspace, requestedOutput, "payload.output_path");
                if (pathError != null)
                    return pathError;
                filePath = resolvedPath!;
            }
            else
            {
                var folder = Path.Combine(workspace, ".devkit", conn.EnvFolderName, "translations");
                var safeName = SanitizeFileName(uniqueName);
                var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                filePath = Path.Combine(folder, $"{safeName}_translations_{stamp}.zip");
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would export translations for unmanaged solution '{uniqueName}' to '{filePath}' (published=false).",
                    new
                    {
                        action = "export_translation",
                        status = "not_executed",
                        solutionId = solution.Id,
                        uniqueName,
                        outputPath = filePath,
                        published = false
                    });
            }

            cancellationToken.ThrowIfCancellationRequested();
            var response = (ExportTranslationResponse)conn.OrgService.Execute(new ExportTranslationRequest
            {
                SolutionName = uniqueName
            });
            var bytes = response.ExportTranslationFile ?? Array.Empty<byte>();
            if (bytes.Length == 0)
                return McpToolResults.Error($"Dataverse returned an empty translation archive for solution '{uniqueName}'.");

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(filePath, bytes, cancellationToken).ConfigureAwait(false);

            var inspection = InspectTranslationZip(bytes);
            var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

            return McpToolResults.Success(
                $"Exported translations for solution '{uniqueName}' ({bytes.Length:N0} bytes, {inspection.Lcids.Length} LCID(s), {inspection.LabelCount} label(s)) to '{filePath}'.",
                new
                {
                    action = "export_translation",
                    status = "exported",
                    solutionId = solution.Id,
                    uniqueName,
                    savedPath = filePath,
                    fileName = Path.GetFileName(filePath),
                    sizeBytes = bytes.Length,
                    sha256,
                    lcids = inspection.Lcids,
                    sheetCount = inspection.SheetCount,
                    componentCount = inspection.ComponentCount,
                    labelCount = inspection.LabelCount,
                    hasUnicode = inspection.HasUnicode,
                    published = false
                });
        }

        // ── validate_translation (L580.2) ───────────────────────────────────────

        private static async Task<CallToolResult> HandleValidateTranslationAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<Task<string>> getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var validation = await ValidateTranslationPackageAsync(conn, target, payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false);
            if (validation.PathOrReadError != null)
                return validation.PathOrReadError;

            var details = BuildValidationDetails("validate_translation", validation);
            if (!validation.IsValid)
            {
                return McpToolResults.Error(
                    $"Translation package validation failed with {validation.Errors.Count} error(s): {string.Join(" ", validation.Errors)}",
                    "Fix the reported package, solution, or language issues before importing.",
                    details);
            }

            return McpToolResults.Success(
                $"Translation package '{Path.GetFileName(validation.FilePath)}' is valid ({validation.Inspection!.Lcids.Length} LCID(s), {validation.Inspection.ComponentCount} component row(s), {validation.Inspection.LabelCount} label(s)).",
                details);
        }

        // ── import_translation (L580.2) ─────────────────────────────────────────

        private static async Task<CallToolResult> HandleImportTranslationAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<Task<string>> getWorkspaceFolder,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var validation = await ValidateTranslationPackageAsync(conn, target, payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false);
            if (validation.PathOrReadError != null)
                return validation.PathOrReadError;

            if (!validation.IsValid)
            {
                return McpToolResults.Error(
                    $"Translation import blocked by validation ({validation.Errors.Count} error(s)): {string.Join(" ", validation.Errors)}",
                    "Resolve all validation errors before retrying import_translation. No changes were made.",
                    BuildValidationDetails("import_translation", validation));
            }

            var zipBytes = validation.ZipBytes!;
            var inspection = validation.Inspection!;
            var sha256 = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
            var solutionSummary = validation.Solution == null ? null : FormatSolutionRef(validation.Solution);

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would import translation package '{Path.GetFileName(validation.FilePath)}' ({zipBytes.Length:N0} bytes, LCIDs: {string.Join(", ", inspection.Lcids)}, {inspection.ComponentCount} component row(s), {inspection.LabelCount} label(s); published=false).",
                    new
                    {
                        action = "import_translation",
                        status = "not_executed",
                        filePath = validation.FilePath,
                        sha256,
                        sizeBytes = zipBytes.Length,
                        lcids = inspection.Lcids,
                        provisionedLcids = validation.ProvisionedLcids,
                        sheetCount = inspection.SheetCount,
                        componentCount = inspection.ComponentCount,
                        labelCount = inspection.LabelCount,
                        hasUnicode = inspection.HasUnicode,
                        solution = solutionSummary,
                        published = false
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var solTag = validation.Solution != null ? $" for solution \"{validation.Solution.GetAttributeValue<string>("uniquename")}\"" : "";
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Import translation package \"{Path.GetFileName(validation.FilePath)}\"{solTag} into {envName}?\n" +
                $"LCIDs: {string.Join(", ", inspection.Lcids)} ({inspection.ComponentCount} component row(s), {inspection.LabelCount} label(s)).\n" +
                $"SHA-256: {sha256}\nChanges are NOT auto-published.",
                "confirmImportTranslation",
                "Yes, import translations",
                $"Import translations '{Path.GetFileName(validation.FilePath)}'",
                unavailableDetails: new { action = "import_translation", filePath = validation.FilePath, published = false },
                cancelledResult: new { action = "import_translation", status = "not_confirmed", filePath = validation.FilePath, published = false },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();
            var importJobId = Guid.NewGuid();
            var request = new ImportTranslationRequest
            {
                TranslationFile = zipBytes,
                ImportJobId = importJobId
            };
            DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, request);

            return McpToolResults.Success(
                $"Imported translation package '{Path.GetFileName(validation.FilePath)}' ({inspection.Lcids.Length} LCID(s), {inspection.LabelCount} label(s), importJobId={importJobId:D}). Changes are not published (published=false).",
                new
                {
                    action = "import_translation",
                    status = "imported",
                    importJobId,
                    filePath = validation.FilePath,
                    sha256,
                    sizeBytes = zipBytes.Length,
                    lcids = inspection.Lcids,
                    sheetCount = inspection.SheetCount,
                    componentCount = inspection.ComponentCount,
                    labelCount = inspection.LabelCount,
                    hasUnicode = inspection.HasUnicode,
                    solution = solutionSummary,
                    published = false,
                    nextStep = "Run manage_admin(resource='publish') when ready to publish the imported translations."
                });
        }

        // ── update_labels (L226.7 / L256.1 / L580.1) ────────────────────────────

        private static async Task<CallToolResult> HandleUpdateLabelsAsync(
            ConnectionBundle conn,
            string? target,
            string? entityName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var tableName = !string.IsNullOrWhiteSpace(entityName)
                ? entityName.Trim()
                : payload.GetString("entity_name").Trim();
            if (string.IsNullOrWhiteSpace(tableName))
                return McpToolResults.Error(
                    "entity_name (or payload.entity_name) is required for update_labels.",
                    "Pass entity_name='<table_logical_name>' and payload.labels={\"1066\": {\"display_name\": \"...\"}}.");

            var attrName = payload.GetString("attribute_name").Trim();
            var hasAttr = !string.IsNullOrEmpty(attrName);
            int? optionValue = payload.HasKey("option_value") ? payload.GetInt("option_value", 0) : null;

            if (optionValue.HasValue && !hasAttr)
                return McpToolResults.Error(
                    "payload.attribute_name is required when payload.option_value is specified.");

            var (patches, parseError) = ParseLabelPatches(payload);
            if (parseError != null)
                return parseError;

            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(target))
            {
                var (sol, solErr) = ResolveSolution(conn.OrgService, target.Trim());
                if (solErr != null)
                    return solErr;
                var uName = sol!.GetAttributeValue<string>("uniquename") ?? "";
                if (ProtectedSystemSolutions.Contains(uName))
                    return McpToolResults.Error($"System solution '{uName}' cannot be used as the target solution for update_labels.");
                if (sol.GetAttributeValue<bool>("ismanaged"))
                    return McpToolResults.Error($"Managed solution '{uName}' cannot be used as the target solution for update_labels.");
                solutionUniqueName = uName;
            }

            // Validate every requested LCID is enabled/provisioned in the target org (0 writes on failure).
            var provisioned = GetProvisionedLanguages(conn.OrgService);
            var provisionedSet = provisioned.ToHashSet();
            var disabledLcids = patches.Keys.Where(lcid => !provisionedSet.Contains(lcid)).OrderBy(x => x).ToArray();
            if (disabledLcids.Length > 0)
            {
                return McpToolResults.Error(
                    $"Language code(s) not enabled/provisioned in this environment: {string.Join(", ", disabledLcids)}.",
                    $"Enable the language(s) in Dataverse first or use only provisioned LCIDs: {string.Join(", ", provisioned.OrderBy(x => x))}.",
                    new
                    {
                        action = "update_labels",
                        status = "invalid_lcid",
                        disabledLcids,
                        provisionedLcids = provisioned.OrderBy(x => x).ToArray(),
                        published = false
                    });
            }

            // Retrieve existing metadata
            var retrieveResp = (RetrieveEntityResponse)conn.OrgService.Execute(new RetrieveEntityRequest
            {
                LogicalName = tableName,
                EntityFilters = hasAttr ? EntityFilters.Attributes : EntityFilters.Entity,
                RetrieveAsIfPublished = true
            });
            var metadata = retrieveResp?.EntityMetadata;
            if (metadata == null)
                return McpToolResults.Error($"Table '{tableName}' was not found.");

            var logicalEntity = string.IsNullOrWhiteSpace(metadata.LogicalName) ? tableName : metadata.LogicalName;
            var scope = !hasAttr ? "table" : (!optionValue.HasValue ? "attribute" : "option");

            AttributeMetadata? attr = null;
            OptionMetadata? option = null;
            bool isGlobalOptionSet = false;
            string? globalOptionSetName = null;
            bool isBooleanOption = false;

            Label? existingDisplay;
            Label? existingDescription;

            if (!hasAttr)
            {
                existingDisplay = metadata.DisplayName;
                existingDescription = metadata.Description;
            }
            else
            {
                attr = metadata.Attributes?.FirstOrDefault(a =>
                    string.Equals(a.LogicalName, attrName, StringComparison.OrdinalIgnoreCase));
                if (attr == null)
                    return McpToolResults.Error($"Column '{attrName}' was not found on table '{logicalEntity}'.");

                if (!optionValue.HasValue)
                {
                    existingDisplay = attr.DisplayName;
                    existingDescription = attr.Description;
                }
                else
                {
                    if (attr is EnumAttributeMetadata enumAttr && enumAttr.OptionSet?.Options != null)
                    {
                        isGlobalOptionSet = enumAttr.OptionSet.IsGlobal == true;
                        globalOptionSetName = isGlobalOptionSet ? enumAttr.OptionSet.Name : null;
                        option = enumAttr.OptionSet.Options.FirstOrDefault(o => o.Value == optionValue.Value);
                    }
                    else if (attr is BooleanAttributeMetadata boolAttr && boolAttr.OptionSet != null)
                    {
                        isBooleanOption = true;
                        option = optionValue.Value switch
                        {
                            1 => boolAttr.OptionSet.TrueOption,
                            0 => boolAttr.OptionSet.FalseOption,
                            _ => null
                        };
                    }
                    else
                    {
                        return McpToolResults.Error($"Column '{logicalEntity}.{attr.LogicalName}' does not have an option set.");
                    }

                    if (option == null)
                        return McpToolResults.Error($"Option value {optionValue.Value} was not found on '{logicalEntity}.{attr.LogicalName}'.");

                    existingDisplay = option.Label;
                    existingDescription = option.Description;
                }
            }

            // Merge ONLY the patched LCIDs, preserving all untouched LCIDs (including base language e.g. 1033).
            var diffs = new List<LabelDiffEntry>();
            var mergedDisplay = MergeLocalizedLabel(existingDisplay, patches, isDescription: false, diffs);
            var mergedDescription = MergeLocalizedLabel(existingDescription, patches, isDescription: true, diffs);

            var patchedLcids = patches.Keys.OrderBy(x => x).ToArray();
            var patchedSet = patchedLcids.ToHashSet();
            var preservedLcids = CollectLcids(existingDisplay, existingDescription)
                .Where(lcid => !patchedSet.Contains(lcid))
                .OrderBy(x => x)
                .ToArray();

            var changedDiffs = diffs.Where(d => d.Changed).ToList();
            var componentLabel = scope switch
            {
                "table" => logicalEntity,
                "attribute" => $"{logicalEntity}.{attr!.LogicalName}",
                _ => $"{logicalEntity}.{attr!.LogicalName}[option={optionValue!.Value}]"
            };

            if (changedDiffs.Count == 0)
            {
                return McpToolResults.Success(
                    $"Labels for '{componentLabel}' already match the requested values.",
                    new
                    {
                        action = "update_labels",
                        status = "no_changes",
                        scope,
                        entityName = logicalEntity,
                        attributeName = attr?.LogicalName,
                        optionValue,
                        solutionUniqueName,
                        patchedLcids,
                        preservedLcids,
                        diffs,
                        published = false
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would update {changedDiffs.Count} label(s) on '{componentLabel}' for LCID(s) {string.Join(", ", patchedLcids)} while preserving LCID(s) [{string.Join(", ", preservedLcids)}] (published=false).",
                    new
                    {
                        action = "update_labels",
                        status = "not_executed",
                        scope,
                        entityName = logicalEntity,
                        attributeName = attr?.LogicalName,
                        optionValue,
                        solutionUniqueName,
                        patchedLcids,
                        preservedLcids,
                        diffs,
                        published = false
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var envName = string.IsNullOrWhiteSpace(conn.EnvFolderName) ? "default" : conn.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                conn.Context.BypassElicitation,
                $"Update {changedDiffs.Count} localized label(s) on \"{componentLabel}\" in {envName}?\n" +
                $"Patched LCIDs: {string.Join(", ", patchedLcids)} | Preserved LCIDs: {(preservedLcids.Length > 0 ? string.Join(", ", preservedLcids) : "(none)")}.\n" +
                "Changes are NOT auto-published.",
                "confirmUpdateLabels",
                "Yes, update labels",
                $"Update labels on '{componentLabel}'",
                unavailableDetails: new { action = "update_labels", scope, entityName = logicalEntity, attributeName = attr?.LogicalName, optionValue, published = false },
                cancelledResult: new { action = "update_labels", status = "not_confirmed", scope, entityName = logicalEntity, attributeName = attr?.LogicalName, optionValue, published = false },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            if (!hasAttr)
            {
                var entityUpdate = new EntityMetadata
                {
                    LogicalName = logicalEntity,
                    DisplayName = mergedDisplay,
                    Description = mergedDescription
                };
                var req = new UpdateEntityRequest
                {
                    Entity = entityUpdate,
                    MergeLabels = true
                };
                if (!string.IsNullOrWhiteSpace(solutionUniqueName))
                    req.SolutionUniqueName = solutionUniqueName;
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, req);
            }
            else if (!optionValue.HasValue)
            {
                attr!.DisplayName = mergedDisplay;
                attr.Description = mergedDescription;
                var req = new UpdateAttributeRequest
                {
                    EntityName = logicalEntity,
                    Attribute = attr,
                    MergeLabels = true
                };
                if (!string.IsNullOrWhiteSpace(solutionUniqueName))
                    req.SolutionUniqueName = solutionUniqueName;
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, req);
            }
            else if (isBooleanOption)
            {
                option!.Label = mergedDisplay;
                option.Description = mergedDescription;
                var req = new UpdateAttributeRequest
                {
                    EntityName = logicalEntity,
                    Attribute = attr!,
                    MergeLabels = true
                };
                if (!string.IsNullOrWhiteSpace(solutionUniqueName))
                    req.SolutionUniqueName = solutionUniqueName;
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, req);
            }
            else
            {
                var req = new UpdateOptionValueRequest
                {
                    EntityLogicalName = isGlobalOptionSet ? null : logicalEntity,
                    AttributeLogicalName = isGlobalOptionSet ? null : attr!.LogicalName,
                    OptionSetName = isGlobalOptionSet ? globalOptionSetName : null,
                    Value = optionValue.Value,
                    Label = mergedDisplay,
                    Description = mergedDescription,
                    MergeLabels = true
                };
                if (!string.IsNullOrWhiteSpace(solutionUniqueName))
                    req.SolutionUniqueName = solutionUniqueName;
                DataverseMutationExecutor.Execute(conn.Context, conn.OrgService, req);
            }

            return McpToolResults.Success(
                $"Updated {changedDiffs.Count} localized label(s) on '{componentLabel}' (LCIDs: {string.Join(", ", patchedLcids)}; preserved: [{string.Join(", ", preservedLcids)}]; published=false).",
                new
                {
                    action = "update_labels",
                    status = "updated",
                    scope,
                    entityName = logicalEntity,
                    attributeName = attr?.LogicalName,
                    optionValue,
                    solutionUniqueName,
                    patchedLcids,
                    preservedLcids,
                    diffs,
                    published = false,
                    nextStep = "Run manage_admin(resource='publish') when ready to publish the label changes."
                });
        }

        // ── Validation & ZIP Inspection Helpers ─────────────────────────────────

        private sealed record LabelPatch(string? DisplayName, string? Description);

        private sealed record LabelDiffEntry(int Lcid, string Field, string? Before, string? After, bool Changed);

        internal sealed record TranslationZipInspection(
            bool IsValidArchive,
            bool HasContentTypes,
            bool HasCrmTranslations,
            int[] Lcids,
            int SheetCount,
            int ComponentCount,
            int LabelCount,
            bool HasUnicode,
            bool HasReplacementChar,
            string? PackageSolutionUniqueName,
            List<string> Errors,
            List<string> Warnings);

        private sealed record TranslationValidationResult(
            CallToolResult? PathOrReadError,
            string FilePath,
            byte[]? ZipBytes,
            TranslationZipInspection? Inspection,
            Entity? Solution,
            int[] ProvisionedLcids,
            int[] DisabledLcids,
            List<string> Errors,
            List<string> Warnings)
        {
            public bool IsValid => PathOrReadError == null && Errors.Count == 0;
        }

        private static async Task<TranslationValidationResult> ValidateTranslationPackageAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<Task<string>> getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var rawPath = payload.GetNullableString("file_path");
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return new TranslationValidationResult(
                    McpToolResults.Error("payload.file_path (.zip translation package path) is required."),
                    "", null, null, null, [], [], [], []);
            }

            var workspace = await ResolveWorkspaceAsync(getWorkspaceFolder).ConfigureAwait(false);
            var (resolvedPath, pathError) = ResolveWorkspacePath(workspace, rawPath, "payload.file_path");
            if (pathError != null)
                return new TranslationValidationResult(pathError, rawPath, null, null, null, [], [], [], []);

            if (!File.Exists(resolvedPath!))
            {
                return new TranslationValidationResult(
                    McpToolResults.Error($"Translation package file not found: '{resolvedPath}'."),
                    resolvedPath!, null, null, null, [], [], [], []);
            }

            var zipBytes = await File.ReadAllBytesAsync(resolvedPath!, cancellationToken).ConfigureAwait(false);
            var inspection = InspectTranslationZip(zipBytes);
            var errors = new List<string>(inspection.Errors);
            var warnings = new List<string>(inspection.Warnings);

            Entity? resolvedSolution = null;
            if (!string.IsNullOrWhiteSpace(target))
            {
                var (sol, solErr) = ResolveSolution(conn.OrgService, target.Trim());
                if (solErr != null)
                {
                    errors.Add($"Target solution '{target.Trim()}' was not found in Dataverse.");
                }
                else
                {
                    resolvedSolution = sol;
                    var resolvedUniqueName = sol!.GetAttributeValue<string>("uniquename") ?? "";
                    if (!string.IsNullOrWhiteSpace(inspection.PackageSolutionUniqueName) &&
                        !string.Equals(inspection.PackageSolutionUniqueName, resolvedUniqueName, StringComparison.OrdinalIgnoreCase))
                    {
                        errors.Add($"Translation package belongs to solution '{inspection.PackageSolutionUniqueName}', which does not match target solution '{resolvedUniqueName}'.");
                    }
                }
            }

            var provisioned = GetProvisionedLanguages(conn.OrgService);
            var provisionedSet = provisioned.ToHashSet();
            var disabledLcids = inspection.Lcids.Where(lcid => !provisionedSet.Contains(lcid)).OrderBy(x => x).ToArray();
            if (disabledLcids.Length > 0)
            {
                errors.Add($"Translation package contains disabled/unprovisioned LCID(s): {string.Join(", ", disabledLcids)}.");
            }

            return new TranslationValidationResult(
                null,
                resolvedPath!,
                zipBytes,
                inspection,
                resolvedSolution,
                provisioned.OrderBy(x => x).ToArray(),
                disabledLcids,
                errors,
                warnings);
        }

        private static object BuildValidationDetails(string action, TranslationValidationResult v) => new
        {
            action,
            status = v.IsValid ? "valid" : "invalid",
            isValid = v.IsValid,
            filePath = v.FilePath,
            hasContentTypes = v.Inspection?.HasContentTypes ?? false,
            hasCrmTranslations = v.Inspection?.HasCrmTranslations ?? false,
            lcids = v.Inspection?.Lcids ?? [],
            provisionedLcids = v.ProvisionedLcids,
            disabledLcids = v.DisabledLcids,
            sheetCount = v.Inspection?.SheetCount ?? 0,
            componentCount = v.Inspection?.ComponentCount ?? 0,
            labelCount = v.Inspection?.LabelCount ?? 0,
            hasUnicode = v.Inspection?.HasUnicode ?? false,
            packageSolutionUniqueName = v.Inspection?.PackageSolutionUniqueName,
            solution = v.Solution == null ? null : FormatSolutionRef(v.Solution),
            errors = v.Errors,
            warnings = v.Warnings,
            published = false
        };

        internal static TranslationZipInspection InspectTranslationZip(byte[] zipBytes)
        {
            var errors = new List<string>();
            var warnings = new List<string>();
            if (zipBytes == null || zipBytes.Length == 0)
            {
                errors.Add("Translation .zip file is empty.");
                return new TranslationZipInspection(false, false, false, [], 0, 0, 0, false, false, null, errors, warnings);
            }

            try
            {
                using var ms = new MemoryStream(zipBytes, writable: false);
                using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

                var contentTypesEntry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.FullName, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase));
                var translationsEntry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.FullName, "CrmTranslations.xml", StringComparison.OrdinalIgnoreCase));

                var hasContentTypes = contentTypesEntry != null;
                var hasCrmTranslations = translationsEntry != null;

                if (!hasContentTypes)
                    errors.Add("Translation archive is missing '[Content_Types].xml'.");
                if (!hasCrmTranslations)
                    errors.Add("Translation archive is missing 'CrmTranslations.xml'.");

                if (hasContentTypes)
                {
                    try
                    {
                        using var ctStream = contentTypesEntry!.Open();
                        using var ctReader = XmlReader.Create(ctStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                        XDocument.Load(ctReader);
                    }
                    catch (Exception ex) when (ex is XmlException or InvalidDataException)
                    {
                        errors.Add($"'[Content_Types].xml' is not well-formed XML: {ex.Message}");
                    }
                }

                var lcids = new SortedSet<int>();
                var sheetCount = 0;
                var componentCount = 0;
                var labelCount = 0;
                var hasUnicode = false;
                var hasReplacementChar = false;
                string? packageSolutionUniqueName = null;

                if (hasCrmTranslations)
                {
                    XDocument doc;
                    try
                    {
                        using var trStream = translationsEntry!.Open();
                        using var trReader = XmlReader.Create(trStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 64 * 1024 * 1024 });
                        doc = XDocument.Load(trReader);
                    }
                    catch (Exception ex) when (ex is XmlException or InvalidDataException)
                    {
                        errors.Add($"'CrmTranslations.xml' is not well-formed XML: {ex.Message}");
                        return new TranslationZipInspection(true, hasContentTypes, hasCrmTranslations, [], 0, 0, 0, false, false, null, errors, warnings);
                    }

                    // Optional root attribute for solution metadata
                    var rootSolAttr = doc.Root?.Attributes().FirstOrDefault(a =>
                        string.Equals(a.Name.LocalName, "SolutionName", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a.Name.LocalName, "SolutionUniqueName", StringComparison.OrdinalIgnoreCase));
                    if (!string.IsNullOrWhiteSpace(rootSolAttr?.Value))
                        packageSolutionUniqueName = rootSolAttr.Value.Trim();

                    var worksheets = doc.Descendants().Where(e => e.Name.LocalName == "Worksheet").ToList();
                    sheetCount = worksheets.Count;
                    if (sheetCount == 0)
                        errors.Add("'CrmTranslations.xml' contains no <Worksheet> elements.");

                    foreach (var ws in worksheets)
                    {
                        var wsName = ws.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")?.Value?.Trim() ?? "";
                        var rows = ws.Descendants().Where(e => e.Name.LocalName == "Row").ToList();
                        if (rows.Count == 0) continue;

                        if (string.Equals(wsName, "Information", StringComparison.OrdinalIgnoreCase))
                        {
                            foreach (var infoRow in rows)
                            {
                                var cells = ReadRowCells(infoRow);
                                if (cells.Count >= 2 &&
                                    (cells[0].Contains("UniqueName", StringComparison.OrdinalIgnoreCase) ||
                                     cells[0].Equals("Solution", StringComparison.OrdinalIgnoreCase) ||
                                     cells[0].Equals("SolutionName", StringComparison.OrdinalIgnoreCase)) &&
                                    !string.IsNullOrWhiteSpace(cells[1]))
                                {
                                    packageSolutionUniqueName ??= cells[1].Trim();
                                }
                            }
                            continue;
                        }

                        var headerCells = ReadRowCells(rows[0]);
                        var lcidColumnMap = new Dictionary<int, int>();
                        for (var colIdx = 0; colIdx < headerCells.Count; colIdx++)
                        {
                            var h = headerCells[colIdx].Trim();
                            if (int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out var lcid) && lcid >= 1000)
                            {
                                lcidColumnMap[colIdx] = lcid;
                                lcids.Add(lcid);
                            }
                        }

                        if (lcidColumnMap.Count == 0) continue;

                        for (var r = 1; r < rows.Count; r++)
                        {
                            var cells = ReadRowCells(rows[r]);
                            if (cells.All(string.IsNullOrWhiteSpace)) continue;
                            componentCount++;

                            foreach (var kv in lcidColumnMap)
                            {
                                if (kv.Key < cells.Count)
                                {
                                    var val = cells[kv.Key];
                                    if (!string.IsNullOrEmpty(val))
                                    {
                                        labelCount++;
                                        if (val.Any(ch => ch > 127))
                                            hasUnicode = true;
                                        if (val.Contains('\uFFFD'))
                                            hasReplacementChar = true;
                                    }
                                }
                            }
                        }
                    }

                    if (lcids.Count == 0)
                        errors.Add("'CrmTranslations.xml' does not contain any valid LCID language columns.");
                    if (hasReplacementChar)
                        warnings.Add("'CrmTranslations.xml' contains Unicode replacement characters (U+FFFD), which may indicate encoding corruption.");
                }

                return new TranslationZipInspection(
                    true, hasContentTypes, hasCrmTranslations, lcids.ToArray(),
                    sheetCount, componentCount, labelCount, hasUnicode, hasReplacementChar,
                    packageSolutionUniqueName, errors, warnings);
            }
            catch (InvalidDataException ex)
            {
                errors.Add($"Corrupt or invalid .zip archive: {ex.Message}");
                return new TranslationZipInspection(false, false, false, [], 0, 0, 0, false, false, null, errors, warnings);
            }
        }

        private static List<string> ReadRowCells(XElement row)
        {
            var values = new List<string>();
            var colIndex = 0;
            foreach (var cell in row.Elements().Where(e => e.Name.LocalName == "Cell"))
            {
                var indexAttr = cell.Attributes().FirstOrDefault(a => a.Name.LocalName == "Index")?.Value;
                if (int.TryParse(indexAttr, NumberStyles.None, CultureInfo.InvariantCulture, out var explicitIndex) && explicitIndex > 0)
                {
                    var targetIdx = explicitIndex - 1;
                    while (colIndex < targetIdx)
                    {
                        values.Add("");
                        colIndex++;
                    }
                }

                var data = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "Data");
                values.Add(data?.Value ?? cell.Value ?? "");
                colIndex++;
            }
            return values;
        }

        // ── Label Merge & Parsing Helpers ───────────────────────────────────────

        private static (Dictionary<int, LabelPatch> Patches, CallToolResult? Error) ParseLabelPatches(McpPayload payload)
        {
            var result = new Dictionary<int, LabelPatch>();
            if (!payload.TryGetNode("labels", out var labelsNode) || labelsNode is not JsonObject obj || obj.Count == 0)
            {
                return (result, McpToolResults.Error(
                    "payload.labels must be a non-empty JSON object mapping LCID strings (e.g. \"1066\") to label values.",
                    "Example: {\"1066\": {\"display_name\": \"Tài khoản\", \"description\": \"Mô tả\"}} or {\"1066\": \"Tài khoản\"}."));
            }

            foreach (var kv in obj)
            {
                if (!int.TryParse(kv.Key.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var lcid) || lcid <= 0)
                    return (result, McpToolResults.Error($"Invalid LCID key '{kv.Key}' in payload.labels. Keys must be positive integer LCIDs (e.g. '1033', '1066')."));

                if (kv.Value is JsonValue strVal && strVal.TryGetValue<string>(out var directLabel))
                {
                    result[lcid] = new LabelPatch(directLabel, null);
                }
                else if (kv.Value is JsonObject subObj)
                {
                    string? disp = null;
                    string? desc = null;
                    foreach (var sub in subObj)
                    {
                        var norm = McpPayload.NormalizeKey(sub.Key);
                        if (norm is "displayname" or "label")
                            disp = sub.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : sub.Value?.ToJsonString();
                        else if (norm == "description")
                            desc = sub.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s : sub.Value?.ToJsonString();
                        else
                            return (result, McpToolResults.Error($"Unknown property '{sub.Key}' in payload.labels['{kv.Key}']. Allowed: 'display_name', 'description'."));
                    }
                    if (disp == null && desc == null)
                        return (result, McpToolResults.Error($"payload.labels['{kv.Key}'] must specify at least 'display_name' or 'description'."));
                    result[lcid] = new LabelPatch(disp, desc);
                }
                else
                {
                    return (result, McpToolResults.Error($"payload.labels['{kv.Key}'] must be a string or an object with 'display_name'/'description'."));
                }
            }

            return (result, null);
        }

        private static Label MergeLocalizedLabel(
            Label? existing,
            Dictionary<int, LabelPatch> patches,
            bool isDescription,
            List<LabelDiffEntry> diffs)
        {
            var merged = new Label();
            var byLcid = new Dictionary<int, LocalizedLabel>();

            if (existing?.LocalizedLabels != null)
            {
                foreach (var loc in existing.LocalizedLabels)
                {
                    if (loc == null) continue;
                    byLcid[loc.LanguageCode] = new LocalizedLabel(loc.Label, loc.LanguageCode);
                }
            }

            var fieldName = isDescription ? "description" : "display_name";
            foreach (var kv in patches.OrderBy(x => x.Key))
            {
                var newVal = isDescription ? kv.Value.Description : kv.Value.DisplayName;
                if (newVal == null) continue;

                byLcid.TryGetValue(kv.Key, out var beforeLoc);
                var beforeText = beforeLoc?.Label;
                var changed = !string.Equals(beforeText, newVal, StringComparison.Ordinal);
                diffs.Add(new LabelDiffEntry(kv.Key, fieldName, beforeText, newVal, changed));
                byLcid[kv.Key] = new LocalizedLabel(newVal, kv.Key);
            }

            foreach (var loc in byLcid.OrderBy(x => x.Key).Select(x => x.Value))
                merged.LocalizedLabels.Add(loc);

            if (existing?.UserLocalizedLabel != null)
            {
                var userLcid = existing.UserLocalizedLabel.LanguageCode;
                merged.UserLocalizedLabel = byLcid.TryGetValue(userLcid, out var updatedUser)
                    ? new LocalizedLabel(updatedUser.Label, updatedUser.LanguageCode)
                    : new LocalizedLabel(existing.UserLocalizedLabel.Label, userLcid);
            }

            return merged;
        }

        private static IEnumerable<int> CollectLcids(params Label?[] labels)
        {
            var set = new HashSet<int>();
            foreach (var label in labels)
            {
                if (label?.LocalizedLabels == null) continue;
                foreach (var loc in label.LocalizedLabels)
                {
                    if (loc != null) set.Add(loc.LanguageCode);
                }
            }
            return set;
        }

        // ── Dataverse & Workspace Helpers ───────────────────────────────────────

        private static int[] GetProvisionedLanguages(IOrganizationService orgService)
        {
            var resp = (RetrieveProvisionedLanguagesResponse)orgService.Execute(new RetrieveProvisionedLanguagesRequest());
            return resp?.RetrieveProvisionedLanguages ?? [];
        }

        private static (Entity? Solution, CallToolResult? Error) ResolveSolution(IOrganizationService orgService, string selector)
        {
            var trimmed = selector.Trim();
            var cols = new ColumnSet("solutionid", "uniquename", "friendlyname", "version", "ismanaged");

            if (Guid.TryParse(trimmed, out var guid) && guid != Guid.Empty)
            {
                try
                {
                    var entity = orgService.Retrieve("solution", guid, cols);
                    return (entity, null);
                }
                catch
                {
                    return (null, McpToolResults.Error($"Solution '{guid:D}' was not found.",
                        "Call manage_admin(resource='solution', action='list') to discover available solutions."));
                }
            }

            var query = new QueryExpression("solution")
            {
                ColumnSet = cols,
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("isvisible", ConditionOperator.Equal, true) }
                }
            };
            var all = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            var exactUnique = all.Where(s => string.Equals(s.GetAttributeValue<string>("uniquename"), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactUnique.Count == 1) return (exactUnique[0], null);

            var exactFriendly = all.Where(s => string.Equals(s.GetAttributeValue<string>("friendlyname"), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactFriendly.Count == 1) return (exactFriendly[0], null);

            var matches = exactUnique.Count > 1 ? exactUnique : exactFriendly;
            if (matches.Count > 1)
                return (null, McpToolResults.Error($"Multiple solutions match '{trimmed}'. Specify the solution GUID or unique name."));

            return (null, McpToolResults.Error($"Solution '{trimmed}' was not found.",
                "Call manage_admin(resource='solution', action='list') to discover available solutions."));
        }

        private static object FormatSolutionRef(Entity solution) => new
        {
            solutionId = solution.Id,
            uniqueName = solution.GetAttributeValue<string>("uniquename"),
            displayName = solution.GetAttributeValue<string>("friendlyname"),
            version = solution.GetAttributeValue<string>("version"),
            isManaged = solution.GetAttributeValue<bool>("ismanaged")
        };

        private static async Task<string> ResolveWorkspaceAsync(Func<Task<string>> getWorkspaceFolder)
        {
            var workspace = getWorkspaceFolder != null ? await getWorkspaceFolder().ConfigureAwait(false) : null;
            if (string.IsNullOrWhiteSpace(workspace))
                workspace = WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());
            return Path.GetFullPath(workspace);
        }

        private static (string? ResolvedPath, CallToolResult? Error) ResolveWorkspacePath(string workspace, string requestedPath, string paramName)
        {
            var fullWorkspace = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var trimmed = requestedPath.Trim();
            string candidate;
            try
            {
                candidate = Path.IsPathRooted(trimmed)
                    ? Path.GetFullPath(trimmed)
                    : Path.GetFullPath(Path.Combine(fullWorkspace, trimmed));
            }
            catch (Exception ex)
            {
                return (null, McpToolResults.Error($"Invalid path in {paramName}: {ex.Message}"));
            }

            var workspaceWithSep = fullWorkspace + Path.DirectorySeparatorChar;
            var isInside = string.Equals(candidate, fullWorkspace, StringComparison.OrdinalIgnoreCase) ||
                           candidate.StartsWith(workspaceWithSep, StringComparison.OrdinalIgnoreCase);
            if (!isInside)
            {
                return (null, McpToolResults.Error(
                    $"{paramName} must stay strictly inside the active workspace directory (path traversal is blocked).",
                    $"Workspace root: '{fullWorkspace}'."));
            }

            return (candidate, null);
        }

        private static string SanitizeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        }
    }
}
