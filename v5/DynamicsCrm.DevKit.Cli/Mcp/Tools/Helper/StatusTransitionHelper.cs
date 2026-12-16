#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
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
    }
}
