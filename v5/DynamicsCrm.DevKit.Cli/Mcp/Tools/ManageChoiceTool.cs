using Microsoft.Crm.Sdk.Messages;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;

using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageChoiceTool : McpToolBase
    {
        private const string OptionSetNameDescription = "Required for detail/update/delete (name or display name, case-insensitive). Optional for create. Sent to Dataverse with the supplied casing after trimming. Auto-derived when omitted.";

        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal Func<ModelContextProtocol.Protocol.ElicitRequestParams, System.Threading.CancellationToken, System.Threading.Tasks.Task<ModelContextProtocol.Protocol.ElicitResult>> AskUser { get; set; }
        internal string EnvironmentLabel { get; set; }
        internal string EnvironmentHost { get; set; }
        internal string WorkspaceFolder { get; set; }

        public ManageChoiceTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageChoiceTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage GLOBAL option sets (choices). Actions: 'list', 'detail' (read-only) | 'create', 'update', 'delete' (mutations). For local picklists → manage_schema(resource='column'). solution_name is REQUIRED for create and label-only add_options — ask the user if missing, never guess. If needsWait=true, wait pollAfterSeconds before detail.\n\n" +
            "Dataverse can store a global choice Name in lowercase even if the requested name uses mixed case. Create and detail report the Dataverse Name as schemaName and its lowercase form as logicalName.\n\n" +
            "WHEN TO USE:\n" +
            "- Create a global choice with options, or update options (add/rename/remove/recolor), display name, description\n" +
            "- Inspect a global choice before binding it to a column\n\n" +
            "RELATED TOOLS:\n" +
            "- manage_schema(resource='column') → local picklists; bind a global choice to a column\n" +
            "- inspect_metadata(resource='tables') → see which columns use a choice\n" +
            "- manage_admin(resource='publish') → batch publish after multiple metadata changes")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("'list', 'detail', 'create', 'update', 'delete'.")] string action = "",
            [Description(OptionSetNameDescription)] string optionset_name = "",
            [Description("Required: create. Optional: update (rename). For list, prefer filter=.")] string display_name = "",
            [Description("'list' only. Contains filter on logical+display name.")] string filter = "",
            [Description("Optional: create/update. Localized description.")] string description = "",
            [Description("'create' only. 'Draft;Confirmed' (auto-value) or 'value:label'. solution_name required.")] string options = "",
            [Description("'update' only. 'NewLabel' (needs solution_name) or 'value:label'. Existing labels skipped.")] string add_options = "",
            [Description("'update' only. 'OldLabel:NewLabel;...' pairs.")] string update_options = "",
            [Description("'update' only. 'Label1,Label2'. IRREVERSIBLE.")] string remove_options = "",
            [Description("Required: create + label-only add_options. Solution unique/display name.")] string solution_name = "",
            [Description("Optional: create/update. 'Label:#RRGGBB;...' or 'value:#RRGGBB;...'.")] string option_colors = "",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageChoiceTool(conn.OrgService, conn.Options, conn.Context) { EnvironmentLabel = conn.EnvFolderName };
                return worker.manage_choice_async(action, optionset_name, display_name, filter, description, options, add_options, update_options, remove_options, solution_name, option_colors, cancellationToken);
            }, cancellationToken);
        }

        public CallToolResult manage_choice(
            [Description("'list', 'detail', 'create', 'update', 'delete'.")] string action = "",
            [Description(OptionSetNameDescription)] string optionset_name = "",
            [Description("Required: create. Optional: update (rename). For list, prefer filter=.")] string display_name = "",
            [Description("'list' only. Contains filter on logical+display name.")] string filter = "",
            [Description("Optional: create/update. Localized description.")] string description = "",
            [Description("'create' only. 'Draft;Confirmed' (auto-value) or 'value:label'. solution_name required.")] string options = "",
            [Description("'update' only. 'NewLabel' (needs solution_name) or 'value:label'. Existing labels skipped.")] string add_options = "",
            [Description("'update' only. 'OldLabel:NewLabel;...' pairs.")] string update_options = "",
            [Description("'update' only. 'Label1,Label2'. IRREVERSIBLE.")] string remove_options = "",
            [Description("Required: create + label-only add_options. Solution unique/display name.")] string solution_name = "",
            [Description("Optional: create/update. 'Label:#RRGGBB;...' or 'value:#RRGGBB;...'.")] string option_colors = "") =>
            manage_choice_async(action, optionset_name, display_name, filter, description, options, add_options, update_options, remove_options, solution_name, option_colors).GetAwaiter().GetResult();

        public async Task<CallToolResult> manage_choice_async(
            string action = "",
            string optionset_name = "",
            string display_name = "",
            string filter = "",
            string description = "",
            string options = "",
            string add_options = "",
            string update_options = "",
            string remove_options = "",
            string solution_name = "",
            string option_colors = "",
            CancellationToken cancellationToken = default,
            string backup_path = "",
            string option_descriptions = "")
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", "Valid values: 'list', 'detail', 'create', 'update', 'delete', 'undo', 'update_option_descriptions'.");

                var normalizedAction = action.Trim().ToLowerInvariant();

                return normalizedAction switch
                {
                    "list" => HandleList(!string.IsNullOrWhiteSpace(filter) ? filter : display_name),
                    "detail" => HandleDetail(optionset_name),
                    "create" => HandleCreate(optionset_name, display_name, description, options, solution_name, option_colors),
                    "update" => await HandleUpdateSafeAsync(optionset_name, display_name, description, add_options, update_options, remove_options, solution_name, option_colors, option_descriptions, cancellationToken).ConfigureAwait(false),
                    "update_option_descriptions" => HandleUpdateOptionDescriptions(optionset_name, solution_name, option_descriptions, cancellationToken),
                    "delete" => await HandleDeleteAsync(optionset_name, cancellationToken).ConfigureAwait(false),
                    "undo" => HandleUndo(backup_path, solution_name),
                    _ => Error($"Invalid action '{action}'.", "Valid values: 'list', 'detail', 'create', 'update', 'delete', 'undo', 'update_option_descriptions'.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleUpdateOptionDescriptions(
            string optionsetName,
            string solutionName,
            string optionDescriptions,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(optionsetName))
                return Error("optionset_name is required for 'update_option_descriptions'.",
                    "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            if (string.IsNullOrWhiteSpace(optionDescriptions))
                return Error("option_descriptions is required for 'update_option_descriptions'.",
                    "Pass option_descriptions as a non-empty JSON array of { value: int, description: string, lcid?: int }.");

            var (items, parseError) = ChoiceExtendedOperations.ParseOptionDescriptionUpdatesJson(optionDescriptions);
            if (parseError != null || items == null || items.Count == 0)
                return Error(parseError ?? "option_descriptions must be a non-empty JSON array.",
                    "Pass option_descriptions as a non-empty JSON array of { value: int, description: string, lcid?: int }.");

            return ChoiceExtendedOperations.ExecuteUpdateOptionDescriptions(
                _orgService,
                _options,
                _context,
                optionsetName,
                solutionName,
                items,
                cancellationToken);
        }

        #region Action Handlers

        private CallToolResult HandleList(string filter = "")
        {
            var response = (RetrieveAllOptionSetsResponse)_orgService.Execute(new RetrieveAllOptionSetsRequest());
            var all = response.OptionSetMetadata.OrderBy(x => x.Name).ToList();
            var sorted = string.IsNullOrWhiteSpace(filter)
                ? all
                : all.Where(os =>
                    (os.Name?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true) ||
                    (os.DisplayName?.UserLocalizedLabel?.Label?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true))
                  .ToList();
            var items = sorted.Select(os => new ChoiceListItem
            {
                Name = os.Name,
                DisplayName = os.DisplayName?.UserLocalizedLabel?.Label ?? "",
                Type = os.OptionSetType?.ToString() ?? "",
                IsGlobal = os.IsGlobal == true
            }).ToList();
            const int offloadThreshold = 100;
            const int previewCount = 50;
            if (items.Count > offloadThreshold)
            {
                var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(null, "default", "choices");
                var fullJson = System.Text.Json.JsonSerializer.Serialize(new { action = "list", totalCount = items.Count, items }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                var filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, Guid.NewGuid(), "choices.json", fullJson);
                var preview = items.Take(previewCount).ToList();
                var offloadSummary = string.IsNullOrWhiteSpace(filter)
                    ? $"{items.Count} global option set(s) (full list written to '{filePath}', showing first {preview.Count} inline)."
                    : $"{items.Count} global option set(s) matching '{filter}' (full list written to '{filePath}', showing first {preview.Count} inline).";
                return Success(offloadSummary, new ManageChoiceResult
                {
                    Action = "list",
                    TotalCount = items.Count,
                    Items = preview,
                    FilePath = filePath,
                    Status = "ok"
                }, hint: McpFileOffloadHint.InspectFile(filePath));
            }

            var summary = string.IsNullOrWhiteSpace(filter)
                ? $"{items.Count} global option set(s)."
                : $"{items.Count} global option set(s) matching '{filter}'.";
            return Success(summary, new ManageChoiceResult
            {
                Action = "list",
                TotalCount = items.Count,
                Items = items.Count > 0 ? items : null,
                Status = "ok"
            });
        }

        private async Task<CallToolResult> HandleUpdateSafeAsync(string optionsetName, string displayName, string description,
            string addOptions, string updateOptions, string removeOptionValues, string solutionName, string optionColors,
            string optionDescriptions, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(optionsetName))
                return Error("optionset_name is required for 'update'.",
                    "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            if (!string.IsNullOrWhiteSpace(removeOptionValues) && ParseLabelList(removeOptionValues) == null)
                return Error("Invalid remove_options format.",
                    "Expected comma-separated label names (e.g., 'Draft,Cancelled').");

            if (!string.IsNullOrWhiteSpace(addOptions) && string.IsNullOrWhiteSpace(solutionName) && ParseOptions(addOptions) == null)
                return Error("Invalid add_options format.",
                    "Use label-only 'NewLabel' (requires solution_name) e.g. 'Pending;Archived', or explicit 'value:label' pairs.");

            if (string.IsNullOrWhiteSpace(displayName) && string.IsNullOrWhiteSpace(description) &&
                string.IsNullOrWhiteSpace(addOptions) && string.IsNullOrWhiteSpace(updateOptions) &&
                string.IsNullOrWhiteSpace(removeOptionValues) && string.IsNullOrWhiteSpace(optionColors) &&
                string.IsNullOrWhiteSpace(optionDescriptions))
                return Error("No changes specified.",
                    "Provide at least one of: display_name, description, add_options, update_options, remove_options, option_colors, option_descriptions.");

            var (parsedOptionDescriptions, optionDescParseError) = ChoiceExtendedOperations.ParseOptionDescriptionUpdatesJson(optionDescriptions);
            if (optionDescParseError != null)
                return Error(optionDescParseError,
                    "Pass option_descriptions as a JSON array of { value: int, description: string, lcid?: int }.");

            var resolved = DisplayNameFirstResolver.ResolveGlobalOptionSet(_orgService, optionsetName, "manage_schema(resource='choice')");
            if (!resolved.IsSuccess)
                return Error(resolved.Error.Split("\r\n")[0], "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            var name = resolved.Value.Name;
            var existingMeta = RetrieveOptionSetMetadata(name);
            if (existingMeta == null)
                return Error($"Global option set '{name}' not found.",
                    "Use action='create' to create it, or action='list' to see all available option sets.");

            var hasDisplayName = !string.IsNullOrWhiteSpace(displayName);
            var hasDescription = !string.IsNullOrWhiteSpace(description);
            var hasColors = !string.IsNullOrWhiteSpace(optionColors);
            var hasOptionDescriptions = parsedOptionDescriptions != null && parsedOptionDescriptions.Count > 0;

            var addStartValue = 0;
            if (!string.IsNullOrWhiteSpace(addOptions) && !string.IsNullOrWhiteSpace(solutionName))
            {
                var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName);
                if (!solResult.IsSuccess)
                    return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                var maxExisting = existingMeta.Options != null && existingMeta.Options.Count > 0
                    ? existingMeta.Options.Max(o => o.Value ?? 0)
                    : solResult.OptionValuePrefix * 10000 - 1;
                addStartValue = maxExisting + 1;
            }

            var parsedAddRequest = !string.IsNullOrWhiteSpace(addOptions) && !string.IsNullOrWhiteSpace(solutionName)
                ? ParseOptionsWithAutoValue(addOptions, addStartValue)
                : ParseOptions(addOptions);
            var (parsedUpdateEntries, updateParseError) = ParseUpdateOptionEntries(updateOptions);
            var parsedRemoveLabels = ParseLabelList(removeOptionValues);

            if (!string.IsNullOrWhiteSpace(addOptions) && parsedAddRequest == null)
                return Error("Invalid add_options format.",
                    "Use label-only 'NewLabel' (requires solution_name) e.g. 'Pending;Archived', or explicit 'value:label' pairs.");
            if (!string.IsNullOrWhiteSpace(updateOptions) && (updateParseError != null || parsedUpdateEntries == null))
                return Error(updateParseError ?? "Invalid update_options format.",
                    "Expected 'OldLabel:NewLabel;...', 'value:NewLabel;...', or JSON array [{\"value\": 20, \"label\": \"B\", \"lcid\": 1033}].");
            if (!string.IsNullOrWhiteSpace(removeOptionValues) && parsedRemoveLabels == null)
                return Error("Invalid remove_options format.",
                    "Expected comma-separated label names (e.g., 'Draft,Cancelled').");

            var hasAddRequest = parsedAddRequest != null && parsedAddRequest.Count > 0;
            var hasUpdate = parsedUpdateEntries != null && parsedUpdateEntries.Count > 0;
            var hasRemove = parsedRemoveLabels != null && parsedRemoveLabels.Count > 0;
            if (!hasDisplayName && !hasDescription && !hasAddRequest && !hasUpdate && !hasRemove && !hasColors && !hasOptionDescriptions)
                return Error("No changes specified.",
                    "Provide at least one of: display_name, description, add_options, update_options, remove_options, option_colors, option_descriptions.");

            var optionsToInsert = new List<(int value, string label)>();
            var optionsAlreadyExisted = new List<(int value, string label)>();
            if (hasAddRequest)
            {
                foreach (var opt in parsedAddRequest)
                {
                    var existingByLabel = FindOptionByLabel(existingMeta, opt.label);
                    if (existingByLabel?.Value != null)
                    {
                        optionsAlreadyExisted.Add((existingByLabel.Value.Value, opt.label));
                        continue;
                    }
                    if (existingMeta.Options.Any(o => o.Value == opt.value))
                        return Error($"Option value '{opt.value}' already exists in '{name}'.",
                            "Use a different explicit value or omit the value so it can be auto-assigned.");
                    optionsToInsert.Add(opt);
                }
            }

            var rawBaseLcid = (hasDisplayName || hasDescription || hasAddRequest || hasUpdate || hasOptionDescriptions)
                ? McpHelper.GetBaseLanguageCode(_orgService)
                : 1033;
            var baseLcid = rawBaseLcid > 0 ? rawBaseLcid : 1033;

            var parsedUpdate = new List<(int value, string newLabel, int lcid, string displayFrom)>();
            var seenUpdateKeys = new HashSet<(int value, int lcid)>();
            if (hasUpdate)
            {
                foreach (var entry in parsedUpdateEntries)
                {
                    var effectiveLcid = entry.Lcid ?? baseLcid;
                    int resolvedValue;
                    string displayFrom;

                    if (entry.ExplicitValue.HasValue)
                    {
                        var byValue = existingMeta.Options?.FirstOrDefault(o => o.Value == entry.ExplicitValue.Value);
                        if (byValue?.Value == null)
                            return Error($"Option value '{entry.ExplicitValue.Value}' not found in '{name}'.",
                                "Use action='detail' to see existing option labels and integer values.");
                        resolvedValue = byValue.Value.Value;
                        displayFrom = resolvedValue.ToString();
                    }
                    else if (int.TryParse(entry.Key, out var numericKey) &&
                             existingMeta.Options?.Any(o => o.Value == numericKey) == true)
                    {
                        resolvedValue = numericKey;
                        displayFrom = numericKey.ToString();
                    }
                    else
                    {
                        var matches = FindOptionsByLabel(existingMeta, entry.Key);
                        if (matches.Count == 0)
                            return Error($"Option label '{entry.Key}' not found in '{name}'.",
                                "Use action='detail' to see existing option labels.");
                        if (matches.Count > 1)
                            return Error(
                                $"Ambiguous option label '{entry.Key}' matches {matches.Count} options in '{name}' (values: {string.Join(", ", matches.Select(m => m.Value))}).",
                                "Specify the integer option value instead (e.g., '20:NewLabel' or '[{\"value\":20,\"label\":\"NewLabel\"}]').");
                        resolvedValue = matches[0].Value.Value;
                        displayFrom = entry.Key;
                    }

                    if (!seenUpdateKeys.Add((resolvedValue, effectiveLcid)))
                        return Error($"Duplicate update_options entry for option value '{resolvedValue}' and LCID '{effectiveLcid}'.",
                            "Specify each (value, lcid) pair at most once.");

                    parsedUpdate.Add((resolvedValue, entry.NewLabel, effectiveLcid, displayFrom));
                }
            }

            var parsedRemove = new List<int>();
            if (hasRemove)
            {
                foreach (var label in parsedRemoveLabels)
                {
                    var match = FindOptionByLabel(existingMeta, label);
                    var isNumericToken = false;
                    if (match?.Value == null && int.TryParse(label, out var numericValue))
                    {
                        isNumericToken = true;
                        match = existingMeta.Options?.FirstOrDefault(o => o.Value == numericValue);
                    }
                    if (match?.Value == null)
                        return Error(
                            isNumericToken
                                ? $"Option value '{label}' not found in '{name}'."
                                : $"Option label '{label}' not found in '{name}'.",
                            "Use action='detail' to see existing option labels and integer values.");
                    if (match.IsManaged == true)
                        return Error($"Option label '{label}' ({match.Value.Value}) in global choice '{name}' is managed (IsManaged=true) and cannot be removed.");
                    parsedRemove.Add(match.Value.Value);
                }
            }

            var projected = BuildProjectedOptions(
                existingMeta,
                parsedRemove,
                parsedUpdate.Select(u => (u.value, u.newLabel)).ToList(),
                optionsToInsert);

            var resolvedOptionDescriptions = new List<(ChoiceExtendedOperations.OptionDescriptionUpdateItem Item, int Lcid)>();
            if (hasOptionDescriptions)
            {
                var projectedValues = new HashSet<int>(projected.Select(p => p.value));
                var seenDescKeys = new HashSet<(int Value, int Lcid)>();
                foreach (var descItem in parsedOptionDescriptions)
                {
                    if (!projectedValues.Contains(descItem.Value))
                    {
                        var validList = string.Join(", ", projectedValues.OrderBy(v => v));
                        return Error($"Option value '{descItem.Value}' not found in '{name}'.",
                            $"Existing option values: {validList}.");
                    }
                    var effectiveLcid = descItem.Lcid ?? baseLcid;
                    if (!seenDescKeys.Add((descItem.Value, effectiveLcid)))
                        return Error($"Duplicate option_descriptions entry for option value '{descItem.Value}' and LCID '{effectiveLcid}'.",
                            "Specify each (value, lcid) pair at most once.");
                    resolvedOptionDescriptions.Add((descItem, effectiveLcid));
                }
            }

            Dictionary<string, string> colorMap;
            if (hasColors)
            {
                var (colorRaw, colorParseError, colorParseHint) = ParseOptionColors(optionColors);
                if (colorParseError != null)
                    return Error(colorParseError, colorParseHint);
                var (resolvedColors, resolveError, resolveHint) = ResolveOptionColors(projected, colorRaw, name);
                if (resolveError != null)
                    return Error(resolveError, resolveHint);
                colorMap = resolvedColors;
            }
            else
            {
                colorMap = new Dictionary<string, string>();
            }

            if (_options.DryRun || _context.MutationsBlocked)
            {
                var parts = new List<string>();
                if (hasDisplayName) parts.Add("displayName");
                if (hasDescription) parts.Add("description");
                if (optionsToInsert.Count > 0) parts.Add($"add {optionsToInsert.Count} option(s)");
                if (optionsAlreadyExisted.Count > 0) parts.Add($"{optionsAlreadyExisted.Count} option(s) already exist");
                if (hasUpdate) parts.Add($"update {parsedUpdate.Count} label(s)");
                if (hasRemove) parts.Add($"remove {parsedRemove.Count} option(s)");
                if (hasColors) parts.Add("colors");
                if (hasOptionDescriptions) parts.Add($"update {resolvedOptionDescriptions.Count} option description(s)");
                return DryRun($"Would UPDATE global option set '{name}': {string.Join(", ", parts)}.", new ManageChoiceResult
                {
                    Action = "update",
                    OptionSetName = name,
                    DisplayName = hasDisplayName ? displayName.Trim() : null,
                    Description = hasDescription ? description.Trim() : null,
                    SolutionName = string.IsNullOrWhiteSpace(solutionName) ? null : solutionName.Trim(),
                    Status = "not_executed",
                    OptionsAdded = optionsToInsert.Count > 0 ? optionsToInsert.Select(x => x.label).ToList() : null,
                    OptionsAlreadyExisted = optionsAlreadyExisted.Count > 0 ? optionsAlreadyExisted.Select(x => x.label).ToList() : null,
                    OptionsRenamed = parsedUpdate.Count > 0 ? parsedUpdate.Select(x => x.newLabel).ToList() : null,
                    OptionsRemoved = parsedRemoveLabels?.Count > 0 ? parsedRemoveLabels.ToList() : null,
                    OptionsColored = colorMap.Count > 0 ? colorMap.Keys.ToList() : null,
                    Published = false
                });
            }

            string removeOptionsBackupPath = null;
            if (hasRemove)
            {
                var envName = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
                var removeBlocked = await InteractiveConfirmation.ConfirmAsync(
                    AskUser, _context.ElicitationPolicy,
                    $"Remove {parsedRemove.Count} option(s) ({string.Join(", ", parsedRemove)}) from global choice \"{name}\" in {envName}?\n" +
                    "Affects all tables using this choice. Backup saved automatically.",
                    "confirmRemoveChoiceOptions",
                    "Yes, remove options",
                    $"Removing option values from global choice '{name}'",
                    cancelledResult: new ManageChoiceResult { Action = "update", OptionSetName = name, Status = "not_confirmed", Published = false },
                    treatFalseAsDeclined: true,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (removeBlocked != null) return removeBlocked;
                cancellationToken.ThrowIfCancellationRequested();

                removeOptionsBackupPath = McpDeletePipeline.SaveJsonBackup(
                    WorkspaceFolder,
                    EnvironmentLabel,
                    McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost),
                    tool: "manage_schema",
                    resourceFolder: "choice",
                    action: "remove_options",
                    objectId: existingMeta.MetadataId ?? Guid.NewGuid(),
                    objectName: name,
                    undoSupported: true,
                    suffixWithExt: "remove-options.choice.json",
                    snapshot: new
                    {
                        backedUpAtUtc = DateTime.UtcNow,
                        optionSetName = name,
                        removedOptions = parsedRemove.Select(v =>
                        {
                            var opt = existingMeta.Options?.FirstOrDefault(o => o.Value == v);
                            return new
                            {
                                value = v,
                                label = opt?.Label?.UserLocalizedLabel?.Label,
                                color = opt?.Color
                            };
                        }).ToArray()
                    });
            }

            var metadataMutated = false;
            var coloredSummary = new List<string>();
            var colorAppliedValues = new HashSet<int>();

            if (hasDisplayName || hasDescription)
            {
                var updateMeta = new OptionSetMetadata { Name = name, IsGlobal = true };
                if (hasDisplayName)
                    updateMeta.DisplayName = new Label(displayName.Trim(), baseLcid);
                if (hasDescription)
                    updateMeta.Description = new Label(description.Trim(), baseLcid);
                DataverseMutationExecutor.Execute(_context, _orgService, new UpdateOptionSetRequest { OptionSet = updateMeta });
                metadataMutated = true;
            }

            foreach (var value in parsedRemove)
            {
                var deleteReq = InitializeRequest(new DeleteOptionValueRequest());
                deleteReq.OptionSetName = name;
                deleteReq.Value = value;
                DataverseMutationExecutor.Execute(_context, _orgService, deleteReq);
                metadataMutated = true;
            }

            foreach (var (value, label) in optionsToInsert)
            {
                var insertReq = InitializeRequest(new InsertOptionValueRequest());
                insertReq.OptionSetName = name;
                insertReq.Value = value;
                insertReq.Label = new Label(label, baseLcid);
                if (colorMap.TryGetValue(value.ToString(), out var insertColor))
                {
                    SetRequestParameter(insertReq, "Color", insertColor);
                    colorAppliedValues.Add(value);
                    coloredSummary.Add($"{value}:{label}:{insertColor}");
                }
                DataverseMutationExecutor.Execute(_context, _orgService, insertReq);
                metadataMutated = true;
            }

            foreach (var (value, newLabel, lcid, _) in parsedUpdate)
            {
                var updateReq = InitializeRequest(new UpdateOptionValueRequest());
                updateReq.OptionSetName = name;
                updateReq.Value = value;
                updateReq.Label = new Label(newLabel, lcid);
                updateReq.MergeLabels = true;
                if (colorMap.TryGetValue(value.ToString(), out var updateColor) && !ColorEquals(GetOptionColor(existingMeta, value), updateColor))
                {
                    SetRequestParameter(updateReq, "Color", updateColor);
                    colorAppliedValues.Add(value);
                    coloredSummary.Add($"{value}:{newLabel}:{updateColor}");
                }
                DataverseMutationExecutor.Execute(_context, _orgService, updateReq);
                metadataMutated = true;
            }

            foreach (var (descItem, lcid) in resolvedOptionDescriptions)
            {
                var descReq = InitializeRequest(new UpdateOptionValueRequest());
                descReq.OptionSetName = name;
                descReq.Value = descItem.Value;
                descReq.Description = new Label(descItem.Description, lcid);
                descReq.MergeLabels = true;
                DataverseMutationExecutor.Execute(_context, _orgService, descReq);
                metadataMutated = true;
            }

            foreach (var kv in colorMap)
            {
                var val = int.Parse(kv.Key);
                if (colorAppliedValues.Contains(val) || ColorEquals(GetOptionColor(existingMeta, val), kv.Value))
                    continue;

                var lbl = projected.FirstOrDefault(p => p.value == val).label ?? kv.Key;
                var colorReq = InitializeRequest(new UpdateOptionValueRequest());
                colorReq.OptionSetName = name;
                colorReq.Value = val;
                colorReq.MergeLabels = true;
                SetRequestParameter(colorReq, "Color", kv.Value);
                DataverseMutationExecutor.Execute(_context, _orgService, colorReq);
                coloredSummary.Add($"{val}:{lbl}:{kv.Value}");
                metadataMutated = true;
            }

            var metadataVerified = true;
            if (metadataMutated)
            {
                MetadataOperationWaitHelper.WaitAfterMutation();
                var verifiedMeta = RetrieveOptionSetMetadata(name);
                var verifyErrors = VerifyChoiceUpdate(verifiedMeta, displayName, description, parsedAddRequest,
                    parsedUpdate, parsedRemoveLabels, colorMap, resolvedOptionDescriptions);
                if (verifyErrors.Count > 0)
                    return Error("Choice metadata update could not be verified after waiting. " + string.Join(" ", verifyErrors),
                        "Wait a few seconds, run action='detail' to inspect the current state, then retry the update.");
            }

            var requiresPublish = metadataMutated && (hasDisplayName || hasDescription || optionsToInsert.Count > 0 || hasUpdate || hasColors || hasOptionDescriptions);
            var published = requiresPublish && PublishHelper.PublishOptionSet(_context, _orgService, name);
            if (metadataMutated)
                EntityParserHelper.InvalidateAllAttributeMetadata(_orgService);

            // Removed choices are automatically published by Dataverse — no PublishXml needed for remove-only updates.
            var changeParts = new List<string>();
            if (hasDisplayName) changeParts.Add("display name");
            if (hasDescription) changeParts.Add("description");
            if (optionsToInsert.Count > 0) changeParts.Add($"{optionsToInsert.Count} added");
            if (optionsAlreadyExisted.Count > 0) changeParts.Add($"{optionsAlreadyExisted.Count} already existed");
            if (hasUpdate) changeParts.Add($"{parsedUpdate.Count} renamed");
            if (hasRemove) changeParts.Add($"{parsedRemove.Count} removed");
            if (hasColors) changeParts.Add(coloredSummary.Count > 0 ? $"{coloredSummary.Count} colored" : "colors unchanged");
            if (hasOptionDescriptions) changeParts.Add($"{resolvedOptionDescriptions.Count} option description(s) updated");
            if (published) changeParts.Add("published");
            var summary = changeParts.Count > 0
                ? $"Updated global option set '{name}': {string.Join(", ", changeParts)}."
                : $"Updated global option set '{name}': no changes.";
            if (published)
                summary += $" Wait {MetadataOperationWaitHelper.DefaultWaitSeconds}s before readback.";

            var renamedPairsForResult = parsedUpdate.Select(u => (u.displayFrom, u.newLabel)).ToList();
            var choiceUpdateResult = BuildChoiceUpdateResult(name, displayName, hasDisplayName,
                optionsToInsert, optionsAlreadyExisted, renamedPairsForResult, parsedRemoveLabels, coloredSummary,
                published, metadataVerified, metadataMutated ? "updated" : "unchanged", null, needsWait: published);
            if (!string.IsNullOrWhiteSpace(removeOptionsBackupPath))
            {
                choiceUpdateResult.BackupPath = removeOptionsBackupPath;
                summary += $" Backup saved to '{removeOptionsBackupPath}'.";
            }
            return Success(summary, choiceUpdateResult);
        }

        private async Task<CallToolResult> HandleDeleteAsync(string optionsetName, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(optionsetName))
                return Error("optionset_name is required for 'delete'.",
                    "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            var progress = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(progress, 10, $"Resolving global choice '{optionsetName.Trim()}'...", cancellationToken).ConfigureAwait(false);

            var resolved = DisplayNameFirstResolver.ResolveGlobalOptionSet(_orgService, optionsetName.Trim(), "manage_schema(resource='choice')");
            if (!resolved.IsSuccess)
                return Error(resolved.Error.Split("\r\n")[0], "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            var name = resolved.Value.Name;
            OptionSetMetadataBase existingMeta;
            try
            {
                var resp = (RetrieveOptionSetResponse)_orgService.Execute(new RetrieveOptionSetRequest
                {
                    Name = name,
                    RetrieveAsIfPublished = true
                });
                existingMeta = resp?.OptionSetMetadata;
            }
            catch (Exception ex) when (McpDeletePipeline.IsNotFoundException(ex))
            {
                existingMeta = null;
            }

            if (existingMeta == null)
                return Error($"Global option set '{name}' not found.",
                    "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            if (existingMeta.IsGlobal != true)
                return Error($"Option set '{name}' is not a global option set (IsGlobal!=true) and cannot be deleted via choice delete.");

            if (existingMeta.IsCustomOptionSet == false)
                return Error($"Global option set '{name}' is a system option set (IsCustomOptionSet=false) and cannot be deleted.");

            if (existingMeta.IsManaged != false)
                return Error($"Global option set '{name}' is managed (or IsManaged could not be verified as unmanaged) and cannot be deleted.");

            if (existingMeta.MetadataId is not Guid metadataId || metadataId == Guid.Empty)
                return Error($"Global option set '{name}' is missing MetadataId and cannot be checked for deletion dependencies.");

            await McpDeletePipeline.ReportStageAsync(progress, 30, $"Checking deletion dependencies for global choice '{name}'...", cancellationToken).ConfigureAwait(false);

            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(_orgService, 9, metadataId);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError($"Global choice '{name}'", depCheck);

            var displayName = existingMeta.DisplayName?.UserLocalizedLabel?.Label;
            var description = existingMeta.Description?.UserLocalizedLabel?.Label;
            var picklistMeta = existingMeta as OptionSetMetadata;
            var optionItems = picklistMeta?.Options?
                .OrderBy(o => o.Value)
                .Select(o => new
                {
                    value = o.Value,
                    label = o.Label?.UserLocalizedLabel?.Label,
                    color = o.Color,
                    description = o.Description?.UserLocalizedLabel?.Label,
                    externalValue = o.ExternalValue
                }).ToArray() ?? [];
            var optionCount = optionItems.Length;

            if (_options.DryRun)
            {
                return DryRun(
                    $"Would DELETE global option set '{name}' ({displayName ?? name}, {optionCount} option(s)). Dependencies: 0 blocker(s).",
                    new ManageChoiceResult
                    {
                        Action = "delete",
                        OptionSetName = name,
                        SchemaName = name,
                        LogicalName = name.ToLowerInvariant(),
                        DisplayName = displayName,
                        OptionCount = optionCount,
                        Status = "not_executed",
                        Published = false
                    });
            }

            await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting 2FA confirmation to delete global choice '{name}'...", cancellationToken).ConfigureAwait(false);

            var envName = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.ElicitationPolicy,
                $"Delete global choice \"{displayName ?? name}\" ({name}, {optionCount} option(s)) in {envName}?\n" +
                "Backup saved automatically. Cannot be undone.",
                "confirmDeleteChoice",
                "Yes, delete global choice",
                $"Deleting global choice '{name}'",
                cancelledResult: new ManageChoiceResult
                {
                    Action = "delete",
                    OptionSetName = name,
                    SchemaName = name,
                    LogicalName = name.ToLowerInvariant(),
                    DisplayName = displayName,
                    OptionCount = optionCount,
                    Status = "not_confirmed",
                    Published = false
                },
                requiredTextField: "confirmChoiceName",
                requiredTextTitle: $"Type '{name}' to confirm",
                expectedTextValue: name,
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of global choice '{name}'...", cancellationToken).ConfigureAwait(false);

            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                WorkspaceFolder,
                EnvironmentLabel,
                McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost),
                tool: "manage_schema",
                resource: "choice",
                action: "delete",
                objectId: metadataId,
                objectName: name,
                undoSupported: true,
                suffixWithExt: "delete.choice.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    metadataId,
                    name,
                    displayName,
                    description,
                    optionSetType = existingMeta.OptionSetType?.ToString(),
                    isGlobal = existingMeta.IsGlobal,
                    isCustomOptionSet = existingMeta.IsCustomOptionSet,
                    isManaged = existingMeta.IsManaged,
                    options = optionItems
                });

            await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting global choice '{name}' from Dataverse...", cancellationToken).ConfigureAwait(false);

            var suppressPublish = PublishHelper.IsPublishSuppressed;
            using (progress.StartHeartbeat($"Deleting global choice '{name}'", 85, 100))
            {
                DataverseMutationExecutor.Execute(_context, _orgService, new DeleteOptionSetRequest { Name = name });
                if (!suppressPublish)
                    MetadataOperationWaitHelper.WaitAfterMutation();
            }

            await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted global choice '{name}'.", cancellationToken).ConfigureAwait(false);

            var deleteMessage = suppressPublish
                ? $"Deleted global option set '{name}' ({optionCount} option(s)). Publish skipped (publish=false); call manage_admin(resource='publish') when finished. Backup: {backupPath}"
                : $"Deleted global option set '{name}' ({optionCount} option(s)). Backup: {backupPath}";

            return Success(deleteMessage, new ManageChoiceResult
            {
                Action = "delete",
                OptionSetName = name,
                SchemaName = name,
                LogicalName = name.ToLowerInvariant(),
                DisplayName = displayName,
                OptionCount = optionCount,
                BackupPath = backupPath,
                Status = "deleted",
                Published = !suppressPublish
            });
        }

        private CallToolResult HandleUndo(string backupPathInput, string solutionName)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                WorkspaceFolder,
                expectedResource: "choice",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".choice.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var isRemoveOptions = loaded.ResolvedPath.EndsWith("remove-options.choice.json", StringComparison.OrdinalIgnoreCase)
                || string.Equals(loaded.Envelope.Action, "remove_options", StringComparison.OrdinalIgnoreCase);

            string resolvedSolution = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim(), requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return Error(sol.Error.Split("\r\n")[0]);
                resolvedSolution = sol.UniqueName;
            }

            if (isRemoveOptions)
            {
                var osName = McpUndoPipeline.GetString(data, "optionSetName");
                if (string.IsNullOrWhiteSpace(osName))
                    return Error($"Backup '{loaded.ResolvedPath}' is missing 'optionSetName'.");

                var optList = new List<(int Value, string Label, string Color)>();
                if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "removedOptions", out var optsEl) &&
                    optsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var o in optsEl.EnumerateArray())
                    {
                        var val = McpUndoPipeline.GetInt(o, "value");
                        var lbl = McpUndoPipeline.GetString(o, "label");
                        var clr = McpUndoPipeline.GetString(o, "color");
                        if (val.HasValue && !string.IsNullOrWhiteSpace(lbl))
                            optList.Add((val.Value, lbl, clr));
                    }
                }
                if (optList.Count == 0)
                    return Error($"Backup '{loaded.ResolvedPath}' contains no removedOptions to restore.");

                if (_options.DryRun || _context.MutationsBlocked)
                    return DryRun($"Would UNDO remove_options on global choice '{osName}': re-insert {optList.Count} option(s) from '{loaded.ResolvedPath}'.",
                        new ManageChoiceResult { Action = "undo", OptionSetName = osName, OptionCount = optList.Count, BackupPath = loaded.ResolvedPath, Status = "not_executed", Published = false });

                foreach (var (val, lbl, clr) in optList)
                {
                    var insertReq = new InsertOptionValueRequest
                    {
                        OptionSetName = osName,
                        Value = val,
                        Label = new Label(lbl, 1033)
                    };
                    if (!string.IsNullOrWhiteSpace(resolvedSolution))
                        insertReq.SolutionUniqueName = resolvedSolution;
                    DataverseMutationExecutor.Execute(_context, _orgService, insertReq);

                    if (!string.IsNullOrWhiteSpace(clr))
                    {
                        try
                        {
                            var colorReq = new UpdateOptionValueRequest
                            {
                                OptionSetName = osName,
                                Value = val,
                                Label = new Label(lbl, 1033),
                                MergeLabels = true
                            };
                            colorReq.Parameters["Color"] = clr;
                            DataverseMutationExecutor.Execute(_context, _orgService, colorReq);
                        }
                        catch { /* best-effort color restore */ }
                    }
                }

                var published = PublishHelper.PublishOptionSet(_context, _orgService, osName);
                return Success($"Undid remove_options on global choice '{osName}' — re-inserted {optList.Count} option(s) from '{loaded.ResolvedPath}'{(published ? " and published." : " (publish failed).")}",
                    new ManageChoiceResult { Action = "undo", OptionSetName = osName, OptionCount = optList.Count, BackupPath = loaded.ResolvedPath, Status = published ? "undone" : "undone_publish_failed", Published = published });
            }

            // Undo delete -> CreateOptionSetRequest
            var choiceName = McpUndoPipeline.GetString(data, "name");
            var displayName = McpUndoPipeline.GetString(data, "displayName") ?? choiceName;
            var description = McpUndoPipeline.GetString(data, "description");
            if (string.IsNullOrWhiteSpace(choiceName))
                return Error($"Backup '{loaded.ResolvedPath}' is missing 'name'.");

            var optionsMeta = new OptionMetadataCollection();
            if (McpUndoPipeline.TryGetPropertyIgnoreCase(data, "options", out var allOptsEl) &&
                allOptsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (var o in allOptsEl.EnumerateArray())
                {
                    var val = McpUndoPipeline.GetInt(o, "value");
                    var lbl = McpUndoPipeline.GetString(o, "label");
                    var clr = McpUndoPipeline.GetString(o, "color");
                    if (!val.HasValue || string.IsNullOrWhiteSpace(lbl)) continue;
                    var om = new OptionMetadata(new Label(lbl, 1033), val.Value);
                    if (!string.IsNullOrWhiteSpace(clr)) om.Color = clr;
                    optionsMeta.Add(om);
                }
            }

            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun($"Would UNDO delete (re-create) global choice '{choiceName}' ({optionsMeta.Count} option(s)) from '{loaded.ResolvedPath}'.",
                    new ManageChoiceResult { Action = "undo", OptionSetName = choiceName, DisplayName = displayName, OptionCount = optionsMeta.Count, BackupPath = loaded.ResolvedPath, Status = "not_executed", Published = false });

            var optionSet = new OptionSetMetadata(optionsMeta)
            {
                Name = choiceName,
                DisplayName = new Label(displayName, 1033),
                IsGlobal = true,
                OptionSetType = OptionSetType.Picklist
            };
            if (!string.IsNullOrEmpty(description))
                optionSet.Description = new Label(description, 1033);

            var createReq = new CreateOptionSetRequest { OptionSet = optionSet };
            if (!string.IsNullOrWhiteSpace(resolvedSolution))
                createReq.SolutionUniqueName = resolvedSolution;
            DataverseMutationExecutor.Execute(_context, _orgService, createReq);
            MetadataOperationWaitHelper.WaitAfterMutation();
            var publishedCreate = PublishHelper.PublishOptionSet(_context, _orgService, choiceName);

            return Success(
                $"Undid delete — re-created global option set '{choiceName}' ({optionsMeta.Count} option(s)) from '{loaded.ResolvedPath}'{(publishedCreate ? " and published." : " (publish failed).")}",
                new ManageChoiceResult
                {
                    Action = "undo",
                    OptionSetName = choiceName,
                    SchemaName = choiceName,
                    LogicalName = choiceName.ToLowerInvariant(),
                    DisplayName = displayName,
                    OptionCount = optionsMeta.Count,
                    BackupPath = loaded.ResolvedPath,
                    Status = publishedCreate ? "undone" : "undone_publish_failed",
                    Published = publishedCreate
                });
        }

        private CallToolResult HandleDetail(string optionsetName)
        {
            if (string.IsNullOrWhiteSpace(optionsetName))
                return Error("optionset_name is required for 'detail'.",
                    "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            optionsetName = optionsetName.Trim().ToLowerInvariant();

            var resolved = DisplayNameFirstResolver.ResolveGlobalOptionSet(_orgService, optionsetName, "manage_schema(resource='choice')");
            if (!resolved.IsSuccess)
                return Error(resolved.Error.Split("\r\n")[0], "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            return BuildDetailResult(resolved.Value);
        }

        private CallToolResult BuildDetailResult(OptionSetMetadataBase meta)
        {
            var options = (meta as OptionSetMetadata)?.Options
                .Select(o => new ChoiceOptionItem
                {
                    Value = o.Value ?? 0,
                    Label = o.Label?.UserLocalizedLabel?.Label ?? "",
                    Color = string.IsNullOrWhiteSpace(o.Color) ? null : o.Color,
                    Description = string.IsNullOrWhiteSpace(o.Description?.UserLocalizedLabel?.Label) ? null : o.Description.UserLocalizedLabel.Label,
                    ExternalValue = string.IsNullOrWhiteSpace(o.ExternalValue) ? null : o.ExternalValue
                }).ToList();
            var display = meta.DisplayName?.UserLocalizedLabel?.Label;
            var optionInfo = meta is BooleanOptionSetMetadata
                ? "boolean (true/false)"
                : $"{options?.Count ?? 0} option(s)";
            var summary = string.IsNullOrWhiteSpace(display)
                ? $"'{meta.Name}': {optionInfo}."
                : $"'{meta.Name}' ({display}): {optionInfo}.";
            return Success(summary, new ManageChoiceResult
            {
                Action = "detail",
                OptionSetName = meta.Name,
                SchemaName = meta.Name,
                LogicalName = meta.Name?.ToLowerInvariant(),
                DisplayName = meta.DisplayName?.UserLocalizedLabel?.Label ?? "",
                Description = meta.Description?.UserLocalizedLabel?.Label,
                OptionCount = options?.Count,
                Options = options?.Count > 0 ? options : null,
                Status = "ok"
            });
        }

        private CallToolResult HandleCreate(string optionsetName, string displayName, string description,
            string options, string solutionName, string optionColors)
        {
            if (string.IsNullOrWhiteSpace(displayName))
                return Error("display_name is required for 'create'.",
                    "Provide a human-readable label — optionset_name is auto-derived from it when omitted.");

            if (string.IsNullOrWhiteSpace(options))
                return Error("options is required for 'create'.",
                    "Provide label-only values separated by semicolons (e.g. 'Draft;Confirmed;Paid'). solution_name is also required.");

            // Early format validation (no Dataverse needed)
            if (ParseOptionsWithAutoValue(options, 0) == null)
                return Error("Invalid options format.",
                    "Provide label-only values separated by semicolons (e.g. 'Draft;Confirmed;Paid'), or explicit 'value:label' pairs.");

            var identityInput = string.IsNullOrWhiteSpace(optionsetName) ? displayName : optionsetName;
            var existingChoice = DisplayNameFirstResolver.ResolveGlobalOptionSet(_orgService, identityInput, "manage_schema(resource='choice')");
            if (existingChoice.IsSuccess)
                return Error(
                    $"Global option set '{identityInput.Trim()}' already exists as '{existingChoice.Value.Name}' ({existingChoice.Value.DisplayName?.UserLocalizedLabel?.Label ?? ""}).",
                    "Use action='update' to modify it.");
            if (existingChoice.Status == ResolveStatus.Ambiguous || existingChoice.Status == ResolveStatus.Error)
                return Error(existingChoice.Error.Split("\r\n")[0], "Use manage_schema(resource='choice', action='list') to see all available global option sets.");

            var name = optionsetName?.Trim();

            // solution_name is required for create — code-level enforcement, not just AI description
            if (string.IsNullOrWhiteSpace(solutionName))
                return Error(
                    "solution_name is required for 'create'.",
                    "Provide the solution unique name or display name so the publisher's customizationoptionvalueprefix can be resolved and option integer values can be assigned correctly.");

            var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName);
            if (!solResult.IsSuccess)
                return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");

            var publisherPrefix = solResult.Prefix.ToLowerInvariant();

            if (string.IsNullOrWhiteSpace(name))
            {
                name = DerivePortalOptionSetName(displayName, publisherPrefix);
            }
            else if (!name.StartsWith(publisherPrefix + "_", StringComparison.OrdinalIgnoreCase))
            {
                var suggested = DerivePortalOptionSetName(displayName, publisherPrefix);
                return Error(
                    $"optionset_name '{name}' does not start with the solution publisher prefix '{publisherPrefix}_'.",
                    $"Use '{suggested}' or omit optionset_name to auto-derive it.");
            }

            var parsedOptions = ParseOptionsWithAutoValue(options, solResult.OptionValuePrefix * 10000);

            if (parsedOptions == null)
                return Error("Invalid options format.",
                    "Provide label-only values separated by semicolons (e.g. 'Draft;Confirmed;Paid'), or explicit 'value:label' pairs.");

            if (parsedOptions.Count == 0)
                return Error("At least one option is required for 'create'.",
                    "Provide at least one option label in options, e.g. 'Draft;Confirmed;Paid'.");

            // Parse and validate option_colors
            Dictionary<string, string> colorMap = null;
            if (!string.IsNullOrWhiteSpace(optionColors))
            {
                var (parsed, colorError, colorHint) = ParseOptionColors(optionColors);
                if (colorError != null)
                    return Error(colorError, colorHint);
                var (resolved, resolveError, resolveHint) = ResolveOptionColors(parsedOptions, parsed, name);
                if (resolveError != null)
                    return Error(resolveError, resolveHint);
                colorMap = resolved;
            }

            if (_options.DryRun)
                return DryRun($"Would CREATE global option set '{name}' with {parsedOptions.Count} option(s).", new ManageChoiceResult
                {
                    Action = "create",
                    OptionSetName = name,
                    SchemaName = name,
                    LogicalName = name.ToLowerInvariant(),
                    DisplayName = displayName.Trim(),
                    Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                    OptionCount = parsedOptions.Count,
                    Options = parsedOptions.Select(x => new ChoiceOptionItem { Label = x.label, Value = x.value }).ToList(),
                    SolutionName = solutionName.Trim(),
                    CreateMode = "metadata",
                    IsAddToSolution = true,
                    AddToSolutionMethod = "SolutionUniqueName",
                    Status = "not_executed",
                    Published = false
                });

            var langCode = McpHelper.GetBaseLanguageCode(_orgService);
            var optionSetMetadata = new OptionSetMetadata
            {
                Name = name,
                DisplayName = new Label(displayName.Trim(), langCode),
                IsGlobal = true,
                OptionSetType = OptionSetType.Picklist
            };

            if (!string.IsNullOrWhiteSpace(description))
                optionSetMetadata.Description = new Label(description.Trim(), langCode);

            foreach (var (value, label) in parsedOptions)
            {
                var optMeta = new OptionMetadata(new Label(label, langCode), value);
                if (colorMap != null && colorMap.TryGetValue(value.ToString(), out var hex))
                    optMeta.Color = hex;
                optionSetMetadata.Options.Add(optMeta);
            }

            // Wrap create in retry to handle lock contention
            CreateOptionSetResponse createResp = null;
            var createSuccess = MetadataRetryHelper.RetryOnLockContention(() =>
            {
                createResp = (CreateOptionSetResponse)DataverseMutationExecutor.Execute(_context, _orgService,
                    new CreateOptionSetRequest { OptionSet = optionSetMetadata });
            }, $"create global option set '{name}'");

            if (!createSuccess)
            {
                return Error(
                    $"Failed to create global option set '{name}' after multiple retry attempts. Reason: Lock contention or metadata cache not ready.",
                    "Wait 30 seconds and retry manually.");
            }

            var addResult = SolutionComponentCreateHelper.AddExistingComponent(
                _context, _orgService,
                createResp.OptionSetId,
                9,
                solResult.IsSuccess ? solResult.UniqueName : solutionName.Trim());
            string solWarning = null;
            if (!string.IsNullOrWhiteSpace(addResult.AddToSolutionWarning))
                solWarning = $"Warning: Created but failed to add to solution '{solutionName}': {addResult.AddToSolutionWarning}";

            // New choice metadata is automatically published by Dataverse — no PublishXml needed.
            var storedName = RetrieveCreatedChoiceName(createResp.OptionSetId);
            var resultName = storedName ?? name;
            var summary = $"Created global option set '{resultName}' with {parsedOptions.Count} option(s).";
            if (storedName == null)
                summary += " Dataverse could not confirm the stored name. The response shows the submitted name.";
            else if (!string.Equals(storedName, name, StringComparison.Ordinal))
                summary += $" Dataverse returned this name for the requested '{name}'.";
            if (solWarning != null)
                summary += $" Not added to solution '{solutionName.Trim()}' (see solutionWarning).";

            return Success(summary, new ManageChoiceResult
            {
                Action = "create",
                OptionSetName = resultName,
                SchemaName = resultName,
                LogicalName = resultName.ToLowerInvariant(),
                DisplayName = displayName.Trim(),
                Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                OptionCount = parsedOptions.Count,
                Options = parsedOptions.Select(p =>
                {
                    string c = null;
                    colorMap?.TryGetValue(p.value.ToString(), out c);
                    return new ChoiceOptionItem { Value = p.value, Label = p.label, Color = c };
                }).ToList(),
                SolutionName = addResult.SolutionUniqueName,
                CreateMode = SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString(),
                IsAddToSolution = addResult.IsAddToSolution,
                AddToSolutionMethod = addResult.AddToSolutionMethod,
                AddToSolutionWarning = addResult.AddToSolutionWarning,
                SolutionWarning = solWarning,
                Published = false,
                Status = "created"
            });
        }



        #endregion

        #region Helpers

        private string RetrieveCreatedChoiceName(Guid metadataId)
        {
            try
            {
                var response = (RetrieveOptionSetResponse)_orgService.Execute(new RetrieveOptionSetRequest
                {
                    MetadataId = metadataId,
                    RetrieveAsIfPublished = true
                });
                return response?.OptionSetMetadata?.Name;
            }
            catch
            {
                // The create succeeded even if Dataverse cannot serve the metadata immediately.
                return null;
            }
        }

        private OptionSetMetadata RetrieveOptionSetMetadata(string name)
        {
            var resp = (RetrieveOptionSetResponse)_orgService.Execute(new RetrieveOptionSetRequest { Name = name });
            return resp.OptionSetMetadata as OptionSetMetadata;
        }

        private static OptionMetadata FindOptionByLabel(OptionSetMetadata meta, string label)
        {
            if (meta?.Options == null || string.IsNullOrWhiteSpace(label))
                return null;

            return meta.Options.FirstOrDefault(o =>
                o.Label?.UserLocalizedLabel?.Label?.Equals(label, StringComparison.OrdinalIgnoreCase) == true);
        }

        private static List<OptionMetadata> FindOptionsByLabel(OptionSetMetadata meta, string label)
        {
            if (meta?.Options == null || string.IsNullOrWhiteSpace(label))
                return [];

            return meta.Options
                .Where(o => o?.Value.HasValue == true &&
                            o.Label?.UserLocalizedLabel?.Label?.Equals(label, StringComparison.OrdinalIgnoreCase) == true)
                .ToList();
        }

        internal sealed record UpdateOptionEntry(int? ExplicitValue, string Key, string NewLabel, int? Lcid);

        internal static (List<UpdateOptionEntry> Entries, string Error) ParseUpdateOptionEntries(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return ([], null);

            var trimmed = input.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                JsonNode parsed;
                try
                {
                    parsed = JsonNode.Parse(trimmed);
                }
                catch (JsonException)
                {
                    return (null, "Invalid update_options format.");
                }

                if (parsed is not JsonArray arr || arr.Count == 0)
                    return (null, "Invalid update_options format.");

                var list = new List<UpdateOptionEntry>(arr.Count);
                for (var i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is not JsonObject obj)
                        return (null, $"Invalid update_options format: entry [{i}] must be a JSON object.");

                    JsonNode valNode = null;
                    JsonNode labelNode = null;
                    JsonNode lcidNode = null;
                    foreach (var kvp in obj)
                    {
                        if (string.Equals(kvp.Key, "value", StringComparison.OrdinalIgnoreCase))
                            valNode = kvp.Value;
                        else if (string.Equals(kvp.Key, "label", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(kvp.Key, "new_label", StringComparison.OrdinalIgnoreCase) ||
                                 string.Equals(kvp.Key, "newLabel", StringComparison.OrdinalIgnoreCase))
                            labelNode = kvp.Value;
                        else if (string.Equals(kvp.Key, "lcid", StringComparison.OrdinalIgnoreCase))
                            lcidNode = kvp.Value;
                    }

                    if (!TryParseIntJsonNode(valNode, out var intVal))
                        return (null, $"Invalid update_options format: entry [{i}].value must be an integer.");

                    if (labelNode is not JsonValue lv || !lv.TryGetValue<string>(out var newLabel) || string.IsNullOrWhiteSpace(newLabel))
                        return (null, $"Invalid update_options format: entry [{i}].label must be a non-empty string.");

                    int? lcid = null;
                    if (lcidNode != null)
                    {
                        if (!TryParseIntJsonNode(lcidNode, out var parsedLcid) || parsedLcid <= 0)
                            return (null, $"Invalid update_options format: entry [{i}].lcid must be a positive integer.");
                        lcid = parsedLcid;
                    }

                    list.Add(new UpdateOptionEntry(intVal, intVal.ToString(), newLabel.Trim(), lcid));
                }

                return (list, null);
            }

            var pairs = ParseLabelPairs(trimmed);
            if (pairs == null)
                return (null, "Invalid update_options format.");

            return (pairs.Select(p => new UpdateOptionEntry(null, p.oldLabel, p.newLabel, null)).ToList(), null);
        }

        private static bool TryParseIntJsonNode(JsonNode node, out int value)
        {
            value = 0;
            if (node is not JsonValue jv) return false;
            if (jv.TryGetValue<int>(out value)) return true;
            if (jv.TryGetValue<long>(out var lVal) && lVal is >= int.MinValue and <= int.MaxValue)
            {
                value = (int)lVal;
                return true;
            }
            return false;
        }

        private static List<(int value, string label)> BuildProjectedOptions(
            OptionSetMetadata existingMeta,
            List<int> removedValues,
            List<(int value, string newLabel)> renamedOptions,
            List<(int value, string label)> insertedOptions)
        {
            var result = existingMeta.Options
                .Where(o => o.Value.HasValue && (removedValues == null || !removedValues.Contains(o.Value.Value)))
                .Select(o =>
                {
                    var val = o.Value.Value;
                    var lbl = o.Label?.UserLocalizedLabel?.Label ?? "";
                    if (renamedOptions != null)
                    {
                        var renamed = renamedOptions.FirstOrDefault(t => t.value == val);
                        if (!string.IsNullOrWhiteSpace(renamed.newLabel))
                            lbl = renamed.newLabel;
                    }
                    return (value: val, label: lbl);
                }).ToList();

            if (insertedOptions != null && insertedOptions.Count > 0)
                result.AddRange(insertedOptions);

            return result;
        }

        private static string GetOptionColor(OptionSetMetadata meta, int value)
            => meta?.Options?.FirstOrDefault(o => o.Value == value)?.Color;

        private static bool ColorEquals(string left, string right)
            => string.Equals(NormalizeColor(left), NormalizeColor(right), StringComparison.OrdinalIgnoreCase);

        private static string NormalizeColor(string color)
            => string.IsNullOrWhiteSpace(color) ? "" : color.Trim();

        private static T InitializeRequest<T>(T request) where T : OrganizationRequest
        {
            if (request.Parameters == null)
                request.Parameters = new ParameterCollection();
            return request;
        }

        private static void SetRequestParameter(OrganizationRequest request, string key, object value)
        {
            InitializeRequest(request);
            request.Parameters[key] = value;
        }

        private static List<string> VerifyChoiceUpdate(
            OptionSetMetadata meta,
            string displayName,
            string description,
            List<(int value, string label)> requestedAdds,
            List<(int value, string newLabel, int lcid, string displayFrom)> requestedRenames,
            List<string> requestedRemoves,
            Dictionary<string, string> colorsByValue,
            List<(ChoiceExtendedOperations.OptionDescriptionUpdateItem Item, int Lcid)> requestedOptionDescriptions)
        {
            var errors = new List<string>();
            if (meta == null)
            {
                errors.Add("Option set metadata could not be read back.");
                return errors;
            }

            if (!string.IsNullOrWhiteSpace(displayName) &&
                !string.Equals(meta.DisplayName?.UserLocalizedLabel?.Label, displayName.Trim(), StringComparison.Ordinal))
                errors.Add($"Display name was not updated to '{displayName.Trim()}'.");

            if (!string.IsNullOrWhiteSpace(description) &&
                !string.Equals(meta.Description?.UserLocalizedLabel?.Label, description.Trim(), StringComparison.Ordinal))
                errors.Add("Description was not updated.");

            if (requestedAdds != null)
            {
                foreach (var (_, label) in requestedAdds)
                {
                    if (FindOptionByLabel(meta, label) == null)
                        errors.Add($"Option '{label}' was not found after update.");
                }
            }

            if (requestedRenames != null)
            {
                foreach (var (value, newLabel, lcid, _) in requestedRenames)
                {
                    var opt = meta.Options?.FirstOrDefault(o => o.Value == value);
                    var actual = ChoiceExtendedOperations.GetLabelForLcid(opt?.Label, lcid)
                                 ?? opt?.Label?.UserLocalizedLabel?.Label;
                    if (!string.Equals(actual, newLabel, StringComparison.OrdinalIgnoreCase))
                        errors.Add($"Renamed option '{newLabel}' (value {value}) was not found after update.");
                }
            }

            if (requestedRemoves != null)
            {
                foreach (var label in requestedRemoves)
                {
                    if (FindOptionByLabel(meta, label) != null)
                        errors.Add($"Removed option '{label}' still exists after update.");
                }
            }

            if (colorsByValue != null)
            {
                foreach (var kv in colorsByValue)
                {
                    if (!int.TryParse(kv.Key, out var value))
                        continue;
                    var actual = GetOptionColor(meta, value);
                    if (!ColorEquals(actual, kv.Value))
                        errors.Add($"Color for option value '{value}' was not updated to '{kv.Value}'.");
                }
            }

            if (requestedOptionDescriptions != null)
            {
                foreach (var (item, lcid) in requestedOptionDescriptions)
                {
                    var opt = meta.Options?.FirstOrDefault(o => o.Value == item.Value);
                    var actualDesc = ChoiceExtendedOperations.GetLabelForLcid(opt?.Description, lcid);
                    if (!string.Equals(actualDesc, item.Description, StringComparison.Ordinal))
                        errors.Add($"Description for option value '{item.Value}' (LCID {lcid}) was not updated.");
                }
            }

            return errors;
        }

        private static ManageChoiceResult BuildChoiceUpdateResult(
            string name,
            string displayName,
            bool hasDisplayName,
            List<(int value, string label)> optionsAdded,
            List<(int value, string label)> optionsAlreadyExisted,
            List<(string oldLabel, string newLabel)> optionsRenamed,
            List<string> optionsRemoved,
            List<string> optionsColored,
            bool published,
            bool metadataVerified,
            string status,
            string publishError,
            bool needsWait)
        {
            return new ManageChoiceResult
            {
                Action = "update",
                OptionSetName = name,
                DisplayName = hasDisplayName ? displayName.Trim() : null,
                OptionsAdded = optionsAdded != null && optionsAdded.Count > 0 ? optionsAdded.Select(p => $"{p.value}:{p.label}").ToList() : null,
                OptionsAlreadyExisted = optionsAlreadyExisted != null && optionsAlreadyExisted.Count > 0 ? optionsAlreadyExisted.Select(p => $"{p.value}:{p.label}").ToList() : null,
                OptionsRenamed = optionsRenamed != null && optionsRenamed.Count > 0 ? optionsRenamed.Select(p => $"{p.oldLabel}:{p.newLabel}").ToList() : null,
                OptionsRemoved = optionsRemoved != null && optionsRemoved.Count > 0 ? optionsRemoved : null,
                OptionsColored = optionsColored != null && optionsColored.Count > 0 ? optionsColored : null,
                Published = published,
                MetadataVerified = metadataVerified,
                NeedsWait = needsWait,
                WaitTool = needsWait ? "manage_schema(resource='choice')" : null,
                PollAfterSeconds = needsWait ? MetadataOperationWaitHelper.DefaultWaitSeconds : null,
                ReadbackAllowed = needsWait ? false : null,
                NextAllowedActions = needsWait ? new List<string> { "manage_schema(resource='choice') detail" } : null,
                WaitReason = needsWait ? "Wait for Dataverse metadata or publish propagation before readback." : null,
                PublishError = publishError,
                Status = status
            };
        }

        internal static bool TryNormalizeHexColor(string input, out string color)
        {
            color = null;
            if (string.IsNullOrWhiteSpace(input)) return false;
            var s = input.Trim();
            if (s.StartsWith("#")) s = s[1..];
            if (s.Length != 6) return false;
            foreach (var c in s)
                if (!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f')))
                    return false;
            color = "#" + s.ToUpperInvariant();
            return true;
        }

        private static (Dictionary<string, string> Result, string Error, string Hint) ParseOptionColors(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return (new Dictionary<string, string>(), null, null);

            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in input.Split(';'))
            {
                var trimmed = part.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;
                var colonIndex = trimmed.LastIndexOf(':');
                if (colonIndex <= 0 || colonIndex >= trimmed.Length - 1)
                    return (null, "Invalid option_colors format.", "Expected 'Label:#RRGGBB;...' or 'value:#RRGGBB;...'.");
                var key = trimmed[..colonIndex].Trim();
                var colorPart = trimmed[(colonIndex + 1)..].Trim();
                if (string.IsNullOrEmpty(key))
                    return (null, "Invalid option_colors format.", "Expected 'Label:#RRGGBB;...' or 'value:#RRGGBB;...'.");
                if (!TryNormalizeHexColor(colorPart, out var hex))
                    return (null, $"Invalid color '{colorPart}'.", "Expected hex color '#RRGGBB'.");
                if (result.ContainsKey(key))
                    return (null, $"Duplicate option color key '{key}'.", "Each label or value may appear only once in option_colors.");
                result[key] = hex;
            }
            return (result, null, null);
        }

        // Returns a value-keyed dictionary (value.ToString() -> hex) or error.
        private static (Dictionary<string, string> Result, string Error, string Hint) ResolveOptionColors(
            IEnumerable<(int value, string label)> options,
            Dictionary<string, string> colorsByKey,
            string optionSetName)
        {
            if (colorsByKey == null || colorsByKey.Count == 0)
                return (new Dictionary<string, string>(), null, null);

            var optList = options.ToList();
            var result = new Dictionary<string, string>();
            foreach (var (key, hex) in colorsByKey)
            {
                if (int.TryParse(key, out var intKey))
                {
                    // resolve by integer value
                    var match = optList.FirstOrDefault(o => o.value == intKey);
                    if (match.label == null && !optList.Any(o => o.value == intKey))
                        return (null, $"Option color key '{key}' not found in '{optionSetName}'.", "Use action='detail' to see existing option labels and values.");
                    result[intKey.ToString()] = hex;
                }
                else
                {
                    // resolve by label (case-insensitive)
                    var match = optList.FirstOrDefault(o =>
                        !string.IsNullOrWhiteSpace(o.label) &&
                        o.label.Equals(key, StringComparison.OrdinalIgnoreCase));
                    if (string.IsNullOrWhiteSpace(match.label))
                        return (null, $"Option color key '{key}' not found in '{optionSetName}'.", "Use action='detail' to see existing option labels and values.");
                    result[match.value.ToString()] = hex;
                }
            }
            return (result, null, null);
        }

        /// <summary>
        /// Parses options that may be label-only ('Draft;Confirmed') or 'value:label' pairs.
        /// For label-only entries, values are assigned starting from startValue and incrementing by 1.
        /// Returns null if a 'value:label' entry has an invalid format.
        /// </summary>
        public static List<(int value, string label)> ParseOptionsWithAutoValue(string input, int startValue)
        {
            if (string.IsNullOrWhiteSpace(input))
                return [];

            var result = new List<(int value, string label)>();
            var parts = input.Split(';');
            var nextValue = startValue;

            foreach (var part in parts)
            {
                var trimmed = part.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                var colonIndex = trimmed.IndexOf(':');
                if (colonIndex > 0 && colonIndex < trimmed.Length - 1)
                {
                    // Explicit 'value:label' pair
                    var valuePart = trimmed.Substring(0, colonIndex).Trim();
                    var labelPart = trimmed.Substring(colonIndex + 1).Trim();
                    if (!int.TryParse(valuePart, out var explicitValue) || explicitValue < 0)
                        return null;
                    if (string.IsNullOrEmpty(labelPart))
                        return null;
                    result.Add((explicitValue, labelPart));
                    if (explicitValue >= nextValue) nextValue = explicitValue + 1;
                }
                else if (colonIndex < 0)
                {
                    // Label-only — auto-assign next value
                    result.Add((nextValue, trimmed));
                    nextValue++;
                }
                else
                {
                    return null; // malformed
                }
            }

            return result;
        }

        private static string DerivePortalOptionSetName(string displayName, string publisherPrefix)
        {
            if (string.IsNullOrWhiteSpace(displayName))
                throw new ArgumentException("displayName is required.", nameof(displayName));
            if (string.IsNullOrWhiteSpace(publisherPrefix))
                throw new ArgumentException("publisherPrefix is required.", nameof(publisherPrefix));

            var compactName = System.Text.RegularExpressions.Regex
                .Replace(displayName.Trim().ToLowerInvariant(), @"[^a-z0-9]+", "");
            if (string.IsNullOrWhiteSpace(compactName))
                throw new ArgumentException($"Display name '{displayName}' contains no valid characters for a global choice name.", nameof(displayName));

            return $"{publisherPrefix.Trim().ToLowerInvariant()}_{compactName}";
        }

        /// <summary>
        /// Parse "value:label;value:label" format into list of (int value, string label) tuples.
        /// Returns null if format is invalid. Returns empty list if input is empty/whitespace.
        /// </summary>
        public static List<(int value, string label)> ParseOptions(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return [];

            var result = new List<(int value, string label)>();
            var pairs = input.Split(';');

            foreach (var pair in pairs)
            {
                var trimmed = pair.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                var colonIndex = trimmed.IndexOf(':');
                if (colonIndex <= 0 || colonIndex >= trimmed.Length - 1)
                    return null; // invalid format

                var valuePart = trimmed.Substring(0, colonIndex).Trim();
                var labelPart = trimmed.Substring(colonIndex + 1).Trim();

                if (!int.TryParse(valuePart, out var value) || value < 0)
                    return null; // invalid value

                if (string.IsNullOrEmpty(labelPart))
                    return null; // empty label

                result.Add((value, labelPart));
            }

            return result;
        }

        /// <summary>
        /// Parse comma-separated integer values for remove_options.
        /// Returns null if format is invalid. Returns empty list if input is empty/whitespace.
        /// </summary>
        public static List<(string oldLabel, string newLabel)> ParseLabelPairs(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return [];

            var result = new List<(string, string)>();
            foreach (var part in input.Split(';'))
            {
                var trimmed = part.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;
                var colonIndex = trimmed.IndexOf(':');
                if (colonIndex <= 0 || colonIndex >= trimmed.Length - 1)
                    return null;
                var oldLabel = trimmed[..colonIndex].Trim();
                var newLabel = trimmed[(colonIndex + 1)..].Trim();
                if (string.IsNullOrEmpty(oldLabel) || string.IsNullOrEmpty(newLabel))
                    return null;
                result.Add((oldLabel, newLabel));
            }
            return result;
        }

        public static List<string> ParseLabelList(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return [];

            var result = new List<string>();
            foreach (var part in input.Split(','))
            {
                var trimmed = part.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;
                result.Add(trimmed);
            }
            return result.Count > 0 ? result : null;
        }

        public static List<int> ParseRemoveValues(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return [];

            var result = new List<int>();
            var parts = input.Split(',');

            foreach (var part in parts)
            {
                var trimmed = part.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                if (!int.TryParse(trimmed, out var value))
                    return null; // invalid format

                result.Add(value);
            }

            return result;
        }

        #endregion
    }
}
