#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mail;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    internal static class PublisherManagement
    {
        internal static readonly string[] AllowedPayloadKeys =
        [
            "unique_name",
            "display_name",
            "description",
            "prefix",
            "option_value_prefix",
            "website_url",
            "email",
            "phone",
            "address_line1",
            "address_line2",
            "city",
            "state_or_province",
            "postal_code",
            "country",
            "max_records",
            "include_microsoft",
            "backup_path"
        ];

        private enum ContactFieldKind { Text, Url, Email }

        private sealed record ContactFieldSpec(
            string PayloadKey,
            string LogicalName,
            string OutputProperty,
            int MaxLength,
            ContactFieldKind Kind,
            string? AliasKey = null);

        private static readonly ContactFieldSpec[] ContactFields =
        [
            new("website_url", "supportingwebsiteurl", "websiteUrl", 200, ContactFieldKind.Url, AliasKey: "supporting_website_url"),
            new("email", "emailaddress", "email", 100, ContactFieldKind.Email),
            new("phone", "address1_telephone1", "phone", 50, ContactFieldKind.Text),
            new("address_line1", "address1_line1", "addressLine1", 250, ContactFieldKind.Text),
            new("address_line2", "address1_line2", "addressLine2", 250, ContactFieldKind.Text),
            new("city", "address1_city", "city", 80, ContactFieldKind.Text),
            new("state_or_province", "address1_stateorprovince", "stateOrProvince", 50, ContactFieldKind.Text),
            new("postal_code", "address1_postalcode", "postalCode", 20, ContactFieldKind.Text),
            new("country", "address1_country", "country", 80, ContactFieldKind.Text)
        ];

        private static readonly Regex PrefixPattern = new(@"^[a-z][a-z0-9]{1,7}$", RegexOptions.CultureInvariant);
        private static readonly Regex UniqueNamePattern = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant);
        private static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s.]+(?:\.[^@\s.]+)+$", RegexOptions.CultureInvariant);
        private static readonly HashSet<string> ReservedPrefixes = new(StringComparer.OrdinalIgnoreCase)
        {
            "mscrm", "crm", "msdyn", "adx", "mspp", "msfp", "msft"
        };

        internal static CallToolResult Run(ConnectionBundle connection, string action, string? target,
            McpPayload payload, CancellationToken cancellationToken) =>
            RunAsync(connection, action, target, payload, null, null, cancellationToken).GetAwaiter().GetResult();

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle connection,
            string action,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var normalizedAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
            if (normalizedAction is not ("list" or "detail" or "create" or "update" or "delete" or "undo"))
                return McpToolResults.Error($"Invalid action '{action?.Trim()}' for resource 'publisher'.",
                    "Valid actions: 'list' (default), 'detail', 'create', 'update', 'delete', 'undo'.");

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return normalizedAction switch
                {
                    "list" => HandleList(connection.OrgService, payload),
                    "detail" => HandleDetail(connection.OrgService, target, payload),
                    "create" => HandleCreate(connection, payload),
                    "delete" => await HandleDeleteAsync(connection, target, payload, askUser, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    "undo" => await HandleUndoAsync(connection, payload, resolveWorkspace, cancellationToken).ConfigureAwait(false),
                    _ => HandleUpdate(connection, target, payload)
                };
            }
            catch (ArgumentException ex)
            {
                return McpToolResults.Error(ex.Message, "Check payload types and retry. Call read_instruction(name='docs://instructions_for_manage_admin', section='publisher') for the publisher fields and examples.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(IOrganizationService orgService, McpPayload payload)
        {
            var includeMicrosoft = payload.GetBool("include_microsoft", false);
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 50), 1, 500);

            var query = new QueryExpression("publisher")
            {
                ColumnSet = PublisherColumns(),
                Orders = { new OrderExpression("friendlyname", OrderType.Ascending) }
            };

            var rows = orgService.RetrieveMultiple(query)?.Entities?.ToList() ?? [];
            var filtered = rows.Where(row => includeMicrosoft || !IsMicrosoftOrReadOnly(row)).ToList();
            var items = filtered.Take(maxRecords).Select(FormatPublisher).ToArray();

            return McpToolResults.Success(
                $"Found {filtered.Count} publisher(s)" + (filtered.Count > items.Length ? $" (showing {items.Length})." : "."),
                new
                {
                    action = "list",
                    status = "success",
                    totalCount = filtered.Count,
                    truncated = filtered.Count > items.Length,
                    publishers = items
                });
        }

        private static CallToolResult HandleDetail(IOrganizationService orgService, string? target, McpPayload payload)
        {
            var selector = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target is required for publisher detail.",
                    "Pass the publisher GUID, unique name, display name, or prefix in target.");

            var (publisher, error) = ResolvePublisher(orgService, selector);
            if (error != null)
                return error;

            var solutionQuery = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "version", "ismanaged"),
                Criteria = new FilterExpression
                {
                    Conditions =
                    {
                        new ConditionExpression("publisherid", ConditionOperator.Equal, publisher!.Id),
                        new ConditionExpression("isvisible", ConditionOperator.Equal, true)
                    }
                },
                Orders = { new OrderExpression("friendlyname", OrderType.Ascending) }
            };
            var solutions = (orgService.RetrieveMultiple(solutionQuery)?.Entities?.ToList() ?? [])
                .Select(s => new
                {
                    solutionId = s.Id,
                    uniqueName = s.GetAttributeValue<string>("uniquename"),
                    displayName = s.GetAttributeValue<string>("friendlyname"),
                    version = s.GetAttributeValue<string>("version"),
                    isManaged = s.GetAttributeValue<bool>("ismanaged")
                }).ToArray();

            return McpToolResults.Success(
                $"Publisher '{publisher.GetAttributeValue<string>("friendlyname")}' ({publisher.GetAttributeValue<string>("customizationprefix")}).",
                new
                {
                    action = "detail",
                    status = "success",
                    publisher = FormatPublisher(publisher),
                    solutionCount = solutions.Length,
                    solutions
                });
        }

        private static CallToolResult HandleCreate(ConnectionBundle connection, McpPayload payload)
        {
            var displayName = payload.GetString("display_name");
            if (string.IsNullOrWhiteSpace(displayName))
                return McpToolResults.Error("payload.display_name is required for publisher create.");

            var rawPrefix = payload.GetString("prefix");
            if (string.IsNullOrWhiteSpace(rawPrefix))
                return McpToolResults.Error("payload.prefix is required for publisher create.",
                    "Provide a lowercase alphanumeric prefix of 2-8 characters starting with a letter (e.g. 'ctr').");

            var prefix = rawPrefix.Trim().ToLowerInvariant();
            if (!PrefixPattern.IsMatch(prefix))
                return McpToolResults.Error($"Invalid publisher prefix '{rawPrefix.Trim()}'.",
                    "Prefix must be 2-8 lowercase ASCII letters/digits starting with a letter (e.g. 'ctr', 'abiz').");
            if (ReservedPrefixes.Contains(prefix))
                return McpToolResults.Error($"Publisher prefix '{prefix}' is reserved by Microsoft/Dataverse.");

            var uniqueName = payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(uniqueName))
                uniqueName = DeriveUniqueName(displayName, prefix);
            else if (!UniqueNamePattern.IsMatch(uniqueName))
                return McpToolResults.Error($"Invalid payload.unique_name '{uniqueName}'.",
                    "unique_name must start with an ASCII letter or underscore and contain only letters, digits, and underscores.");

            var description = payload.GetString("description");
            var (contactValues, contactError) = ParseContactFields(payload);
            if (contactError != null)
                return contactError;

            var existingPublishers = connection.OrgService.RetrieveMultiple(new QueryExpression("publisher")
            {
                ColumnSet = new ColumnSet("publisherid", "uniquename", "customizationprefix", "customizationoptionvalueprefix")
            })?.Entities?.ToList() ?? [];

            if (existingPublishers.Any(p => string.Equals(p.GetAttributeValue<string>("uniquename"), uniqueName, StringComparison.OrdinalIgnoreCase)))
                return McpToolResults.Error($"A publisher with unique name '{uniqueName}' already exists.");
            if (existingPublishers.Any(p => string.Equals(p.GetAttributeValue<string>("customizationprefix"), prefix, StringComparison.OrdinalIgnoreCase)))
                return McpToolResults.Error($"A publisher with prefix '{prefix}' already exists.");

            int optionValuePrefix;
            if (payload.HasKey("option_value_prefix"))
            {
                optionValuePrefix = payload.GetInt("option_value_prefix", 0);
                if (optionValuePrefix is < 10000 or > 99999)
                    return McpToolResults.Error("payload.option_value_prefix must be an integer between 10000 and 99999.");
            }
            else
            {
                optionValuePrefix = PickUnusedOptionValuePrefix(existingPublishers);
            }

            var entity = new Entity("publisher")
            {
                ["uniquename"] = uniqueName,
                ["friendlyname"] = displayName,
                ["customizationprefix"] = prefix,
                ["customizationoptionvalueprefix"] = optionValuePrefix
            };
            if (!string.IsNullOrWhiteSpace(description))
                entity["description"] = description;
            foreach (var (spec, value) in contactValues)
            {
                if (value != null)
                    entity[spec.LogicalName] = value;
            }

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would create publisher '{displayName}' (uniqueName='{uniqueName}', prefix='{prefix}', optionValuePrefix={optionValuePrefix}).",
                    new
                    {
                        action = "create",
                        status = "not_executed",
                        uniqueName,
                        displayName,
                        description = string.IsNullOrWhiteSpace(description) ? null : description,
                        prefix,
                        optionValuePrefix,
                        websiteUrl = entity.GetAttributeValue<string>("supportingwebsiteurl"),
                        email = entity.GetAttributeValue<string>("emailaddress"),
                        phone = entity.GetAttributeValue<string>("address1_telephone1"),
                        addressLine1 = entity.GetAttributeValue<string>("address1_line1"),
                        addressLine2 = entity.GetAttributeValue<string>("address1_line2"),
                        city = entity.GetAttributeValue<string>("address1_city"),
                        stateOrProvince = entity.GetAttributeValue<string>("address1_stateorprovince"),
                        postalCode = entity.GetAttributeValue<string>("address1_postalcode"),
                        country = entity.GetAttributeValue<string>("address1_country")
                    });
            }

            var id = DataverseMutationExecutor.Create(connection.Context, connection.OrgService, entity);
            entity.Id = id;
            var saved = TryReadBackPublisher(connection.OrgService, id) ?? entity;

            return McpToolResults.Success(
                $"Created publisher '{displayName}' (prefix='{prefix}', id={id:D}).",
                new
                {
                    action = "create",
                    status = "created",
                    publisherId = id,
                    uniqueName = saved.GetAttributeValue<string>("uniquename") ?? uniqueName,
                    displayName = saved.GetAttributeValue<string>("friendlyname") ?? displayName,
                    description = saved.GetAttributeValue<string>("description"),
                    prefix = saved.GetAttributeValue<string>("customizationprefix") ?? prefix,
                    optionValuePrefix = saved.Contains("customizationoptionvalueprefix")
                        ? saved.GetAttributeValue<int>("customizationoptionvalueprefix")
                        : optionValuePrefix,
                    websiteUrl = saved.GetAttributeValue<string>("supportingwebsiteurl"),
                    email = saved.GetAttributeValue<string>("emailaddress"),
                    phone = saved.GetAttributeValue<string>("address1_telephone1"),
                    addressLine1 = saved.GetAttributeValue<string>("address1_line1"),
                    addressLine2 = saved.GetAttributeValue<string>("address1_line2"),
                    city = saved.GetAttributeValue<string>("address1_city"),
                    stateOrProvince = saved.GetAttributeValue<string>("address1_stateorprovince"),
                    postalCode = saved.GetAttributeValue<string>("address1_postalcode"),
                    country = saved.GetAttributeValue<string>("address1_country"),
                    publisher = FormatPublisher(saved)
                });
        }

        private static CallToolResult HandleUpdate(ConnectionBundle connection, string? target, McpPayload payload)
        {
            var selector = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target is required for publisher update.",
                    "Pass the publisher GUID, unique name, display name, or prefix in target.");

            if (payload.HasKey("prefix"))
                return McpToolResults.Error("Publisher customization prefix cannot be changed via update.",
                    "Omit payload.prefix. Mutable fields: display_name, description, option_value_prefix, website_url, email, phone, address_line1, address_line2, city, state_or_province, postal_code, country.");
            if (payload.HasKey("unique_name") && !string.IsNullOrWhiteSpace(target))
                return McpToolResults.Error("Publisher unique_name is immutable after creation.",
                    "Omit payload.unique_name when updating a publisher.");

            var (contactValues, contactError) = ParseContactFields(payload);
            if (contactError != null)
                return contactError;

            var (publisher, error) = ResolvePublisher(connection.OrgService, selector);
            if (error != null)
                return error;

            if (publisher!.GetAttributeValue<bool>("isreadonly"))
                return McpToolResults.Error($"Publisher '{publisher.GetAttributeValue<string>("friendlyname")}' is read-only and cannot be modified.");

            var update = new Entity("publisher", publisher.Id);
            var changes = new Dictionary<string, object?>();

            if (payload.HasKey("display_name"))
            {
                var displayName = payload.GetString("display_name");
                if (string.IsNullOrWhiteSpace(displayName))
                    return McpToolResults.Error("payload.display_name cannot be empty.");
                if (!string.Equals(displayName, publisher.GetAttributeValue<string>("friendlyname"), StringComparison.Ordinal))
                {
                    update["friendlyname"] = displayName;
                    changes["displayName"] = displayName;
                }
            }

            if (payload.HasKey("description"))
            {
                var desc = payload.GetNullableString("description") ?? "";
                if (!string.Equals(desc, publisher.GetAttributeValue<string>("description") ?? "", StringComparison.Ordinal))
                {
                    update["description"] = desc;
                    changes["description"] = desc;
                }
            }

            if (payload.HasKey("option_value_prefix"))
            {
                var optionValuePrefix = payload.GetInt("option_value_prefix", 0);
                if (optionValuePrefix is < 10000 or > 99999)
                    return McpToolResults.Error("payload.option_value_prefix must be an integer between 10000 and 99999.");
                if (optionValuePrefix != publisher.GetAttributeValue<int>("customizationoptionvalueprefix"))
                {
                    update["customizationoptionvalueprefix"] = optionValuePrefix;
                    changes["optionValuePrefix"] = optionValuePrefix;
                }
            }

            foreach (var (spec, newValue) in contactValues)
            {
                var currentValue = publisher.GetAttributeValue<string>(spec.LogicalName);
                var normalizedCurrent = string.IsNullOrEmpty(currentValue) ? null : currentValue;
                if (!string.Equals(newValue, normalizedCurrent, StringComparison.Ordinal))
                {
                    update[spec.LogicalName] = newValue;
                    changes[spec.OutputProperty] = newValue;
                }
            }

            if (changes.Count == 0)
                return McpToolResults.Success("Publisher already matches the requested values.", new
                {
                    action = "update",
                    status = "no_changes",
                    publisherId = publisher.Id,
                    uniqueName = publisher.GetAttributeValue<string>("uniquename"),
                    publisher = FormatPublisher(publisher)
                });

            var dryRun = connection.Options.DryRun || connection.Context.MutationsBlocked;
            if (dryRun)
            {
                return McpToolResults.DryRun(
                    $"Would update publisher '{publisher.GetAttributeValue<string>("uniquename")}' ({string.Join(", ", changes.Keys)}).",
                    new
                    {
                        action = "update",
                        status = "not_executed",
                        publisherId = publisher.Id,
                        uniqueName = publisher.GetAttributeValue<string>("uniquename"),
                        changes
                    });
            }

            DataverseMutationExecutor.Update(connection.Context, connection.OrgService, update);
            var saved = TryReadBackPublisher(connection.OrgService, publisher.Id) ?? MergeUpdatedPublisher(publisher, update);

            return McpToolResults.Success(
                $"Updated publisher '{publisher.GetAttributeValue<string>("uniquename")}'.",
                new
                {
                    action = "update",
                    status = "updated",
                    publisherId = publisher.Id,
                    uniqueName = publisher.GetAttributeValue<string>("uniquename"),
                    changes,
                    publisher = FormatPublisher(saved)
                });
        }

        private static async Task<CallToolResult> HandleDeleteAsync(
            ConnectionBundle connection,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var selector = !string.IsNullOrWhiteSpace(target) ? target.Trim() : payload.GetString("unique_name");
            if (string.IsNullOrWhiteSpace(selector))
                return McpToolResults.Error("target is required for publisher delete.",
                    "Pass the publisher GUID, unique name, display name, or prefix in target.");

            var progress = McpProgressContext.Current;
            await McpDeletePipeline.ReportStageAsync(progress, 10, $"Resolving publisher '{selector}'...", cancellationToken).ConfigureAwait(false);

            var (publisher, error) = ResolvePublisher(connection.OrgService, selector);
            if (error != null)
                return error;

            var uniqueName = publisher!.GetAttributeValue<string>("uniquename") ?? publisher.Id.ToString("D");
            var displayName = publisher.GetAttributeValue<string>("friendlyname") ?? uniqueName;
            var prefix = publisher.GetAttributeValue<string>("customizationprefix") ?? "";
            var optionValuePrefix = publisher.GetAttributeValue<int>("customizationoptionvalueprefix");

            if (IsProtectedPublisher(publisher))
                return McpToolResults.Error(
                    $"Publisher '{displayName}' ({uniqueName}) is read-only or a protected Microsoft/Default publisher and cannot be deleted.");

            await McpDeletePipeline.ReportStageAsync(progress, 30, $"Checking solutions referencing publisher '{uniqueName}'...", cancellationToken).ConfigureAwait(false);

            var solutionQuery = new QueryExpression("solution")
            {
                ColumnSet = new ColumnSet("solutionid", "uniquename", "friendlyname", "version", "ismanaged"),
                TopCount = 20
            };
            solutionQuery.Criteria.AddCondition("publisherid", ConditionOperator.Equal, publisher.Id);
            var dependentSolutions = connection.OrgService.RetrieveMultiple(solutionQuery)?.Entities?.ToList() ?? [];
            if (dependentSolutions.Count > 0)
            {
                var solList = dependentSolutions.Select(s => new
                {
                    solutionId = s.Id,
                    uniqueName = s.GetAttributeValue<string>("uniquename"),
                    displayName = s.GetAttributeValue<string>("friendlyname"),
                    version = s.GetAttributeValue<string>("version"),
                    isManaged = s.GetAttributeValue<bool>("ismanaged")
                }).ToArray();
                var names = string.Join(", ", solList.Take(5).Select(s => s.uniqueName ?? s.displayName ?? s.solutionId.ToString("D")));
                return McpToolResults.Error(
                    $"Publisher '{displayName}' ({uniqueName}) cannot be deleted because {solList.Length} solution(s) still reference it ({names}).",
                    "Delete or reassign all solutions owned by this publisher first, then retry publisher delete.",
                    new
                    {
                        action = "delete",
                        status = "blocked_dependencies",
                        publisherId = publisher.Id,
                        uniqueName,
                        dependentSolutionCount = solList.Length,
                        solutions = solList
                    });
            }

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would DELETE publisher '{displayName}' (uniqueName='{uniqueName}', prefix='{prefix}', optionValuePrefix={optionValuePrefix}). Dependent solutions: 0.",
                    new
                    {
                        action = "delete",
                        status = "not_executed",
                        publisherId = publisher.Id,
                        uniqueName,
                        displayName,
                        prefix,
                        optionValuePrefix,
                        dependentSolutionCount = 0
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } roleGateError)
                return roleGateError;

            await McpDeletePipeline.ReportStageAsync(progress, 50, $"Requesting confirmation to delete publisher '{uniqueName}'...", cancellationToken).ConfigureAwait(false);

            var envName = string.IsNullOrWhiteSpace(connection.EnvFolderName) ? "default" : connection.EnvFolderName;
            var blocked = await InteractiveConfirmation.ConfirmAsync(
                askUser,
                connection.Context.BypassElicitation,
                $"Delete publisher \"{displayName}\" (prefix: {prefix}) in {envName}?\n" +
                "Backup saved automatically. Cannot be undone.",
                "confirmDeletePublisher",
                "Yes, delete publisher",
                $"Deleting publisher '{uniqueName}'",
                cancelledResult: new
                {
                    action = "delete",
                    status = "not_confirmed",
                    publisherId = publisher.Id,
                    uniqueName,
                    displayName,
                    prefix
                },
                treatFalseAsDeclined: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (blocked != null) return blocked;
            cancellationToken.ThrowIfCancellationRequested();

            await McpDeletePipeline.ReportStageAsync(progress, 65, $"Saving backup of publisher '{uniqueName}'...", cancellationToken).ConfigureAwait(false);

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var backupPath = McpUndoPipeline.SaveEnvelopeBackup(
                workspace,
                connection.EnvFolderName,
                McpUndoPipeline.ResolveHost(connection.OrgService, connection.EnvironmentHost),
                tool: "manage_admin",
                resource: "publisher",
                action: "delete",
                objectId: publisher.Id,
                objectName: uniqueName,
                undoSupported: true,
                suffixWithExt: "delete.publisher.json",
                data: new
                {
                    backedUpAtUtc = DateTime.UtcNow,
                    publisher = FormatPublisher(publisher)
                });

            await McpDeletePipeline.ReportStageAsync(progress, 80, $"Deleting publisher '{uniqueName}' from Dataverse...", cancellationToken).ConfigureAwait(false);

            using (progress.StartHeartbeat($"Deleting publisher '{uniqueName}'", 85, 100))
            {
                DataverseMutationExecutor.Delete(connection.Context, connection.OrgService, "publisher", publisher.Id);
            }

            await McpDeletePipeline.ReportStageAsync(progress, 100, $"Deleted publisher '{uniqueName}'.", cancellationToken).ConfigureAwait(false);

            return McpToolResults.Success(
                $"Deleted publisher '{displayName}' (uniqueName='{uniqueName}', prefix='{prefix}'). Backup: {backupPath}",
                new
                {
                    action = "delete",
                    status = "deleted",
                    publisherId = publisher.Id,
                    uniqueName,
                    displayName,
                    prefix,
                    backupPath
                });
        }

        private static async Task<CallToolResult> HandleUndoAsync(
            ConnectionBundle connection,
            McpPayload payload,
            Func<Task<string?>>? resolveWorkspace,
            CancellationToken cancellationToken)
        {
            var backupPathInput = payload.GetNullableString("backup_path");
            if (string.IsNullOrWhiteSpace(backupPathInput))
                return McpToolResults.Error("payload.backup_path is required for publisher undo.",
                    "Pass the .publisher.json backup path returned by a previous delete.");

            var workspace = resolveWorkspace != null ? await resolveWorkspace().ConfigureAwait(false) : null;
            var currentHost = McpUndoPipeline.ResolveHost(connection.OrgService, connection.EnvironmentHost);
            var (loaded, loadError) = McpUndoPipeline.LoadEnvelope(
                backupPathInput,
                workspace,
                expectedResource: "publisher",
                currentEnvironmentHost: currentHost,
                requiredExtension: ".publisher.json");
            if (loadError != null || loaded == null)
                return loadError!;

            var data = loaded.Envelope.Data;
            if (!McpUndoPipeline.TryGetPropertyIgnoreCase(data, "publisher", out var pubEl) ||
                pubEl.ValueKind != System.Text.Json.JsonValueKind.Object)
                return McpToolResults.Error($"Backup file '{loaded.ResolvedPath}' is missing 'publisher' object.");

            var backupId = McpUndoPipeline.GetGuid(pubEl, "publisherId") ?? Guid.Empty;
            var uniqueName = McpUndoPipeline.GetString(pubEl, "uniqueName");
            var displayName = McpUndoPipeline.GetString(pubEl, "displayName") ?? uniqueName;
            var description = McpUndoPipeline.GetString(pubEl, "description");
            var prefix = McpUndoPipeline.GetString(pubEl, "prefix");
            var optionValuePrefix = McpUndoPipeline.GetInt(pubEl, "optionValuePrefix") ?? 10000;

            if (string.IsNullOrWhiteSpace(uniqueName) || string.IsNullOrWhiteSpace(prefix))
                return McpToolResults.Error($"Backup file '{loaded.ResolvedPath}' is missing required uniqueName or prefix.");

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would UNDO delete (re-create) publisher '{displayName}' (uniqueName='{uniqueName}', prefix='{prefix}', optionValuePrefix={optionValuePrefix}) from '{loaded.ResolvedPath}'.",
                    new { action = "undo", status = "not_executed", publisherId = backupId, uniqueName, displayName, prefix, optionValuePrefix, restoredFromBackup = loaded.ResolvedPath });

            if (RoleGateHelper.EnsureSystemAdministrator(connection.OrgService) is { } roleError)
                return roleError;

            cancellationToken.ThrowIfCancellationRequested();
            var pubEntity = new Entity("publisher")
            {
                ["uniquename"] = uniqueName,
                ["friendlyname"] = displayName ?? uniqueName,
                ["customizationprefix"] = prefix,
                ["customizationoptionvalueprefix"] = optionValuePrefix
            };
            if (!string.IsNullOrEmpty(description))
                pubEntity["description"] = description;
            foreach (var spec in ContactFields)
            {
                var val = McpUndoPipeline.GetString(pubEl, spec.OutputProperty);
                if (!string.IsNullOrEmpty(val))
                    pubEntity[spec.LogicalName] = val;
            }

            var createdId = DevKitWorkspaceHelper.TryCreateWithOriginalGuid(
                connection.Context, connection.OrgService, pubEntity, backupId,
                out var reusedOriginalGuid, out var fallbackWarning);

            var guidSummary = reusedOriginalGuid
                ? $"original ID ({createdId:D}) preserved"
                : $"assigned NEW ID ({createdId:D}; original {backupId:D} fallback)";
            return McpToolResults.Success(
                $"Undid delete — re-created publisher '{displayName}' (uniqueName='{uniqueName}', prefix='{prefix}', {guidSummary}) from '{loaded.ResolvedPath}'.",
                new
                {
                    action = "undo",
                    status = "undone",
                    publisherId = createdId,
                    originalPublisherId = backupId,
                    reusedOriginalGuid,
                    fallbackWarning,
                    uniqueName,
                    displayName,
                    prefix,
                    optionValuePrefix,
                    restoredFromBackup = loaded.ResolvedPath
                });
        }

        private static bool IsProtectedPublisher(Entity row)
        {
            if (IsMicrosoftOrReadOnly(row)) return true;
            var unique = row.GetAttributeValue<string>("uniquename") ?? "";
            return unique.StartsWith("DefaultPublisher", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(unique, "Cdsonline", StringComparison.OrdinalIgnoreCase);
        }

        internal static (Entity? Publisher, CallToolResult? Error) ResolvePublisher(IOrganizationService orgService, string selector)
        {
            var trimmed = selector.Trim();
            var cols = PublisherColumns();

            if (Guid.TryParse(trimmed, out var guid) && guid != Guid.Empty)
            {
                try
                {
                    var entity = orgService.Retrieve("publisher", guid, cols);
                    return (entity, null);
                }
                catch
                {
                    return (null, McpToolResults.Error($"Publisher '{guid:D}' was not found.",
                        "Call manage_admin(resource='publisher', action='list') to list available publishers."));
                }
            }

            var all = orgService.RetrieveMultiple(new QueryExpression("publisher") { ColumnSet = cols })?.Entities?.ToList() ?? [];
            var exactUnique = all.Where(p => string.Equals(p.GetAttributeValue<string>("uniquename"), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactUnique.Count == 1) return (exactUnique[0], null);

            var exactPrefix = all.Where(p => string.Equals(p.GetAttributeValue<string>("customizationprefix"), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactPrefix.Count == 1) return (exactPrefix[0], null);

            var exactFriendly = all.Where(p => string.Equals(p.GetAttributeValue<string>("friendlyname"), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exactFriendly.Count == 1) return (exactFriendly[0], null);

            var matches = exactUnique.Count > 1 ? exactUnique : (exactPrefix.Count > 1 ? exactPrefix : exactFriendly);
            if (matches.Count > 1)
                return (null, McpToolResults.Error($"Multiple publishers match '{trimmed}'. Specify the publisher GUID or unique name.",
                    details: new { candidates = matches.Select(FormatPublisher).ToArray() }));

            return (null, McpToolResults.Error($"Publisher '{trimmed}' was not found.",
                "Call manage_admin(resource='publisher', action='list') to discover available publishers."));
        }

        private static bool IsMicrosoftOrReadOnly(Entity row)
        {
            if (row.GetAttributeValue<bool>("isreadonly")) return true;
            var unique = row.GetAttributeValue<string>("uniquename") ?? "";
            return unique.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(unique, "cdsdefaultpublisher", StringComparison.OrdinalIgnoreCase);
        }

        private static string DeriveUniqueName(string displayName, string prefix)
        {
            var chars = displayName.Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').ToArray();
            var stem = new string(chars);
            if (string.IsNullOrWhiteSpace(stem) || !char.IsAsciiLetter(stem[0]))
                stem = $"{prefix}_publisher";
            return stem;
        }

        private static int PickUnusedOptionValuePrefix(IEnumerable<Entity> existing)
        {
            var used = existing
                .Select(p => p.GetAttributeValue<int>("customizationoptionvalueprefix"))
                .ToHashSet();
            for (var candidate = 10000; candidate <= 99999; candidate += 100)
            {
                if (!used.Contains(candidate))
                    return candidate;
            }
            for (var candidate = 10000; candidate <= 99999; candidate++)
            {
                if (!used.Contains(candidate))
                    return candidate;
            }
            return 10000;
        }

        private static ColumnSet PublisherColumns() => new(
            "publisherid",
            "uniquename",
            "friendlyname",
            "description",
            "customizationprefix",
            "customizationoptionvalueprefix",
            "isreadonly",
            "supportingwebsiteurl",
            "emailaddress",
            "address1_telephone1",
            "address1_line1",
            "address1_line2",
            "address1_city",
            "address1_stateorprovince",
            "address1_postalcode",
            "address1_country");

        private static (List<(ContactFieldSpec Spec, string? Value)> Values, CallToolResult? Error) ParseContactFields(McpPayload payload)
        {
            var parsed = new List<(ContactFieldSpec Spec, string? Value)>();

            foreach (var spec in ContactFields)
            {
                var hasPrimary = payload.HasKey(spec.PayloadKey);
                var hasAlias = spec.AliasKey != null && payload.HasKey(spec.AliasKey);
                if (!hasPrimary && !hasAlias)
                    continue;

                if (hasPrimary && hasAlias)
                {
                    return (parsed, McpToolResults.Error(
                        $"Do not supply both payload.{spec.PayloadKey} and payload.{spec.AliasKey}.",
                        $"Use payload.{spec.PayloadKey}."));
                }

                var keyUsed = hasPrimary ? spec.PayloadKey : spec.AliasKey!;
                payload.TryGetNode(keyUsed, out var node);

                if (node == null)
                {
                    parsed.Add((spec, null));
                    continue;
                }

                if (node is not JsonValue jv || !jv.TryGetValue<string>(out var rawValue))
                {
                    return (parsed, McpToolResults.Error(
                        $"payload.{keyUsed} must be a string or null.",
                        $"Provide a string value (max {spec.MaxLength} characters) or null/empty string to clear."));
                }

                var trimmed = rawValue.Trim();
                if (trimmed.Length == 0)
                {
                    parsed.Add((spec, null));
                    continue;
                }

                if (trimmed.Length > spec.MaxLength)
                {
                    return (parsed, McpToolResults.Error(
                        $"payload.{keyUsed} exceeds maximum length of {spec.MaxLength} characters (got {trimmed.Length}).",
                        $"Shorten payload.{keyUsed} to at most {spec.MaxLength} characters."));
                }

                if (spec.Kind == ContactFieldKind.Url)
                {
                    if (!IsValidHttpUrl(trimmed))
                    {
                        return (parsed, McpToolResults.Error(
                            $"Invalid payload.{keyUsed} '{trimmed}'.",
                            $"Provide an absolute http:// or https:// URL (max {spec.MaxLength} characters), or pass null/empty string to clear."));
                    }
                }
                else if (spec.Kind == ContactFieldKind.Email)
                {
                    if (!IsValidEmail(trimmed))
                    {
                        return (parsed, McpToolResults.Error(
                            $"Invalid payload.{keyUsed} '{trimmed}'.",
                            $"Provide a valid email address (max {spec.MaxLength} characters), or pass null/empty string to clear."));
                    }
                }

                parsed.Add((spec, trimmed));
            }

            return (parsed, null);
        }

        private static bool IsValidHttpUrl(string value)
        {
            if (value.Any(char.IsWhiteSpace))
                return false;
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
                return false;
            return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
                   !string.IsNullOrWhiteSpace(uri.Host);
        }

        private static bool IsValidEmail(string value)
        {
            if (value.Any(char.IsWhiteSpace) || !EmailPattern.IsMatch(value))
                return false;
            return MailAddress.TryCreate(value, out var addr) &&
                   string.Equals(addr.Address, value, StringComparison.OrdinalIgnoreCase);
        }

        private static Entity? TryReadBackPublisher(IOrganizationService orgService, Guid id)
        {
            try
            {
                return orgService.Retrieve("publisher", id, PublisherColumns());
            }
            catch
            {
                return null;
            }
        }

        private static Entity MergeUpdatedPublisher(Entity original, Entity update)
        {
            var merged = new Entity("publisher", original.Id);
            foreach (var kvp in original.Attributes)
                merged[kvp.Key] = kvp.Value;
            foreach (var kvp in update.Attributes)
                merged[kvp.Key] = kvp.Value;
            return merged;
        }

        private static object FormatPublisher(Entity row) => new
        {
            publisherId = row.Id,
            uniqueName = row.GetAttributeValue<string>("uniquename"),
            displayName = row.GetAttributeValue<string>("friendlyname"),
            description = row.GetAttributeValue<string>("description"),
            prefix = row.GetAttributeValue<string>("customizationprefix"),
            optionValuePrefix = row.GetAttributeValue<int>("customizationoptionvalueprefix"),
            isReadOnly = row.GetAttributeValue<bool>("isreadonly"),
            websiteUrl = row.GetAttributeValue<string>("supportingwebsiteurl"),
            email = row.GetAttributeValue<string>("emailaddress"),
            phone = row.GetAttributeValue<string>("address1_telephone1"),
            addressLine1 = row.GetAttributeValue<string>("address1_line1"),
            addressLine2 = row.GetAttributeValue<string>("address1_line2"),
            city = row.GetAttributeValue<string>("address1_city"),
            stateOrProvince = row.GetAttributeValue<string>("address1_stateorprovince"),
            postalCode = row.GetAttributeValue<string>("address1_postalcode"),
            country = row.GetAttributeValue<string>("address1_country")
        };
    }
}
