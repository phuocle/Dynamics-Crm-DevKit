#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class SolutionImportOperations
    {
        private static readonly Regex SchemaNamePattern = new(@"^[A-Za-z_][A-Za-z0-9_.\-]*$", RegexOptions.CultureInvariant);
        private static readonly Regex SecretNamePattern = new(
            @"(?i)(secret|password|pwd|token|api_?key|access_?key|private_?key|connection_?string|conn_?str|sas|credential|client_?secret|shared_?access|account_?key|auth_?key|bearer)",
            RegexOptions.Compiled);

        private static readonly HashSet<string> AllowedSettingsTopKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "EnvironmentVariables", "ConnectionReferences"
        };

        private static readonly HashSet<string> AllowedEnvVarKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "SchemaName", "Value"
        };

        private static readonly HashSet<string> AllowedConnRefKeys = new(StringComparer.OrdinalIgnoreCase)
        {
            "LogicalName", "ConnectionId", "ConnectorId"
        };

        internal sealed record DeploymentEnvVar(string SchemaName, string Value, bool IsSecret);
        internal sealed record DeploymentConnRef(string LogicalName, string ConnectionId, string ConnectorId, bool IsSecret);

        internal sealed record ValidatedDeploymentSettings(
            string Source,
            string? SourcePath,
            IReadOnlyList<DeploymentEnvVar> EnvironmentVariables,
            IReadOnlyList<DeploymentConnRef> ConnectionReferences)
        {
            internal int TotalComponentParameters => EnvironmentVariables.Count + ConnectionReferences.Count;
            internal int RedactedCount => EnvironmentVariables.Count(v => v.IsSecret) + ConnectionReferences.Count(c => c.IsSecret);

            internal EntityCollection ToComponentParameters()
            {
                var entities = new List<Entity>(TotalComponentParameters);
                foreach (var ev in EnvironmentVariables)
                {
                    entities.Add(new Entity("environmentvariablevalue")
                    {
                        ["schemaname"] = ev.SchemaName,
                        ["value"] = ev.Value
                    });
                }
                foreach (var cr in ConnectionReferences)
                {
                    entities.Add(new Entity("connectionreference")
                    {
                        ["connectionreferencelogicalname"] = cr.LogicalName,
                        ["connectionid"] = cr.ConnectionId,
                        ["connectorid"] = cr.ConnectorId
                    });
                }
                return new EntityCollection(entities);
            }

            internal object ToSanitizedSummary() => new
            {
                source = Source,
                sourcePath = SourcePath,
                environmentVariableCount = EnvironmentVariables.Count,
                connectionReferenceCount = ConnectionReferences.Count,
                componentParameterCount = TotalComponentParameters,
                redactedCount = RedactedCount,
                environmentVariables = EnvironmentVariables.Select(v => new
                {
                    schemaName = v.SchemaName,
                    value = v.IsSecret ? "[REDACTED]" : v.Value,
                    redacted = v.IsSecret
                }).ToArray(),
                connectionReferences = ConnectionReferences.Select(c => new
                {
                    logicalName = c.LogicalName,
                    connectionId = c.IsSecret ? "[REDACTED]" : c.ConnectionId,
                    connectorId = c.ConnectorId,
                    redacted = c.IsSecret
                }).ToArray()
            };
        }

        internal sealed record SolutionZipInfo(
            [property: JsonPropertyName("uniqueName")] string UniqueName,
            [property: JsonPropertyName("displayName")] string DisplayName,
            [property: JsonPropertyName("version")] string Version,
            [property: JsonPropertyName("isManaged")] bool IsManaged,
            [property: JsonPropertyName("publisherUniqueName")] string PublisherUniqueName,
            [property: JsonPropertyName("sizeBytes")] long SizeBytes);

        internal static async Task<CallToolResult> HandleValidateSettingsAsync(
            McpPayload payload,
            Func<Task<string?>> getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var hasFile = payload.HasKey("settings_file") && !string.IsNullOrWhiteSpace(payload.GetNullableString("settings_file"));
            var hasJson = payload.HasKey("settings_json") && payload.TryGetNode("settings_json", out var jNode) && jNode != null;
            if (!hasFile && !hasJson)
                return McpToolResults.Error(
                    "Either payload.settings_file or payload.settings_json is required for validate_settings.",
                    "Provide a workspace-relative deployment settings JSON file path in settings_file, or inline JSON in settings_json.");

            var (settings, error) = await ParseAndValidateSettingsAsync(payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false);
            if (error != null || settings == null)
                return error!;

            return McpToolResults.Success(
                $"Deployment settings are valid ({settings.EnvironmentVariables.Count} environment variable(s), {settings.ConnectionReferences.Count} connection reference(s), {settings.RedactedCount} redacted).",
                new
                {
                    action = "validate_settings",
                    status = "valid",
                    source = settings.Source,
                    sourcePath = settings.SourcePath,
                    environmentVariableCount = settings.EnvironmentVariables.Count,
                    connectionReferenceCount = settings.ConnectionReferences.Count,
                    componentParameterCount = settings.TotalComponentParameters,
                    redactedCount = settings.RedactedCount,
                    environmentVariables = settings.EnvironmentVariables.Select(v => new
                    {
                        schemaName = v.SchemaName,
                        value = v.IsSecret ? "[REDACTED]" : v.Value,
                        redacted = v.IsSecret
                    }).ToArray(),
                    connectionReferences = settings.ConnectionReferences.Select(c => new
                    {
                        logicalName = c.LogicalName,
                        connectionId = c.IsSecret ? "[REDACTED]" : c.ConnectionId,
                        connectorId = c.ConnectorId,
                        redacted = c.IsSecret
                    }).ToArray()
                });
        }

        internal static async Task<(ValidatedDeploymentSettings? Settings, CallToolResult? Error)> ParseAndValidateSettingsAsync(
            McpPayload payload,
            Func<Task<string?>> getWorkspaceFolder,
            CancellationToken cancellationToken)
        {
            var rawFile = payload.GetNullableString("settings_file")?.Trim();
            var hasFile = !string.IsNullOrWhiteSpace(rawFile);
            var hasJson = payload.TryGetNode("settings_json", out var jsonNode) && jsonNode != null;

            if (!hasFile && !hasJson)
                return (null, null);

            if (hasFile && hasJson)
                return (null, McpToolResults.Error(
                    "Specify either payload.settings_file or payload.settings_json, not both."));

            string rawJson;
            string source;
            string? resolvedPath = null;

            if (hasFile)
            {
                source = "settings_file";
                var workspace = await getWorkspaceFolder().ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(workspace))
                    workspace = WorkspaceFolderHelper.ResolveFallbackDirectory(WorkspaceFolderHelper.GetCurrentDirectory());

                var fullWorkspace = Path.GetFullPath(workspace);
                var workspacePrefix = fullWorkspace.EndsWith(Path.DirectorySeparatorChar)
                    ? fullWorkspace
                    : fullWorkspace + Path.DirectorySeparatorChar;
                var candidate = Path.IsPathRooted(rawFile!)
                    ? Path.GetFullPath(rawFile!)
                    : Path.GetFullPath(Path.Combine(fullWorkspace, rawFile!));

                if (!candidate.StartsWith(workspacePrefix, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(candidate, fullWorkspace, StringComparison.OrdinalIgnoreCase))
                {
                    return (null, McpToolResults.Error(
                        "payload.settings_file must stay inside the active workspace directory."));
                }

                if (!File.Exists(candidate))
                    return (null, McpToolResults.Error($"Deployment settings file not found: '{candidate}'."));

                resolvedPath = candidate;
                rawJson = await File.ReadAllTextAsync(candidate, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                source = "settings_json";
                if (jsonNode is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var jsonStr))
                    rawJson = jsonStr;
                else
                    rawJson = jsonNode!.ToJsonString();
            }

            if (string.IsNullOrWhiteSpace(rawJson))
                return (null, McpToolResults.Error("Deployment settings JSON is empty."));

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(rawJson);
            }
            catch (JsonException ex)
            {
                var (redactedMsg, _) = WorkflowLogInspector.RedactSensitiveText(ex.Message);
                return (null, McpToolResults.Error(
                    $"Invalid deployment settings JSON: {redactedMsg}",
                    "Fix the JSON syntax before importing the solution."));
            }

            using (doc)
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    return (null, McpToolResults.Error(
                        "Deployment settings root must be a JSON object with 'EnvironmentVariables' and/or 'ConnectionReferences'."));

                var errors = new List<string>();
                var seenTopKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                JsonElement? envVarsEl = null;
                JsonElement? connRefsEl = null;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!AllowedSettingsTopKeys.Contains(prop.Name))
                    {
                        errors.Add($"Unknown top-level deployment settings key '{prop.Name}'. Allowed keys: EnvironmentVariables, ConnectionReferences.");
                        continue;
                    }
                    if (!seenTopKeys.Add(prop.Name))
                    {
                        errors.Add($"Duplicate top-level deployment settings key '{prop.Name}'.");
                        continue;
                    }
                    if (prop.Name.Equals("EnvironmentVariables", StringComparison.OrdinalIgnoreCase))
                        envVarsEl = prop.Value;
                    else if (prop.Name.Equals("ConnectionReferences", StringComparison.OrdinalIgnoreCase))
                        connRefsEl = prop.Value;
                }

                var envVars = new List<DeploymentEnvVar>();
                var seenEnvSchemas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (envVarsEl.HasValue)
                {
                    if (envVarsEl.Value.ValueKind != JsonValueKind.Array)
                    {
                        errors.Add("'EnvironmentVariables' must be a JSON array.");
                    }
                    else
                    {
                        var idx = 0;
                        foreach (var item in envVarsEl.Value.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object)
                            {
                                errors.Add($"EnvironmentVariables[{idx}] must be a JSON object.");
                                idx++;
                                continue;
                            }

                            string? schemaName = null;
                            var hasValueProp = false;
                            string valueStr = "";
                            foreach (var p in item.EnumerateObject())
                            {
                                if (!AllowedEnvVarKeys.Contains(p.Name))
                                {
                                    errors.Add($"EnvironmentVariables[{idx}] has unknown key '{p.Name}'. Allowed keys: SchemaName, Value.");
                                }
                                else if (p.Name.Equals("SchemaName", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                                        errors.Add($"EnvironmentVariables[{idx}].SchemaName must be a non-empty string.");
                                    else
                                        schemaName = p.Value.GetString()!.Trim();
                                }
                                else if (p.Name.Equals("Value", StringComparison.OrdinalIgnoreCase))
                                {
                                    hasValueProp = true;
                                    valueStr = p.Value.ValueKind switch
                                    {
                                        JsonValueKind.String => p.Value.GetString() ?? "",
                                        JsonValueKind.Null => "",
                                        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => p.Value.GetRawText(),
                                        _ => p.Value.GetRawText()
                                    };
                                }
                            }

                            if (schemaName == null)
                            {
                                if (!errors.Any(e => e.StartsWith($"EnvironmentVariables[{idx}].SchemaName", StringComparison.Ordinal)))
                                    errors.Add($"EnvironmentVariables[{idx}].SchemaName is required.");
                            }
                            else
                            {
                                if (!SchemaNamePattern.IsMatch(schemaName))
                                    errors.Add($"EnvironmentVariables[{idx}].SchemaName '{schemaName}' is invalid.");
                                else if (!seenEnvSchemas.Add(schemaName))
                                    errors.Add($"Duplicate EnvironmentVariables SchemaName '{schemaName}'.");
                            }

                            if (!hasValueProp)
                                errors.Add($"EnvironmentVariables[{idx}].Value is required.");

                            if (schemaName != null && hasValueProp)
                            {
                                var (_, textRedacted) = WorkflowLogInspector.RedactSensitiveText(valueStr);
                                var isSecret = SecretNamePattern.IsMatch(schemaName) || textRedacted;
                                envVars.Add(new DeploymentEnvVar(schemaName, valueStr, isSecret));
                            }

                            idx++;
                        }
                    }
                }

                var connRefs = new List<DeploymentConnRef>();
                var seenConnLogicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (connRefsEl.HasValue)
                {
                    if (connRefsEl.Value.ValueKind != JsonValueKind.Array)
                    {
                        errors.Add("'ConnectionReferences' must be a JSON array.");
                    }
                    else
                    {
                        var idx = 0;
                        foreach (var item in connRefsEl.Value.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object)
                            {
                                errors.Add($"ConnectionReferences[{idx}] must be a JSON object.");
                                idx++;
                                continue;
                            }

                            string? logicalName = null;
                            var hasConnectionId = false;
                            string connectionId = "";
                            string? connectorId = null;

                            foreach (var p in item.EnumerateObject())
                            {
                                if (!AllowedConnRefKeys.Contains(p.Name))
                                {
                                    errors.Add($"ConnectionReferences[{idx}] has unknown key '{p.Name}'. Allowed keys: LogicalName, ConnectionId, ConnectorId.");
                                }
                                else if (p.Name.Equals("LogicalName", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                                        errors.Add($"ConnectionReferences[{idx}].LogicalName must be a non-empty string.");
                                    else
                                        logicalName = p.Value.GetString()!.Trim();
                                }
                                else if (p.Name.Equals("ConnectionId", StringComparison.OrdinalIgnoreCase))
                                {
                                    hasConnectionId = true;
                                    if (p.Value.ValueKind == JsonValueKind.String)
                                        connectionId = p.Value.GetString()?.Trim() ?? "";
                                    else if (p.Value.ValueKind == JsonValueKind.Null)
                                        connectionId = "";
                                    else
                                        errors.Add($"ConnectionReferences[{idx}].ConnectionId must be a string.");
                                }
                                else if (p.Name.Equals("ConnectorId", StringComparison.OrdinalIgnoreCase))
                                {
                                    if (p.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.Value.GetString()))
                                        errors.Add($"ConnectionReferences[{idx}].ConnectorId must be a non-empty string.");
                                    else
                                        connectorId = p.Value.GetString()!.Trim();
                                }
                            }

                            if (logicalName == null)
                            {
                                if (!errors.Any(e => e.StartsWith($"ConnectionReferences[{idx}].LogicalName", StringComparison.Ordinal)))
                                    errors.Add($"ConnectionReferences[{idx}].LogicalName is required.");
                            }
                            else
                            {
                                if (!SchemaNamePattern.IsMatch(logicalName))
                                    errors.Add($"ConnectionReferences[{idx}].LogicalName '{logicalName}' is invalid.");
                                else if (!seenConnLogicalNames.Add(logicalName))
                                    errors.Add($"Duplicate ConnectionReferences LogicalName '{logicalName}'.");
                            }

                            if (!hasConnectionId)
                                errors.Add($"ConnectionReferences[{idx}].ConnectionId is required.");

                            if (connectorId == null)
                            {
                                if (!errors.Any(e => e.StartsWith($"ConnectionReferences[{idx}].ConnectorId", StringComparison.Ordinal)))
                                    errors.Add($"ConnectionReferences[{idx}].ConnectorId is required.");
                            }

                            if (logicalName != null && hasConnectionId && connectorId != null)
                            {
                                var (_, connRedacted) = WorkflowLogInspector.RedactSensitiveText(connectionId);
                                var isSecret = SecretNamePattern.IsMatch(logicalName) || connRedacted;
                                connRefs.Add(new DeploymentConnRef(logicalName, connectionId, connectorId, isSecret));
                            }

                            idx++;
                        }
                    }
                }

                if (errors.Count > 0)
                {
                    return (null, McpToolResults.Error(
                        $"Deployment settings validation failed with {errors.Count} error(s): {string.Join(" ", errors)}",
                        "Fix the deployment settings JSON and retry. No solution import was submitted.",
                        new { action = "validate_settings", status = "invalid", errors = errors.ToArray() }));
                }

                return (new ValidatedDeploymentSettings(source, resolvedPath, envVars, connRefs), null);
            }
        }

        internal static async Task<CallToolResult> HandleImportAsync(
            ConnectionBundle connection,
            McpPayload payload,
            Func<Task<string?>> getWorkspaceFolder,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            // Validate optional deployment settings BEFORE any Dataverse read/write or dry-run.
            var (deploymentSettings, settingsError) = await ParseAndValidateSettingsAsync(payload, getWorkspaceFolder, cancellationToken).ConfigureAwait(false);
            if (settingsError != null)
                return settingsError;

            var rawPath = payload.GetNullableString("file_path");
            if (string.IsNullOrWhiteSpace(rawPath))
                return McpToolResults.Error("payload.file_path (.zip solution package path) is required for solution import.");

            var filePath = rawPath.Trim();
            if (!Path.IsPathRooted(filePath))
            {
                var ws = await getWorkspaceFolder().ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(ws))
                    filePath = Path.GetFullPath(Path.Combine(ws, filePath));
            }

            if (!File.Exists(filePath))
                return McpToolResults.Error($"Solution package file not found: '{filePath}'.");

            var zipBytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
            var (zipInfo, zipError) = InspectSolutionZip(zipBytes);
            if (zipError != null || zipInfo == null)
                return McpToolResults.Error(zipError ?? "Invalid solution .zip archive.");

            string scope;
            try { scope = DescribeImport(zipBytes); }
            catch (Exception ex) when (ex is XmlException or InvalidDataException or ArgumentException)
            {
                return McpToolResults.Error("Cannot verify customizations.xml in the solution package. Import was not submitted.");
            }
            var overwriteUnmanaged = payload.GetBool("overwrite_unmanaged_customizations", true);
            var publishWorkflows = payload.GetBool("publish_workflows", true);
            var holdingSolution = payload.GetBool("holding_solution", false);
            var runAsync = payload.GetBool("async", false);
            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;

            var existing = FindExistingSolution(connection.OrgService, zipInfo.UniqueName);
            var existingInfo = existing == null ? null : new
            {
                solutionId = existing.Id,
                uniqueName = existing.GetAttributeValue<string>("uniquename"),
                version = existing.GetAttributeValue<string>("version"),
                isManaged = existing.GetAttributeValue<bool?>("ismanaged") ?? false
            };

            if (dryRun)
            {
                var summary = $"Would import {(zipInfo.IsManaged ? "managed" : "unmanaged")} solution '{zipInfo.UniqueName}' v{zipInfo.Version} ({zipInfo.SizeBytes:N0} bytes) into '{connection.EnvFolderName}'" +
                              (existingInfo != null ? $" (existing v{existingInfo.version})." : " (new solution).");
                return McpToolResults.DryRun(summary, new
                {
                    action = "import",
                    status = "not_executed",
                    filePath,
                    package = zipInfo,
                    irreversibleScope = scope,
                    existingSolution = existingInfo,
                    deploymentSettings = deploymentSettings?.ToSanitizedSummary(),
                    options = new { overwriteUnmanaged, publishWorkflows, holdingSolution, async = runAsync }
                });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } gate)
                return gate;

            // Import exactly the bytes inspected here, never re-open the path after confirmation.
            // Package contents can affect table metadata even when no known flag is present in XML.
            var host = TableCapabilitiesOperation.Host(connection);
            var target = $"Import {(zipInfo.IsManaged ? "managed" : "unmanaged")} solution \"{zipInfo.UniqueName}\" v{zipInfo.Version} into {connection.EnvFolderName} ({host})";
            var bypassPolicy = connection.Context.ElicitationPolicy;
            var confirm = !bypassPolicy.BypassAll && !(bypassPolicy.BypassWhenUnsupported && askUser == null) && string.IsNullOrWhiteSpace(host)
                ? new ConfirmationOutcome(ConfirmationDecision.Unavailable, InteractiveConfirmation.UnsupportedDiagnostic("environment_host_missing"))
                : await InteractiveConfirmation.RequestAsync(
                    askUser, $"{target}?\n{scope}\n{(zipInfo.IsManaged ? "Managed changes may be published immediately." : "Unmanaged changes may require publishing.")}" +
                        $"\nSHA-256: {Convert.ToHexString(SHA256.HashData(zipBytes))}",
                    "confirm_solution_import", "Yes, import this package including irreversible settings",
                    cancellationToken, bypassPolicy, treatFalseAsDeclined: true, actionDescription: target).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(confirm, $"Importing solution '{zipInfo.UniqueName}'",
                    new { action = "import" }, InteractiveConfirmation.MandatoryFormHint);

            var reporter = McpProgressContext.Current;
            OrganizationResponse SubmitApprovedPackage(OrganizationRequest request)
            {
                cancellationToken.ThrowIfCancellationRequested();
                connection.Context.AssertMutationAllowed(request.RequestName);
                if (!ReferenceEquals(request["CustomizationFile"], zipBytes))
                    throw new InvalidOperationException("Solution package differs from the approved package.");
                return connection.OrgService.Execute(request);
            }

            var importJobId = Guid.NewGuid();
            if (runAsync)
            {
                await reporter.ReportAsync(
                    1, 2,
                    $"Submitting async import for solution '{zipInfo.UniqueName}' v{zipInfo.Version} ({zipInfo.SizeBytes:N0} bytes)...",
                    force: true,
                    cancellationToken).ConfigureAwait(false);

                var asyncReq = new OrganizationRequest("ImportSolutionAsync")
                {
                    ["CustomizationFile"] = zipBytes,
                    ["OverwriteUnmanagedCustomizations"] = overwriteUnmanaged,
                    ["PublishWorkflows"] = publishWorkflows,
                    ["HoldingSolution"] = holdingSolution
                };
                if (deploymentSettings != null && deploymentSettings.TotalComponentParameters > 0)
                    asyncReq["ComponentParameters"] = deploymentSettings.ToComponentParameters();
                OrganizationResponse resp;
                using (reporter.StartHeartbeat($"Submitting async import for '{zipInfo.UniqueName}'", 1, 2))
                {
                    resp = SubmitApprovedPackage(asyncReq);
                }
                var asyncOpId = resp.Results.TryGetValue("AsyncOperationId", out var opObj) && opObj is Guid g ? g : Guid.Empty;
                var jobKey = resp.Results.TryGetValue("ImportJobKey", out var jkObj) && jkObj is Guid jg ? jg : importJobId;

                await reporter.ReportAsync(
                    2, 2,
                    $"Submitted async import for solution '{zipInfo.UniqueName}' v{zipInfo.Version}.",
                    force: true,
                    cancellationToken).ConfigureAwait(false);

                return McpToolResults.Success(
                    $"Submitted async import for solution '{zipInfo.UniqueName}' v{zipInfo.Version} (asyncOperationId={asyncOpId:D}).",
                    new
                    {
                        action = "import",
                        status = "submitted_async",
                        asyncOperationId = asyncOpId,
                        importJobId = jobKey,
                        package = zipInfo,
                        existingSolution = existingInfo,
                        deploymentSettings = deploymentSettings?.ToSanitizedSummary(),
                        nextStep = "Monitor progress with inspect_diagnostics(resource='solution_history', options={action:'import_log', import_job_id:'...', async_operation_id:'...'})."
                    });
            }

            await reporter.ReportAsync(
                1, 3,
                $"Uploading & importing {(zipInfo.IsManaged ? "managed" : "unmanaged")} solution '{zipInfo.UniqueName}' v{zipInfo.Version} ({zipInfo.SizeBytes:N0} bytes)...",
                force: true,
                cancellationToken).ConfigureAwait(false);

            var syncReq = new ImportSolutionRequest
            {
                CustomizationFile = zipBytes,
                OverwriteUnmanagedCustomizations = overwriteUnmanaged,
                PublishWorkflows = publishWorkflows,
                HoldingSolution = holdingSolution,
                ImportJobId = importJobId
            };
            if (deploymentSettings != null && deploymentSettings.TotalComponentParameters > 0)
                syncReq.ComponentParameters = deploymentSettings.ToComponentParameters();
            using (reporter.StartHeartbeat($"Importing solution '{zipInfo.UniqueName}' v{zipInfo.Version}", 2, 3))
            {
                SubmitApprovedPackage(syncReq);
            }

            await reporter.ReportAsync(
                3, 3,
                $"Imported solution '{zipInfo.UniqueName}' v{zipInfo.Version}.",
                force: true,
                cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Imported {(zipInfo.IsManaged ? "managed" : "unmanaged")} solution '{zipInfo.UniqueName}' v{zipInfo.Version} into '{connection.EnvFolderName}' (importJobId={importJobId:D}).",
                new
                {
                    action = "import",
                    status = "imported",
                    importJobId,
                    package = zipInfo,
                    existingSolution = existingInfo,
                    deploymentSettings = deploymentSettings?.ToSanitizedSummary(),
                    options = new { overwriteUnmanaged, publishWorkflows, holdingSolution }
                });
        }

        private static string DescribeImport(byte[] bytes)
        {
            // The list is informational only. Even a manifest-only package needs explicit consent.
            var warning = "This entire package may permanently enable table settings: " +
                string.Join(", ", TableCapabilitiesOperation.Keys) + ". These settings cannot be undone.";
            using var stream = new MemoryStream(bytes, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            var entries = archive.Entries.Where(e => e.Name.Equals("customizations.xml", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (entries.Length > 1)
                throw new ArgumentException("Multiple customizations.xml entries make the import scope ambiguous.");
            if (entries.Length == 0)
                return warning + "\nNo customization inventory. Review the entire package before approving.";

            using var input = entries[0].Open();
            using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 64 * 1024 * 1024 });
            var inventory = new System.Collections.Generic.List<string>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || !reader.LocalName.Equals("entity", StringComparison.OrdinalIgnoreCase) || reader.GetAttribute("Name") is not string name)
                    continue;
                using var subtree = reader.ReadSubtree();
                var enabled = XElement.Load(subtree).Elements()
                    .Where(e => e.Value.Trim() == "1" || bool.TryParse(e.Value, out var on) && on)
                    .Select(e => e.Name.LocalName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var flags = TableCapabilitiesOperation.ImportKeys(enabled);
                if (flags.Length > 0)
                    inventory.Add($"{name}: {string.Join(", ", flags)}");
            }
            return warning + (inventory.Count == 0
                ? "\nNo recognized flags in table definitions. Review the entire package before approving."
                : "\nDetected in table definitions (may include existing settings):\n" + string.Join("\n", inventory));
        }

        internal static (SolutionZipInfo? Info, string? Error) InspectSolutionZip(byte[] zipBytes)
        {
            if (zipBytes == null || zipBytes.Length == 0)
                return (null, "Solution .zip file is empty.");

            try
            {
                using var ms = new MemoryStream(zipBytes);
                using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
                var solEntry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.FullName, "solution.xml", StringComparison.OrdinalIgnoreCase) ||
                    e.FullName.EndsWith("/solution.xml", StringComparison.OrdinalIgnoreCase));

                if (solEntry == null)
                    return (null, "Archive is not a valid Dataverse solution package (missing solution.xml).");

                using var stream = solEntry.Open();
                var doc = XDocument.Load(stream);
                var manifest = doc.Root?.Element("SolutionManifest");
                if (manifest == null)
                    return (null, "solution.xml is missing <SolutionManifest>.");

                var uniqueName = manifest.Element("UniqueName")?.Value?.Trim() ?? "";
                var version = manifest.Element("Version")?.Value?.Trim() ?? "0.0.0.0";
                var managedRaw = manifest.Element("Managed")?.Value?.Trim() ?? "0";
                var isManaged = managedRaw == "1" || managedRaw.Equals("true", StringComparison.OrdinalIgnoreCase);
                var displayName = manifest.Element("LocalizedNames")?.Elements("LocalizedName")
                    .FirstOrDefault()?.Attribute("description")?.Value?.Trim() ?? uniqueName;
                var publisher = manifest.Element("Publisher")?.Element("UniqueName")?.Value?.Trim() ?? "";

                if (string.IsNullOrWhiteSpace(uniqueName))
                    return (null, "solution.xml <UniqueName> is empty.");

                return (new SolutionZipInfo(uniqueName, displayName, version, isManaged, publisher, zipBytes.LongLength), null);
            }
            catch (InvalidDataException ex)
            {
                return (null, $"Invalid .zip archive: {ex.Message}");
            }
            catch (Exception ex)
            {
                return (null, $"Failed to read solution.xml from package: {ex.Message}");
            }
        }

        private static Entity? FindExistingSolution(IOrganizationService orgService, string uniqueName)
        {
            var query = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "version", "ismanaged"),
                TopCount = 1
            };
            query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, uniqueName);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }
    }
}
