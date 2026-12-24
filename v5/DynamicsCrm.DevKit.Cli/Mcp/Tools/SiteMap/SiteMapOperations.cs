#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.App;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.SiteMap
{
    /// <summary>
    /// Handler for <c>manage_ui(resource='sitemap')</c> supporting <c>list</c>, <c>detail</c>,
    /// <c>update</c>, and delegating <c>delete</c> to <see cref="SiteMapDelete"/>.
    /// </summary>
    internal static class SiteMapOperations
    {
        internal static readonly string[] ListKeys = ["max_records", "is_app_aware", "include_managed"];
        internal static readonly string[] DetailKeys = ["unique_name", "include_xml"];
        internal static readonly string[] UpdateKeys = ["unique_name", "operations", "sitemap_xml", "confirm_default_sitemap", "dry_run", "publish"];
        internal static readonly string[] DeleteKeys = ["publish"];

        private static XmlSchemaSet? _cachedSchemaSet;
        private static readonly object SchemaLock = new();

        internal static Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string? action,
            string? id,
            string? name,
            McpPayload payload,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser)
        {
            var normalizedAction = string.IsNullOrWhiteSpace(action)
                ? "list"
                : action.Trim().ToLowerInvariant();

            return normalizedAction switch
            {
                "list" => Task.FromResult(HandleList(conn, name, payload)),
                "detail" => Task.FromResult(HandleDetail(conn, id, name, payload)),
                "update" => HandleUpdateAsync(conn, id, name, payload, resolveWorkspace, cancellationToken),
                "delete" => HandleDeleteAsync(conn, id, resolveWorkspace, cancellationToken, askUser),
                _ => Task.FromResult(McpToolResults.Error(
                    $"Invalid action '{action ?? ""}' for manage_ui(resource='sitemap').",
                    "Valid values: 'list', 'detail', 'update', 'delete'."))
            };
        }

        private static Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle conn,
            string? id,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser)
        {
            if (!Guid.TryParse(id, out var siteMapId) || siteMapId == Guid.Empty)
                return Task.FromResult(McpToolResults.Error(
                    "id must be a non-empty SiteMap GUID for sitemap delete.",
                    "Provide the orphaned SiteMap GUID in id."));

            return SiteMapDelete.RunAsync(conn, siteMapId, resolveWorkspace, cancellationToken, askUser);
        }

        private static CallToolResult HandleList(ConnectionBundle conn, string? nameFilter, McpPayload payload)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var isAppAwareFilter = payload.GetNullableBool("is_app_aware");
            var includeManaged = payload.GetBool("include_managed", true);

            var query = new QueryExpression("sitemap")
            {
                ColumnSet = new ColumnSet("sitemapid", "sitemapname", "sitemapnameunique", "isappaware", "ismanaged"),
                TopCount = maxRecords,
                Orders = { new OrderExpression("sitemapname", OrderType.Ascending) }
            };

            if (!string.IsNullOrWhiteSpace(nameFilter))
            {
                var trimmed = nameFilter.Trim();
                var orFilter = query.Criteria.AddFilter(LogicalOperator.Or);
                orFilter.AddCondition("sitemapname", ConditionOperator.Like, $"%{trimmed}%");
                orFilter.AddCondition("sitemapnameunique", ConditionOperator.Like, $"%{trimmed}%");
            }
            if (isAppAwareFilter.HasValue)
                query.Criteria.AddCondition("isappaware", ConditionOperator.Equal, isAppAwareFilter.Value);
            if (!includeManaged)
                query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);

            var rows = RetrieveSiteMaps(conn.OrgService, query);
            var filtered = rows.Where(row =>
            {
                if (!string.IsNullOrWhiteSpace(nameFilter))
                {
                    var trimmed = nameFilter.Trim();
                    var smName = row.GetAttributeValue<string>("sitemapname") ?? "";
                    var smUnique = row.GetAttributeValue<string>("sitemapnameunique") ?? "";
                    if (!smName.Contains(trimmed, StringComparison.OrdinalIgnoreCase) &&
                        !smUnique.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                if (isAppAwareFilter.HasValue && row.GetAttributeValue<bool?>("isappaware") != isAppAwareFilter.Value)
                    return false;
                if (!includeManaged && row.GetAttributeValue<bool?>("ismanaged") != false)
                    return false;
                return true;
            }).Take(maxRecords).ToList();

            var entries = filtered.Select(row =>
            {
                var isAppAware = row.GetAttributeValue<bool?>("isappaware");
                return new
                {
                    siteMapId = row.Id.ToString("D"),
                    name = row.GetAttributeValue<string>("sitemapname"),
                    uniqueName = row.GetAttributeValue<string>("sitemapnameunique"),
                    isAppAware,
                    kind = isAppAware == true ? "app_aware" : (isAppAware == false ? "standalone" : "unknown"),
                    isManaged = row.GetAttributeValue<bool?>("ismanaged")
                };
            }).ToList();

            return McpToolResults.Success(
                $"Found {entries.Count} SiteMap record(s).",
                new
                {
                    action = "list",
                    status = "success",
                    totalCount = entries.Count,
                    sitemaps = entries
                });
        }

        private static CallToolResult HandleDetail(ConnectionBundle conn, string? id, string? name, McpPayload payload)
        {
            var uniqueNameSelector = payload.GetNullableString("unique_name");
            var includeXml = payload.GetBool("include_xml", false);

            var (siteMap, error) = ResolveSiteMap(conn.OrgService, id, uniqueNameSelector ?? name, "detail");
            if (error != null)
                return error;

            var siteMapId = siteMap!.Id;
            var smName = siteMap.GetAttributeValue<string>("sitemapname");
            var smUnique = siteMap.GetAttributeValue<string>("sitemapnameunique");
            var isAppAware = siteMap.GetAttributeValue<bool?>("isappaware");
            var isManaged = siteMap.GetAttributeValue<bool?>("ismanaged");
            var siteMapXml = siteMap.GetAttributeValue<string>("sitemapxml");
            var areas = ParseSiteMapStructure(siteMapXml);

            return McpToolResults.Success(
                $"SiteMap '{smName ?? smUnique ?? siteMapId.ToString("D")}' ({siteMapId:D}). IsAppAware: {FormatNullableBool(isAppAware)}. IsManaged: {FormatNullableBool(isManaged)}. Areas: {areas.Count}.",
                new
                {
                    action = "detail",
                    status = "success",
                    siteMapId = siteMapId.ToString("D"),
                    name = smName,
                    uniqueName = smUnique,
                    isAppAware,
                    kind = isAppAware == true ? "app_aware" : (isAppAware == false ? "standalone" : "unknown"),
                    isManaged,
                    sitemapXml = includeXml ? siteMapXml : null,
                    areas
                });
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle conn,
            string? id,
            string? name,
            McpPayload payload,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var uniqueNameSelector = payload.GetNullableString("unique_name");
            var operationsRaw = payload.HasKey("operations") ? payload.GetJsonString("operations") : null;
            var sitemapXmlInput = payload.GetNullableString("sitemap_xml");
            var confirmDefaultSiteMap = payload.GetBool("confirm_default_sitemap", false);
            var dryRun = conn.Options.DryRun || conn.Context.MutationsBlocked || payload.GetBool("dry_run", false);

            var hasOperations = !string.IsNullOrWhiteSpace(operationsRaw);
            var hasRawXml = !string.IsNullOrWhiteSpace(sitemapXmlInput);
            if (!hasOperations && !hasRawXml)
                return McpToolResults.Error(
                    "sitemap update requires either payload.operations (JSON array) or payload.sitemap_xml.",
                    "Provide operations (e.g. rename_area, update_group, add_privilege, remove_privilege) or valid sitemap_xml.");
            if (hasOperations && hasRawXml)
                return McpToolResults.Error(
                    "Pass either payload.operations or payload.sitemap_xml, not both.",
                    "Use payload.operations for targeted edits or payload.sitemap_xml for full XML replacement.");

            var (siteMap, resolveError) = ResolveSiteMap(conn.OrgService, id, uniqueNameSelector ?? name, "update");
            if (resolveError != null)
                return resolveError;

            var siteMapId = siteMap!.Id;
            var smName = siteMap.GetAttributeValue<string>("sitemapname");
            var smUnique = siteMap.GetAttributeValue<string>("sitemapnameunique");
            var isAppAware = siteMap.GetAttributeValue<bool?>("isappaware");
            var isManaged = siteMap.GetAttributeValue<bool?>("ismanaged");
            var currentXml = siteMap.GetAttributeValue<string>("sitemapxml");
            var displayLabel = !string.IsNullOrWhiteSpace(smName)
                ? smName
                : (!string.IsNullOrWhiteSpace(smUnique) ? smUnique : siteMapId.ToString("D"));

            if (isManaged != false)
            {
                return McpToolResults.Error(
                    $"SiteMap '{displayLabel}' ({siteMapId:D}) is managed (or ismanaged could not be verified as unmanaged) and cannot be updated.",
                    "Only unmanaged SiteMaps can be modified.");
            }

            // Dataverse does not expose a definitive org-default flag on sitemap:
            // never infer org default from name or isappaware alone. Block writes to suspected
            // default / non-app-aware SiteMaps unless explicitly confirmed.
            var isSuspectedOrgDefault = isAppAware != true || IsSuspectedDefaultName(smUnique);
            if (isSuspectedOrgDefault && !confirmDefaultSiteMap)
            {
                return McpToolResults.Error(
                    $"SiteMap '{displayLabel}' ({siteMapId:D}) has isappaware={FormatNullableBool(isAppAware)} and uniqueName='{smUnique ?? ""}' — it may be the organization default SiteMap and is blocked from modification by default.",
                    "Dataverse does not provide a definitive org-default flag on sitemap. Edit an app-specific SiteMap (isappaware=true) or pass payload.confirm_default_sitemap=true after confirming this SiteMap is not the org default.");
            }

            string targetXml;
            AppNavigationOperationsResult? navResult = null;
            var navOptionUpdates = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

            if (hasOperations)
            {
                if (string.IsNullOrWhiteSpace(currentXml))
                    return McpToolResults.Error($"SiteMap '{displayLabel}' ({siteMapId:D}) has empty sitemapxml.");

                XDocument doc;
                try
                {
                    doc = ParseXmlSafe(currentXml!);
                }
                catch (Exception ex)
                {
                    return McpToolResults.Error($"Existing sitemapxml could not be parsed safely: {ex.Message}");
                }

                List<JsonElement>? ops;
                try
                {
                    ops = JsonSerializer.Deserialize<List<JsonElement>>(operationsRaw!);
                }
                catch (JsonException ex)
                {
                    return McpToolResults.Error($"payload.operations is not a valid JSON array: {ex.Message}");
                }

                if (ops == null || ops.Count == 0)
                    return McpToolResults.Error("payload.operations must be a non-empty JSON array.");

                try
                {
                    navResult = AppNavigationOperationsHelper.ApplyOperations(doc, ops, McpHelper.GetBaseLanguageCode(conn.OrgService));
                }
                catch (AppNavigationOperationException ex)
                {
                    return McpToolResults.Error(
                        string.IsNullOrWhiteSpace(ex.Action)
                            ? $"SiteMap operation failed: {ex.Message}"
                            : $"SiteMap operation '{ex.Action}' failed: {ex.Message}",
                        ex.Hint);
                }

                CheckNavFlag(siteMap, navOptionUpdates, "showhome", navResult.ShowHome);
                CheckNavFlag(siteMap, navOptionUpdates, "showrecents", navResult.ShowRecents);
                CheckNavFlag(siteMap, navOptionUpdates, "showpinned", navResult.ShowPinned);
                CheckNavFlag(siteMap, navOptionUpdates, "enablecollapsiblegroups", navResult.EnableCollapsibleGroups);
                targetXml = navResult.HasXmlChanges ? navResult.ModifiedSiteMapXml : currentXml!;
            }
            else
            {
                XDocument parsedInput;
                try
                {
                    parsedInput = ParseXmlSafe(sitemapXmlInput!);
                }
                catch (Exception ex)
                {
                    return McpToolResults.Error(
                        $"Invalid or unsafe sitemap_xml: {ex.Message}",
                        "Provide well-formed SiteMap XML without DTD/XXE declarations.");
                }

                if (parsedInput.Root == null || !string.Equals(parsedInput.Root.Name.LocalName, "SiteMap", StringComparison.Ordinal))
                    return McpToolResults.Error("sitemap_xml root element must be <SiteMap>.");

                targetXml = parsedInput.ToString(SaveOptions.None);
            }

            var (xsdErrors, xsdWarnings) = ValidateSiteMapXmlSafe(targetXml);
            if (xsdErrors.Count > 0)
            {
                return McpToolResults.Error(
                    $"Updated SiteMap XML failed validation — SiteMap was not updated. {string.Join("; ", xsdErrors)}",
                    "Fix the XML / operation errors and retry.",
                    new
                    {
                        action = "update",
                        status = "blocked_validation",
                        siteMapId = siteMapId.ToString("D"),
                        validationErrors = xsdErrors,
                        validationWarnings = xsdWarnings.Count > 0 ? xsdWarnings : null,
                        published = false
                    });
            }

            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would update SiteMap '{displayLabel}' ({siteMapId:D}).",
                    new
                    {
                        action = "update",
                        status = "not_executed",
                        siteMapId = siteMapId.ToString("D"),
                        name = smName,
                        uniqueName = smUnique,
                        isAppAware,
                        changedOperations = navResult?.ChangedOperations,
                        noOpOperations = navResult?.NoOpOperations,
                        operationSummaries = navResult?.OperationSummaries,
                        validationWarnings = xsdWarnings.Count > 0 ? xsdWarnings : null,
                        published = false
                    });
            }

            if (navResult != null && !navResult.HasXmlChanges && navOptionUpdates.Count == 0)
            {
                return McpToolResults.Success(
                    $"No changes for SiteMap '{displayLabel}' ({siteMapId:D}): all operations already satisfied.",
                    new
                    {
                        action = "update",
                        status = "no_changes",
                        siteMapId = siteMapId.ToString("D"),
                        name = smName,
                        uniqueName = smUnique,
                        isAppAware,
                        changedOperations = 0,
                        noOpOperations = navResult.NoOpOperations,
                        operationSummaries = navResult.OperationSummaries,
                        published = false
                    });
            }

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupData = JsonSerializer.SerializeToNode(new
            {
                kind = "manage_sitemap.snapshot",
                timestampUtc = DateTime.UtcNow.ToString("O"),
                siteMapId = siteMapId.ToString("D"),
                name = smName,
                uniqueName = smUnique,
                isAppAware,
                isManaged,
                showHome = siteMap.GetAttributeValue<bool?>("showhome"),
                showRecents = siteMap.GetAttributeValue<bool?>("showrecents"),
                showPinned = siteMap.GetAttributeValue<bool?>("showpinned"),
                enableCollapsibleGroups = siteMap.GetAttributeValue<bool?>("enablecollapsiblegroups"),
                sitemapxml = currentXml
            })!.AsObject();

            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                conn.EnvFolderName,
                McpUndoPipeline.ResolveHost(conn.OrgService, conn.EnvironmentHost),
                tool: "manage_ui",
                resource: "sitemap",
                action: "update",
                objectId: siteMapId,
                objectName: displayLabel,
                undoSupported: true,
                suffixWithExt: "update.sitemap.json",
                data: backupData);

            var updateEntity = new Entity("sitemap", siteMapId)
            {
                ["sitemapxml"] = targetXml
            };
            foreach (var kvp in navOptionUpdates)
                updateEntity[kvp.Key] = kvp.Value;

            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, updateEntity);

            var published = PublishHelper.PublishSiteMap(conn.Context, conn.OrgService);
            var publishSuppressed = PublishHelper.IsPublishSuppressed;
            var status = published || publishSuppressed ? "updated" : "updated_publish_failed";
            var suffix = published
                ? " and published."
                : publishSuppressed
                    ? " (publish skipped; publish=false)."
                    : ". Publishing failed.";

            var resultPayload = new
            {
                action = "update",
                status,
                siteMapId = siteMapId.ToString("D"),
                name = smName,
                uniqueName = smUnique,
                isAppAware,
                backupPath,
                changedOperations = navResult?.ChangedOperations,
                noOpOperations = navResult?.NoOpOperations,
                operationSummaries = navResult?.OperationSummaries,
                validationWarnings = xsdWarnings.Count > 0 ? xsdWarnings : null,
                published,
                nextStep = published ? null : "Run manage_admin(resource='publish', payload={\"include_sitemap\":true}) when ready."
            };

            return published || publishSuppressed
                ? McpToolResults.Success($"Updated SiteMap '{displayLabel}' ({siteMapId:D}){suffix}", resultPayload)
                : McpToolResults.Partial($"Updated SiteMap '{displayLabel}' ({siteMapId:D}){suffix}", resultPayload);
        }

        private static (Entity? SiteMap, CallToolResult? Error) ResolveSiteMap(
            IOrganizationService orgService,
            string? id,
            string? nameOrUnique,
            string action)
        {
            var columns = new ColumnSet(
                "sitemapid", "sitemapname", "sitemapnameunique", "isappaware", "ismanaged",
                "sitemapxml", "showhome", "showrecents", "showpinned", "enablecollapsiblegroups");

            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var siteMapId) || siteMapId == Guid.Empty)
                    return (null, McpToolResults.Error($"id '{id}' is not a valid SiteMap GUID for sitemap {action}."));

                var query = new QueryExpression("sitemap")
                {
                    ColumnSet = columns,
                    TopCount = 1,
                    Criteria = new FilterExpression
                    {
                        Conditions = { new ConditionExpression("sitemapid", ConditionOperator.Equal, siteMapId) }
                    }
                };
                var found = RetrieveSiteMaps(orgService, query).FirstOrDefault();
                return found != null
                    ? (found, null)
                    : (null, McpToolResults.Error($"SiteMap '{siteMapId:D}' not found."));
            }

            if (string.IsNullOrWhiteSpace(nameOrUnique))
                return (null, McpToolResults.Error(
                    $"id or name/unique_name is required for sitemap {action}.",
                    "Use manage_ui(resource='sitemap', action='list') to discover available SiteMaps."));

            var selector = nameOrUnique.Trim();
            var nameQuery = new QueryExpression("sitemap")
            {
                ColumnSet = columns,
                TopCount = 10,
                Criteria = new FilterExpression(LogicalOperator.Or)
                {
                    Conditions =
                    {
                        new ConditionExpression("sitemapnameunique", ConditionOperator.Equal, selector),
                        new ConditionExpression("sitemapname", ConditionOperator.Equal, selector)
                    }
                }
            };
            var matches = RetrieveSiteMaps(orgService, nameQuery)
                .Where(row =>
                    string.Equals(row.GetAttributeValue<string>("sitemapnameunique"), selector, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(row.GetAttributeValue<string>("sitemapname"), selector, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matches.Count == 0)
                return (null, McpToolResults.Error(
                    $"SiteMap '{selector}' not found.",
                    "Use manage_ui(resource='sitemap', action='list') to discover available SiteMaps."));
            if (matches.Count > 1)
                return (null, McpToolResults.Error(
                    $"Multiple SiteMaps match '{selector}'. Pass the exact SiteMap GUID in id."));

            return (matches[0], null);
        }

        private static List<Entity> RetrieveSiteMaps(IOrganizationService orgService, QueryExpression query)
        {
            var byId = new Dictionary<Guid, Entity>();
            foreach (var entity in orgService.RetrieveMultiple(query).Entities)
                byId[entity.Id] = entity;

            try
            {
                var unpublished = (RetrieveUnpublishedMultipleResponse)orgService.Execute(new RetrieveUnpublishedMultipleRequest
                {
                    Query = query
                });
                foreach (var entity in unpublished.EntityCollection.Entities)
                    byId[entity.Id] = entity;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"SiteMapOperations: unpublished sitemap read skipped: {ex.Message}");
            }

            return byId.Values.ToList();
        }

        private static bool IsSuspectedDefaultName(string? uniqueName) =>
            string.IsNullOrWhiteSpace(uniqueName) ||
            uniqueName.Equals("SiteMap", StringComparison.OrdinalIgnoreCase) ||
            uniqueName.Equals("Default", StringComparison.OrdinalIgnoreCase);

        private static void CheckNavFlag(Entity currentSiteMap, Dictionary<string, bool> updates, string col, bool? requested)
        {
            if (!requested.HasValue) return;
            if (currentSiteMap.GetAttributeValue<bool?>(col) != requested.Value)
                updates[col] = requested.Value;
        }

        private static string FormatNullableBool(bool? value) =>
            value.HasValue ? (value.Value ? "true" : "false") : "unknown";

        internal static XDocument ParseXmlSafe(string xml)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var stringReader = new StringReader(xml);
            using var xmlReader = XmlReader.Create(stringReader, settings);
            return XDocument.Load(xmlReader, LoadOptions.None);
        }

        private static (List<string> Errors, List<string> Warnings) ValidateSiteMapXmlSafe(string siteMapXml)
        {
            var errors = new List<string>();
            var warnings = new List<string>();

            try
            {
                var schemaSet = GetSiteMapSchemaSet();
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null
                };
                if (schemaSet != null && schemaSet.Count > 0)
                {
                    settings.ValidationType = ValidationType.Schema;
                    settings.Schemas = schemaSet;
                    settings.ValidationEventHandler += (_, e) =>
                    {
                        var location = e.Exception?.LineNumber > 0
                            ? $"Line {e.Exception.LineNumber}, Col {e.Exception.LinePosition}: "
                            : "";
                        var message = $"{location}{e.Message}";
                        if (message.Contains("attribute is not declared") ||
                            message.Contains("is not declared") ||
                            message.Contains("has invalid child element") ||
                            e.Severity == XmlSeverityType.Warning)
                            warnings.Add(message);
                        else
                            errors.Add(message);
                    };
                }

                using var stringReader = new StringReader(siteMapXml);
                using var xmlReader = XmlReader.Create(stringReader, settings);
                while (xmlReader.Read()) { }
            }
            catch (XmlException ex)
            {
                errors.Add($"XML parsing error at Line {ex.LineNumber}, Col {ex.LinePosition}: {ex.Message}");
            }
            catch (Exception ex)
            {
                errors.Add($"Validation failed: {ex.Message}");
            }

            return (errors, warnings);
        }

        private static XmlSchemaSet? GetSiteMapSchemaSet()
        {
            if (_cachedSchemaSet != null)
                return _cachedSchemaSet;

            lock (SchemaLock)
            {
                if (_cachedSchemaSet != null)
                    return _cachedSchemaSet;

                var schemas = new XmlSchemaSet();
                var assembly = Assembly.GetExecutingAssembly();
                var resourceNames = assembly.GetManifestResourceNames();
                foreach (var schemaFile in new[] { "SiteMap.xsd", "SiteMapType.xsd" })
                {
                    var resourceName = resourceNames.FirstOrDefault(n => n.EndsWith(schemaFile, StringComparison.OrdinalIgnoreCase));
                    if (resourceName == null) continue;

                    using var stream = assembly.GetManifestResourceStream(resourceName);
                    if (stream == null) continue;

                    var schema = XmlSchema.Read(stream, null);
                    if (schema != null)
                        schemas.Add(schema);
                }

                if (schemas.Count > 0)
                {
                    schemas.Compile();
                    _cachedSchemaSet = schemas;
                }

                return _cachedSchemaSet;
            }
        }

        private static List<object> ParseSiteMapStructure(string? siteMapXml)
        {
            if (string.IsNullOrWhiteSpace(siteMapXml))
                return [];

            try
            {
                var doc = ParseXmlSafe(siteMapXml);
                if (doc.Root == null) return [];
                var ns = doc.Root.Name.Namespace;
                return doc.Root.Elements(ns + "Area")
                    .Select(area => (object)new
                    {
                        id = area.Attribute("Id")?.Value,
                        title = GetFirstTitle(area, ns),
                        titles = GetLocalizedTitles(area, ns),
                        groups = area.Elements(ns + "Group")
                            .Select(group => new
                            {
                                id = group.Attribute("Id")?.Value,
                                title = GetFirstTitle(group, ns),
                                titles = GetLocalizedTitles(group, ns),
                                subAreas = group.Elements(ns + "SubArea")
                                    .Select(sa => new
                                    {
                                        id = sa.Attribute("Id")?.Value,
                                        title = GetFirstTitle(sa, ns),
                                        entity = sa.Attribute("Entity")?.Value,
                                        url = sa.Attribute("Url")?.Value,
                                        defaultDashboard = sa.Attribute("DefaultDashboard")?.Value,
                                        page = sa.Attribute("Page")?.Value,
                                        privileges = sa.Elements(ns + "Privilege")
                                            .Select(p => new
                                            {
                                                entity = p.Attribute("Entity")?.Value,
                                                privilege = p.Attribute("Privilege")?.Value
                                            })
                                            .ToList()
                                    })
                                    .ToList()
                            })
                            .ToList()
                    })
                    .ToList();
            }
            catch
            {
                return [];
            }
        }

        private static string? GetFirstTitle(XElement element, XNamespace ns) =>
            element.Element(ns + "Titles")?.Elements(ns + "Title").FirstOrDefault()?.Attribute("Title")?.Value;

        private static List<object> GetLocalizedTitles(XElement element, XNamespace ns) =>
            element.Element(ns + "Titles")?.Elements(ns + "Title")
                .Select(t => (object)new
                {
                    lcid = (int?)t.Attribute("LCID"),
                    title = t.Attribute("Title")?.Value
                })
                .ToList() ?? [];
    }
}
