using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.App
{
    internal sealed class AppNavigationOperationsResult
    {
        public string ModifiedSiteMapXml { get; set; }
        public List<string> OperationSummaries { get; set; } = [];
        public List<string> AddedEntities { get; set; } = [];
        internal HashSet<XElement> ComponentItems { get; } = [];
        internal Dictionary<XElement, string> ItemIconNames { get; } = [];
        public int ChangedOperations { get; set; }
        public int NoOpOperations { get; set; }
        public bool? ShowHome { get; set; }
        public bool? ShowRecents { get; set; }
        public bool? ShowPinned { get; set; }
        public bool? EnableCollapsibleGroups { get; set; }
        public bool HasXmlChanges { get; set; }
        public bool HasNavigationOptionChanges => ShowHome.HasValue || ShowRecents.HasValue || ShowPinned.HasValue || EnableCollapsibleGroups.HasValue;
        public bool HasChanges => ChangedOperations > 0;
    }

    internal sealed class AppNavigationOperationException : Exception
    {
        public string Action { get; }
        public string Hint { get; }

        public AppNavigationOperationException(string action, string message, string hint = null) : base(message)
        {
            Action = action;
            Hint = hint;
        }
    }

    internal static class AppNavigationOperationsHelper
    {
        internal static AppNavigationOperationsResult ApplyOperations(
            XDocument doc, List<JsonElement> operations, int lcid)
        {
            if (doc.Root == null)
                doc.Add(new XElement("SiteMap"));

            var result = new AppNavigationOperationsResult();
            foreach (var op in operations)
            {
                var action = GetStringProp(op, "action");
                if (string.IsNullOrWhiteSpace(action))
                    throw new AppNavigationOperationException("", "Each operation must have an 'action' field.",
                        "Add an \"action\" field to every operation, e.g. \"action\":\"add_group\".");

                try
                {
                    var normalizedAction = action.Trim().ToLowerInvariant();
                    var summary = Dispatch(doc, op, normalizedAction, lcid, result);
                    result.OperationSummaries.Add(summary);
                    if (IsNoOpSummary(summary))
                        result.NoOpOperations++;
                    else
                    {
                        result.ChangedOperations++;
                        if (normalizedAction != "set_navigation_options")
                            result.HasXmlChanges = true;
                    }
                }
                catch (AppNavigationOperationException)
                {
                    throw;
                }
                catch (InvalidOperationException ex)
                {
                    throw new AppNavigationOperationException(action, ex.Message,
                        "Fix the operation fields per the message and re-call; use manage_ui(resource='app', action='detail') to inspect current area/group/item ids.");
                }
            }

            result.ModifiedSiteMapXml = doc.ToString(SaveOptions.None);
            return result;
        }

        private static bool IsNoOpSummary(string summary) =>
            !string.IsNullOrWhiteSpace(summary) &&
            summary.IndexOf("no changes made", StringComparison.OrdinalIgnoreCase) >= 0;

        private static readonly Dictionary<string, string> AllowedSiteMapPrivileges = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Read"] = "Read",
            ["Write"] = "Write",
            ["Create"] = "Create",
            ["Delete"] = "Delete",
            ["Append"] = "Append",
            ["AppendTo"] = "AppendTo",
            ["Share"] = "Share",
            ["Assign"] = "Assign",
            ["All"] = "All"
        };

        private static string Dispatch(XDocument doc, JsonElement op, string action, int lcid, AppNavigationOperationsResult result) =>
            action switch
            {
                "add_area" => AddArea(doc, op, lcid),
                "rename_area" => UpdateArea(doc, op, lcid, requireLabel: true),
                "update_area" => UpdateArea(doc, op, lcid, requireLabel: false),
                "order_area" => OrderArea(doc, op),
                "remove_area" => RemoveArea(doc, op),
                "add_group" => AddGroup(doc, op, lcid),
                "rename_group" => UpdateGroup(doc, op, lcid, requireLabel: true),
                "update_group" => UpdateGroup(doc, op, lcid, requireLabel: false),
                "order_group" => OrderGroup(doc, op),
                "remove_group" => RemoveGroup(doc, op),
                "add_item" => AddItem(doc, op, lcid, result),
                "update_item" => UpdateItem(doc, op, lcid, result),
                "move_item" => MoveItem(doc, op),
                "remove_item" => RemoveItem(doc, op),
                "add_privilege" => AddPrivilege(doc, op),
                "remove_privilege" => RemovePrivilege(doc, op),
                "set_navigation_options" => SetNavigationOptions(op, result),
                _ => throw new InvalidOperationException(
                    $"Unknown action '{action}'. Valid actions: add_area, rename_area, update_area, order_area, remove_area, add_group, rename_group, update_group, order_group, remove_group, add_item, update_item, move_item, remove_item, add_privilege, remove_privilege, set_navigation_options.")
            };

        private static string SetNavigationOptions(JsonElement op, AppNavigationOperationsResult result)
        {
            var updates = new List<string>();
            bool? ReadOptionalBool(string propName)
            {
                if (!op.TryGetProperty(propName, out var el) || el.ValueKind == JsonValueKind.Null)
                    return null;
                if (el.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidOperationException($"set_navigation_options.{propName} must be a JSON Boolean (true or false).");
                return el.GetBoolean();
            }

            if (ReadOptionalBool("show_home") is { } showHome)
            {
                result.ShowHome = showHome;
                updates.Add($"show_home={showHome.ToString().ToLowerInvariant()}");
            }
            if (ReadOptionalBool("show_recents") is { } showRecents)
            {
                result.ShowRecents = showRecents;
                updates.Add($"show_recents={showRecents.ToString().ToLowerInvariant()}");
            }
            if (ReadOptionalBool("show_pinned") is { } showPinned)
            {
                result.ShowPinned = showPinned;
                updates.Add($"show_pinned={showPinned.ToString().ToLowerInvariant()}");
            }
            if (ReadOptionalBool("enable_collapsible_groups") is { } collapsible)
            {
                result.EnableCollapsibleGroups = collapsible;
                updates.Add($"enable_collapsible_groups={collapsible.ToString().ToLowerInvariant()}");
            }

            if (updates.Count == 0)
                throw new InvalidOperationException("set_navigation_options requires at least one boolean flag: show_home, show_recents, show_pinned, or enable_collapsible_groups.");

            return $"Set navigation options ({string.Join(", ", updates)})";
        }

        private static string AddArea(XDocument doc, JsonElement op, int lcid)
        {
            var label = RequiredLabel(op, "add_area");
            var id = GetStringProp(op, "id") ?? $"area_{Sanitize(label)}";
            if (FindArea(doc, id) != null)
                return $"Area '{label}' already exists (Id={id}); no changes made";

            var area = new XElement("Area",
                new XAttribute("Id", id),
                new XAttribute("ResourceId", "SitemapDesigner.NewArea"),
                new XAttribute("ShowGroups", GetBoolString(op, "show_groups", "true")));
            var icon = GetStringProp(op, "icon");
            if (!string.IsNullOrWhiteSpace(icon))
                area.Add(new XAttribute("Icon", icon));
            area.Add(BuildTitles(label, lcid));

            InsertElement(doc.Root, area, GetStringProp(op, "position"), "Area", r => FindArea(doc, r));
            return $"Added Area '{label}' (Id={id})";
        }

        private static string UpdateArea(XDocument doc, JsonElement op, int defaultLcid, bool requireLabel)
        {
            var actionName = requireLabel ? "rename_area" : "update_area";
            var areaId = GetStringProp(op, "area_id") ?? GetStringProp(op, "area") ?? GetStringProp(op, "id");
            if (string.IsNullOrWhiteSpace(areaId))
                throw new InvalidOperationException($"{actionName} requires 'area_id' (or 'area').");
            areaId = areaId.Trim();

            var matches = FindAreasById(doc, areaId);
            if (matches.Count == 0)
                throw new InvalidOperationException($"Area '{areaId}' not found.");
            if (matches.Count > 1)
                throw new InvalidOperationException($"Multiple Area elements share Id '{areaId}'. Area IDs must be unique.");

            var area = matches[0];
            var label = GetLabel(op);
            if (requireLabel && string.IsNullOrWhiteSpace(label))
                throw new InvalidOperationException("rename_area requires 'title' or 'label'.");

            var effectiveLcid = ReadOptionalLcid(op, actionName, "lcid", defaultLcid);
            var description = ReadOptionalStringAllowEmpty(op, actionName, "description");
            var descriptionLcid = ReadOptionalLcid(op, actionName, "description_lcid", effectiveLcid);
            var showGroups = ReadOptionalBoolProp(op, actionName, "show_groups");
            var icon = ReadOptionalString(op, actionName, "icon");

            if (string.IsNullOrWhiteSpace(label) && description == null && !showGroups.HasValue && icon == null)
                throw new InvalidOperationException($"{actionName} requires at least one of 'title'/'label', 'description', 'show_groups', or 'icon'.");

            var changed = false;
            if (!string.IsNullOrWhiteSpace(label))
                changed |= UpsertLocalizedTitle(area, effectiveLcid, label.Trim());
            if (description != null)
                changed |= UpsertLocalizedDescription(area, descriptionLcid, description);
            if (showGroups.HasValue)
            {
                var valueStr = showGroups.Value ? "true" : "false";
                if (!string.Equals(area.Attribute("ShowGroups")?.Value, valueStr, StringComparison.OrdinalIgnoreCase))
                {
                    area.SetAttributeValue("ShowGroups", valueStr);
                    changed = true;
                }
            }
            if (icon != null && !string.Equals(area.Attribute("Icon")?.Value, icon, StringComparison.Ordinal))
            {
                area.SetAttributeValue("Icon", icon);
                changed = true;
            }

            return changed
                ? $"Updated Area '{areaId}' (LCID={effectiveLcid})"
                : $"Area '{areaId}' already matches; no changes made";
        }

        private static string UpdateGroup(XDocument doc, JsonElement op, int defaultLcid, bool requireLabel)
        {
            var actionName = requireLabel ? "rename_group" : "update_group";
            var groupId = GetStringProp(op, "group_id") ?? GetStringProp(op, "group") ?? GetStringProp(op, "id");
            if (string.IsNullOrWhiteSpace(groupId))
                throw new InvalidOperationException($"{actionName} requires 'group_id' (or 'group').");
            groupId = groupId.Trim();

            var areaId = GetStringProp(op, "area_id") ?? GetStringProp(op, "area");
            List<XElement> matches;
            if (!string.IsNullOrWhiteSpace(areaId))
            {
                var areas = FindAreasById(doc, areaId.Trim());
                if (areas.Count == 0)
                    throw new InvalidOperationException($"Area '{areaId.Trim()}' not found.");
                if (areas.Count > 1)
                    throw new InvalidOperationException($"Multiple Area elements share Id '{areaId.Trim()}'. Area IDs must be unique.");
                matches = FindGroupsById(areas[0], groupId);
            }
            else
            {
                matches = FindGroupsById(doc, groupId);
            }

            if (matches.Count == 0)
                throw new InvalidOperationException($"Group '{groupId}' not found.");
            if (matches.Count > 1)
                throw new InvalidOperationException($"Multiple Group elements share Id '{groupId}'. Provide 'area_id' to disambiguate or ensure Group IDs are unique.");

            var group = matches[0];
            var label = GetLabel(op);
            if (requireLabel && string.IsNullOrWhiteSpace(label))
                throw new InvalidOperationException("rename_group requires 'title' or 'label'.");

            var effectiveLcid = ReadOptionalLcid(op, actionName, "lcid", defaultLcid);
            var description = ReadOptionalStringAllowEmpty(op, actionName, "description");
            var descriptionLcid = ReadOptionalLcid(op, actionName, "description_lcid", effectiveLcid);
            var isProfile = ReadOptionalBoolProp(op, actionName, "is_profile");

            if (string.IsNullOrWhiteSpace(label) && description == null && !isProfile.HasValue)
                throw new InvalidOperationException($"{actionName} requires at least one of 'title'/'label', 'description', or 'is_profile'.");

            var changed = false;
            if (!string.IsNullOrWhiteSpace(label))
                changed |= UpsertLocalizedTitle(group, effectiveLcid, label.Trim());
            if (description != null)
                changed |= UpsertLocalizedDescription(group, descriptionLcid, description);
            if (isProfile.HasValue)
            {
                var valueStr = isProfile.Value ? "true" : "false";
                if (!string.Equals(group.Attribute("IsProfile")?.Value, valueStr, StringComparison.OrdinalIgnoreCase))
                {
                    group.SetAttributeValue("IsProfile", valueStr);
                    changed = true;
                }
            }

            return changed
                ? $"Updated Group '{groupId}' (LCID={effectiveLcid})"
                : $"Group '{groupId}' already matches; no changes made";
        }

        private static string AddPrivilege(XDocument doc, JsonElement op)
        {
            var (subArea, subAreaId, entity, privilege) = ResolvePrivilegeTarget(doc, op, "add_privilege");
            var ns = subArea.Name.Namespace;
            var existing = subArea.Elements(ns + "Privilege").FirstOrDefault(p =>
                string.Equals(p.Attribute("Entity")?.Value, entity, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Attribute("Privilege")?.Value, privilege, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                throw new InvalidOperationException(
                    $"Privilege '{privilege}' for entity '{entity}' already exists on SubArea '{subAreaId}'. Duplicate <Privilege> entries are not allowed.");

            subArea.Add(new XElement(ns + "Privilege",
                new XAttribute("Entity", entity),
                new XAttribute("Privilege", privilege)));
            return $"Added Privilege (Entity='{entity}', Privilege='{privilege}') to SubArea '{subAreaId}'";
        }

        private static string RemovePrivilege(XDocument doc, JsonElement op)
        {
            var (subArea, subAreaId, entity, privilege) = ResolvePrivilegeTarget(doc, op, "remove_privilege");
            var ns = subArea.Name.Namespace;
            var existing = subArea.Elements(ns + "Privilege").FirstOrDefault(p =>
                string.Equals(p.Attribute("Entity")?.Value, entity, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(p.Attribute("Privilege")?.Value, privilege, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
                return $"Privilege (Entity='{entity}', Privilege='{privilege}') not found on SubArea '{subAreaId}'; no changes made";

            existing.Remove();
            return $"Removed Privilege (Entity='{entity}', Privilege='{privilege}') from SubArea '{subAreaId}'";
        }

        private static (XElement SubArea, string SubAreaId, string Entity, string Privilege) ResolvePrivilegeTarget(
            XDocument doc, JsonElement op, string action)
        {
            var subAreaId = GetStringProp(op, "subarea_id") ?? GetStringProp(op, "subarea") ?? GetStringProp(op, "item");
            if (string.IsNullOrWhiteSpace(subAreaId))
                throw new InvalidOperationException($"{action} requires 'subarea_id'.");
            subAreaId = subAreaId.Trim();

            var entity = GetStringProp(op, "entity");
            if (string.IsNullOrWhiteSpace(entity))
                throw new InvalidOperationException($"{action} requires non-empty 'entity'.");
            entity = entity.Trim();

            var rawPrivilege = GetStringProp(op, "privilege");
            if (string.IsNullOrWhiteSpace(rawPrivilege) ||
                !AllowedSiteMapPrivileges.TryGetValue(rawPrivilege.Trim(), out var canonicalPrivilege))
            {
                throw new InvalidOperationException(
                    $"Invalid privilege '{rawPrivilege ?? ""}' for {action}. Allowed privileges: Read, Write, Create, Delete, Append, AppendTo, Share, Assign, All.");
            }

            var matches = FindSubAreasById(doc, subAreaId);
            if (matches.Count == 0)
                throw new InvalidOperationException($"SubArea '{subAreaId}' not found.");
            if (matches.Count > 1)
                throw new InvalidOperationException($"Multiple SubArea elements share Id '{subAreaId}'. SubArea IDs must be unique.");

            return (matches[0], subAreaId, entity, canonicalPrivilege);
        }

        private static List<XElement> FindAreasById(XDocument doc, string areaId)
        {
            if (doc.Root == null) return [];
            var ns = doc.Root.Name.Namespace;
            return doc.Root.Elements(ns + "Area")
                .Where(a => string.Equals(a.Attribute("Id")?.Value, areaId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static List<XElement> FindGroupsById(XElement area, string groupId)
        {
            var ns = area.Name.Namespace;
            return area.Elements(ns + "Group")
                .Where(g => string.Equals(g.Attribute("Id")?.Value, groupId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static List<XElement> FindGroupsById(XDocument doc, string groupId)
        {
            if (doc.Root == null) return [];
            var ns = doc.Root.Name.Namespace;
            return doc.Root.Elements(ns + "Area")
                .SelectMany(a => a.Elements(ns + "Group"))
                .Where(g => string.Equals(g.Attribute("Id")?.Value, groupId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static List<XElement> FindSubAreasById(XDocument doc, string subAreaId)
        {
            if (doc.Root == null) return [];
            var ns = doc.Root.Name.Namespace;
            return doc.Root.Descendants(ns + "SubArea")
                .Where(sa => string.Equals(sa.Attribute("Id")?.Value, subAreaId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        private static bool UpsertLocalizedTitle(XElement parent, int lcid, string titleValue)
        {
            var ns = parent.Name.Namespace;
            var titles = parent.Element(ns + "Titles");
            if (titles == null)
            {
                titles = new XElement(ns + "Titles",
                    new XElement(ns + "Title",
                        new XAttribute("LCID", lcid),
                        new XAttribute("Title", titleValue)));
                parent.AddFirst(titles);
                return true;
            }

            var existing = titles.Elements(ns + "Title")
                .FirstOrDefault(t => (int?)t.Attribute("LCID") == lcid);
            if (existing == null)
            {
                titles.Add(new XElement(ns + "Title",
                    new XAttribute("LCID", lcid),
                    new XAttribute("Title", titleValue)));
                return true;
            }

            if (string.Equals(existing.Attribute("Title")?.Value, titleValue, StringComparison.Ordinal))
                return false;

            existing.SetAttributeValue("Title", titleValue);
            return true;
        }

        private static bool UpsertLocalizedDescription(XElement parent, int lcid, string descriptionValue)
        {
            var ns = parent.Name.Namespace;
            var descriptions = parent.Element(ns + "Descriptions");
            if (descriptions == null)
            {
                descriptions = new XElement(ns + "Descriptions",
                    new XElement(ns + "Description",
                        new XAttribute("LCID", lcid),
                        new XAttribute("Description", descriptionValue)));
                var titles = parent.Element(ns + "Titles");
                if (titles != null)
                    titles.AddAfterSelf(descriptions);
                else
                    parent.AddFirst(descriptions);
                return true;
            }

            var existing = descriptions.Elements(ns + "Description")
                .FirstOrDefault(d => (int?)d.Attribute("LCID") == lcid);
            if (existing == null)
            {
                descriptions.Add(new XElement(ns + "Description",
                    new XAttribute("LCID", lcid),
                    new XAttribute("Description", descriptionValue)));
                return true;
            }

            if (string.Equals(existing.Attribute("Description")?.Value, descriptionValue, StringComparison.Ordinal))
                return false;

            existing.SetAttributeValue("Description", descriptionValue);
            return true;
        }

        private static int ReadOptionalLcid(JsonElement op, string action, string propName, int defaultLcid)
        {
            if (!TryGetPropertyIgnoreCase(op, propName, out var el) || el.ValueKind == JsonValueKind.Null)
                return defaultLcid;
            if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var num) && num > 0)
                return num;
            if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString()?.Trim(), out var parsed) && parsed > 0)
                return parsed;
            throw new InvalidOperationException($"{action}.{propName} must be a positive integer LCID (e.g. 1033, 1066).");
        }

        private static bool? ReadOptionalBoolProp(JsonElement op, string action, string propName)
        {
            if (!TryGetPropertyIgnoreCase(op, propName, out var el) || el.ValueKind == JsonValueKind.Null)
                return null;
            if (el.ValueKind is JsonValueKind.True or JsonValueKind.False)
                return el.GetBoolean();
            if (el.ValueKind == JsonValueKind.String && bool.TryParse(el.GetString()?.Trim(), out var parsed))
                return parsed;
            throw new InvalidOperationException($"{action}.{propName} must be a JSON Boolean (true or false).");
        }

        private static string ReadOptionalStringAllowEmpty(JsonElement op, string action, string propName)
        {
            if (!TryGetPropertyIgnoreCase(op, propName, out var el) || el.ValueKind == JsonValueKind.Null)
                return null;
            if (el.ValueKind != JsonValueKind.String)
                throw new InvalidOperationException($"{action}.{propName} must be a string.");
            return el.GetString();
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement op, string name, out JsonElement value)
        {
            if (op.TryGetProperty(name, out value))
                return true;
            foreach (var prop in op.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        private static string OrderArea(XDocument doc, JsonElement op)
        {
            var areaRef = Required(op, "area", "order_area");
            var area = FindArea(doc, areaRef)
                ?? throw new InvalidOperationException($"Area '{areaRef}' not found.");
            InsertElement(doc.Root, area, Required(op, "position", "order_area"), "Area", r => FindArea(doc, r));
            return $"Moved Area '{GetTitle(area) ?? area.Attribute("Id")?.Value}' to position '{GetStringProp(op, "position")}'";
        }

        private static string RemoveArea(XDocument doc, JsonElement op)
        {
            var areaRef = Required(op, "area", "remove_area");
            var area = FindArea(doc, areaRef)
                ?? throw new InvalidOperationException($"Area '{areaRef}' not found.");
            var label = GetTitle(area) ?? area.Attribute("Id")?.Value;
            area.Remove();
            return $"Removed Area '{label}' from navigation";
        }

        private static string AddGroup(XDocument doc, JsonElement op, int lcid)
        {
            var areaRef = Required(op, "area", "add_group");
            var label = RequiredLabel(op, "add_group");
            var area = FindArea(doc, areaRef)
                ?? throw new InvalidOperationException($"Area '{areaRef}' not found.");
            var id = GetStringProp(op, "id") ?? $"group_{Sanitize(label)}";
            if (FindGroup(area, id) != null)
                return $"Group '{label}' already exists in Area '{GetTitle(area)}'; no changes made";

            var group = new XElement("Group",
                new XAttribute("Id", id),
                new XAttribute("ResourceId", "SitemapDesigner.NewGroup"),
                new XAttribute("IsProfile", "false"),
                new XAttribute("ToolTipResourseId", "SitemapDesigner.Unknown"));
            group.Add(BuildTitles(label, lcid));

            InsertElement(area, group, GetStringProp(op, "position"), "Group", r => FindGroup(area, r));
            return $"Added Group '{label}' (Id={id}) to Area '{GetTitle(area)}'";
        }

        private static string OrderGroup(XDocument doc, JsonElement op)
        {
            var areaRef = Required(op, "area", "order_group");
            var groupRef = Required(op, "group", "order_group");
            var area = FindArea(doc, areaRef)
                ?? throw new InvalidOperationException($"Area '{areaRef}' not found.");
            var group = FindGroup(area, groupRef)
                ?? throw new InvalidOperationException($"Group '{groupRef}' not found in Area '{GetTitle(area)}'.");
            InsertElement(area, group, Required(op, "position", "order_group"), "Group", r => FindGroup(area, r));
            return $"Moved Group '{GetTitle(group)}' in Area '{GetTitle(area)}' to position '{GetStringProp(op, "position")}'";
        }

        private static string RemoveGroup(XDocument doc, JsonElement op)
        {
            var areaRef = Required(op, "area", "remove_group");
            var groupRef = Required(op, "group", "remove_group");
            var area = FindArea(doc, areaRef)
                ?? throw new InvalidOperationException($"Area '{areaRef}' not found.");
            var group = FindGroup(area, groupRef)
                ?? throw new InvalidOperationException($"Group '{groupRef}' not found in Area '{GetTitle(area)}'.");
            var label = GetTitle(group) ?? group.Attribute("Id")?.Value;
            group.Remove();
            return $"Removed Group '{label}' from Area '{GetTitle(area)}'";
        }

        private static string AddItem(XDocument doc, JsonElement op, int lcid, AppNavigationOperationsResult result)
        {
            var areaRef = Required(op, "area", "add_item");
            var groupRef = Required(op, "group", "add_item");
            var target = ReadItemTarget(op, "add_item")
                ?? throw new InvalidOperationException("add_item requires 'entity', 'url', 'dashboard_id' (alias: 'default_dashboard'), 'webresource', or 'page'.");
            var icon = ReadItemIcon(op, "add_item", target.Kind is "Dashboard" or "WebResource" or "Page");
            var area = FindArea(doc, areaRef)
                ?? throw new InvalidOperationException($"Area '{areaRef}' not found.");
            var group = FindGroup(area, groupRef)
                ?? throw new InvalidOperationException($"Group '{groupRef}' not found in Area '{GetTitle(area)}'.");

            if (target.Attribute == "Entity" && group.Elements("SubArea").Any(target.Matches))
                return $"Entity item '{target.Value}' already exists in Group '{GetTitle(group)}'; no changes made";

            var label = GetLabel(op);
            var id = GetStringProp(op, "id") ?? $"sa_{Sanitize(target.Attribute == "Entity" ? target.Value : label ?? target.Value)}";
            var existing = group.Elements("SubArea")
                .FirstOrDefault(sa => string.Equals(sa.Attribute("Id")?.Value, id, StringComparison.OrdinalIgnoreCase));
            if (existing != null && target.Matches(existing))
            {
                var existingIcon = GetItemIcon(existing);
                if (icon != null &&
                    !string.Equals(existingIcon, WebResourcePathPrefix + icon, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(existingIcon, WebResourcePrefix + icon, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Item '{id}' already exists with a different icon. Use update_item to set its icon.");
                }
                if (target.IsAppComponent)
                    result.ComponentItems.Add(existing);
                if (SetItemIcon(existing, icon, result))
                    return $"Updated icon for item '{id}' in Group '{GetTitle(group)}'";
                return $"Item '{id}' already exists in Group '{GetTitle(group)}'; no changes made";
            }
            if (FindSubArea(doc, id, null, null).Count > 0)
                throw new AppNavigationOperationException("add_item", $"SubArea id/item '{id}' already exists elsewhere.", "Provide a unique id or set the 'id' field on the add_item operation.");

            var subArea = new XElement("SubArea", new XAttribute("Id", id));
            target.WriteTo(subArea);
            SetItemIcon(subArea, icon, result);
            if (!string.IsNullOrWhiteSpace(label))
                subArea.Add(BuildTitles(label, lcid));

            InsertElement(group, subArea, GetStringProp(op, "position"), "SubArea", r => FindSubAreaInGroup(group, r));
            if (target.Attribute == "Entity" &&
                !result.AddedEntities.Contains(target.Value, StringComparer.OrdinalIgnoreCase))
                result.AddedEntities.Add(target.Value);
            if (target.IsAppComponent)
                result.ComponentItems.Add(subArea);
            return $"Added {target.Kind} item '{target.Value}' (Id={id}) to Group '{GetTitle(group)}' in Area '{GetTitle(area)}'";
        }

        private static string UpdateItem(XDocument doc, JsonElement op, int lcid, AppNavigationOperationsResult result)
        {
            var areaRef = Required(op, "area", "update_item");
            var groupRef = Required(op, "group", "update_item");
            var itemRef = Required(op, "item", "update_item");
            var matches = FindSubArea(doc, itemRef, areaRef, groupRef);
            if (matches.Count != 1)
                throw new InvalidOperationException($"Expected one item matching '{itemRef}' in Group '{groupRef}' / Area '{areaRef}'. Found {matches.Count}.");

            var target = ReadItemTarget(op, "update_item");
            var label = GetLabel(op);
            var subArea = matches[0];
            var supportsIcon = target != null
                ? target.Kind is "Dashboard" or "WebResource" or "Page"
                : subArea.Attribute("DefaultDashboard") != null ||
                  subArea.Attribute("Page") != null ||
                  (subArea.Attribute("Entity") == null &&
                   ((string)subArea.Attribute("Url"))?.StartsWith(WebResourcePrefix, StringComparison.OrdinalIgnoreCase) == true);
            var icon = ReadItemIcon(op, "update_item", supportsIcon);
            if (target == null && string.IsNullOrWhiteSpace(label) && icon == null)
                throw new InvalidOperationException("update_item requires a target or a 'label'. Dashboard, WebResource, and Page items also accept 'icon'.");

            var changed = SetItemIcon(subArea, icon, result);
            if (target != null)
            {
                if (target.RequiresWrite(subArea))
                {
                    if (target.Attribute == "Entity" && subArea.ElementsBeforeSelf("SubArea")
                        .Concat(subArea.ElementsAfterSelf("SubArea")).Any(target.Matches))
                        throw new InvalidOperationException($"Entity item '{target.Value}' already exists in Group '{groupRef}'.");
                    target.WriteTo(subArea);
                    if (target.Attribute == "Entity" &&
                        !result.AddedEntities.Contains(target.Value, StringComparer.OrdinalIgnoreCase))
                        result.AddedEntities.Add(target.Value);
                    changed = true;
                }
                if (target.IsAppComponent)
                    result.ComponentItems.Add(subArea);
                else
                    result.ComponentItems.Remove(subArea);
            }

            if (!string.IsNullOrWhiteSpace(label))
            {
                var titles = subArea.Element("Titles");
                var title = titles?.Elements("Title").FirstOrDefault(t => (int?)t.Attribute("LCID") == lcid);
                if (title == null)
                {
                    if (titles == null)
                        subArea.AddFirst(BuildTitles(label, lcid));
                    else
                        titles.Add(new XElement("Title", new XAttribute("LCID", lcid), new XAttribute("Title", label)));
                    changed = true;
                }
                else if ((string)title.Attribute("Title") != label)
                {
                    title.SetAttributeValue("Title", label);
                    changed = true;
                }
            }

            return changed ? $"Updated item '{itemRef}'" : $"Item '{itemRef}' already matches; no changes made";
        }

        internal const string WebResourcePrefix = "$webresource:";
        private const string WebResourcePathPrefix = "/WebResources/";

        internal static string GetItemIcon(XElement item)
        {
            var vectorIcon = (string)item.Attribute("VectorIcon");
            return string.IsNullOrWhiteSpace(vectorIcon) ? (string)item.Attribute("Icon") : vectorIcon;
        }

        private static string ReadItemIcon(JsonElement op, string action, bool supportsIcon)
        {
            var icon = ReadOptionalString(op, action, "icon");
            if (icon == null)
                return null;
            if (!supportsIcon)
                throw new InvalidOperationException($"{action} supports 'icon' on Dashboard and WebResource items only.");
            var prefix = icon.StartsWith(WebResourcePathPrefix, StringComparison.OrdinalIgnoreCase)
                ? WebResourcePathPrefix : WebResourcePrefix;
            return ReadWebResourceName(icon, action, prefix);
        }

        private static bool SetItemIcon(XElement item, string icon, AppNavigationOperationsResult result)
        {
            if (icon == null)
                return false;
            result.ItemIconNames[item] = icon;
            var path = WebResourcePathPrefix + icon;
            if ((string)item.Attribute("VectorIcon") == path && (string)item.Attribute("Icon") == path)
                return false;
            item.SetAttributeValue("VectorIcon", path);
            item.SetAttributeValue("Icon", path);
            return true;
        }

        private static string ReadOptionalString(JsonElement op, string action, string name)
        {
            if (!op.TryGetProperty(name, out var value))
                return null;
            if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
                throw new InvalidOperationException($"{action} requires '{name}' to be a non-empty string.");
            return value.GetString().Trim();
        }

        private static string ReadWebResourceName(string reference, string action, string prefix)
        {
            var name = reference.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? reference[prefix.Length..].Trim() : reference;
            if (name.Length == 0)
                throw new InvalidOperationException($"{action} requires a web resource name after '{prefix}'.");
            return name;
        }

        private static ItemTarget ReadItemTarget(JsonElement op, string action)
        {
            // Keep the original entity input coercion for existing operation callers.
            var entity = GetStringProp(op, "entity");
            if (op.TryGetProperty("entity", out _) && string.IsNullOrWhiteSpace(entity))
                throw new InvalidOperationException($"{action} requires 'entity'.");
            var url = ReadOptionalString(op, action, "url");
            var dashboard = ReadOptionalString(op, action, "dashboard_id");
            var defaultDashboard = ReadOptionalString(op, action, "default_dashboard");
            var webResource = ReadOptionalString(op, action, "webresource");
            var page = ReadOptionalString(op, action, "page");
            if (dashboard != null && defaultDashboard != null)
                throw new InvalidOperationException($"{action} accepts only one of 'dashboard_id' or 'default_dashboard'.");
            dashboard ??= defaultDashboard;
            if (new[] { entity, url, dashboard, webResource, page }.Count(value => value != null) > 1)
                throw new InvalidOperationException($"{action} accepts only one target: 'entity', 'url', 'dashboard_id' (alias: 'default_dashboard'), 'webresource', or 'page'.");
            if (entity != null)
                return new ItemTarget("Entity", "Entity", entity);
            if (dashboard != null)
            {
                if (!Guid.TryParse(dashboard, out var id) || id == Guid.Empty)
                    throw new InvalidOperationException($"{action} requires a non-empty dashboard GUID.");
                return new ItemTarget("Dashboard", "DefaultDashboard", id.ToString("D"));
            }
            if (webResource != null)
                return new ItemTarget("WebResource", "Url", WebResourcePrefix + ReadWebResourceName(webResource, action, WebResourcePrefix));
            if (page != null)
                return new ItemTarget("Page", "Page", page);
            return url == null ? null : new ItemTarget("URL", "Url", url);
        }

        private sealed record ItemTarget(string Kind, string Attribute, string Value)
        {
            public bool IsAppComponent => Kind is "Dashboard" or "WebResource" or "Page";

            private const string DashboardUrl = "/workplace/home_dashboards.aspx";

            public bool RequiresWrite(XElement item) =>
                !Matches(item) ||
                (Attribute == "DefaultDashboard" &&
                    ((string)item.Attribute(Attribute) != Value || (string)item.Attribute("Url") != DashboardUrl));

            public bool Matches(XElement item)
            {
                var current = (string)item.Attribute(Attribute);
                return Attribute switch
                {
                    "DefaultDashboard" => Guid.TryParse(current, out var id) && id == Guid.Parse(Value),
                    "Url" => item.Attribute("DefaultDashboard") == null && item.Attribute("Entity") == null && item.Attribute("Page") == null &&
                        string.Equals(current, Value, Kind == "WebResource" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
                    _ => string.Equals(current, Value, StringComparison.OrdinalIgnoreCase)
                };
            }

            public void WriteTo(XElement item)
            {
                item.SetAttributeValue("Entity", null);
                item.SetAttributeValue("DefaultDashboard", null);
                item.SetAttributeValue("Url", null);
                item.SetAttributeValue("Page", null);
                item.SetAttributeValue(Attribute, Value);
                if (Kind == "Dashboard")
                    item.SetAttributeValue("Url", DashboardUrl);
            }
        }

        private static string MoveItem(XDocument doc, JsonElement op)
        {
            var itemRef = Required(op, "item", "move_item");
            var toAreaRef = Required(op, "to_area", "move_item");
            var toGroupRef = Required(op, "to_group", "move_item");
            var fromAreaRef = GetStringProp(op, "from_area");
            var fromGroupRef = GetStringProp(op, "from_group");

            var matches = FindSubArea(doc, itemRef, fromAreaRef, fromGroupRef);
            if (matches.Count == 0)
                throw new InvalidOperationException($"Item '{itemRef}' not found.");
            if (matches.Count > 1)
                throw new InvalidOperationException($"Multiple items match '{itemRef}'. Provide from_area and from_group to disambiguate.");

            var toArea = FindArea(doc, toAreaRef)
                ?? throw new InvalidOperationException($"Target Area '{toAreaRef}' not found.");
            var toGroup = FindGroup(toArea, toGroupRef)
                ?? throw new InvalidOperationException($"Target Group '{toGroupRef}' not found in Area '{GetTitle(toArea)}'.");

            var subArea = matches[0];
            var desc = subArea.Attribute("Entity")?.Value ?? GetTitle(subArea) ?? subArea.Attribute("Id")?.Value;
            InsertElement(toGroup, subArea, GetStringProp(op, "position"), "SubArea", r => FindSubAreaInGroup(toGroup, r));
            return $"Moved item '{desc}' to Group '{GetTitle(toGroup)}' in Area '{GetTitle(toArea)}'";
        }

        private static string RemoveItem(XDocument doc, JsonElement op)
        {
            var areaRef = Required(op, "area", "remove_item");
            var groupRef = Required(op, "group", "remove_item");
            var itemRef = Required(op, "item", "remove_item");
            var matches = FindSubArea(doc, itemRef, areaRef, groupRef);
            if (matches.Count == 0)
                throw new InvalidOperationException($"Item '{itemRef}' not found in Group '{groupRef}' / Area '{areaRef}'.");
            if (matches.Count > 1)
                throw new InvalidOperationException($"Multiple items match '{itemRef}'. Provide a more specific item id or entity logical name.");
            var subArea = matches[0];
            var desc = subArea.Attribute("Entity")?.Value ?? GetTitle(subArea) ?? subArea.Attribute("Id")?.Value;
            subArea.Remove();
            return $"Removed item '{desc}' from navigation";
        }

        private static void InsertElement(
            XElement parent,
            XElement element,
            string position,
            string siblingName,
            Func<string, XElement> findSibling)
        {
            if (parent == null)
                throw new InvalidOperationException("SiteMap root is missing.");

            if (element.Parent != null)
                element.Remove();
            position = string.IsNullOrWhiteSpace(position) ? "last" : position.Trim();
            var siblings = parent.Elements(siblingName).ToList();
            if (siblings.Count == 0 || position.Equals("last", StringComparison.OrdinalIgnoreCase))
            {
                parent.Add(element);
                return;
            }
            if (position.Equals("first", StringComparison.OrdinalIgnoreCase))
            {
                siblings[0].AddBeforeSelf(element);
                return;
            }

            if (TryParseOneBasedIndex(position, out var index))
            {
                InsertAt(parent, element, siblingName, index);
                return;
            }

            var (mode, reference) = SplitRelativePosition(position);
            if (mode == null)
                throw new InvalidOperationException($"Unsupported position '{position}'. Use first, last, before:<target>, after:<target>, index:<n>, or a 1-based number.");

            var refEl = findSibling(reference)
                ?? throw new InvalidOperationException($"Reference '{reference}' not found for position '{position}'.");
            if (refEl.Parent != parent)
                throw new InvalidOperationException($"Reference '{reference}' is not in the same parent.");

            if (mode == "before") refEl.AddBeforeSelf(element);
            else refEl.AddAfterSelf(element);
        }

        private static void InsertAt(XElement parent, XElement element, string siblingName, int oneBasedIndex)
        {
            var siblings = parent.Elements(siblingName).ToList();
            if (oneBasedIndex <= 1)
            {
                if (siblings.Count == 0) parent.Add(element);
                else siblings[0].AddBeforeSelf(element);
                return;
            }

            if (oneBasedIndex > siblings.Count)
            {
                parent.Add(element);
                return;
            }

            siblings[oneBasedIndex - 1].AddBeforeSelf(element);
        }

        private static XElement FindArea(XDocument doc, string reference) =>
            doc.Root?.Elements("Area").FirstOrDefault(a => Matches(a, reference));

        private static XElement FindGroup(XElement area, string reference) =>
            area?.Elements("Group").FirstOrDefault(g => Matches(g, reference));

        private static XElement FindSubAreaInGroup(XElement group, string reference) =>
            group?.Elements("SubArea").FirstOrDefault(sa => MatchesSubArea(sa, reference));

        private static List<XElement> FindSubArea(XDocument doc, string reference, string areaRef, string groupRef)
        {
            var areas = doc.Root?.Elements("Area") ?? [];
            if (!string.IsNullOrWhiteSpace(areaRef))
                areas = areas.Where(a => Matches(a, areaRef));

            var matches = new List<XElement>();
            foreach (var area in areas)
            {
                var groups = area.Elements("Group");
                if (!string.IsNullOrWhiteSpace(groupRef))
                    groups = groups.Where(g => Matches(g, groupRef));
                foreach (var group in groups)
                    matches.AddRange(group.Elements("SubArea").Where(sa => MatchesSubArea(sa, reference)));
            }
            return matches;
        }

        private static bool Matches(XElement element, string reference)
        {
            if (element == null || string.IsNullOrWhiteSpace(reference)) return false;
            return string.Equals(element.Attribute("Id")?.Value, reference, StringComparison.OrdinalIgnoreCase)
                || string.Equals(GetTitle(element), reference, StringComparison.OrdinalIgnoreCase);
        }

        private static bool MatchesSubArea(XElement element, string reference) =>
            Matches(element, reference)
            || string.Equals(element?.Attribute("Entity")?.Value, reference, StringComparison.OrdinalIgnoreCase);

        private static XElement BuildTitles(string label, int lcid) =>
            new("Titles", new XElement("Title",
                new XAttribute("LCID", lcid),
                new XAttribute("Title", label)));

        private static string GetTitle(XElement element) =>
            element?.Element("Titles")?.Elements("Title").FirstOrDefault()?.Attribute("Title")?.Value;

        private static string Required(JsonElement op, string name, string action)
        {
            var value = GetStringProp(op, name);
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException($"{action} requires '{name}'.");
            return value;
        }

        private static string RequiredLabel(JsonElement op, string action)
        {
            var label = GetLabel(op);
            if (string.IsNullOrWhiteSpace(label))
                throw new InvalidOperationException($"{action} requires 'label' (alias: 'title' or 'name').");
            return label;
        }

        private static string GetLabel(JsonElement op)
            => GetStringProp(op, "label")
                ?? GetStringProp(op, "title")
                ?? GetStringProp(op, "name");

        private static string GetStringProp(JsonElement op, string name)
        {
            if (!op.TryGetProperty(name, out var prop))
                return null;
            return prop.ValueKind switch
            {
                JsonValueKind.String => prop.GetString(),
                JsonValueKind.Number => prop.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null
            };
        }

        private static string GetBoolString(JsonElement op, string name, string defaultValue)
        {
            if (!op.TryGetProperty(name, out var prop))
                return defaultValue;
            return prop.ValueKind switch
            {
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.String => prop.GetString()?.Equals("true", StringComparison.OrdinalIgnoreCase) == true ? "true" : "false",
                _ => defaultValue
            };
        }

        private static bool TryParseOneBasedIndex(string position, out int index)
        {
            index = 0;
            if (string.IsNullOrWhiteSpace(position)) return false;
            var p = position.Trim();
            if (p.StartsWith("index:", StringComparison.OrdinalIgnoreCase))
                p = p.Substring("index:".Length);
            return int.TryParse(p, out index) && index > 0;
        }

        private static (string Mode, string Reference) SplitRelativePosition(string position)
        {
            var parts = position.Split(':', 2);
            if (parts.Length != 2) return (null, null);
            var mode = parts[0].Trim().ToLowerInvariant();
            if (mode != "before" && mode != "after") return (null, null);
            return (mode, parts[1].Trim());
        }

        private static string Sanitize(string input)
        {
            var sanitized = Regex.Replace(input ?? "", @"[^A-Za-z0-9_]+", "_").Trim('_').ToLowerInvariant();
            return string.IsNullOrWhiteSpace(sanitized) ? Guid.NewGuid().ToString("N") : sanitized;
        }
    }
}
