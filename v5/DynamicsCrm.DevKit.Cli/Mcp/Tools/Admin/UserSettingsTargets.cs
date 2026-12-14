#nullable enable
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    private sealed record Target(Entity? User, string? Profile, string? Error = null);
    private int duplicates;

    private List<Target> Targets()
    {
        if (request.Extended) return AdvancedTargets(request);
        var result = new List<Target>();
        var seen = new HashSet<Guid>();
        var group = request.Team != null || request.Unit != null;
        void Add(Entity user, string? profile, string? selector)
        {
            if (!seen.Add(user.Id))
            {
                if (request.Mapping.Count != 0) throw new InvalidDataException("Cannot map two profiles to the same user.");
                duplicates++;
                return;
            }
            var app = user.GetAttributeValue<Guid>("applicationid") != Guid.Empty;
            if (group && (app || user.GetAttributeValue<bool>("isdisabled"))) return;
            if (app && request.Bulk && !Guid.TryParse(selector, out _))
                throw new InvalidDataException("Use an explicit GUID to include an Application User.");
            result.Add(new(user, profile));
        }

        if (group)
        {
            var query = new QueryExpression("systemuser")
            {
                ColumnSet = new ColumnSet("systemuserid", "fullname", "internalemailaddress", "applicationid", "isdisabled"),
                TopCount = 101
            };
            query.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
            query.Criteria.AddCondition("applicationid", ConditionOperator.Null);
            if (request.Team is Guid team)
                query.AddLink("teammembership", "systemuserid", "systemuserid")
                    .LinkCriteria.AddCondition("teamid", ConditionOperator.Equal, team);
            else query.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, request.Unit!.Value);
            query.AddOrder("systemuserid", OrderType.Ascending);
            var rows = orgService.RetrieveMultiple(query);
            if (rows.MoreRecords || rows.Entities.Count > 100)
                throw new InvalidDataException("More than 100 users matched. Narrow the selection.");
            foreach (var user in rows.Entities) Add(user, null, null);
            if (result.Count == 0) throw new InvalidDataException("No enabled human users matched.");
        }
        else
        {
            string[] targets = request.Targets.Length > 0 ? request.Targets : [request.Target ?? who.UserId.ToString()];
            IEnumerable<(string? Profile, string Target)> entries = request.Mapping.Count == 0
                ? targets.Select(t => ((string?)null, t)) : request.Mapping.Select(m => ((string?)m.Profile, m.Target));
            foreach (var (profile, selector) in entries)
            {
                try { Add(Resolve(selector), profile, selector); }
                catch (Rejected ex) when (request.Flag("continue_on_error") || request.Preview)
                {
                    result.Add(new(null, profile, Message(ex.Error)));
                }
            }
        }
        return result;
    }

    private static string Message(CallToolResult error) =>
        error.StructuredContent is { } data && data.TryGetProperty("error", out var reason)
            ? reason.ToString() : error.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "Request rejected.";
}
