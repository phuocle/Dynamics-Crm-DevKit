using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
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

        private CallToolResult UpdateRibbon(string entityName, string ribbonxml) =>
            UpdateRibbonCore(entityName, ribbonxml, "all");

        private CallToolResult UpdateRibbonCore(string entityName, string ribbonxml, string publishScope)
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

            reporter.Report(2, 5, $"Merging ribbon XML patch for '{entityName}'...", force: true);
            RibbonXmlHelpers.PreserveMissingRibbonDiffElements(targetDoc, existingDoc);
            resolvedXml = targetDoc.ToString(SaveOptions.None);

            var (semanticErrors, _) = RibbonValidation.ValidateRibbonSemantics(resolvedXml);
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
                SolutionImportHelper.Import(_context, _orgService, solutionZip);
            }

            // Step 6: Publish immediately after import completes (unless publish=false).
            var functionSignatures = BuildFunctionSignatures(resolvedXml);
            if (PublishHelper.IsPublishSuppressed)
                return BuildSkippedPublishUpdateResult(entityName, backupPath, functionSignatures, opsCount: null, summaries: null, xsdWarnings: null);

            if (string.Equals(publishScope, "entity", StringComparison.OrdinalIgnoreCase))
            {
                reporter.Report(5, 5, $"Publishing entity '{entityName}' ribbon...", force: true);
                return BuildEntityPublishUpdateResult(entityName, backupPath, functionSignatures, opsCount: null, summaries: null, solutionZip, targetDoc.Root);
            }

            reporter.Report(5, 5, $"Starting asynchronous PublishAll for '{entityName}' ribbon...", force: true);
            var asyncJobId = PublishHelper.PublishAllAsync(_context, _orgService);

            // Step 7: Return result
            return BuildUpdateResult(entityName, backupPath, asyncJobId, functionSignatures,
                opsCount: null, summaries: null, xsdWarnings: null);
        }

        // ── Action: update (from operations) ────────────────────────────

        private CallToolResult UpdateRibbonFromOperations(string entityName, string operationsJson) =>
            UpdateRibbonFromOperationsCore(entityName, operationsJson, "all");

        private CallToolResult UpdateRibbonFromOperationsCore(string entityName, string operationsJson, string publishScope)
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

            // Step 5: Execute operations via helper classes
            var lcid = McpHelper.GetBaseLanguageCode(_orgService);
            var btnOps = new RibbonButtonOperations(validation, lcid);
            var flyoutOps = new RibbonFlyoutOperations(validation, lcid);

            var summaries = new List<string>();
            var existingButtonCount = RibbonXmlHelpers.CountExistingButtons(ribbonDoc);

            foreach (var op in ops)
            {
                if (!op.TryGetProperty("action", out var actionProp))
                    return Error("Each operation must have an 'action' field.",
                        "Add \"action\":\"<operation>\". Valid: add_button, update_button, hide_button, show_button, uncustomise_button, " +
                        "add_split_button, update_split_button, add_flyout_static, update_flyout_static, hide_flyout_item, show_flyout_item.");

                var opAction = actionProp.GetString()?.Trim().ToLowerInvariant();
                (string error, string hint, string summary) result = opAction switch
                {
                    "add_button"           => btnOps.ExecuteAddButton(ribbonDoc, entityName, op),
                    "update_button"        => btnOps.ExecuteUpdateButton(ribbonDoc, entityName, op),
                    "hide_button"          => btnOps.ExecuteHideButton(ribbonDoc, entityName, op),
                    "show_button"          => btnOps.ExecuteShowButton(ribbonDoc, entityName, op),
                    "uncustomise_button"   => btnOps.ExecuteUncustomiseButton(ribbonDoc, entityName, op),
                    "add_split_button"     => flyoutOps.ExecuteAddSplitButton(ribbonDoc, entityName, op),
                    "update_split_button"  => flyoutOps.ExecuteUpdateSplitButton(ribbonDoc, entityName, op),
                    "add_flyout_static"    => flyoutOps.ExecuteAddFlyoutStatic(ribbonDoc, entityName, op),
                    "update_flyout_static" => flyoutOps.ExecuteUpdateFlyoutStatic(ribbonDoc, entityName, op),
                    "hide_flyout_item"     => flyoutOps.ExecuteHideFlyoutItem(ribbonDoc, entityName, op),
                    "show_flyout_item"     => flyoutOps.ExecuteShowFlyoutItem(ribbonDoc, entityName, op),
                    _ => ($"Unknown action '{opAction}'.",
                          "Valid: add_button, update_button, hide_button, show_button, uncustomise_button, " +
                          "add_split_button, update_split_button, add_flyout_static, " +
                          "update_flyout_static, hide_flyout_item, show_flyout_item", null)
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
            var (xsdErrors, xsdWarnings) = RibbonValidation.ValidateRibbonXml(xmlString);
            if (xsdErrors.Count > 0)
                return Error($"Generated XML failed Ribbon XSD validation:\n{string.Join("\n", xsdErrors)}",
                    "Fix the operation fields reported above and retry; if a message does not map to an input field, report it to the tool maintainer.");
            var (semanticErrors, semanticWarnings) = RibbonValidation.ValidateRibbonSemantics(xmlString);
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
                SolutionImportHelper.Import(_context, _orgService, solutionZip);
            }

            // Step 10: Publish immediately after import completes (unless publish=false).
            if (PublishHelper.IsPublishSuppressed)
                return BuildSkippedPublishUpdateResult(entityName, backupPath, functionSignatures, opsCount: ops.Count, summaries: summaries, xsdWarnings: xsdWarnings);

            if (string.Equals(publishScope, "entity", StringComparison.OrdinalIgnoreCase))
            {
                reporter.Report(6, 6, $"Publishing entity '{entityName}' ribbon...", force: true);
                return BuildEntityPublishUpdateResult(entityName, backupPath, functionSignatures, opsCount: ops.Count, summaries: summaries, solutionZip, ribbonDoc.Root);
            }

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

        private CallToolResult BuildEntityPublishUpdateResult(string entityName, string backupPath,
            List<RibbonFunctionSignature> functionSignatures, int? opsCount, List<string> summaries,
            byte[] solutionZip, XElement expectedRibbonDiffXml)
        {
            var opsText = opsCount.HasValue
                ? $"{opsCount.Value} operation{(opsCount.Value == 1 ? "" : "s")} ({string.Join("; ", summaries)})"
                : "ribbonxml patch applied";
            var (published, verifyNote) = PublishAndVerifyEntityRibbon(entityName, solutionZip, expectedRibbonDiffXml);
            var result = new ManageRibbonResult
            {
                Action = "update",
                EntityName = entityName,
                Status = published ? "updated" : "updated_publish_failed",
                BackupPath = backupPath,
                Published = published,
                NeedsWait = false,
                FunctionSignatures = functionSignatures.Count > 0 ? functionSignatures : null
            };
            if (!published)
                return Partial($"manage_commanding(resource='ribbon') update — {entityName}: {opsText}, but publishing entity '{entityName}' failed.", result);
            var suffix = string.IsNullOrEmpty(verifyNote) ? "" : $" {verifyNote}";
            return Success($"manage_commanding(resource='ribbon') update — {entityName}: {opsText}, entity published.{suffix}", result);
        }

        /// <summary>
        /// Publishes the target entity + ribbon node and verifies the published unmanaged ribbon layer by ID sets.
        /// If Dataverse's first import/publish pass did not sync all nodes (a known Dataverse 9.2 cache quirk),
        /// performs one conditional re-import + publish pass and re-verifies.
        /// </summary>
        private (bool Published, string VerifyNote) PublishAndVerifyEntityRibbon(string entityName, byte[] solutionZip, XElement expectedRibbonDiffXml)
        {
            var published = PublishHelper.PublishEntityRibbon(_context, _orgService, entityName);
            if (!published)
                return (false, null);

            var (verified, matches, diffSummary) = VerifyPublishedRibbonLayer(entityName, expectedRibbonDiffXml);
            if (!verified || matches)
                return (true, null);

            // Conditional double-import (Option B): Dataverse layer did not match after first publish; re-import once.
            SolutionImportHelper.Import(_context, _orgService, solutionZip);
            published = PublishHelper.PublishEntityRibbon(_context, _orgService, entityName);
            if (!published)
                return (false, null);

            var (reVerified, reMatches, reDiffSummary) = VerifyPublishedRibbonLayer(entityName, expectedRibbonDiffXml);
            if (!reVerified || reMatches)
                return (true, "(Re-imported once to sync Dataverse ribbon layer.)");

            return (true, $"(Warning: published ribbon layer still differs after re-import: {reDiffSummary ?? diffSummary})");
        }

        private (bool Verified, bool Matches, string DiffSummary) VerifyPublishedRibbonLayer(string entityName, XElement expectedRibbonDiffXml)
        {
            if (expectedRibbonDiffXml == null)
                return (false, true, null);

            var (layerReadOk, publishedXml) = RibbonLayerReader.TryReadUnmanagedRibbonLayer(_orgService, entityName);
            if (!layerReadOk || string.IsNullOrWhiteSpace(publishedXml))
                return (false, true, null);

            XElement publishedRoot;
            try
            {
                publishedRoot = XDocument.Parse(publishedXml).Root;
            }
            catch
            {
                return (false, true, null);
            }
            if (publishedRoot == null)
                return (false, true, null);

            var expected = ExtractRibbonLayerIdSets(expectedRibbonDiffXml);
            var actual = ExtractRibbonLayerIdSets(publishedRoot);

            var diffs = new List<string>();
            CompareIdSet("CustomAction", expected.CustomActions, actual.CustomActions, diffs);
            CompareIdSet("HideCustomAction", expected.HideCustomActions, actual.HideCustomActions, diffs);
            CompareIdSet("CommandDefinition", expected.CommandDefinitions, actual.CommandDefinitions, diffs);
            CompareIdSet("EnableRule", expected.EnableRules, actual.EnableRules, diffs);
            CompareIdSet("DisplayRule", expected.DisplayRules, actual.DisplayRules, diffs);

            return diffs.Count == 0
                ? (true, true, null)
                : (true, false, string.Join("; ", diffs));
        }

        private static (HashSet<string> CustomActions, HashSet<string> HideCustomActions, HashSet<string> CommandDefinitions, HashSet<string> EnableRules, HashSet<string> DisplayRules) ExtractRibbonLayerIdSets(XElement root)
        {
            var customActions = new HashSet<string>(
                root.Element("CustomActions")?.Elements("CustomAction")
                    .Select(e => (string)e.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var hideCustomActions = new HashSet<string>(
                root.Element("CustomActions")?.Elements("HideCustomAction")
                    .Select(e => (string)e.Attribute("Location"))
                    .Where(loc => !string.IsNullOrWhiteSpace(loc)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var commandDefs = new HashSet<string>(
                root.Element("CommandDefinitions")?.Elements("CommandDefinition")
                    .Select(e => (string)e.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var ruleDefs = root.Element("RuleDefinitions");
            var enableRules = new HashSet<string>(
                ruleDefs?.Element("EnableRules")?.Elements("EnableRule")
                    .Select(e => (string)e.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            var displayRules = new HashSet<string>(
                ruleDefs?.Element("DisplayRules")?.Elements("DisplayRule")
                    .Select(e => (string)e.Attribute("Id"))
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            return (customActions, hideCustomActions, commandDefs, enableRules, displayRules);
        }

        private static void CompareIdSet(string label, HashSet<string> expected, HashSet<string> actual, List<string> diffs)
        {
            var missing = expected.Except(actual, StringComparer.OrdinalIgnoreCase).ToList();
            var extra = actual.Except(expected, StringComparer.OrdinalIgnoreCase).ToList();
            if (missing.Count > 0)
                diffs.Add($"missing {label}: {string.Join(", ", missing.Take(5))}");
            if (extra.Count > 0)
                diffs.Add($"extra {label}: {string.Join(", ", extra.Take(5))}");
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

        private CallToolResult UndoRibbon(string entityName, string backupFilePath) =>
            UndoRibbonCore(entityName, backupFilePath, "all");

        private CallToolResult UndoRibbonCore(string entityName, string backupFilePath, string publishScope)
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
                SolutionImportHelper.Import(_context, _orgService, solutionZip);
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

            if (string.Equals(publishScope, "entity", StringComparison.OrdinalIgnoreCase))
            {
                reporter.Report(3, 3, $"Publishing restored entity '{entityName}' ribbon...", force: true);
                var (published, verifyNote) = PublishAndVerifyEntityRibbon(entityName, solutionZip, restoredXml.Root);
                var undoResult = new ManageRibbonResult
                {
                    Action = "undo",
                    EntityName = entityName,
                    Status = published ? "restored" : "restored_publish_failed",
                    BackupPath = preUndoBackupPath,
                    RestoredFromBackup = resolvedBackupPath,
                    Published = published,
                    NeedsWait = false
                };
                if (!published)
                    return Partial($"manage_commanding(resource='ribbon') undo — {entityName}: restored from {resolvedBackupPath}, but publishing entity '{entityName}' failed.", undoResult);
                var suffix = string.IsNullOrEmpty(verifyNote) ? "" : $" {verifyNote}";
                return Success($"manage_commanding(resource='ribbon') undo — {entityName}: restored from {resolvedBackupPath}, entity published.{suffix}", undoResult);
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

            using (var archive = new ZipArchive(outputMs, ZipArchiveMode.Update, leaveOpen: true))
            {
                // Modify solution.xml
                var solutionEntry = archive.GetEntry("solution.xml");
                if (solutionEntry != null)
                {
                    var solutionXml = ReadEntryText(solutionEntry);
                    // Replace entity placeholder
                    solutionXml = solutionXml
                        .Replace("v4_mcp", entityName)
                        .Replace("v4_MCP", entityName);
                    WriteEntryText(solutionEntry, solutionXml);
                }

                // Modify customizations.xml
                var customizationsEntry = archive.GetEntry("customizations.xml");
                if (customizationsEntry != null)
                {
                    var customDoc = XDocument.Parse(ReadEntryText(customizationsEntry));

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

            if (string.IsNullOrWhiteSpace(currentXml))
                return null; // Nothing to backup

            var backupDir = DevKitWorkspaceHelper.GetResourceDirectory(_workspaceFolder, _envFolder, "ribbon", entityName);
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

        // ── Solution lookup ──────────────────────────────────────────────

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
