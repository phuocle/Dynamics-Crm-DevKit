using Microsoft.Crm.Sdk.Messages;
using System.Security.Cryptography;
using System.Text;
#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;

internal sealed class DialogRecords(ConnectionBundle connection, CancellationToken ct)
{
    internal const int Type = (int)DynamicsCrm.DevKit.Shared.FormType.Dialog;
    internal const int Component = 60;
    private readonly IOrganizationService _orgService = connection.OrgService;
    private static readonly string[] Fields = ["formid", "type", "name", "uniquename", "ismanaged", "formactivationstate", "objecttypecode", "versionnumber"];
    private sealed record Page(string Scope, int Number, string? Cookie, DateTime Expiry);
    // A session-local handle keeps SDK cookies outside caller-controlled XML.
    private static readonly Dictionary<string, Page> Pages = new();

    internal EntityCollection Read(QueryExpression query, bool draft = false)
    {
        ct.ThrowIfCancellationRequested();
        var result = draft
            ? ((RetrieveUnpublishedMultipleResponse)_orgService.Execute(new RetrieveUnpublishedMultipleRequest { Query = query })).EntityCollection
            : _orgService.RetrieveMultiple(query);
        ct.ThrowIfCancellationRequested();
        return result;
    }

    internal T Metadata<T>(OrganizationRequest request) where T : OrganizationResponse
    {
        ct.ThrowIfCancellationRequested();
        var response = (T)_orgService.Execute(request);
        ct.ThrowIfCancellationRequested();
        return response;
    }

    private static QueryExpression Forms(bool detail)
    {
        var q = new QueryExpression("systemform") { ColumnSet = new ColumnSet(Fields) };
        if (detail) q.ColumnSet.AddColumns("formxml", "description", "iscustomizable", "componentstate");
        q.Criteria.AddCondition("type", ConditionOperator.Equal, Type);
        return q;
    }

    internal bool Member(Guid id, Guid? solution)
    {
        var q = new QueryExpression("solutioncomponent") { ColumnSet = new("objectid", "solutionid"), TopCount = 1 };
        q.Criteria.AddCondition("componenttype", ConditionOperator.Equal, Component);
        q.Criteria.AddCondition("objectid", ConditionOperator.Equal, id);
        if (solution.HasValue) q.Criteria.AddCondition("solutionid", ConditionOperator.Equal, solution.Value);
        else
        {
            var link = q.AddLink("solution", "solutionid", "solutionid");
            link.LinkCriteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
            link.LinkCriteria.AddCondition("uniquename", ConditionOperator.NotIn, "Default", "Active");
        }
        return Read(q).Entities.Any(e => e.GetAttributeValue<Guid>("objectid") == id &&
            (!solution.HasValue || SolutionId(e) == solution.Value));
    }

