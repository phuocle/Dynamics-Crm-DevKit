#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Theme
{
    internal static class ManageThemeTool
    {
        private const int XmlWebResourceType = 4;
        private const int WebResourceComponentType = 61;
        private static readonly Regex HexColorRegex = new(@"^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

        internal static readonly (string PayloadKey, string AttributeName)[] ClassicColorFields =
        [
            ("navbar_background_color", "navbarbackgroundcolor"),
            ("navbar_shelf_color", "navbarshelfcolor"),
            ("main_color", "maincolor"),
            ("accent_color", "accentcolor"),
            ("global_link_color", "globallinkcolor"),
            ("header_color", "headercolor"),
            ("page_header_background_color", "pageheaderbackgroundcolor"),
            ("panel_header_background_color", "panelheaderbackgroundcolor"),
            ("hover_link_effect", "hoverlinkeffect"),
            ("selected_link_effect", "selectedlinkeffect"),
            ("process_control_color", "processcontrolcolor"),
            ("default_entity_color", "defaultentitycolor"),
            ("default_custom_entity_color", "defaultcustomentitycolor"),
            ("control_border", "controlborder"),
            ("control_shade", "controlshade"),
            ("background_color", "backgroundcolor")
        ];

        private static readonly (string PayloadKey, string XmlAttr)[] ModernHeaderColorFields =
        [
            ("background", "background"),
            ("foreground", "foreground"),
            ("background_hover", "backgroundHover"),
            ("foreground_hover", "foregroundHover"),
            ("background_pressed", "backgroundPressed"),
            ("foreground_pressed", "foregroundPressed"),
            ("background_selected", "backgroundSelected"),
            ("foreground_selected", "foregroundSelected")
        ];

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            string? id,
            string? name,
            string? solutionName,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken,
            Func<Task<string>>? resolveWorkspace = null)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var normalizedAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                return normalizedAction switch
                {
                    "list" => HandleList(orgService, name),
                    "detail" => HandleDetail(orgService, id, name),
                    "create_classic" => ThemeExtendedOperations.HandleCreateClassic(connection, id, name, payload),
                    "get_modern" => ThemeExtendedOperations.HandleGetModern(connection, id, name, payload),
                    "reset_modern" => await ThemeExtendedOperations.HandleResetModernAsync(connection, id, name, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "apply_modern" => HandleApplyModern(connection, solutionName, payload),
                    "clone" => HandleClone(connection, id, name, payload),
                    "update" => HandleUpdate(connection, id, name, payload),
                    "publish" => HandlePublish(connection, id, name, payload),
                    "delete" => await HandleDeleteAsync(connection, id, name, payload, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "undo" => await HandleUndoAsync(connection, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error($"Invalid theme action '{action}'.",
                        "Valid actions: list, detail, create_classic, get_modern, reset_modern, apply_modern, clone, update, publish, delete, undo.")
                };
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

        private static CallToolResult HandleList(IOrganizationService orgService, string? nameFilter)
        {
            var q = new QueryExpression("theme")
            {
                ColumnSet = new ColumnSet("themeid", "name", "isdefaulttheme", "type", "navbarbackgroundcolor",
                    "maincolor", "accentcolor", "globallinkcolor", "logoid", "logotooltip")
            };
            if (!string.IsNullOrWhiteSpace(nameFilter))
                q.Criteria.AddCondition("name", ConditionOperator.Like, $"%{nameFilter.Trim()}%");
            q.AddOrder("isdefaulttheme", OrderType.Descending);
            q.AddOrder("name", OrderType.Ascending);

            var items = (orgService.RetrieveMultiple(q)?.Entities?.ToList() ?? [])
                .Select(e => new
                {
                    themeId = e.Id,
                    name = e.GetAttributeValue<string>("name"),
                    isDefaultTheme = e.GetAttributeValue<bool?>("isdefaulttheme") ?? false,
                    isCustom = e.GetAttributeValue<bool?>("type") ?? false,
                    navbarBackgroundColor = e.GetAttributeValue<string>("navbarbackgroundcolor"),
                    mainColor = e.GetAttributeValue<string>("maincolor"),
                    accentColor = e.GetAttributeValue<string>("accentcolor"),
                    globalLinkColor = e.GetAttributeValue<string>("globallinkcolor"),
                    logoId = e.GetAttributeValue<EntityReference>("logoid")?.Id,
                    logoToolTip = e.GetAttributeValue<string>("logotooltip")
                }).ToList();

            return McpToolResults.Success($"Found {items.Count} classic theme(s).",
                new { action = "list", totalCount = items.Count, themes = items });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? id, string? name)
        {
            var theme = ResolveTheme(orgService, id, name, fullColumns: true);
            if (theme == null)
                return McpToolResults.Error($"Theme '{id ?? name}' not found.");

            var colors = new Dictionary<string, string?>();
            foreach (var (key, attr) in ClassicColorFields)
                colors[key] = theme.GetAttributeValue<string>(attr);

            return McpToolResults.Success($"Theme '{theme.GetAttributeValue<string>("name")}' ({theme.Id:D}).",
                new
                {
                    action = "detail",
                    themeId = theme.Id,
                    name = theme.GetAttributeValue<string>("name"),
                    isDefaultTheme = theme.GetAttributeValue<bool?>("isdefaulttheme") ?? false,
                    isCustom = theme.GetAttributeValue<bool?>("type") ?? false,
                    logoId = theme.GetAttributeValue<EntityReference>("logoid")?.Id,
                    logoToolTip = theme.GetAttributeValue<string>("logotooltip"),
                    colors
                });
        }

        private static CallToolResult HandleApplyModern(ConnectionBundle connection, string? solutionName, McpPayload payload)
        {
            var orgService = connection.OrgService;
            var wrName = payload.GetNullableString("webresource_name")?.Trim();
            if (string.IsNullOrWhiteSpace(wrName))
                return McpToolResults.Error("payload.webresource_name is required for theme apply_modern (e.g. 'cnt_appheadercolors').");

            var font = payload.GetNullableString("font")?.Trim();
            var colorMap = ReadColorMap(payload, out var colorMapError);
            if (colorMapError != null)
                return McpToolResults.Error(colorMapError);

            string? basePalette = null;
            var headerColors = new List<(string XmlAttr, string Hex)>();
            var modernMap = ModernHeaderColorFields.ToDictionary(f => f.PayloadKey, f => f.XmlAttr, StringComparer.OrdinalIgnoreCase);

            foreach (var (key, val) in colorMap)
            {
                if (string.Equals(key, "base_palette_color", StringComparison.OrdinalIgnoreCase))
                {
                    ValidateHex(val, $"colors.{key}");
                    basePalette = val;
                    continue;
                }
                if (modernMap.TryGetValue(key, out var xmlAttr))
                {
                    ValidateHex(val, $"colors.{key}");
                    headerColors.Add((xmlAttr, val));
                    continue;
                }
                return McpToolResults.Error(
                    $"Unknown modern theme color key '{key}' in payload.colors.",
                    $"Valid keys: base_palette_color, {string.Join(", ", ModernHeaderColorFields.Select(f => f.PayloadKey))}.");
            }

            if (basePalette == null && font == null && headerColors.Count == 0)
                return McpToolResults.Error(
                    "apply_modern requires at least one color in payload.colors (e.g. background, foreground, base_palette_color) or payload.font.");

            var isFullCustomTheme = basePalette != null || font != null;
            var settingName = isFullCustomTheme ? "CustomThemeDefinition" : "OverrideAppHeaderColor";

            XElement root;
            if (isFullCustomTheme)
            {
                root = new XElement("CustomTheme");
                if (basePalette != null) root.SetAttributeValue("basePaletteColor", basePalette);
                if (font != null) root.SetAttributeValue("font", font);
                if (headerColors.Count > 0)
                {
                    var hdr = new XElement("AppHeaderColors");
                    foreach (var (attr, hex) in headerColors)
                        hdr.SetAttributeValue(attr, hex);
                    root.Add(hdr);
                }
            }
            else
            {
                root = new XElement("AppHeaderColors");
                foreach (var (attr, hex) in headerColors)
                    root.SetAttributeValue(attr, hex);
            }

            var xml = new XDocument(root).ToString(SaveOptions.DisableFormatting);
            var appUniqueName = payload.GetNullableString("app_unique_name")?.Trim();

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
                return McpToolResults.DryRun(
                    $"Would upsert XML web resource '{wrName}' and bind it to setting '{settingName}'{(string.IsNullOrWhiteSpace(appUniqueName) ? " (environment-wide)" : $" (app '{appUniqueName}')")}.",
                    new { action = "apply_modern", status = "not_executed", webResourceName = wrName, settingName, appUniqueName, xml });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            string? solutionUniqueName = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solution = SolutionResolverHelper.Resolve(orgService, solutionName, requireUnmanaged: true);
                if (!solution.IsSuccess)
                    return McpToolResults.Error(solution.Error);
                solutionUniqueName = solution.UniqueName;
            }

            var (settingDef, settingDefError) = ResolveSettingDefinition(orgService, settingName, !string.IsNullOrWhiteSpace(appUniqueName));
            if (settingDefError != null || settingDef == null)
                return settingDefError!;
            var canonicalSettingName = settingDef.GetAttributeValue<string>("uniquename") ?? settingName;

            Entity? appModule = null;
            string? canonicalAppUniqueName = null;
            if (!string.IsNullOrWhiteSpace(appUniqueName))
            {
                var (resolvedApp, appError) = ResolveAppModule(orgService, appUniqueName);
                if (appError != null || resolvedApp == null)
                    return appError!;
                appModule = resolvedApp;
                canonicalAppUniqueName = appModule.GetAttributeValue<string>("uniquename") ?? appUniqueName;
            }

            var existingQuery = new QueryExpression("webresource")
            {
                ColumnSet = new ColumnSet("webresourceid", "name"),
                TopCount = 1
            };
            existingQuery.Criteria.AddCondition("name", ConditionOperator.Equal, wrName);
            var existingWr = orgService.RetrieveMultiple(existingQuery)?.Entities?.FirstOrDefault();

            var base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));
            Guid wrId;
            string wrAction;
            if (existingWr != null)
            {
                wrId = existingWr.Id;
                wrAction = "updated";
                DataverseMutationExecutor.Update(connection.Context, orgService, new Entity("webresource", wrId) { ["content"] = base64 });
            }
            else
            {
                wrAction = "created";
                wrId = DataverseMutationExecutor.Create(connection.Context, orgService, new Entity("webresource")
                {
                    ["name"] = wrName,
                    ["displayname"] = wrName,
                    ["webresourcetype"] = new OptionSetValue(XmlWebResourceType),
                    ["content"] = base64
                });
            }

            var addedToSolution = false;
            if (solutionUniqueName != null)
                addedToSolution = SolutionComponentCreateHelper.AddExistingComponent(
                    connection.Context, orgService, wrId, WebResourceComponentType, solutionUniqueName).IsAddToSolution;

            var saveSettingReq = new OrganizationRequest("SaveSettingValue")
            {
                ["SettingName"] = canonicalSettingName,
                ["Value"] = wrName
            };
            if (canonicalAppUniqueName != null)
                saveSettingReq["AppUniqueName"] = canonicalAppUniqueName;
            if (solutionUniqueName != null)
                saveSettingReq["SolutionUniqueName"] = solutionUniqueName;
            DataverseMutationExecutor.Execute(connection.Context, orgService, saveSettingReq);

            // Publish WebResource and target AppModule BEFORE published readback:
            // SaveSettingValue creates/updates appsetting in unpublished state (componentstate=1),
            // which only becomes visible to standard RetrieveMultiple after PublishAppModule.
            var wrPublished = PublishWebResource(connection, wrId);
            var appPublished = appModule == null || PublishHelper.PublishAppModule(connection.Context, orgService, appModule.Id);

            var overrideTable = appModule != null ? "appsetting" : "organizationsetting";
            var verifiedRow = ReadSettingOverride(orgService, settingDef.Id, appModule?.Id);
            var persistenceMethod = "SaveSettingValue";
            if (verifiedRow == null || !string.Equals(verifiedRow.GetAttributeValue<string>("value"), wrName, StringComparison.Ordinal))
            {
                var existingOverride = verifiedRow ?? ReadSettingOverrideUnpublished(orgService, settingDef.Id, appModule?.Id);
                if (existingOverride != null)
                {
                    DataverseMutationExecutor.Update(connection.Context, orgService, new Entity(overrideTable, existingOverride.Id)
                    {
                        ["value"] = wrName
                    });
                    persistenceMethod = $"{overrideTable}_update_fallback";
                }
                else
                {
                    var createOverride = new Entity(overrideTable)
                    {
                        ["settingdefinitionid"] = new EntityReference("settingdefinition", settingDef.Id),
                        ["value"] = wrName
                    };
                    if (appModule != null)
                        createOverride["parentappmoduleid"] = new EntityReference("appmodule", appModule.Id);
                    DataverseMutationExecutor.Create(connection.Context, orgService, createOverride);
                    persistenceMethod = $"{overrideTable}_create_fallback";
                }

                if (appModule != null)
                    appPublished = PublishHelper.PublishAppModule(connection.Context, orgService, appModule.Id);

                verifiedRow = ReadSettingOverride(orgService, settingDef.Id, appModule?.Id);
            }

            var published = wrPublished && appPublished;
            var persistedValue = verifiedRow?.GetAttributeValue<string>("value");
            if (verifiedRow == null || !string.Equals(persistedValue, wrName, StringComparison.Ordinal))
            {
                return McpToolResults.Error(
                    $"XML web resource '{wrName}' ({wrAction}, {wrId:D}) was saved, but binding '{canonicalSettingName}'{(canonicalAppUniqueName != null ? $" on app '{canonicalAppUniqueName}'" : " (environment-wide)")} failed readback verification (expected '{wrName}', actual '{persistedValue ?? "<null>"}').",
                    "Inspect the setting via manage_ui(resource='app', action='get_settings') or manage_admin(resource='setting') before retrying.");
            }

            var settingAddedToSolution = false;
            if (solutionUniqueName != null)
            {
                var (settingComponentType, _) = SolutionComponentDefinitions.ResolveType(orgService, overrideTable);
                if (settingComponentType > 0)
                {
                    settingAddedToSolution = SolutionComponentCreateHelper.AddExistingComponent(
                        connection.Context, orgService, verifiedRow.Id, settingComponentType, solutionUniqueName).IsAddToSolution;
                }
            }

            return McpToolResults.Success(
                $"Applied modern theme via XML web resource '{wrName}' ({wrAction}, {wrId:D}) and bound to '{canonicalSettingName}'{(canonicalAppUniqueName != null ? $" on app '{canonicalAppUniqueName}'" : "")}{(published ? " and published" : "")}.",
                new
                {
                    action = "apply_modern",
                    status = published ? "applied" : "applied_publish_failed",
                    webResourceId = wrId,
                    webResourceName = wrName,
                    webResourceAction = wrAction,
                    settingName = canonicalSettingName,
                    settingDefinitionId = settingDef.Id,
                    settingOverrideId = verifiedRow.Id,
                    settingScope = appModule != null ? "app" : "environment",
                    persistedValue,
                    persistenceMethod,
                    appModuleId = appModule?.Id,
                    appUniqueName = canonicalAppUniqueName,
                    published,
                    webResourcePublished = wrPublished,
                    appPublished,
                    isAddToSolution = addedToSolution,
                    settingAddedToSolution,
                    xml
                });
        }

        private static CallToolResult HandleClone(ConnectionBundle connection, string? id, string? name, McpPayload payload)
        {
            var orgService = connection.OrgService;
            var newName = payload.GetNullableString("new_name")?.Trim();
            if (string.IsNullOrWhiteSpace(newName))
                return McpToolResults.Error("payload.new_name is required for theme clone.");

            var source = (!string.IsNullOrWhiteSpace(id) || !string.IsNullOrWhiteSpace(name))
                ? ResolveTheme(orgService, id, name, fullColumns: true)
                : ResolveDefaultTheme(orgService);
            if (source == null)
                return McpToolResults.Error("Source theme not found.");

            var sourceName = source.GetAttributeValue<string>("name") ?? source.Id.ToString("D");
            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun($"Would clone theme '{sourceName}' ({source.Id:D}) to new custom theme '{newName}'.",
                    new { action = "clone", status = "not_executed", sourceThemeId = source.Id, sourceName, newName });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            var clone = new Entity("theme")
            {
                ["name"] = newName,
                ["type"] = true,
                ["isdefaulttheme"] = false
            };
            foreach (var (_, attr) in ClassicColorFields)
            {
                if (source.Contains(attr) && source[attr] is string val && !string.IsNullOrWhiteSpace(val))
                    clone[attr] = val;
            }
            if (source.Contains("logoid") && source["logoid"] is EntityReference logoRef)
                clone["logoid"] = logoRef;
            if (source.Contains("logotooltip") && source["logotooltip"] is string tip)
                clone["logotooltip"] = tip;

            var createdId = DataverseMutationExecutor.Create(connection.Context, orgService, clone);
            return McpToolResults.Success($"Cloned theme '{sourceName}' to '{newName}' ({createdId:D}).",
                new { action = "clone", status = "created", sourceThemeId = source.Id, themeId = createdId, name = newName });
        }

        private static CallToolResult HandleUpdate(ConnectionBundle connection, string? id, string? name, McpPayload payload)
        {
            var orgService = connection.OrgService;
            var theme = ResolveTheme(orgService, id, name, fullColumns: false);
            if (theme == null)
                return McpToolResults.Error($"Theme '{id ?? name}' not found.");
            if (theme.GetAttributeValue<bool?>("isdefaulttheme") == true)
                return McpToolResults.Error("Cannot modify the system default theme directly. Use action='clone' first.");

            var update = new Entity("theme", theme.Id);
            var changed = new List<string>();

            var newName = payload.GetNullableString("new_name")?.Trim();
            if (!string.IsNullOrWhiteSpace(newName))
            {
                update["name"] = newName;
                changed.Add("name");
            }

            var colorMap = ReadColorMap(payload, out var colorMapError);
            if (colorMapError != null)
                return McpToolResults.Error(colorMapError);

            var classicMap = ClassicColorFields.ToDictionary(f => f.PayloadKey, f => f.AttributeName, StringComparer.OrdinalIgnoreCase);
            foreach (var (key, val) in colorMap)
            {
                if (!classicMap.TryGetValue(key, out var attr))
                    return McpToolResults.Error(
                        $"Unknown classic theme color key '{key}' in payload.colors.",
                        $"Valid keys: {string.Join(", ", ClassicColorFields.Select(f => f.PayloadKey))}.");
                ValidateHex(val, $"colors.{key}");
                update[attr] = val;
                changed.Add(attr);
            }

            var logoWr = payload.GetNullableString("logo_webresource")?.Trim();
            if (!string.IsNullOrWhiteSpace(logoWr))
            {
                var logoQuery = new QueryExpression("webresource") { ColumnSet = new ColumnSet("webresourceid"), TopCount = 1 };
                if (Guid.TryParse(logoWr, out var logoGuid))
                    logoQuery.Criteria.AddCondition("webresourceid", ConditionOperator.Equal, logoGuid);
                else
                    logoQuery.Criteria.AddCondition("name", ConditionOperator.Equal, logoWr);
                var logo = orgService.RetrieveMultiple(logoQuery)?.Entities?.FirstOrDefault();
                if (logo == null)
                    return McpToolResults.Error($"Logo web resource '{logoWr}' not found.");
                update["logoid"] = new EntityReference("webresource", logo.Id);
                changed.Add("logoid");
            }

            var tooltip = payload.GetNullableString("logo_tooltip");
            if (tooltip != null)
            {
                update["logotooltip"] = tooltip;
                changed.Add("logotooltip");
            }

            if (changed.Count == 0)
                return McpToolResults.Error("No updatable theme properties were provided.");

            var themeName = theme.GetAttributeValue<string>("name") ?? theme.Id.ToString("D");
            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun($"Would update theme '{themeName}' ({theme.Id:D}): {string.Join(", ", changed)}.",
                    new { action = "update", status = "not_executed", themeId = theme.Id, name = themeName, changed });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            DataverseMutationExecutor.Update(connection.Context, orgService, update);
            return McpToolResults.Success($"Updated theme '{themeName}' ({theme.Id:D}): {string.Join(", ", changed)}.",
                new { action = "update", status = "updated", themeId = theme.Id, name = newName ?? themeName, changed });
        }

        private static CallToolResult HandlePublish(ConnectionBundle connection, string? id, string? name, McpPayload payload)
        {
            var orgService = connection.OrgService;
            var theme = ResolveTheme(orgService, id, name, fullColumns: false);
            if (theme == null)
                return McpToolResults.Error($"Theme '{id ?? name}' not found.");

            var themeName = theme.GetAttributeValue<string>("name") ?? theme.Id.ToString("D");
            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
                return McpToolResults.DryRun($"Would publish classic theme '{themeName}' ({theme.Id:D}) as the active organization theme.",
                    new { action = "publish", status = "not_executed", themeId = theme.Id, name = themeName });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            DataverseMutationExecutor.Execute(connection.Context, orgService, new PublishThemeRequest
            {
                Target = new EntityReference("theme", theme.Id)
            });
            return McpToolResults.Success($"Published classic theme '{themeName}' ({theme.Id:D}) as the active organization theme.",
                new { action = "publish", status = "published", themeId = theme.Id, name = themeName });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle connection,
            string? id,
            string? name,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var theme = ResolveTheme(orgService, id, name, fullColumns: true);
            if (theme == null)
                return McpToolResults.Error($"Theme '{id ?? name}' not found.");
            if (theme.GetAttributeValue<bool?>("isdefaulttheme") == true)
                return McpToolResults.Error("The active default theme cannot be deleted.");
            if (theme.GetAttributeValue<bool?>("type") == false)
                return McpToolResults.Error($"System theme '{theme.GetAttributeValue<string>("name") ?? theme.Id.ToString("D")}' (type=System) cannot be deleted.");

            var themeName = theme.GetAttributeValue<string>("name") ?? theme.Id.ToString("D");
            var envHost = connection.ConnectionInfo.ConnectedOrgUri?.Host;
            object Details(string status, string? backupPath = null) => new { action = "delete", status, themeId = theme.Id, name = themeName, environment = connection.EnvFolderName, environmentHost = envHost, backupPath };

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
                return McpToolResults.DryRun($"Would back up and permanently delete custom theme '{themeName}' ({theme.Id:D}).", Details("not_executed"));

            if ((askUser == null && !connection.Context.ElicitationPolicy.AllowsWhenUnsupported) ||
                (!connection.Context.ElicitationPolicy.BypassAll && string.IsNullOrWhiteSpace(envHost)))
                return InteractiveConfirmation.BuildUnavailableResult($"Deleting theme '{themeName}'", Details("confirmation_unavailable"));

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            var confirmation = await InteractiveConfirmation.RequestAsync(askUser,
                $"Delete custom theme \"{themeName}\" in {connection.EnvFolderName}?\n" +
                "Backup saved automatically.",
                "confirmDeleteTheme", "Yes, delete theme", cancellationToken,
                connection.Context.ElicitationPolicy).ConfigureAwait(false);

            if (confirmation.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(confirmation, $"Deleting theme '{themeName}'", Details("confirmation_unavailable"));

            cancellationToken.ThrowIfCancellationRequested();
            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 20, $"Backing up custom theme '{themeName}'...", cancellationToken).ConfigureAwait(false);
            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var colors = new Dictionary<string, string?>();
            foreach (var (key, attr) in ClassicColorFields)
            {
                if (theme.Contains(attr))
                    colors[key] = theme.GetAttributeValue<string>(attr);
            }
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                connection.EnvFolderName,
                McpUndoPipeline.ResolveHost(orgService, envHost),
                tool: "manage_ui",
                resource: "theme",
                action: "delete",
                objectId: theme.Id,
                objectName: themeName,
                undoSupported: true,
                suffixWithExt: "delete.theme.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    themeId = theme.Id,
                    name = themeName,
                    isCustom = theme.GetAttributeValue<bool?>("type") ?? true,
                    logoId = theme.GetAttributeValue<EntityReference>("logoid")?.Id,
                    logoToolTip = theme.GetAttributeValue<string>("logotooltip"),
                    colors
                });

            await McpDeletePipeline.ReportStageAsync(reporter, 55, $"Deleting custom theme '{themeName}'...", cancellationToken).ConfigureAwait(false);
            DataverseMutationExecutor.Delete(connection.Context, orgService, "theme", theme.Id);
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted custom theme '{themeName}'.", cancellationToken).ConfigureAwait(false);
            return McpToolResults.Success($"Deleted custom theme '{themeName}' ({theme.Id:D}). Backup saved to '{backupPath}'.", Details("deleted", backupPath));
        }

        private static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle connection,
            McpPayload payload,
            Func<Task<string>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            var backupPathInput = payload.GetNullableString("backup_path");
            if (string.IsNullOrWhiteSpace(backupPathInput))
                return McpToolResults.Error("payload.backup_path is required for theme undo.",
                    "Pass the .theme.json backup path returned by a previous delete.");

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var currentHost = McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspace,
                expectedResource: "theme",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".theme.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var backupThemeId = McpUndoPipeline.GetGuid(data, "themeId") ?? Guid.Empty;
            var themeName = McpUndoPipeline.GetString(data, "name") ?? "Restored Theme";
            var logoId = McpUndoPipeline.GetGuid(data, "logoId");
            var logoToolTip = McpUndoPipeline.GetString(data, "logoToolTip");

            var colorPairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "colors", out var colorsEl) &&
                colorsEl.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                foreach (var prop in colorsEl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        var val = prop.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                            colorPairs[prop.Name] = val;
                    }
                }
            }

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO delete (re-create) custom theme '{themeName}' ({backupThemeId:D}) with {colorPairs.Count} color setting(s) from '{loaded.ResolvedPath}'.",
                    new { action = "undo", status = "not_executed", themeId = backupThemeId, name = themeName, colorCount = colorPairs.Count, restoredFromBackup = loaded.ResolvedPath });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            cancellationToken.ThrowIfCancellationRequested();
            var createEntity = new Entity("theme")
            {
                ["name"] = themeName,
                ["type"] = true
            };
            if (logoId.HasValue && logoId.Value != Guid.Empty)
                createEntity["logoid"] = new EntityReference("webresource", logoId.Value);
            if (!string.IsNullOrEmpty(logoToolTip))
                createEntity["logotooltip"] = logoToolTip;

            foreach (var (key, attr) in ClassicColorFields)
            {
                if (colorPairs.TryGetValue(key, out var hex) && !string.IsNullOrWhiteSpace(hex))
                    createEntity[attr] = hex;
            }

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                connection.Context, orgService, createEntity, backupThemeId,
                out var reusedOriginalGuid, out var fallbackWarning);

            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {backupThemeId:D} fallback)";
            return McpToolResults.Success(
                $"Undid delete — re-created custom theme '{themeName}' ({guidSummary}) from '{loaded.ResolvedPath}'. Run action='publish' if you want to make it the active theme.",
                new
                {
                    action = "undo",
                    status = "undone",
                    themeId = createdId,
                    originalThemeId = backupThemeId,
                    reusedOriginalGuid,
                    fallbackWarning,
                    name = themeName,
                    colorCount = colorPairs.Count,
                    restoredFromBackup = loaded.ResolvedPath
                });
        }

        internal static Entity? ResolveTheme(IOrganizationService orgService, string? id, string? name, bool fullColumns)
        {
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(name))
                return null;
            var q = new QueryExpression("theme")
            {
                ColumnSet = fullColumns
                    ? new ColumnSet(true)
                    : new ColumnSet("themeid", "name", "isdefaulttheme", "type"),
                TopCount = 1
            };
            if (!string.IsNullOrWhiteSpace(id))
            {
                if (!Guid.TryParse(id.Trim(), out var guid) || guid == Guid.Empty)
                    throw new InvalidOperationException($"'{id}' is not a valid theme GUID.");
                q.Criteria.AddCondition("themeid", ConditionOperator.Equal, guid);
            }
            else
            {
                q.Criteria.AddCondition("name", ConditionOperator.Equal, name!.Trim());
            }
            return orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
        }

        internal static Entity? ResolveDefaultTheme(IOrganizationService orgService)
        {
            var q = new QueryExpression("theme") { ColumnSet = new ColumnSet(true), TopCount = 1 };
            q.Criteria.AddCondition("isdefaulttheme", ConditionOperator.Equal, true);
            return orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
        }

        internal static Dictionary<string, string> ReadColorMap(McpPayload payload, out string? error)
        {
            error = null;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (!payload.HasKey("colors"))
                return map;

            var elem = payload.GetJsonElement("colors");
            if (elem == null || elem.Value.ValueKind == System.Text.Json.JsonValueKind.Null)
                return map;

            if (elem.Value.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                error = "payload.colors must be a JSON object mapping color names to #RRGGBB hex strings.";
                return map;
            }

            foreach (var prop in elem.Value.EnumerateObject())
            {
                if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.Null)
                    continue;
                if (prop.Value.ValueKind != System.Text.Json.JsonValueKind.String)
                {
                    error = $"payload.colors.{prop.Name} must be a #RRGGBB hex string.";
                    return map;
                }
                var val = prop.Value.GetString()?.Trim();
                if (!string.IsNullOrEmpty(val))
                    map[prop.Name] = val;
            }
            return map;
        }

        internal static void ValidateHex(string value, string field)
        {
            if (!HexColorRegex.IsMatch(value))
                throw new InvalidOperationException($"payload.{field} '{value}' must be a 6-digit HEX color like '#12783F'.");
        }

        private static (Entity? SettingDef, CallToolResult? Error) ResolveSettingDefinition(
            IOrganizationService orgService,
            string settingName,
            bool isAppScoped)
        {
            var query = new QueryExpression("settingdefinition")
            {
                ColumnSet = new ColumnSet("settingdefinitionid", "uniquename", "isoverridable", "overridablelevel"),
                TopCount = 2
            };
            query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, settingName);
            var defs = orgService.RetrieveMultiple(query)?.Entities;
            if (defs == null || defs.Count == 0)
                return (null, McpToolResults.Error($"Setting definition '{settingName}' was not found in this environment."));
            if (defs.Count > 1)
                return (null, McpToolResults.Error($"Multiple setting definitions matched '{settingName}'."));

            var def = defs[0];
            var canonicalName = def.GetAttributeValue<string>("uniquename") ?? settingName;
            var isOverridable = def.GetAttributeValue<bool?>("isoverridable") ?? true;
            var level = def.GetAttributeValue<OptionSetValue>("overridablelevel")?.Value;

            if (isAppScoped)
            {
                if (!isOverridable || (level != null && level is not (0 or 2)))
                    return (null, McpToolResults.Error($"Setting '{canonicalName}' cannot be overridden at App level."));
            }
            else
            {
                if (!isOverridable || (level != null && level is not (0 or 1)))
                    return (null, McpToolResults.Error($"Setting '{canonicalName}' cannot be overridden at Environment level."));
            }

            return (def, null);
        }

        internal static (Entity? AppModule, CallToolResult? Error) ResolveAppModule(
            IOrganizationService orgService,
            string appUniqueName)
        {
            var byUnique = new QueryExpression("appmodule")
            {
                ColumnSet = new ColumnSet("appmoduleid", "uniquename", "name"),
                TopCount = 2
            };
            byUnique.Criteria.AddCondition("uniquename", ConditionOperator.Equal, appUniqueName);
            var matches = orgService.RetrieveMultiple(byUnique)?.Entities;
            if (matches == null || matches.Count == 0)
            {
                var byName = new QueryExpression("appmodule")
                {
                    ColumnSet = new ColumnSet("appmoduleid", "uniquename", "name"),
                    TopCount = 2
                };
                byName.Criteria.AddCondition("name", ConditionOperator.Equal, appUniqueName);
                matches = orgService.RetrieveMultiple(byName)?.Entities;
            }

            if (matches == null || matches.Count == 0)
                return (null, McpToolResults.Error(
                    $"Model-driven app '{appUniqueName}' was not found.",
                    "Use manage_ui(resource='app', action='list') to discover app unique names."));
            if (matches.Count > 1)
                return (null, McpToolResults.Error(
                    $"Multiple model-driven apps matched '{appUniqueName}'. Pass the exact app unique name in payload.app_unique_name."));

            return (matches[0], null);
        }

        private static Entity? ReadSettingOverride(IOrganizationService orgService, Guid settingDefinitionId, Guid? appModuleId)
        {
            var query = BuildSettingOverrideQuery(settingDefinitionId, appModuleId);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static Entity? ReadSettingOverrideUnpublished(IOrganizationService orgService, Guid settingDefinitionId, Guid? appModuleId)
        {
            try
            {
                var query = BuildSettingOverrideQuery(settingDefinitionId, appModuleId);
                var resp = orgService.Execute(new RetrieveUnpublishedMultipleRequest { Query = query });
                if (resp is RetrieveUnpublishedMultipleResponse typed)
                    return typed.EntityCollection?.Entities?.FirstOrDefault();
                if (resp?.Results != null && resp.Results.TryGetValue("EntityCollection", out var raw) && raw is EntityCollection ec)
                    return ec.Entities?.FirstOrDefault();
            }
            catch
            {
                // Ignore if environment/test harness does not support RetrieveUnpublishedMultipleRequest
            }
            return null;
        }

        private static QueryExpression BuildSettingOverrideQuery(Guid settingDefinitionId, Guid? appModuleId)
        {
            var table = appModuleId.HasValue ? "appsetting" : "organizationsetting";
            var idCol = table + "id";
            var query = new QueryExpression(table)
            {
                ColumnSet = new ColumnSet(idCol, "settingdefinitionid", "value"),
                TopCount = 1
            };
            query.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, settingDefinitionId);
            if (appModuleId.HasValue)
                query.Criteria.AddCondition("parentappmoduleid", ConditionOperator.Equal, appModuleId.Value);
            return query;
        }

        private static bool PublishWebResource(ConnectionBundle connection, Guid webResourceId)
        {
            try
            {
                var reporter = McpProgressContext.Current;
                reporter.Report(1, 2, $"Publishing theme web resource '{webResourceId:D}'...", force: true);
                using (reporter.StartHeartbeat($"Publishing theme web resource '{webResourceId:D}'", 1, 2))
                {
                    DataverseMutationExecutor.Execute(connection.Context, connection.OrgService, new PublishXmlRequest
                    {
                        ParameterXml = $"<importexportxml><webresources><webresource>{webResourceId:B}</webresource></webresources></importexportxml>"
                    });
                }
                reporter.Report(2, 2, $"Published theme web resource '{webResourceId:D}'.", force: true);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
