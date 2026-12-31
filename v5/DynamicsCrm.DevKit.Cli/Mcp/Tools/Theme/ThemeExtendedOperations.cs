#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Theme
{
    /// <summary>
    /// Extended theme operations (DEVKIT-THEME-001):
    /// - L320.1: <c>create_classic</c> — create a Classic <c>theme</c> record from scratch without cloning.
    /// - L320.2: <c>get_modern</c> and <c>reset_modern</c> — read and conditionally reset Modern theme
    ///   app overrides (<c>OverrideAppHeaderColor</c> / <c>CustomThemeDefinition</c>) respecting the
    ///   DEVKITV4 private-table limit (<c>appsetting</c>/<c>settingdefinition</c> IsPrivate=true;
    ///   no public <c>DeleteSettingValue</c> message).
    /// </summary>
    internal static class ThemeExtendedOperations
    {
        private const string OverrideAppHeaderColorSetting = "OverrideAppHeaderColor";
        private const string CustomThemeDefinitionSetting = "CustomThemeDefinition";
        private const string DeleteSettingValueMessage = "DeleteSettingValue";

        private static readonly string[] ModernThemeSettingNames =
        [
            CustomThemeDefinitionSetting,
            OverrideAppHeaderColorSetting
        ];

        // Dataverse webresourcetype option values valid for Classic theme logos:
        // 5=PNG, 6=JPG, 7=GIF, 10=ICO, 11=SVG
        private static readonly HashSet<int> ValidLogoWebResourceTypes = [5, 6, 7, 10, 11];

        private static readonly Dictionary<int, string> LogoWebResourceTypeNames = new()
        {
            [5] = "PNG",
            [6] = "JPG",
            [7] = "GIF",
            [10] = "ICO",
            [11] = "SVG"
        };

        /// <summary>
        /// L320.1: Create a Classic <c>theme</c> record from scratch via CreateRequest without cloning.
        /// </summary>
        internal static CallToolResult HandleCreateClassic(
            ConnectionBundle connection,
            string? id,
            string? name,
            McpPayload payload)
        {
            var orgService = connection.OrgService;

            if (!string.IsNullOrWhiteSpace(id))
            {
                return McpToolResults.Error(
                    "create_classic creates a new classic theme from scratch and does not accept an existing theme id.",
                    "Omit id (or use action='clone' to duplicate an existing theme).");
            }

            if (payload.HasKey("is_default_theme") && payload.GetBool("is_default_theme", false))
            {
                return McpToolResults.Error(
                    "create_classic never sets isdefaulttheme=true. Publishing is a separate action.",
                    "Create the theme first, then run action='publish' to activate it.");
            }

            var themeName = (name ?? payload.GetNullableString("name") ?? payload.GetNullableString("new_name"))?.Trim();
            if (string.IsNullOrWhiteSpace(themeName))
            {
                return McpToolResults.Error(
                    "name (or payload.new_name) is required for theme create_classic.");
            }

            // Collect classic color fields from payload.colors and/or direct payload keys.
            var (resolvedColors, colorError) = CollectClassicColors(payload);
            if (colorError != null)
                return colorError;

            // Resolve and validate optional logo webresource (image/SVG only).
            var (logoInfo, logoError) = ResolveAndValidateLogo(orgService, payload);
            if (logoError != null)
                return logoError;

            var logoTooltip = payload.GetNullableString("logo_tooltip");

            // Capture default theme BEFORE create for before/after comparison.
            var defaultBefore = ManageThemeTool.ResolveDefaultTheme(orgService);
            var defaultBeforeSummary = FormatDefaultThemeSummary(defaultBefore);

            var colorMapForOutput = resolvedColors.ToDictionary(
                kvp => kvp.Key,
                kvp => kvp.Value,
                StringComparer.OrdinalIgnoreCase);

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would create classic theme '{themeName}' from scratch (unpublished, isdefaulttheme=false) with {resolvedColors.Count} color(s){(logoInfo != null ? $" and logo '{logoInfo.Name}' ({logoInfo.TypeLabel})" : "")}.",
                    new
                    {
                        action = "create_classic",
                        status = "not_executed",
                        name = themeName,
                        isDefaultTheme = false,
                        isPublished = false,
                        isCustom = true,
                        logoId = logoInfo?.Id,
                        logoWebResourceName = logoInfo?.Name,
                        logoWebResourceType = logoInfo?.TypeLabel,
                        logoToolTip = logoTooltip,
                        colors = colorMapForOutput,
                        defaultThemeBefore = defaultBeforeSummary,
                        writesPerformed = 0
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            // Build fresh theme entity from scratch — never copy an existing ID, never set isdefaulttheme=true.
            var entity = new Entity("theme")
            {
                ["name"] = themeName,
                ["type"] = true,
                ["isdefaulttheme"] = false
            };

            foreach (var (attrName, hex) in resolvedColors)
                entity[attrName] = hex;

            if (logoInfo != null)
                entity["logoid"] = new EntityReference("webresource", logoInfo.Id);

            if (logoTooltip != null)
                entity["logotooltip"] = logoTooltip;

            var createdId = DataverseMutationExecutor.Create(connection.Context, orgService, entity);

            // Read back created theme and compare default theme before/after.
            var readback = ReadCreatedTheme(orgService, createdId);
            var readbackVerified = readback != null;
            var readbackIsDefault = readback?.GetAttributeValue<bool?>("isdefaulttheme") ?? false;
            var readbackName = readback?.GetAttributeValue<string>("name") ?? themeName;

            var defaultAfter = ManageThemeTool.ResolveDefaultTheme(orgService);
            var defaultAfterSummary = FormatDefaultThemeSummary(defaultAfter);
            var defaultThemeUnchanged = (defaultBefore?.Id ?? Guid.Empty) == (defaultAfter?.Id ?? Guid.Empty);

            var readbackColors = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (readback != null)
            {
                foreach (var (_, attr) in ManageThemeTool.ClassicColorFields)
                {
                    if (readback.Contains(attr) && readback[attr] is string hexVal && !string.IsNullOrWhiteSpace(hexVal))
                        readbackColors[attr] = hexVal;
                }
            }

            return McpToolResults.Success(
                $"Created classic theme '{readbackName}' ({createdId:D}) from scratch (unpublished; default theme unchanged).",
                new
                {
                    action = "create_classic",
                    status = "created",
                    themeId = createdId,
                    name = readbackName,
                    isDefaultTheme = readbackIsDefault,
                    isPublished = readbackIsDefault,
                    isCustom = readback?.GetAttributeValue<bool?>("type") ?? true,
                    logoId = readback?.GetAttributeValue<EntityReference>("logoid")?.Id ?? logoInfo?.Id,
                    logoWebResourceName = logoInfo?.Name,
                    logoWebResourceType = logoInfo?.TypeLabel,
                    logoToolTip = readback?.GetAttributeValue<string>("logotooltip") ?? logoTooltip,
                    colors = readbackVerified && readbackColors.Count > 0 ? readbackColors : colorMapForOutput.ToDictionary(k => k.Key, v => (string?)v.Value),
                    readbackVerified,
                    defaultThemeBefore = defaultBeforeSummary,
                    defaultThemeAfter = defaultAfterSummary,
                    defaultThemeUnchanged,
                    nextStep = "Publishing is a separate step. Run action='publish' with this theme id/name to make it the active organization theme."
                });
        }

        /// <summary>
        /// L320.2 (read): Read-only inspection of Modern theme settings (<c>OverrideAppHeaderColor</c>
        /// and <c>CustomThemeDefinition</c>) for an app or org-wide, returning effective theme,
        /// app override status, inherited value, and web resource details. Performs 0 writes.
        /// </summary>
        internal static CallToolResult HandleGetModern(
            ConnectionBundle connection,
            string? id,
            string? name,
            McpPayload payload)
        {
            var orgService = connection.OrgService;

            var (targetSettings, settingError) = ResolveTargetModernSettings(payload);
            if (settingError != null)
                return settingError;

            var appSelector = ResolveAppSelector(id, name, payload);
            Entity? appModule = null;
            if (!string.IsNullOrWhiteSpace(appSelector))
            {
                var (resolvedApp, appError) = ManageThemeTool.ResolveAppModule(orgService, appSelector);
                if (appError != null || resolvedApp == null)
                    return appError!;
                appModule = resolvedApp;
            }

            var states = ReadModernThemeStates(orgService, appModule?.Id, targetSettings);
            var effective = BuildEffectiveThemeSummary(states);
            var hasAppOverride = states.Any(s => s.HasAppOverride);
            var appUniqueName = appModule?.GetAttributeValue<string>("uniquename");
            var appDisplayName = appModule?.GetAttributeValue<string>("name");

            var scopeLabel = appModule != null
                ? $"app '{appUniqueName ?? appDisplayName}'"
                : "environment";

            var effectiveDesc = effective.WebResourceName != null
                ? $"effective web resource '{effective.WebResourceName}' via '{effective.SettingName}' (source: {effective.Source})"
                : "no custom modern theme configured (using platform default)";

            return McpToolResults.Success(
                $"Modern theme for {scopeLabel}: {effectiveDesc}.",
                new
                {
                    action = "get_modern",
                    status = "ok",
                    scope = appModule != null ? "app" : "environment",
                    appModuleId = appModule?.Id,
                    appUniqueName,
                    appName = appDisplayName,
                    hasAppOverride,
                    effectiveTheme = new
                    {
                        settingName = effective.SettingName,
                        webResourceName = effective.WebResourceName,
                        webResourceId = effective.WebResourceId,
                        webResourceExists = effective.WebResourceExists,
                        webResourceType = effective.WebResourceType,
                        source = effective.Source,
                        inheritedValue = effective.InheritedValue,
                        inheritedSource = effective.InheritedSource
                    },
                    settings = states.Select(FormatSettingState).ToArray(),
                    writesPerformed = 0
                });
        }

        /// <summary>
        /// L320.2 (reset): Conditionally reset Modern theme app-level overrides for a specific app.
        /// Respects DEVKITV4 limits:
        /// - No app override present → idempotent no-op (<c>status="already_default"</c>, 0 writes).
        /// - App override present → checks for public <c>DeleteSettingValue</c> contract; if absent
        ///   (DEVKITV4 private-table limit), fails closed with <c>status="unsupported"</c> and 0 writes.
        /// - Never deletes <c>settingdefinition</c>, never deletes <c>organizationsetting</c>,
        ///   never deletes shared XML/SVG web resources, and never fakes reset by writing an empty string.
        /// </summary>
        internal static async Task<CallToolResult> HandleResetModernAsync(
            ConnectionBundle connection,
            string? id,
            string? name,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;

            var (targetSettings, settingError) = ResolveTargetModernSettings(payload);
            if (settingError != null)
                return settingError;

            var appSelector = ResolveAppSelector(id, name, payload);
            if (string.IsNullOrWhiteSpace(appSelector))
            {
                return McpToolResults.Error(
                    "payload.app_unique_name (or name) is required for theme reset_modern.",
                    "reset_modern only targets app-level modern theme overrides and never deletes environment-level settings or setting definitions.");
            }

            var (appModule, appError) = ManageThemeTool.ResolveAppModule(orgService, appSelector);
            if (appError != null || appModule == null)
                return appError!;

            var appUniqueName = appModule.GetAttributeValue<string>("uniquename") ?? appSelector;
            var appDisplayName = appModule.GetAttributeValue<string>("name") ?? appUniqueName;

            var states = ReadModernThemeStates(orgService, appModule.Id, targetSettings);
            var overrides = states.Where(s => s.HasAppOverride).ToList();
            var effectiveBefore = BuildEffectiveThemeSummary(states);

            // Idempotent no-op when app already has no modern theme override (safe to call twice!).
            if (overrides.Count == 0)
            {
                return McpToolResults.Success(
                    $"App '{appUniqueName}' already has no modern theme override (unchanged; inheriting {effectiveBefore.InheritedSource}).",
                    new
                    {
                        action = "reset_modern",
                        status = "already_default",
                        unchanged = true,
                        changed = false,
                        writesPerformed = 0,
                        appModuleId = appModule.Id,
                        appUniqueName,
                        appName = appDisplayName,
                        hasAppOverride = false,
                        effectiveTheme = new
                        {
                            settingName = effectiveBefore.SettingName,
                            webResourceName = effectiveBefore.WebResourceName,
                            webResourceId = effectiveBefore.WebResourceId,
                            webResourceExists = effectiveBefore.WebResourceExists,
                            source = effectiveBefore.Source,
                            inheritedValue = effectiveBefore.InheritedValue,
                            inheritedSource = effectiveBefore.InheritedSource
                        },
                        settings = states.Select(FormatSettingState).ToArray(),
                        environmentSettingsUntouched = true,
                        settingDefinitionsUntouched = true,
                        sharedWebResourcesUntouched = true
                    });
            }

            var managedOverrides = overrides.Where(o => o.IsManagedOverride == true).ToList();
            if (managedOverrides.Count > 0)
            {
                var managedNames = string.Join(", ", managedOverrides.Select(o => o.SettingName));
                return McpToolResults.Error(
                    $"Modern theme app override(s) ({managedNames}) on app '{appUniqueName}' are managed and cannot be reset.",
                    "Use apply_modern to apply an unmanaged override instead.");
            }

            var hasPublicContract = HasPublicDeleteSettingValueContract(orgService);

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                var overrideList = string.Join(", ", overrides.Select(o => $"{o.SettingName}='{o.AppValue}'"));
                var previewMsg = hasPublicContract
                    ? $"Would reset modern theme app override(s) [{overrideList}] on app '{appUniqueName}' via {DeleteSettingValueMessage} {(PublishHelper.IsPublishSuppressed ? "without publishing" : "and publish app")}. Environment settings, setting definitions, and shared XML web resources would remain untouched."
                    : $"Dry-run: app '{appUniqueName}' has modern theme override(s) [{overrideList}], but this environment does not expose a public '{DeleteSettingValueMessage}' contract (appsetting/settingdefinition are IsPrivate=true). Execution would be blocked with 0 writes.";

                return McpToolResults.DryRun(
                    previewMsg,
                    new
                    {
                        action = "reset_modern",
                        status = "not_executed",
                        changed = false,
                        writesPerformed = 0,
                        contractSupported = hasPublicContract,
                        appModuleId = appModule.Id,
                        appUniqueName,
                        appName = appDisplayName,
                        overridesToReset = overrides.Select(o => new
                        {
                            settingName = o.SettingName,
                            currentAppValue = o.AppValue,
                            inheritedValue = o.InheritedValue,
                            inheritedSource = o.InheritedSource
                        }).ToArray(),
                        environmentSettingsUntouched = true,
                        settingDefinitionsUntouched = true,
                        sharedWebResourcesUntouched = true
                    });
            }

            // DEVKITV4 limit: appsetting and settingdefinition are IsPrivate=true and DeleteSettingValue
            // does not exist as a public message. Never delete private tables directly and never fake
            // reset by writing an empty string via SaveSettingValue.
            if (!hasPublicContract)
            {
                return McpToolResults.Blocked(
                    $"Cannot reset modern theme app override on '{appUniqueName}': Dataverse tables 'appsetting' and 'settingdefinition' are IsPrivate=true and no public '{DeleteSettingValueMessage}' message is available in this environment. No changes were made.",
                    "Direct deletion of private appsetting rows and empty-string SaveSettingValue workarounds are blocked. Remove the app-level modern theme override in Power Apps Maker Portal (App Designer > Settings) or use action='apply_modern' to bind a different XML web resource.",
                    new
                    {
                        action = "reset_modern",
                        status = "unsupported",
                        executed = false,
                        changed = false,
                        writesPerformed = 0,
                        contractSupported = false,
                        reason = "appsetting_and_settingdefinition_isprivate_no_DeleteSettingValue",
                        appModuleId = appModule.Id,
                        appUniqueName,
                        appName = appDisplayName,
                        hasAppOverride = true,
                        pendingOverrides = overrides.Select(o => new
                        {
                            settingName = o.SettingName,
                            appSettingId = o.AppSettingId,
                            appValue = o.AppValue,
                            inheritedValue = o.InheritedValue,
                            inheritedSource = o.InheritedSource
                        }).ToArray(),
                        effectiveTheme = new
                        {
                            settingName = effectiveBefore.SettingName,
                            webResourceName = effectiveBefore.WebResourceName,
                            source = effectiveBefore.Source,
                            inheritedValue = effectiveBefore.InheritedValue,
                            inheritedSource = effectiveBefore.InheritedSource
                        },
                        environmentSettingsUntouched = true,
                        settingDefinitionsUntouched = true,
                        sharedWebResourcesUntouched = true
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                return gate;

            var overrideSummary = string.Join(", ", overrides.Select(o => $"{o.SettingName}='{o.AppValue}'"));
            var blockedDetails = new
            {
                action = "reset_modern",
                appModuleId = appModule.Id,
                appUniqueName,
                appName = appDisplayName,
                changed = false,
                writesPerformed = 0,
                pendingOverrides = overrides.Select(o => o.SettingName).ToArray(),
                environmentSettingsUntouched = true,
                settingDefinitionsUntouched = true,
                sharedWebResourcesUntouched = true
            };

            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                connection.Context.ElicitationPolicy,
                $"Reset modern theme app override(s) [{overrideSummary}] on app \"{appDisplayName}\" ({appUniqueName}) in {connection.EnvFolderName}?\n" +
                "Only the app-level override will be removed via DeleteSettingValue. Environment settings, setting definitions, and shared XML/SVG web resources will NOT be deleted.",
                "confirmResetModernTheme",
                "Yes, reset modern theme override",
                $"Resetting modern theme override on app '{appUniqueName}'",
                unavailableDetails: blockedDetails,
                cancelledResult: blockedDetails,
                cancellationToken: cancellationToken,
                treatFalseAsDeclined: true).ConfigureAwait(false);
            if (blocked != null)
                return blocked;

            cancellationToken.ThrowIfCancellationRequested();

            var resetSettingNames = new List<string>();
            foreach (var ov in overrides)
            {
                var req = new OrganizationRequest(DeleteSettingValueMessage)
                {
                    ["SettingName"] = ov.SettingName,
                    ["AppUniqueName"] = appUniqueName
                };
                DataverseMutationExecutor.Execute(connection.Context, orgService, req);
                resetSettingNames.Add(ov.SettingName);
            }

            var published = PublishHelper.PublishAppModule(connection.Context, orgService, appModule.Id);
            var afterStates = ReadModernThemeStates(orgService, appModule.Id, targetSettings);
            if (afterStates.Any(s => s.HasAppOverride && resetSettingNames.Contains(s.SettingName)))
                return McpToolResults.Error("Reset was submitted, but the app override is still present. Inspect get_modern before retrying.");
            var effectiveAfter = BuildEffectiveThemeSummary(afterStates);

            return McpToolResults.Success(
                $"Reset modern theme override(s) [{string.Join(", ", resetSettingNames)}] on app '{appUniqueName}'{PublishHelper.Suffix(published)} Shared web resources and other apps were untouched.",
                new
                {
                    action = "reset_modern",
                    status = PublishHelper.Status(published, "reset"),
                    changed = true,
                    unchanged = false,
                    published,
                    pendingPublish = !published,
                    appModuleId = appModule.Id,
                    appUniqueName,
                    appName = appDisplayName,
                    resetSettings = resetSettingNames.ToArray(),
                    previousOverrides = overrides.Select(o => new
                    {
                        settingName = o.SettingName,
                        previousAppValue = o.AppValue
                    }).ToArray(),
                    effectiveTheme = new
                    {
                        settingName = effectiveAfter.SettingName,
                        webResourceName = effectiveAfter.WebResourceName,
                        webResourceId = effectiveAfter.WebResourceId,
                        webResourceExists = effectiveAfter.WebResourceExists,
                        source = effectiveAfter.Source,
                        inheritedValue = effectiveAfter.InheritedValue,
                        inheritedSource = effectiveAfter.InheritedSource
                    },
                    settings = afterStates.Select(FormatSettingState).ToArray(),
                    environmentSettingsUntouched = true,
                    settingDefinitionsUntouched = true,
                    sharedWebResourcesUntouched = true,
                    nextStep = published
                        ? null
                        : $"App override removed. Publish app '{appUniqueName}' ({appModule.Id:D}) to apply the inherited modern theme."
                });
        }

        // ═════════════════════════════════════════════════════════════════════
        // Helpers
        // ═════════════════════════════════════════════════════════════════════

        private static (Dictionary<string, string> Colors, CallToolResult? Error) CollectClassicColors(McpPayload payload)
        {
            var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Build lookup accepting both snake_case PayloadKey and Dataverse AttributeName.
            var keyToAttr = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (payloadKey, attrName) in ManageThemeTool.ClassicColorFields)
            {
                keyToAttr[payloadKey] = attrName;
                keyToAttr[attrName] = attrName;
            }

            // 1. Read from payload.colors object if present.
            var colorMap = ManageThemeTool.ReadColorMap(payload, out var colorMapError);
            if (colorMapError != null)
                return (resolved, McpToolResults.Error(colorMapError));

            foreach (var (key, val) in colorMap)
            {
                if (!keyToAttr.TryGetValue(key, out var attr))
                {
                    return (resolved, McpToolResults.Error(
                        $"Unknown classic theme color key '{key}' in payload.colors.",
                        $"Valid keys: {string.Join(", ", ManageThemeTool.ClassicColorFields.Select(f => f.AttributeName))}."));
                }
                ManageThemeTool.ValidateHex(val, $"colors.{key}");
                resolved[attr] = val;
            }

            // 2. Also read direct top-level payload color keys (both AttributeName and snake_case via McpPayload normalization).
            foreach (var (payloadKey, attrName) in ManageThemeTool.ClassicColorFields)
            {
                if (!payload.HasKey(attrName) && !payload.HasKey(payloadKey))
                    continue;

                var elem = payload.GetJsonElement(attrName) ?? payload.GetJsonElement(payloadKey);
                if (elem == null || elem.Value.ValueKind == System.Text.Json.JsonValueKind.Null)
                    continue;

                if (elem.Value.ValueKind != System.Text.Json.JsonValueKind.String)
                {
                    return (resolved, McpToolResults.Error(
                        $"payload.{attrName} must be a 6-digit #RRGGBB hex string."));
                }

                var raw = elem.Value.GetString()?.Trim();
                if (string.IsNullOrEmpty(raw))
                    continue;

                ManageThemeTool.ValidateHex(raw, attrName);
                resolved[attrName] = raw;
            }

            return (resolved, null);
        }

        private static (LogoWebResourceInfo? Logo, CallToolResult? Error) ResolveAndValidateLogo(
            IOrganizationService orgService,
            McpPayload payload)
        {
            var logoIdRaw = payload.GetNullableString("logo_id")?.Trim();
            var logoWrRaw = payload.GetNullableString("logo_webresource")?.Trim();

            if (string.IsNullOrWhiteSpace(logoIdRaw) && string.IsNullOrWhiteSpace(logoWrRaw))
                return (null, null);

            Guid? parsedLogoId = null;
            if (!string.IsNullOrWhiteSpace(logoIdRaw))
            {
                if (!Guid.TryParse(logoIdRaw, out var g) || g == Guid.Empty)
                {
                    return (null, McpToolResults.Error(
                        $"payload.logo_id '{logoIdRaw}' is not a valid web resource GUID."));
                }
                parsedLogoId = g;
            }

            var query = new QueryExpression("webresource")
            {
                ColumnSet = new ColumnSet("webresourceid", "name", "webresourcetype"),
                TopCount = 1
            };

            string selectorLabel;
            if (parsedLogoId.HasValue)
            {
                query.Criteria.AddCondition("webresourceid", ConditionOperator.Equal, parsedLogoId.Value);
                selectorLabel = logoIdRaw!;
            }
            else if (Guid.TryParse(logoWrRaw!, out var wrGuid) && wrGuid != Guid.Empty)
            {
                query.Criteria.AddCondition("webresourceid", ConditionOperator.Equal, wrGuid);
                selectorLabel = logoWrRaw!;
            }
            else
            {
                query.Criteria.AddCondition("name", ConditionOperator.Equal, logoWrRaw!);
                selectorLabel = logoWrRaw!;
            }

            var wr = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
            if (wr == null)
            {
                return (null, McpToolResults.Error(
                    $"Logo web resource '{selectorLabel}' was not found.",
                    "Provide an existing image/SVG web resource (PNG, JPG, GIF, ICO, or SVG)."));
            }

            // If both logo_id and logo_webresource were provided, ensure they match.
            if (parsedLogoId.HasValue && !string.IsNullOrWhiteSpace(logoWrRaw))
            {
                var wrName = wr.GetAttributeValue<string>("name");
                var matchesGuid = Guid.TryParse(logoWrRaw, out var g2) && g2 == wr.Id;
                var matchesName = !string.IsNullOrWhiteSpace(wrName) &&
                    string.Equals(wrName, logoWrRaw, StringComparison.OrdinalIgnoreCase);
                if (!matchesGuid && !matchesName)
                {
                    return (null, McpToolResults.Error(
                        $"payload.logo_id '{logoIdRaw}' and payload.logo_webresource '{logoWrRaw}' do not refer to the same web resource."));
                }
            }

            var wrType = wr.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value;
            if (!wrType.HasValue || !ValidLogoWebResourceTypes.Contains(wrType.Value))
            {
                var actualType = wrType.HasValue ? wrType.Value.ToString() : "unknown";
                return (null, McpToolResults.Error(
                    $"Logo web resource '{wr.GetAttributeValue<string>("name") ?? selectorLabel}' has unsupported webresourcetype={actualType}.",
                    "Classic theme logos must be an image or SVG web resource (5=PNG, 6=JPG, 7=GIF, 10=ICO, 11=SVG)."));
            }

            var typeLabel = LogoWebResourceTypeNames.TryGetValue(wrType.Value, out var lbl) ? lbl : wrType.Value.ToString();
            return (new LogoWebResourceInfo(wr.Id, wr.GetAttributeValue<string>("name") ?? wr.Id.ToString("D"), wrType.Value, typeLabel), null);
        }

        private static Entity? ReadCreatedTheme(IOrganizationService orgService, Guid createdId)
        {
            var q = new QueryExpression("theme")
            {
                ColumnSet = new ColumnSet(true),
                TopCount = 1
            };
            q.Criteria.AddCondition("themeid", ConditionOperator.Equal, createdId);
            var hit = orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
            if (hit != null)
                return hit;

            try
            {
                return orgService.Retrieve("theme", createdId, new ColumnSet(true));
            }
            catch
            {
                return null;
            }
        }

        private static object? FormatDefaultThemeSummary(Entity? theme) =>
            theme == null
                ? null
                : new
                {
                    themeId = theme.Id,
                    name = theme.GetAttributeValue<string>("name")
                };

        private static string? ResolveAppSelector(string? id, string? name, McpPayload payload)
        {
            var fromPayload = payload.GetNullableString("app_unique_name")?.Trim();
            if (!string.IsNullOrWhiteSpace(fromPayload))
                return fromPayload;
            if (!string.IsNullOrWhiteSpace(name))
                return name.Trim();
            if (!string.IsNullOrWhiteSpace(id))
                return id.Trim();
            return null;
        }

        private static (string[] SettingNames, CallToolResult? Error) ResolveTargetModernSettings(McpPayload payload)
        {
            var settingName = payload.GetNullableString("setting_name")?.Trim();
            if (string.IsNullOrWhiteSpace(settingName) || string.Equals(settingName, "all", StringComparison.OrdinalIgnoreCase))
                return (ModernThemeSettingNames, null);

            var match = ModernThemeSettingNames.FirstOrDefault(s =>
                string.Equals(s, settingName, StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                return ([], McpToolResults.Error(
                    $"Unknown modern theme setting_name '{settingName}'.",
                    $"Valid values: {string.Join(", ", ModernThemeSettingNames)}, or omit for both."));
            }

            return ([match], null);
        }

        private static List<ModernThemeSettingState> ReadModernThemeStates(
            IOrganizationService orgService,
            Guid? appModuleId,
            string[] targetSettingNames)
        {
            var results = new List<ModernThemeSettingState>();

            foreach (var settingName in targetSettingNames)
            {
                var defQuery = new QueryExpression("settingdefinition")
                {
                    ColumnSet = new ColumnSet("settingdefinitionid", "uniquename", "displayname", "defaultvalue", "isoverridable", "overridablelevel"),
                    TopCount = 1
                };
                defQuery.Criteria.AddCondition("uniquename", ConditionOperator.Equal, settingName);
                var def = orgService.RetrieveMultiple(defQuery)?.Entities?.FirstOrDefault();
                if (def == null)
                {
                    results.Add(new ModernThemeSettingState(
                        SettingName: settingName,
                        DefinitionExists: false,
                        SettingDefinitionId: null,
                        DefaultValue: null,
                        EnvironmentValue: null,
                        AppValue: null,
                        AppSettingId: null,
                        IsManagedOverride: null,
                        WebResourceId: null,
                        WebResourceExists: null,
                        WebResourceType: null));
                    continue;
                }

                var canonicalName = def.GetAttributeValue<string>("uniquename") ?? settingName;
                var defaultValue = NormalizeSettingString(def.GetAttributeValue<string>("defaultvalue"));

                var envQuery = new QueryExpression("organizationsetting")
                {
                    ColumnSet = new ColumnSet("organizationsettingid", "settingdefinitionid", "value"),
                    TopCount = 1
                };
                envQuery.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, def.Id);
                var envRow = orgService.RetrieveMultiple(envQuery)?.Entities?.FirstOrDefault();
                var envValue = NormalizeSettingString(envRow?.GetAttributeValue<string>("value"));

                Entity? appRow = null;
                if (appModuleId.HasValue)
                {
                    var appQuery = new QueryExpression("appsetting")
                    {
                        ColumnSet = new ColumnSet("appsettingid", "settingdefinitionid", "parentappmoduleid", "value", "ismanaged"),
                        TopCount = 1
                    };
                    appQuery.Criteria.AddCondition("settingdefinitionid", ConditionOperator.Equal, def.Id);
                    appQuery.Criteria.AddCondition("parentappmoduleid", ConditionOperator.Equal, appModuleId.Value);
                    appRow = DraftReader.Read(orgService, appQuery)?.Entities?.FirstOrDefault();
                }

                var appValue = NormalizeSettingString(appRow?.GetAttributeValue<string>("value"));
                var effectiveVal = appValue ?? envValue ?? defaultValue;

                Guid? wrId = null;
                bool? wrExists = null;
                int? wrType = null;
                if (!string.IsNullOrWhiteSpace(effectiveVal))
                {
                    var wrQuery = new QueryExpression("webresource")
                    {
                        ColumnSet = new ColumnSet("webresourceid", "name", "webresourcetype"),
                        TopCount = 1
                    };
                    wrQuery.Criteria.AddCondition("name", ConditionOperator.Equal, effectiveVal);
                    var wr = DraftReader.Read(orgService, wrQuery)?.Entities?.FirstOrDefault();
                    wrExists = wr != null;
                    wrId = wr?.Id;
                    wrType = wr?.GetAttributeValue<OptionSetValue>("webresourcetype")?.Value;
                }

                results.Add(new ModernThemeSettingState(
                    SettingName: canonicalName,
                    DefinitionExists: true,
                    SettingDefinitionId: def.Id,
                    DefaultValue: defaultValue,
                    EnvironmentValue: envValue,
                    AppValue: appValue,
                    AppSettingId: appRow?.Id,
                    IsManagedOverride: appRow?.GetAttributeValue<bool?>("ismanaged"),
                    WebResourceId: wrId,
                    WebResourceExists: wrExists,
                    WebResourceType: wrType));
            }

            return results;
        }

        private static bool HasPublicDeleteSettingValueContract(IOrganizationService orgService)
        {
            try
            {
                var q = new QueryExpression("sdkmessage")
                {
                    ColumnSet = new ColumnSet("sdkmessageid", "name", "isprivate"),
                    TopCount = 1
                };
                q.Criteria.AddCondition("name", ConditionOperator.Equal, DeleteSettingValueMessage);
                var msg = orgService.RetrieveMultiple(q)?.Entities?.FirstOrDefault();
                if (msg == null)
                    return false;
                return msg.GetAttributeValue<bool?>("isprivate") != true;
            }
            catch
            {
                return false;
            }
        }

        private static string? NormalizeSettingString(string? raw) =>
            string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

        private static EffectiveModernTheme BuildEffectiveThemeSummary(List<ModernThemeSettingState> states)
        {
            // Prefer CustomThemeDefinition if configured, otherwise OverrideAppHeaderColor.
            var active = states.FirstOrDefault(s =>
                string.Equals(s.SettingName, CustomThemeDefinitionSetting, StringComparison.OrdinalIgnoreCase) &&
                s.EffectiveValue != null)
                ?? states.FirstOrDefault(s => s.EffectiveValue != null)
                ?? states.FirstOrDefault();

            if (active == null || active.EffectiveValue == null)
            {
                return new EffectiveModernTheme(
                    SettingName: active?.SettingName,
                    WebResourceName: null,
                    WebResourceId: null,
                    WebResourceExists: null,
                    WebResourceType: null,
                    Source: "default",
                    InheritedValue: active?.InheritedValue,
                    InheritedSource: active?.InheritedSource ?? "default");
            }

            return new EffectiveModernTheme(
                SettingName: active.SettingName,
                WebResourceName: active.EffectiveValue,
                WebResourceId: active.WebResourceId,
                WebResourceExists: active.WebResourceExists,
                WebResourceType: active.WebResourceType,
                Source: active.EffectiveSource,
                InheritedValue: active.InheritedValue,
                InheritedSource: active.InheritedSource);
        }

        private static object FormatSettingState(ModernThemeSettingState s) => new
        {
            settingName = s.SettingName,
            definitionExists = s.DefinitionExists,
            settingDefinitionId = s.SettingDefinitionId,
            hasAppOverride = s.HasAppOverride,
            appSettingId = s.AppSettingId,
            isManagedOverride = s.IsManagedOverride,
            appValue = s.AppValue,
            environmentValue = s.EnvironmentValue,
            defaultValue = s.DefaultValue,
            inheritedValue = s.InheritedValue,
            inheritedSource = s.InheritedSource,
            effectiveValue = s.EffectiveValue,
            effectiveSource = s.EffectiveSource,
            webResourceName = s.EffectiveValue,
            webResourceId = s.WebResourceId,
            webResourceExists = s.WebResourceExists,
            webResourceType = s.WebResourceType
        };

        private sealed record LogoWebResourceInfo(Guid Id, string Name, int TypeCode, string TypeLabel);

        private sealed record EffectiveModernTheme(
            string? SettingName,
            string? WebResourceName,
            Guid? WebResourceId,
            bool? WebResourceExists,
            int? WebResourceType,
            string Source,
            string? InheritedValue,
            string InheritedSource);

        private sealed record ModernThemeSettingState(
            string SettingName,
            bool DefinitionExists,
            Guid? SettingDefinitionId,
            string? DefaultValue,
            string? EnvironmentValue,
            string? AppValue,
            Guid? AppSettingId,
            bool? IsManagedOverride,
            Guid? WebResourceId,
            bool? WebResourceExists,
            int? WebResourceType)
        {
            internal bool HasAppOverride => AppSettingId.HasValue;
            internal string? InheritedValue => EnvironmentValue ?? DefaultValue;
            internal string InheritedSource => EnvironmentValue != null ? "environment" : "default";
            internal string? EffectiveValue => AppValue ?? EnvironmentValue ?? DefaultValue;
            internal string EffectiveSource => AppValue != null ? "app" : EnvironmentValue != null ? "environment" : "default";
        }
    }
}
