#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Form
{
    internal static class FormSecurityRoles
    {
        internal static CallToolResult Read(IOrganizationService orgService, Guid formId, CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var query = new QueryExpression("systemform")
                {
                    ColumnSet = new ColumnSet("name", "objecttypecode", "type", "formxml"),
                    TopCount = 1
                };
                query.Criteria.AddCondition("formid", ConditionOperator.Equal, formId);
                var form = orgService.RetrieveMultiple(query).Entities.FirstOrDefault();
                if (form == null)
                    return McpToolResults.Error($"No system form found with ID '{formId:D}'.");
                if (form.GetAttributeValue<OptionSetValue>("type")?.Value != (int)DynamicsCrm.DevKit.Shared.FormType.Main)
                    return McpToolResults.Error($"Form '{formId:D}' is not a Main Form (type 2).");

                var xml = form.GetAttributeValue<string>("formxml");
                if (string.IsNullOrWhiteSpace(xml))
                    return McpToolResults.Error($"Dataverse returned no FormXML for Main Form '{formId:D}'.");

                using var input = new StringReader(xml);
                using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                var root = XDocument.Load(reader).Root;
                if (root?.Name.LocalName != "form")
                    return McpToolResults.Error($"The FormXML for Main Form '{formId:D}' has an unexpected root element.");
                var ns = root.Name.Namespace;
                var conditions = root.Elements(ns + "DisplayConditions").ToArray();
                if (conditions.Length > 1)
                    return McpToolResults.Error($"The FormXML for Main Form '{formId:D}' contains multiple DisplayConditions elements.");

                var displayConditions = conditions.FirstOrDefault();
                var fallback = displayConditions?.Attribute("FallbackForm")?.Value.Trim();
                bool? isFallback = fallback switch { "true" or "1" => true, "false" or "0" => false, _ => null };
                if (fallback != null && isFallback == null)
                    return McpToolResults.Error($"The FormXML for Main Form '{formId:D}' specifies an invalid FallbackForm Boolean.");
                var everyone = displayConditions?.Element(ns + "Everyone") != null;
                var roleIds = new HashSet<Guid>();
                foreach (var role in displayConditions?.Elements(ns + "Role") ?? [])
                {
                    if (!Guid.TryParse(role.Attribute("Id")?.Value, out var roleId) || roleId == Guid.Empty)
                        return McpToolResults.Error($"The FormXML for Main Form '{formId:D}' contains an invalid security role GUID.");
                    roleIds.Add(roleId);
                }
                if (everyone && roleIds.Count > 0)
                    return McpToolResults.Error($"The FormXML for Main Form '{formId:D}' specifies both Everyone and security roles.");

                var roleNames = new Dictionary<Guid, string?>();
                foreach (var batch in roleIds.Chunk(500))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var roleQuery = new QueryExpression("role") { ColumnSet = new ColumnSet("name") };
                    roleQuery.Criteria.AddCondition("roleid", ConditionOperator.In, batch.Cast<object>().ToArray());
                    foreach (var role in orgService.RetrieveMultiple(roleQuery).Entities)
                        roleNames[role.Id] = role.GetAttributeValue<string>("name");
                }

                var roles = roleIds.OrderBy(roleId => roleId)
                    .Select(roleId => new { roleId, name = roleNames.GetValueOrDefault(roleId) }).ToArray();
                var formName = form.GetAttributeValue<string>("name");
                var entity = form.GetAttributeValue<string>("objecttypecode");
                var accessMode = everyone ? "everyone" : roles.Length > 0 ? "specific_roles" : "unspecified";
                return McpToolResults.Success(
                    $"Main Form '{formName ?? formId.ToString("D")}' has {roles.Length} assigned security role(s) and fallback " +
                    $"{(isFallback == null ? "unset" : isFallback.Value ? "enabled" : "disabled")}.",
                    new { action = "get_roles", status = "success", formId, formName, entity, accessMode, isFallback, roles });
            }
            catch (XmlException)
            {
                return McpToolResults.Error($"The FormXML for Main Form '{formId:D}' is invalid.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }
    }
}
