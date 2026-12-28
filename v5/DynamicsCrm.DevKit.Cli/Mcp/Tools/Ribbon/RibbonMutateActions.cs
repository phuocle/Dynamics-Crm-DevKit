using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml.Linq;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public partial class ManageRibbonTool
    {
        // ── Action: update (from raw ribbonxml patch) ────────────────────

        private CallToolResult UpdateRibbon(string entityName, string ribbonxml)
        {
            // Step 1: Resolve ribbonxml input (file path or inline)
            var resolvedXml = ResolveRibbonXmlInput(ribbonxml);
            if (resolvedXml == null)
                return Error(
                    "RibbonXml file not found.",
                    $"Path: {ribbonxml}. Provide a valid RibbonDiffXml file path or inline XML via manage_commanding(resource='ribbon', action='update').");
            var targetDoc = ParseRibbonDiffXml(resolvedXml);

            // Step 2: Preserve existing RibbonDiffXml nodes that are not present in the supplied XML.
            // Raw ribbonxml updates are treated as patches so adding one button cannot delete siblings.
            var reporter = _options.DryRun ? McpProgressReporter.None : McpProgressContext.Current;
            reporter.Report(1, 5, $"Exporting existing ribbon for '{entityName}'...", force: true);
            var existingXml = ReadExistingRibbonDiffXml(entityName, reporter, step: 1, totalSteps: 5);
            var existingDoc = XDocument.Parse(existingXml);

            var existingLegacyOrKeys = RibbonValidation.CollectLegacySingleBranchOrRuleKeys(existingDoc);
            var existingLegacySnapshots = RibbonValidation.SnapshotRuleElementsByKey(existingDoc, existingLegacyOrKeys);

            reporter.Report(2, 5, $"Merging ribbon XML patch for '{entityName}'...", force: true);
            RibbonXmlHelpers.PreserveMissingRibbonDiffElements(targetDoc, existingDoc);
            resolvedXml = targetDoc.ToString(SaveOptions.None);

            var unchangedLegacyOrKeys = RibbonValidation.FilterUnchangedLegacyRuleKeys(targetDoc, existingLegacySnapshots);
            var (semanticErrors, _) = RibbonValidation.ValidateRibbonSemantics(
                resolvedXml,
                preservedLegacySingleBranchOrRuleKeys: unchangedLegacyOrKeys,
                isApplicationRibbon: RibbonXmlHelpers.IsApplicationRibbon(entityName));
            if (semanticErrors.Count > 0)
                return Error($"RibbonDiffXml failed pre-publish semantic validation:\n{string.Join("\n", semanticErrors)}",
                    "Fix the invalid rule, action, or parameter reported above and retry.");

            // Step 3: Build solution ZIP from template
            if (_options.DryRun)
                return DryRun($"Would UPDATE ribbon for entity '{entityName}'.", new ManageRibbonResult
                {
                    Action = "update",
                    EntityName = entityName,
                    Status = "not_executed",
                    Published = false
                });

            // Backup current ribbon only when actually mutating (a genuine fetch failure bubbles to the entry-point catch)
            reporter.Report(3, 5, $"Backing up current ribbon for '{entityName}'...", force: true);
            var backupPath = BackupCurrentRibbon(entityName, "update");

            // Step 5: Import solution. Execute returns only after Dataverse finishes the import request.
            reporter.Report(4, 5, $"Importing updated ribbon solution for '{entityName}'...", force: true);
            var solutionZip = BuildSolutionZip(entityName, targetDoc.Root);
            using (reporter.StartHeartbeat($"Importing ribbon solution for '{entityName}'", 4, 5))
            {
                ImportAndCleanupTempRibbonSolution(solutionZip);
            }

            // Step 6: Publish immediately after import completes (unless publish=false).
            var functionSignatures = BuildFunctionSignatures(resolvedXml);
            if (PublishHelper.IsPublishSuppressed)
                return BuildSkippedPublishUpdateResult(entityName, backupPath, functionSignatures, opsCount: null, summaries: null, xsdWarnings: null);

            reporter.Report(5, 5, $"Starting asynchronous PublishAll for '{entityName}' ribbon...", force: true);
            var asyncJobId = PublishHelper.PublishAllAsync(_context, _orgService);

            // Step 7: Return result
            return BuildUpdateResult(entityName, backupPath, asyncJobId, functionSignatures,
                opsCount: null, summaries: null, xsdWarnings: null);
        }

        // ── Action: update (from operations) ────────────────────────────

        private CallToolResult UpdateRibbonFromOperations(string entityName, string operationsJson)
        {
            // Step 1: Validate entity
            var validation = new RibbonValidation(_orgService);
            var entityError = validation.ValidateEntityExists(entityName);
            if (entityError != null)
                return Error(entityError, "Use inspect_metadata(resource='tables') to find valid entity names.");

            // Step 2: Parse operations JSON (invalid JSON returns a friendly error instead of an exception)
            List<JsonElement> ops;
            try
            {
                ops = JsonSerializer.Deserialize<List<JsonElement>>(operationsJson);
            }
            catch (JsonException)
            {
                return Error(
                    "Invalid 'operations' JSON: expected a JSON array of ribbon operations.",
                    "Provide a JSON array of ribbon operations, e.g. " +
                    "[{\"action\":\"add_button\",\"surface\":\"form\",\"label\":\"My Button\",...}]");
            }
            if (ops == null || ops.Count == 0)
                return Error("operations must be a non-empty JSON array.",
                    "Provide a JSON array with at least one ribbon operation, e.g. " +
                    "[{\"action\":\"add_button\",\"surface\":\"form\",\"label\":\"My Button\",...}]");

            var (normalizedOps, nameResolutionErrors) = NormalizeOperationWebResources(ops);
            if (nameResolutionErrors.Count > 0)
                return Error(
                    FormatOperationNameResolutionErrors(nameResolutionErrors),
                    "Display Name contains is resolved first, then logical/unique/schema contains. Use a more specific web resource name when matches are ambiguous.");
            ops = normalizedOps;

            var reporter = _options.DryRun ? McpProgressReporter.None : McpProgressContext.Current;
            reporter.Report(1, 6, $"Validated {ops.Count} ribbon operation(s) for '{entityName}'. Exporting existing ribbon...", force: true);

            // Step 3: Fetch existing RibbonDiffXml (read-only layer in dry-run, solution export when mutating)
            var existingXml = ReadExistingRibbonDiffXml(entityName, reporter, step: 2, totalSteps: 6);

            // Step 4: Parse existing XML
            reporter.Report(3, 6, $"Applying {ops.Count} ribbon operation(s) and validating XSD for '{entityName}'...", force: true);
            var ribbonDoc = XDocument.Parse(existingXml);
            var existingLegacyOrKeys = RibbonValidation.CollectLegacySingleBranchOrRuleKeys(ribbonDoc);
            var existingLegacySnapshots = RibbonValidation.SnapshotRuleElementsByKey(ribbonDoc, existingLegacyOrKeys);

            // Step 5: Execute operations via helper classes
            var lcid = McpHelper.GetBaseLanguageCode(_orgService);
            var btnOps = new RibbonButtonOperations(validation, lcid);
            var flyoutOps = new RibbonFlyoutOperations(validation, lcid);
            var structOps = new RibbonStructureOperations(validation, lcid);

            var summaries = new List<string>();
            var existingButtonCount = RibbonXmlHelpers.CountExistingButtons(ribbonDoc);

            foreach (var op in ops)
            {
                if (!op.TryGetProperty("action", out var actionProp))
                    return Error("Each operation must have an 'action' field.",
                        "Add \"action\":\"<operation>\". Valid: add_button, update_button, hide_button, show_button, uncustomise_button, " +
                        "add_oob_enable_rule, remove_oob_enable_rule, " +
                        "add_split_button, update_split_button, add_flyout_static, update_flyout_static, add_flyout_dynamic, update_flyout_dynamic, hide_flyout_item, show_flyout_item, " +
                        "add_tab, update_tab, remove_tab, add_group, update_group, remove_group, set_scaling, add_tab_display_rule, set_tab_display_rule, remove_tab_display_rule.");

                var opAction = actionProp.GetString()?.Trim().ToLowerInvariant();
                (string error, string hint, string summary) result = opAction switch
                {
                    "add_button"              => btnOps.ExecuteAddButton(ribbonDoc, entityName, op),
                    "update_button"           => btnOps.ExecuteUpdateButton(ribbonDoc, entityName, op),
                    "hide_button"             => btnOps.ExecuteHideButton(ribbonDoc, entityName, op),
                    "show_button"             => btnOps.ExecuteShowButton(ribbonDoc, entityName, op),
                    "uncustomise_button"      => btnOps.ExecuteUncustomiseButton(ribbonDoc, entityName, op),
                    "add_oob_enable_rule"     => btnOps.ExecuteAddOobEnableRule(ribbonDoc, entityName, op),
                    "remove_oob_enable_rule"  => btnOps.ExecuteRemoveOobEnableRule(ribbonDoc, entityName, op),
                    "add_split_button"        => flyoutOps.ExecuteAddSplitButton(ribbonDoc, entityName, op),
                    "update_split_button"     => flyoutOps.ExecuteUpdateSplitButton(ribbonDoc, entityName, op),
                    "add_flyout_static"       => flyoutOps.ExecuteAddFlyoutStatic(ribbonDoc, entityName, op),
                    "update_flyout_static"    => flyoutOps.ExecuteUpdateFlyoutStatic(ribbonDoc, entityName, op),
                    "add_flyout_dynamic"      => flyoutOps.ExecuteAddFlyoutDynamic(ribbonDoc, entityName, op),
                    "update_flyout_dynamic"   => flyoutOps.ExecuteUpdateFlyoutDynamic(ribbonDoc, entityName, op),
                    "hide_flyout_item"        => flyoutOps.ExecuteHideFlyoutItem(ribbonDoc, entityName, op),
                    "show_flyout_item"        => flyoutOps.ExecuteShowFlyoutItem(ribbonDoc, entityName, op),
                    "add_tab"                 => structOps.ExecuteAddTab(ribbonDoc, entityName, op),
                    "update_tab"              => structOps.ExecuteUpdateTab(ribbonDoc, entityName, op),
                    "remove_tab"              => structOps.ExecuteRemoveTab(ribbonDoc, entityName, op),
                    "add_group"               => structOps.ExecuteAddGroup(ribbonDoc, entityName, op),
                    "update_group"            => structOps.ExecuteUpdateGroup(ribbonDoc, entityName, op),
                    "remove_group"            => structOps.ExecuteRemoveGroup(ribbonDoc, entityName, op),
                    "set_scaling"             => structOps.ExecuteSetScaling(ribbonDoc, entityName, op),
                    "add_tab_display_rule"    => structOps.ExecuteAddTabDisplayRule(ribbonDoc, entityName, op),
                    "set_tab_display_rule"    => structOps.ExecuteSetTabDisplayRule(ribbonDoc, entityName, op),
                    "remove_tab_display_rule" => structOps.ExecuteRemoveTabDisplayRule(ribbonDoc, entityName, op),
                    _ => ($"Unknown action '{opAction}'.",
                          "Valid: add_button, update_button, hide_button, show_button, uncustomise_button, " +
                          "add_oob_enable_rule, remove_oob_enable_rule, " +
                          "add_split_button, update_split_button, add_flyout_static, " +
                          "update_flyout_static, add_flyout_dynamic, update_flyout_dynamic, hide_flyout_item, show_flyout_item, " +
                          "add_tab, update_tab, remove_tab, add_group, update_group, remove_group, set_scaling, add_tab_display_rule, set_tab_display_rule, remove_tab_display_rule", null)
                };

                if (result.error != null) return Error(result.error, result.hint);
                summaries.Add(result.summary);
            }

            // Step 6: Sort CommandDefinitions, DisplayRules, EnableRules by Id
            RibbonXmlHelpers.SortChildrenById(ribbonDoc.Root?.Element("CommandDefinitions"), "CommandDefinition");
            var ruleDefsSortEl = ribbonDoc.Root?.Element("RuleDefinitions");
            RibbonXmlHelpers.SortChildrenById(ruleDefsSortEl?.Element("DisplayRules"), "DisplayRule");
            RibbonXmlHelpers.SortChildrenById(ruleDefsSortEl?.Element("EnableRules"), "EnableRule");

            // Step 7: Validate output XML against Ribbon XSD and semantic rules
            var xmlString = ribbonDoc.ToString(SaveOptions.None);
            var unchangedLegacyOrKeys = RibbonValidation.FilterUnchangedLegacyRuleKeys(ribbonDoc, existingLegacySnapshots);
            var (xsdErrors, xsdWarnings) = RibbonValidation.ValidateRibbonXml(xmlString, unchangedLegacyOrKeys);
            if (xsdErrors.Count > 0)
                return Error($"Generated XML failed Ribbon XSD validation:\n{string.Join("\n", xsdErrors)}",
                    "Fix the operation fields reported above and retry; if a message does not map to an input field, report it to the tool maintainer.");
            var (semanticErrors, semanticWarnings) = RibbonValidation.ValidateRibbonSemantics(
                xmlString,
                preservedLegacySingleBranchOrRuleKeys: unchangedLegacyOrKeys,
                isApplicationRibbon: RibbonXmlHelpers.IsApplicationRibbon(entityName));
            if (semanticErrors.Count > 0)
                return Error($"Generated XML failed pre-publish semantic validation:\n{string.Join("\n", semanticErrors)}",
                    "Fix the operation fields reported above and retry.");
            if (semanticWarnings.Count > 0)
                xsdWarnings.AddRange(semanticWarnings);
            var functionSignatures = BuildFunctionSignatures(ribbonDoc);

            if (_options.DryRun)
                return DryRun($"Would UPDATE ribbon for entity '{entityName}' with {ops.Count} operations.", new ManageRibbonResult
                {
                    Action = "update",
                    EntityName = entityName,
                    Status = "not_executed",
                    Published = false
                });

            // Step 8: Backup current ribbon only when actually mutating (a genuine fetch failure bubbles to the entry-point catch)
            reporter.Report(4, 6, $"Backing up current ribbon for '{entityName}'...", force: true);
            var backupPath = BackupCurrentRibbon(entityName);

            // Step 9: Build solution ZIP + import. Execute returns only after Dataverse finishes the import request.
            reporter.Report(5, 6, $"Importing updated ribbon solution for '{entityName}'...", force: true);
            var solutionZip = BuildSolutionZip(entityName, ribbonDoc.Root);
            using (reporter.StartHeartbeat($"Importing ribbon solution for '{entityName}'", 5, 6))
            {
                ImportAndCleanupTempRibbonSolution(solutionZip);
            }

            // Step 10: Publish immediately after import completes (unless publish=false).
            if (PublishHelper.IsPublishSuppressed)
                return BuildSkippedPublishUpdateResult(entityName, backupPath, functionSignatures, opsCount: ops.Count, summaries: summaries, xsdWarnings: xsdWarnings);

            reporter.Report(6, 6, $"Starting asynchronous PublishAll for '{entityName}' ribbon...", force: true);
            var asyncJobId = PublishHelper.PublishAllAsync(_context, _orgService);

            // Step 11: Build result
            return BuildUpdateResult(entityName, backupPath, asyncJobId, functionSignatures,
                opsCount: ops.Count, summaries: summaries, xsdWarnings: xsdWarnings);
        }

        private CallToolResult BuildSkippedPublishUpdateResult(string entityName, string backupPath,
            List<RibbonFunctionSignature> functionSignatures, int? opsCount, List<string> summaries, List<string> xsdWarnings)
        {
            var opsText = opsCount.HasValue
                ? $"{opsCount.Value} operation{(opsCount.Value == 1 ? "" : "s")} ({string.Join("; ", summaries)})"
                : "ribbonxml patch applied";
            return Success(
                $"manage_commanding(resource='ribbon') update — {entityName}: {opsText}, publish skipped (publish=false).",
                new ManageRibbonResult
                {
                    Action = "update",
                    EntityName = entityName,
                    Status = "updated",
                    BackupPath = backupPath,
                    Published = false,
                    NeedsWait = false,
                    FunctionSignatures = functionSignatures.Count > 0 ? functionSignatures : null
                });
        }

        private CallToolResult BuildUpdateResult(string entityName, string backupPath, Guid asyncJobId,
            List<RibbonFunctionSignature> functionSignatures, int? opsCount, List<string> summaries, List<string> xsdWarnings)
        {
            var opsText = opsCount.HasValue
                ? $"{opsCount.Value} operation{(opsCount.Value == 1 ? "" : "s")} ({string.Join("; ", summaries)})"
                : "ribbonxml patch applied";
            return Success(
                $"manage_commanding(resource='ribbon') update — {entityName}: {opsText}, PublishAll started asynchronously ({asyncJobId}).",
                new ManageRibbonResult
                {
                Action = "update",
                EntityName = entityName,
                Status = "publish_in_progress",
                BackupPath = backupPath,
                Published = true,
                FunctionSignatures = functionSignatures.Count > 0 ? functionSignatures : null,
                AsyncOperationId = asyncJobId.ToString(),
                NeedsWait = true,
                WaitTool = "inspect_diagnostics",
                PollAfterSeconds = 30,
                PollScheduleSeconds = NewPublishPollScheduleSeconds(),
                MaxPollAttempts = PublishMaxPollAttempts,
                MaxWaitSeconds = PublishMaxWaitSeconds,
                ReadbackAllowed = false,
                NextAllowedActions = new List<string> { "inspect_diagnostics" },
                WaitReason = "PublishAll started asynchronously; wait for the system job before ribbon readback or the next prompt.",
                WaitTimeoutAction = PublishWaitTimeoutAction,
                WaitTimeoutInstruction = PublishWaitTimeoutInstruction
            });
        }

        // ── Action: undo ─────────────────────────────────────────────────

        private CallToolResult UndoRibbon(string entityName, string backupFilePath)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, _environmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupFilePath,
                _workspaceFolder,
                expectedResource: "ribbon",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".ribbon.json");
            if (loadError != null)
                return loadError;

            var resolvedBackupPath = loaded.ResolvedPath;
            var backupData = loaded.Envelope.Data.Deserialize<RibbonBackup>(McpUndoPipeline.EnvelopeJsonOptions);
            if (backupData == null || string.IsNullOrWhiteSpace(backupData.RibbonDiffXml))
                return Error(
                    "Backup file is empty or invalid.",
                    $"Path: {resolvedBackupPath}. The backup must be a JSON file with a 'ribbonDiffXml' field.");
            if (!string.IsNullOrWhiteSpace(backupData.Entity) &&
                !string.Equals(backupData.Entity.Trim(), entityName, StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"Backup file belongs to entity '{backupData.Entity}', not '{entityName}'.",
                    "Pass a .ribbon.json backup file created for the target entity.");
            var restoredXml = ParseRibbonDiffXml(backupData.RibbonDiffXml);

            if (_options.DryRun)
                return DryRun($"Would RESTORE ribbon for entity '{entityName}' from backup.", new ManageRibbonResult
                {
                    Action = "undo",
                    EntityName = entityName,
                    Status = "not_executed",
                    RestoredFromBackup = resolvedBackupPath,
                    Published = false
                });

            var reporter = McpProgressContext.Current;
            reporter.Report(1, 3, $"Backing up current ribbon before undo for '{entityName}'...", force: true);
            var preUndoBackupPath = BackupCurrentRibbon(entityName, "pre_undo");

            // Build and import. Execute returns only after Dataverse finishes the import request.
            reporter.Report(2, 3, $"Importing restored ribbon solution for '{entityName}'...", force: true);
            var solutionZip = BuildSolutionZip(entityName, restoredXml.Root);
            using (reporter.StartHeartbeat($"Importing restored ribbon solution for '{entityName}'", 2, 3))
            {
                ImportAndCleanupTempRibbonSolution(solutionZip);
            }

            if (PublishHelper.IsPublishSuppressed)
            {
                return Success(
                    $"manage_commanding(resource='ribbon') undo — {entityName}: restored from {resolvedBackupPath}, publish skipped (publish=false).",
                    new ManageRibbonResult
                    {
                        Action = "undo",
                        EntityName = entityName,
                        Status = "restored",
                        BackupPath = preUndoBackupPath,
                        RestoredFromBackup = resolvedBackupPath,
                        Published = false,
                        NeedsWait = false
                    });
            }

            // Publish immediately after import completes (PublishAll async).
            reporter.Report(3, 3, $"Starting asynchronous PublishAll for '{entityName}' ribbon...", force: true);
            var asyncJobId = PublishHelper.PublishAllAsync(_context, _orgService);

            return Success(
                $"manage_commanding(resource='ribbon') undo — {entityName}: restored from {resolvedBackupPath}, PublishAll started asynchronously ({asyncJobId}).",
                new ManageRibbonResult
                {
                Action = "undo",
                EntityName = entityName,
                Status = "publish_in_progress",
                BackupPath = preUndoBackupPath,
                RestoredFromBackup = resolvedBackupPath,
                Published = true,
                AsyncOperationId = asyncJobId.ToString(),
                NeedsWait = true,
                WaitTool = "inspect_diagnostics",
                PollAfterSeconds = 30,
                PollScheduleSeconds = NewPublishPollScheduleSeconds(),
                MaxPollAttempts = PublishMaxPollAttempts,
                MaxWaitSeconds = PublishMaxWaitSeconds,
                ReadbackAllowed = false,
                NextAllowedActions = new List<string> { "inspect_diagnostics" },
                WaitReason = "PublishAll started asynchronously; wait for the system job before ribbon readback or the next prompt.",
                WaitTimeoutAction = PublishWaitTimeoutAction,
                WaitTimeoutInstruction = PublishWaitTimeoutInstruction
            });
        }

        // ── Action: rebuild_cache ────────────────────────────────────────

        internal static XDocument InjectCacheRebuildMarker(XDocument originalDoc, int lcid, out string markerId)
        {
            if (originalDoc?.Root == null)
                throw new ArgumentNullException(nameof(originalDoc));

            var cloned = new XDocument(originalDoc);
            var safeLcid = lcid > 0 ? lcid : 1033;
            markerId = $"devkit.cache.rebuild.{Guid.NewGuid():N}";

            var locLabels = RibbonXmlHelpers.GetOrCreateElement(cloned.Root, "LocLabels");
            locLabels.Add(new XElement("LocLabel",
                new XAttribute("Id", markerId),
                new XElement("Titles",
                    new XElement("Title",
                        new XAttribute("description", "Ribbon cache rebuild marker"),
                        new XAttribute("languagecode", safeLcid.ToString())))));
            return cloned;
        }

        private CallToolResult RebuildRibbonCache(string entityName)
        {
            var validation = new RibbonValidation(_orgService);
            var entityError = validation.ValidateEntityExists(entityName);
            if (entityError != null)
                return Error(entityError, "Use inspect_metadata(resource='tables') to find valid entity names.");

            if (_options.DryRun || _context.MutationsBlocked)
            {
                var currentXml = ReadExistingRibbonDiffXml(entityName, McpProgressReporter.None, step: 1, totalSteps: 3);
                var currentDoc = ParseRibbonDiffXml(currentXml);
                var existingCount = RibbonXmlHelpers.CountExistingButtons(currentDoc);
                return DryRun(
                    $"Would REBUILD ribbon client metadata cache for '{entityName}' (currently {existingCount} unmanaged CustomAction(s)): " +
                    "1) save .ribbon.json backup of current unmanaged RibbonDiffXml; " +
                    "2) import temporary XSD-valid <LocLabel> marker and publish target ribbon to force ribbonclientmetadata recompile; " +
                    "3) restore exact original RibbonDiffXml and trigger final PublishAllAsync.",
                    new ManageRibbonResult
                    {
                        Action = "rebuild_cache",
                        EntityName = entityName,
                        Status = "not_executed",
                        Published = false
                    });
            }

            var reporter = McpProgressContext.Current;
            reporter.Report(1, 6, $"Reading and backing up current ribbon for '{entityName}'...", force: true);
            var originalXml = ReadExistingRibbonDiffXml(entityName, reporter, step: 1, totalSteps: 6);
            var originalDoc = ParseRibbonDiffXml(originalXml);
            var backupPath = SaveRibbonBackup(entityName, originalXml, "rebuild_cache");

            var lcid = McpHelper.GetBaseLanguageCode(_orgService);
            var markedDoc = InjectCacheRebuildMarker(originalDoc, lcid, out var markerId);
            var markedXml = markedDoc.ToString(SaveOptions.None);

            var (xsdErrors, _) = RibbonValidation.ValidateRibbonXml(markedXml);
            if (xsdErrors.Count > 0)
                return Error($"Temporary cache-rebuild marker failed Ribbon XSD validation:\n{string.Join("\n", xsdErrors)}");
            var (semanticErrors, _) = RibbonValidation.ValidateRibbonSemantics(markedXml);
            if (semanticErrors.Count > 0)
                return Error($"Temporary cache-rebuild marker failed semantic validation:\n{string.Join("\n", semanticErrors)}");

            reporter.Report(2, 6, $"Importing temporary cache-rebuild marker '{markerId}' for '{entityName}'...", force: true);
            var markerZip = BuildSolutionZip(entityName, new XElement(markedDoc.Root));
            using (reporter.StartHeartbeat($"Importing temporary cache-rebuild marker for '{entityName}'", 2, 6))
            {
                ImportAndCleanupTempRibbonSolution(markerZip);
            }

            try
            {
                reporter.Report(3, 6, $"Publishing '{entityName}' ribbon to recompile ribbonclientmetadata...", force: true);
                using (reporter.StartHeartbeat($"Publishing '{entityName}' ribbon (cache rebuild step 1/2)", 3, 6))
                {
                    PublishRebuildStep(entityName);
                }

                reporter.Report(4, 6, $"Restoring exact original RibbonDiffXml for '{entityName}'...", force: true);
                var restoreZip = BuildSolutionZip(entityName, new XElement(originalDoc.Root));
                using (reporter.StartHeartbeat($"Restoring original ribbon for '{entityName}'", 5, 6))
                {
                    ImportAndCleanupTempRibbonSolution(restoreZip);
                }

                if (PublishHelper.IsPublishSuppressed)
                {
                    return Success(
                        $"manage_commanding(resource='ribbon') rebuild_cache — {entityName}: cache-rebuild marker imported/published and original RibbonDiffXml restored; final publish skipped (publish=false).",
                        new ManageRibbonResult
                        {
                            Action = "rebuild_cache",
                            EntityName = entityName,
                            Status = "rebuilt",
                            BackupPath = backupPath,
                            Published = false,
                            NeedsWait = false
                        });
                }

                reporter.Report(6, 6, $"Starting final asynchronous PublishAll for '{entityName}' ribbon...", force: true);
                var asyncJobId = PublishHelper.PublishAllAsync(_context, _orgService);

                return Success(
                    $"manage_commanding(resource='ribbon') rebuild_cache — {entityName}: temporary marker imported/published, original RibbonDiffXml restored cleanly, PublishAll started asynchronously ({asyncJobId}).",
                    new ManageRibbonResult
                    {
                        Action = "rebuild_cache",
                        EntityName = entityName,
                        Status = "publish_in_progress",
                        BackupPath = backupPath,
                        Published = true,
                        AsyncOperationId = asyncJobId.ToString(),
                        NeedsWait = true,
                        WaitTool = "inspect_diagnostics",
                        PollAfterSeconds = 30,
                        PollScheduleSeconds = NewPublishPollScheduleSeconds(),
                        MaxPollAttempts = PublishMaxPollAttempts,
                        MaxWaitSeconds = PublishMaxWaitSeconds,
                        ReadbackAllowed = false,
                        NextAllowedActions = new List<string> { "inspect_diagnostics" },
                        WaitReason = "Final PublishAll started asynchronously after restoring original RibbonDiffXml; wait for the system job before ribbon readback or UCI verification.",
                        WaitTimeoutAction = PublishWaitTimeoutAction,
                        WaitTimeoutInstruction = PublishWaitTimeoutInstruction
                    });
            }
            catch (Exception ex)
            {
                var undoHint = string.IsNullOrWhiteSpace(backupPath)
                    ? "Inspect the entity ribbon with manage_commanding(resource='ribbon', action='detail') and remove any temporary devkit.cache.rebuild.* LocLabel."
                    : $"Run manage_commanding(resource='ribbon', action='undo', entity_name='{entityName}', payload={{\"backup_path\":\"{backupPath.Replace("\\", "\\\\")}\"}}) to restore the original RibbonDiffXml cleanly.";
                return Error(
                    $"Cache rebuild for '{entityName}' imported temporary marker '{markerId}', but failed during publish/restore: {ex.Message}",
                    undoHint,
                    new ManageRibbonResult
                    {
                        Action = "rebuild_cache",
                        EntityName = entityName,
                        Status = "restore_failed",
                        BackupPath = backupPath,
                        Published = false
                    });
            }
        }

        private void PublishRebuildStep(string entityName)
        {
            var parameterXml = RibbonXmlHelpers.IsApplicationRibbon(entityName)
                ? "<importexportxml><ribbons><ribbon></ribbon></ribbons></importexportxml>"
                : $"<importexportxml><entities><entity>{SecurityElement.Escape(entityName)}</entity></entities><ribbons><ribbon></ribbon></ribbons></importexportxml>";

            DataverseMutationExecutor.Execute(
                _context,
                _orgService,
                new PublishXmlRequest { ParameterXml = parameterXml });
        }

        // ── Solution ZIP builder (from template) ─────────────────────────

        private string ReadExistingRibbonDiffXml(string entityName, McpProgressReporter reporter, int step, int totalSteps)
        {
            if (_options.DryRun || _context.MutationsBlocked)
            {
                var (layerReadOk, layerXml) = RibbonLayerReader.TryReadUnmanagedRibbonLayer(_orgService, entityName);
                return layerReadOk && !string.IsNullOrWhiteSpace(layerXml)
                    ? layerXml
                    : RibbonXmlHelpers.GetEmptyRibbonDiffXml();
            }

            var fetcher = new RibbonSolutionFetcher(_orgService, _context);
            using (reporter.StartHeartbeat($"Exporting existing ribbon for '{entityName}'", step, totalSteps))
            {
                return fetcher.FetchExistingRibbonDiffXml(entityName);
            }
        }

        private static XDocument ParseRibbonDiffXml(string ribbonDiffXml)
        {
            var document = XDocument.Parse(ribbonDiffXml);
            if (document.Root?.Name != "RibbonDiffXml")
                throw new InvalidOperationException("Ribbon XML must have a RibbonDiffXml root element.");
            return document;
        }

        private byte[] BuildSolutionZip(string entityName, XElement ribbonDiffXml)
        {
            // Load template from embedded resource
            var templateBytes = LoadTemplateZip();

            using var inputMs = new MemoryStream(templateBytes);
            using var outputMs = new MemoryStream();

            // Copy template to output and modify
            inputMs.CopyTo(outputMs);
            outputMs.Position = 0;

            var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);

            using (var archive = new ZipArchive(outputMs, ZipArchiveMode.Update, leaveOpen: true))
            {
                // Modify solution.xml
                var solutionEntry = archive.GetEntry("solution.xml");
                if (solutionEntry != null)
                {
                    var solutionXml = ReadEntryText(solutionEntry);
                    if (isApplicationRibbon)
                    {
                        var solDoc = XDocument.Parse(solutionXml);
                        var rootComponents = solDoc.Root?.Element("SolutionManifest")?.Element("RootComponents");
                        if (rootComponents != null)
                        {
                            rootComponents.RemoveNodes();
                            rootComponents.Add(new XElement("RootComponent",
                                new XAttribute("type", "50"),
                                new XAttribute("schemaName", ":RibbonDiffXml"),
                                new XAttribute("behavior", "0")));
                        }
                        solutionXml = solDoc.Declaration != null
                            ? solDoc.Declaration.ToString() + "\n" + solDoc.Root.ToString()
                            : solDoc.Root.ToString();
                    }
                    else
                    {
                        // Replace entity placeholder
                        solutionXml = solutionXml
                            .Replace("v4_mcp", entityName)
                            .Replace("v4_MCP", entityName);
                    }
                    WriteEntryText(solutionEntry, solutionXml);
                }

                // Modify customizations.xml
                var customizationsEntry = archive.GetEntry("customizations.xml");
                if (customizationsEntry != null)
                {
                    var customDoc = XDocument.Parse(ReadEntryText(customizationsEntry));

                    if (isApplicationRibbon)
                    {
                        var entitiesNode = customDoc.Root?.Element("Entities");
                        entitiesNode?.RemoveNodes();

                        var existingRootRibbon = customDoc.Root?.Element("RibbonDiffXml");
                        if (existingRootRibbon != null)
                        {
                            existingRootRibbon.ReplaceWith(new XElement(ribbonDiffXml));
                        }
                        else if (entitiesNode != null)
                        {
                            entitiesNode.AddAfterSelf(new XElement(ribbonDiffXml));
                        }
                        else
                        {
                            customDoc.Root?.Add(new XElement(ribbonDiffXml));
                        }
                    }
                    else
                    {
                        var entityNode = customDoc.Descendants("Entity").FirstOrDefault();
                        if (entityNode != null)
                        {
                            // Update entity name
                            var nameEl = entityNode.Element("Name");
                            if (nameEl != null)
                            {
                                nameEl.Value = entityName;
                                nameEl.SetAttributeValue("LocalizedName", entityName);
                                nameEl.SetAttributeValue("OriginalName", entityName);
                            }

                            var entityInfoEl = entityNode.Element("EntityInfo")?.Element("entity");
                            if (entityInfoEl != null)
                                entityInfoEl.SetAttributeValue("Name", entityName);

                            // Replace RibbonDiffXml
                            var ribbonEl = entityNode.Element("RibbonDiffXml");
                            if (ribbonEl != null)
                                ribbonEl.ReplaceWith(ribbonDiffXml);
                        }
                    }

                    WriteEntryText(customizationsEntry, customDoc.Declaration != null
                        ? customDoc.Declaration.ToString() + "\n" + customDoc.Root.ToString()
                        : customDoc.Root.ToString());
                }
            }

            return outputMs.ToArray();
        }

        private static byte[] LoadTemplateZip()
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resourceNames = assembly.GetManifestResourceNames();
            var resourceName = resourceNames.FirstOrDefault(n => n.EndsWith("ribbon.zip"));

            if (resourceName == null)
                throw new InvalidOperationException(
                    "Embedded resource 'ribbon.zip' not found. Ensure it's included as EmbeddedResource in the project.");

            using var stream = assembly.GetManifestResourceStream(resourceName);
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return ms.ToArray();
        }

        private static string ReadEntryText(ZipArchiveEntry entry)
        {
            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private static void WriteEntryText(ZipArchiveEntry entry, string content)
        {
            using var stream = entry.Open();
            stream.SetLength(0);
            using var writer = new StreamWriter(stream, Encoding.UTF8);
            writer.Write(content);
        }

        // ── Extract from solution ZIP ────────────────────────────────────

        private static string ExtractRibbonDiffXml(byte[] zipBytes, string entityName)
        {
            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

            var entry = archive.Entries
                .FirstOrDefault(e => e.FullName.Equals("customizations.xml", StringComparison.OrdinalIgnoreCase));

            if (entry == null) return null;

            using var stream = entry.Open();
            var doc = XDocument.Load(stream);

            if (RibbonXmlHelpers.IsApplicationRibbon(entityName))
                return doc.Root?.Element("RibbonDiffXml")?.ToString();

            var entityNode = doc.Descendants("Entity")
                .FirstOrDefault(e =>
                {
                    var nameEl = e.Element("Name");
                    return nameEl != null && string.Equals(nameEl.Value, entityName, StringComparison.OrdinalIgnoreCase);
                });

            var ribbonEl = entityNode?.Element("RibbonDiffXml");
            return ribbonEl?.ToString();
        }

        // ── Backup ───────────────────────────────────────────────────────

        private string BackupCurrentRibbon(string entityName, string action = "update")
        {
            // FetchExistingRibbonDiffXml returns an empty RibbonDiffXml when the devkit_ribbon
            // solution does not exist yet, so no swallow-catch is needed here. A genuine fetch
            // failure bubbles up to the caller, which decides whether to block the update.
            var fetcher = new RibbonSolutionFetcher(_orgService, _context);
            var currentXml = fetcher.FetchExistingRibbonDiffXml(entityName);
            return SaveRibbonBackup(entityName, currentXml, action);
        }

        private string SaveRibbonBackup(string entityName, string currentXml, string action = "update")
        {
            if (string.IsNullOrWhiteSpace(currentXml))
                return null; // Nothing to backup

            var backupId = Guid.NewGuid();
            var safeAction = string.IsNullOrWhiteSpace(action) ? "update" : action.Trim().ToLowerInvariant();

            var backupData = new RibbonBackup
            {
                BackupId = backupId.ToString(),
                Entity = entityName,
                Timestamp = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                RibbonDiffXml = currentXml
            };

            return McpUndoPipeline.SaveEnvelopeBackup(
                _workspaceFolder,
                _envFolder,
                McpUndoPipeline.ResolveHost(_orgService, _environmentHost),
                tool: "manage_commanding",
                resource: "ribbon",
                action: safeAction,
                objectId: backupId,
                objectName: entityName,
                undoSupported: true,
                suffixWithExt: $"{safeAction}.ribbon.json",
                data: backupData,
                subSegments: entityName);
        }

        // ── Solution lookup & temp solution cleanup ──────────────────────

        private void ImportAndCleanupTempRibbonSolution(byte[] solutionZip)
        {
            try
            {
                SolutionImportHelper.Import(_context, _orgService, solutionZip);
            }
            finally
            {
                CleanupTempRibbonSolution();
            }
        }

        internal void CleanupTempRibbonSolution()
        {
            try
            {
                var solutionId = GetSolutionId();
                if (solutionId.HasValue)
                    DataverseMutationExecutor.Delete(_context, _orgService, "solution", solutionId.Value);
            }
            catch
            {
                // Best-effort cleanup of the temporary DEVKIT_RIBBON unmanaged container;
                // imported ribbon customizations live in the Active unmanaged layer independently.
            }

            try
            {
                var publisherId = GetTempRibbonPublisherId();
                if (publisherId.HasValue)
                    DataverseMutationExecutor.Delete(_context, _orgService, "publisher", publisherId.Value);
            }
            catch
            {
                // Best-effort cleanup of the temporary 'devkit' publisher created by DEVKIT_RIBBON;
                // Dataverse rejects deletion if another solution still references it.
            }
        }

        private Guid? GetTempRibbonPublisherId()
        {
            var fetch = @"<fetch top='1'>
                <entity name='publisher'>
                    <attribute name='publisherid'/>
                    <filter>
                        <condition attribute='uniquename' operator='eq' value='devkit'/>
                    </filter>
                </entity>
            </fetch>";
            var result = _orgService.RetrieveMultiple(new FetchExpression(fetch));
            return result.Entities.Count > 0 ? result.Entities[0].Id : null;
        }

        private Guid? GetSolutionId()
        {
            var fetch = $@"<fetch top='1'>
                <entity name='solution'>
                    <attribute name='solutionid'/>
                    <filter>
                        <condition attribute='uniquename' operator='eq' value='{SOLUTION_NAME}'/>
                    </filter>
                </entity>
            </fetch>";
            var result = _orgService.RetrieveMultiple(new FetchExpression(fetch));
            return result.Entities.Count > 0 ? result.Entities[0].Id : null;
        }

        // ── RibbonXml input resolution ───────────────────────────────────

        private static string ResolveRibbonXmlInput(string ribbonxml)
        {
            // Check if it's a file path
            if (ribbonxml.EndsWith(".ribbondiffxml", StringComparison.OrdinalIgnoreCase) ||
                ribbonxml.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(ribbonxml))
                    return File.ReadAllText(ribbonxml, Encoding.UTF8);
                return null;
            }

            // Check if it looks like XML (inline)
            if (ribbonxml.TrimStart().StartsWith("<"))
                return ribbonxml;

            // Try as file path anyway
            if (File.Exists(ribbonxml))
                return File.ReadAllText(ribbonxml, Encoding.UTF8);

            return null;
        }
    }
}
