#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

// Accept a bounded selector, then replace the projection and ordering with the ones we own.
internal sealed record UserSettingsFetchXml(string Xml, bool Unrestricted)
{
    private static readonly Dictionary<string, string[]> Columns = new()
    {
        ["systemuser"] = ["systemuserid", "fullname", "firstname", "lastname", "domainname", "internalemailaddress", "title",
            "businessunitid", "createdon", "modifiedon", "isdisabled", "accessmode", "applicationid", "address1_country", "address1_city"],
        ["businessunit"] = ["businessunitid", "name", "parentbusinessunitid"],
        ["teammembership"] = ["teamid", "systemuserid"],
        ["team"] = ["teamid", "name", "businessunitid"],
        ["teamroles"] = ["teamid", "roleid"],
        ["systemuserroles"] = ["roleid", "systemuserid"],
        ["role"] = ["roleid", "name", "parentrootroleid", "businessunitid"]
    };
    private static readonly Dictionary<(string, string), string> Relations = new()
    {
        [("systemuser","businessunit")] = "businessunitid", [("systemuser","teammembership")] = "systemuserid",
        [("systemuser","systemuserroles")] = "systemuserid", [("teammembership","team")] = "teamid",
        [("teammembership","teamroles")] = "teamid", [("team","teamroles")] = "teamid",
        [("teamroles","role")] = "roleid", [("systemuserroles","role")] = "roleid"
    };

    internal static UserSettingsFetchXml Parse(string text)
    {
        if (System.Text.Encoding.UTF8.GetByteCount(text) > 65536) throw new InvalidDataException("FetchXML exceeds 64 KB.");
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65536
        });
        var fetch = XElement.Load(reader);
        static string? Attr(XElement node, string key) => node.Attribute(key)?.Value;
        static void Check(XElement node, params string[] allowed)
        {
            if (node.Name.Namespace != XNamespace.None || node.Attributes().Any(a =>
                a.Name.Namespace != XNamespace.None || !allowed.Contains(a.Name.LocalName)) ||
                node.Nodes().Any(n => n is not XElement && n is not XText { Value.Length: 0 } && !string.IsNullOrWhiteSpace(n.ToString())))
                throw new InvalidDataException($"Unsupported FetchXML syntax on {node.Name}.");
        }
        Check(fetch, "version", "mapping");
        if (fetch.Name != "fetch" || Attr(fetch, "mapping") is not (null or "logical") || fetch.Elements().Count() != 1 ||
            fetch.Element("entity") is not { } entity || Attr(entity, "name") != "systemuser")
            throw new InvalidDataException("Expected one systemuser root entity.");
        Check(entity, "name");
        if (fetch.Descendants("link-entity").Take(6).Count() > 5 || fetch.Descendants("condition").Take(51).Count() > 50)
            throw new InvalidDataException("Maximum 5 links and 50 conditions.");
        bool Validate(XElement parent, string table, int depth)
        {
            if (depth > 16) throw new InvalidDataException("Excessive FetchXML nesting.");
            var terms = new List<bool>();
            foreach (var node in parent.Elements().ToArray())
            {
                switch (node.Name.LocalName)
                {
                    case "attribute" when parent == entity:
                        Check(node, "name");
                        if (Attr(node, "name") != "systemuserid" || node.HasElements) throw new InvalidDataException("Select only systemuserid.");
                        node.Remove();
                        break;
                    case "link-entity" when parent.Name != "filter":
                        Check(node, "name", "from", "to", "link-type", "alias");
                        var linked = Attr(node, "name") ?? "";
                        if (!Relations.TryGetValue((table, linked), out var field) || Attr(node, "from") != field ||
                            Attr(node, "to") != field || Attr(node, "link-type") is not (null or "inner"))
                            throw new InvalidDataException("Unsupported FetchXML relationship.");
                        terms.Add(Validate(node, linked, depth + 1));
                        break;
                    case "filter":
                        Check(node, "type");
                        if (Attr(node, "type") is not (null or "and" or "or") || !node.HasElements)
                            throw new InvalidDataException("Expected a nonempty and/or filter.");
                        terms.Add(Validate(node, table, depth + 1));
                        break;
                    case "condition" when parent.Name == "filter":
                        Check(node, "attribute", "operator", "value");
                        var column = Attr(node, "attribute");
                        var op = Attr(node, "operator");
                        var value = Attr(node, "value");
                        if (!Columns[table].Contains(column) || node.HasElements ||
                            op is not ("eq" or "ne" or "like" or "not-like" or "begins-with" or "ends-with" or "ge" or "gt" or "le" or "lt"
                                or "on" or "on-or-before" or "on-or-after" or "last-x-days" or "null" or "not-null") ||
                            (op is "null" or "not-null" ? value != null : string.IsNullOrWhiteSpace(value)))
                            throw new InvalidDataException("Unsupported FetchXML condition.");
                        terms.Add(column is not ("isdisabled" or "applicationid" or "accessmode") &&
                            op is not ("not-null" or "ne" or "not-like") && value?.Any(char.IsLetterOrDigit) == true);
                        break;
                    default: throw new InvalidDataException($"Unsupported FetchXML element '{node.Name}'.");
                }
            }
            return Attr(parent, "type") == "or" ? terms.Count > 0 && terms.All(x => x) : terms.Any(x => x);
        }
        var restricted = Validate(entity, "systemuser", 0);
        fetch.SetAttributeValue("distinct", true);
        entity.AddFirst(new XElement("order", new XAttribute("attribute", "systemuserid")));
        foreach (var column in UserSettingsWorkflow.TargetColumns.Reverse())
            entity.AddFirst(new XElement("attribute", new XAttribute("name", column)));
        return new(fetch.ToString(SaveOptions.DisableFormatting), !restricted);
    }
}
