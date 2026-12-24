using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp;
using System.Threading;
using System.Threading.Tasks;


namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class ManageEnvironmentVariableTool : McpToolBase
    {
        private readonly IOrganizationService _orgService;
        private readonly McpDryRunOptions _options;
        private readonly McpExecutionContext _context;

        private const int EnvVarDefinitionComponentType = 380;
        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;
        internal Func<ModelContextProtocol.Protocol.ElicitRequestParams, System.Threading.CancellationToken, System.Threading.Tasks.Task<ModelContextProtocol.Protocol.ElicitResult>> AskUser { get; set; }
        internal string EnvironmentLabel { get; set; }
        internal string EnvironmentHost { get; set; }
        internal string WorkspaceFolder { get; set; }

        public ManageEnvironmentVariableTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context) : this(orgService, options, context, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public ManageEnvironmentVariableTool(IOrganizationService orgService, McpDryRunOptions options, McpExecutionContext context, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        
        [Description(
            "Manage Dataverse environment variables (definition + current value). Actions: 'list', 'detail' (read-only) | 'create', 'update', 'delete', 'clear', 'undo' (mutations). CREATE uses the publisher prefix from solution_name directly. 'create' REQUIRES solution_name+display_name+type. The schema name uses variable_name when supplied and derives the suffix from display_name otherwise. Create blocks reserved prefix 'new' and rejects duplicate display/schema names. Type immutable after create — delete+recreate to change. 'update' with empty value leaves the current value untouched — use 'clear' to remove it. 'clear' removes current value only (definition+default remain). Both 'delete' and 'clear' save a pre-change JSON backup (Secret-type values are masked as '(secret)' in all outputs and backups).\n\n" +
            "WHEN TO USE:\n" +
            "- Create or update env vars used by apps, flows, or integrations\n" +
            "- Inspect default/current values; move config between environments via solutions\n\n" +
            "RELATED TOOLS:\n" +
            "- execute_webapi → environmentvariable* endpoints are blocked; use this tool\n" +
            "- inspect_metadata(resource='solution_components') → verify a variable's solution membership")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            [Description("'list', 'detail', 'create', 'update', 'delete', 'clear'.")] string action = "",
            [Description("Display/schema name with prefix (e.g. 'v4_ApiEndpoint'). Required: detail/update/delete/clear. For create, an optional schema name with or without the solution's publisher prefix.")] string variable_name = "",
            [Description("Display/unique name or GUID. 'list': filter. 'create': REQUIRED (resolves publisher prefix).")] string solution_name = "",
            [Description("List only. Default 50, max 5000.")] int max_records = 50,
            [Description("Human-readable label. Required: create.")] string display_name = "",
            [Description("'string'/'number'/'boolean'/'json'/'datasource'/'secret'. Required: create. Immutable after.")] string type = "",
            [Description("Default value. Optional: create/update.")] string default_value = "",
            [Description("Current value (overrides default). Optional: create/update. On update, omit/empty = keep existing — use action='clear' to remove.")] string value = "",
            [Description("Description. Optional: create/update.")] string description = "",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new ManageEnvironmentVariableTool(conn.OrgService, conn.Options, conn.Context);
                return System.Threading.Tasks.Task.FromResult(worker.manage_environment_variable(action, variable_name, solution_name, max_records, display_name, type, default_value, value, description));
            }, cancellationToken);
        }

        public CallToolResult manage_environment_variable(
            [Description("'list', 'detail', 'create', 'update', 'delete', 'clear'.")] string action = "",
            [Description("Display/schema name with prefix (e.g. 'v4_ApiEndpoint'). Required: detail/update/delete/clear. For create, an optional schema name with or without the solution's publisher prefix.")] string variable_name = "",
            [Description("Display/unique name or GUID. 'list': filter. 'create': REQUIRED (resolves publisher prefix).")] string solution_name = "",
            [Description("List only. Default 50, max 5000.")] int max_records = 50,
            [Description("Human-readable label. Required: create.")] string display_name = "",
            [Description("'string'/'number'/'boolean'/'json'/'datasource'/'secret'. Required: create. Immutable after.")] string type = "",
            [Description("Default value. Optional: create/update.")] string default_value = "",
            [Description("Current value (overrides default). Optional: create/update. On update, omit/empty = keep existing — use action='clear' to remove.")] string value = "",
            [Description("Description. Optional: create/update.")] string description = "") =>
            manage_environment_variable_async(action, variable_name, solution_name, max_records, display_name, type, default_value, value, description, CancellationToken.None)
                .GetAwaiter().GetResult();

        internal sealed class EnvVarAdvancedInput
        {
            public bool HasIsRequired { get; init; }
            public bool? IsRequired { get; init; }
            public bool HasHint { get; init; }
            public string Hint { get; init; }
            public bool HasLearnMoreUrl { get; init; }
            public string LearnMoreUrl { get; init; }
            public bool HasInputControlConfig { get; init; }
            public string InputControlConfig { get; init; }
            public bool HasSecretStore { get; init; }
            public int? SecretStore { get; init; }
            public bool HasConnectionReference { get; init; }
            public string ConnectionReference { get; init; }
            public bool HasParameterKey { get; init; }
            public string ParameterKey { get; init; }
        }

        internal async Task<CallToolResult> manage_environment_variable_async(
            string action = "",
            string variable_name = "",
            string solution_name = "",
            int max_records = 50,
            string display_name = "",
            string type = "",
            string default_value = "",
            string value = "",
            string description = "",
            CancellationToken cancellationToken = default,
            string backup_path = "",
            EnvVarAdvancedInput advanced = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", "Valid values: 'list', 'detail', 'create', 'update', 'delete', 'clear', 'undo'.");

                var normalizedAction = action.Trim().ToLowerInvariant();
            
                return normalizedAction switch
                {
                    "list" => HandleList(solution_name, max_records),
                    "detail" => HandleDetail(variable_name),
                    "create" => HandleCreateAction(variable_name, display_name, type, default_value, value, description, solution_name, advanced),
                    "update" => HandleUpdateAction(variable_name, display_name, default_value, value, description, advanced),
                    "delete" => await HandleDeleteAsync(variable_name, cancellationToken).ConfigureAwait(false),
                    "clear" => await HandleClearAsync(variable_name, cancellationToken).ConfigureAwait(false),
                    "undo" => HandleUndo(backup_path, solution_name),
                    _ => Error($"Invalid action '{action}'.", "Valid values: 'list', 'detail', 'create', 'update', 'delete', 'clear', 'undo'.")
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        private CallToolResult HandleCreateAction(string requestedName, string displayName, string type,
            string defaultValue, string currentValue, string description, string solutionName, EnvVarAdvancedInput advanced = null)
        {
            if (string.IsNullOrWhiteSpace(displayName))
                return Error("display_name is required for 'create'.",
                    "Provide a human-readable label for the environment variable.");

            if (string.IsNullOrWhiteSpace(type))
                return Error("type is required for 'create'.",
                    "Valid values: 'string', 'number', 'boolean', 'json', 'datasource', 'secret'.");

            var existingByDisplayName = DisplayNameFirstResolver.ResolveEnvironmentVariableDefinition(_orgService, displayName.Trim(), "manage_admin(resource='env_var')");
            if (existingByDisplayName.IsSuccess)
            {
                var existingSchemaName = existingByDisplayName.Value.GetAttributeValue<string>("schemaname") ?? existingByDisplayName.CanonicalName ?? existingByDisplayName.Value.Id.ToString();
                return Error($"Display Name '{displayName.Trim()}' resolves to existing environment variable '{existingSchemaName}'.",
                    "Use action='update' to modify it.");
            }
            if (existingByDisplayName.Status == ResolveStatus.Ambiguous || existingByDisplayName.Status == ResolveStatus.Error)
                return Error(existingByDisplayName.Error.Split("\r\n")[0], "Use manage_admin(resource='env_var', action='list') to see all environment variables.");

            // Layer 1 (AI gate): solution_name is mandatory — prefix can only come from the solution's publisher
            if (string.IsNullOrWhiteSpace(solutionName))
                return Error(
                    "solution_name is required for action='create'.",
                    "The schema name prefix is derived from the solution's publisher — do not invent it. Ask the user which solution this environment variable belongs to.");

            // Resolve solution → publisher prefix
            var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim());
            if (!solResult.IsSuccess)
                return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");

            // Layer 2 (code gate): block 'new' prefix — it means the solution's publisher is misconfigured
            // or the AI bypassed the layer-1 gate by guessing a default prefix
            if (solResult.Prefix.Equals("new", StringComparison.OrdinalIgnoreCase))
                return Error(
                    $"The publisher for solution '{solResult.UniqueName}' uses the reserved prefix 'new'.",
                    "This prefix is Dataverse's default for unconfigured publishers and must not be used. Set a proper customization prefix on the publisher in Power Apps, then retry.");

            var schemaPrefix = $"{solResult.Prefix.Trim().ToLowerInvariant()}_";
            var schemaSuffix = requestedName;
            if (string.IsNullOrWhiteSpace(schemaSuffix))
                schemaSuffix = displayName.Trim().Replace(" ", "");
            else if (schemaSuffix.StartsWith(schemaPrefix, StringComparison.OrdinalIgnoreCase))
                schemaSuffix = schemaSuffix[schemaPrefix.Length..];

            var variableName = schemaPrefix + schemaSuffix;
            if (!Regex.IsMatch(variableName, @"\A[A-Za-z0-9_]+\z"))
                return Error($"Invalid schema name '{variableName}'.",
                    "Use only ASCII letters, digits, and underscores. Provide variable_name explicitly if display_name contains other characters.");

            var existingByVariableName = DisplayNameFirstResolver.ResolveEnvironmentVariableDefinition(_orgService, variableName, "manage_admin(resource='env_var')");
            if (existingByVariableName.IsSuccess)
            {
                var existingSchemaName = existingByVariableName.Value.GetAttributeValue<string>("schemaname") ?? existingByVariableName.CanonicalName ?? existingByVariableName.Value.Id.ToString();
                return Error($"Environment variable '{variableName}' resolves to existing environment variable '{existingSchemaName}'.",
                    "Use action='update' to modify it.");
            }
            if (existingByVariableName.Status == ResolveStatus.Ambiguous || existingByVariableName.Status == ResolveStatus.Error)
                return Error(existingByVariableName.Error.Split("\r\n")[0], "Use manage_admin(resource='env_var', action='list') to see all environment variables.");

            return HandleCreate(variableName, displayName, type, defaultValue, currentValue, description, solResult.UniqueName, advanced);
        }

        private CallToolResult HandleUpdateAction(string variableName, string displayName,
            string defaultValue, string currentValue, string description, EnvVarAdvancedInput advanced = null)
        {
            if (string.IsNullOrWhiteSpace(variableName))
                return Error("variable_name is required for 'update'.",
                    "Use manage_admin(resource='env_var', action='list') to see all environment variables.");

            var resolved = ResolveDefinitionInput(variableName);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], "Use manage_admin(resource='env_var', action='list') to see all environment variables.");

            return HandleUpdate(resolved.Definition, resolved.SchemaName, displayName, defaultValue, currentValue, description, advanced);
        }

        private CallToolResult HandleList(string solutionName, int maxRecords)
        {
            if (maxRecords <= 0) maxRecords = 50;
            if (maxRecords > 5000) maxRecords = 5000;

            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var solResult = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim());
                if (!solResult.IsSuccess)
                    return Error(solResult.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid solution names.");
                solutionName = solResult.UniqueName;
            }

            var fetchXml = BuildListFetchXml(solutionName, maxRecords);
            var result = _orgService.RetrieveMultiple(new FetchExpression(fetchXml));
            var definitions = result.Entities;

            if (definitions.Count == 0)
            {
                var msg = string.IsNullOrWhiteSpace(solutionName)
                    ? "No environment variables found."
                    : $"No environment variables found in solution '{solutionName}'.";
                return Success(msg, new ManageEnvironmentVariableResult
                {
                    Action = "list",
                    Count = 0,
                    SolutionFilter = string.IsNullOrWhiteSpace(solutionName) ? null : solutionName
                });
            }

            var definitionIds = definitions.Select(d => d.Id).ToList();
            var currentValues = GetCurrentValues(definitionIds);

            var items = new List<EnvironmentVariableItem>();

            foreach (var def in definitions.OrderBy(d => d.GetAttributeValue<string>("schemaname")))
            {
                var schemaName = def.GetAttributeValue<string>("schemaname") ?? "";
                var typeLbl = GetVariableTypeLabel(def.GetAttributeValue<OptionSetValue>("type"));
                var defaultVal = def.GetAttributeValue<string>("defaultvalue") ?? "";
                currentValues.TryGetValue(def.Id, out var currentVal);
                var curVal = currentVal ?? "";

                items.Add(new EnvironmentVariableItem
                {
                    Name = schemaName,
                    Type = typeLbl,
                    DefaultValue = string.IsNullOrEmpty(defaultVal) ? null : CapListValue(MaskIfSecret(typeLbl, defaultVal)),
                    CurrentValue = string.IsNullOrEmpty(curVal) ? null : CapListValue(MaskIfSecret(typeLbl, curVal)),
                    IsRequired = def.Contains("isrequired") ? def.GetAttributeValue<bool?>("isrequired") : null
                });
            }

            var structured = new ManageEnvironmentVariableResult
            {
                Action = "list",
                Count = definitions.Count,
                SolutionFilter = string.IsNullOrWhiteSpace(solutionName) ? null : solutionName,
                Variables = items
            };

            var summary = string.IsNullOrWhiteSpace(solutionName)
                ? $"{definitions.Count} environment variable(s)."
                : $"{definitions.Count} environment variable(s) in solution '{solutionName}'.";
            return Success(summary, structured);
        }

        private static string CapListValue(string value)
        {
            const int maxListValueChars = 500;
            if (string.IsNullOrEmpty(value) || value.Length <= maxListValueChars)
                return value;
            return value.Substring(0, maxListValueChars) + $"... [truncated ({value.Length:N0} chars), use action='detail' for full value]";
        }

        private CallToolResult HandleDetail(string variableName)
        {
            if (string.IsNullOrWhiteSpace(variableName))
                return Error("variable_name is required for 'detail'.",
                    "Use manage_admin(resource='env_var', action='list') to see all environment variables.");

            var resolved = ResolveDefinitionInput(variableName);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], "Use manage_admin(resource='env_var', action='list') to see all environment variables.");
            var def = resolved.Definition;

            var currentValues = GetCurrentValues([def.Id]);
            currentValues.TryGetValue(def.Id, out var currentVal);

            var schemaName = def.GetAttributeValue<string>("schemaname") ?? "";
            var displayName = def.GetAttributeValue<string>("displayname") ?? "";
            var typeLbl = GetVariableTypeLabel(def.GetAttributeValue<OptionSetValue>("type"));
            var defaultVal = def.GetAttributeValue<string>("defaultvalue") ?? "";
            var description = def.GetAttributeValue<string>("description") ?? "";
            var isRequired = def.Contains("isrequired") ? def.GetAttributeValue<bool?>("isrequired") : null;
            var hint = def.GetAttributeValue<string>("hint") ?? "";
            var learnMoreUrl = def.GetAttributeValue<string>("learnmoreurl") ?? "";
            var inputControlConfigRaw = def.GetAttributeValue<string>("inputcontrolconfig") ?? "";
            var curVal = currentVal ?? "";

            var structured = new ManageEnvironmentVariableResult
            {
                Action = "detail",
                VariableName = schemaName,
                DisplayName = string.IsNullOrEmpty(displayName) ? null : displayName,
                Type = typeLbl,
                DefaultValue = string.IsNullOrEmpty(defaultVal) ? null : MaskIfSecret(typeLbl, defaultVal),
                CurrentValue = string.IsNullOrEmpty(curVal) ? null : MaskIfSecret(typeLbl, curVal),
                Description = string.IsNullOrEmpty(description) ? null : description,
                IsRequired = isRequired,
                Hint = string.IsNullOrEmpty(hint) ? null : hint,
                LearnMoreUrl = string.IsNullOrEmpty(learnMoreUrl) ? null : learnMoreUrl,
                InputControlConfig = ParseInputControlConfigElement(inputControlConfigRaw)
            };

            return Success($"Environment variable '{schemaName}' ({typeLbl}).", structured);
        }

        private CallToolResult HandleCreate(string variableName, string displayName, string type,
            string defaultValue, string currentValue, string description, string solutionName, EnvVarAdvancedInput advanced = null)
        {
            if (string.IsNullOrWhiteSpace(displayName))
                return Error(
                    $"Cannot create environment variable '{variableName}'.",
                    "Required for action='create': display_name (human-readable label).");

            if (string.IsNullOrWhiteSpace(type))
                return Error(
                    $"Cannot create environment variable '{variableName}'.",
                    "Required for action='create': type. Valid values: 'string', 'number', 'boolean', 'json', 'datasource', 'secret'.");

            var typeValue = MapType(type.Trim().ToLowerInvariant());
            if (typeValue < 0)
                return Error(
                    $"Invalid type '{type}'.",
                    "Valid values: 'string', 'number', 'boolean', 'json', 'datasource', 'secret'.");

            var effectiveIsRequired = advanced?.HasIsRequired == true ? advanced.IsRequired == true : false;
            var advValidationError = ValidateAdvancedOptions(typeValue, effectiveIsRequired, advanced, out var normalizedConfigJson);
            if (advValidationError != null)
                return advValidationError;

            if (advanced?.HasSecretStore == true && typeValue != 100000005)
                return Error("secret_store is only valid for type='secret' environment variables.");
            if ((advanced?.HasConnectionReference == true || advanced?.HasParameterKey == true) && typeValue != 100000004)
                return Error("connection_reference and parameter_key are only valid for type='datasource' environment variables.");

            var newDef = new Entity("environmentvariabledefinition")
            {
                ["schemaname"] = variableName,
                ["displayname"] = displayName.Trim(),
                ["type"] = new OptionSetValue(typeValue)
            };
            if (!string.IsNullOrWhiteSpace(defaultValue))
                newDef["defaultvalue"] = defaultValue;
            if (!string.IsNullOrWhiteSpace(description))
                newDef["description"] = description.Trim();
            if (advanced?.HasSecretStore == true && advanced.SecretStore.HasValue)
                newDef["secretstore"] = new OptionSetValue(advanced.SecretStore.Value);
            if (advanced?.HasConnectionReference == true && !string.IsNullOrWhiteSpace(advanced.ConnectionReference))
                newDef["connectionreferenceid"] = advanced.ConnectionReference.Trim();
            if (advanced?.HasParameterKey == true && !string.IsNullOrWhiteSpace(advanced.ParameterKey))
                newDef["parameterkey"] = advanced.ParameterKey.Trim();
            if (advanced?.HasIsRequired == true && advanced.IsRequired.HasValue)
                newDef["isrequired"] = advanced.IsRequired.Value;
            var trimmedHint = string.IsNullOrWhiteSpace(advanced?.Hint) ? null : advanced.Hint.Trim();
            if (trimmedHint != null)
                newDef["hint"] = trimmedHint;
            var trimmedLearnMoreUrl = string.IsNullOrWhiteSpace(advanced?.LearnMoreUrl) ? null : advanced.LearnMoreUrl.Trim();
            if (trimmedLearnMoreUrl != null)
                newDef["learnmoreurl"] = trimmedLearnMoreUrl;
            if (!string.IsNullOrWhiteSpace(normalizedConfigJson))
                newDef["inputcontrolconfig"] = normalizedConfigJson;

            if (_options.DryRun)
                return DryRun($"Would CREATE environment variable '{variableName}' (type: {GetTypeLabel(typeValue)}).", new ManageEnvironmentVariableResult
                {
                    Action = "create",
                    Status = "not_executed",
                    VariableName = variableName,
                    DisplayName = displayName,
                    Type = GetTypeLabel(typeValue),
                    DefaultValue = MaskIfSecret(GetTypeLabel(typeValue), defaultValue),
                    CurrentValue = MaskIfSecret(GetTypeLabel(typeValue), currentValue),
                    Description = description,
                    IsRequired = advanced?.HasIsRequired == true ? advanced.IsRequired : null,
                    Hint = trimmedHint,
                    LearnMoreUrl = trimmedLearnMoreUrl,
                    InputControlConfig = ParseInputControlConfigElement(normalizedConfigJson),
                    SolutionName = solutionName,
                    CreateMode = "metadata",
                    IsAddToSolution = true,
                    AddToSolutionMethod = "SolutionUniqueName",
                    Published = false
                });

            var defId = DataverseMutationExecutor.Create(_context, _orgService, newDef);

            var addResult = SolutionComponentCreateHelper.AddExistingComponent(
                _context, _orgService,
                defId,
                380,
                solutionName);
            var solWarning = string.IsNullOrWhiteSpace(addResult.AddToSolutionWarning)
                ? null
                : $"Failed to add to solution '{solutionName}': {addResult.AddToSolutionWarning}";

            var curVal = "";
            if (!string.IsNullOrWhiteSpace(currentValue))
            {
                UpsertCurrentValue(defId, currentValue);
                curVal = currentValue;
            }

            var typeLbl = GetTypeLabel(typeValue);
            var sol = string.IsNullOrWhiteSpace(solutionName) ? "" : solutionName.Trim();

            var structured = new ManageEnvironmentVariableResult
            {
                Action = "created",
                VariableName = variableName,
                DisplayName = string.IsNullOrEmpty(displayName) ? null : displayName.Trim(),
                Type = typeLbl,
                DefaultValue = string.IsNullOrEmpty(defaultValue) ? null : MaskIfSecret(typeLbl, defaultValue),
                CurrentValue = string.IsNullOrEmpty(curVal) ? null : MaskIfSecret(typeLbl, curVal),
                IsRequired = advanced?.HasIsRequired == true ? advanced.IsRequired : null,
                Hint = trimmedHint,
                LearnMoreUrl = trimmedLearnMoreUrl,
                InputControlConfig = ParseInputControlConfigElement(normalizedConfigJson),
                SolutionName = string.IsNullOrEmpty(sol) ? null : sol,
                CreateMode = SolutionComponentCreateMode.RecordCreateThenAddSolutionComponent.ToString(),
                IsAddToSolution = addResult.IsAddToSolution,
                AddToSolutionMethod = addResult.AddToSolutionMethod,
                AddToSolutionWarning = addResult.AddToSolutionWarning,
                SolutionWarning = solWarning
            };

            var summary = solWarning == null
                ? $"Created environment variable '{variableName}' ({typeLbl}) in solution '{sol}'."
                : $"Created environment variable '{variableName}' ({typeLbl}) but failed to add to solution '{sol}'.";
            return Success(summary, structured);
        }

        private CallToolResult HandleUpdate(Entity existingDef, string variableName, string displayName,
            string defaultValue, string currentValue, string description, EnvVarAdvancedInput advanced = null)
        {
            var defId = existingDef.Id;
            var existingDisplayName = existingDef.GetAttributeValue<string>("displayname") ?? "";
            var existingTypeOption = existingDef.GetAttributeValue<OptionSetValue>("type");
            var existingTypeCode = existingTypeOption?.Value ?? 100000000;
            var existingType = GetVariableTypeLabel(existingTypeOption);
            var existingDefault = existingDef.GetAttributeValue<string>("defaultvalue") ?? "";
            var existingIsRequired = existingDef.Contains("isrequired") ? existingDef.GetAttributeValue<bool?>("isrequired") : null;
            var existingHint = existingDef.GetAttributeValue<string>("hint");
            var existingLearnMoreUrl = existingDef.GetAttributeValue<string>("learnmoreurl");
            var existingInputControlConfig = existingDef.GetAttributeValue<string>("inputcontrolconfig");

            var effectiveIsRequired = advanced?.HasIsRequired == true
                ? advanced.IsRequired == true
                : (existingIsRequired ?? false);
            var advValidationError = ValidateAdvancedOptions(existingTypeCode, effectiveIsRequired, advanced, out var normalizedConfigJson);
            if (advValidationError != null)
                return advValidationError;

            if (advanced?.HasSecretStore == true)
                return Error("secret_store is create-only and cannot be changed via update.");
            if ((advanced?.HasConnectionReference == true || advanced?.HasParameterKey == true) && existingTypeCode != 100000004)
                return Error("connection_reference and parameter_key are only valid for type='datasource' environment variables.");

            var update = new Entity("environmentvariabledefinition", defId);
            if (advanced?.HasConnectionReference == true)
                update["connectionreferenceid"] = string.IsNullOrWhiteSpace(advanced.ConnectionReference) ? null : advanced.ConnectionReference.Trim();
            if (advanced?.HasParameterKey == true)
                update["parameterkey"] = string.IsNullOrWhiteSpace(advanced.ParameterKey) ? null : advanced.ParameterKey.Trim();
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                update["displayname"] = displayName.Trim();
                existingDisplayName = displayName.Trim();
            }
            if (!string.IsNullOrWhiteSpace(defaultValue))
            {
                update["defaultvalue"] = defaultValue;
                existingDefault = defaultValue;
            }
            if (!string.IsNullOrWhiteSpace(description))
                update["description"] = description.Trim();

            var resultIsRequired = existingIsRequired;
            var resultHint = existingHint;
            var resultLearnMoreUrl = existingLearnMoreUrl;
            var resultInputControlConfig = existingInputControlConfig;

            if (advanced?.HasIsRequired == true && advanced.IsRequired.HasValue)
            {
                update["isrequired"] = advanced.IsRequired.Value;
                resultIsRequired = advanced.IsRequired.Value;
            }
            if (advanced?.HasHint == true)
            {
                var nextHint = string.IsNullOrWhiteSpace(advanced.Hint) ? null : advanced.Hint.Trim();
                update["hint"] = nextHint;
                resultHint = nextHint;
            }
            if (advanced?.HasLearnMoreUrl == true)
            {
                var nextUrl = string.IsNullOrWhiteSpace(advanced.LearnMoreUrl) ? null : advanced.LearnMoreUrl.Trim();
                update["learnmoreurl"] = nextUrl;
                resultLearnMoreUrl = nextUrl;
            }
            if (advanced?.HasInputControlConfig == true)
            {
                var nextCfg = string.IsNullOrWhiteSpace(normalizedConfigJson) ? null : normalizedConfigJson;
                update["inputcontrolconfig"] = nextCfg;
                resultInputControlConfig = nextCfg;
            }

            var hasDefChanges = update.Attributes.Count > 0;
            var hasValueChange = !string.IsNullOrWhiteSpace(currentValue);

            if (!hasDefChanges && !hasValueChange)
                return Error(
                    $"Nothing to update for environment variable '{variableName}'.",
                    "Provide at least one of: display_name, default_value, value, description, is_required, hint, learn_more_url, input_control_config. Empty value never clears the current value — use action='clear' to remove it.");

            var parts = new List<string>();
            if (hasDefChanges) parts.Add("definition");
            if (hasValueChange) parts.Add("current value");
            var changeSummary = string.Join(" + ", parts);

            if (_options.DryRun)
                return DryRun($"Would UPDATE environment variable '{variableName}' ({changeSummary}).", new ManageEnvironmentVariableResult
                {
                    Action = "update",
                    Status = "not_executed",
                    VariableName = variableName,
                    DisplayName = displayName,
                    DefaultValue = MaskIfSecret(existingType, defaultValue),
                    CurrentValue = MaskIfSecret(existingType, currentValue),
                    Description = description,
                    IsRequired = advanced?.HasIsRequired == true ? resultIsRequired : null,
                    Hint = advanced?.HasHint == true ? resultHint : null,
                    LearnMoreUrl = advanced?.HasLearnMoreUrl == true ? resultLearnMoreUrl : null,
                    InputControlConfig = advanced?.HasInputControlConfig == true ? ParseInputControlConfigElement(resultInputControlConfig) : null,
                    Published = false
                });

            if (hasDefChanges)
                DataverseMutationExecutor.Update(_context, _orgService, update);

            var curVal = "";
            if (hasValueChange)
            {
                UpsertCurrentValue(defId, currentValue);
                curVal = currentValue;
            }
            else
            {
                curVal = GetSingleCurrentValue(defId) ?? "";
            }

            var structured = new ManageEnvironmentVariableResult
            {
                Action = "updated",
                VariableName = variableName,
                DisplayName = string.IsNullOrEmpty(existingDisplayName) ? null : existingDisplayName,
                Type = existingType,
                DefaultValue = string.IsNullOrEmpty(existingDefault) ? null : MaskIfSecret(existingType, existingDefault),
                CurrentValue = string.IsNullOrEmpty(curVal) ? null : MaskIfSecret(existingType, curVal),
                IsRequired = resultIsRequired,
                Hint = string.IsNullOrEmpty(resultHint) ? null : resultHint,
                LearnMoreUrl = string.IsNullOrEmpty(resultLearnMoreUrl) ? null : resultLearnMoreUrl,
                InputControlConfig = ParseInputControlConfigElement(resultInputControlConfig)
            };

            return Success($"Updated environment variable '{variableName}' ({changeSummary}).", structured);
        }

        private async Task<CallToolResult> HandleClearAsync(string variableName, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(variableName))
                return Error("variable_name is required for 'clear'.",
                    "Use manage_admin(resource='env_var', action='list') to see all environment variables.");

            cancellationToken.ThrowIfCancellationRequested();
            var resolved = ResolveDefinitionInput(variableName);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], "Use manage_admin(resource='env_var', action='list') to see all environment variables.");
            var def = resolved.Definition;
            variableName = resolved.SchemaName;

            var defId = def.Id;
            var existingDisplayName = def.GetAttributeValue<string>("displayname") ?? "";
            var existingType = GetVariableTypeLabel(def.GetAttributeValue<OptionSetValue>("type"));
            var existingDefault = def.GetAttributeValue<string>("defaultvalue") ?? "";

            var existingValueRow = GetSingleCurrentValueEntity(defId);
            if (existingValueRow == null)
            {
                return Success($"Environment variable '{variableName}' has no current override value (already using default).", new ManageEnvironmentVariableResult
                {
                    Action = "clear",
                    Status = "no_changes",
                    VariableName = variableName,
                    DisplayName = string.IsNullOrEmpty(existingDisplayName) ? null : existingDisplayName,
                    Type = existingType,
                    DefaultValue = string.IsNullOrEmpty(existingDefault) ? null : MaskIfSecret(existingType, existingDefault),
                    ValueCleared = false
                });
            }

            if (existingValueRow.GetAttributeValue<bool?>("ismanaged") == true)
                return Error($"Current value of environment variable '{variableName}' is managed and cannot be cleared directly.",
                    "Update or remove the owning managed solution instead.");

            if (_options.DryRun)
                return DryRun($"Would CLEAR current value of environment variable '{variableName}' (reverts to default).", new ManageEnvironmentVariableResult
                {
                    Action = "clear",
                    Status = "not_executed",
                    VariableName = variableName,
                    DisplayName = existingDisplayName,
                    Type = existingType,
                    DefaultValue = MaskIfSecret(existingType, existingDefault),
                    ValueCleared = true,
                    Published = false
                });

            var envNameClear = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
            var clearBlocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.BypassElicitation,
                $"Clear current value of environment variable \"{existingDisplayName}\" ({variableName}) in {envNameClear}?\n" +
                "Reverts to its default value (may affect apps/flows). Backup saved automatically.",
                "confirmClearEnvVar",
                "Yes, clear value",
                $"Clearing environment variable '{variableName}'",
                cancelledResult: new ManageEnvironmentVariableResult { Action = "clear", Status = "not_confirmed", VariableName = variableName, DisplayName = existingDisplayName, Type = existingType },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (clearBlocked != null) return clearBlocked;

            cancellationToken.ThrowIfCancellationRequested();
            var existingCurrentVal = existingValueRow.GetAttributeValue<string>("value") ?? "";
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                WorkspaceFolder,
                envNameClear,
                McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost),
                tool: "manage_admin",
                resource: "env_var",
                action: "clear",
                objectId: defId,
                objectName: variableName,
                undoSupported: true,
                suffixWithExt: "clear.envvar.json",
                data: new
                {
                    action = "clear",
                    savedAtUtc = DateTimeOffset.UtcNow,
                    environment = envNameClear,
                    definitionId = defId,
                    valueId = existingValueRow.Id,
                    schemaName = variableName,
                    displayName = existingDisplayName,
                    type = existingType,
                    defaultValue = MaskIfSecret(existingType, existingDefault),
                    currentValue = MaskIfSecret(existingType, existingCurrentVal)
                });

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 30, $"Clearing current value of environment variable '{variableName}'...", cancellationToken).ConfigureAwait(false);
            DataverseMutationExecutor.Delete(_context, _orgService, "environmentvariablevalue", existingValueRow.Id);
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Cleared current value of environment variable '{variableName}'.", cancellationToken).ConfigureAwait(false);

            var structured = new ManageEnvironmentVariableResult
            {
                Action = "cleared",
                VariableName = variableName,
                DisplayName = string.IsNullOrEmpty(existingDisplayName) ? null : existingDisplayName,
                Type = existingType,
                DefaultValue = string.IsNullOrEmpty(existingDefault) ? null : MaskIfSecret(existingType, existingDefault),
                ValueCleared = true,
                BackupPath = backupPath
            };

            return Success($"Cleared current value of environment variable '{variableName}' (reverts to default). Backup saved to '{backupPath}'.", structured);
        }

        private async Task<CallToolResult> HandleDeleteAsync(string variableName, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(variableName))
                return Error("variable_name is required for 'delete'.",
                    "Use manage_admin(resource='env_var', action='list') to see all environment variables.");

            cancellationToken.ThrowIfCancellationRequested();
            var resolved = ResolveDefinitionInput(variableName);
            if (!string.IsNullOrEmpty(resolved.Error))
                return Error(resolved.Error.Split("\r\n")[0], "Use manage_admin(resource='env_var', action='list') to see all environment variables.");
            var def = resolved.Definition;
            variableName = resolved.SchemaName;

            var defId = def.Id;
            var existingDisplayName = def.GetAttributeValue<string>("displayname") ?? "";
            var existingType = GetVariableTypeLabel(def.GetAttributeValue<OptionSetValue>("type"));
            var existingDefault = def.GetAttributeValue<string>("defaultvalue") ?? "";
            var existingDescription = def.GetAttributeValue<string>("description") ?? "";
            var existingIsRequired = def.Contains("isrequired") ? def.GetAttributeValue<bool?>("isrequired") : null;
            var existingHint = def.GetAttributeValue<string>("hint") ?? "";
            var existingLearnMoreUrl = def.GetAttributeValue<string>("learnmoreurl") ?? "";
            var existingInputControlConfig = def.GetAttributeValue<string>("inputcontrolconfig") ?? "";

            // Fast-fail managed check BEFORE touching any value row, DryRun, or Elicitation.
            if (def.GetAttributeValue<bool?>("ismanaged") == true)
                return Error($"Managed environment variable '{variableName}' cannot be deleted.",
                    "Uninstall the managed solution that owns this environment variable instead.");

            var existingValueRow = GetSingleCurrentValueEntity(defId);
            if (existingValueRow?.GetAttributeValue<bool?>("ismanaged") == true)
                return Error($"Environment variable '{variableName}' has a managed value record and cannot be deleted.",
                    "Uninstall the managed solution that owns this environment variable instead.");

            // Fast-fail dependency check (ComponentType = 380) BEFORE deleting current value to prevent partial corruption.
            cancellationToken.ThrowIfCancellationRequested();
            var depCheck = McpDeletePipeline.CheckDependenciesForDelete(_orgService, EnvVarDefinitionComponentType, defId);
            if (depCheck.HasBlockers)
                return McpDeletePipeline.BuildDependencyBlockedError(
                    $"Environment variable '{variableName}'",
                    depCheck,
                    extraGuidance: "Remove references from Cloud Flows, Canvas Apps, or other components first.");

            if (_options.DryRun)
                return DryRun($"Would DELETE environment variable '{variableName}' (a JSON backup would be saved first; no deletion dependencies found).", new ManageEnvironmentVariableResult
                {
                    Action = "delete",
                    Status = "not_executed",
                    VariableName = variableName,
                    DisplayName = existingDisplayName,
                    Type = existingType,
                    Published = false
                });

            var envNameDel = string.IsNullOrWhiteSpace(EnvironmentLabel) ? "default" : EnvironmentLabel;
            var deleteBlocked = await InteractiveConfirmation.ConfirmAsync(
                AskUser, _context.BypassElicitation,
                $"Delete environment variable \"{existingDisplayName}\" ({variableName}) in {envNameDel}?\n" +
                "Deletes both definition and current value. Backup saved automatically.",
                "confirmDeleteEnvVar",
                "Yes, delete variable",
                $"Deleting environment variable '{variableName}'",
                cancelledResult: new ManageEnvironmentVariableResult { Action = "delete", Status = "not_confirmed", VariableName = variableName, DisplayName = existingDisplayName, Type = existingType },
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (deleteBlocked != null) return deleteBlocked;

            cancellationToken.ThrowIfCancellationRequested();
            var existingCurrentVal = existingValueRow?.GetAttributeValue<string>("value") ?? "";
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                WorkspaceFolder,
                envNameDel,
                McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost),
                tool: "manage_admin",
                resource: "env_var",
                action: "delete",
                objectId: defId,
                objectName: variableName,
                undoSupported: true,
                suffixWithExt: "delete.envvar.json",
                data: new
                {
                    action = "delete",
                    savedAtUtc = DateTimeOffset.UtcNow,
                    environment = envNameDel,
                    definitionId = defId,
                    valueId = existingValueRow?.Id,
                    schemaName = variableName,
                    displayName = existingDisplayName,
                    description = existingDescription,
                    type = existingType,
                    defaultValue = MaskIfSecret(existingType, existingDefault),
                    currentValue = MaskIfSecret(existingType, existingCurrentVal),
                    isRequired = existingIsRequired,
                    hint = existingHint,
                    learnMoreUrl = existingLearnMoreUrl,
                    inputControlConfig = existingInputControlConfig
                });

            var reporter = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(reporter, 25, $"Deleting environment variable '{variableName}'...", cancellationToken).ConfigureAwait(false);
            if (existingValueRow != null)
                DataverseMutationExecutor.Delete(_context, _orgService, "environmentvariablevalue", existingValueRow.Id);
            DataverseMutationExecutor.Delete(_context, _orgService, "environmentvariabledefinition", defId);
            await McpDeletePipeline.ReportStageAsync(reporter, 100, $"Deleted environment variable '{variableName}'.", cancellationToken).ConfigureAwait(false);

            var structured = new ManageEnvironmentVariableResult
            {
                Action = "deleted",
                VariableName = variableName,
                DisplayName = string.IsNullOrEmpty(existingDisplayName) ? null : existingDisplayName,
                Type = existingType,
                BackupPath = backupPath
            };

            return Success($"Deleted environment variable '{variableName}'. Backup saved to '{backupPath}'.", structured);
        }

        private CallToolResult HandleUndo(string backupPathInput, string solutionName)
        {
            var currentHost = McpUndoPipeline.ResolveHost(_orgService, EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                WorkspaceFolder,
                expectedResource: "env_var",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".envvar.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            var backupAction = (loaded.Envelope.Action ?? McpUndoPipeline.GetString(data, "action") ?? "delete").Trim().ToLowerInvariant();
            var defId = McpUndoPipeline.GetGuid(data, "definitionId") ?? Guid.Empty;
            var valueId = McpUndoPipeline.GetGuid(data, "valueId") ?? Guid.Empty;
            var schemaName = McpUndoPipeline.GetString(data, "schemaName");
            var displayName = McpUndoPipeline.GetString(data, "displayName");
            var description = McpUndoPipeline.GetString(data, "description");
            var typeLabel = McpUndoPipeline.GetString(data, "type") ?? "String";
            var defaultValue = McpUndoPipeline.GetString(data, "defaultValue");
            var currentValue = McpUndoPipeline.GetString(data, "currentValue");
            var isRequired = GetOptionalBool(data, "isRequired");
            var hint = McpUndoPipeline.GetString(data, "hint");
            var learnMoreUrl = McpUndoPipeline.GetString(data, "learnMoreUrl");
            var inputControlConfig = McpUndoPipeline.GetString(data, "inputControlConfig");
            var isSecret = string.Equals(typeLabel, "Secret", StringComparison.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(schemaName))
                return Error($"Backup file '{loaded.ResolvedPath}' is missing 'schemaName'.");

            if (backupAction == "clear")
            {
                if (isSecret)
                    return Error($"Cannot undo 'clear' for Secret environment variable '{schemaName}' from backup because secret values are masked in backups.",
                        "Re-set the secret reference manually via manage_admin(resource='env_var', action='update').");

                var existingDef = RetrieveDefinition(schemaName);
                var targetDefId = existingDef?.Id ?? defId;
                if (targetDefId == Guid.Empty)
                    return Error($"Environment variable definition '{schemaName}' was not found.",
                        "Re-create the definition first before restoring its override value.");

                if (_options.DryRun || _context.MutationsBlocked)
                    return DryRun($"Would UNDO clear — re-create override value for environment variable '{schemaName}' from '{loaded.ResolvedPath}'.",
                        new ManageEnvironmentVariableResult { Action = "undo", Status = "not_executed", VariableName = schemaName, DisplayName = displayName, Type = typeLabel, BackupPath = loaded.ResolvedPath });

                var valEntity = new Entity("environmentvariablevalue")
                {
                    ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", targetDefId),
                    ["value"] = currentValue ?? ""
                };
                DevKitWorkspaceHelper.TryCreateWithOriginalGuid(_context, _orgService, valEntity, valueId, out _, out _);

                return Success($"Undid clear — restored current value of environment variable '{schemaName}' from '{loaded.ResolvedPath}'.",
                    new ManageEnvironmentVariableResult
                    {
                        Action = "undo",
                        Status = "undone",
                        VariableName = schemaName,
                        DisplayName = string.IsNullOrEmpty(displayName) ? null : displayName,
                        Type = typeLabel,
                        DefaultValue = string.IsNullOrEmpty(defaultValue) ? null : defaultValue,
                        CurrentValue = currentValue,
                        BackupPath = loaded.ResolvedPath
                    });
            }

            // Undo delete -> recreate definition + optional value
            var typeCode = ParseVariableTypeCode(typeLabel);
            string resolvedSolution = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                var sol = SolutionResolverHelper.Resolve(_orgService, solutionName.Trim(), requireUnmanaged: true);
                if (!sol.IsSuccess)
                    return Error(sol.Error.Split("\r\n")[0], "Use inspect_metadata(resource='solution_components') to find valid unmanaged solution names.");
                resolvedSolution = sol.UniqueName;
            }

            if (_options.DryRun || _context.MutationsBlocked)
                return DryRun($"Would UNDO delete (re-create) environment variable '{schemaName}' ({defId:D}, type={typeLabel}) from '{loaded.ResolvedPath}'." +
                    (isSecret ? " NOTE: Secret values were masked in backup and must be re-entered manually." : ""),
                    new ManageEnvironmentVariableResult { Action = "undo", Status = "not_executed", VariableName = schemaName, DisplayName = displayName, Type = typeLabel, BackupPath = loaded.ResolvedPath });

            var defEntity = new Entity("environmentvariabledefinition")
            {
                ["schemaname"] = schemaName,
                ["displayname"] = string.IsNullOrWhiteSpace(displayName) ? schemaName : displayName,
                ["type"] = new OptionSetValue(typeCode)
            };
            if (!string.IsNullOrEmpty(description)) defEntity["description"] = description;
            if (!isSecret && !string.IsNullOrEmpty(defaultValue)) defEntity["defaultvalue"] = defaultValue;
            if (isRequired.HasValue) defEntity["isrequired"] = isRequired.Value;
            if (!string.IsNullOrEmpty(hint)) defEntity["hint"] = hint;
            if (!string.IsNullOrEmpty(learnMoreUrl)) defEntity["learnmoreurl"] = learnMoreUrl;
            if (!string.IsNullOrEmpty(inputControlConfig)) defEntity["inputcontrolconfig"] = inputControlConfig;

            var createdDefId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                _context, _orgService, defEntity, defId,
                out var reusedOriginalGuid, out var fallbackWarning);

            if (!string.IsNullOrWhiteSpace(resolvedSolution))
                SolutionComponentCreateHelper.AddExistingComponent(_context, _orgService, createdDefId, EnvVarDefinitionComponentType, resolvedSolution);

            var restoredValue = false;
            if (!isSecret && !string.IsNullOrEmpty(currentValue))
            {
                var valEntity = new Entity("environmentvariablevalue")
                {
                    ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", createdDefId),
                    ["value"] = currentValue
                };
                DevKitWorkspaceHelper.TryCreateWithOriginalGuid(_context, _orgService, valEntity, valueId, out _, out _);
                restoredValue = true;
            }

            var secretNote = isSecret
                ? " WARNING: Secret type — definition recreated without secret values (masked in backup); re-bind Azure Key Vault secret via action='update'."
                : "";
            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdDefId:D}) preserved"
                : $"assigned NEW ID ({createdDefId:D}; original {defId:D} fallback)";
            return Success(
                $"Undid delete — re-created environment variable '{schemaName}' ({guidSummary}) from '{loaded.ResolvedPath}'{(restoredValue ? " with current value" : "")}.{secretNote}" +
                (!string.IsNullOrWhiteSpace(fallbackWarning) ? $" {fallbackWarning}" : ""),
                new ManageEnvironmentVariableResult
                {
                    Action = "undo",
                    Status = "undone",
                    VariableName = schemaName,
                    DisplayName = string.IsNullOrEmpty(displayName) ? null : displayName,
                    Type = typeLabel,
                    DefaultValue = isSecret ? null : (string.IsNullOrEmpty(defaultValue) ? null : defaultValue),
                    CurrentValue = restoredValue ? currentValue : null,
                    IsRequired = isRequired,
                    Hint = string.IsNullOrEmpty(hint) ? null : hint,
                    LearnMoreUrl = string.IsNullOrEmpty(learnMoreUrl) ? null : learnMoreUrl,
                    InputControlConfig = ParseInputControlConfigElement(inputControlConfig),
                    BackupPath = loaded.ResolvedPath
                });
        }

        private static int ParseVariableTypeCode(string typeLabel) => (typeLabel ?? "").Trim().ToLowerInvariant() switch
        {
            "string" => 100000000,
            "number" => 100000001,
            "boolean" => 100000002,
            "json" => 100000003,
            "datasource" or "data source" => 100000004,
            "secret" => 100000005,
            _ => 100000000
        };

        #region Dataverse Operations

        private Entity RetrieveDefinition(string schemaName)
        {
            var query = new QueryExpression("environmentvariabledefinition")
            {
                ColumnSet = new ColumnSet("schemaname", "displayname", "type", "defaultvalue", "description", "isrequired", "hint", "learnmoreurl", "inputcontrolconfig"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("schemaname", ConditionOperator.Equal, schemaName)
                    }
                },
                TopCount = 1
            };

            var result = _orgService.RetrieveMultiple(query);
            return result.Entities.FirstOrDefault();
        }

        private Dictionary<Guid, string> GetCurrentValues(List<Guid> definitionIds)
        {
            var dict = new Dictionary<Guid, string>();
            if (definitionIds.Count == 0) return dict;

            var query = new QueryExpression("environmentvariablevalue")
            {
                ColumnSet = new ColumnSet("value", "environmentvariabledefinitionid"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("environmentvariabledefinitionid", ConditionOperator.In, definitionIds.Cast<object>().ToArray())
                    }
                }
            };

            var result = _orgService.RetrieveMultiple(query);
            foreach (var entity in result.Entities)
            {
                var defRef = entity.GetAttributeValue<EntityReference>("environmentvariabledefinitionid");
                if (defRef != null)
                {
                    dict[defRef.Id] = entity.GetAttributeValue<string>("value") ?? "";
                }
            }

            return dict;
        }

        private Entity GetSingleCurrentValueEntity(Guid definitionId)
        {
            var query = new QueryExpression("environmentvariablevalue")
            {
                ColumnSet = new ColumnSet("environmentvariablevalueid", "value", "ismanaged"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("environmentvariabledefinitionid", ConditionOperator.Equal, definitionId)
                    }
                },
                TopCount = 1
            };

            var result = _orgService.RetrieveMultiple(query);
            return result.Entities.FirstOrDefault();
        }

        private string GetSingleCurrentValue(Guid definitionId) =>
            GetSingleCurrentValueEntity(definitionId)?.GetAttributeValue<string>("value");

        private void UpsertCurrentValue(Guid definitionId, string value)
        {
            var query = new QueryExpression("environmentvariablevalue")
            {
                ColumnSet = new ColumnSet("environmentvariablevalueid"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("environmentvariabledefinitionid", ConditionOperator.Equal, definitionId)
                    }
                },
                TopCount = 1
            };

            var result = _orgService.RetrieveMultiple(query);
            if (result.Entities.Count > 0)
            {
                var existing = result.Entities[0];
                existing["value"] = value;
                DataverseMutationExecutor.Update(_context, _orgService, existing);
            }
            else
            {
                var newValue = new Entity("environmentvariablevalue")
                {
                    ["value"] = value,
                    ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", definitionId)
                };
                DataverseMutationExecutor.Create(_context, _orgService, newValue);
            }
        }

        private void DeleteCurrentValue(Guid definitionId)
        {
            var query = new QueryExpression("environmentvariablevalue")
            {
                ColumnSet = new ColumnSet("environmentvariablevalueid"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("environmentvariabledefinitionid", ConditionOperator.Equal, definitionId)
                    }
                },
                TopCount = 1
            };

            var result = _orgService.RetrieveMultiple(query);
            if (result.Entities.Count > 0)
            {
                DataverseMutationExecutor.Delete(_context, _orgService, "environmentvariablevalue", result.Entities[0].Id);
            }
        }

        #endregion

        #region Helpers

        private static string BuildListFetchXml(string solutionName, int maxRecords)
        {
            if (string.IsNullOrWhiteSpace(solutionName))
            {
                return $@"<fetch top='{maxRecords}'>
  <entity name='environmentvariabledefinition'>
    <attribute name='schemaname' />
    <attribute name='displayname' />
    <attribute name='type' />
    <attribute name='defaultvalue' />
    <attribute name='isrequired' />
    <order attribute='schemaname' />
  </entity>
</fetch>";
            }

            return $@"<fetch top='{maxRecords}'>
  <entity name='environmentvariabledefinition'>
    <attribute name='schemaname' />
    <attribute name='displayname' />
    <attribute name='type' />
    <attribute name='defaultvalue' />
    <attribute name='isrequired' />
    <order attribute='schemaname' />
    <link-entity name='solutioncomponent' from='objectid' to='environmentvariabledefinitionid'>
      <link-entity name='solution' from='solutionid' to='solutionid'>
        <filter>
          <condition attribute='uniquename' operator='eq' value='{EscapeXml(solutionName)}' />
        </filter>
      </link-entity>
    </link-entity>
  </entity>
</fetch>";
        }

        private CallToolResult ValidateAdvancedOptions(int typeCode, bool effectiveIsRequired, EnvVarAdvancedInput advanced, out string normalizedConfigJson)
        {
            normalizedConfigJson = null;
            if (advanced == null)
                return null;

            if (advanced.HasIsRequired && !advanced.IsRequired.HasValue)
                return Error("is_required must be a boolean (true or false).");

            if (advanced.HasHint && !string.IsNullOrWhiteSpace(advanced.Hint))
            {
                var trimmedHint = advanced.Hint.Trim();
                if (typeCode != 100000000)
                    return Error("hint is only supported for 'string' environment variables.",
                        "Omit hint for non-string types, or pass empty string/null on update to clear.");
                if (trimmedHint.Length > 2000)
                    return Error($"hint cannot exceed 2000 characters (got {trimmedHint.Length}).");
            }

            if (advanced.HasLearnMoreUrl && !string.IsNullOrWhiteSpace(advanced.LearnMoreUrl))
            {
                var trimmedUrl = advanced.LearnMoreUrl.Trim();
                if (trimmedUrl.Length > 2000)
                    return Error($"learn_more_url cannot exceed 2000 characters (got {trimmedUrl.Length}).");
                if (!Uri.TryCreate(trimmedUrl, UriKind.Absolute, out var uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    return Error($"Invalid learn_more_url '{trimmedUrl}'.",
                        "Provide an absolute http:// or https:// URL.");
            }

            if (advanced.HasInputControlConfig && !string.IsNullOrWhiteSpace(advanced.InputControlConfig))
            {
                var rawConfig = advanced.InputControlConfig.Trim();
                if (rawConfig.Length > 10000)
                    return Error($"input_control_config cannot exceed 10000 characters (got {rawConfig.Length}).");

                JsonDocument doc;
                try
                {
                    doc = JsonDocument.Parse(rawConfig);
                }
                catch (JsonException ex)
                {
                    return Error($"Invalid input_control_config JSON: {ex.Message}",
                        "Provide a valid JSON object matching Dataverse inputcontrolconfig ({ inputcontroltype, control, validation }).");
                }

                using (doc)
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                        return Error("input_control_config must be a JSON object.",
                            "Example: {\"control\":{\"customerrormessage\":\"...\"},\"validation\":{\"minlength\":1,\"regex\":\"^https://\"}}.");

                    var root = doc.RootElement;
                    string controlType = null;
                    if (TryGetPropertyIgnoreCase(root, "inputcontroltype", out var ctEl) && ctEl.ValueKind != JsonValueKind.Null)
                    {
                        if (ctEl.ValueKind != JsonValueKind.String)
                            return Error("input_control_config.inputcontroltype must be a string.");
                        controlType = ctEl.GetString()?.Trim().ToLowerInvariant();
                        if (typeCode == 100000002) // Boolean
                        {
                            if (controlType is not ("dropdown" or "toggle"))
                                return Error($"Invalid inputcontroltype '{ctEl.GetString()}' for 'boolean' environment variable.",
                                    "Valid values for boolean: 'dropdown', 'toggle'.");
                        }
                        else if (typeCode == 100000001) // Number
                        {
                            if (controlType is not ("textbox" or "slider"))
                                return Error($"Invalid inputcontroltype '{ctEl.GetString()}' for 'number' environment variable.",
                                    "Valid values for number: 'textbox', 'slider'.");
                        }
                        else
                        {
                            return Error($"inputcontroltype '{ctEl.GetString()}' is not supported for '{GetTypeLabel(typeCode)}' environment variables.",
                                "inputcontroltype is supported for 'boolean' ('dropdown'/'toggle') and 'number' ('textbox'/'slider').");
                        }
                    }

                    if (TryGetPropertyIgnoreCase(root, "validation", out var valEl) && valEl.ValueKind != JsonValueKind.Null)
                    {
                        if (valEl.ValueKind != JsonValueKind.Object)
                            return Error("input_control_config.validation must be a JSON object.");

                        int? minLength = null;
                        int? maxLength = null;
                        if (TryGetPropertyIgnoreCase(valEl, "minlength", out var minLenEl) && minLenEl.ValueKind != JsonValueKind.Null)
                        {
                            if (!TryGetNonNegativeInt(minLenEl, out var parsedMinLen))
                                return Error("input_control_config.validation.minlength must be a non-negative integer.");
                            minLength = parsedMinLen;
                        }
                        if (TryGetPropertyIgnoreCase(valEl, "maxlength", out var maxLenEl) && maxLenEl.ValueKind != JsonValueKind.Null)
                        {
                            if (!TryGetNonNegativeInt(maxLenEl, out var parsedMaxLen))
                                return Error("input_control_config.validation.maxlength must be a non-negative integer.");
                            maxLength = parsedMaxLen;
                        }
                        if (minLength.HasValue && maxLength.HasValue && minLength.Value > maxLength.Value)
                            return Error($"input_control_config.validation.minlength ({minLength.Value}) cannot be greater than maxlength ({maxLength.Value}).");
                        if (effectiveIsRequired && minLength == 0)
                            return Error("A required environment variable cannot have validation.minlength of 0.",
                                "Set validation.minlength to at least 1, or omit it.");

                        if (TryGetPropertyIgnoreCase(valEl, "regex", out var regexEl) && regexEl.ValueKind != JsonValueKind.Null)
                        {
                            if (regexEl.ValueKind != JsonValueKind.String)
                                return Error("input_control_config.validation.regex must be a string.");
                            var pattern = regexEl.GetString();
                            if (!string.IsNullOrEmpty(pattern))
                            {
                                try { _ = new Regex(pattern); }
                                catch (ArgumentException ex)
                                {
                                    return Error($"Invalid regular expression in input_control_config.validation.regex: {ex.Message}");
                                }
                            }
                        }

                        double? valMin = null;
                        double? valMax = null;
                        if (TryGetPropertyIgnoreCase(valEl, "minvalue", out var vMinEl) && vMinEl.ValueKind != JsonValueKind.Null)
                        {
                            if (vMinEl.ValueKind != JsonValueKind.Number || !vMinEl.TryGetDouble(out var d))
                                return Error("input_control_config.validation.minvalue must be a number.");
                            valMin = d;
                        }
                        if (TryGetPropertyIgnoreCase(valEl, "maxvalue", out var vMaxEl) && vMaxEl.ValueKind != JsonValueKind.Null)
                        {
                            if (vMaxEl.ValueKind != JsonValueKind.Number || !vMaxEl.TryGetDouble(out var d))
                                return Error("input_control_config.validation.maxvalue must be a number.");
                            valMax = d;
                        }
                        if (valMin.HasValue && valMax.HasValue && valMin.Value > valMax.Value)
                            return Error($"input_control_config.validation.minvalue ({valMin.Value}) cannot be greater than maxvalue ({valMax.Value}).");

                        if (TryGetPropertyIgnoreCase(valEl, "maxdecimalplaces", out var decEl) && decEl.ValueKind != JsonValueKind.Null)
                        {
                            if (!TryGetNonNegativeInt(decEl, out _))
                                return Error("input_control_config.validation.maxdecimalplaces must be a non-negative integer.");
                        }
                    }

                    double? ctrlMin = null;
                    double? ctrlMax = null;
                    double? ctrlStep = null;
                    if (TryGetPropertyIgnoreCase(root, "control", out var ctrlEl) && ctrlEl.ValueKind != JsonValueKind.Null)
                    {
                        if (ctrlEl.ValueKind != JsonValueKind.Object)
                            return Error("input_control_config.control must be a JSON object.");

                        if (TryGetPropertyIgnoreCase(ctrlEl, "minvalue", out var cMinEl) && cMinEl.ValueKind != JsonValueKind.Null)
                        {
                            if (cMinEl.ValueKind != JsonValueKind.Number || !cMinEl.TryGetDouble(out var d))
                                return Error("input_control_config.control.minvalue must be a number.");
                            ctrlMin = d;
                        }
                        if (TryGetPropertyIgnoreCase(ctrlEl, "maxvalue", out var cMaxEl) && cMaxEl.ValueKind != JsonValueKind.Null)
                        {
                            if (cMaxEl.ValueKind != JsonValueKind.Number || !cMaxEl.TryGetDouble(out var d))
                                return Error("input_control_config.control.maxvalue must be a number.");
                            ctrlMax = d;
                        }
                        if (TryGetPropertyIgnoreCase(ctrlEl, "step", out var cStepEl) && cStepEl.ValueKind != JsonValueKind.Null)
                        {
                            if (cStepEl.ValueKind != JsonValueKind.Number || !cStepEl.TryGetDouble(out var d) || d <= 0)
                                return Error("input_control_config.control.step must be a positive number.");
                            ctrlStep = d;
                        }
                        if (ctrlMin.HasValue && ctrlMax.HasValue && ctrlMin.Value > ctrlMax.Value)
                            return Error($"input_control_config.control.minvalue ({ctrlMin.Value}) cannot be greater than maxvalue ({ctrlMax.Value}).");

                        if (TryGetPropertyIgnoreCase(ctrlEl, "customerrormessage", out var errMsgEl) &&
                            errMsgEl.ValueKind != JsonValueKind.Null && errMsgEl.ValueKind != JsonValueKind.String)
                            return Error("input_control_config.control.customerrormessage must be a string.");
                    }

                    if (controlType == "slider")
                    {
                        if (!ctrlMin.HasValue || !ctrlMax.HasValue || !ctrlStep.HasValue)
                            return Error("Slider inputcontroltype requires control.minvalue, control.maxvalue, and control.step.",
                                "Example: {\"inputcontroltype\":\"slider\",\"control\":{\"minvalue\":0,\"maxvalue\":100,\"step\":5}}.");
                        if (ctrlMin.Value >= ctrlMax.Value)
                            return Error($"Slider control.minvalue ({ctrlMin.Value}) must be less than control.maxvalue ({ctrlMax.Value}).");
                    }

                    normalizedConfigJson = JsonSerializer.Serialize(root);
                    if (normalizedConfigJson.Length > 10000)
                        return Error($"input_control_config cannot exceed 10000 characters (got {normalizedConfigJson.Length}).");
                }
            }

            return null;
        }

        private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
        {
            foreach (var prop in obj.EnumerateObject())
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

        private static bool TryGetNonNegativeInt(JsonElement el, out int value)
        {
            value = 0;
            return el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out value) && value >= 0;
        }

        private static JsonElement? ParseInputControlConfigElement(string rawJson)
        {
            if (string.IsNullOrWhiteSpace(rawJson))
                return null;
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return JsonSerializer.SerializeToElement(rawJson);
            }
        }

        private static bool? GetOptionalBool(JsonElement data, string propertyName)
        {
            if (data.ValueKind != JsonValueKind.Object)
                return null;
            if (!data.TryGetProperty(propertyName, out var prop))
                return null;
            return prop.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => null
            };
        }

        // Rule: secret-type values never appear in Content/structured output
        private static string MaskIfSecret(string typeLabel, string value) =>
            string.IsNullOrEmpty(value) || typeLabel != "Secret" ? value : "(secret)";

        private static string GetVariableTypeLabel(OptionSetValue typeValue)
        {
            if (typeValue == null) return "Unknown";
            return GetTypeLabel(typeValue.Value);
        }

        private static string GetTypeLabel(int typeValue) => typeValue switch
        {
            100000000 => "String",
            100000001 => "Number",
            100000002 => "Boolean",
            100000003 => "JSON",
            100000004 => "DataSource",
            100000005 => "Secret",
            _ => "Unknown"
        };

        private static int MapType(string type) => type switch
        {
            "string" => 100000000,
            "number" => 100000001,
            "boolean" => 100000002,
            "json" => 100000003,
            "datasource" => 100000004,
            "secret" => 100000005,
            _ => -1
        };

        private (Entity Definition, string SchemaName, string Error) ResolveDefinitionInput(string variableName)
        {
            var trimmed = variableName?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                return (null, null, "variable_name is required.");

            var resolved = DisplayNameFirstResolver.ResolveEnvironmentVariableDefinition(_orgService, trimmed, "manage_admin(resource='env_var')");
            if (!resolved.IsSuccess)
                return (null, null, $"variable_name '{trimmed}': {resolved.Error}");

            var schemaName = resolved.Value.GetAttributeValue<string>("schemaname") ?? resolved.CanonicalName ?? trimmed;
            return (resolved.Value, schemaName, null);
        }

        private static string EscapeXml(string input)
        {
            if (string.IsNullOrEmpty(input)) return input;
            return input
                .Replace("&", "&amp;")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;")
                .Replace("\"", "&quot;")
                .Replace("'", "&apos;");
        }

        #endregion
    }
}
