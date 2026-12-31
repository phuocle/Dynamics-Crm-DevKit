using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon
{
    /// <summary>
    /// Handles structural RibbonDiffXml operations (Tab, Group, Scaling/MaxSize/Scale, TabDisplayRules)
    /// and safe &lt;Url&gt; command action compilation with atomic pre-mutation validation.
    /// </summary>
    internal sealed class RibbonStructureOperations
    {
        private readonly IRibbonValidation _validation;
        private readonly int _lcid;

        private static readonly HashSet<string> UrlDisallowedCrmParams = new(StringComparer.Ordinal)
        {
            "SelectedControlSelectedItemReferences",
            "SelectedControlAllItemReferences",
            "SelectedControlUnselectedItemReferences"
        };

        private static readonly HashSet<string> ValidAppliesTo = new(StringComparer.OrdinalIgnoreCase)
        {
            "PrimaryEntity",
            "SelectedEntity"
        };

        private static readonly Regex ContextRegex = new(@"^[a-zA-Z_][a-zA-Z_0-9]*$", RegexOptions.Compiled);

        public RibbonStructureOperations(IRibbonValidation validation, int lcid)
        {
            _validation = validation;
            _lcid = lcid;
        }

        // ── Tab Operations (L338.1) ──────────────────────────────────────

        public (string error, string hint, string summary) ExecuteAddTab(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var tabId = (RibbonXmlHelpers.GetJsonString(op, "tab_id") ?? RibbonXmlHelpers.GetJsonString(op, "id"))?.Trim();
            var title = (RibbonXmlHelpers.GetJsonString(op, "title") ?? RibbonXmlHelpers.GetJsonString(op, "label"))?.Trim();
            var surface = RibbonXmlHelpers.GetJsonString(op, "surface")?.Trim()?.ToLowerInvariant();
            var explicitLocation = RibbonXmlHelpers.GetJsonString(op, "location")?.Trim();

            if (string.IsNullOrWhiteSpace(tabId))
                return ("add_tab requires 'tab_id' (or 'id').", "Provide a unique Tab Id, e.g. \"tab_id\":\"devkit.account.CustomTab\".", null);
            if (string.IsNullOrWhiteSpace(title))
                return ("add_tab requires 'title' (or 'label').", "Provide a display title for the tab.", null);

            var location = ResolveTabLocation(entityName, surface, explicitLocation, out var locErr, out var locHint);
            if (locErr != null) return (locErr, locHint, null);

            if (FindTabById(ribbonDoc, tabId) != null)
                return ($"Tab '{tabId}' already exists in RibbonDiffXml.",
                        "Use 'update_tab' to modify an existing tab, or choose a unique 'tab_id'.", null);

            var sequence = RibbonXmlHelpers.GetJsonInt(op, "sequence", 100);
            if (sequence < 0)
                return ("add_tab 'sequence' must be a non-negative integer.", "Pass sequence >= 0.", null);

            var description = RibbonXmlHelpers.GetJsonString(op, "description")?.Trim();
            var command = RibbonXmlHelpers.GetJsonString(op, "command")?.Trim();
            var cssClass = RibbonXmlHelpers.GetJsonString(op, "css_class")?.Trim();

            var (titleTranslations, trErr, trHint) = RibbonXmlHelpers.ReadTranslations(op, "translations");
            if (trErr != null) return (trErr, trHint, null);

            // Build optional custom GroupTemplates in memory first
            var newTemplateElements = new List<XElement>();
            var templateLayouts = CollectTemplateLayouts(ribbonDoc);
            if (op.TryGetProperty("group_templates", out var templatesProp))
            {
                if (templatesProp.ValueKind != JsonValueKind.Array)
                    return ("add_tab 'group_templates' must be a JSON array.", "Pass an array of { id, layouts: [{ title }] } objects.", null);

                foreach (var gtObj in templatesProp.EnumerateArray())
                {
                    var (gtEl, gtId, layouts, gtErr) = ParseGroupTemplate(gtObj);
                    if (gtErr != null) return (gtErr, "Each group_template needs 'id' and 'layouts' with non-empty 'title'.", null);
                    newTemplateElements.Add(gtEl);
                    templateLayouts[gtId] = layouts;
                }
            }

            // Parse optional groups in memory first
            var existingGroupIds = CollectAllGroupIds(ribbonDoc);
            var tabGroupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var groupTemplatesById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var groupElements = new List<XElement>();
            var groupLabelsToUpsert = new List<(string Id, string Title, string Description, Dictionary<int, string> Translations)>();

            if (op.TryGetProperty("groups", out var groupsProp))
            {
                if (groupsProp.ValueKind != JsonValueKind.Array)
                    return ("add_tab 'groups' must be a JSON array.", "Pass an array of group objects with 'group_id' and 'title'.", null);

                var idx = 0;
                foreach (var grpObj in groupsProp.EnumerateArray())
                {
                    var (grpEl, grpId, grpTitle, grpDesc, grpTemplate, grpTrans, grpErr, grpHint) =
                        BuildGroupElement(grpObj, $"groups[{idx}]", existingGroupIds, tabGroupIds);
                    if (grpErr != null) return (grpErr, grpHint, null);

                    tabGroupIds.Add(grpId);
                    groupTemplatesById[grpId] = grpTemplate;
                    groupElements.Add(grpEl);
                    groupLabelsToUpsert.Add((grpId, grpTitle, grpDesc, grpTrans));
                    idx++;
                }
            }

            // Parse optional scaling in memory first (validates all GroupId refs, Size vs layouts, unique IDs, Scale ordering)
            var scalingEl = new XElement("Scaling", new XAttribute("Id", $"{tabId}.Scaling"));
            if (op.TryGetProperty("scaling", out var scalingProp))
            {
                if (scalingProp.ValueKind != JsonValueKind.Object)
                    return ("add_tab 'scaling' must be a JSON object with 'max_sizes' and/or 'scales'.",
                            "Pass \"scaling\": { \"max_sizes\": [...], \"scales\": [...] }.", null);

                var (maxSizes, scales, scaleErr, scaleHint) =
                    BuildScalingEntries(tabId, scalingProp, tabGroupIds, groupTemplatesById, templateLayouts);
                if (scaleErr != null) return (scaleErr, scaleHint, null);

                foreach (var ms in maxSizes) scalingEl.Add(ms);
                foreach (var sc in scales) scalingEl.Add(sc);
            }

            // All validations passed — now commit to ribbonDoc atomically
            if (newTemplateElements.Count > 0)
            {
                var templatesEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "Templates");
                var ribbonTemplatesEl = templatesEl.Element("RibbonTemplates");
                if (ribbonTemplatesEl == null)
                {
                    ribbonTemplatesEl = new XElement("RibbonTemplates", new XAttribute("Id", "Mscrm.Templates"));
                    templatesEl.Add(ribbonTemplatesEl);
                }
                foreach (var gtEl in newTemplateElements)
                {
                    var gtId = (string)gtEl.Attribute("Id");
                    ribbonTemplatesEl.Elements("GroupTemplate")
                        .Where(e => string.Equals((string)e.Attribute("Id"), gtId, StringComparison.OrdinalIgnoreCase))
                        .Remove();
                    ribbonTemplatesEl.Add(gtEl);
                }
            }

            var groupsEl = new XElement("Groups", new XAttribute("Id", $"{tabId}.Groups"));
            foreach (var g in groupElements) groupsEl.Add(g);

            var tabEl = new XElement("Tab",
                new XAttribute("Id", tabId),
                new XAttribute("Title", $"$LocLabels:{tabId}.Title"),
                new XAttribute("Sequence", sequence));
            if (!string.IsNullOrWhiteSpace(command)) tabEl.Add(new XAttribute("Command", command));
            if (!string.IsNullOrWhiteSpace(description)) tabEl.Add(new XAttribute("Description", $"$LocLabels:{tabId}.Description"));
            if (!string.IsNullOrWhiteSpace(cssClass)) tabEl.Add(new XAttribute("CssClass", cssClass));
            tabEl.Add(scalingEl);
            tabEl.Add(groupsEl);

            var customActionId = $"{tabId}.CustomAction";
            var customActionsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CustomActions");
            customActionsEl.Add(new XElement("CustomAction",
                new XAttribute("Id", customActionId),
                new XAttribute("Location", location),
                new XAttribute("Sequence", sequence),
                new XElement("CommandUIDefinition", tabEl)));

            RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{tabId}.Title", title, titleTranslations, mergeExisting: false);
            if (!string.IsNullOrWhiteSpace(description))
                RibbonXmlHelpers.UpsertLocLabel(ribbonDoc.Root, _lcid, $"{tabId}.Description", description);

            foreach (var (grpId, grpTitle, grpDesc, grpTrans) in groupLabelsToUpsert)
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{grpId}.Title", grpTitle, grpTrans, mergeExisting: false);
                if (!string.IsNullOrWhiteSpace(grpDesc))
                    RibbonXmlHelpers.UpsertLocLabel(ribbonDoc.Root, _lcid, $"{grpId}.Description", grpDesc);
            }

            return (null, null, $"add_tab: '{tabId}' (groups={groupElements.Count}, maxSizes={scalingEl.Elements("MaxSize").Count()}, scales={scalingEl.Elements("Scale").Count()})");
        }

        public (string error, string hint, string summary) ExecuteUpdateTab(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var tabId = (RibbonXmlHelpers.GetJsonString(op, "tab_id") ?? RibbonXmlHelpers.GetJsonString(op, "id"))?.Trim();
            if (string.IsNullOrWhiteSpace(tabId))
                return ("update_tab requires 'tab_id' (or 'id').", "Provide the Id of an existing custom Tab.", null);

            var tabEl = FindTabById(ribbonDoc, tabId);
            if (tabEl == null)
                return ($"Tab '{tabId}' not found in RibbonDiffXml.", "Add the tab with 'add_tab' first, or check the Tab Id.", null);

            var newTitle = (RibbonXmlHelpers.GetJsonString(op, "title") ?? RibbonXmlHelpers.GetJsonString(op, "label"))?.Trim();
            var newDesc = RibbonXmlHelpers.GetJsonString(op, "description")?.Trim();
            var newCommand = RibbonXmlHelpers.GetJsonString(op, "command")?.Trim();
            var newCssClass = RibbonXmlHelpers.GetJsonString(op, "css_class")?.Trim();
            var hasSequence = op.TryGetProperty("sequence", out _);
            var newSequence = hasSequence ? RibbonXmlHelpers.GetJsonInt(op, "sequence", -1) : 0;
            if (hasSequence && newSequence < 0)
                return ("update_tab 'sequence' must be a non-negative integer.", "Pass sequence >= 0.", null);

            var (titleTranslations, trErr, trHint) = RibbonXmlHelpers.ReadTranslations(op, "translations");
            if (trErr != null) return (trErr, trHint, null);

            // Validate optional scaling before mutating anything
            List<XElement> newMaxSizes = null;
            List<XElement> newScales = null;
            if (op.TryGetProperty("scaling", out var scalingProp))
            {
                if (scalingProp.ValueKind != JsonValueKind.Object)
                    return ("update_tab 'scaling' must be a JSON object.", "Pass \"scaling\": { \"max_sizes\": [...], \"scales\": [...] }.", null);

                var (tabGroupIds, groupTemplatesById) = CollectTabGroups(ribbonDoc, tabEl, tabId);
                var templateLayouts = CollectTemplateLayouts(ribbonDoc);
                var (ms, sc, scaleErr, scaleHint) = BuildScalingEntries(tabId, scalingProp, tabGroupIds, groupTemplatesById, templateLayouts);
                if (scaleErr != null) return (scaleErr, scaleHint, null);
                newMaxSizes = ms;
                newScales = sc;
            }

            var updated = new List<string>();
            if (!string.IsNullOrWhiteSpace(newTitle) || (titleTranslations?.Count > 0))
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{tabId}.Title", newTitle, titleTranslations, mergeExisting: true);
                tabEl.SetAttributeValue("Title", $"$LocLabels:{tabId}.Title");
                if (!string.IsNullOrWhiteSpace(newTitle)) updated.Add("title");
                if (titleTranslations?.Count > 0) updated.Add("translations");
            }
            if (!string.IsNullOrWhiteSpace(newDesc))
            {
                RibbonXmlHelpers.UpsertLocLabel(ribbonDoc.Root, _lcid, $"{tabId}.Description", newDesc);
                tabEl.SetAttributeValue("Description", $"$LocLabels:{tabId}.Description");
                updated.Add("description");
            }
            if (!string.IsNullOrWhiteSpace(newCommand))
            {
                tabEl.SetAttributeValue("Command", newCommand);
                updated.Add("command");
            }
            if (!string.IsNullOrWhiteSpace(newCssClass))
            {
                tabEl.SetAttributeValue("CssClass", newCssClass);
                updated.Add("css_class");
            }
            if (hasSequence)
            {
                tabEl.SetAttributeValue("Sequence", newSequence);
                tabEl.Parent?.Parent?.SetAttributeValue("Sequence", newSequence);
                updated.Add($"sequence={newSequence}");
            }
            if (newMaxSizes != null && newScales != null)
            {
                ApplyScalingToTab(tabEl, tabId, newMaxSizes, newScales);
                updated.Add("scaling");
            }

            if (updated.Count == 0)
                return ("update_tab requires at least one updatable field.",
                        "Updatable fields: title, translations, description, sequence, command, css_class, scaling.", null);

            return (null, null, $"update_tab: '{tabId}' updated [{string.Join(", ", updated)}]");
        }

        public (string error, string hint, string summary) ExecuteRemoveTab(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var tabId = (RibbonXmlHelpers.GetJsonString(op, "tab_id") ?? RibbonXmlHelpers.GetJsonString(op, "id"))?.Trim();
            if (string.IsNullOrWhiteSpace(tabId))
                return ("remove_tab requires 'tab_id' (or 'id').", "Provide the Tab Id to remove.", null);

            var customActions = ribbonDoc.Root?.Element("CustomActions");
            if (customActions == null)
                return (null, null, $"remove_tab: '{tabId}' — not found (already clean)");

            var tabActions = customActions.Elements("CustomAction")
                .Where(ca => ca.Descendants("Tab").Any(t => string.Equals((string)t.Attribute("Id"), tabId, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            var childActions = customActions.Elements("CustomAction")
                .Where(ca =>
                {
                    var loc = ((string)ca.Attribute("Location"))?.Trim() ?? "";
                    return loc.Equals($"{tabId}.Groups._children", StringComparison.OrdinalIgnoreCase) ||
                           loc.Equals($"{tabId}.Scaling._children", StringComparison.OrdinalIgnoreCase);
                })
                .ToList();

            if (tabActions.Count == 0 && childActions.Count == 0)
                return (null, null, $"remove_tab: '{tabId}' — not found (already clean)");

            var labelIdsToClean = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                $"{tabId}.Title",
                $"{tabId}.Description"
            };
            foreach (var ca in tabActions.Concat(childActions))
            {
                foreach (var grp in ca.Descendants("Group"))
                {
                    var gId = (string)grp.Attribute("Id");
                    if (!string.IsNullOrWhiteSpace(gId))
                    {
                        labelIdsToClean.Add($"{gId}.Title");
                        labelIdsToClean.Add($"{gId}.Description");
                    }
                }
                ca.Remove();
            }

            CleanupUnreferencedLocLabels(ribbonDoc.Root, labelIdsToClean);
            return (null, null, $"remove_tab: '{tabId}' removed {tabActions.Count + childActions.Count} CustomAction(s)");
        }

        // ── Group Operations (L338.1) ────────────────────────────────────

        public (string error, string hint, string summary) ExecuteAddGroup(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var tabId = RibbonXmlHelpers.GetJsonString(op, "tab_id")?.Trim();
            var explicitLocation = RibbonXmlHelpers.GetJsonString(op, "location")?.Trim();
            var surface = RibbonXmlHelpers.GetJsonString(op, "surface")?.Trim()?.ToLowerInvariant();

            if (string.IsNullOrWhiteSpace(tabId) && string.IsNullOrWhiteSpace(explicitLocation) && string.IsNullOrWhiteSpace(surface))
                return ("add_group requires 'tab_id' (or 'location'/'surface').",
                        "Provide 'tab_id' of an existing Tab, or 'surface'/'location' for an OOB tab.", null);

            var existingGroupIds = CollectAllGroupIds(ribbonDoc);
            var (groupEl, groupId, groupTitle, groupDesc, groupTemplate, groupTrans, grpErr, grpHint) =
                BuildGroupElement(op, "add_group", existingGroupIds, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            if (grpErr != null) return (grpErr, grpHint, null);

            var existingTabEl = !string.IsNullOrWhiteSpace(tabId) ? FindTabById(ribbonDoc, tabId) : null;
            if (existingTabEl == null && string.IsNullOrWhiteSpace(explicitLocation) && string.IsNullOrWhiteSpace(surface))
            {
                return ($"Tab '{tabId}' not found in RibbonDiffXml.",
                        "Create the tab first with 'add_tab', or provide 'location'/'surface' when adding a group to an OOB tab.", null);
            }

            // Optional inline max_size validation before mutating
            XElement inlineMaxSize = null;
            if (op.TryGetProperty("max_size", out var msProp) && msProp.ValueKind != JsonValueKind.Null)
            {
                if (msProp.ValueKind != JsonValueKind.Object)
                    return ("add_group 'max_size' must be a JSON object with 'size' (and optional 'id', 'sequence').",
                            "Pass \"max_size\": { \"size\": \"LargeMedium\" }.", null);

                var msSize = RibbonXmlHelpers.GetJsonString(msProp, "size")?.Trim();
                if (string.IsNullOrWhiteSpace(msSize))
                    return ("add_group 'max_size' requires 'size'.", "Specify a layout size, e.g. \"LargeMedium\".", null);

                var templateLayouts = CollectTemplateLayouts(ribbonDoc);
                if (!string.IsNullOrWhiteSpace(groupTemplate) &&
                    templateLayouts.TryGetValue(groupTemplate, out var allowedSizes) &&
                    allowedSizes.Count > 0 &&
                    !allowedSizes.Contains(msSize))
                {
                    return ($"add_group max_size Size '{msSize}' does not match any Layout Title in GroupTemplate '{groupTemplate}' (valid: {string.Join(", ", allowedSizes)}).",
                            $"Use one of the template's layout titles: {string.Join(", ", allowedSizes)}.", null);
                }

                var msId = RibbonXmlHelpers.GetJsonString(msProp, "id")?.Trim() ?? $"{groupId}.MaxSize";
                var msSeq = RibbonXmlHelpers.GetJsonInt(msProp, "sequence", 10);
                inlineMaxSize = new XElement("MaxSize",
                    new XAttribute("Id", msId),
                    new XAttribute("GroupId", groupId),
                    new XAttribute("Sequence", msSeq),
                    new XAttribute("Size", msSize));
            }

            // Commit atomically
            if (existingTabEl != null)
            {
                var groupsEl = existingTabEl.Element("Groups");
                if (groupsEl == null)
                {
                    groupsEl = new XElement("Groups", new XAttribute("Id", $"{tabId}.Groups"));
                    existingTabEl.Add(groupsEl);
                }
                groupsEl.Add(groupEl);

                if (inlineMaxSize != null)
                {
                    var scalingEl = existingTabEl.Element("Scaling");
                    if (scalingEl == null)
                    {
                        scalingEl = new XElement("Scaling", new XAttribute("Id", $"{tabId}.Scaling"));
                        existingTabEl.AddFirst(scalingEl);
                    }
                    InsertMaxSizeBeforeScales(scalingEl, inlineMaxSize);
                }
            }
            else
            {
                var location = ResolveGroupLocation(entityName, tabId, surface, explicitLocation, out var locErr, out var locHint);
                if (locErr != null) return (locErr, locHint, null);

                var seq = RibbonXmlHelpers.GetJsonInt(op, "sequence", 10);
                var customActionsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "CustomActions");
                customActionsEl.Add(new XElement("CustomAction",
                    new XAttribute("Id", $"{groupId}.CustomAction"),
                    new XAttribute("Location", location),
                    new XAttribute("Sequence", seq),
                    new XElement("CommandUIDefinition", groupEl)));

                if (inlineMaxSize != null && !string.IsNullOrWhiteSpace(tabId))
                {
                    customActionsEl.Add(new XElement("CustomAction",
                        new XAttribute("Id", $"{groupId}.MaxSize.CustomAction"),
                        new XAttribute("Location", $"{tabId}.Scaling._children"),
                        new XAttribute("Sequence", seq),
                        new XElement("CommandUIDefinition", inlineMaxSize)));
                }
            }

            RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{groupId}.Title", groupTitle, groupTrans, mergeExisting: false);
            if (!string.IsNullOrWhiteSpace(groupDesc))
                RibbonXmlHelpers.UpsertLocLabel(ribbonDoc.Root, _lcid, $"{groupId}.Description", groupDesc);

            return (null, null, $"add_group: '{groupId}' added to '{tabId ?? explicitLocation ?? surface}'");
        }

        public (string error, string hint, string summary) ExecuteUpdateGroup(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var groupId = (RibbonXmlHelpers.GetJsonString(op, "group_id") ?? RibbonXmlHelpers.GetJsonString(op, "id"))?.Trim();
            if (string.IsNullOrWhiteSpace(groupId))
                return ("update_group requires 'group_id' (or 'id').", "Provide the Id of an existing Group.", null);

            var groupEl = FindGroupById(ribbonDoc, groupId);
            if (groupEl == null)
                return ($"Group '{groupId}' not found in RibbonDiffXml.", "Add the group first with 'add_group'.", null);

            var newTitle = (RibbonXmlHelpers.GetJsonString(op, "title") ?? RibbonXmlHelpers.GetJsonString(op, "label"))?.Trim();
            var newDesc = RibbonXmlHelpers.GetJsonString(op, "description")?.Trim();
            var newTemplate = RibbonXmlHelpers.GetJsonString(op, "template")?.Trim();
            var newCommand = RibbonXmlHelpers.GetJsonString(op, "command")?.Trim();
            var hasSequence = op.TryGetProperty("sequence", out _);
            var newSequence = hasSequence ? RibbonXmlHelpers.GetJsonInt(op, "sequence", -1) : 0;
            if (hasSequence && newSequence < 0)
                return ("update_group 'sequence' must be a non-negative integer.", "Pass sequence >= 0.", null);

            var (titleTranslations, trErr, trHint) = RibbonXmlHelpers.ReadTranslations(op, "translations");
            if (trErr != null) return (trErr, trHint, null);

            // If changing template to a defined GroupTemplate, verify existing MaxSize/Scale sizes match
            if (!string.IsNullOrWhiteSpace(newTemplate))
            {
                var templateLayouts = CollectTemplateLayouts(ribbonDoc);
                if (templateLayouts.TryGetValue(newTemplate, out var allowedSizes) && allowedSizes.Count > 0)
                {
                    foreach (var entry in ribbonDoc.Root.Descendants()
                        .Where(e => e.Name.LocalName is "MaxSize" or "Scale" &&
                                    string.Equals((string)e.Attribute("GroupId"), groupId, StringComparison.OrdinalIgnoreCase)))
                    {
                        var size = ((string)entry.Attribute("Size"))?.Trim();
                        var isPopupScale = entry.Name.LocalName == "Scale" && string.Equals(size, "Popup", StringComparison.OrdinalIgnoreCase);
                        if (!string.IsNullOrWhiteSpace(size) && !isPopupScale && !allowedSizes.Contains(size))
                        {
                            return ($"Cannot change Group '{groupId}' template to '{newTemplate}': existing {entry.Name.LocalName} '{(string)entry.Attribute("Id")}' uses Size '{size}' which is not in template layouts ({string.Join(", ", allowedSizes)}).",
                                    "Update scaling sizes via 'set_scaling' or pick a compatible template.", null);
                        }
                    }
                }
            }

            var updated = new List<string>();
            if (!string.IsNullOrWhiteSpace(newTitle) || (titleTranslations?.Count > 0))
            {
                RibbonXmlHelpers.UpsertLocLabelTranslations(ribbonDoc.Root, _lcid, $"{groupId}.Title", newTitle, titleTranslations, mergeExisting: true);
                groupEl.SetAttributeValue("Title", $"$LocLabels:{groupId}.Title");
                if (!string.IsNullOrWhiteSpace(newTitle)) updated.Add("title");
                if (titleTranslations?.Count > 0) updated.Add("translations");
            }
            if (!string.IsNullOrWhiteSpace(newDesc))
            {
                RibbonXmlHelpers.UpsertLocLabel(ribbonDoc.Root, _lcid, $"{groupId}.Description", newDesc);
                groupEl.SetAttributeValue("Description", $"$LocLabels:{groupId}.Description");
                updated.Add("description");
            }
            if (!string.IsNullOrWhiteSpace(newTemplate))
            {
                groupEl.SetAttributeValue("Template", newTemplate);
                updated.Add("template");
            }
            if (!string.IsNullOrWhiteSpace(newCommand))
            {
                groupEl.SetAttributeValue("Command", newCommand);
                updated.Add("command");
            }
            if (hasSequence)
            {
                groupEl.SetAttributeValue("Sequence", newSequence);
                updated.Add($"sequence={newSequence}");
            }

            if (updated.Count == 0)
                return ("update_group requires at least one updatable field.",
                        "Updatable fields: title, translations, description, template, command, sequence.", null);

            return (null, null, $"update_group: '{groupId}' updated [{string.Join(", ", updated)}]");
        }

        public (string error, string hint, string summary) ExecuteRemoveGroup(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var groupId = (RibbonXmlHelpers.GetJsonString(op, "group_id") ?? RibbonXmlHelpers.GetJsonString(op, "id"))?.Trim();
            if (string.IsNullOrWhiteSpace(groupId))
                return ("remove_group requires 'group_id' (or 'id').", "Provide the Group Id to remove.", null);

            var groupEl = FindGroupById(ribbonDoc, groupId);
            if (groupEl == null)
                return (null, null, $"remove_group: '{groupId}' — not found (already clean)");

            var cascadeScaling = RibbonXmlHelpers.GetJsonBool(op, "cascade_scaling", false);
            var referencingScaling = ribbonDoc.Root.Descendants()
                .Where(e => e.Name.LocalName is "MaxSize" or "Scale" &&
                            string.Equals((string)e.Attribute("GroupId"), groupId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (referencingScaling.Count > 0 && !cascadeScaling)
            {
                var refs = string.Join(", ", referencingScaling.Select(r => $"{r.Name.LocalName} '{(string)r.Attribute("Id")}'"));
                return ($"Cannot remove Group '{groupId}' because it is still referenced by scaling entries: {refs}.",
                        "Pass \"cascade_scaling\": true to also remove referencing MaxSize/Scale entries, or update scaling first via 'set_scaling'.", null);
            }

            if (cascadeScaling)
            {
                foreach (var entry in referencingScaling)
                {
                    if (entry.Parent?.Name.LocalName == "CommandUIDefinition" && entry.Parent.Parent?.Name.LocalName == "CustomAction")
                        entry.Parent.Parent.Remove();
                    else
                        entry.Remove();
                }
            }

            if (groupEl.Parent?.Name.LocalName == "CommandUIDefinition" && groupEl.Parent.Parent?.Name.LocalName == "CustomAction")
                groupEl.Parent.Parent.Remove();
            else
                groupEl.Remove();

            CleanupUnreferencedLocLabels(ribbonDoc.Root, new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                $"{groupId}.Title",
                $"{groupId}.Description"
            });

            return (null, null, $"remove_group: '{groupId}' removed (cascadedScaling={referencingScaling.Count})");
        }

        // ── Scaling Operations (L338.1) ──────────────────────────────────

        public (string error, string hint, string summary) ExecuteSetScaling(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var tabId = (RibbonXmlHelpers.GetJsonString(op, "tab_id") ?? RibbonXmlHelpers.GetJsonString(op, "id"))?.Trim();
            if (string.IsNullOrWhiteSpace(tabId))
                return ("set_scaling requires 'tab_id' (or 'id').", "Provide the Tab Id whose Scaling should be updated.", null);

            var tabEl = FindTabById(ribbonDoc, tabId);
            if (tabEl == null)
                return ($"Tab '{tabId}' not found in RibbonDiffXml.",
                        "Create the tab first with 'add_tab' before calling 'set_scaling'.", null);

            var scalingSource = op.TryGetProperty("scaling", out var nestedScaling) && nestedScaling.ValueKind == JsonValueKind.Object
                ? nestedScaling
                : op;

            if (!scalingSource.TryGetProperty("max_sizes", out _) && !scalingSource.TryGetProperty("scales", out _))
                return ("set_scaling requires 'max_sizes' and/or 'scales'.",
                        "Pass \"max_sizes\": [{ \"group_id\": \"...\", \"size\": \"...\" }] and/or \"scales\": [...].", null);

            var (tabGroupIds, groupTemplatesById) = CollectTabGroups(ribbonDoc, tabEl, tabId);
            var templateLayouts = CollectTemplateLayouts(ribbonDoc);

            var (maxSizes, scales, err, hint) = BuildScalingEntries(tabId, scalingSource, tabGroupIds, groupTemplatesById, templateLayouts);
            if (err != null) return (err, hint, null);

            // Atomic commit only after full validation succeeds
            ApplyScalingToTab(tabEl, tabId, maxSizes, scales);
            return (null, null, $"set_scaling: '{tabId}' (maxSizes={maxSizes.Count}, scales={scales.Count})");
        }

        // ── TabDisplayRules Operations (L338.2) ──────────────────────────

        public (string error, string hint, string summary) ExecuteSetTabDisplayRule(XDocument ribbonDoc, string entityName, JsonElement op) =>
            UpsertTabDisplayRule(ribbonDoc, entityName, op, replaceExisting: true);

        public (string error, string hint, string summary) ExecuteAddTabDisplayRule(XDocument ribbonDoc, string entityName, JsonElement op) =>
            UpsertTabDisplayRule(ribbonDoc, entityName, op, replaceExisting: false);

        public (string error, string hint, string summary) ExecuteRemoveTabDisplayRule(XDocument ribbonDoc, string entityName, JsonElement op)
        {
            var tabCommand = RibbonXmlHelpers.GetJsonString(op, "tab_command")?.Trim();
            if (string.IsNullOrWhiteSpace(tabCommand))
                return ("remove_tab_display_rule requires 'tab_command'.",
                        "Provide the TabCommand attribute value to remove from <TabDisplayRules>.", null);

            var tdrContainer = ribbonDoc.Root?.Element("RuleDefinitions")?.Element("TabDisplayRules");
            if (tdrContainer == null)
                return (null, null, $"remove_tab_display_rule: '{tabCommand}' — not found (already clean)");

            var matches = tdrContainer.Elements("TabDisplayRule")
                .Where(e => string.Equals((string)e.Attribute("TabCommand"), tabCommand, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (matches.Count == 0)
                return (null, null, $"remove_tab_display_rule: '{tabCommand}' — not found (already clean)");

            foreach (var m in matches) m.Remove();
            return (null, null, $"remove_tab_display_rule: '{tabCommand}' removed");
        }

        private (string error, string hint, string summary) UpsertTabDisplayRule(
            XDocument ribbonDoc, string entityName, JsonElement op, bool replaceExisting)
        {
            var opName = replaceExisting ? "set_tab_display_rule" : "add_tab_display_rule";
            var tabCommand = RibbonXmlHelpers.GetJsonString(op, "tab_command")?.Trim();
            if (string.IsNullOrWhiteSpace(tabCommand))
                return ($"{opName} requires 'tab_command'.",
                        "Specify the TabCommand string matching the Tab's Command attribute.", null);

            if (!op.TryGetProperty("rules", out var rulesProp) || rulesProp.ValueKind != JsonValueKind.Array)
                return ($"{opName} requires a non-empty 'rules' array.",
                        "Pass \"rules\": [{ \"kind\": \"EntityRule\", \"entity_name\": \"account\" }].", null);

            var ruleItems = rulesProp.EnumerateArray().ToList();
            if (ruleItems.Count == 0)
                return ($"{opName} 'rules' array must contain at least one rule.",
                        "Add at least one EntityRule (or PageRule on ApplicationRibbon).", null);

            var isGlobal = RibbonXmlHelpers.IsApplicationRibbon(entityName);
            var builtRules = new List<XElement>();

            for (var i = 0; i < ruleItems.Count; i++)
            {
                var item = ruleItems[i];
                var path = $"{opName}.rules[{i}]";
                if (item.ValueKind != JsonValueKind.Object)
                    return ($"{path} must be a JSON object.", "Each rule must be an object with 'kind'.", null);

                var kind = RibbonXmlHelpers.GetJsonString(item, "kind")?.Trim();
                if (string.IsNullOrWhiteSpace(kind))
                    return ($"{path}: 'kind' is required.",
                            isGlobal ? "Valid kinds for ApplicationRibbon TabDisplayRule: EntityRule, PageRule." : "Valid kind for entity TabDisplayRule: EntityRule.", null);

                if (item.TryGetProperty("default", out _) || item.TryGetProperty("invert", out _))
                    return ($"{path}: TabDisplayRule child '{kind}' does not support 'default' or 'invert' attributes in RibbonTypes.xsd.",
                            "Remove 'default'/'invert' from TabDisplayRule entries.", null);

                switch (kind.ToLowerInvariant())
                {
                    case "entityrule":
                    {
                        var el = new XElement("EntityRule");
                        var targetEntity = RibbonXmlHelpers.GetJsonString(item, "entity_name")?.Trim();
                        if (!string.IsNullOrWhiteSpace(targetEntity))
                            el.Add(new XAttribute("EntityName", targetEntity));

                        var appliesTo = RibbonXmlHelpers.GetJsonString(item, "applies_to")?.Trim();
                        if (!string.IsNullOrWhiteSpace(appliesTo))
                        {
                            if (!ValidAppliesTo.Contains(appliesTo))
                                return ($"{path}: invalid 'applies_to' value '{appliesTo}'.",
                                        "Valid values: PrimaryEntity, SelectedEntity.", null);
                            el.Add(new XAttribute("AppliesTo", appliesTo.Equals("SelectedEntity", StringComparison.OrdinalIgnoreCase) ? "SelectedEntity" : "PrimaryEntity"));
                        }

                        var context = RibbonXmlHelpers.GetJsonString(item, "context")?.Trim();
                        if (!string.IsNullOrWhiteSpace(context))
                        {
                            if (!ContextRegex.IsMatch(context))
                                return ($"{path}: invalid 'context' value '{context}'.",
                                        "Context must match [a-zA-Z_][a-zA-Z_0-9]* (e.g. Form, HomePageGrid, SubGridStandard).", null);
                            el.Add(new XAttribute("Context", context));
                        }

                        builtRules.Add(el);
                        break;
                    }

                    case "pagerule":
                    {
                        if (!isGlobal)
                            return ($"{path}: PageRule is not allowed in entity TabDisplayRules for '{entityName}'. Only EntityRule is valid for entity ribbons; PageRule is only allowed on ApplicationRibbon (global).",
                                    "Use EntityRule for entity ribbons, or target entity_name='applicationribbon' for global TabDisplayRules with PageRule.", null);

                        var address = RibbonXmlHelpers.GetJsonString(item, "address")?.Trim();
                        var addrErr = RibbonValidation.ValidateSafeUrlAddress(address, $"{path}: PageRule");
                        if (addrErr != null)
                            return (addrErr, "Provide a valid http/https URL, $webresource:..., or root-relative path.", null);

                        builtRules.Add(new XElement("PageRule", new XAttribute("Address", address)));
                        break;
                    }

                    default:
                        return ($"{path}: unsupported TabDisplayRule kind '{kind}'.",
                                isGlobal ? "Valid kinds for ApplicationRibbon TabDisplayRule: EntityRule, PageRule." : "Valid kind for entity TabDisplayRule: EntityRule.", null);
                }
            }

            // Commit atomically
            var ruleDefsEl = RibbonXmlHelpers.GetOrCreateElement(ribbonDoc.Root, "RuleDefinitions");
            var tdrContainer = ruleDefsEl.Element("TabDisplayRules");
            if (tdrContainer == null)
            {
                tdrContainer = new XElement("TabDisplayRules");
                ruleDefsEl.AddFirst(tdrContainer);
            }

            var existing = tdrContainer.Elements("TabDisplayRule")
                .FirstOrDefault(e => string.Equals((string)e.Attribute("TabCommand"), tabCommand, StringComparison.OrdinalIgnoreCase));

            if (existing != null && replaceExisting)
            {
                existing.RemoveNodes();
                foreach (var r in builtRules) existing.Add(r);
            }
            else if (existing != null)
            {
                foreach (var r in builtRules) existing.Add(r);
            }
            else
            {
                tdrContainer.Add(new XElement("TabDisplayRule", new XAttribute("TabCommand", tabCommand), builtRules));
            }

            return (null, null, $"{opName}: '{tabCommand}' ({builtRules.Count} rule(s), scope={(isGlobal ? "global" : "entity")})");
        }

        // ── Action <Url> Builder (L338.2) ────────────────────────────────

        internal static (bool HasUrl, bool IsClear, XElement UrlElement, string Error, string Hint) ReadUrlAction(
            JsonElement op, IRibbonValidation validation, string contextPath)
        {
            var hasUrlProp = op.TryGetProperty("url", out var urlProp);
            var flatAddress = RibbonXmlHelpers.GetJsonString(op, "url_address");
            var hasFlatAddress = flatAddress != null;

            if (!hasUrlProp && !hasFlatAddress)
                return (false, false, null, null, null);

            if (hasUrlProp && urlProp.ValueKind == JsonValueKind.Null)
                return (true, true, null, null, null);

            JsonElement sourceObj;
            string address;
            if (hasUrlProp)
            {
                if (urlProp.ValueKind == JsonValueKind.String)
                {
                    address = urlProp.GetString()?.Trim();
                    sourceObj = op;
                }
                else if (urlProp.ValueKind == JsonValueKind.Object)
                {
                    sourceObj = urlProp;
                    address = RibbonXmlHelpers.GetJsonString(urlProp, "address")?.Trim();
                }
                else
                {
                    return (true, false, null, $"{contextPath}: 'url' must be a JSON object with 'address' (or a URL string, or null to clear).",
                            "Pass \"url\": { \"address\": \"https://...\", \"pass_params\": true, \"win_mode\": 0 }.");
                }
            }
            else
            {
                sourceObj = op;
                address = flatAddress?.Trim();
            }

            var addrErr = RibbonValidation.ValidateSafeUrlAddress(address, $"{contextPath}: Url");
            if (addrErr != null)
                return (true, false, null, addrErr,
                        "Provide a valid https://, http://, $webresource:<name>, or root-relative '/...' Address. Dangerous schemes (javascript:, vbscript:, data:, file:) are rejected.");

            if (address.StartsWith("$webresource:", StringComparison.OrdinalIgnoreCase))
            {
                var wrName = address.Substring("$webresource:".Length).Trim();
                var wrErr = validation?.ValidateWebResourceExists(wrName);
                if (wrErr != null)
                    return (true, false, null, $"{contextPath}: {wrErr}",
                            "Use manage_assets(resource='webresource', action='list') to find valid web resource names.");
            }

            var urlEl = new XElement("Url", new XAttribute("Address", address));

            if (sourceObj.TryGetProperty("win_mode", out var winModeProp) && winModeProp.ValueKind != JsonValueKind.Null)
            {
                if (winModeProp.ValueKind != JsonValueKind.Number || !winModeProp.TryGetInt32(out var winMode) || winMode is < 0 or > 2)
                    return (true, false, null, $"{contextPath}: Url 'win_mode' must be an integer between 0 and 2 (0=NewWindow, 1=ModalDialog, 2=ModelessDialog).",
                            "Use win_mode 0, 1, or 2.");
                urlEl.Add(new XAttribute("WinMode", winMode.ToString(CultureInfo.InvariantCulture)));
            }

            var winParams = RibbonXmlHelpers.GetJsonString(sourceObj, "win_params")?.Trim();
            if (!string.IsNullOrWhiteSpace(winParams))
                urlEl.Add(new XAttribute("WinParams", winParams));

            if (sourceObj.TryGetProperty("pass_params", out var passParamsProp) && passParamsProp.ValueKind != JsonValueKind.Null)
            {
                if (passParamsProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return (true, false, null, $"{contextPath}: Url 'pass_params' must be a JSON boolean.",
                            "Pass \"pass_params\": true or false.");
                urlEl.Add(new XAttribute("PassParams", passParamsProp.GetBoolean() ? "true" : "false"));
            }

            JsonElement paramsProp = default;
            var hasParams = (hasUrlProp && urlProp.ValueKind == JsonValueKind.Object && urlProp.TryGetProperty("parameters", out paramsProp)) ||
                            op.TryGetProperty("url_parameters", out paramsProp);

            if (hasParams && paramsProp.ValueKind != JsonValueKind.Null)
            {
                if (paramsProp.ValueKind != JsonValueKind.Array)
                    return (true, false, null, $"{contextPath}: Url parameters must be a JSON array of named parameter objects.",
                            "Pass [{\"name\":\"id\",\"crm\":\"FirstPrimaryItemId\"}, {\"name\":\"mode\",\"string\":\"view\"}].");

                var pIdx = 0;
                foreach (var pObj in paramsProp.EnumerateArray())
                {
                    var pPath = $"{contextPath}.parameters[{pIdx}]";
                    if (pObj.ValueKind != JsonValueKind.Object)
                        return (true, false, null, $"{pPath}: each Url parameter must be a JSON object with 'name' and a typed value.",
                                "Use { \"name\": \"...\", \"string\"|\"int\"|\"decimal\"|\"bool\"|\"crm\": ... }.");

                    var pName = RibbonXmlHelpers.GetJsonString(pObj, "name")?.Trim();
                    if (string.IsNullOrWhiteSpace(pName))
                        return (true, false, null, $"{pPath}: Url parameter requires a non-empty 'name'.",
                                "RibbonTypes.xsd requires a Name attribute on every child parameter of <Url>.");

                    var (pEl, pErr, pHint) = BuildNamedUrlParameter(pObj, pName, pPath);
                    if (pErr != null) return (true, false, null, pErr, pHint);
                    urlEl.Add(pEl);
                    pIdx++;
                }
            }

            return (true, false, urlEl, null, null);
        }

        private static (XElement Element, string Error, string Hint) BuildNamedUrlParameter(JsonElement obj, string name, string path)
        {
            if (obj.TryGetProperty("string", out var strProp))
            {
                if (strProp.ValueKind != JsonValueKind.String)
                    return (null, $"{path}: 'string' value must be a JSON string.", "Pass a string value.");
                return (new XElement("StringParameter", new XAttribute("Name", name), new XAttribute("Value", strProp.GetString() ?? "")), null, null);
            }
            if (obj.TryGetProperty("int", out var intProp))
            {
                if (intProp.ValueKind != JsonValueKind.Number || !intProp.TryGetInt32(out var iv))
                    return (null, $"{path}: 'int' value must be a JSON integer.", "Pass a whole number.");
                return (new XElement("IntParameter", new XAttribute("Name", name), new XAttribute("Value", iv.ToString(CultureInfo.InvariantCulture))), null, null);
            }
            if (obj.TryGetProperty("decimal", out var decProp))
            {
                if (decProp.ValueKind != JsonValueKind.Number || !decProp.TryGetDecimal(out var dv))
                    return (null, $"{path}: 'decimal' value must be a JSON number.", "Pass a numeric value.");
                return (new XElement("DecimalParameter", new XAttribute("Name", name), new XAttribute("Value", dv.ToString(CultureInfo.InvariantCulture))), null, null);
            }
            if (obj.TryGetProperty("bool", out var boolProp))
            {
                if (boolProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    return (null, $"{path}: 'bool' value must be a JSON boolean.", "Pass true or false.");
                return (new XElement("BoolParameter", new XAttribute("Name", name), new XAttribute("Value", boolProp.GetBoolean() ? "true" : "false")), null, null);
            }
            if (obj.TryGetProperty("crm", out var crmProp))
            {
                var crmVal = crmProp.ValueKind == JsonValueKind.String ? crmProp.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(crmVal))
                    return (null, $"{path}: 'crm' value must be a non-empty CrmParameter name.", "Example: \"FirstPrimaryItemId\", \"PrimaryEntityTypeName\".");
                if (UrlDisallowedCrmParams.Contains(crmVal))
                    return (null, $"{path}: CrmParameter Value=\"{crmVal}\" is not allowed inside <Url>.",
                            "Use FirstPrimaryItemId, PrimaryItemIds, FirstSelectedItemId, or SelectedControlSelectedItemIds instead.");
                return (new XElement("CrmParameter", new XAttribute("Name", name), new XAttribute("Value", crmVal)), null, null);
            }

            return (null, $"{path}: Url parameter '{name}' must specify one of 'string', 'int', 'decimal', 'bool', or 'crm'.",
                    "Example: { \"name\": \"recordId\", \"crm\": \"FirstPrimaryItemId\" }.");
        }

        // ── Internal Structural Helpers ──────────────────────────────────

        private static string ResolveTabLocation(string entityName, string surface, string explicitLocation, out string error, out string hint)
        {
            error = null;
            hint = null;
            var entityToken = RibbonXmlHelpers.ResolveLocationEntityToken(entityName);
            if (!string.IsNullOrWhiteSpace(explicitLocation))
                return explicitLocation.Replace("{entity}", entityToken, StringComparison.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(surface))
            {
                if (RibbonXmlHelpers.IsApplicationRibbon(entityName))
                    return "Mscrm.Tabs._children";
                error = "add_tab requires 'surface' (form, main_grid, sub_grid) or 'location'.";
                hint = "Pass \"surface\":\"form\" or an explicit \"location\" such as \"Mscrm.Form.account.Tabs._children\".";
                return null;
            }

            return surface switch
            {
                "form" => $"Mscrm.Form.{entityToken}.Tabs._children",
                "main_grid" => $"Mscrm.HomepageGrid.{entityToken}.Tabs._children",
                "sub_grid" => $"Mscrm.SubGrid.{entityToken}.Tabs._children",
                _ => SetInvalidSurface(surface, out error, out hint)
            };
        }

        private static string ResolveGroupLocation(string entityName, string tabId, string surface, string explicitLocation, out string error, out string hint)
        {
            error = null;
            hint = null;
            var entityToken = RibbonXmlHelpers.ResolveLocationEntityToken(entityName);
            if (!string.IsNullOrWhiteSpace(explicitLocation))
                return explicitLocation.Replace("{entity}", entityToken, StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(tabId))
                return $"{tabId}.Groups._children";

            return surface switch
            {
                "form" => $"Mscrm.Form.{entityToken}.MainTab.Groups._children",
                "main_grid" => $"Mscrm.HomepageGrid.{entityToken}.MainTab.Groups._children",
                "sub_grid" => $"Mscrm.SubGrid.{entityToken}.MainTab.Groups._children",
                _ => SetInvalidSurface(surface, out error, out hint)
            };
        }

        private static string SetInvalidSurface(string surface, out string error, out string hint)
        {
            error = $"Invalid surface '{surface}'.";
            hint = "Valid: form, main_grid, sub_grid.";
            return null;
        }

        private static (XElement Element, string GroupId, string Title, string Description, string Template, Dictionary<int, string> Translations, string Error, string Hint)
            BuildGroupElement(JsonElement obj, string path, HashSet<string> existingGroupIds, HashSet<string> batchGroupIds)
        {
            if (obj.ValueKind != JsonValueKind.Object)
                return (null, null, null, null, null, null, $"{path}: expected a JSON object.", "Provide group object with 'group_id' and 'title'.");

            var groupId = (RibbonXmlHelpers.GetJsonString(obj, "group_id") ?? RibbonXmlHelpers.GetJsonString(obj, "id"))?.Trim();
            var title = (RibbonXmlHelpers.GetJsonString(obj, "title") ?? RibbonXmlHelpers.GetJsonString(obj, "label"))?.Trim();
            if (string.IsNullOrWhiteSpace(groupId))
                return (null, null, null, null, null, null, $"{path}: requires 'group_id' (or 'id').", "Provide a unique Group Id.");
            if (string.IsNullOrWhiteSpace(title))
                return (null, null, null, null, null, null, $"{path}: requires 'title' (or 'label').", "Provide a display title for the group.");

            if (existingGroupIds.Contains(groupId) || batchGroupIds.Contains(groupId))
                return (null, null, null, null, null, null, $"{path}: duplicate Group Id '{groupId}'.", "Choose a unique 'group_id'.");

            var sequence = RibbonXmlHelpers.GetJsonInt(obj, "sequence", 10);
            if (sequence < 0)
                return (null, null, null, null, null, null, $"{path}: 'sequence' must be a non-negative integer.", "Pass sequence >= 0.");

            var template = RibbonXmlHelpers.GetJsonString(obj, "template")?.Trim();
            if (string.IsNullOrWhiteSpace(template))
                template = "Mscrm.Templates.Flexible2";

            var description = RibbonXmlHelpers.GetJsonString(obj, "description")?.Trim();
            var command = RibbonXmlHelpers.GetJsonString(obj, "command")?.Trim();
            var controlsId = RibbonXmlHelpers.GetJsonString(obj, "controls_id")?.Trim() ?? $"{groupId}.Controls";

            var (translations, trErr, trHint) = RibbonXmlHelpers.ReadTranslations(obj, "translations");
            if (trErr != null) return (null, null, null, null, null, null, trErr, trHint);

            var groupEl = new XElement("Group",
                new XAttribute("Id", groupId),
                new XAttribute("Sequence", sequence),
                new XAttribute("Template", template),
                new XAttribute("Title", $"$LocLabels:{groupId}.Title"));

            if (!string.IsNullOrWhiteSpace(command)) groupEl.Add(new XAttribute("Command", command));
            if (!string.IsNullOrWhiteSpace(description)) groupEl.Add(new XAttribute("Description", $"$LocLabels:{groupId}.Description"));
            groupEl.Add(new XElement("Controls", new XAttribute("Id", controlsId)));

            return (groupEl, groupId, title, description, template, translations, null, null);
        }

        private static (List<XElement> MaxSizes, List<XElement> Scales, string Error, string Hint) BuildScalingEntries(
            string tabId,
            JsonElement scalingObj,
            HashSet<string> declaredGroupIds,
            Dictionary<string, string> groupTemplatesById,
            Dictionary<string, HashSet<string>> templateLayouts)
        {
            var maxSizes = new List<XElement>();
            var scales = new List<(int Sequence, XElement Element)>();
            var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenScaleSequences = new HashSet<int>();

            if (scalingObj.TryGetProperty("max_sizes", out var maxProp) && maxProp.ValueKind != JsonValueKind.Null)
            {
                if (maxProp.ValueKind != JsonValueKind.Array)
                    return (null, null, "'max_sizes' must be a JSON array.", "Pass an array of { group_id, size, id?, sequence? }.");

                var idx = 0;
                foreach (var item in maxProp.EnumerateArray())
                {
                    var path = $"max_sizes[{idx}]";
                    if (item.ValueKind != JsonValueKind.Object)
                        return (null, null, $"{path} must be a JSON object.", "Provide { group_id, size }.");

                    var groupId = RibbonXmlHelpers.GetJsonString(item, "group_id")?.Trim();
                    var size = RibbonXmlHelpers.GetJsonString(item, "size")?.Trim();
                    var id = RibbonXmlHelpers.GetJsonString(item, "id")?.Trim() ?? $"{tabId}.{groupId}.MaxSize";

                    if (string.IsNullOrWhiteSpace(groupId))
                        return (null, null, $"{path}: MaxSize requires 'group_id'.", "Specify the GroupId this MaxSize applies to.");
                    if (!declaredGroupIds.Contains(groupId))
                        return (null, null, $"Tab '{tabId}': MaxSize '{id}' references unknown GroupId '{groupId}' (not declared in Tab '{tabId}').",
                                declaredGroupIds.Count > 0
                                    ? $"Declared groups in Tab '{tabId}': {string.Join(", ", declaredGroupIds.OrderBy(g => g))}."
                                    : $"Add Group '{groupId}' to Tab '{tabId}' before referencing it in MaxSize.");
                    if (string.IsNullOrWhiteSpace(size))
                        return (null, null, $"{path}: MaxSize '{id}' requires 'size'.", "Specify a layout size (e.g. 'LargeMedium').");
                    if (!seenIds.Add(id))
                        return (null, null, $"Tab '{tabId}': duplicate scaling Id '{id}'.", "Every MaxSize and Scale Id must be unique.");

                    if (groupTemplatesById.TryGetValue(groupId, out var tmpl) &&
                        !string.IsNullOrWhiteSpace(tmpl) &&
                        templateLayouts.TryGetValue(tmpl, out var layouts) &&
                        layouts.Count > 0 &&
                        !layouts.Contains(size))
                    {
                        return (null, null, $"Tab '{tabId}': MaxSize '{id}' Size '{size}' does not match any Layout Title in GroupTemplate '{tmpl}' (valid: {string.Join(", ", layouts)}).",
                                $"Use one of: {string.Join(", ", layouts)}.");
                    }

                    var seq = RibbonXmlHelpers.GetJsonInt(item, "sequence", (idx + 1) * 10);
                    if (seq < 0)
                        return (null, null, $"{path}: MaxSize '{id}' 'sequence' must be a non-negative integer.", "Pass sequence >= 0.");

                    maxSizes.Add(new XElement("MaxSize",
                        new XAttribute("Id", id),
                        new XAttribute("GroupId", groupId),
                        new XAttribute("Sequence", seq),
                        new XAttribute("Size", size)));
                    idx++;
                }
            }

            if (scalingObj.TryGetProperty("scales", out var scaleProp) && scaleProp.ValueKind != JsonValueKind.Null)
            {
                if (scaleProp.ValueKind != JsonValueKind.Array)
                    return (null, null, "'scales' must be a JSON array.", "Pass an array of { group_id, size, sequence?, id?, popup_size? }.");

                var idx = 0;
                foreach (var item in scaleProp.EnumerateArray())
                {
                    var path = $"scales[{idx}]";
                    if (item.ValueKind != JsonValueKind.Object)
                        return (null, null, $"{path} must be a JSON object.", "Provide { group_id, size, sequence }.");

                    var groupId = RibbonXmlHelpers.GetJsonString(item, "group_id")?.Trim();
                    var size = RibbonXmlHelpers.GetJsonString(item, "size")?.Trim();
                    var id = RibbonXmlHelpers.GetJsonString(item, "id")?.Trim() ?? $"{tabId}.{groupId}.Scale.{idx + 1}";

                    if (string.IsNullOrWhiteSpace(groupId))
                        return (null, null, $"{path}: Scale requires 'group_id'.", "Specify the GroupId this Scale applies to.");
                    if (!declaredGroupIds.Contains(groupId))
                        return (null, null, $"Tab '{tabId}': Scale '{id}' references unknown GroupId '{groupId}' (not declared in Tab '{tabId}').",
                                declaredGroupIds.Count > 0
                                    ? $"Declared groups in Tab '{tabId}': {string.Join(", ", declaredGroupIds.OrderBy(g => g))}."
                                    : $"Add Group '{groupId}' to Tab '{tabId}' before referencing it in Scale.");
                    if (string.IsNullOrWhiteSpace(size))
                        return (null, null, $"{path}: Scale '{id}' requires 'size'.", "Specify a layout size (e.g. 'Medium', 'Popup').");
                    if (!seenIds.Add(id))
                        return (null, null, $"Tab '{tabId}': duplicate scaling Id '{id}'.", "Every MaxSize and Scale Id must be unique.");

                    if (groupTemplatesById.TryGetValue(groupId, out var tmpl) &&
                        !string.IsNullOrWhiteSpace(tmpl) &&
                        templateLayouts.TryGetValue(tmpl, out var layouts) &&
                        layouts.Count > 0 &&
                        !string.Equals(size, "Popup", StringComparison.OrdinalIgnoreCase) &&
                        !layouts.Contains(size))
                    {
                        return (null, null, $"Tab '{tabId}': Scale '{id}' Size '{size}' does not match any Layout Title in GroupTemplate '{tmpl}' (valid: {string.Join(", ", layouts)}, Popup).",
                                $"Use one of: {string.Join(", ", layouts)}, or Popup.");
                    }

                    var seq = RibbonXmlHelpers.GetJsonInt(item, "sequence", (idx + 1) * 10);
                    if (seq < 0)
                        return (null, null, $"{path}: Scale '{id}' 'sequence' must be a non-negative integer.", "Pass sequence >= 0.");
                    if (!seenScaleSequences.Add(seq))
                        return (null, null, $"Tab '{tabId}': duplicate Scale Sequence {seq} on '{id}'.", "Each Scale entry must have a distinct sequence.");

                    var scEl = new XElement("Scale",
                        new XAttribute("Id", id),
                        new XAttribute("GroupId", groupId),
                        new XAttribute("Sequence", seq),
                        new XAttribute("Size", size));

                    var popupSize = RibbonXmlHelpers.GetJsonString(item, "popup_size")?.Trim();
                    if (!string.IsNullOrWhiteSpace(popupSize))
                        scEl.Add(new XAttribute("PopupSize", popupSize));

                    scales.Add((seq, scEl));
                    idx++;
                }
            }

            var orderedScales = scales.OrderBy(s => s.Sequence).Select(s => s.Element).ToList();
            return (maxSizes, orderedScales, null, null);
        }

        private static (XElement Element, string Id, HashSet<string> Layouts, string Error) ParseGroupTemplate(JsonElement obj)
        {
            if (obj.ValueKind != JsonValueKind.Object)
                return (null, null, null, "Each group_template must be a JSON object.");

            var id = RibbonXmlHelpers.GetJsonString(obj, "id")?.Trim();
            if (string.IsNullOrWhiteSpace(id))
                return (null, null, null, "group_template requires 'id'.");

            var gtEl = new XElement("GroupTemplate", new XAttribute("Id", id));
            var layouts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (obj.TryGetProperty("layouts", out var layoutsProp) && layoutsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var lObj in layoutsProp.EnumerateArray())
                {
                    var title = lObj.ValueKind == JsonValueKind.String
                        ? lObj.GetString()?.Trim()
                        : RibbonXmlHelpers.GetJsonString(lObj, "title")?.Trim();
                    if (string.IsNullOrWhiteSpace(title))
                        return (null, null, null, $"group_template '{id}' layout requires non-empty 'title'.");
                    layouts.Add(title);
                    gtEl.Add(new XElement("Layout", new XAttribute("Title", title)));
                }
            }

            return (gtEl, id, layouts, null);
        }

        private static void ApplyScalingToTab(XElement tabEl, string tabId, List<XElement> maxSizes, List<XElement> scales)
        {
            var scalingEl = tabEl.Element("Scaling");
            if (scalingEl == null)
            {
                scalingEl = new XElement("Scaling", new XAttribute("Id", $"{tabId}.Scaling"));
                tabEl.AddFirst(scalingEl);
            }
            scalingEl.RemoveNodes();
            foreach (var ms in maxSizes) scalingEl.Add(ms);
            foreach (var sc in scales) scalingEl.Add(sc);
        }

        private static void InsertMaxSizeBeforeScales(XElement scalingEl, XElement maxSizeEl)
        {
            var firstScale = scalingEl.Elements().FirstOrDefault(e => e.Name.LocalName is "Scale" or "LowScaleWarning");
            if (firstScale != null)
                firstScale.AddBeforeSelf(maxSizeEl);
            else
                scalingEl.Add(maxSizeEl);
        }

        private static XElement FindTabById(XDocument ribbonDoc, string tabId) =>
            ribbonDoc.Root?.Element("CustomActions")?.Descendants("Tab")
                .FirstOrDefault(t => string.Equals((string)t.Attribute("Id"), tabId, StringComparison.OrdinalIgnoreCase));

        private static XElement FindGroupById(XDocument ribbonDoc, string groupId) =>
            ribbonDoc.Root?.Element("CustomActions")?.Descendants("Group")
                .FirstOrDefault(g => string.Equals((string)g.Attribute("Id"), groupId, StringComparison.OrdinalIgnoreCase));

        private static HashSet<string> CollectAllGroupIds(XDocument ribbonDoc) =>
            new(ribbonDoc.Root?.Element("CustomActions")?.Descendants("Group")
                    .Select(g => ((string)g.Attribute("Id"))?.Trim())
                    .Where(id => !string.IsNullOrWhiteSpace(id)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

        private static (HashSet<string> GroupIds, Dictionary<string, string> GroupTemplatesById) CollectTabGroups(
            XDocument ribbonDoc, XElement tabEl, string tabId)
        {
            var groupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var templates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var g in tabEl.Element("Groups")?.Elements("Group") ?? Enumerable.Empty<XElement>())
            {
                var gId = ((string)g.Attribute("Id"))?.Trim();
                if (!string.IsNullOrWhiteSpace(gId))
                {
                    groupIds.Add(gId);
                    templates[gId] = ((string)g.Attribute("Template"))?.Trim();
                }
            }

            var groupLoc = $"{tabId}.Groups._children";
            foreach (var ca in ribbonDoc.Root?.Element("CustomActions")?.Elements("CustomAction") ?? Enumerable.Empty<XElement>())
            {
                if (!string.Equals(((string)ca.Attribute("Location"))?.Trim(), groupLoc, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var g in ca.Descendants("Group"))
                {
                    var gId = ((string)g.Attribute("Id"))?.Trim();
                    if (!string.IsNullOrWhiteSpace(gId))
                    {
                        groupIds.Add(gId);
                        templates[gId] = ((string)g.Attribute("Template"))?.Trim();
                    }
                }
            }

            return (groupIds, templates);
        }

        private static Dictionary<string, HashSet<string>> CollectTemplateLayouts(XDocument ribbonDoc)
        {
            var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var gt in ribbonDoc.Root?.Element("Templates")?.Descendants("GroupTemplate") ?? Enumerable.Empty<XElement>())
            {
                var gtId = ((string)gt.Attribute("Id"))?.Trim();
                if (string.IsNullOrWhiteSpace(gtId)) continue;
                map[gtId] = new HashSet<string>(
                    gt.Elements("Layout")
                        .Select(l => ((string)l.Attribute("Title"))?.Trim())
                        .Where(t => !string.IsNullOrWhiteSpace(t)),
                    StringComparer.OrdinalIgnoreCase);
            }
            return map;
        }

        private static void CleanupUnreferencedLocLabels(XElement root, HashSet<string> candidateLabelIds)
        {
            var locLabelsEl = root?.Element("LocLabels");
            if (locLabelsEl == null || candidateLabelIds.Count == 0) return;

            var stillReferenced = new HashSet<string>(
                root.Element("CustomActions")?.Descendants()
                    .SelectMany(d => d.Attributes())
                    .Select(a => a.Value)
                    .Where(v => !string.IsNullOrWhiteSpace(v) && v.StartsWith("$LocLabels:", StringComparison.OrdinalIgnoreCase))
                    .Select(v => v.Substring("$LocLabels:".Length)) ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);

            locLabelsEl.Elements("LocLabel")
                .Where(l =>
                {
                    var id = (string)l.Attribute("Id");
                    return !string.IsNullOrWhiteSpace(id) && candidateLabelIds.Contains(id) && !stillReferenced.Contains(id);
                })
                .ToList()
                .ForEach(l => l.Remove());
        }
    }
}
