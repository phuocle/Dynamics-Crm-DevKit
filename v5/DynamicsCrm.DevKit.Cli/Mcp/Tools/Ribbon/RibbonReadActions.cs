using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public partial class ManageRibbonTool
    {
        // ── Action: list ─────────────────────────────────────────────────

        private CallToolResult ListEntitiesWithRibbon(string solutionName = "", string entityName = "")
        {
            var trimmedSolution = (solutionName ?? "").Trim();
            var trimmedEntity = (entityName ?? "").Trim();
            string resolvedEntityFilter = "";
            if (!string.IsNullOrWhiteSpace(trimmedEntity))
            {
                var (logical, entityErr) = ResolveEntityLogicalName(trimmedEntity);
                if (entityErr != null) return entityErr;
                resolvedEntityFilter = logical;
            }

            if (!string.IsNullOrWhiteSpace(trimmedSolution))
            {
                var sol = FindSolutionByName(_orgService, trimmedSolution);
                if (sol == null)
                    return Error($"Solution '{trimmedSolution}' not found.",
                        "Use manage_admin(resource='solution', action='list') to verify the solution unique or display name.");

                var (solReadOk, solEntities) = RibbonLayerReader.TryListEntitiesWithRibbon(_orgService, sol.Id, resolvedEntityFilter);
                var scopeNote = string.IsNullOrWhiteSpace(resolvedEntityFilter)
                    ? $"solution '{trimmedSolution}'"
                    : $"entity '{resolvedEntityFilter}' in solution '{trimmedSolution}'";
                if (!solReadOk || solEntities.Count == 0)
                {
                    return Success(
                        $"manage_commanding(resource='ribbon') list — 0 entities with ribbon customizations in {scopeNote}.",
                        new ManageRibbonResult
                        {
                            Action = "list",
                            Status = "ok",
                            Entities = []
                        });
                }

                var solSummary = string.Join(", ", solEntities.Select(e => $"{e.Name} ({e.ButtonCount} buttons)"));
                return Success(
                    $"manage_commanding(resource='ribbon') list — {solEntities.Count} {(solEntities.Count == 1 ? "entity" : "entities")} with ribbon customizations in {scopeNote}: {solSummary}.",
                    new ManageRibbonResult
                    {
                        Action = "list",
                        Status = "ok",
                        Entities = solEntities.Select(e => e.Name).ToList()
                    });
            }

            // No solution_name supplied: query ribbondiffs directly (optionally scoped to entity_name).
            var (allReadOk, allEntities) = RibbonLayerReader.TryListEntitiesWithRibbon(_orgService, solutionId: null, resolvedEntityFilter);
            if (!string.IsNullOrWhiteSpace(resolvedEntityFilter))
            {
                if (!allReadOk || allEntities.Count == 0)
                {
                    return Success(
                        $"manage_commanding(resource='ribbon') list — 0 ribbon customizations found for entity '{resolvedEntityFilter}'.",
                        new ManageRibbonResult
                        {
                            Action = "list",
                            Status = "ok",
                            Entities = []
                        });
                }

                var entityFilterSummary = string.Join(", ", allEntities.Select(e => $"{e.Name} ({e.ButtonCount} buttons)"));
                return Success(
                    $"manage_commanding(resource='ribbon') list — {allEntities.Count} {(allEntities.Count == 1 ? "entity" : "entities")} with ribbon customizations: {entityFilterSummary}.",
                    new ManageRibbonResult
                    {
                        Action = "list",
                        Status = "ok",
                        Entities = allEntities.Select(e => e.Name).ToList()
                    });
            }

            if (allReadOk && allEntities.Count > 0)
            {
                var layerSummary = string.Join(", ", allEntities.Select(e => $"{e.Name} ({e.ButtonCount} buttons)"));
                return Success(
                    $"manage_commanding(resource='ribbon') list — {allEntities.Count} {(allEntities.Count == 1 ? "entity" : "entities")} with ribbon customizations: {layerSummary}.",
                    new ManageRibbonResult
                    {
                        Action = "list",
                        Status = "ok",
                        Entities = allEntities.Select(e => e.Name).ToList()
                    });
            }

            // Fallback when ribbondiffs table query is unavailable: inspect devkit_ribbon solution if it exists.
            if (GetSolutionId() == null)
            {
                return Success(
                    $"manage_commanding(resource='ribbon') list — Solution '{SOLUTION_NAME}' does not exist yet.\n" +
                    "No ribbon customizations found.\n" +
                    "Hint: Use manage_commanding(resource='ribbon', action='update', entity_name=..., operations=[...]) to add your first ribbon button.",
                    new ManageRibbonResult
                    {
                        Action = "list",
                        Status = "empty",
                        Entities = null
                    });
            }

            var reporter = McpProgressContext.Current;
            reporter.Report(1, 2, $"Exporting '{SOLUTION_NAME}' solution to list customized ribbons...", force: true);
            var exportReq = new ExportSolutionRequest
            {
                SolutionName = SOLUTION_NAME,
                Managed = false
            };
            ExportSolutionResponse exportResp;
            using (reporter.StartHeartbeat($"Exporting '{SOLUTION_NAME}' solution", 1, 2))
            {
                exportResp = (ExportSolutionResponse)_orgService.Execute(exportReq);
            }
            var zipBytes = exportResp.ExportSolutionFile;
            reporter.Report(2, 2, $"Parsing ribbon customizations from '{SOLUTION_NAME}'...", force: true);

            var entities = ExtractEntitiesFromSolution(zipBytes);

            if (entities.Count == 0)
            {
                return Success(
                    $"manage_commanding(resource='ribbon') list — 0 entities with ribbon customizations in '{SOLUTION_NAME}'.",
                    new ManageRibbonResult
                    {
                        Action = "list",
                        Status = "ok",
                        Entities = entities.Select(e => e.Name).ToList()
                    });
            }

            var entitySummary = string.Join(", ", entities.Select(e => $"{e.Name} ({e.ButtonCount} buttons)"));
            return Success(
                $"manage_commanding(resource='ribbon') list — {entities.Count} {(entities.Count == 1 ? "entity" : "entities")} with ribbon customizations: {entitySummary}.",
                new ManageRibbonResult
                {
                    Action = "list",
                    Status = "ok",
                    Entities = entities.Select(e => e.Name).ToList()
                });
        }

        private static Entity FindSolutionByName(IOrganizationService orgService, string solutionName)
        {
            if (orgService == null || string.IsNullOrWhiteSpace(solutionName))
                return null;
            var q = new Microsoft.Xrm.Sdk.Query.QueryExpression("solution")
            {
                NoLock = true,
                TopCount = 1,
                ColumnSet = new Microsoft.Xrm.Sdk.Query.ColumnSet("solutionid", "uniquename", "friendlyname", "ismanaged")
            };
            var orFilter = new Microsoft.Xrm.Sdk.Query.FilterExpression(Microsoft.Xrm.Sdk.Query.LogicalOperator.Or);
            orFilter.AddCondition("uniquename", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, solutionName);
            orFilter.AddCondition("friendlyname", Microsoft.Xrm.Sdk.Query.ConditionOperator.Equal, solutionName);
            q.Criteria.AddFilter(orFilter);
            return orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
        }

        // ── Action: buttons ──────────────────────────────────────────────

        // Surface → (RibbonLocationFilter, GroupId suffix containing devkit buttons)
        // form      → Form    → Mscrm.Form.{entity}.MainTab.Save.Controls
        // main_grid → HomepageGrid → Mscrm.HomepageGrid.{entity}.MainTab.Actions.Controls
        // sub_grid  → SubGrid → Mscrm.SubGrid.{entity}.MainTab.Actions.Controls
        private static readonly Dictionary<string, (RibbonLocationFilters Filter, string GroupSuffix)> SurfaceRibbonMap = new()
        {
            ["form"]      = (RibbonLocationFilters.Form,     "MainTab.Save"),
            ["main_grid"] = (RibbonLocationFilters.HomepageGrid, "MainTab.Actions"),
            ["sub_grid"]  = (RibbonLocationFilters.SubGrid,  "MainTab.Actions"),
        };

        private CallToolResult ListRibbonButtons(
            string entityName,
            string surface = "",
            bool customOnly = false,
            string nameFilter = "",
            string detailLevel = "")
        {
            var normalizedSurface = string.IsNullOrWhiteSpace(surface) ? "all" : surface.Trim().ToLowerInvariant();
            if (normalizedSurface != "all" && !SurfaceRibbonMap.ContainsKey(normalizedSurface))
            {
                return Error(
                    $"Invalid surface '{surface.Trim()}' for action='buttons'.",
                    "Valid values: 'all', 'form', 'main_grid', 'sub_grid'.");
            }

            var normalizedDetail = (detailLevel ?? "").Trim().ToLowerInvariant();
            if (normalizedDetail is not ("" or "compact" or "full"))
            {
                return Error(
                    $"Invalid detail_level '{detailLevel.Trim()}' for action='buttons'.",
                    "Valid values: 'compact', 'full'.");
            }

            var trimmedFilter = (nameFilter ?? "").Trim();
            var hasFilter = normalizedSurface != "all" || customOnly || !string.IsNullOrEmpty(trimmedFilter);
            var useCompact = normalizedDetail == "compact" || (string.IsNullOrEmpty(normalizedDetail) && hasFilter);

            var surfacesToInspect = normalizedSurface == "all"
                ? SurfaceRibbonMap.ToList()
                : [new KeyValuePair<string, (RibbonLocationFilters Filter, string GroupSuffix)>(normalizedSurface, SurfaceRibbonMap[normalizedSurface])];

            var allSurfaces = new List<RibbonSurfaceButtons>();

            var isApplicationRibbon = RibbonXmlHelpers.IsApplicationRibbon(entityName);
            var reporter = McpProgressContext.Current;
            var totalSteps = isApplicationRibbon ? 2 : surfacesToInspect.Count + 1;
            reporter.Report(1, totalSteps, $"Loading DevKit ribbon metadata for '{entityName}'...", force: true);

            var preferredLcid = TryGetBaseLanguageCode(_orgService);

            // Load hidden buttons, custom buttons (including custom groups), and LocLabels from read-only ribbon layer
            LoadDevKitRibbonData(entityName, out var hiddenBySurface, out var customBySurface, out var locLabels, preferredLcid);
            var unmanagedLabels = RibbonLayerReader.ReadUnmanagedLocLabels(_orgService, entityName, preferredLcid);
            foreach (var (k, v) in unmanagedLabels)
                locLabels.TryAdd(k, v);
            var managedLabels = RibbonLayerReader.ReadManagedLocLabels(_orgService, entityName, preferredLcid);
            foreach (var (k, v) in managedLabels)
                locLabels.TryAdd(k, v);
            var provenance = RibbonLayerReader.ReadManagedProvenance(_orgService, entityName);

            string appRibbonXml = null;
            if (isApplicationRibbon)
            {
                reporter.Report(2, totalSteps, "Inspecting ApplicationRibbon controls...", force: true);
                var appResponse = _orgService.Execute(new RetrieveApplicationRibbonRequest()) as RetrieveApplicationRibbonResponse;
                var compressedApp = appResponse?.CompressedApplicationRibbonXml;
                appRibbonXml = compressedApp is { Length: > 0 } ? UnzipApplicationRibbonXml(compressedApp) : null;
            }

            var entityToken = RibbonXmlHelpers.ResolveLocationEntityToken(entityName);
            var surfaceIndex = 0;
            foreach (var (surfaceName, (filter, groupSuffix)) in surfacesToInspect)
            {
                surfaceIndex++;
                if (!isApplicationRibbon)
                    reporter.Report(1 + surfaceIndex, totalSteps, $"Inspecting '{surfaceName}' ribbon buttons for '{entityName}' ({surfaceIndex}/{surfacesToInspect.Count})...", force: true);
                try
                {
                    var surfaceResult = new RibbonSurfaceButtons { Surface = surfaceName };
                    hiddenBySurface.TryGetValue(surfaceName, out var hiddenForSurface);
                    hiddenForSurface ??= [];
                    customBySurface.TryGetValue(surfaceName, out var customForSurface);
                    customForSurface ??= [];

                    string xml;
                    if (isApplicationRibbon)
                    {
                        xml = appRibbonXml;
                    }
                    else
                    {
                        var request = new RetrieveEntityRibbonRequest
                        {
                            EntityName = entityName,
                            RibbonLocationFilter = filter
                        };
                        var response = _orgService.Execute(request) as RetrieveEntityRibbonResponse;
                        var compressed = response?.CompressedEntityXml;
                        xml = compressed is { Length: > 0 } ? UnzipRibbonXml(compressed) : null;
                    }

                    surfaceResult.Items = xml == null
                        ? []
                        : ParseButtonsFromRibbonWithProvenance(xml, entityToken, groupSuffix, locLabels, provenance, GetSurfacePrefix(filter), preferredLcid);

                    // Append custom controls placed in non-default groups (e.g. ExportData, Management) that weren't in the default group
                    foreach (var customBtn in customForSurface)
                    {
                        if (!surfaceResult.Items.Any(b => string.Equals(b.Id, customBtn.Id, StringComparison.OrdinalIgnoreCase)))
                            surfaceResult.Items.Add(customBtn);
                    }

                    // Append hidden buttons that no longer appear in the merged ribbon XML
                    foreach (var hiddenBtn in hiddenForSurface)
                    {
                        if (!surfaceResult.Items.Any(b => string.Equals(b.Id, hiddenBtn.Id, StringComparison.OrdinalIgnoreCase)))
                            surfaceResult.Items.Add(hiddenBtn);
                    }

                    // Re-sort after appending custom/hidden buttons
                    var items = surfaceResult.Items.OrderBy(b => b.Sequence ?? 0).ThenBy(b => b.IsHide ? 1 : 0).AsEnumerable();

                    if (customOnly)
                        items = items.Where(b => b.IsCustom || b.IsHide);

                    if (!string.IsNullOrEmpty(trimmedFilter))
                    {
                        items = items.Where(b =>
                            (b.Id != null && b.Id.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase)) ||
                            (b.Label != null && b.Label.Contains(trimmedFilter, StringComparison.OrdinalIgnoreCase)));
                    }

                    if (useCompact)
                    {
                        surfaceResult.Items = items.Select(b => new RibbonButtonInfo
                        {
                            Id = b.Id,
                            Label = b.Label,
                            IsCustom = b.IsCustom,
                            IsHide = b.IsHide,
                            Command = b.Command
                        }).ToList();
                    }
                    else
                    {
                        surfaceResult.Items = items.ToList();
                    }

                    allSurfaces.Add(surfaceResult);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"ListRibbonButtons stage=surface({surfaceName}, filter={filter}, groupSuffix={groupSuffix}): {ex.GetType().Name} {ex.Message}", ex);
                }
            }

            var countSummary = string.Join(", ", allSurfaces.Select(s => $"{s.Surface}={s.Items.Count}"));
            return Success(
                $"manage_commanding(resource='ribbon') buttons — {entityName}: {countSummary}.",
                new ManageRibbonResult
                {
                    Action = "buttons",
                    EntityName = entityName,
                    Status = "ok",
                    Buttons = allSurfaces
                });
        }

        private static int TryGetBaseLanguageCode(IOrganizationService orgService)
        {
            if (orgService == null)
                return 1033;
            try
            {
                var lcid = McpHelper.GetBaseLanguageCode(orgService);
                return lcid > 0 ? lcid : 1033;
            }
            catch
            {
                return 1033;
            }
        }

        private void LoadDevKitRibbonData(string entityName,
            out Dictionary<string, List<RibbonButtonInfo>> hiddenBySurface,
            out Dictionary<string, List<RibbonButtonInfo>> customBySurface,
            out Dictionary<string, string> locLabels,
            int preferredLcid = 1033)
        {
            hiddenBySurface = new Dictionary<string, List<RibbonButtonInfo>>(StringComparer.OrdinalIgnoreCase);
            customBySurface = new Dictionary<string, List<RibbonButtonInfo>>(StringComparer.OrdinalIgnoreCase);
            locLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var (layerReadOk, ribbonDiffXml) = RibbonLayerReader.TryReadUnmanagedRibbonLayer(_orgService, entityName);
            if (!layerReadOk)
            {
                if (_options.DryRun)
                    return;

                // Fall back to solution export only when direct ribbon tables are unavailable/unmocked.
                try
                {
                    var fetcher = new RibbonSolutionFetcher(_orgService, _context);
                    ribbonDiffXml = fetcher.FetchExistingRibbonDiffXml(entityName);
                }
                catch
                {
                    return;
                }
            }
            if (string.IsNullOrWhiteSpace(ribbonDiffXml)) return;

            var doc = XDocument.Parse(ribbonDiffXml);

            // LocLabels: Id → preferred LCID (org base language / 1033) Title/@description
            foreach (var (id, desc) in RibbonLayerReader.ExtractLocLabelsFromDocument(doc, entityName, preferredLcid))
                locLabels[id] = desc;

            // CustomAction: capture top-level custom Button/FlyoutAnchor/SplitButton controls (covers custom groups like ExportData/Management)
            foreach (var caEl in doc.Descendants("CustomAction"))
            {
                var location = (string)caEl.Attribute("Location") ?? "";
                var surface = DetectSurfaceFromButtonId(location, entityName);
                if (surface == null) continue;

                var uiDef = caEl.Element("CommandUIDefinition");
                if (uiDef == null) continue;

                foreach (var ctrl in uiDef.Elements())
                {
                    var tagName = ctrl.Name.LocalName;
                    if (tagName != "Button" && tagName != "FlyoutAnchor" && tagName != "SplitButton")
                        continue;

                    var id = (string)ctrl.Attribute("Id") ?? "";
                    if (string.IsNullOrWhiteSpace(id)) continue;

                    var seqStr = (string)ctrl.Attribute("Sequence") ?? (string)caEl.Attribute("Sequence") ?? "0";
                    if (!int.TryParse(seqStr, out var seq)) seq = 0;

                    var labelText = (string)ctrl.Attribute("LabelText") ?? "";
                    var label = ResolveLabel(labelText, id, locLabels);
                    var command = ((string)ctrl.Attribute("Command"))?.Trim();

                    if (!customBySurface.ContainsKey(surface))
                        customBySurface[surface] = [];

                    customBySurface[surface].Add(new RibbonButtonInfo
                    {
                        Id = id,
                        Command = string.IsNullOrWhiteSpace(command) ? null : command,
                        Sequence = seq,
                        Label = label,
                        IsOob = false,
                        IsCustom = true,
                        IsHide = false,
                        Origin = "custom",
                        Group = ExtractGroupNameFromLocation(location),
                        Location = string.IsNullOrWhiteSpace(location) ? null : location
                    });
                }
            }

            // HideCustomAction: Location = hidden button ID
            foreach (var hideEl in doc.Descendants("HideCustomAction"))
            {
                var buttonId = (string)hideEl.Attribute("Location") ?? "";
                if (string.IsNullOrWhiteSpace(buttonId)) continue;

                var surface = DetectSurfaceFromButtonId(buttonId, entityName);
                if (surface == null) continue;

                if (!hiddenBySurface.ContainsKey(surface))
                    hiddenBySurface[surface] = [];

                hiddenBySurface[surface].Add(new RibbonButtonInfo
                {
                    Id = buttonId,
                    Sequence = 0,
                    Label = ExtractReadableNameFromId(buttonId),
                    IsOob = true,
                    IsCustom = false,
                    IsHide = true
                });
            }
        }

        private static string DetectSurfaceFromButtonId(string buttonId, string entityName)
        {
            // e.g. "Mscrm.Form.v4_mcp.Activate" or "Mscrm.Form.{!EntityLogicalName}.MainTab.ExportData.Controls._children" → form
            // "Mscrm.HomepageGrid.v4_mcp.xxx" → main_grid
            // "Mscrm.SubGrid.v4_mcp.xxx" → sub_grid
            if (buttonId.StartsWith($"Mscrm.Form.{entityName}.", StringComparison.OrdinalIgnoreCase) ||
                buttonId.StartsWith("Mscrm.Form.", StringComparison.OrdinalIgnoreCase) ||
                buttonId.IndexOf(".Form.", StringComparison.OrdinalIgnoreCase) >= 0)
                return "form";
            if (buttonId.StartsWith("Mscrm.HomepageGrid.", StringComparison.OrdinalIgnoreCase) ||
                buttonId.IndexOf(".HomepageGrid.", StringComparison.OrdinalIgnoreCase) >= 0)
                return "main_grid";
            if (buttonId.StartsWith("Mscrm.SubGrid.", StringComparison.OrdinalIgnoreCase) ||
                buttonId.IndexOf(".SubGrid.", StringComparison.OrdinalIgnoreCase) >= 0)
                return "sub_grid";

            return null;
        }

        private static List<RibbonButtonInfo> ParseButtonsFromRibbon(string ribbonXml, string entityName, string groupSuffix, Dictionary<string, string> locLabels = null) =>
            ParseButtonsFromRibbonWithProvenance(ribbonXml, entityName, groupSuffix, locLabels, provenance: null);

        private static string GetSurfacePrefix(RibbonLocationFilters filter) => filter switch
        {
            RibbonLocationFilters.Form => "Mscrm.Form.",
            RibbonLocationFilters.HomepageGrid => "Mscrm.HomepageGrid.",
            RibbonLocationFilters.SubGrid => "Mscrm.SubGrid.",
            _ => null
        };

        private static string ExtractGroupNameFromLocation(string locationOrGroupId)
        {
            if (string.IsNullOrWhiteSpace(locationOrGroupId)) return null;
            const string marker = ".MainTab.";
            var idx = locationOrGroupId.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            var rest = locationOrGroupId.Substring(idx + marker.Length);
            var dot = rest.IndexOf('.');
            var groupName = dot >= 0 ? rest.Substring(0, dot) : rest;
            return string.IsNullOrWhiteSpace(groupName) ? null : groupName;
        }

        private static List<RibbonButtonInfo> ParseButtonsFromRibbonWithProvenance(
            string ribbonXml,
            string entityName,
            string groupSuffix,
            Dictionary<string, string> locLabels,
            Dictionary<string, string> provenance,
            string surfacePrefix = null,
            int preferredLcid = 1033)
        {
            var doc = XDocument.Parse(ribbonXml);

            var effectiveLocLabels = locLabels != null
                ? new Dictionary<string, string>(locLabels, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in RibbonLayerReader.ExtractLocLabelsFromDocument(doc, entityName, preferredLcid))
                effectiveLocLabels.TryAdd(k, v);
            var targetGroupIdSuffix = $".{entityName}.{groupSuffix}";
            var entityMainTabSegment = $".{entityName}.MainTab.";
            var surfaceTabPrefix = string.IsNullOrWhiteSpace(surfacePrefix)
                ? null
                : $"{surfacePrefix}{entityName}.MainTab.";

            var groups = doc.Descendants("Group")
                .Where(g =>
                {
                    var id = (string)g.Attribute("Id") ?? "";
                    if (surfaceTabPrefix != null)
                        return id.StartsWith(surfaceTabPrefix, StringComparison.OrdinalIgnoreCase)
                            || id.EndsWith(targetGroupIdSuffix, StringComparison.OrdinalIgnoreCase)
                            || (id.Contains(entityMainTabSegment, StringComparison.OrdinalIgnoreCase)
                                && !id.StartsWith("Mscrm.", StringComparison.OrdinalIgnoreCase));
                    return id.EndsWith(targetGroupIdSuffix, StringComparison.OrdinalIgnoreCase)
                        || id.Contains(entityMainTabSegment, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();

            if (groups.Count == 0)
                return [];

            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<RibbonButtonInfo>();
            foreach (var group in groups)
            {
                var groupId = (string)group.Attribute("Id") ?? "";
                var groupName = ExtractGroupNameFromLocation(groupId);
                var groupLocation = string.IsNullOrWhiteSpace(groupId) ? null : $"{groupId}.Controls._children";
                var controls = group.Element("Controls");
                if (controls == null)
                    continue;

                foreach (var el in controls.Elements())
                {
                    var tagName = el.Name.LocalName;
                    if (tagName != "Button" && tagName != "FlyoutAnchor" && tagName != "SplitButton")
                        continue;

                    var id = (string)el.Attribute("Id") ?? "";
                    if (!string.IsNullOrWhiteSpace(id) && !seenIds.Add(id))
                        continue;

                    var command = ((string)el.Attribute("Command"))?.Trim();
                    var seqStr = (string)el.Attribute("Sequence") ?? "0";
                    if (!int.TryParse(seqStr, out var seq)) seq = 0;

                    var labelText = (string)el.Attribute("LabelText") ?? "";
                    var label = ResolveLabel(labelText, id, effectiveLocLabels);

                    var solutionName = (string)el.Attribute("SolutionUniqueName") ?? "";
                    var isOob = solutionName.Equals("System", StringComparison.OrdinalIgnoreCase);
                    var isCustom = !isOob;
                    string managedSolution = null;
                    if (provenance != null && provenance.TryGetValue(id, out var provSol))
                        managedSolution = provSol;
                    var origin = managedSolution != null ? "managed" : (isOob ? "oob" : "custom");

                    result.Add(new RibbonButtonInfo
                    {
                        Id = id,
                        Command = string.IsNullOrWhiteSpace(command) ? null : command,
                        Sequence = seq,
                        Label = label,
                        IsOob = isOob,
                        IsCustom = isCustom,
                        IsHide = false,
                        ManagedSolutionName = managedSolution,
                        Origin = origin,
                        Group = groupName,
                        Location = groupLocation
                    });
                }
            }

            return result.OrderBy(b => b.Sequence ?? 0).ToList();
        }

        // ── Action: detail ───────────────────────────────────────────────

        private CallToolResult DetailRibbon(string entityName)
        {
            var (layerReadOk, ribbonXml) = RibbonLayerReader.TryReadUnmanagedRibbonLayer(_orgService, entityName);
            if (!layerReadOk)
            {
                var fetcher = new RibbonSolutionFetcher(_orgService, _context);
                ribbonXml = _options.DryRun
                    ? fetcher.ReadRibbonWithoutMutation(entityName)
                    : fetcher.FetchExistingRibbonDiffXml(entityName);
            }

            if (ribbonXml == null)
            {
                return Success(
                    $"manage_commanding(resource='ribbon') detail — {entityName}\n" +
                    $"No ribbon customizations found for '{entityName}' in solution '{SOLUTION_NAME}'.\n" +
                    $"Hint: Use manage_commanding(resource='ribbon', action='update', entity_name='{entityName}', operations=[...]) to create ribbon buttons.",
                    new ManageRibbonResult
                    {
                        Action = "detail",
                        EntityName = entityName,
                        Status = "empty"
                    });
            }

            // Pretty-print the XML
            var doc = XDocument.Parse(ribbonXml);
            var prettyXml = doc.ToString(SaveOptions.None);

            var customActionCount = doc.Descendants("CustomAction").Count();
            var commandCount = doc.Descendants("CommandDefinition").Count();
            var enableRuleCount = doc.Descendants("EnableRule").Count();
            var locLabelCount = doc.Descendants("LocLabel").Count();

            const int ribbonXmlOffloadByteLimit = 24 * 1024;
            if (Encoding.UTF8.GetByteCount(prettyXml) > ribbonXmlOffloadByteLimit && !_options.DryRun)
            {
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(_workspaceFolder, _envFolder, "ribbon", entityName);
                var offloadPath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, Guid.NewGuid(), "ribbondiff.xml", prettyXml);
                return Success(
                    $"manage_commanding(resource='ribbon') detail — {entityName}: {customActionCount} CustomAction, {commandCount} CommandDefinition, {enableRuleCount} EnableRule, {locLabelCount} LocLabel (RibbonDiffXml {prettyXml.Length:N0} chars written to '{offloadPath}').",
                    new ManageRibbonResult
                    {
                        Action = "detail",
                        EntityName = entityName,
                        Status = "ok",
                        FilePath = offloadPath
                    },
                    hint: McpFileOffloadHint.InspectFile(offloadPath));
            }

            return Success(
                $"manage_commanding(resource='ribbon') detail — {entityName}: {customActionCount} CustomAction, {commandCount} CommandDefinition, {enableRuleCount} EnableRule, {locLabelCount} LocLabel.",
                new ManageRibbonResult
                {
                    Action = "detail",
                    EntityName = entityName,
                    Status = "ok",
                    RibbonDiffXml = prettyXml
                });
        }

        // ── Zip helpers ──────────────────────────────────────────────────

        private static string UnzipRibbonXml(byte[] data)
        {
            using var memStream = new MemoryStream(data);
            using var zip = new ZipArchive(memStream, ZipArchiveMode.Read);
            var entry = zip.GetEntry("RibbonXml.xml");
            // A filter can legitimately return a zip without RibbonXml.xml (no ribbon data for that surface).
            if (entry == null)
                return null;
            using var strm = entry.Open();
            using var reader = new StreamReader(strm, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private static string UnzipApplicationRibbonXml(byte[] data)
        {
            using var memStream = new MemoryStream(data);
            using var zip = new ZipArchive(memStream, ZipArchiveMode.Read);
            var entry = zip.GetEntry("RibbonXml.xml") ??
                        zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                return null;
            using var strm = entry.Open();
            using var reader = new StreamReader(strm, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private static List<(string Name, int ButtonCount)> ExtractEntitiesFromSolution(byte[] zipBytes)
        {
            var result = new List<(string Name, int ButtonCount)>();

            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

            var entry = archive.Entries
                .FirstOrDefault(e => e.FullName.Equals("customizations.xml", StringComparison.OrdinalIgnoreCase));
            if (entry == null) return result;

            using var stream = entry.Open();
            var doc = XDocument.Load(stream);

            var rootRibbon = doc.Root?.Element("RibbonDiffXml");
            if (rootRibbon != null)
            {
                var rootButtonCount = rootRibbon.Element("CustomActions")?.Elements("CustomAction").Count() ?? 0;
                var rootHideCount = rootRibbon.Element("CustomActions")?.Elements("HideCustomAction").Count() ?? 0;
                if (rootButtonCount > 0 || rootHideCount > 0)
                    result.Add((RibbonXmlHelpers.ApplicationRibbonTarget, rootButtonCount));
            }

            foreach (var entityNode in doc.Descendants("Entity"))
            {
                var nameEl = entityNode.Element("Name");
                if (nameEl == null) continue;

                var ribbonEl = entityNode.Element("RibbonDiffXml");
                var buttonCount = ribbonEl?.Element("CustomActions")?.Elements("CustomAction").Count() ?? 0;

                result.Add((nameEl.Value, buttonCount));
            }

            return result;
        }
    }
}
