#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    /// <summary>
    /// DEVKIT-INTEGRATION-001 (L574.1): Service Endpoint lifecycle management
    /// (<c>list</c>, <c>detail</c>, <c>check_steps</c>, <c>register</c>, <c>update</c>, <c>unregister</c>)
    /// for <c>manage_admin(resource='service_endpoint')</c>.
    /// Supports Azure Service Bus Queue (2/6), Topic (5), Event Hub (7), and Webhook (8) only.
    /// Never reads or echoes <c>authvalue</c>, <c>saskey</c>, or <c>sastoken</c>, and never invokes
    /// <c>TriggerServiceEndpointCheck</c> or sends live events.
    /// </summary>
    internal static class ServiceEndpointOperations
    {
        internal const string ServiceEndpointEntity = "serviceendpoint";
        internal const string SdkMessageProcessingStepEntity = "sdkmessageprocessingstep";
        internal const string RedactedPlaceholder = "[REDACTED]";

        internal const int ContractQueue = 2;
        internal const int ContractTopic = 5;
        internal const int ContractPersistentQueue = 6;
        internal const int ContractEventHub = 7;
        internal const int ContractWebhook = 8;

        internal const int AuthTypeAcs = 1;
        internal const int AuthTypeSasKey = 2;
        internal const int AuthTypeSasToken = 3;
        internal const int AuthTypeWebhookKey = 4;
        internal const int AuthTypeHttpHeader = 5;
        internal const int AuthTypeHttpQueryString = 6;
        internal const int AuthTypeManagedIdentity = 8;

        internal const string ConfirmRegisterField = "confirmRegisterServiceEndpoint";
        internal const string ConfirmUpdateField = "confirmUpdateServiceEndpoint";
        internal const string ConfirmUnregisterField = "confirmUnregisterServiceEndpoint";
        internal const string ConfirmUnregisterWithStepsField = "confirmUnregisterServiceEndpointAndSteps";

        internal static readonly string[] AllowedPayloadKeys =
        [
            "name",
            "description",
            "contract",
            "url",
            "namespace_address",
            "path",
            "auth_type",
            "auth_value",
            "sas_key_name",
            "sas_key",
            "message_format",
            "namespace_format",
            "user_claim",
            "remove_steps",
            "filter",
            "max_records"
        ];

        // Explicitly excludes secret columns ("authvalue", "saskey", "sastoken").
        private static readonly ColumnSet SafeServiceEndpointColumns = new(
            "serviceendpointid",
            "name",
            "description",
            "contract",
            "url",
            "namespaceaddress",
            "path",
            "authtype",
            "saskeyname",
            "messageformat",
            "namespaceformat",
            "userclaim",
            "ismanaged",
            "createdon",
            "modifiedon");

        // Explicitly excludes "configuration" and "secureconfig".
        private static readonly ColumnSet SafeStepColumns = new(
            "sdkmessageprocessingstepid",
            "name",
            "stage",
            "mode",
            "statecode",
            "statuscode",
            "rank",
            "eventhandler",
            "sdkmessageid",
            "ismanaged");

        private static readonly HashSet<int> SupportedContracts =
        [
            ContractQueue,
            ContractTopic,
            ContractPersistentQueue,
            ContractEventHub,
            ContractWebhook
        ];

        private static readonly HashSet<int> WebhookAuthTypes =
        [
            AuthTypeWebhookKey,
            AuthTypeHttpHeader,
            AuthTypeHttpQueryString
        ];

        private static readonly HashSet<int> ServiceBusAuthTypes =
        [
            AuthTypeAcs,
            AuthTypeSasKey,
            AuthTypeSasToken,
            AuthTypeManagedIdentity
        ];

        private static readonly HashSet<string> SensitiveQueryParamNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "sig",
            "code",
            "token",
            "key",
            "secret",
            "sas",
            "saskey",
            "sastoken",
            "apikey",
            "api_key",
            "access_token",
            "auth",
            "authvalue",
            "password",
            "pwd"
        };

        private static readonly Regex InlineSecretPattern = new(
            @"(?i)\b(SharedAccessKey|SharedAccessSignature|saskey|sastoken|authvalue|sig|code|token|apikey|api_key|access_token|secret|password)\s*([=:])\s*([^\s&;,=""']+)",
            RegexOptions.Compiled);

        private static readonly Dictionary<int, string> ContractLabels = new()
        {
            [1] = "OneWay",
            [2] = "Queue",
            [3] = "Rest",
            [4] = "TwoWay",
            [5] = "Topic",
            [6] = "PersistentQueue",
            [7] = "EventHub",
            [8] = "Webhook",
            [9] = "EventGrid",
            [10] = "ManagedDataLake"
        };

        private static readonly Dictionary<int, string> AuthTypeLabels = new()
        {
            [1] = "ACS",
            [2] = "SASKey",
            [3] = "SASToken",
            [4] = "WebhookKey",
            [5] = "HttpHeader",
            [6] = "HttpQueryString",
            [7] = "ConnectionString",
            [8] = "ManagedIdentity"
        };

        private static readonly Dictionary<int, string> MessageFormatLabels = new()
        {
            [1] = "BinaryXML",
            [2] = "JSON",
            [3] = "XML"
        };

        private static readonly Dictionary<int, string> NamespaceFormatLabels = new()
        {
            [1] = "NamespaceName",
            [2] = "NamespaceAddress"
        };

        private static readonly Dictionary<int, string> UserClaimLabels = new()
        {
            [1] = "None",
            [2] = "UserId",
            [3] = "UserInfo"
        };

        private static readonly Dictionary<int, string> StageLabels = new()
        {
            [10] = "PreValidation",
            [15] = "PreValidation (Internal)",
            [20] = "PreOperation",
            [25] = "PreOperation (Internal)",
            [30] = "MainOperation",
            [35] = "PostOperation (Internal Pre-Commit)",
            [40] = "PostOperation",
            [45] = "PostOperation (Internal Post-Commit)",
            [50] = "PostOperation (Internal Async)",
            [55] = "PostOperation (Internal Async)"
        };

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var payloadSecrets = CollectPayloadSecrets(payload);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, target, payload, cancellationToken),
                    "check_steps" => HandleCheckSteps(conn.OrgService, target, payload, cancellationToken),
                    "register" => await HandleRegisterAsync(conn, payload, payloadSecrets, askUser, cancellationToken).ConfigureAwait(false),
                    "update" => await HandleUpdateAsync(conn, target, payload, payloadSecrets, askUser, cancellationToken).ConfigureAwait(false),
                    "unregister" => await HandleUnregisterAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='service_endpoint').",
                        "Valid actions: 'list' (default), 'detail', 'check_steps', 'register', 'update', 'unregister'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                var safeMessage = SanitizeSecrets(ex.Message, payloadSecrets);
                return McpToolResults.Error(
                    $"Service endpoint operation failed: {safeMessage}",
                    "Verify endpoint configuration, permissions, and Dataverse connectivity. Secrets have been redacted from error output.");
            }
        }

        private static CallToolResult HandleList(
            IOrganizationService orgService,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var filter = payload.GetNullableString("filter")?.Trim();

            int? contractFilter = null;
            if (payload.HasKey("contract"))
            {
                var rawContract = payload.GetNullableString("contract")?.Trim();
                if (!string.IsNullOrEmpty(rawContract))
                {
                    if (!TryParseAnyContract(rawContract, out var parsedContract))
                        return McpToolResults.Error(
                            $"Invalid contract filter '{rawContract}'.",
                            "Supported contracts: queue (2), topic (5), persistent_queue (6), event_hub (7), webhook (8).");
                    contractFilter = parsedContract;
                }
            }

            var query = new QueryExpression(ServiceEndpointEntity)
            {
                ColumnSet = SafeServiceEndpointColumns,
                PageInfo = new PagingInfo { PageNumber = 1, Count = Math.Min(maxRecords, 500) }
            };
            query.AddOrder("name", OrderType.Ascending);

            if (!string.IsNullOrEmpty(filter))
                query.Criteria.AddCondition("name", ConditionOperator.Like, $"%{filter}%");
            if (contractFilter.HasValue)
                query.Criteria.AddCondition("contract", ConditionOperator.Equal, contractFilter.Value);

            var all = new List<Entity>();
            var hasMore = false;
            while (all.Count < maxRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                    all.AddRange(page.Entities);
                hasMore = page?.MoreRecords == true;
                if (!hasMore || page?.Entities == null || page.Entities.Count == 0)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            var items = all.Take(maxRecords).Select(FormatEndpoint).ToArray();
            var moreAvailable = hasMore || all.Count > maxRecords;
            return McpToolResults.Success(
                $"Found {items.Length} service endpoint(s){(moreAvailable ? " (more available)" : "")}. Secrets are masked.",
                new
                {
                    action = "list",
                    totalCount = items.Length,
                    hasMore = moreAvailable,
                    secretsMasked = true,
                    endpoints = items
                });
        }

        private static CallToolResult HandleDetail(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolveEndpoint(orgService, target, payload, out var endpoint, out var error))
                return error!;

            var steps = QueryDependentSteps(orgService, endpoint!.Id, cancellationToken);
            var formattedSteps = steps.Select(FormatStep).ToArray();
            var name = endpoint.GetAttributeValue<string>("name") ?? endpoint.Id.ToString("D");
            var contractCode = endpoint.GetAttributeValue<OptionSetValue>("contract")?.Value ?? 0;

            return McpToolResults.Success(
                $"Read service endpoint '{name}' ({endpoint.Id:D}, contract={FormatContract(contractCode)}, dependentSteps={formattedSteps.Length}). Secrets are masked.",
                new
                {
                    action = "detail",
                    secretsMasked = true,
                    endpoint = FormatEndpoint(endpoint),
                    dependentStepCount = formattedSteps.Length,
                    dependentSteps = formattedSteps
                });
        }

        private static CallToolResult HandleCheckSteps(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            if (!TryResolveEndpoint(orgService, target, payload, out var endpoint, out var error))
                return error!;

            var steps = QueryDependentSteps(orgService, endpoint!.Id, cancellationToken);
            var formattedSteps = steps.Select(FormatStep).ToArray();
            var name = endpoint.GetAttributeValue<string>("name") ?? endpoint.Id.ToString("D");
            var contractCode = endpoint.GetAttributeValue<OptionSetValue>("contract")?.Value ?? 0;

            return McpToolResults.Success(
                $"Service endpoint '{name}' ({endpoint.Id:D}) has {formattedSteps.Length} dependent SDK message processing step(s).",
                new
                {
                    action = "check_steps",
                    serviceEndpointId = endpoint.Id.ToString("D"),
                    name,
                    contract = FormatContract(contractCode),
                    contractCode,
                    secretsMasked = true,
                    canUnregisterDirectly = formattedSteps.Length == 0,
                    dependentStepCount = formattedSteps.Length,
                    dependentSteps = formattedSteps
                });
        }

        private static async Task<CallToolResult> HandleRegisterAsync(
            ConnectionBundle conn,
            McpPayload payload,
            IReadOnlyList<string> payloadSecrets,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            var name = payload.GetNullableString("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResults.Error("payload.name is required to register a service endpoint.");

            var rawContract = payload.GetNullableString("contract")?.Trim();
            if (string.IsNullOrWhiteSpace(rawContract))
                return McpToolResults.Error(
                    "payload.contract is required to register a service endpoint.",
                    "Supported contracts: queue (2), topic (5), persistent_queue (6), event_hub (7), webhook (8).");

            if (!TryParseSupportedContract(rawContract, out var contractCode, out var contractError))
                return contractError!;

            var description = payload.GetNullableString("description");
            var url = payload.GetNullableString("url")?.Trim();
            var namespaceAddress = payload.GetNullableString("namespace_address")?.Trim();
            var path = payload.GetNullableString("path")?.Trim();
            var rawAuthType = payload.GetNullableString("auth_type")?.Trim();
            var authValue = payload.GetNullableString("auth_value");
            var sasKeyName = payload.GetNullableString("sas_key_name")?.Trim();
            var sasKey = payload.GetNullableString("sas_key");

            if (!TryValidateContractConfig(
                    contractCode,
                    url,
                    namespaceAddress,
                    path,
                    rawAuthType,
                    authValue,
                    sasKeyName,
                    sasKey,
                    requireCredentials: true,
                    payloadSecrets,
                    out var authTypeCode,
                    out var configError))
                return configError!;

            if (!TryParseOptionalOption(payload, "message_format", ParseMessageFormat, "1 (binary_xml), 2 (json), 3 (xml)", out var messageFormat, out var mfErr))
                return mfErr!;
            if (!TryParseOptionalOption(payload, "namespace_format", ParseNamespaceFormat, "1 (namespace_name), 2 (namespace_address)", out var namespaceFormat, out var nfErr))
                return nfErr!;
            if (!TryParseOptionalOption(payload, "user_claim", ParseUserClaim, "1 (none), 2 (user_id), 3 (user_info)", out var userClaim, out var ucErr))
                return ucErr!;

            var safeUrl = SanitizeUrlForDisplay(url);
            var safeNamespace = SanitizeUrlForDisplay(namespaceAddress);
            var hasAuthValue = !string.IsNullOrEmpty(authValue);
            var hasSasKey = !string.IsNullOrEmpty(sasKey);

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would REGISTER {FormatContract(contractCode)} service endpoint '{name}' (authType={FormatAuthType(authTypeCode)}, liveEventSent=false). Secrets are redacted.",
                    new
                    {
                        action = "register",
                        status = "not_executed",
                        executed = false,
                        liveEventSent = false,
                        secretsMasked = true,
                        name,
                        description,
                        contract = FormatContract(contractCode),
                        contractCode,
                        url = contractCode == ContractWebhook ? safeUrl : null,
                        namespaceAddress = contractCode != ContractWebhook ? safeNamespace : null,
                        path = contractCode != ContractWebhook ? path : null,
                        authType = FormatAuthType(authTypeCode),
                        authTypeCode,
                        sasKeyName = string.IsNullOrEmpty(sasKeyName) ? null : sasKeyName,
                        authValue = hasAuthValue ? RedactedPlaceholder : null,
                        sasKey = hasSasKey ? RedactedPlaceholder : null,
                        messageFormat = messageFormat.HasValue ? FormatMessageFormat(messageFormat.Value) : null,
                        namespaceFormat = namespaceFormat.HasValue ? FormatNamespaceFormat(namespaceFormat.Value) : null,
                        userClaim = userClaim.HasValue ? FormatUserClaim(userClaim.Value) : null
                    });
            }

            conn.Context.AssertMutationAllowed("manage_admin(service_endpoint, register)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var targetDesc = contractCode == ContractWebhook
                ? $"URL: {safeUrl}"
                : $"Namespace: {safeNamespace} | Path: {path}";
            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Register {FormatContract(contractCode)} service endpoint \"{name}\" in {conn.EnvFolderName}?\n" +
                $"• Contract: {FormatContract(contractCode)} ({contractCode})\n" +
                $"• {targetDesc}\n" +
                $"• Auth Type: {FormatAuthType(authTypeCode)} (credentials redacted)\n" +
                "• No live test event will be sent to the target endpoint.",
                ConfirmRegisterField,
                "Yes, register service endpoint",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Register service endpoint {name}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Registering service endpoint '{name}'",
                    new
                    {
                        action = "register",
                        name,
                        contract = FormatContract(contractCode),
                        contractCode,
                        secretsMasked = true
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var entity = new Entity(ServiceEndpointEntity)
            {
                ["name"] = name,
                ["contract"] = new OptionSetValue(contractCode),
                ["authtype"] = new OptionSetValue(authTypeCode)
            };
            if (!string.IsNullOrEmpty(description))
                entity["description"] = description;

            if (contractCode == ContractWebhook)
            {
                entity["url"] = url!;
                if (hasAuthValue)
                    entity["authvalue"] = authValue!;
            }
            else
            {
                entity["namespaceaddress"] = namespaceAddress!;
                entity["path"] = path!;
                if (authTypeCode == AuthTypeSasKey)
                {
                    entity["saskeyname"] = sasKeyName!;
                    entity["saskey"] = sasKey!;
                }
                else if (authTypeCode == AuthTypeSasToken)
                {
                    entity["sastoken"] = authValue!;
                }
                else if (authTypeCode == AuthTypeAcs && hasAuthValue)
                {
                    entity["authvalue"] = authValue!;
                }
            }

            if (messageFormat.HasValue)
                entity["messageformat"] = new OptionSetValue(messageFormat.Value);
            if (namespaceFormat.HasValue)
                entity["namespaceformat"] = new OptionSetValue(namespaceFormat.Value);
            if (userClaim.HasValue)
                entity["userclaim"] = new OptionSetValue(userClaim.Value);

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            return McpToolResults.Success(
                $"Registered {FormatContract(contractCode)} service endpoint '{name}' ({createdId:D}). No live event was sent; secrets are redacted.",
                new
                {
                    action = "register",
                    status = "registered",
                    executed = true,
                    liveEventSent = false,
                    secretsMasked = true,
                    serviceEndpointId = createdId.ToString("D"),
                    name,
                    description,
                    contract = FormatContract(contractCode),
                    contractCode,
                    url = contractCode == ContractWebhook ? safeUrl : null,
                    namespaceAddress = contractCode != ContractWebhook ? safeNamespace : null,
                    path = contractCode != ContractWebhook ? path : null,
                    authType = FormatAuthType(authTypeCode),
                    authTypeCode,
                    sasKeyName = string.IsNullOrEmpty(sasKeyName) ? null : sasKeyName,
                    authValue = hasAuthValue ? RedactedPlaceholder : null,
                    sasKey = hasSasKey ? RedactedPlaceholder : null,
                    messageFormat = messageFormat.HasValue ? FormatMessageFormat(messageFormat.Value) : null,
                    namespaceFormat = namespaceFormat.HasValue ? FormatNamespaceFormat(namespaceFormat.Value) : null,
                    userClaim = userClaim.HasValue ? FormatUserClaim(userClaim.Value) : null
                });
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            IReadOnlyList<string> payloadSecrets,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveEndpoint(conn.OrgService, target, payload, out var existing, out var resolveError, allowNameFallback: false))
                return resolveError!;

            var endpointId = existing!.Id;
            var currentName = existing.GetAttributeValue<string>("name") ?? endpointId.ToString("D");
            if (existing.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error(
                    $"Cannot update managed service endpoint '{currentName}' ({endpointId:D}).",
                    "Managed service endpoints belong to an installed solution and must not be modified directly.");

            var existingContract = existing.GetAttributeValue<OptionSetValue>("contract")?.Value ?? 0;
            if (!SupportedContracts.Contains(existingContract))
                return McpToolResults.Error(
                    $"Cannot update service endpoint '{currentName}' ({endpointId:D}) with unsupported contract '{FormatContract(existingContract)}' ({existingContract}).",
                    "Only Azure Service Bus Queue (2/6), Topic (5), Event Hub (7), and Webhook (8) endpoints are supported.");

            var effectiveContract = existingContract;
            var update = new Entity(ServiceEndpointEntity, endpointId);
            var changedFields = new List<string>();

            if (payload.HasKey("contract"))
            {
                var rawContract = payload.GetNullableString("contract")?.Trim();
                if (!TryParseSupportedContract(rawContract, out var newContract, out var contractErr))
                    return contractErr!;
                effectiveContract = newContract;
                if (newContract != existingContract)
                {
                    update["contract"] = new OptionSetValue(newContract);
                    changedFields.Add("contract");
                }
            }

            var effectiveName = currentName;
            if (payload.HasKey("name"))
            {
                var newName = payload.GetNullableString("name")?.Trim();
                if (string.IsNullOrWhiteSpace(newName))
                    return McpToolResults.Error("payload.name cannot be empty.");
                effectiveName = newName;
                if (!string.Equals(newName, currentName, StringComparison.Ordinal))
                {
                    update["name"] = newName;
                    changedFields.Add("name");
                }
            }

            if (payload.HasKey("description"))
            {
                var newDesc = payload.GetNullableString("description");
                if (!string.Equals(newDesc, existing.GetAttributeValue<string>("description"), StringComparison.Ordinal))
                {
                    update["description"] = newDesc;
                    changedFields.Add("description");
                }
            }

            var effectiveUrl = payload.HasKey("url")
                ? payload.GetNullableString("url")?.Trim()
                : (effectiveContract == ContractWebhook ? existing.GetAttributeValue<string>("url") : null);
            var effectiveNamespace = payload.HasKey("namespace_address")
                ? payload.GetNullableString("namespace_address")?.Trim()
                : (effectiveContract != ContractWebhook ? existing.GetAttributeValue<string>("namespaceaddress") : null);
            var effectivePath = payload.HasKey("path")
                ? payload.GetNullableString("path")?.Trim()
                : (effectiveContract != ContractWebhook ? existing.GetAttributeValue<string>("path") : null);

            var existingAuthType = existing.GetAttributeValue<OptionSetValue>("authtype")?.Value;
            var rawAuthType = payload.HasKey("auth_type")
                ? payload.GetNullableString("auth_type")?.Trim()
                : existingAuthType?.ToString();

            var authValue = payload.HasKey("auth_value") ? payload.GetNullableString("auth_value") : null;
            var sasKeyName = payload.HasKey("sas_key_name")
                ? payload.GetNullableString("sas_key_name")?.Trim()
                : existing.GetAttributeValue<string>("saskeyname");
            var sasKey = payload.HasKey("sas_key") ? payload.GetNullableString("sas_key") : null;

            if (!TryValidateContractConfig(
                    effectiveContract,
                    effectiveUrl,
                    effectiveNamespace,
                    effectivePath,
                    rawAuthType,
                    authValue,
                    sasKeyName,
                    sasKey,
                    requireCredentials: false,
                    payloadSecrets,
                    out var effectiveAuthType,
                    out var configError))
                return configError!;

            if (payload.HasKey("url"))
            {
                if (!string.Equals(effectiveUrl, existing.GetAttributeValue<string>("url"), StringComparison.Ordinal))
                {
                    update["url"] = effectiveUrl!;
                    changedFields.Add("url");
                }
            }

            if (payload.HasKey("namespace_address"))
            {
                if (!string.Equals(effectiveNamespace, existing.GetAttributeValue<string>("namespaceaddress"), StringComparison.Ordinal))
                {
                    update["namespaceaddress"] = effectiveNamespace!;
                    changedFields.Add("namespace_address");
                }
            }

            if (payload.HasKey("path"))
            {
                if (!string.Equals(effectivePath, existing.GetAttributeValue<string>("path"), StringComparison.Ordinal))
                {
                    update["path"] = effectivePath!;
                    changedFields.Add("path");
                }
            }

            if (payload.HasKey("auth_type") && effectiveAuthType != existingAuthType)
            {
                update["authtype"] = new OptionSetValue(effectiveAuthType);
                changedFields.Add("auth_type");
            }

            if (payload.HasKey("sas_key_name") &&
                !string.Equals(sasKeyName, existing.GetAttributeValue<string>("saskeyname"), StringComparison.Ordinal))
            {
                update["saskeyname"] = sasKeyName;
                changedFields.Add("sas_key_name");
            }

            var hasNewAuthValue = payload.HasKey("auth_value") && !string.IsNullOrEmpty(authValue);
            if (payload.HasKey("auth_value"))
            {
                if (string.IsNullOrEmpty(authValue))
                    return McpToolResults.Error("payload.auth_value cannot be empty when supplied for update.");
                update[effectiveAuthType == AuthTypeSasToken ? "sastoken" : "authvalue"] = authValue!;
                changedFields.Add("auth_value");
            }

            var hasNewSasKey = payload.HasKey("sas_key") && !string.IsNullOrEmpty(sasKey);
            if (payload.HasKey("sas_key"))
            {
                if (string.IsNullOrEmpty(sasKey))
                    return McpToolResults.Error("payload.sas_key cannot be empty when supplied for update.");
                update["saskey"] = sasKey!;
                changedFields.Add("sas_key");
            }

            if (!TryParseOptionalOption(payload, "message_format", ParseMessageFormat, "1 (binary_xml), 2 (json), 3 (xml)", out var messageFormat, out var mfErr))
                return mfErr!;
            if (messageFormat.HasValue && messageFormat.Value != existing.GetAttributeValue<OptionSetValue>("messageformat")?.Value)
            {
                update["messageformat"] = new OptionSetValue(messageFormat.Value);
                changedFields.Add("message_format");
            }

            if (!TryParseOptionalOption(payload, "namespace_format", ParseNamespaceFormat, "1 (namespace_name), 2 (namespace_address)", out var namespaceFormat, out var nfErr))
                return nfErr!;
            if (namespaceFormat.HasValue && namespaceFormat.Value != existing.GetAttributeValue<OptionSetValue>("namespaceformat")?.Value)
            {
                update["namespaceformat"] = new OptionSetValue(namespaceFormat.Value);
                changedFields.Add("namespace_format");
            }

            if (!TryParseOptionalOption(payload, "user_claim", ParseUserClaim, "1 (none), 2 (user_id), 3 (user_info)", out var userClaim, out var ucErr))
                return ucErr!;
            if (userClaim.HasValue && userClaim.Value != existing.GetAttributeValue<OptionSetValue>("userclaim")?.Value)
            {
                update["userclaim"] = new OptionSetValue(userClaim.Value);
                changedFields.Add("user_claim");
            }

            if (changedFields.Count == 0)
            {
                return McpToolResults.Success(
                    $"Service endpoint '{currentName}' ({endpointId:D}) already matches the requested values (no changes).",
                    new
                    {
                        action = "update",
                        status = "no_changes",
                        executed = false,
                        secretsMasked = true,
                        serviceEndpointId = endpointId.ToString("D"),
                        name = currentName
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE service endpoint '{currentName}' ({endpointId:D}): {string.Join(", ", changedFields)}. Secrets are redacted.",
                    new
                    {
                        action = "update",
                        status = "not_executed",
                        executed = false,
                        liveEventSent = false,
                        secretsMasked = true,
                        serviceEndpointId = endpointId.ToString("D"),
                        name = effectiveName,
                        contract = FormatContract(effectiveContract),
                        contractCode = effectiveContract,
                        changedFields,
                        authValue = hasNewAuthValue ? RedactedPlaceholder : null,
                        sasKey = hasNewSasKey ? RedactedPlaceholder : null
                    });
            }

            conn.Context.AssertMutationAllowed("manage_admin(service_endpoint, update)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Update service endpoint \"{currentName}\" ({endpointId:D}) in {conn.EnvFolderName}?\n" +
                $"• Contract: {FormatContract(effectiveContract)} ({effectiveContract})\n" +
                $"• Changed fields: {string.Join(", ", changedFields)} (secret values redacted)\n" +
                "• No live test event will be sent.",
                ConfirmUpdateField,
                "Yes, update service endpoint",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Update service endpoint {currentName}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Updating service endpoint '{currentName}' ({endpointId:D})",
                    new
                    {
                        action = "update",
                        serviceEndpointId = endpointId.ToString("D"),
                        name = currentName,
                        changedFields,
                        secretsMasked = true
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            return McpToolResults.Success(
                $"Updated service endpoint '{effectiveName}' ({endpointId:D}): {string.Join(", ", changedFields)}. Secrets are redacted.",
                new
                {
                    action = "update",
                    status = "updated",
                    executed = true,
                    liveEventSent = false,
                    secretsMasked = true,
                    serviceEndpointId = endpointId.ToString("D"),
                    name = effectiveName,
                    contract = FormatContract(effectiveContract),
                    contractCode = effectiveContract,
                    changedFields,
                    authValue = hasNewAuthValue ? RedactedPlaceholder : null,
                    sasKey = hasNewSasKey ? RedactedPlaceholder : null
                });
        }

        private static async Task<CallToolResult> HandleUnregisterAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveEndpoint(conn.OrgService, target, payload, out var endpoint, out var error))
                return error!;

            var endpointId = endpoint!.Id;
            var name = endpoint.GetAttributeValue<string>("name") ?? endpointId.ToString("D");
            var contractCode = endpoint.GetAttributeValue<OptionSetValue>("contract")?.Value ?? 0;

            if (endpoint.GetAttributeValue<bool?>("ismanaged") == true)
                return McpToolResults.Error(
                    $"Cannot unregister managed service endpoint '{name}' ({endpointId:D}).",
                    "Remove the owning managed solution instead of deleting the service endpoint directly.");

            var steps = QueryDependentSteps(conn.OrgService, endpointId, cancellationToken);
            var formattedSteps = steps.Select(FormatStep).ToArray();
            var removeSteps = payload.GetBool("remove_steps", false);

            if (steps.Count > 0 && !removeSteps)
            {
                var stepList = string.Join(", ", steps.Select(s =>
                    $"{s.GetAttributeValue<string>("name") ?? "(unnamed)"} ({s.Id:D})"));
                return McpToolResults.Error(
                    $"Cannot unregister service endpoint '{name}' ({endpointId:D}): {steps.Count} dependent SDK message processing step(s) still reference it: {stepList}.",
                    "Inspect dependent steps with action='check_steps', or pass payload.remove_steps=true (requires explicit confirmation) to delete dependent steps first.",
                    new
                    {
                        action = "unregister",
                        status = "blocked_dependent_steps",
                        executed = false,
                        secretsMasked = true,
                        serviceEndpointId = endpointId.ToString("D"),
                        name,
                        contract = FormatContract(contractCode),
                        contractCode,
                        dependentStepCount = formattedSteps.Length,
                        dependentSteps = formattedSteps
                    });
            }

            var isDryRun = conn.Options.DryRun || conn.Context.MutationsBlocked;
            if (isDryRun)
            {
                var summary = steps.Count > 0
                    ? $"Would UNREGISTER service endpoint '{name}' ({endpointId:D}) after deleting {steps.Count} dependent step(s)."
                    : $"Would UNREGISTER service endpoint '{name}' ({endpointId:D}).";
                return McpToolResults.DryRun(
                    summary,
                    new
                    {
                        action = "unregister",
                        status = "not_executed",
                        executed = false,
                        secretsMasked = true,
                        serviceEndpointId = endpointId.ToString("D"),
                        name,
                        contract = FormatContract(contractCode),
                        contractCode,
                        removeSteps,
                        dependentStepCount = formattedSteps.Length,
                        dependentSteps = formattedSteps
                    });
            }

            conn.Context.AssertMutationAllowed("manage_admin(service_endpoint, unregister)");
            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            if (steps.Count > 0)
            {
                var stepBullets = string.Join("\n", steps.Select(s =>
                    $"  - {s.GetAttributeValue<string>("name") ?? "(unnamed)"} ({s.Id:D})"));
                var confirmWithSteps = await InteractiveConfirmation.RequestAsync(
                    askUser,
                    $"Delete {steps.Count} dependent SDK message processing step(s) AND unregister service endpoint \"{name}\" ({endpointId:D}) in {conn.EnvFolderName}?\n" +
                    $"• Dependent steps to delete FIRST:\n{stepBullets}\n" +
                    $"• Then unregister service endpoint: {name} ({endpointId:D}, {FormatContract(contractCode)})\n" +
                    "• This cannot be undone.",
                    ConfirmUnregisterWithStepsField,
                    "Yes, delete dependent steps and unregister service endpoint",
                    cancellationToken,
                    conn.Context.BypassElicitation,
                    actionDescription: $"Delete {steps.Count} step(s) and unregister service endpoint {name}").ConfigureAwait(false);

                if (confirmWithSteps.Decision != ConfirmationDecision.Accepted)
                    return InteractiveConfirmation.BuildBlockedResult(
                        confirmWithSteps,
                        $"Unregistering service endpoint '{name}' ({endpointId:D}) and its {steps.Count} dependent step(s)",
                        new
                        {
                            action = "unregister",
                            serviceEndpointId = endpointId.ToString("D"),
                            name,
                            dependentStepCount = formattedSteps.Length,
                            dependentSteps = formattedSteps,
                            secretsMasked = true
                        });

                foreach (var step in steps)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, SdkMessageProcessingStepEntity, step.Id);
                }

                cancellationToken.ThrowIfCancellationRequested();
                DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, ServiceEndpointEntity, endpointId);

                return McpToolResults.Success(
                    $"Deleted {steps.Count} dependent step(s) and unregistered service endpoint '{name}' ({endpointId:D}).",
                    new
                    {
                        action = "unregister",
                        status = "unregistered",
                        executed = true,
                        secretsMasked = true,
                        serviceEndpointId = endpointId.ToString("D"),
                        name,
                        contract = FormatContract(contractCode),
                        contractCode,
                        deletedStepCount = formattedSteps.Length,
                        deletedSteps = formattedSteps
                    });
            }

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Unregister service endpoint \"{name}\" ({endpointId:D}) in {conn.EnvFolderName}?\n" +
                $"• Contract: {FormatContract(contractCode)} ({contractCode})\n" +
                "• Dependent steps verified: 0.\n" +
                "• This cannot be undone.",
                ConfirmUnregisterField,
                "Yes, unregister service endpoint",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Unregister service endpoint {name}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Unregistering service endpoint '{name}' ({endpointId:D})",
                    new
                    {
                        action = "unregister",
                        serviceEndpointId = endpointId.ToString("D"),
                        name,
                        secretsMasked = true
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Delete(conn.Context, conn.OrgService, ServiceEndpointEntity, endpointId);

            return McpToolResults.Success(
                $"Unregistered service endpoint '{name}' ({endpointId:D}).",
                new
                {
                    action = "unregister",
                    status = "unregistered",
                    executed = true,
                    secretsMasked = true,
                    serviceEndpointId = endpointId.ToString("D"),
                    name,
                    contract = FormatContract(contractCode),
                    contractCode,
                    deletedStepCount = 0,
                    deletedSteps = Array.Empty<object>()
                });
        }

        private static bool TryResolveEndpoint(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            out Entity? endpoint,
            out CallToolResult? error,
            bool allowNameFallback = true)
        {
            endpoint = null;
            error = null;

            var selector = !string.IsNullOrWhiteSpace(target)
                ? target.Trim()
                : (allowNameFallback ? payload.GetNullableString("name")?.Trim() : null);

            if (string.IsNullOrWhiteSpace(selector))
            {
                error = McpToolResults.Error("target (service endpoint GUID or name) is required.");
                return false;
            }

            if (Guid.TryParse(selector, out var id) && id != Guid.Empty)
            {
                try
                {
                    endpoint = orgService.Retrieve(ServiceEndpointEntity, id, SafeServiceEndpointColumns);
                }
                catch
                {
                    endpoint = null;
                }

                if (endpoint == null)
                {
                    error = McpToolResults.Error($"Service endpoint '{id:D}' was not found.");
                    return false;
                }
                return true;
            }

            var query = new QueryExpression(ServiceEndpointEntity)
            {
                ColumnSet = SafeServiceEndpointColumns,
                TopCount = 2
            };
            query.Criteria.AddCondition("name", ConditionOperator.Equal, selector);
            var matches = orgService.RetrieveMultiple(query)?.Entities;

            if (matches == null || matches.Count == 0)
            {
                error = McpToolResults.Error($"Service endpoint '{selector}' was not found.");
                return false;
            }

            if (matches.Count > 1)
            {
                var ids = string.Join(", ", matches.Select(e => e.Id.ToString("D")));
                error = McpToolResults.Error(
                    $"Multiple service endpoints match name '{selector}' ({ids}).",
                    "Pass the exact serviceendpoint GUID in target.");
                return false;
            }

            endpoint = matches[0];
            return true;
        }

        private static List<Entity> QueryDependentSteps(
            IOrganizationService orgService,
            Guid endpointId,
            CancellationToken cancellationToken)
        {
            var query = new QueryExpression(SdkMessageProcessingStepEntity)
            {
                ColumnSet = SafeStepColumns,
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            query.Criteria.AddCondition("eventhandler", ConditionOperator.Equal, endpointId);
            query.AddOrder("name", OrderType.Ascending);

            var all = new List<Entity>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                    all.AddRange(page.Entities);
                if (page == null || !page.MoreRecords || page.Entities == null || page.Entities.Count == 0)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }
            return all;
        }

        private static bool TryValidateContractConfig(
            int contractCode,
            string? url,
            string? namespaceAddress,
            string? path,
            string? rawAuthType,
            string? authValue,
            string? sasKeyName,
            string? sasKey,
            bool requireCredentials,
            IReadOnlyList<string> payloadSecrets,
            out int authTypeCode,
            out CallToolResult? error)
        {
            authTypeCode = 0;
            error = null;

            if (string.IsNullOrWhiteSpace(rawAuthType) || !TryParseAuthType(rawAuthType, out authTypeCode))
            {
                var allowedHint = contractCode == ContractWebhook
                    ? "Valid Webhook auth_type values: webhook_key (4), http_header (5), http_query_string (6)."
                    : "Valid Service Bus / Event Hub auth_type values: acs (1), sas_key (2), sas_token (3), managed_identity (8).";
                error = McpToolResults.Error(
                    $"Invalid or missing payload.auth_type for {FormatContract(contractCode)} service endpoint.",
                    allowedHint);
                return false;
            }

            if (contractCode == ContractWebhook)
            {
                if (!string.IsNullOrWhiteSpace(namespaceAddress))
                {
                    error = McpToolResults.Error(
                        "Webhook service endpoints use payload.url, not payload.namespace_address.",
                        "Provide an HTTPS URL in payload.url and omit payload.namespace_address.");
                    return false;
                }

                if (string.IsNullOrWhiteSpace(url))
                {
                    error = McpToolResults.Error(
                        "payload.url is required for Webhook service endpoints.",
                        "Provide a valid HTTPS endpoint URL (e.g. https://hooks.example.com/events).");
                    return false;
                }

                if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUrl) ||
                    !string.Equals(parsedUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(parsedUrl.Host))
                {
                    error = McpToolResults.Error(
                        $"Invalid Webhook URL '{SanitizeSecrets(SanitizeUrlForDisplay(url), payloadSecrets)}': must be a valid absolute HTTPS URL.",
                        "Webhook service endpoints require an https:// URL.");
                    return false;
                }

                if (!string.IsNullOrEmpty(parsedUrl.UserInfo))
                {
                    error = McpToolResults.Error(
                        "Webhook URL must not embed credentials in userinfo.",
                        "Pass authentication secrets via payload.auth_type and payload.auth_value instead.");
                    return false;
                }

                if (!WebhookAuthTypes.Contains(authTypeCode))
                {
                    error = McpToolResults.Error(
                        $"Auth type '{FormatAuthType(authTypeCode)}' ({authTypeCode}) is not valid for Webhook service endpoints.",
                        "Valid Webhook auth_type values: webhook_key (4), http_header (5), http_query_string (6).");
                    return false;
                }

                if (requireCredentials && string.IsNullOrWhiteSpace(authValue))
                {
                    error = McpToolResults.Error(
                        $"payload.auth_value is required when registering a Webhook with auth_type '{FormatAuthType(authTypeCode)}'.",
                        "Provide the webhook key, header value, or query string value in payload.auth_value (it will never be echoed back).");
                    return false;
                }

                return true;
            }

            // Service Bus Queue (2, 6), Topic (5), Event Hub (7)
            if (!string.IsNullOrWhiteSpace(url))
            {
                error = McpToolResults.Error(
                    $"{FormatContract(contractCode)} service endpoints use payload.namespace_address and payload.path, not payload.url.",
                    "Provide an https:// or sb:// URI in payload.namespace_address and a queue/topic/hub name in payload.path.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(namespaceAddress))
            {
                error = McpToolResults.Error(
                    $"payload.namespace_address is required for {FormatContract(contractCode)} service endpoints.",
                    "Provide an https:// or sb:// Service Bus / Event Hub namespace address.");
                return false;
            }

            if (!Uri.TryCreate(namespaceAddress, UriKind.Absolute, out var parsedNs) ||
                (!string.Equals(parsedNs.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(parsedNs.Scheme, "sb", StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrWhiteSpace(parsedNs.Host))
            {
                error = McpToolResults.Error(
                    $"Invalid namespace_address '{SanitizeSecrets(SanitizeUrlForDisplay(namespaceAddress), payloadSecrets)}': must be a valid https:// or sb:// URI.",
                    "Example: sb://my-namespace.servicebus.windows.net/ or https://my-namespace.servicebus.windows.net/.");
                return false;
            }

            if (!string.IsNullOrEmpty(parsedNs.UserInfo))
            {
                error = McpToolResults.Error(
                    "namespace_address must not embed credentials in userinfo.",
                    "Pass SAS or ACS credentials via payload.sas_key_name / payload.sas_key / payload.auth_value.");
                return false;
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                error = McpToolResults.Error(
                    $"payload.path is required for {FormatContract(contractCode)} service endpoints.",
                    "Provide the target queue, topic, or Event Hub entity path.");
                return false;
            }

            if (!ServiceBusAuthTypes.Contains(authTypeCode))
            {
                error = McpToolResults.Error(
                    $"Auth type '{FormatAuthType(authTypeCode)}' ({authTypeCode}) is not valid for {FormatContract(contractCode)} service endpoints.",
                    "Valid Service Bus / Event Hub auth_type values: acs (1), sas_key (2), sas_token (3), managed_identity (8).");
                return false;
            }

            if (requireCredentials)
            {
                if (authTypeCode == AuthTypeSasKey)
                {
                    if (string.IsNullOrWhiteSpace(sasKeyName) || string.IsNullOrWhiteSpace(sasKey))
                    {
                        error = McpToolResults.Error(
                            "auth_type 'sas_key' requires both payload.sas_key_name and payload.sas_key.",
                            "Provide the Shared Access Policy name in payload.sas_key_name and the key in payload.sas_key (never echoed back).");
                        return false;
                    }
                }
                else if (authTypeCode == AuthTypeSasToken || authTypeCode == AuthTypeAcs)
                {
                    if (string.IsNullOrWhiteSpace(authValue))
                    {
                        error = McpToolResults.Error(
                            $"auth_type '{FormatAuthType(authTypeCode)}' requires payload.auth_value.",
                            "Provide the SAS token or ACS secret in payload.auth_value (never echoed back).");
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool TryParseSupportedContract(string? raw, out int code, out CallToolResult? error)
        {
            code = 0;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = McpToolResults.Error(
                    "payload.contract is required.",
                    "Supported contracts: queue (2), topic (5), persistent_queue (6), event_hub (7), webhook (8).");
                return false;
            }

            if (TryParseAnyContract(raw, out var parsed) && SupportedContracts.Contains(parsed))
            {
                code = parsed;
                return true;
            }

            var label = TryParseAnyContract(raw, out var known) ? $"{FormatContract(known)} ({known})" : raw.Trim();
            error = McpToolResults.Error(
                $"Unsupported service endpoint contract '{label}'.",
                "Only supported contracts are allowed: queue (2), topic (5), persistent_queue (6), event_hub (7), webhook (8).");
            return false;
        }

        private static bool TryParseAnyContract(string raw, out int code)
        {
            var norm = NormalizeToken(raw);
            if (int.TryParse(norm, out var numeric) && ContractLabels.ContainsKey(numeric))
            {
                code = numeric;
                return true;
            }

            code = norm switch
            {
                "oneway" => 1,
                "queue" or "twowayqueue" or "servicebusqueue" => ContractQueue,
                "rest" => 3,
                "twoway" => 4,
                "topic" or "servicebustopic" => ContractTopic,
                "persistentqueue" or "queuepersistent" or "servicebuspersistentqueue" => ContractPersistentQueue,
                "eventhub" or "azureeventhub" => ContractEventHub,
                "webhook" => ContractWebhook,
                "eventgrid" => 9,
                "manageddatalake" or "datalake" => 10,
                _ => 0
            };
            return code != 0;
        }

        private static bool TryParseAuthType(string raw, out int code)
        {
            var norm = NormalizeToken(raw);
            if (int.TryParse(norm, out var numeric) && AuthTypeLabels.ContainsKey(numeric))
            {
                code = numeric;
                return true;
            }

            code = norm switch
            {
                "acs" => AuthTypeAcs,
                "saskey" => AuthTypeSasKey,
                "sastoken" => AuthTypeSasToken,
                "webhookkey" => AuthTypeWebhookKey,
                "httpheader" => AuthTypeHttpHeader,
                "httpquerystring" => AuthTypeHttpQueryString,
                "managedidentity" or "accesskey" => AuthTypeManagedIdentity,
                _ => 0
            };
            return code != 0;
        }

        private static bool TryParseOptionalOption(
            McpPayload payload,
            string key,
            Func<string, int?> parser,
            string validHint,
            out int? value,
            out CallToolResult? error)
        {
            value = null;
            error = null;
            if (!payload.HasKey(key))
                return true;

            var raw = payload.GetNullableString(key)?.Trim();
            if (string.IsNullOrEmpty(raw))
                return true;

            var parsed = parser(raw);
            if (!parsed.HasValue)
            {
                error = McpToolResults.Error($"Invalid payload.{key} value '{raw}'.", $"Valid values: {validHint}.");
                return false;
            }

            value = parsed;
            return true;
        }

        private static int? ParseMessageFormat(string raw) => NormalizeToken(raw) switch
        {
            "1" or "binaryxml" => 1,
            "2" or "json" => 2,
            "3" or "xml" => 3,
            _ => null
        };

        private static int? ParseNamespaceFormat(string raw) => NormalizeToken(raw) switch
        {
            "1" or "namespacename" => 1,
            "2" or "namespaceaddress" => 2,
            _ => null
        };

        private static int? ParseUserClaim(string raw) => NormalizeToken(raw) switch
        {
            "1" or "none" => 1,
            "2" or "userid" => 2,
            "3" or "userinfo" => 3,
            _ => null
        };

        private static string NormalizeToken(string value) =>
            value.Trim().Replace("_", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();

        private static object FormatEndpoint(Entity e)
        {
            var contractCode = e.GetAttributeValue<OptionSetValue>("contract")?.Value ?? 0;
            var authTypeCode = e.GetAttributeValue<OptionSetValue>("authtype")?.Value;
            var messageFormatCode = e.GetAttributeValue<OptionSetValue>("messageformat")?.Value;
            var namespaceFormatCode = e.GetAttributeValue<OptionSetValue>("namespaceformat")?.Value;
            var userClaimCode = e.GetAttributeValue<OptionSetValue>("userclaim")?.Value;

            return new
            {
                serviceEndpointId = e.Id.ToString("D"),
                name = e.GetAttributeValue<string>("name"),
                description = e.GetAttributeValue<string>("description"),
                contract = FormatContract(contractCode),
                contractCode,
                supportedContract = SupportedContracts.Contains(contractCode),
                url = SanitizeUrlForDisplay(e.GetAttributeValue<string>("url")),
                namespaceAddress = SanitizeUrlForDisplay(e.GetAttributeValue<string>("namespaceaddress")),
                path = e.GetAttributeValue<string>("path"),
                authType = authTypeCode.HasValue ? FormatAuthType(authTypeCode.Value) : null,
                authTypeCode,
                sasKeyName = e.GetAttributeValue<string>("saskeyname"),
                authValue = RedactedPlaceholder,
                sasKey = RedactedPlaceholder,
                messageFormat = messageFormatCode.HasValue ? FormatMessageFormat(messageFormatCode.Value) : null,
                namespaceFormat = namespaceFormatCode.HasValue ? FormatNamespaceFormat(namespaceFormatCode.Value) : null,
                userClaim = userClaimCode.HasValue ? FormatUserClaim(userClaimCode.Value) : null,
                isManaged = e.GetAttributeValue<bool?>("ismanaged") ?? false
            };
        }

        private static object FormatStep(Entity s)
        {
            var stageCode = s.GetAttributeValue<OptionSetValue>("stage")?.Value ?? 0;
            var modeCode = s.GetAttributeValue<OptionSetValue>("mode")?.Value ?? 0;
            var stateCode = s.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0;
            var messageRef = s.GetAttributeValue<EntityReference>("sdkmessageid");

            return new
            {
                stepId = s.Id.ToString("D"),
                name = s.GetAttributeValue<string>("name"),
                stage = StageLabels.TryGetValue(stageCode, out var stageLabel) ? stageLabel : stageCode.ToString(),
                stageCode,
                mode = modeCode == 1 ? "Async" : "Sync",
                modeCode,
                state = stateCode == 0 ? "Enabled" : "Disabled",
                stateCode,
                rank = s.GetAttributeValue<int?>("rank"),
                messageName = messageRef?.Name,
                isManaged = s.GetAttributeValue<bool?>("ismanaged") ?? false
            };
        }

        private static string FormatContract(int code) =>
            ContractLabels.TryGetValue(code, out var label) ? label : $"Unknown({code})";

        private static string FormatAuthType(int code) =>
            AuthTypeLabels.TryGetValue(code, out var label) ? label : $"Unknown({code})";

        private static string FormatMessageFormat(int code) =>
            MessageFormatLabels.TryGetValue(code, out var label) ? label : $"Unknown({code})";

        private static string FormatNamespaceFormat(int code) =>
            NamespaceFormatLabels.TryGetValue(code, out var label) ? label : $"Unknown({code})";

        private static string FormatUserClaim(int code) =>
            UserClaimLabels.TryGetValue(code, out var label) ? label : $"Unknown({code})";

        private static List<string> CollectPayloadSecrets(McpPayload payload)
        {
            var secrets = new List<string>();
            AddSecret(secrets, payload.GetNullableString("auth_value"));
            AddSecret(secrets, payload.GetNullableString("sas_key"));

            // Also capture any sensitive query parameter values if caller embedded them in url/namespace_address.
            ExtractQuerySecrets(secrets, payload.GetNullableString("url"));
            ExtractQuerySecrets(secrets, payload.GetNullableString("namespace_address"));
            return secrets;
        }

        private static void AddSecret(List<string> secrets, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var trimmed = value.Trim();
            if (trimmed.Length < 2) return;
            secrets.Add(trimmed);
            var escaped = Uri.EscapeDataString(trimmed);
            if (!string.Equals(escaped, trimmed, StringComparison.Ordinal))
                secrets.Add(escaped);
        }

        private static void ExtractQuerySecrets(List<string> secrets, string? rawUri)
        {
            if (string.IsNullOrWhiteSpace(rawUri) || !Uri.TryCreate(rawUri.Trim(), UriKind.Absolute, out var uri))
                return;
            if (!string.IsNullOrEmpty(uri.UserInfo))
                AddSecret(secrets, uri.UserInfo);
            if (string.IsNullOrEmpty(uri.Query))
                return;
            var query = uri.Query.TrimStart('?');
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0 || eq >= part.Length - 1) continue;
                var key = Uri.UnescapeDataString(part[..eq]);
                if (SensitiveQueryParamNames.Contains(key))
                    AddSecret(secrets, Uri.UnescapeDataString(part[(eq + 1)..]));
            }
        }

        internal static string SanitizeSecrets(string? text, IReadOnlyList<string> secrets)
        {
            if (string.IsNullOrEmpty(text))
                return text ?? string.Empty;

            var sanitized = text;
            foreach (var secret in secrets)
            {
                if (!string.IsNullOrEmpty(secret))
                    sanitized = sanitized.Replace(secret, RedactedPlaceholder, StringComparison.OrdinalIgnoreCase);
            }

            sanitized = InlineSecretPattern.Replace(sanitized, m => $"{m.Groups[1].Value}{m.Groups[2].Value}{RedactedPlaceholder}");
            return sanitized;
        }

        internal static string? SanitizeUrlForDisplay(string? rawUrl)
        {
            if (string.IsNullOrWhiteSpace(rawUrl))
                return rawUrl;

            if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
                return InlineSecretPattern.Replace(rawUrl.Trim(), m => $"{m.Groups[1].Value}{m.Groups[2].Value}{RedactedPlaceholder}");

            var hasUserInfo = !string.IsNullOrEmpty(uri.UserInfo);
            var hasQuery = !string.IsNullOrEmpty(uri.Query);
            if (!hasUserInfo && !hasQuery)
                return uri.ToString();

            var builder = new UriBuilder(uri)
            {
                UserName = string.Empty,
                Password = string.Empty
            };

            if (hasQuery)
            {
                var parts = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
                var safeParts = new List<string>(parts.Length);
                foreach (var part in parts)
                {
                    var eq = part.IndexOf('=');
                    if (eq > 0)
                    {
                        var key = Uri.UnescapeDataString(part[..eq]);
                        safeParts.Add(SensitiveQueryParamNames.Contains(key)
                            ? $"{part[..eq]}={RedactedPlaceholder}"
                            : part);
                    }
                    else
                    {
                        safeParts.Add(part);
                    }
                }
                builder.Query = string.Join("&", safeParts);
            }

            var result = builder.Uri.ToString();
            // UriBuilder adds default port :443 for https; keep clean display if original omitted explicit port.
            if (uri.IsDefaultPort && !rawUrl.Contains($":{uri.Port}", StringComparison.Ordinal))
                result = result.Replace($":{uri.Port}", string.Empty, StringComparison.Ordinal);
            return result;
        }
    }
}