    internal string[] UnmanagedSolutionUniqueNames(Guid id)
    {
        var q = new QueryExpression("solutioncomponent") { ColumnSet = new("objectid", "solutionid") };
        q.Criteria.AddCondition("componenttype", ConditionOperator.Equal, Component);
        q.Criteria.AddCondition("objectid", ConditionOperator.Equal, id);
        var link = q.AddLink("solution", "solutionid", "solutionid");
        link.EntityAlias = "sol";
        link.Columns = new ColumnSet("uniquename");
        link.LinkCriteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
        link.LinkCriteria.AddCondition("uniquename", ConditionOperator.NotIn, "Default", "Active");
        return Read(q).Entities
            .Where(e => e.GetAttributeValue<Guid>("objectid") == id)
            .Select(e => e.GetAttributeValue<AliasedValue>("sol.uniquename")?.Value as string
                ?? e.GetAttributeValue<string>("uniquename"))
            .Where(n => !string.IsNullOrWhiteSpace(n)
                && !string.Equals(n, "Default", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(n, "Active", StringComparison.OrdinalIgnoreCase))
            .Select(n => n!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static Guid SolutionId(Entity e) =>
        e.Contains("solutionid") ? e["solutionid"] switch
        {
            EntityReference er => er.Id,
            Guid g => g,
            _ => Guid.Empty
        } : Guid.Empty;

    internal Entity? Solution(string selector)
    {
        var q = new QueryExpression("solution") { ColumnSet = new("solutionid", "uniquename", "ismanaged", "publisherid"), TopCount = 2 };
        q.Criteria.FilterOperator = LogicalOperator.Or;
        q.Criteria.AddCondition("uniquename", ConditionOperator.Equal, selector);
        q.Criteria.AddCondition("friendlyname", ConditionOperator.Equal, selector);
        var rows = Read(q);
        return rows.Entities.Count == 1 && !rows.MoreRecords ? rows.Entities[0] : null;
    }

    internal CallToolResult List(string? name, string? solution, bool managed, int count, string? token)
    {
        var q = Forms(false);
        if (!managed) q.Criteria.AddCondition("ismanaged", ConditionOperator.Equal, false);
        if (name != null)
        {
            var filter = q.Criteria.AddFilter(LogicalOperator.Or);
            string pattern = "%" + name.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
            foreach (string field in new[] { "name", "uniquename" }) filter.AddCondition(field, ConditionOperator.Like, pattern);
        }
        if (solution != null)
        {
            if (Solution(solution) is not { } target) return McpToolResults.Error("Solution missing or ambiguous.");
            var link = q.AddLink("solutioncomponent", "formid", "objectid", JoinOperator.Exists);
            link.LinkCriteria.AddCondition("componenttype", ConditionOperator.Equal, Component);
            link.LinkCriteria.AddCondition("solutionid", ConditionOperator.Equal, target.Id);
        }
        q.AddOrder("name", OrderType.Ascending);
        q.AddOrder("formid", OrderType.Ascending);
        var scope = JsonSerializer.Serialize(new { connection.EnvId, connection.EnvironmentHost, connection.Context.ImpersonatedUser, name, solution, managed, count });
        q.PageInfo = new PagingInfo { Count = count, PageNumber = 1 };
        if (token != null)
        {
            lock (Pages)
            {
                if (!Pages.TryGetValue(token, out var page) || page.Scope != scope || page.Expiry <= DateTime.UtcNow)
                    return McpToolResults.Error("Invalid or expired dialog continuation token.");
                q.PageInfo.PageNumber = page.Number;
                q.PageInfo.PagingCookie = page.Cookie;
            }
        }
        var rows = Read(q);
        var items = rows.Entities.Where(IsDialog).Select(Metadata).ToArray();
        string? next = null;
        if (rows.MoreRecords)
        {
            next = Guid.NewGuid().ToString("N");
            lock (Pages)
            {
                if (Pages.Count >= 256) Pages.Remove(Pages.MinBy(x => x.Value.Expiry).Key);
                Pages[next] = new(scope, q.PageInfo.PageNumber + 1, rows.PagingCookie, DateTime.UtcNow.AddMinutes(15));
            }
        }
        return McpToolResults.Success($"Found {items.Length} dialog(s).", new
        { action = "list", status = "success", formType = Type, items, count = items.Length, hasMore = rows.MoreRecords, continuationToken = next });
    }

    internal EntityCollection Find(Guid? id, string? name, bool draft = false)
    {
        var q = Forms(true);
        q.TopCount = 2;
        if (id.HasValue) q.Criteria.AddCondition("formid", ConditionOperator.Equal, id.Value);
        else q.Criteria.AddCondition("uniquename", ConditionOperator.Equal, name!);
        return Read(q, draft);
    }

    internal EntityCollection FindByIdRaw(Guid id, bool draft = false)
    {
        var q = new QueryExpression("systemform")
        {
            ColumnSet = new ColumnSet("formid", "type", "name", "uniquename", "description", "objecttypecode",
                "formactivationstate", "ismanaged", "iscustomizable", "canbedeleted", "formxml", "versionnumber", "componentstate"),
            TopCount = 2
        };
        q.Criteria.AddCondition("formid", ConditionOperator.Equal, id);
        return Read(q, draft);
    }

    internal static bool IsDialog(Entity e) => e.GetAttributeValue<OptionSetValue>("type")?.Value == Type;
    internal static string? Version(Entity e) => e.RowVersion ?? e.GetAttributeValue<long?>("versionnumber")?.ToString();
    internal static string Digest(Entity e)
    {
        var xml = e.GetAttributeValue<string>("formxml") ?? "";
        try
        {
            xml = DialogCompiler.Normalize(DialogXmlReader.Parse(xml), false).ToString(SaveOptions.DisableFormatting);
        }
        catch (System.Xml.XmlException)
        {
            // Retain an inspection fingerprint for malformed, read-only rows.
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = e.GetAttributeValue<OptionSetValue>("type")?.Value ?? Type,
            name = e.GetAttributeValue<string>("name"),
            uniqueName = e.GetAttributeValue<string>("uniquename"),
            description = e.GetAttributeValue<string>("description"),
            xml
        });
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
    private static JsonObject Metadata(Entity e) => new()
    {
        ["formId"] = e.Id,
        ["formType"] = Type,
        ["uniqueName"] = e.GetAttributeValue<string>("uniquename"),
        ["name"] = e.GetAttributeValue<string>("name"),
        ["isManaged"] = e.GetAttributeValue<bool?>("ismanaged"),
        ["activationState"] = e.GetAttributeValue<OptionSetValue>("formactivationstate")?.Value,
        ["objectTypeCode"] = e.GetAttributeValue<string>("objecttypecode"),
        ["version"] = Version(e)
    };

    internal CallToolResult Detail(Guid? id, string? name, bool includeXml, bool includeSpec)
    {
        var result = Find(id, name);
        if (result.MoreRecords || result.Entities.Count != 1 || !IsDialog(result.Entities[0]))
            return McpToolResults.Error("Expected exactly one dialog matching id or unique name.");
        var row = result.Entities[0];
        if (id.HasValue ? id != row.Id : !string.Equals(row.GetAttributeValue<string>("uniquename"), name, StringComparison.OrdinalIgnoreCase))
            return McpToolResults.Error("Dialog selector mismatch.");
        var output = Metadata(row);
        output["action"] = "detail";
        output["status"] = "success";
        output["digest"] = Digest(row);
        DialogXmlReader.Describe(row, output, includeXml, includeSpec, this);
        return McpToolResults.Success("Retrieved dialog.", output);
    }
}
