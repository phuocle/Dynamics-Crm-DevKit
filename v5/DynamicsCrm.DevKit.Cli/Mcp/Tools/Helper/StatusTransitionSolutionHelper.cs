#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal sealed class StatusTransitionPublisherInfo
    {
        public string UniqueName { get; init; } = "devkit";
        public string FriendlyName { get; init; } = "DEVKIT";
        public string CustomizationPrefix { get; init; } = "devkit";
        public int CustomizationOptionValuePrefix { get; init; } = 77777;
    }

    internal sealed class StatusTransitionEntitySpec
    {
        public required EntityMetadata EntityMetadata { get; init; }
        public StatusAttributeMetadata? StatusAttribute { get; init; }
        public bool EnforceStateTransitions { get; init; }
        public bool? RequestedEnforceStateTransitions { get; init; }
        public IReadOnlyDictionary<int, List<int>>? TransitionUpdates { get; init; }
    }

    internal sealed class StatusTransitionApplyResult
    {
        public bool IsSuccess { get; init; }
        public string? ErrorMessage { get; init; }
        public string? ErrorHint { get; init; }
        public bool IsVerificationFailure { get; init; }
        public bool? VerifiedEnforceStateTransitions { get; init; }
        public Dictionary<int, List<int>>? VerifiedTransitions { get; init; }
        public bool Published { get; init; }
        public bool TempSolutionDeleted { get; init; }
        public string? CleanupWarning { get; init; }
    }

    internal sealed class StatusTransitionBatchEntityOutcome
    {
        public required string LogicalName { get; init; }
        public bool? PreviousEnforceStateTransitions { get; init; }
        public bool? VerifiedEnforceStateTransitions { get; init; }
        public Dictionary<int, List<int>>? VerifiedTransitions { get; init; }
        public List<string> Failures { get; init; } = new();
    }

    internal sealed class StatusTransitionBatchResult
    {
        public bool IsSuccess { get; init; }
        public string? ErrorMessage { get; init; }
        public string? ErrorHint { get; init; }
        public bool IsVerificationFailure { get; init; }
        public bool Published { get; init; }
        public bool TempSolutionDeleted { get; init; }
        public string? CleanupWarning { get; init; }
        public bool RolledBackEnforceStateTransitions { get; init; }
        public List<StatusTransitionBatchEntityOutcome> Entities { get; init; } = new();
    }

    /// <summary>
    /// Applies Dataverse Status Reason Transitions (<c>EnforceStateTransitions</c> and
    /// <c>StatusOptionMetadata.TransitionData</c>) for one or more entities in a single
    /// synchronous in-memory minimal unmanaged solution ZIP (<c>devkit_temp</c> / <c>DEVKIT_TEMP</c>)
    /// + <c>ImportSolutionRequest</c> + <c>PublishXmlRequest</c>, then deletes the temporary
    /// unmanaged solution container while preserving all customizations and target solution memberships.
    /// </summary>
    internal static class StatusTransitionSolutionHelper
    {
        public const string TempSolutionUniqueName = "devkit_temp";
        public const string TempSolutionDisplayName = "DEVKIT_TEMP";
        public const string DefaultPublisherUniqueName = "devkit";
        public const string RibbonSolutionUniqueName = "devkit_ribbon";
        private static readonly XNamespace XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

        private static readonly PropertyInfo? OptionIsHiddenProperty =
            typeof(OptionMetadata).GetProperty("IsHidden", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        /// <summary>
        /// Validates Dataverse's status reason transition rules before importing:
        /// 1. Any explicitly targeted status ID in <paramref name="transitionUpdates"/> must exist in <paramref name="statusAttribute"/>.
        /// 2. When <paramref name="enforceStateTransitions"/> is <c>true</c>, every Active (<c>state = 0</c>)
        ///    status option must have at least one directed transition path to an Inactive (<c>state != 0</c>, e.g. <c>state = 1</c>) status option.
        /// </summary>
        public static (string? Error, string? Hint) ValidateTransitions(
            string entityLogicalName,
            StatusAttributeMetadata? statusAttribute,
            bool enforceStateTransitions,
            IReadOnlyDictionary<int, List<int>>? transitionUpdates = null)
        {
            var statusOptions = statusAttribute?.OptionSet?.Options?
                .OfType<StatusOptionMetadata>()
                .Where(o => o.Value.HasValue)
                .ToList() ?? new List<StatusOptionMetadata>();

            if (statusOptions.Count == 0)
            {
                if (transitionUpdates is { Count: > 0 })
                {
                    return (
                        $"Cannot update status reason transitions on table '{entityLogicalName}': no statuscode options were found.",
                        $"Ensure table '{entityLogicalName}' has a statuscode attribute with valid status options.");
                }
                return (null, null);
            }

            var optionByValue = new Dictionary<int, StatusOptionMetadata>();
            foreach (var opt in statusOptions)
                optionByValue[opt.Value!.Value] = opt;

            // Validate target status IDs referenced in requested updates
            if (transitionUpdates != null)
            {
                foreach (var kvp in transitionUpdates)
                {
                    if (!optionByValue.ContainsKey(kvp.Key))
                    {
                        return (
                            $"Status option value {kvp.Key} does not exist on '{entityLogicalName}.statuscode'.",
                            $"Inspect existing statuscode values with inspect_metadata(resource='tables', name='{entityLogicalName}', filter='statuscode', detail_level='standard').");
                    }

                    var unknownTargets = kvp.Value.Where(t => !optionByValue.ContainsKey(t)).Distinct().ToList();
                    if (unknownTargets.Count > 0)
                    {
                        return (
                            $"allowed_transitions for status {kvp.Key} on '{entityLogicalName}.statuscode' references unknown status value(s): {string.Join(", ", unknownTargets)}.",
                            $"Every target ID in allowed_transitions must be an existing (or newly added) statuscode value on '{entityLogicalName}'.");
                    }
                }
            }

            if (!enforceStateTransitions)
                return (null, null);

            var activeOptions = statusOptions.Where(o => (o.State ?? 0) == 0).ToList();
            var inactiveOptions = statusOptions.Where(o => (o.State ?? 0) != 0).ToList();

            if (activeOptions.Count == 0)
                return (null, null);

            if (inactiveOptions.Count == 0)
            {
                return (
                    $"Cannot enable EnforceStateTransitions on table '{entityLogicalName}': no Inactive (state=1) statuscode option exists for Active statuses to transition to.",
                    $"Add at least one Inactive (state=1) status option on '{entityLogicalName}.statuscode' and configure allowed_transitions from every Active status.");
            }

            // Build reverse adjacency map from effective transitions (requested updates override existing TransitionData)
            var reverseEdges = new Dictionary<int, List<int>>();
            foreach (var opt in statusOptions)
            {
                var sourceId = opt.Value!.Value;
                List<int>? targets = null;
                if (transitionUpdates != null && transitionUpdates.TryGetValue(sourceId, out var updatedTargets))
                    targets = updatedTargets;
                else
                    targets = StatusTransitionHelper.ParseAllowedTransitions(opt.TransitionData);

                if (targets == null)
                    continue;

                foreach (var targetId in targets)
                {
                    if (targetId == sourceId || !optionByValue.ContainsKey(targetId))
                        continue;
                    if (!reverseEdges.TryGetValue(targetId, out var sources))
                    {
                        sources = new List<int>();
                        reverseEdges[targetId] = sources;
                    }
                    sources.Add(sourceId);
                }
            }

            // Reverse BFS from all Inactive/closed (state != 0) statuses
            var canReachInactive = new HashSet<int>();
            var queue = new Queue<int>();
            foreach (var inactive in inactiveOptions)
            {
                var id = inactive.Value!.Value;
                if (canReachInactive.Add(id))
                    queue.Enqueue(id);
            }

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                if (!reverseEdges.TryGetValue(current, out var predecessors))
                    continue;
                foreach (var prev in predecessors)
                {
                    if (canReachInactive.Add(prev))
                        queue.Enqueue(prev);
                }
            }

            var unreachableActive = activeOptions
                .Where(o => !canReachInactive.Contains(o.Value!.Value))
                .ToList();

            if (unreachableActive.Count > 0)
            {
                var formatted = string.Join(", ", unreachableActive.Select(o =>
                {
                    var label = o.Label?.UserLocalizedLabel?.Label
                        ?? o.Label?.LocalizedLabels?.FirstOrDefault()?.Label
                        ?? "Unnamed";
                    return $"\"{label}\" ({o.Value!.Value})";
                }));

                return (
                    $"Cannot enable EnforceStateTransitions on table '{entityLogicalName}': every Active (state=0) status option must have at least one transition path to an Inactive (state=1) status option. Active status(es) with no path to Inactive: {formatted}.",
                    $"Configure allowed_transitions on '{entityLogicalName}.statuscode' so every Active status can reach an Inactive status (e.g. via manage_schema(resource='column', action='update', entity_name='{entityLogicalName}', name='statuscode', payload={{\"update_options\":[...],\"enforce_state_transitions\":true}})).");
            }

            return (null, null);
        }

        /// <summary>
        /// Resolves the existing <c>devkit</c> publisher (or the publisher of <c>devkit_ribbon</c> if present)
        /// so <c>devkit_temp</c> reuses the existing publisher; falls back to the standard <c>devkit</c>
        /// publisher definition so <c>ImportSolutionRequest</c> creates it automatically if absent.
        /// </summary>
        public static StatusTransitionPublisherInfo ResolvePublisher(IOrganizationService orgService)
        {
            if (orgService == null)
                return new StatusTransitionPublisherInfo();

            try
            {
                // 1. Prefer existing publisher with uniquename = 'devkit' (same as DEVKIT_RIBBON)
                var pubQuery = new QueryExpression("publisher")
                {
                    ColumnSet = new ColumnSet("uniquename", "friendlyname", "customizationprefix", "customizationoptionvalueprefix"),
                    TopCount = 1
                };
                pubQuery.Criteria.AddCondition("uniquename", ConditionOperator.Equal, DefaultPublisherUniqueName);
                var pubResult = orgService.RetrieveMultiple(pubQuery);
                if (pubResult?.Entities?.Count > 0)
                    return MapPublisherEntity(pubResult.Entities[0]);

                // 2. Otherwise check if devkit_ribbon exists and reuse its publisher
                var ribbonQuery = new QueryExpression("solution")
                {
                    ColumnSet = new ColumnSet("publisherid"),
                    TopCount = 1
                };
                ribbonQuery.Criteria.AddCondition("uniquename", ConditionOperator.Equal, RibbonSolutionUniqueName);
                var ribbonResult = orgService.RetrieveMultiple(ribbonQuery);
                var ribbonPubRef = ribbonResult?.Entities?.FirstOrDefault()?.GetAttributeValue<EntityReference>("publisherid");
                if (ribbonPubRef != null && ribbonPubRef.Id != Guid.Empty)
                {
                    var ribbonPub = orgService.Retrieve("publisher", ribbonPubRef.Id,
                        new ColumnSet("uniquename", "friendlyname", "customizationprefix", "customizationoptionvalueprefix"));
                    if (ribbonPub != null)
                        return MapPublisherEntity(ribbonPub);
                }
            }
            catch
            {
                // Fall back to default devkit publisher definition (matches DEVKIT_RIBBON)
            }

            return new StatusTransitionPublisherInfo();
        }

        private static StatusTransitionPublisherInfo MapPublisherEntity(Entity pub)
        {
            var uniqueName = pub.GetAttributeValue<string>("uniquename");
            var friendlyName = pub.GetAttributeValue<string>("friendlyname");
            var prefix = pub.GetAttributeValue<string>("customizationprefix");
            var optPrefix = pub.GetAttributeValue<int?>("customizationoptionvalueprefix");

            return new StatusTransitionPublisherInfo
            {
                UniqueName = !string.IsNullOrWhiteSpace(uniqueName) ? uniqueName : DefaultPublisherUniqueName,
                FriendlyName = !string.IsNullOrWhiteSpace(friendlyName) ? friendlyName : "DEVKIT",
                CustomizationPrefix = !string.IsNullOrWhiteSpace(prefix) ? prefix : DefaultPublisherUniqueName,
                CustomizationOptionValuePrefix = optPrefix is > 0 ? optPrefix.Value : 77777
            };
        }

        /// <summary>
        /// Deletes the temporary unmanaged <c>devkit_temp</c> solution container after import.
        /// Deleting an unmanaged solution only removes the solution container record; all imported
        /// customizations and memberships in other solutions remain intact.
        /// </summary>
        public static (bool Deleted, string? Warning) TryDeleteTempSolution(
            McpExecutionContext context,
            IOrganizationService orgService)
        {
            if (context == null || orgService == null || context.MutationsBlocked)
                return (false, null);

            try
            {
                var query = new QueryExpression("solution")
                {
                    ColumnSet = new ColumnSet("solutionid", "uniquename", "ismanaged"),
                    TopCount = 1
                };
                query.Criteria.AddCondition("uniquename", ConditionOperator.Equal, TempSolutionUniqueName);
                query.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);

                var result = orgService.RetrieveMultiple(query);
                var sol = result?.Entities?.FirstOrDefault();
                if (sol == null || sol.Id == Guid.Empty)
                    return (false, null);

                // Safety guard: never delete a managed solution
                if (sol.GetAttributeValue<bool?>("ismanaged") == true)
                    return (false, $"Skipped deleting '{TempSolutionUniqueName}' because it is marked as managed.");

                DataverseMutationExecutor.Delete(context, orgService, "solution", sol.Id);
                return (true, null);
            }
            catch (InvalidOperationException) when (context.MutationsBlocked)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (false, $"Status transitions were applied, but cleanup of temporary unmanaged solution '{TempSolutionUniqueName}' failed: {ex.Message}");
            }
        }

        public static XDocument BuildCustomizationsXml(
            EntityMetadata entityMetadata,
            StatusAttributeMetadata? statusAttribute,
            bool enforceStateTransitions,
            IReadOnlyDictionary<int, List<int>>? transitionUpdates = null,
            int defaultLanguageCode = 1033)
        {
            return BuildCustomizationsXml(
                new[]
                {
                    new StatusTransitionEntitySpec
                    {
                        EntityMetadata = entityMetadata,
                        StatusAttribute = statusAttribute,
                        EnforceStateTransitions = enforceStateTransitions,
                        TransitionUpdates = transitionUpdates
                    }
                },
                defaultLanguageCode);
        }

        public static XDocument BuildCustomizationsXml(
            IReadOnlyList<StatusTransitionEntitySpec> specs,
            int defaultLanguageCode = 1033)
        {
            if (specs == null || specs.Count == 0)
                throw new ArgumentException("At least one entity specification is required.", nameof(specs));

            var languageCodes = new SortedSet<int> { defaultLanguageCode > 0 ? defaultLanguageCode : 1033 };
            var entitiesEl = new XElement("Entities");

            foreach (var spec in specs)
            {
                if (spec?.EntityMetadata == null)
                    throw new ArgumentException("EntityMetadata is required for every status transition spec.", nameof(specs));

                var entityMetadata = spec.EntityMetadata;
                var entityLogicalName = entityMetadata.LogicalName
                    ?? throw new ArgumentException("EntityMetadata.LogicalName is required.", nameof(specs));
                var entitySchemaName = !string.IsNullOrWhiteSpace(entityMetadata.SchemaName)
                    ? entityMetadata.SchemaName
                    : entityLogicalName;
                var localizedName = entityMetadata.DisplayName?.UserLocalizedLabel?.Label
                    ?? entityMetadata.DisplayName?.LocalizedLabels?.FirstOrDefault()?.Label
                    ?? entitySchemaName;

                var attributesEl = new XElement("attributes");

                if (spec.StatusAttribute?.OptionSet?.Options != null)
                {
                    var statusAttribute = spec.StatusAttribute;
                    var physicalName = !string.IsNullOrWhiteSpace(statusAttribute.SchemaName)
                        ? statusAttribute.SchemaName
                        : "statuscode";
                    var optionSetName = !string.IsNullOrWhiteSpace(statusAttribute.OptionSet.Name)
                        ? statusAttribute.OptionSet.Name
                        : $"{entityLogicalName}_statuscode";

                    var statusesEl = new XElement("statuses");
                    foreach (var opt in statusAttribute.OptionSet.Options.OfType<StatusOptionMetadata>())
                    {
                        if (!opt.Value.HasValue)
                            continue;

                        var statusValue = opt.Value.Value;
                        var stateValue = opt.State ?? 0;

                        var statusEl = new XElement("status",
                            new XAttribute("value", statusValue.ToString(CultureInfo.InvariantCulture)),
                            new XAttribute("state", stateValue.ToString(CultureInfo.InvariantCulture)));

                        if (!string.IsNullOrWhiteSpace(opt.Color))
                            statusEl.SetAttributeValue("Color", opt.Color);

                        var isHidden = GetOptionIsHidden(opt);
                        if (isHidden.HasValue)
                            statusEl.SetAttributeValue("IsHidden", isHidden.Value ? "1" : "0");

                        // Preserve labels
                        var labelsEl = new XElement("labels");
                        var labelEntries = CollectLocalizedLabels(opt.Label, defaultLanguageCode);
                        foreach (var (lcid, text) in labelEntries)
                        {
                            languageCodes.Add(lcid);
                            labelsEl.Add(new XElement("label",
                                new XAttribute("description", text),
                                new XAttribute("languagecode", lcid.ToString(CultureInfo.InvariantCulture))));
                        }
                        statusEl.Add(labelsEl);

                        // Preserve descriptions
                        var descriptionsEl = new XElement("Descriptions");
                        var descEntries = CollectLocalizedLabels(opt.Description, defaultLanguageCode);
                        foreach (var (lcid, text) in descEntries)
                        {
                            languageCodes.Add(lcid);
                            descriptionsEl.Add(new XElement("Description",
                                new XAttribute("description", text),
                                new XAttribute("languagecode", lcid.ToString(CultureInfo.InvariantCulture))));
                        }
                        statusEl.Add(descriptionsEl);

                        // Update or preserve TransitionData as an XML attribute on <status> (Dataverse CustomizationsSolution.xsd)
                        if (spec.TransitionUpdates != null && spec.TransitionUpdates.TryGetValue(statusValue, out var updatedTargets))
                        {
                            var transitionXml = StatusTransitionHelper.BuildTransitionDataXml(statusValue, updatedTargets);
                            statusEl.SetAttributeValue("TransitionData", transitionXml);
                        }
                        else if (!string.IsNullOrWhiteSpace(opt.TransitionData))
                        {
                            var normalizedExisting = TryNormalizeExistingTransitionDataXml(opt.TransitionData);
                            if (normalizedExisting != null)
                                statusEl.SetAttributeValue("TransitionData", normalizedExisting);
                        }

                        statusesEl.Add(statusEl);
                    }

                    var optionSetEl = new XElement("optionset",
                        new XAttribute("Name", optionSetName),
                        new XElement("OptionSetType", "status"),
                        new XElement("IntroducedVersion", "1.0"),
                        new XElement("IsCustomizable", "1"),
                        statusesEl);

                    var attrDisplayNamesEl = new XElement("displaynames");
                    foreach (var (lcid, text) in CollectLocalizedLabels(statusAttribute.DisplayName, defaultLanguageCode))
                    {
                        languageCodes.Add(lcid);
                        attrDisplayNamesEl.Add(new XElement("displayname",
                            new XAttribute("description", text),
                            new XAttribute("languagecode", lcid.ToString(CultureInfo.InvariantCulture))));
                    }

                    var attrDescriptionsEl = new XElement("Descriptions");
                    foreach (var (lcid, text) in CollectLocalizedLabels(statusAttribute.Description, defaultLanguageCode))
                    {
                        languageCodes.Add(lcid);
                        attrDescriptionsEl.Add(new XElement("Description",
                            new XAttribute("description", text),
                            new XAttribute("languagecode", lcid.ToString(CultureInfo.InvariantCulture))));
                    }

                    var attributeEl = new XElement("attribute",
                        new XAttribute("PhysicalName", physicalName),
                        new XElement("Type", "status"),
                        new XElement("Name", "statuscode"),
                        new XElement("LogicalName", "statuscode"),
                        optionSetEl,
                        attrDisplayNamesEl,
                        attrDescriptionsEl);

                    attributesEl.Add(attributeEl);
                }

                var entityInfoEl = new XElement("EntityInfo",
                    new XElement("entity",
                        new XAttribute("Name", entitySchemaName),
                        attributesEl,
                        new XElement("EnforceStateTransitions", spec.EnforceStateTransitions ? "1" : "0")));

                var entityEl = new XElement("Entity",
                    new XElement("Name",
                        new XAttribute("LocalizedName", localizedName),
                        new XAttribute("OriginalName", localizedName),
                        entitySchemaName),
                    entityInfoEl);

                entitiesEl.Add(entityEl);
            }

            var languagesEl = new XElement("Languages",
                languageCodes.Select(lcid => new XElement("Language", lcid.ToString(CultureInfo.InvariantCulture))));

            var root = new XElement("ImportExportXml",
                new XAttribute(XNamespace.Xmlns + "xsi", XsiNamespace),
                entitiesEl,
                languagesEl);

            return new XDocument(root);
        }

        public static XDocument BuildSolutionXml(
            string entityLogicalName,
            int languageCode = 1033,
            StatusTransitionPublisherInfo? publisher = null) =>
            BuildSolutionXml(new[] { entityLogicalName }, languageCode, publisher);

        public static XDocument BuildSolutionXml(
            IEnumerable<string> entityLogicalNames,
            int languageCode = 1033,
            StatusTransitionPublisherInfo? publisher = null)
        {
            var names = entityLogicalNames
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (names.Count == 0)
                throw new ArgumentException("At least one entity logical name is required.", nameof(entityLogicalNames));

            var lcid = (languageCode > 0 ? languageCode : 1033).ToString(CultureInfo.InvariantCulture);
            var pub = publisher ?? new StatusTransitionPublisherInfo();

            var rootComponentsEl = new XElement("RootComponents",
                names.Select(name => new XElement("RootComponent",
                    new XAttribute("type", "1"),
                    new XAttribute("schemaName", name),
                    new XAttribute("behavior", "2"))));

            var root = new XElement("ImportExportXml",
                new XAttribute("version", "9.2"),
                new XAttribute("SolutionPackageVersion", "9.2"),
                new XAttribute("languagecode", lcid),
                new XAttribute("generatedBy", "DevKit"),
                new XAttribute(XNamespace.Xmlns + "xsi", XsiNamespace),
                new XElement("SolutionManifest",
                    new XElement("UniqueName", TempSolutionUniqueName),
                    new XElement("LocalizedNames",
                        new XElement("LocalizedName",
                            new XAttribute("description", TempSolutionDisplayName),
                            new XAttribute("languagecode", lcid))),
                    new XElement("Descriptions"),
                    new XElement("Version", "1.0.0.0"),
                    new XElement("Managed", "0"),
                    new XElement("Publisher",
                        new XElement("UniqueName", pub.UniqueName),
                        new XElement("LocalizedNames",
                            new XElement("LocalizedName",
                                new XAttribute("description", pub.FriendlyName),
                                new XAttribute("languagecode", lcid))),
                        new XElement("Descriptions"),
                        new XElement("EMailAddress", new XAttribute(XsiNamespace + "nil", "true")),
                        new XElement("SupportingWebsiteUrl", new XAttribute(XsiNamespace + "nil", "true")),
                        new XElement("CustomizationPrefix", pub.CustomizationPrefix),
                        new XElement("CustomizationOptionValuePrefix", pub.CustomizationOptionValuePrefix.ToString(CultureInfo.InvariantCulture)),
                        new XElement("Addresses")),
                    rootComponentsEl,
                    new XElement("MissingDependencies")));

            return new XDocument(root);
        }

        public static string BuildContentTypesXml() =>
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">\n" +
            "  <Default Extension=\"xml\" ContentType=\"application/octet-stream\" />\n" +
            "</Types>";

        public static byte[] BuildMinimalSolutionZip(
            EntityMetadata entityMetadata,
            StatusAttributeMetadata? statusAttribute,
            bool enforceStateTransitions,
            IReadOnlyDictionary<int, List<int>>? transitionUpdates = null,
            int defaultLanguageCode = 1033,
            StatusTransitionPublisherInfo? publisher = null)
        {
            return BuildMinimalSolutionZip(
                new[]
                {
                    new StatusTransitionEntitySpec
                    {
                        EntityMetadata = entityMetadata,
                        StatusAttribute = statusAttribute,
                        EnforceStateTransitions = enforceStateTransitions,
                        TransitionUpdates = transitionUpdates
                    }
                },
                defaultLanguageCode,
                publisher);
        }

        public static byte[] BuildMinimalSolutionZip(
            IReadOnlyList<StatusTransitionEntitySpec> specs,
            int defaultLanguageCode = 1033,
            StatusTransitionPublisherInfo? publisher = null)
        {
            if (specs == null || specs.Count == 0)
                throw new ArgumentException("At least one entity specification is required.", nameof(specs));

            var customizationsDoc = BuildCustomizationsXml(specs, defaultLanguageCode);
            var solutionDoc = BuildSolutionXml(specs.Select(s => s.EntityMetadata.LogicalName), defaultLanguageCode, publisher);
            var contentTypesXml = BuildContentTypesXml();

            using var ms = new MemoryStream();
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                WriteZipEntry(archive, "[Content_Types].xml", contentTypesXml);
                WriteZipEntry(archive, "solution.xml", solutionDoc.Root!.ToString());
                WriteZipEntry(archive, "customizations.xml", customizationsDoc.Root!.ToString());
            }

            return ms.ToArray();
        }

        /// <summary>
        /// Imports a batch of entity status reason transition updates in a single synchronous
        /// minimal unmanaged solution ZIP (<c>devkit_temp</c>), deletes the temporary solution,
        /// optionally publishes all affected entities together, and verifies live readback for each entity.
        /// </summary>
        public static StatusTransitionBatchResult ApplyAndVerifyBatch(
            McpExecutionContext context,
            IOrganizationService orgService,
            IReadOnlyList<StatusTransitionEntitySpec> specs,
            bool publishAfterImport = true,
            bool deleteTempSolution = true)
        {
            if (specs == null || specs.Count == 0)
            {
                return new StatusTransitionBatchResult
                {
                    IsSuccess = false,
                    ErrorMessage = "At least one entity status transition specification is required.",
                    ErrorHint = "Provide one or more entities in status_transitions."
                };
            }

            // Pre-validate every entity BEFORE executing ImportSolutionRequest
            foreach (var spec in specs)
            {
                var (valError, valHint) = ValidateTransitions(
                    spec.EntityMetadata.LogicalName,
                    spec.StatusAttribute,
                    spec.EnforceStateTransitions,
                    spec.TransitionUpdates);
                if (valError != null)
                {
                    return new StatusTransitionBatchResult
                    {
                        IsSuccess = false,
                        ErrorMessage = valError,
                        ErrorHint = valHint
                    };
                }
            }

            var previousEnforceStates = specs.Select(s => s.EntityMetadata.EnforceStateTransitions).ToList();
            var baseLcid = TryGetBaseLanguageCode(orgService);
            var publisher = ResolvePublisher(orgService);
            var solutionZip = BuildMinimalSolutionZip(specs, baseLcid, publisher);

            SolutionImportHelper.Import(
                context,
                orgService,
                solutionZip,
                overwriteUnmanagedCustomizations: true,
                publishWorkflows: false);

            var tempDeleted = false;
            string? cleanupWarning = null;
            if (deleteTempSolution)
                (tempDeleted, cleanupWarning) = TryDeleteTempSolution(context, orgService);

            var entityNames = specs.Select(s => s.EntityMetadata.LogicalName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var published = publishAfterImport && PublishHelper.PublishEntities(context, orgService, entityNames);

            foreach (var name in entityNames)
                EntityParserHelper.InvalidateAttributeMetadata(orgService, name);

            var outcomes = new List<StatusTransitionBatchEntityOutcome>();
            var allFailures = new List<string>();
            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                var verify = VerifyReadback(
                    orgService,
                    spec.EntityMetadata.LogicalName,
                    spec.RequestedEnforceStateTransitions,
                    spec.TransitionUpdates,
                    published);

                var outcome = new StatusTransitionBatchEntityOutcome
                {
                    LogicalName = spec.EntityMetadata.LogicalName,
                    PreviousEnforceStateTransitions = previousEnforceStates[i],
                    VerifiedEnforceStateTransitions = verify.VerifiedEnforceStateTransitions,
                    VerifiedTransitions = verify.VerifiedTransitions
                };
                if (!verify.IsSuccess && !string.IsNullOrWhiteSpace(verify.ErrorMessage))
                {
                    outcome.Failures.Add(verify.ErrorMessage!);
                    allFailures.Add(verify.ErrorMessage!);
                }
                outcomes.Add(outcome);
            }

            if (allFailures.Count > 0)
            {
                // Safety rollback: if EnforceStateTransitions was just flipped from false -> true on any
                // entity whose allowed_transitions failed to persist, revert EnforceStateTransitions back
                // to false so the table is not left locked with empty transitions.
                var rollbackSpecs = new List<StatusTransitionEntitySpec>();
                for (int i = 0; i < specs.Count; i++)
                {
                    var spec = specs[i];
                    var outcome = outcomes[i];
                    if (outcome.Failures.Count > 0 &&
                        previousEnforceStates[i] != true &&
                        outcome.VerifiedEnforceStateTransitions == true)
                    {
                        rollbackSpecs.Add(new StatusTransitionEntitySpec
                        {
                            EntityMetadata = spec.EntityMetadata,
                            StatusAttribute = spec.StatusAttribute,
                            EnforceStateTransitions = false,
                            RequestedEnforceStateTransitions = false,
                            TransitionUpdates = null
                        });
                    }
                }

                var rolledBack = false;
                string? rollbackNote = null;
                if (rollbackSpecs.Count > 0)
                {
                    try
                    {
                        var rollbackZip = BuildMinimalSolutionZip(rollbackSpecs, baseLcid, publisher);
                        SolutionImportHelper.Import(context, orgService, rollbackZip, overwriteUnmanagedCustomizations: true, publishWorkflows: false);
                        if (deleteTempSolution)
                            TryDeleteTempSolution(context, orgService);
                        var rollbackNames = rollbackSpecs.Select(s => s.EntityMetadata.LogicalName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        if (publishAfterImport)
                            PublishHelper.PublishEntities(context, orgService, rollbackNames);
                        foreach (var name in rollbackNames)
                            EntityParserHelper.InvalidateAttributeMetadata(orgService, name);
                        rolledBack = true;
                        rollbackNote = $" Rolled back EnforceStateTransitions to false on {string.Join(", ", rollbackNames)} so the table(s) are not left locked with empty transitions.";
                    }
                    catch (Exception ex)
                    {
                        rollbackNote = $" WARNING: EnforceStateTransitions remains true on affected table(s) with unverified transitions (automatic rollback failed: {ex.Message}).";
                    }
                }

                return new StatusTransitionBatchResult
                {
                    IsSuccess = false,
                    IsVerificationFailure = true,
                    Published = published,
                    TempSolutionDeleted = tempDeleted,
                    CleanupWarning = cleanupWarning,
                    RolledBackEnforceStateTransitions = rolledBack,
                    Entities = outcomes,
                    ErrorMessage = string.Join(" ", allFailures) + (rollbackNote ?? ""),
                    ErrorHint = "Verify that each entity is customizable and unmanaged, that all statuscode values exist, and that every Active (state=0) status has a transition path to an Inactive (state=1) status when EnforceStateTransitions is enabled."
                };
            }

            return new StatusTransitionBatchResult
            {
                IsSuccess = true,
                Published = published,
                TempSolutionDeleted = tempDeleted,
                CleanupWarning = cleanupWarning,
                Entities = outcomes
            };
        }

        public static StatusTransitionApplyResult VerifyReadback(
            IOrganizationService orgService,
            string entityLogicalName,
            bool? requestedEnforceStateTransitions,
            IReadOnlyDictionary<int, List<int>>? transitionUpdates,
            bool published)
        {
            var verifiedEntity = TryRetrieveEntityMetadata(orgService, entityLogicalName);
            var verifiedStatus = transitionUpdates is { Count: > 0 }
                ? TryRetrieveStatusAttribute(orgService, entityLogicalName)
                : null;

            var failures = new List<string>();
            var actualEnforce = verifiedEntity?.EnforceStateTransitions;

            if (requestedEnforceStateTransitions.HasValue && actualEnforce != requestedEnforceStateTransitions.Value)
            {
                var reqText = requestedEnforceStateTransitions.Value.ToString().ToLowerInvariant();
                var actText = actualEnforce?.ToString().ToLowerInvariant() ?? "unknown";
                failures.Add($"EnforceStateTransitions (requested {reqText}, Dataverse reports {actText})");
            }

            Dictionary<int, List<int>>? verifiedTransitions = null;
            if (transitionUpdates is { Count: > 0 })
            {
                verifiedTransitions = new Dictionary<int, List<int>>();
                var verifiedOptions = verifiedStatus?.OptionSet?.Options?
                    .OfType<StatusOptionMetadata>()
                    .Where(o => o.Value.HasValue)
                    .ToDictionary(o => o.Value!.Value, o => o);

                foreach (var kvp in transitionUpdates)
                {
                    var sourceId = kvp.Key;
                    var expectedSet = new HashSet<int>(kvp.Value.Distinct());

                    StatusOptionMetadata? opt = null;
                    verifiedOptions?.TryGetValue(sourceId, out opt);
                    var actualList = StatusTransitionHelper.ParseAllowedTransitions(opt?.TransitionData);

                    if (expectedSet.Count == 0)
                    {
                        // Dataverse may return either empty <allowedtransitions /> or empty string/null for 0 transitions.
                        if (opt == null || (actualList != null && actualList.Count > 0))
                        {
                            var actualDesc = actualList == null ? "missing" : $"[{string.Join(",", actualList)}]";
                            failures.Add($"status {sourceId} allowed_transitions (requested [], Dataverse reports {actualDesc})");
                        }
                        else
                        {
                            verifiedTransitions[sourceId] = new List<int>();
                        }
                    }
                    else
                    {
                        var matches = actualList != null
                            && actualList.Count == expectedSet.Count
                            && actualList.All(expectedSet.Contains);
                        if (!matches)
                        {
                            var expectedDesc = $"[{string.Join(",", expectedSet.OrderBy(x => x))}]";
                            var actualDesc = actualList == null ? "none" : $"[{string.Join(",", actualList)}]";
                            failures.Add($"status {sourceId} allowed_transitions (requested {expectedDesc}, Dataverse reports {actualDesc})");
                        }
                        else
                        {
                            verifiedTransitions[sourceId] = actualList!;
                        }
                    }
                }
            }

            if (failures.Count > 0)
            {
                return new StatusTransitionApplyResult
                {
                    IsSuccess = false,
                    IsVerificationFailure = true,
                    VerifiedEnforceStateTransitions = actualEnforce,
                    VerifiedTransitions = verifiedTransitions,
                    Published = published,
                    ErrorMessage = $"Status reason transition update on table '{entityLogicalName}' did not persist after minimal solution import: {string.Join("; ", failures)}.",
                    ErrorHint = "Verify that the entity is customizable and unmanaged, that all statuscode values exist, and that every Active (state=0) status has a transition path to an Inactive (state=1) status when EnforceStateTransitions is enabled."
                };
            }

            return new StatusTransitionApplyResult
            {
                IsSuccess = true,
                VerifiedEnforceStateTransitions = actualEnforce,
                VerifiedTransitions = verifiedTransitions,
                Published = published
            };
        }

        internal static EntityMetadata? TryRetrieveEntityMetadata(IOrganizationService orgService, string entityLogicalName)
        {
            try
            {
                var resp = DataverseMutationExecutor.ExecuteReadOnly(orgService, new RetrieveEntityRequest
                {
                    LogicalName = entityLogicalName,
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                }) as RetrieveEntityResponse;
                return resp?.EntityMetadata;
            }
            catch
            {
                return null;
            }
        }

        internal static StatusAttributeMetadata? TryRetrieveStatusAttribute(IOrganizationService orgService, string entityLogicalName)
        {
            try
            {
                var resp = DataverseMutationExecutor.ExecuteReadOnly(orgService, new RetrieveAttributeRequest
                {
                    EntityLogicalName = entityLogicalName,
                    LogicalName = "statuscode",
                    RetrieveAsIfPublished = true
                }) as RetrieveAttributeResponse;
                return resp?.AttributeMetadata as StatusAttributeMetadata;
            }
            catch
            {
                return null;
            }
        }

        private static int TryGetBaseLanguageCode(IOrganizationService orgService)
        {
            try
            {
                var lcid = McpHelper.GetBaseLanguageCode(orgService);
                return lcid > 0 ? lcid : 1033;
            }
            catch
            {
                return 1033;
            }
        }

        private static bool? GetOptionIsHidden(OptionMetadata option)
        {
            if (OptionIsHiddenProperty == null)
                return null;
            return OptionIsHiddenProperty.GetValue(option) as bool?;
        }

        private static List<(int LanguageCode, string Text)> CollectLocalizedLabels(Label? label, int defaultLanguageCode)
        {
            var result = new List<(int, string)>();
            if (label == null)
                return result;

            var seen = new HashSet<int>();
            if (label.LocalizedLabels != null)
            {
                foreach (var loc in label.LocalizedLabels)
                {
                    if (loc == null || loc.LanguageCode <= 0)
                        continue;
                    if (seen.Add(loc.LanguageCode))
                        result.Add((loc.LanguageCode, loc.Label ?? ""));
                }
            }

            if (result.Count == 0 && label.UserLocalizedLabel != null)
            {
                var lcid = label.UserLocalizedLabel.LanguageCode > 0
                    ? label.UserLocalizedLabel.LanguageCode
                    : (defaultLanguageCode > 0 ? defaultLanguageCode : 1033);
                result.Add((lcid, label.UserLocalizedLabel.Label ?? ""));
            }

            return result;
        }

        private static string? TryNormalizeExistingTransitionDataXml(string transitionData)
        {
            try
            {
                var parsed = XElement.Parse(transitionData);
                if (parsed.Name.LocalName.Equals("TransitionData", StringComparison.OrdinalIgnoreCase))
                {
                    var inner = parsed.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("allowedtransitions", StringComparison.OrdinalIgnoreCase));
                    return inner?.ToString(SaveOptions.DisableFormatting);
                }
                if (parsed.Name.LocalName.Equals("allowedtransitions", StringComparison.OrdinalIgnoreCase))
                    return parsed.ToString(SaveOptions.DisableFormatting);
                return null;
            }
            catch (XmlException)
            {
                return null;
            }
        }

        private static void WriteZipEntry(ZipArchive archive, string entryName, string content)
        {
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var stream = entry.Open();
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(content);
        }
    }
}
