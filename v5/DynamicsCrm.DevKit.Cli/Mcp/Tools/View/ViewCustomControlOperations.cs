#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.View
{
    internal static class ViewCustomControlOperations
    {
        internal const string PowerAppsOneGridName = "Microsoft.PowerApps.PowerAppsOneGrid";
        private const string ReadOnlyGridControlId = "{E7A81278-8635-4d9e-8D4D-59480B391C5B}";
        private const int SavedQueryComponentType = 26;

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            Guid viewId,
            McpPayload payload,
            string? solutionName,
            Func<Task<string>> resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var query = new QueryExpression("savedquery")
                {
                    ColumnSet = new ColumnSet("name", "returnedtypecode", "layoutxml", "fetchxml", "querytype", "ismanaged", "iscustomizable"),
                    TopCount = 1
                };
                query.Criteria.AddCondition("savedqueryid", ConditionOperator.Equal, viewId);
                var view = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
                if (view == null)
                    return McpToolResults.Error($"No system view found with ID '{viewId:D}'.");

                var viewName = view.GetAttributeValue<string>("name") ?? viewId.ToString("D");
                var entity = view.GetAttributeValue<string>("returnedtypecode");
                var layoutXml = view.GetAttributeValue<string>("layoutxml");
                var fetchXml = view.GetAttributeValue<string>("fetchxml");

                if (view.GetAttributeValue<BooleanManagedProperty>("iscustomizable")?.Value == false)
                    return McpToolResults.Error($"System view '{viewName}' ({viewId:D}) is protected from customization.");
                if (string.IsNullOrWhiteSpace(entity))
                    return McpToolResults.Error($"System view '{viewId:D}' has no table logical name.");
                if (string.IsNullOrWhiteSpace(layoutXml))
                    return McpToolResults.Error($"System view '{viewName}' ({viewId:D}) has no LayoutXML.");

                var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
                var publish = payload.GetBool("publish", true);

                XDocument doc;
                try
                {
                    doc = XDocument.Parse(layoutXml, LoadOptions.PreserveWhitespace);
                }
                catch (Exception ex)
                {
                    return McpToolResults.Error($"Failed to parse LayoutXML for view '{viewName}': {ex.Message}");
                }

                var grid = doc.Root;
                if (grid == null || !string.Equals(grid.Name.LocalName, "grid", StringComparison.OrdinalIgnoreCase))
                    return McpToolResults.Error($"LayoutXML for view '{viewName}' does not have a <grid> root element.");

                string summary;
                string? effectiveControlName;
                int[] effectiveFormFactors;

                if (action == "unbind_control")
                {
                    var factors = ParseFormFactors(payload, defaultAll: false);
                    var existingDescriptions = grid.Element("controlDescriptions");
                    if (existingDescriptions == null)
                        return McpToolResults.Success(
                            $"No custom control bindings exist on view '{viewName}' ({viewId:D}).",
                            new { action, status = "no_changes", viewId, viewName, entity, customControls = Array.Empty<object>() });

                    if (factors == null || factors.Length == 0)
                    {
                        existingDescriptions.Remove();
                        effectiveFormFactors = [0, 1, 2];
                    }
                    else
                    {
                        var factorStrings = factors.Select(f => f.ToString()).ToHashSet(StringComparer.Ordinal);
                        foreach (var ctrl in existingDescriptions.Descendants("customControl")
                            .Where(c => c.Attribute("name") != null && factorStrings.Contains(c.Attribute("formFactor")?.Value ?? ""))
                            .ToList())
                        {
                            ctrl.Remove();
                        }
                        if (!existingDescriptions.Descendants("customControl").Any(c => c.Attribute("name") != null))
                            existingDescriptions.Remove();
                        effectiveFormFactors = factors;
                    }

                    effectiveControlName = null;
                    summary = $"unbound custom control from view '{viewName}' ({viewId:D}) on '{entity}'";
                }
                else
                {
                    var factors = ParseFormFactors(payload, defaultAll: true)!;
                    var controlName = payload.GetNullableString("custom_control_name")?.Trim();

                    if (action == "update_control")
                    {
                        var existing = grid.Element("controlDescriptions")?.Descendants("customControl")
                            .FirstOrDefault(c => c.Attribute("name") != null);
                        if (existing == null)
                            return McpToolResults.Error(
                                $"View '{viewName}' ({viewId:D}) has no bound custom control to update. Use action='bind_control' first.");
                        controlName ??= existing.Attribute("name")?.Value;
                    }

                    effectiveControlName = string.IsNullOrWhiteSpace(controlName) ? PowerAppsOneGridName : controlName!;
                    effectiveFormFactors = factors;

                    ApplyControlBinding(grid, effectiveControlName, effectiveFormFactors, payload, mergeExisting: action == "update_control");
                    summary = $"{(action == "bind_control" ? "bound" : "updated")} '{effectiveControlName}' (form_factors=[{string.Join(",", effectiveFormFactors)}]) on view '{viewName}' ({viewId:D}) of '{entity}'";
                }

                var updatedLayoutXml = doc.ToString(SaveOptions.DisableFormatting);
                var boundControls = ExtractCustomControls(updatedLayoutXml);

                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would {summary}.",
                        new
                        {
                            action,
                            status = "not_executed",
                            viewId,
                            viewName,
                            entity,
                            customControlName = effectiveControlName,
                            formFactors = effectiveFormFactors,
                            customControls = boundControls
                        });

                var workspaceFolder = await resolveWorkspace().ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                var backupDir = Path.Combine(workspaceFolder, ".devkit", connection.EnvFolderName, "view", entity);
                Directory.CreateDirectory(backupDir);
                var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
                var safeName = string.Concat(viewName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
                var layoutBackupPath = Path.Combine(backupDir, $"{safeName}_{viewId:N}_{stamp}.layoutxml.xml");
                await File.WriteAllTextAsync(layoutBackupPath, layoutXml, cancellationToken).ConfigureAwait(false);
                string? fetchBackupPath = null;
                if (!string.IsNullOrWhiteSpace(fetchXml))
                {
                    fetchBackupPath = Path.Combine(backupDir, $"{safeName}_{viewId:N}_{stamp}.fetchxml.xml");
                    await File.WriteAllTextAsync(fetchBackupPath, fetchXml, cancellationToken).ConfigureAwait(false);
                }

                var update = new Entity("savedquery", viewId) { ["layoutxml"] = updatedLayoutXml };
                DataverseMutationExecutor.Update(connection.Context, orgService, update);

                var addedToSolution = false;
                string? solutionWarning = null;
                if (!string.IsNullOrWhiteSpace(solutionName))
                {
                    var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                        connection.Context, orgService, viewId, SavedQueryComponentType, solutionName.Trim());
                    addedToSolution = assoc.IsAddToSolution;
                    solutionWarning = assoc.AddToSolutionWarning;
                }

                var published = !publish || PublishHelper.PublishEntity(connection.Context, orgService, entity);
                var status = published ? "updated" : "updated_publish_failed";
                var details = new
                {
                    action,
                    status,
                    viewId,
                    viewName,
                    entity,
                    customControlName = effectiveControlName,
                    formFactors = effectiveFormFactors,
                    customControls = boundControls,
                    published,
                    isAddToSolution = addedToSolution,
                    solutionWarning,
                    layoutBackupPath,
                    fetchBackupPath
                };

                if (!published)
                    return McpToolResults.Partial($"Saved changes ({summary}), but publishing table '{entity}' failed.", details);

                return McpToolResults.Success($"Successfully {summary}{(publish ? " and published" : "")}.", details);
            }
            catch (InvalidOperationException ex)
            {
                return McpToolResults.Error(ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static List<object> ExtractCustomControls(string? layoutXml)
        {
            var list = new List<object>();
            if (string.IsNullOrWhiteSpace(layoutXml)) return list;
            try
            {
                var doc = XDocument.Parse(layoutXml);
                foreach (var cc in doc.Descendants("customControl").Where(c => c.Attribute("name") != null))
                {
                    var parameters = cc.Element("parameters")?.Elements()
                        .ToDictionary(e => e.Name.LocalName, e => e.HasElements ? e.ToString(SaveOptions.DisableFormatting) : e.Value);
                    list.Add(new
                    {
                        name = cc.Attribute("name")?.Value,
                        formFactor = int.TryParse(cc.Attribute("formFactor")?.Value, out var ff) ? ff : (int?)null,
                        parameters
                    });
                }
            }
            catch
            {
                // Ignore malformed layoutxml during inspection
            }
            return list;
        }

        private static void ApplyControlBinding(XElement grid, string controlName, int[] formFactors, McpPayload payload, bool mergeExisting)
        {
            var descriptions = grid.Element("controlDescriptions");
            if (descriptions == null)
            {
                descriptions = new XElement("controlDescriptions");
                grid.Add(descriptions);
            }

            var desc = descriptions.Element("controlDescription");
            if (desc == null)
            {
                desc = new XElement("controlDescription");
                descriptions.Add(desc);
            }

            // Ensure OOB ReadOnly fallback exists
            if (!desc.Elements("customControl").Any(c => string.Equals(c.Attribute("id")?.Value, ReadOnlyGridControlId, StringComparison.OrdinalIgnoreCase)))
            {
                desc.AddFirst(new XElement("customControl",
                    new XAttribute("id", ReadOnlyGridControlId),
                    new XElement("parameters")));
            }

            var newParams = BuildParameterElements(payload);

            foreach (var ff in formFactors)
            {
                var ffStr = ff.ToString();
                var existing = desc.Elements("customControl")
                    .FirstOrDefault(c => c.Attribute("name") != null && c.Attribute("formFactor")?.Value == ffStr);

                if (existing != null && mergeExisting && string.Equals(existing.Attribute("name")?.Value, controlName, StringComparison.OrdinalIgnoreCase))
                {
                    var paramRoot = existing.Element("parameters");
                    if (paramRoot == null)
                    {
                        paramRoot = new XElement("parameters");
                        existing.Add(paramRoot);
                    }
                    foreach (var p in newParams)
                    {
                        paramRoot.Element(p.Name)?.Remove();
                        paramRoot.Add(new XElement(p));
                    }
                }
                else
                {
                    existing?.Remove();
                    var paramRoot = new XElement("parameters");
                    foreach (var p in newParams)
                        paramRoot.Add(new XElement(p));

                    desc.Add(new XElement("customControl",
                        new XAttribute("formFactor", ffStr),
                        new XAttribute("name", controlName),
                        paramRoot));
                }
            }
        }

        private static List<XElement> BuildParameterElements(McpPayload payload)
        {
            var elements = new List<XElement>();

            void AddYesNo(string payloadKey, string xmlName)
            {
                if (!payload.HasKey(payloadKey)) return;
                var el = payload.GetJsonElement(payloadKey);
                if (el?.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw new InvalidOperationException($"payload.{payloadKey} must be a JSON Boolean.");
                elements.Add(new XElement(xmlName,
                    new XAttribute("type", "Enum"),
                    new XAttribute("static", "true"),
                    el.Value.GetBoolean() ? "yes" : "no"));
            }

            AddYesNo("enable_editing", "EnableEditing");
            AddYesNo("enable_filtering", "EnableFiltering");
            AddYesNo("enable_grouping", "EnableGrouping");
            AddYesNo("enable_aggregation", "EnableAggregation");
            AddYesNo("enable_jump_bar", "EnableJumpBar");

            if (payload.HasKey("nested_grid"))
            {
                var nested = payload.GetJsonElement("nested_grid");
                if (nested?.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("payload.nested_grid must be a JSON object with target_entity, view_id, and relationship_name.");
                var n = nested.Value;
                var targetEntity = n.TryGetProperty("target_entity", out var te) && te.ValueKind == JsonValueKind.String ? te.GetString()?.Trim() : null;
                var viewIdRaw = n.TryGetProperty("view_id", out var vi) && vi.ValueKind == JsonValueKind.String ? vi.GetString()?.Trim() : null;
                var relName = n.TryGetProperty("relationship_name", out var rn) && rn.ValueKind == JsonValueKind.String ? rn.GetString()?.Trim() : null;
                var parentRef = n.TryGetProperty("parent_entity_reference", out var pr) && pr.ValueKind == JsonValueKind.String ? pr.GetString()?.Trim() : null;

                if (string.IsNullOrWhiteSpace(targetEntity) || string.IsNullOrWhiteSpace(viewIdRaw) || string.IsNullOrWhiteSpace(relName))
                    throw new InvalidOperationException("payload.nested_grid requires 'target_entity', 'view_id', and 'relationship_name'.");
                if (!Guid.TryParse(viewIdRaw.Trim('{', '}'), out var nestedViewGuid) || nestedViewGuid == Guid.Empty)
                    throw new InvalidOperationException($"payload.nested_grid.view_id '{viewIdRaw}' is not a valid GUID.");

                var childItems = new XElement("ChildItems",
                    new XElement("ViewId", nestedViewGuid.ToString("B").ToUpperInvariant()),
                    new XElement("TargetEntityType", targetEntity),
                    new XElement("RelationshipName", relName));
                if (!string.IsNullOrWhiteSpace(parentRef))
                    childItems.Add(new XElement("ParentEntityReference", parentRef));
                elements.Add(childItems);
            }

            if (payload.HasKey("parameters"))
            {
                var extra = payload.GetJsonElement("parameters");
                if (extra?.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("payload.parameters must be a JSON object.");
                foreach (var prop in extra.Value.EnumerateObject())
                {
                    var val = prop.Value.ValueKind == JsonValueKind.String
                        ? prop.Value.GetString() ?? ""
                        : prop.Value.ToString();
                    elements.Add(new XElement(prop.Name,
                        new XAttribute("type", "SingleLine.Text"),
                        new XAttribute("static", "true"),
                        val));
                }
            }

            return elements;
        }

        private static int[]? ParseFormFactors(McpPayload payload, bool defaultAll)
        {
            if (!payload.HasKey("form_factors"))
                return defaultAll ? [0, 1, 2] : null;

            var el = payload.GetJsonElement("form_factors");
            if (el?.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("payload.form_factors must be an array of integers (0, 1, 2).");

            var list = new List<int>();
            foreach (var item in el.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var ff) || ff is < 0 or > 2)
                    throw new InvalidOperationException("payload.form_factors values must be 0, 1, or 2.");
                if (!list.Contains(ff))
                    list.Add(ff);
            }

            if (list.Count == 0 && defaultAll)
                throw new InvalidOperationException("payload.form_factors cannot be empty.");
            return list.ToArray();
        }
    }
}
