#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class OrganizationSettings
    {
        private const string PersonalOptionsHint =
            "Individual users' Personal Options (usersettings) override org-level defaults if customized.";
        private const string FullNameConventionHint =
            "The new full name format applies to newly created or updated records; existing records keep their stored fullname until saved.";
        private const string PricingDecimalPrecisionHint =
            "Lowering pricing decimal precision affects display immediately and rounds values when records are subsequently saved.";

        private static readonly JsonSerializerOptions BackupJsonOptions = new() { WriteIndented = true };

        private static readonly Setting DuplicateDetection = new("is_duplicate_detection_enabled", "isduplicatedetectionenabled", "Duplicate detection");

        private static readonly Setting[] Settings =
        [
            new("quick_find_record_limit_enabled", "quickfindrecordlimitenabled", "Quick Find record limit"),
            new("is_auto_save_enabled", "isautosaveenabled", "AutoSave for model-driven forms"),
            new("modern_advanced_find_enabled", "modernadvancedfindfiltering", "Modern Advanced Find"),
            new("allow_users_hiding_system_views", "allowusershidingsystemviews", "Allow users to hide System Views"),
            DuplicateDetection,
            new("duplicate_detection_on_create_update", "isduplicatedetectionenabledforonlinecreateupdate",
                "Duplicate detection during online create/update", RequiresEnabled: DuplicateDetection),
            new("max_records_for_export_to_excel", "maxrecordsforexporttoexcel", "Maximum rows for Excel export",
                SettingType.Integer, Min: 0, Max: int.MaxValue, Unit: "rows"),
            new("plugin_trace_log", "plugintracelogsetting", "Plug-in Trace Log", SettingType.Choice,
                Choices: [new("off", 0), new("exception", 1), new("all", 2)]),
            new("max_upload_file_size_bytes", "maxuploadfilesize", "Maximum attachment upload size", SettingType.Integer,
                Min: 1, Max: 131_072_000, Unit: "bytes"),
            new("max_rollup_fields_per_entity", "maxrollupfieldsperentity", "Maximum rollup columns per table", SettingType.Integer,
                Min: 0, Max: 50, Unit: "columns", AllowNull: true,
                BehaviorHint: "Maximum 50 rollup columns per table (null uses platform default). Raising this limit increases async rollup calculation job load."),
            new("max_rollup_fields_per_org", "maxrollupfieldsperorg", "Maximum rollup columns per organization", SettingType.Integer,
                Min: 0, Max: 500, Unit: "columns", AllowNull: true,
                BehaviorHint: "Microsoft recommends keeping this at or below 200 columns per org (metadata maximum 500; null uses platform default) to avoid async rollup calculation bottlenecks."),
            new("date_format_string", "dateformatstring", "Date format", SettingType.StringChoice,
                AllowedStrings: RegionalSettingValidation.DateFormats,
                BehaviorHint: PersonalOptionsHint),
            new("date_separator", "dateseparator", "Date separator", SettingType.StringChoice,
                AllowedStrings: RegionalSettingValidation.DateSeparators,
                BehaviorHint: PersonalOptionsHint),
            new("time_format_string", "timeformatstring", "Time format", SettingType.StringChoice,
                AllowedStrings: RegionalSettingValidation.TimeFormats,
                BehaviorHint: PersonalOptionsHint),
            new("locale_id", "localeid", "Locale ID (Windows LCID)", SettingType.LocaleId,
                BehaviorHint: PersonalOptionsHint),
            new("pricing_decimal_precision", "pricingdecimalprecision", "Pricing decimal precision", SettingType.Integer,
                Min: 0, Max: 4, BehaviorHint: PricingDecimalPrecisionHint),
            new("full_name_convention", "fullnameconventioncode", "Full name format", SettingType.IntegerChoice,
                Min: 0, Max: 7,
                IntegerChoices:
                [
                    new(0, "Last Name, First Name"),
                    new(1, "First Name Last Name"),
                    new(2, "Last Name, First Name Middle Initial"),
                    new(3, "First Name Middle Initial Last Name"),
                    new(4, "Last Name, First Name Middle Name"),
                    new(5, "First Name Middle Name Last Name"),
                    new(6, "Last Name First Name"),
                    new(7, "Last NameFirst Name")
                ],
                BehaviorHint: FullNameConventionHint),
            new("currency_display_option", "currencydisplayoption", "Currency display option", SettingType.Choice,
                Choices: [new("currency_symbol", 0), new("currency_code", 1)]),
            new("currency_format_code", "currencyformatcode", "Currency format", SettingType.IntegerChoice,
                Min: 0, Max: 3,
                IntegerChoices:
                [
                    new(0, "$123"),
                    new(1, "123$"),
                    new(2, "$ 123"),
                    new(3, "123 $")
                ]),
            // PPAC Features — direct organization columns (live-verified)
            new("enable_bing_maps", "enablebingmapsintegration", "Bing Maps"),
            new("enable_power_bi_embedding", "powerbifeatureenabled", "Power BI visualization embedding"),
            new("prevent_social_data", "disablesocialcare", "Prevent social data in Dynamics"),
            new("country_code_prefixing_enabled", "isdefaultcountrycodecheckenabled", "Country/region code prefixing for numbers"),
            new("default_country_code", "defaultcountrycode", "Default country/region code", SettingType.FreeString,
                Max: 10, AllowNull: true, BehaviorHint: "Pass an empty string \"\" to clear the default country/region code."),
            new("enable_pcf_for_canvas_apps", "iscustomcontrolsincanvasappsenabled", "Power Apps component framework for canvas apps"),
            new("enable_async_merge", "enableasyncmergeapiforuci", "Allow records to be merged asynchronously (UCI)", AllowNull: true),
            new("global_help_url_enabled", "globalhelpurlenabled", "Custom help for customizable entities"),
            new("global_help_url", "globalhelpurl", "Global custom help URL", SettingType.FreeString,
                Max: 500, AllowNull: true, UrlOnly: true, BehaviorHint: "Use an absolute http(s) URL, or an empty string \"\" to clear."),
            new("enable_custom_help_panes", "iscontextualhelpenabled", "Enable Custom Help Panes"),
            new("use_quick_find_view_for_grid_search", "usequickfindviewforgridsearch", "Use Quick Find view for searching on grids and sub-grids"),
            new("single_table_search_enabled", "tablescopeddvsearchinapps", "Single table search option"),
            new("show_edit_columns_on_views", "advancedcolumneditorenabled", "Show the Edit columns button on views"),
            new("show_edit_filters_on_views", "advancedcolumnfilteringenabled", "Show the Edit filters button on views"),
            new("show_app_activities_only", "activitytypefilterv2", "Show only activities configured in the app (New activity button)", AllowNull: true),
            new("advanced_settings_redirection", "enableredirectiontomodernsettings", "Advanced Settings redirection"),
            new("mobile_offline_conflict_detection", "isconflictdetectionenabledformobileclient", "Enable conflict detection for mobile offline synchronization"),
            new("create_canvas_apps_in_solutions", "enablecanvasappsinsolutionsbydefault", "Create new canvas apps in Dataverse solutions"),
            new("create_flows_in_solutions", "enableflowsinsolutionbydefault", "Create new cloud flows in Dataverse solutions", AllowNull: true),
            new("append_help_url_parameters", "globalappendurlparametersenabled", "Append parameters to custom help URL", AllowNull: true),
            new("share_reassigned_records_with_original_owner", "sharetopreviousowneronassign", "Share reassigned records with original owner", AllowNull: true),
            new("app_release_channel", "releasechannel", "Model-driven app release channel", SettingType.Choice,
                Choices: [new("auto", 0), new("monthly", 1), new("inner", 2), new("semi_annual", 3)], AllowNull: true),
            new("load_static_content_from_cdn", "servestaticresourcesfromazurecdn", "Load default static content from Content Delivery Network", AllowNull: true),
            new("lookup_min_chars_for_typeahead", "lookupcharactercountbeforeresolve", "Minimum number of characters to trigger typeahead search", SettingType.Integer,
                Min: 0, Max: int.MaxValue, Unit: "characters", AllowNull: true),
            new("lookup_typeahead_delay_ms", "lookupresolvedelayms", "Delay between character inputs that trigger a search", SettingType.Integer,
                Min: 250, Max: int.MaxValue, Unit: "ms", AllowNull: true),
            new("modern_readonly_grid_enabled", "pcfdatasetgridenabled", "Modern read-only grid experience", SettingType.StringChoice,
                AllowedStrings: ["", "on", "off"], AllowNull: true,
                BehaviorHint: "Use \"on\", \"off\", or \"\" (empty string for default)."),
            new("allow_leading_wildcards_in_grid_search", "allowleadingwildcardsingridsearch", "Allow leading wildcards in grid search", AllowNull: true,
                BehaviorHint: "Set to false to prevent slow keyword filters for Quick Find terms on view pages."),
            new("enable_email_address_validation", "isemailaddressvalidationenabled", "Enable Smart Email Address Validation", AllowNull: true),
            new("flow_run_ttl_seconds", "flowruntimetoliveinseconds", "Cloud flow run history time-to-live (FlowRun TTL)", SettingType.Integer,
                Min: 0, Max: int.MaxValue, Unit: "seconds", AllowNull: true,
                BehaviorHint: "Default is 2419200 (28 days). Set to 0 to disable cloud flow run history retention in Dataverse."),
            // Wave 2A — Display behavior & Legacy app (10 live-verified organization columns)
            new("redirect_admin_settings_to_modern_ui", "allowredirectadminsettingstomodernui", "Redirect admin settings to modern UI", AllowNull: true),
            new("enable_maker_switch_to_classic", "enablemakerswitchtoclassic", "Allow makers to switch to classic designer", AllowNull: true),
            new("allow_users_see_app_download_message", "allowusersseeappdownloadmessage", "Show Dynamics 365 mobile app download message", AllowNull: true),
            new("allow_legacy_client_experience", "allowlegacyclientexperience", "Allow legacy web client experience", AllowNull: true),
            new("legacy_app_toggle", "legacyapptoggle", "Legacy app toggle", AllowNull: true),
            new("default_crm_custom_name", "defaultcrmcustomname", "Default custom app name", SettingType.FreeString,
                Max: 100, AllowNull: true, BehaviorHint: "Pass an empty string \"\" to clear the custom name."),
            new("display_navigation_tour", "displaynavigationtour", "Display navigation tour for users", AllowNull: true),
            new("is_app_mode", "isappmode", "Enable app mode (open without browser chrome)", AllowNull: true),
            new("bound_dashboard_default_card_expanded", "bounddashboarddefaultcardexpanded", "Expand bound dashboard cards by default", AllowNull: true),
            new("enable_microsoft_flow_integration", "enablemicrosoftflowintegration", "Show Power Automate on forms and sitemaps", AllowNull: true),
            // Wave 2A — Collaboration & Teams (8 live-verified organization columns)
            new("collaboration_experience_enabled", "iscollaborationexperienceenabled", "Show other people viewing the same form (co-presence)", AllowNull: true),
            new("presence_enabled", "ispresenceenabled", "Enable user presence indicators", AllowNull: true),
            new("allow_read_only_record_links", "issharinginorgallowed", "Allow read-only record links between users in the environment", AllowNull: true),
            new("teams_meetings_from_appointments", "appointmentwithteamsmeetingv2", "Let users add and join Teams meetings from appointments", AllowNull: true),
            new("auto_install_d365_app_for_teams", "isautoinstallappford365inteamsenabled", "Install Dynamics 365 app for Teams for organization users", AllowNull: true),
            new("teams_activity_feed_notifications", "isnotificationford365inteamsenabled", "Teams activity feed notifications for sharing events", AllowNull: true),
            new("ms_teams_enabled", "ismsteamsenabled", "Basic Microsoft Teams integration", AllowNull: true),
            new("ms_teams_collaboration_enabled", "ismsteamscollaborationenabled", "Enhanced Microsoft Teams collaboration", AllowNull: true),
            // Wave 2A — Map & Geospatial services (2 live-verified organization columns)
            new("geospatial_limited_enabled", "isbasicgeospatialintegrationenabled", "Map and address services (Limited)", AllowNull: true),
            new("geospatial_full_azure_maps_enabled", "isgeospatialazuremapsintegrationenabled", "Map and address services (Full — Azure Maps)", AllowNull: true,
                BehaviorHint: "Full geospatial features use Azure Maps and may require acceptance of third-party terms in Power Platform Admin Center."),
            // Wave 2A — Copilot Studio & AI governance (7 live-verified organization columns)
            new("power_apps_maker_bot_enabled", "powerappsmakerbotenabled", "Enable Copilot features for app makers", AllowNull: true),
            new("ai_prompts_enabled", "aipromptsenabled", "Enable AI prompts feature in Power Platform and Copilot Studio", AllowNull: true),
            new("block_copilot_studio_session_transcripts", "blockaccesstosessiontranscriptsforcopilotstudio", "Block agent owners/editors from viewing Copilot Studio session transcripts", AllowNull: true,
                BehaviorHint: "Inverted flag: true blocks access to session transcripts; false allows agent owners and editors to view them."),
            new("block_copilot_studio_transcript_recording", "blocktranscriptrecordingforcopilotstudio", "Block saving Copilot Studio conversation transcripts in Dataverse", AllowNull: true,
                BehaviorHint: "Inverted flag: true blocks recording transcripts in Dataverse; false allows saving transcripts."),
            new("copilot_studio_share_viva_insights", "enablecopilotstudiosharedatawithvivainsights", "Share Copilot Studio agent data with Viva Insights", AllowNull: true),
            new("copilot_studio_cross_geo_viva_insights", "enablecopilotstudiocrossgeosharedatawithvivainsights", "Allow cross-geo sharing of aggregated Viva Insights analytics", AllowNull: true),
            new("block_copilot_author_authentication", "blockcopilotauthorauthentication", "Block maker-provided credentials in Copilot Studio (enforce end-user credentials)", AllowNull: true,
                BehaviorHint: "When true, blocks maker-provided credentials and restricts agents to end-user credentials.")
        ];

        internal static bool IsDirectOrganizationSetting(string? target) =>
            !string.IsNullOrWhiteSpace(target) &&
            Settings.Any(item => string.Equals(item.Name, target.Trim(), StringComparison.OrdinalIgnoreCase));

        internal static Task<CallToolResult> ResetOverrideAsync(
            ConnectionBundle connection,
            string? target,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string>>? getWorkspaceFolder,
            CancellationToken cancellationToken) =>
            EnvSettingResetOverrideOperations.ResetOverrideAsync(connection, target, askUser, getWorkspaceFolder, cancellationToken);

        internal static CallToolResult Run(ConnectionBundle connection, string action, string? target,
            JsonElement? value, bool dryRun, CancellationToken cancellationToken) =>
            RunAsync(connection, action, target, value, dryRun, null, cancellationToken).GetAwaiter().GetResult();

        internal static async Task<CallToolResult> RunAsync(ConnectionBundle connection, string action, string? target,
            JsonElement? value, bool dryRun, Func<Task<string>>? getWorkspace, CancellationToken cancellationToken,
            string? filter = null, int maxRecords = 100,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
        {
            if (action == "list_definitions")
                return EnvironmentSettingDefinitions.ListDefinitions(connection, filter, maxRecords, cancellationToken);
            if (action == "reset_override")
                return await ResetOverrideAsync(connection, target, askUser, getWorkspace, cancellationToken).ConfigureAwait(false);

            var trimmedTarget = target?.Trim();
            if (string.Equals(trimmedTarget, "is_audit_enabled", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmedTarget, "is_user_access_audit_enabled", StringComparison.OrdinalIgnoreCase))
                return McpToolResults.Error(
                    $"Organization audit setting '{trimmedTarget}' moved to manage_admin(resource='audit').",
                    "Use manage_admin(resource='audit', action='status'|'set_org') instead.");
            if (action != "list" && (OrgDbSettings.IsRawTarget(trimmedTarget) || OrgDbSettings.FindCurated(trimmedTarget) != null))
                return await OrgDbSettings.RunAsync(connection, action, trimmedTarget, value, dryRun, getWorkspace, cancellationToken).ConfigureAwait(false);
            if (action != "list" && EnvironmentSettingDefinitions.IsSettingTarget(trimmedTarget))
                return await EnvironmentSettingDefinitions.RunAsync(connection, action, trimmedTarget, value, dryRun, getWorkspace, cancellationToken).ConfigureAwait(false);

            var setting = Settings.FirstOrDefault(item => string.Equals(item.Name, trimmedTarget, StringComparison.OrdinalIgnoreCase));
            if (action != "list" && setting == null)
                return McpToolResults.Error(string.IsNullOrWhiteSpace(target) ? "target is required for env_setting detail or set."
                        : $"Unsupported environment setting '{target.Trim()}'.",
                    "Call manage_admin(resource='env_setting', action='list') for curated settings or action='list_definitions' for setting definitions.");

            object? desired = null;
            if (action == "set" && !TryReadInput(setting!, value, out desired))
                return McpToolResults.Error($"payload.value for '{setting!.Name}' must be {setting.InputDescription}.");

            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var organizationId = ((WhoAmIResponse)orgService.Execute(new WhoAmIRequest())).OrganizationId;
                if (organizationId == Guid.Empty)
                    return McpToolResults.Error("Dataverse did not return an organization ID for this connection.");

                var columns = action == "list"
                    ? new ColumnSet(Settings.Select(item => item.Column).Append(OrgDbSettings.OrgDbColumn).ToArray())
                    : new ColumnSet(setting!.Column);
                if (action == "set" && setting!.RequiresEnabled is { } required)
                    columns.AddColumn(required.Column);

                var organization = action == "list"
                    ? RetrieveOrganizationForList(orgService, organizationId, columns)
                    : orgService.Retrieve("organization", organizationId, columns);
                if (action != "set")
                {
                    if (action == "list")
                    {
                        var trimmedFilter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
                        bool Matches(string? a, string? b, string? c = null) =>
                            trimmedFilter == null ||
                            (a?.IndexOf(trimmedFilter, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 ||
                            (b?.IndexOf(trimmedFilter, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0 ||
                            (c?.IndexOf(trimmedFilter, StringComparison.OrdinalIgnoreCase) ?? -1) >= 0;

                        var orgDbEntries = ParseOrgDbSafe(organization.GetAttributeValue<string>(OrgDbSettings.OrgDbColumn));
                        var allEntries = Settings
                            .Where(item => Matches(item.Name, item.Label, item.Column))
                            .Select(item => FormatSettingEntry(item, organization))
                            .Concat(OrgDbSettings.CuratedSettings
                                .Where(item => Matches(item.Name, item.Label, item.XmlKey))
                                .Select(item => OrgDbSettings.FormatCatalogEntry(item, orgDbEntries)))
                            .Concat(EnvironmentSettingDefinitions.GetCatalogEntries(trimmedFilter))
                            .ToArray();
                        return McpToolResults.Success($"Read {allEntries.Length} environment setting(s).", new
                        {
                            action,
                            status = "success",
                            organizationId,
                            env = connection.EnvFolderName,
                            filter = trimmedFilter,
                            settings = allEntries,
                            orgDbSettings = orgDbEntries
                        });
                    }

                    return McpToolResults.Success("Read 1 environment setting(s).", new
                    {
                        action,
                        status = "success",
                        organizationId,
                        env = connection.EnvFolderName,
                        settings = new[] { FormatSettingEntry(setting!, organization) }
                    }, setting!.BehaviorHint);
                }

                var change = setting!;
                var before = ReadValue(change, organization);
                object Details(string status, object? current = null, string? backupPath = null) => new
                {
                    action, status, organizationId, env = connection.EnvFolderName, name = change.Name,
                    previousValue = before, requestedValue = desired, currentValue = current, backupPath
                };
                if (before == null && !change.AllowNull)
                    return McpToolResults.Error($"Dataverse did not return a recognized value for '{change.Name}'.",
                        details: Details("value_unavailable"));
                if (desired is true && !PrerequisiteEnabled(change, organization))
                    return McpToolResults.Error($"Enable '{change.RequiresEnabled!.Name}' before enabling '{change.Name}'.",
                        details: Details("prerequisite_disabled", before));
                if (ValuesEqual(change, before, desired))
                    return McpToolResults.Success($"Environment setting '{change.Name}' already has the requested value.",
                        Details("no_changes", before), change.BehaviorHint);
                if (dryRun || connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun($"Would change '{change.Name}' from {JsonSerializer.Serialize(before)} to {JsonSerializer.Serialize(desired)} on '{connection.EnvFolderName}'.",
                        Details("not_executed", before));
                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                cancellationToken.ThrowIfCancellationRequested();
                var workspace = getWorkspace != null
                    ? await getWorkspace().ConfigureAwait(false)
                    : WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());
                var backupPath = WriteBackup(workspace, connection.EnvFolderName,
                    McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost),
                    organizationId, change, before, desired!);

                cancellationToken.ThrowIfCancellationRequested();
                var storedValue = ToStoredValue(change, desired!, organization);
                DataverseMutationExecutor.Update(connection.Context, orgService,
                    new Entity("organization", organizationId) { [change.Column] = storedValue });

                try
                {
                    var readback = orgService.Retrieve("organization", organizationId, columns);
                    var current = ReadValue(change, readback);
                    if (!ValuesEqual(change, current, desired) || (desired is true && !PrerequisiteEnabled(change, readback)))
                        return McpToolResults.Partial($"Dataverse accepted the update for '{change.Name}', but the requested setting could not be verified.",
                            Details("updated_readback_mismatch", current, backupPath));
                    return McpToolResults.Success($"Updated and verified environment setting '{change.Name}'.",
                        Details("updated", current, backupPath), change.BehaviorHint);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return McpToolResults.Partial($"Dataverse accepted the update for '{change.Name}', but reading it back failed: {ex.Message}",
                        Details("updated_readback_failed", backupPath: backupPath));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static Entity RetrieveOrganizationForList(IOrganizationService orgService, Guid organizationId, ColumnSet requestedColumns)
        {
            try
            {
                return orgService.Retrieve("organization", organizationId, requestedColumns);
            }
            catch (FaultException<OrganizationServiceFault> ex) when (ex.Detail?.ErrorCode == unchecked((int)0x80041103))
            {
                var metaResp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = "organization",
                    EntityFilters = EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                });
                var validAttrs = new HashSet<string>(
                    metaResp.EntityMetadata?.Attributes?.Select(a => a.LogicalName).Where(n => !string.IsNullOrEmpty(n)) ?? Array.Empty<string>(),
                    StringComparer.OrdinalIgnoreCase);
                var safeCols = requestedColumns.Columns.Where(validAttrs.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                return safeCols.Length > 0
                    ? orgService.Retrieve("organization", organizationId, new ColumnSet(safeCols))
                    : new Entity("organization", organizationId);
            }
        }

        private static Dictionary<string, string> ParseOrgDbSafe(string? rawXml)
        {
            try { return OrgDbSettings.ParseEntries(rawXml); }
            catch { return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); }
        }

        private static bool ValuesEqual(Setting setting, object? current, object? desired)
        {
            if ((setting.Type == SettingType.FreeString || (setting.Type == SettingType.StringChoice && setting.AllowNull)) &&
                string.IsNullOrEmpty(current as string) && string.IsNullOrEmpty(desired as string))
                return true;
            return Equals(current, desired);
        }

        private static object FormatSettingEntry(Setting item, Entity organization)
        {
            var currentValue = ReadValue(item, organization);
            return new
            {
                name = item.Name,
                label = item.Label,
                type = item.PublicType,
                value = currentValue,
                valueLabel = ReadValueLabel(item, currentValue),
                allowedValues = item.Choices?.Select(choice => choice.Name).ToArray() ?? item.AllowedStrings,
                options = item.IntegerChoices?.Select(choice => new { value = choice.Value, label = choice.Label }).ToArray(),
                min = item.Min,
                max = item.Max,
                unit = item.Unit,
                requiresEnabled = item.RequiresEnabled?.Name
            };
        }

        private static string? ReadValueLabel(Setting setting, object? currentValue) =>
            (setting.Type, currentValue) switch
            {
                (SettingType.IntegerChoice, int code) => setting.IntegerChoices!.FirstOrDefault(c => c.Value == code)?.Label,
                (SettingType.LocaleId, int lcid) when RegionalSettingValidation.TryValidateLocaleId(lcid, out var culture) => $"{culture!.Name} ({culture.EnglishName})",
                _ => null
            };

        internal static async Task<CallToolResult> UndoAsync(
            ConnectionBundle connection,
            string? backupPathInput,
            Func<Task<string>>? getWorkspace,
            CancellationToken cancellationToken)
        {
            var orgService = connection.OrgService;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var workspace = getWorkspace != null
                    ? await getWorkspace().ConfigureAwait(false)
                    : WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());

                var currentHost = McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost);
                var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                    backupPathInput,
                    workspace,
                    expectedResource: "env_setting",
                    currentEnvironmentHost: currentHost);
                if (loadError != null || loaded == null)
                    return loadError!;

                var data = loaded.Envelope.Data;
                var source = McpUndoPipeline.GetString(data, "source") ?? "organization";
                if (string.Equals(source, "orgdborgsettings", StringComparison.OrdinalIgnoreCase))
                    return OrgDbSettings.Undo(connection, loaded, cancellationToken);
                if (string.Equals(source, "settingdefinition", StringComparison.OrdinalIgnoreCase))
                    return EnvironmentSettingDefinitions.Undo(connection, loaded, cancellationToken);
                if (string.Equals(source, "form_fill_assistance", StringComparison.OrdinalIgnoreCase))
                    return EnvironmentSettingDefinitions.UndoFormFillAssistance(connection, loaded, cancellationToken);

                var settingName = McpUndoPipeline.GetString(data, "settingName");
                if (string.IsNullOrWhiteSpace(settingName))
                    return McpToolResults.Error("env_setting backup is missing 'settingName'.");

                var setting = Settings.FirstOrDefault(s => string.Equals(s.Name, settingName, StringComparison.OrdinalIgnoreCase));
                if (setting == null)
                    return McpToolResults.Error($"Unknown organization setting '{settingName}' in backup.");

                var hasPrev = McpUndoPipeline.TryGetPropertyIgnoreCase(data, "previousValue", out var prevEl);
                object? desired = null;
                if (hasPrev && prevEl.ValueKind != JsonValueKind.Null && prevEl.ValueKind != JsonValueKind.Undefined)
                {
                    if (!TryReadInput(setting, prevEl, out desired))
                        return McpToolResults.Error($"Backup previousValue for '{setting.Name}' must be {setting.InputDescription}.");
                }

                if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                    return McpToolResults.DryRun(
                        $"Would UNDO environment setting '{setting.Name}' back to {JsonSerializer.Serialize(desired)} from '{loaded.ResolvedPath}'.",
                        new { action = "undo", status = "not_executed", name = setting.Name, restoredValue = desired, backupPath = loaded.ResolvedPath });

                if (RoleGateHelper.EnsureSystemAdministrator(orgService) is { } gate)
                    return gate;

                cancellationToken.ThrowIfCancellationRequested();
                var organizationId = ((WhoAmIResponse)orgService.Execute(new WhoAmIRequest())).OrganizationId;
                if (organizationId == Guid.Empty)
                    return McpToolResults.Error("Dataverse did not return an organization ID for this connection.");
                var organization = orgService.Retrieve("organization", organizationId, new ColumnSet(setting.Column));
                var storedValue = desired == null ? null : ToStoredValue(setting, desired, organization);
                DataverseMutationExecutor.Update(connection.Context, orgService,
                    new Entity("organization", organizationId) { [setting.Column] = storedValue });

                return McpToolResults.Success(
                    $"Undid environment setting '{setting.Name}' — restored to {JsonSerializer.Serialize(desired)} from '{loaded.ResolvedPath}'.",
                    new { action = "undo", status = "undone", organizationId, name = setting.Name, restoredValue = desired, backupPath = loaded.ResolvedPath });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static string WriteBackup(string workspace, string envFolder, string? environmentHost,
            Guid organizationId, Setting change, object? previousValue, object requestedValue)
        {
            return McpUndoPipeline.SaveEnvelopeBackup(
                workspaceFolder: workspace,
                envFolder: envFolder,
                environmentHost: environmentHost,
                tool: "manage_admin",
                resource: "env_setting",
                action: "set",
                objectId: organizationId,
                objectName: change.Name,
                undoSupported: true,
                suffixWithExt: $"{change.Name}.json",
                data: new
                {
                    source = "organization",
                    organizationId,
                    env = envFolder,
                    settingName = change.Name,
                    columnName = change.Column,
                    previousValue,
                    requestedValue
                });
        }

        private static object ToStoredValue(Setting change, object desired, Entity organization) =>
            change.Type switch
            {
                SettingType.Choice => new OptionSetValue(change.Choices!.Single(option => option.Name == (string)desired).Value),
                SettingType.IntegerChoice => organization.Attributes.TryGetValue(change.Column, out var rawBefore) && rawBefore is int
                    ? desired
                    : new OptionSetValue((int)desired),
                _ => desired
            };

        private static bool PrerequisiteEnabled(Setting setting, Entity organization) =>
            setting.RequiresEnabled == null || organization.GetAttributeValue<bool?>(setting.RequiresEnabled.Column) == true;

        private static object? ReadValue(Setting setting, Entity organization) =>
            (setting.Type, organization.Attributes.TryGetValue(setting.Column, out var value) ? value : null) switch
            {
                (SettingType.Boolean, bool flag) => flag,
                (SettingType.Integer, int number) => number,
                (SettingType.LocaleId, int lcid) => lcid,
                (SettingType.StringChoice, string text) when !string.IsNullOrEmpty(text) || setting.AllowNull => text,
                (SettingType.FreeString, string text) => text,
                (SettingType.Choice, OptionSetValue option) => setting.Choices!.FirstOrDefault(choice => choice.Value == option.Value)?.Name,
                (SettingType.IntegerChoice, OptionSetValue option) => setting.IntegerChoices!.Any(choice => choice.Value == option.Value) ? option.Value : null,
                (SettingType.IntegerChoice, int number) => setting.IntegerChoices!.Any(choice => choice.Value == number) ? number : null,
                _ => null
            };

        private static bool TryReadInput(Setting setting, JsonElement? input, out object? value)
        {
            value = (setting.Type, input) switch
            {
                (SettingType.Boolean, { ValueKind: JsonValueKind.True or JsonValueKind.False } flag) => flag.GetBoolean(),
                (SettingType.Integer, { ValueKind: JsonValueKind.Number } number) when number.TryGetInt32(out var integer) &&
                    integer >= setting.Min && integer <= setting.Max => integer,
                (SettingType.LocaleId, { ValueKind: JsonValueKind.Number } number) when number.TryGetInt32(out var lcid) &&
                    RegionalSettingValidation.TryValidateLocaleId(lcid, out _) => lcid,
                (SettingType.Choice, { ValueKind: JsonValueKind.String } choice) => setting.Choices!
                    .FirstOrDefault(option => string.Equals(option.Name, choice.GetString()?.Trim(), StringComparison.OrdinalIgnoreCase))?.Name,
                (SettingType.StringChoice, { ValueKind: JsonValueKind.String } text) => setting.AllowedStrings!
                    .FirstOrDefault(allowed => string.Equals(allowed, text.GetString(), StringComparison.Ordinal)),
                (SettingType.FreeString, { ValueKind: JsonValueKind.String } text) => ValidateFreeString(setting, text.GetString()),
                (SettingType.IntegerChoice, { ValueKind: JsonValueKind.Number } number) when number.TryGetInt32(out var integer) &&
                    setting.IntegerChoices!.Any(choice => choice.Value == integer) => integer,
                _ => null
            };
            return value != null;
        }

        private static string? ValidateFreeString(Setting setting, string? raw)
        {
            if (raw == null) return null;
            var trimmed = raw.Trim();
            if (setting.Max.HasValue && trimmed.Length > setting.Max.Value)
                return null;
            if (setting.UrlOnly && trimmed.Length > 0 &&
                (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
                 (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
                return null;
            return trimmed;
        }

        private enum SettingType { Boolean, Choice, Integer, StringChoice, LocaleId, IntegerChoice, FreeString }

        private sealed record Choice(string Name, int Value);

        private sealed record IntegerChoice(int Value, string Label);

        private sealed record Setting(string Name, string Column, string Label, SettingType Type = SettingType.Boolean,
            Choice[]? Choices = null, string[]? AllowedStrings = null, IntegerChoice[]? IntegerChoices = null,
            int? Min = null, int? Max = null, string? Unit = null, Setting? RequiresEnabled = null,
            string? BehaviorHint = null, bool AllowNull = false, bool UrlOnly = false)
        {
            internal string PublicType => Type switch
            {
                SettingType.Boolean => "boolean",
                SettingType.Choice => "choice",
                SettingType.StringChoice or SettingType.FreeString => "string",
                _ => "integer"
            };

            internal string InputDescription => Type switch
            {
                SettingType.Boolean => "a JSON Boolean (true or false)",
                SettingType.Choice => $"one of {string.Join(", ", Choices!.Select(option => $"'{option.Name}'"))}",
                SettingType.StringChoice => $"one of {string.Join(", ", AllowedStrings!.Select(option => $"'{option}'"))} (case-sensitive)",
                SettingType.FreeString when UrlOnly => $"a valid http/https URL (max {Max} chars) or empty string \"\" to clear",
                SettingType.FreeString => $"a JSON string (max {Max} chars; empty string \"\" to clear)",
                SettingType.LocaleId => "a valid positive Windows LCID integer (e.g., 1033, 1066, 2057)",
                SettingType.IntegerChoice => $"an integer from {Min} to {Max} ({string.Join(", ", IntegerChoices!.Select(option => $"{option.Value} = {option.Label}"))})",
                _ => $"an integer from {Min} to {Max} {Unit}".TrimEnd()
            };
        }
    }
}
