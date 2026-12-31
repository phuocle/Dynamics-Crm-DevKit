#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Xrm.Sdk.Metadata;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    internal static class StatusTransitionHelper
    {
        public const string TransitionNamespace = "http://schemas.microsoft.com/crm/2009/WebServices";

        private static readonly PropertyInfo? EnforceStateTransitionsProperty =
            typeof(EntityMetadata).GetProperty(
                nameof(EntityMetadata.EnforceStateTransitions),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        public static void SetEnforceStateTransitions(EntityMetadata entity, bool? value)
        {
            if (entity == null || !value.HasValue)
                return;
            if (EnforceStateTransitionsProperty == null)
                throw new InvalidOperationException("EntityMetadata.EnforceStateTransitions property was not found.");
            EnforceStateTransitionsProperty.SetValue(entity, value.Value);
        }

        public static XElement BuildAllowedTransitionsElement(int sourceStatusId, IEnumerable<int>? allowedTransitions)
        {
            XNamespace ns = TransitionNamespace;
            var root = new XElement(ns + "allowedtransitions");
            if (allowedTransitions != null)
            {
                foreach (var targetId in allowedTransitions.Distinct())
                {
                    root.Add(new XElement(ns + "allowedtransition",
                        new XAttribute("sourcestatusid", sourceStatusId.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("tostatusid", targetId.ToString(CultureInfo.InvariantCulture))));
                }
            }
            return root;
        }

        public static string BuildTransitionDataXml(int sourceStatusId, IEnumerable<int>? allowedTransitions)
        {
            return BuildAllowedTransitionsElement(sourceStatusId, allowedTransitions).ToString(SaveOptions.DisableFormatting);
        }

        public static List<int>? ParseAllowedTransitions(string? transitionData)
        {
            if (string.IsNullOrWhiteSpace(transitionData))
                return null;

            try
            {
                var doc = XDocument.Parse(transitionData);
                var root = doc.Root;
                if (root == null)
                    return null;
                if (root.Name.LocalName.Equals("TransitionData", StringComparison.OrdinalIgnoreCase))
                    root = root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("allowedtransitions", StringComparison.OrdinalIgnoreCase));
                if (root == null || !root.Name.LocalName.Equals("allowedtransitions", StringComparison.OrdinalIgnoreCase))
                    return null;

                var targets = new List<int>();
                var seen = new HashSet<int>();
                foreach (var el in root.Elements())
                {
                    if (!el.Name.LocalName.Equals("allowedtransition", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var toAttr = el.Attributes()
                        .FirstOrDefault(a => a.Name.LocalName.Equals("tostatusid", StringComparison.OrdinalIgnoreCase));
                    if (toAttr != null && int.TryParse(toAttr.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var targetId) && seen.Add(targetId))
                        targets.Add(targetId);
                }
                return targets;
            }
            catch (XmlException)
            {
                return null;
            }
        }

        /// <summary>
        /// Resolves a status option reference (integer value, numeric string, or localized label)
        /// against live <see cref="StatusOptionMetadata"/> options without hardcoding any language code.
        /// Label lookup order:
        /// 1. <c>UserLocalizedLabel</c> (connected user's UI language)
        /// 2. <paramref name="baseLanguageCode"/> (organization base language from Dataverse)
        /// 3. Any <c>LocalizedLabel</c> across installed languages.
        /// Rejects ambiguous label matches with an actionable error listing matching option values.
        /// </summary>
        public static (int? Value, string? Error) ResolveStatusOptionReference(
            IReadOnlyList<StatusOptionMetadata> options,
            JsonElement reference,
            int baseLanguageCode,
            string entityLogicalName,
            string contextLabel)
        {
            if (reference.ValueKind == JsonValueKind.Number)
            {
                if (reference.TryGetInt32(out var intVal))
                    return (intVal, null);
                return (null, $"{contextLabel} contains a non-integer number '{reference.GetRawText()}'. Expected an integer statuscode value or status label.");
            }

            if (reference.ValueKind == JsonValueKind.String)
            {
                var text = reference.GetString()?.Trim();
                if (string.IsNullOrWhiteSpace(text))
                    return (null, $"{contextLabel} cannot be empty. Provide an integer statuscode value or status label.");

                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedInt))
                    return (parsedInt, null);

                return ResolveStatusOptionByLabel(options, text, baseLanguageCode, entityLogicalName, contextLabel);
            }

            return (null, $"{contextLabel} must be an integer statuscode value or a status label string (got {reference.ValueKind}).");
        }

        public static (int? Value, string? Error) ResolveStatusOptionByLabel(
            IReadOnlyList<StatusOptionMetadata> options,
            string label,
            int baseLanguageCode,
            string entityLogicalName,
            string contextLabel)
        {
            var trimmed = label?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(trimmed))
                return (null, $"{contextLabel} cannot be empty.");

            var validOptions = options?.Where(o => o?.Value.HasValue == true).ToList() ?? new List<StatusOptionMetadata>();

            // Priority 1: UserLocalizedLabel (matches what inspect_metadata displays to the connected user)
            var userMatches = validOptions
                .Where(o => string.Equals(o.Label?.UserLocalizedLabel?.Label?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (userMatches.Count == 1)
                return (userMatches[0].Value!.Value, null);
            if (userMatches.Count > 1)
                return (null, BuildAmbiguousError(contextLabel, trimmed, entityLogicalName, userMatches));

            // Priority 2: Organization base language (dynamic from Dataverse, never hardcoded 1033)
            if (baseLanguageCode > 0)
            {
                var baseMatches = validOptions
                    .Where(o => o.Label?.LocalizedLabels?.Any(l =>
                        l != null &&
                        l.LanguageCode == baseLanguageCode &&
                        string.Equals(l.Label?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) == true)
                    .ToList();
                if (baseMatches.Count == 1)
                    return (baseMatches[0].Value!.Value, null);
                if (baseMatches.Count > 1)
                    return (null, BuildAmbiguousError(contextLabel, trimmed, entityLogicalName, baseMatches));
            }

            // Priority 3: Any installed LocalizedLabel on the option
            var anyMatches = validOptions
                .Where(o => o.Label?.LocalizedLabels?.Any(l =>
                    l != null &&
                    string.Equals(l.Label?.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) == true)
                .ToList();
            if (anyMatches.Count == 1)
                return (anyMatches[0].Value!.Value, null);
            if (anyMatches.Count > 1)
                return (null, BuildAmbiguousError(contextLabel, trimmed, entityLogicalName, anyMatches));

            var available = validOptions.Count > 0
                ? string.Join(", ", validOptions.Select(FormatOptionSummary))
                : "(none)";
            return (null, $"{contextLabel}: status label '{trimmed}' was not found on '{entityLogicalName}.statuscode'. Available status options: {available}.");
        }

        public static (List<int>? Values, string? Error) ResolveAllowedTransitions(
            IReadOnlyList<StatusOptionMetadata> options,
            IEnumerable<JsonElement> rawTargets,
            int baseLanguageCode,
            string entityLogicalName,
            string contextLabel)
        {
            var resolved = new List<int>();
            var seen = new HashSet<int>();
            foreach (var item in rawTargets)
            {
                var (val, err) = ResolveStatusOptionReference(options, item, baseLanguageCode, entityLogicalName, contextLabel);
                if (err != null)
                    return (null, err);
                if (val.HasValue && seen.Add(val.Value))
                    resolved.Add(val.Value);
            }
            return (resolved, null);
        }

        private static string BuildAmbiguousError(string contextLabel, string label, string entityLogicalName, List<StatusOptionMetadata> matches)
        {
            var list = string.Join(", ", matches.Select(FormatOptionSummary));
            return $"{contextLabel}: status label '{label}' is ambiguous on '{entityLogicalName}.statuscode' (matches: {list}). Use the integer statuscode value instead.";
        }

        private static string FormatOptionSummary(StatusOptionMetadata opt)
        {
            var lbl = opt.Label?.UserLocalizedLabel?.Label
                ?? opt.Label?.LocalizedLabels?.FirstOrDefault()?.Label
                ?? "Unnamed";
            return $"{opt.Value} (\"{lbl}\", state={opt.State ?? 0})";
        }
    }
}
