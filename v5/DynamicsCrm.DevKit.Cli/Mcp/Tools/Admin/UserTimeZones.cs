#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed class UserTimeZones(IOrganizationService orgService, CancellationToken cancellationToken)
{
    private sealed record Zone(int code, string? standardName, string? uiName, int? bias);
    private Zone[]? _zones;
    private Zone[] Zones => _zones ??= Load().DistinctBy(z => z.code).ToArray();

    private IEnumerable<Zone> Load()
    {
        var query = new QueryExpression("timezonedefinition")
        {
            ColumnSet = new ColumnSet("timezonecode", "standardname", "userinterfacename", "bias"),
            PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
        };
        query.Criteria.AddCondition("retiredorder", ConditionOperator.Equal, 0);
        query.AddOrder("timezonecode", OrderType.Ascending);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = orgService.RetrieveMultiple(query);
            foreach (var row in page.Entities)
                if (row.GetAttributeValue<int?>("timezonecode") is int code)
                    yield return new Zone(code, row.GetAttributeValue<string>("standardname"),
                        row.GetAttributeValue<string>("userinterfacename"), row.GetAttributeValue<int?>("bias"));
            if (!page.MoreRecords) yield break;
            query.PageInfo.PagingCookie = page.PagingCookie;
            query.PageInfo.PageNumber++;
        }
    }

    private Zone? Lookup(object? value) => value is int code ? Zones.FirstOrDefault(z => z.code == code) : null;
    internal string? Label(object? value) => Lookup(value)?.uiName;
    internal string? StandardName(object? value) => Lookup(value)?.standardName;
    internal int? Bias(object? value) => Lookup(value)?.bias;

    internal CallToolResult List(string? filter, int maxRecords)
    {
        var matches = string.IsNullOrEmpty(filter) ? Zones : Find(filter, exactFirst: false);
        return McpToolResults.Success($"Found {matches.Length} active time zones.",
            new { action = "list_timezones", total = matches.Length, timezones = matches.Take(maxRecords).ToArray() });
    }

    internal CallToolResult? Resolve(object value, out int code)
    {
        var matches = value is int id ? Zones.Where(z => z.code == id).ToArray() : Find((string)value, exactFirst: true);
        code = matches.Length == 1 ? matches[0].code : default;
        if (matches.Length == 1) return null;
        var reason = matches.Length == 0 ? "timezone_not_found" : "ambiguous_timezone";
        return McpToolResults.Error($"{reason}: '{value}' matched {matches.Length} active time zones.",
            "Choose an explicit time zone code or standard name from list_timezones.",
            new { status = reason, candidates = matches });
    }

    private Zone[] Find(string text, bool exactFirst)
    {
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var code))
            return Zones.Where(z => z.code == code).ToArray();

        // A sign identifies an offset, never a numeric code. Dataverse stores UTC minus local time.
        var offset = Regex.Match(text, @"^(?:(?:UTC|GMT)\s*)?([+-])([0-9]{1,2})(?::([0-9]{2}))?\s*(?:GMT|UTC)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (offset.Success)
        {
            var hours = int.Parse(offset.Groups[2].Value, CultureInfo.InvariantCulture);
            var minutes = offset.Groups[3].Success ? int.Parse(offset.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
            if (minutes >= 60 || hours * 60 + minutes > 14 * 60) return [];
            var bias = (offset.Groups[1].Value == "+" ? -1 : 1) * (hours * 60 + minutes);
            return Zones.Where(z => z.bias == bias).ToArray();
        }
        if (text[0] is '+' or '-') return [];
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (exactFirst)
        {
            var exact = Zones.Where(z => string.Equals(z.standardName, text, comparison) ||
                string.Equals(z.uiName, text, comparison)).ToArray();
            if (exact.Length > 0) return exact;
        }
        return Zones.Where(z => z.standardName?.Contains(text, comparison) == true ||
            z.uiName?.Contains(text, comparison) == true).ToArray();
    }
}
