#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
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
    internal sealed class StatusTransitionApplyResult
    {
        public bool IsSuccess { get; init; }
        public string? ErrorMessage { get; init; }
        public string? ErrorHint { get; init; }
        public bool IsVerificationFailure { get; init; }
        public bool? VerifiedEnforceStateTransitions { get; init; }
        public Dictionary<int, List<int>>? VerifiedTransitions { get; init; }
        public bool Published { get; init; }
    }

    /// <summary>
    /// Applies Dataverse Status Reason Transitions (<c>EnforceStateTransitions</c> and
    /// <c>StatusOptionMetadata.TransitionData</c>) via an in-memory minimal unmanaged
    /// solution ZIP + <c>ImportSolutionRequest</c> + <c>PublishXmlRequest</c>, because
    /// Dataverse's <c>UpdateEntityRequest</c> and <c>UpdateAttributeRequest</c> silently
    /// ignore these properties.
    /// </summary>
    internal static class StatusTransitionSolutionHelper
    {
        public const string TempSolutionUniqueName = "devkit_statustransitions";
        private static readonly XNamespace XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";

        private static readonly PropertyInfo? OptionIsHiddenProperty =
            typeof(OptionMetadata).GetProperty("IsHidden", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        /// <summary>
        /// Validates Dataverse's status reason transition rules before importing:
        /// 1. Any explicitly targeted status ID in <paramref name="transitionUpdates"/> must exist in <paramref name="statusAttribute"/>.
        /// 2. When <paramref name="enforceStateTransitions"/> is <c>true</c>, every Active (<c>state = 0</c>)
        ///    status option must have at least one directed transition path to an Inactive (<c>state = 1</c>) status option.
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
            var inactiveOptions = statusOptions.Where(o => (o.State ?? 0) == 1).ToList();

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

            // Reverse BFS from all Inactive (state=1) statuses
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

        public static XDocument BuildCustomizationsXml(
            EntityMetadata entityMetadata,
            StatusAttributeMetadata? statusAttribute,
            bool enforceStateTransitions,
            IReadOnlyDictionary<int, List<int>>? transitionUpdates = null,
            int defaultLanguageCode = 1033)
        {
            if (entityMetadata == null) throw new ArgumentNullException(nameof(entityMetadata));

            var entityLogicalName = entityMetadata.LogicalName ?? throw new ArgumentException("EntityMetadata.LogicalName is required.", nameof(entityMetadata));
            var entitySchemaName = !string.IsNullOrWhiteSpace(entityMetadata.SchemaName) ? entityMetadata.SchemaName : entityLogicalName;
            var localizedName = entityMetadata.DisplayName?.UserLocalizedLabel?.Label
                ?? entityMetadata.DisplayName?.LocalizedLabels?.FirstOrDefault()?.Label
                ?? entitySchemaName;

            var languageCodes = new SortedSet<int> { defaultLanguageCode > 0 ? defaultLanguageCode : 1033 };
            var attributesEl = new XElement("attributes");

            if (statusAttribute?.OptionSet?.Options != null)
            {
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

                    // Update or preserve TransitionData
                    if (transitionUpdates != null && transitionUpdates.TryGetValue(statusValue, out var updatedTargets))
                    {
                        var allowedEl = StatusTransitionHelper.BuildAllowedTransitionsElement(statusValue, updatedTargets);
                        statusEl.Add(new XElement("TransitionData", allowedEl));
                    }
                    else if (!string.IsNullOrWhiteSpace(opt.TransitionData))
                    {
                        var existingTransitionEl = TryBuildExistingTransitionDataElement(opt.TransitionData);
                        if (existingTransitionEl != null)
                            statusEl.Add(existingTransitionEl);
                    }

                    statusesEl.Add(statusEl);
                }

                var optionSetEl = new XElement("optionset",
                    new XAttribute("Name", optionSetName),
                    new XElement("OptionSetType", "status"),
                    new XElement("IsCustomizable", "1"),
                    statusesEl);

                var attributeEl = new XElement("attribute",
                    new XAttribute("PhysicalName", physicalName),
                    new XElement("Type", "status"),
                    new XElement("Name", "statuscode"),
                    new XElement("LogicalName", "statuscode"),
                    optionSetEl);

                attributesEl.Add(attributeEl);
            }

            var entityInfoEl = new XElement("EntityInfo",
                new XElement("entity",
                    new XAttribute("Name", entitySchemaName),
                    attributesEl,
                    new XElement("EnforceStateTransitions", enforceStateTransitions ? "1" : "0")));

            var entityEl = new XElement("Entity",
                new XElement("Name",
                    new XAttribute("LocalizedName", localizedName),
                    new XAttribute("OriginalName", localizedName),
                    entitySchemaName),
                entityInfoEl);

            var languagesEl = new XElement("Languages",
                languageCodes.Select(lcid => new XElement("Language", lcid.ToString(CultureInfo.InvariantCulture))));

            var root = new XElement("ImportExportXml",
                new XAttribute(XNamespace.Xmlns + "xsi", XsiNamespace),
                new XElement("Entities", entityEl),
                languagesEl);

            return new XDocument(root);
        }

        public static XDocument BuildSolutionXml(string entityLogicalName, int languageCode = 1033)
        {
            var lcid = (languageCode > 0 ? languageCode : 1033).ToString(CultureInfo.InvariantCulture);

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
                            new XAttribute("description", TempSolutionUniqueName.ToUpperInvariant()),
                            new XAttribute("languagecode", lcid))),
                    new XElement("Descriptions"),
                    new XElement("Version", "1.0.0.0"),
                    new XElement("Managed", "0"),
                    new XElement("Publisher",
                        new XElement("UniqueName", "devkit"),
                        new XElement("LocalizedNames",
                            new XElement("LocalizedName",
                                new XAttribute("description", "DEVKIT"),
                                new XAttribute("languagecode", lcid))),
                        new XElement("Descriptions"),
                        new XElement("EMailAddress", new XAttribute(XsiNamespace + "nil", "true")),
                        new XElement("SupportingWebsiteUrl", new XAttribute(XsiNamespace + "nil", "true")),
                        new XElement("CustomizationPrefix", "devkit"),
                        new XElement("CustomizationOptionValuePrefix", "77777"),
                        new XElement("Addresses")),
                    new XElement("RootComponents",
                        new XElement("RootComponent",
                            new XAttribute("type", "1"),
                            new XAttribute("schemaName", entityLogicalName),
                            new XAttribute("behavior", "2"))),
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
            int defaultLanguageCode = 1033)
        {
            var customizationsDoc = BuildCustomizationsXml(
                entityMetadata,
                statusAttribute,
                enforceStateTransitions,
                transitionUpdates,
                defaultLanguageCode);
            var solutionDoc = BuildSolutionXml(entityMetadata.LogicalName, defaultLanguageCode);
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
        /// Retrieves live EntityMetadata + StatusAttributeMetadata, validates transition rules,
        /// imports the minimal unmanaged solution ZIP, optionally publishes, invalidates metadata
        /// cache, and verifies live readback.
        /// </summary>
        public static StatusTransitionApplyResult ApplyAndVerify(
            McpExecutionContext context,
            IOrganizationService orgService,
            string entityLogicalName,
            bool? requestedEnforceStateTransitions,
            IReadOnlyDictionary<int, List<int>>? transitionUpdates,
            bool publishAfterImport = true,
            EntityMetadata? fallbackEntityMetadata = null,
            StatusAttributeMetadata? fallbackStatusAttribute = null)
        {
            var liveEntity = TryRetrieveEntityMetadata(orgService, entityLogicalName) ?? fallbackEntityMetadata;
            if (liveEntity == null)
            {
                return new StatusTransitionApplyResult
                {
                    IsSuccess = false,
                    ErrorMessage = $"Could not retrieve EntityMetadata for table '{entityLogicalName}'.",
                    ErrorHint = "Verify the table logical name and try again."
                };
            }

            var liveStatus = TryRetrieveStatusAttribute(orgService, entityLogicalName) ?? fallbackStatusAttribute;
            var targetEnforce = requestedEnforceStateTransitions ?? liveEntity.EnforceStateTransitions ?? false;

            var (valError, valHint) = ValidateTransitions(entityLogicalName, liveStatus, targetEnforce, transitionUpdates);
            if (valError != null)
            {
                return new StatusTransitionApplyResult
                {
                    IsSuccess = false,
                    ErrorMessage = valError,
                    ErrorHint = valHint
                };
            }

            var baseLcid = TryGetBaseLanguageCode(orgService);
            var solutionZip = BuildMinimalSolutionZip(liveEntity, liveStatus, targetEnforce, transitionUpdates, baseLcid);

            SolutionImportHelper.Import(
                context,
                orgService,
                solutionZip,
                overwriteUnmanagedCustomizations: true,
                publishWorkflows: false);

            var published = publishAfterImport && PublishHelper.PublishEntity(context, orgService, entityLogicalName);
            EntityParserHelper.InvalidateAttributeMetadata(orgService, entityLogicalName);

            return VerifyReadback(
                orgService,
                entityLogicalName,
                requestedEnforceStateTransitions,
                transitionUpdates,
                published);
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

        private static XElement? TryBuildExistingTransitionDataElement(string transitionData)
        {
            try
            {
                var parsed = XElement.Parse(transitionData);
                if (parsed.Name.LocalName.Equals("TransitionData", StringComparison.OrdinalIgnoreCase))
                    return parsed;
                if (parsed.Name.LocalName.Equals("allowedtransitions", StringComparison.OrdinalIgnoreCase))
                    return new XElement("TransitionData", parsed);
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
