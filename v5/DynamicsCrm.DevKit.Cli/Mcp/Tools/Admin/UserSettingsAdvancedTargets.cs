#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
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
    internal static readonly string[] TargetColumns =
        ["systemuserid", "fullname", "internalemailaddress", "businessunitid", "applicationid", "isdisabled", "accessmode", "isintegrationuser"];
    private static readonly Guid AdminTemplate = new("627090ff-40a3-4053-8790-584edc5be201");
    private sealed record Candidate(Entity User, string? Membership, string? Reason);
    private bool organizationWide;
    private Guid? roleRoot;
    private string? roleScope;
    private List<Candidate> candidates = [];

    private IEnumerable<Entity> Paged(QueryExpression? query, string? xml = null)
    {
        var paging = new PagingInfo { PageNumber = 1, Count = 500 };
        if (query != null) query.PageInfo = paging;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            QueryBase expression = query != null ? query :
                new FetchExpression(FetchXmlPagingHelper.ApplyPaging(xml!, paging.PageNumber, paging.Count, paging.PagingCookie));
            var page = orgService.RetrieveMultiple(expression);
            foreach (var row in page.Entities) yield return row;
            if (!page.MoreRecords) yield break;
            if (page.Entities.Count == 0 || paging.PageNumber >= 100)
                throw new InvalidDataException("Incomplete target query. Narrow the selector.");
            paging.PagingCookie = page.PagingCookie;
            paging.PageNumber++;
        }
    }

    private static QueryExpression UsersQuery(params string[] columns)
    {
        var query = new QueryExpression("systemuser") { ColumnSet = new ColumnSet(columns), Distinct = true };
        query.AddOrder("systemuserid", OrderType.Ascending);
        return query;
    }

    private static LinkEntity JoinRole(QueryExpression query, bool team) => team
        ? query.AddLink("teammembership", "systemuserid", "systemuserid").AddLink("teamroles", "teamid", "teamid")
            .AddLink("role", "roleid", "roleid")
        : query.AddLink("systemuserroles", "systemuserid", "systemuserid").AddLink("role", "roleid", "roleid");

    private HashSet<Guid> Administrators()
    {
        var ids = new HashSet<Guid>();
        foreach (var team in new[] { false, true })
        {
            var q = UsersQuery("systemuserid");
            var role = JoinRole(q, team);
            role.LinkCriteria.FilterOperator = LogicalOperator.Or;
            role.LinkCriteria.AddCondition("roletemplateid", ConditionOperator.Equal, AdminTemplate);
            role.LinkCriteria.AddCondition("name", ConditionOperator.Equal, DynamicsCrm.DevKit.Shared.Const.SystemAdministratorRoleName);
            foreach (var row in Paged(q)) ids.Add(UserId(row));
        }
        return ids;
    }

    private static Guid UserId(Entity row)
    {
        if (row.Id == Guid.Empty) row.Id = row.GetAttributeValue<Guid>("systemuserid");
        if (row.Id == Guid.Empty) throw new InvalidDataException("A target is missing systemuserid.");
        return row.Id;
    }

    private IEnumerable<(Entity, string?)> RoleMembers(UserSettingsRequest input)
    {
        var id = input.Text("role_id");
        var role = new QueryExpression("role") { ColumnSet = new ColumnSet("roleid", "parentrootroleid", "name") };
        role.AddOrder("roleid", OrderType.Ascending);
        if (id != null) role.Criteria.AddCondition("roleid", ConditionOperator.Equal, Guid.Parse(id));
        else role.Criteria.AddCondition("name", ConditionOperator.Equal, input.Text("role_name"));
        var roles = Paged(role).ToArray();
        roleScope = input.Text("role_scope") ?? (id == null ? "role_family" : "exact");
        var roots = roles.Select(r => roleScope == "exact" ? r.Id : r.GetAttributeValue<EntityReference>("parentrootroleid")?.Id ?? r.Id)
            .Distinct().ToArray();
        if (roots.Length == 0) throw new InvalidDataException("role_not_found");
        if (roots.Length != 1 || roots[0] == Guid.Empty)
            throw new Rejected(McpToolResults.Error("ambiguous_role", "Choose role_id.", new { candidates = roots.Take(20).ToArray() }));
        roleRoot = roots[0];
        var mode = input.Text("role_membership") ?? "effective";
        foreach (var membership in new[] { "direct", "team" })
        {
            if (mode != "effective" && mode != membership) continue;
            var query = UsersQuery(TargetColumns);
            var link = JoinRole(query, membership == "team");
            link.LinkCriteria.FilterOperator = LogicalOperator.Or;
            link.LinkCriteria.AddCondition("roleid", ConditionOperator.Equal, roots[0]);
            if (roleScope == "role_family") link.LinkCriteria.AddCondition("parentrootroleid", ConditionOperator.Equal, roots[0]);
            foreach (var member in Paged(query)) yield return (member, membership);
        }
    }

    private IEnumerable<(Entity, string?)> DynamicUsers(UserSettingsRequest input)
    {
        if (input.Text("role_name") != null || input.Text("role_id") != null) return RoleMembers(input);
        if (input.Fetch != null) return Paged(null, input.Fetch.Xml).Select(row => (row, (string?)null));
        var query = UsersQuery(TargetColumns);
        if (input.Team is Guid team)
            query.AddLink("teammembership", "systemuserid", "systemuserid").LinkCriteria.AddCondition("teamid", ConditionOperator.Equal, team);
        else if (input.Unit is Guid unit) query.Criteria.AddCondition("businessunitid", ConditionOperator.Equal, unit);
        else if (!input.Organization) throw new InvalidDataException("Missing dynamic selector.");
        return Paged(query).Select(row => (row, (string?)null));
    }

    private List<Target> AdvancedTargets(UserSettingsRequest input)
    {
        var group = input.Team != null || input.Unit != null || input.ExtendedSelector;
        var entries = new List<Target>();
        var members = new Dictionary<Guid, (Entity User, string? Membership)>();
        var mappings = new Dictionary<Guid, string?>();
        if (group)
        {
            foreach (var (user, membership) in DynamicUsers(input))
            {
                var id = UserId(user);
                if (!members.TryAdd(id, (user, membership)))
                {
                    duplicates++;
                    if (membership == "team" && members[id].Membership == "direct") members[id] = (user, "direct+team");
                }
                if (members.Count > 5000) throw new InvalidDataException("More than 5000 users matched. Narrow the selection.");
            }
        }
        else
        {
            var selectors = input.Mapping.Count > 0 ? input.Mapping.Select(m => (Profile: (string?)m.Profile, m.Target)) :
                (input.Targets.Length > 0 ? input.Targets : [input.Target ?? who.UserId.ToString()]).Select(t => (Profile: (string?)null, Target: t));
            foreach (var (profile, selector) in selectors)
            {
                var user = Resolve(selector);
                if (input.Bulk && user.GetAttributeValue<Guid>("applicationid") != Guid.Empty && !Guid.TryParse(selector, out _))
                    throw new InvalidDataException("Select an Application User explicitly by GUID.");
                if (!members.TryAdd(user.Id, (user, null)))
                {
                    if (profile != null) throw new InvalidDataException("Duplicate mapped target.");
                    duplicates++;
                }
                mappings[user.Id] = profile;
            }
        }

        // A FetchXML filter may be syntactically present yet match all active users.
        var wide = input.Organization;
        if (input.Fetch != null && !wide && members.Count > 0)
        {
            var all = UsersQuery("systemuserid");
            all.Criteria.AddCondition("isdisabled", ConditionOperator.Equal, false);
            all.Criteria.AddCondition("applicationid", ConditionOperator.Null);
            all.Criteria.AddCondition("accessmode", ConditionOperator.In, 0, 1, 2);
            all.Criteria.AddCondition("isintegrationuser", ConditionOperator.Equal, false);
            wide = !Paged(all).Any(row => !members.ContainsKey(UserId(row)));
            if (wide && !input.Preparing && !input.Preview && input.Operation is "bulk_set" or "bulk_copy" or "apply_preset" or "reset_regional" or "import")
                throw new InvalidDataException("FetchXML matches the organization. Use prepare_batch.");
        }
        organizationWide = wide;
        var admins = (input.Payload.HasKey("exclude_admins") ? input.Flag("exclude_admins") : wide)
            ? Administrators() : [];
        candidates = [];
        foreach (var (id, (user, membership)) in members.OrderBy(p => p.Key))
        {
            var reason = user.GetAttributeValue<bool>("isdisabled") ? "disabled" :
                group && user.GetAttributeValue<Guid>("applicationid") != Guid.Empty ? "application_user" :
                group && user.GetAttributeValue<bool>("isintegrationuser") ? "integration_user" :
                group && user.GetAttributeValue<OptionSetValue>("accessmode")?.Value == 4 ? "non_interactive" :
                group && (!user.Contains("isdisabled") || user.GetAttributeValue<OptionSetValue>("accessmode")?.Value is not (0 or 1 or 2)) ? "unknown_account" :
                input.Flag("exclude_self") && id == who.UserId ? "self" :
                admins.Contains(id) ? "administrator" : input.Exclusions.Contains(id) ? "excluded" : null;
            candidates.Add(new(user, membership, reason));
            if (reason == null) entries.Add(new(user, mappings.GetValueOrDefault(id)));
        }
        if (entries.Count > input.Limit) throw new InvalidDataException($"More than {input.Limit} eligible users. Use prepare_batch or narrow the selection.");
        return entries;
    }

    private CallToolResult ListTargets()
    {
        var count = AdvancedTargets(request).Count;
        var rows = candidates.Where(c => request.Flag("include_excluded") || c.Reason == null).ToArray();
        return McpToolResults.Success($"Matched {candidates.Count} users, {count} eligible.", new
        {
            action = operation, roleRoot, roleScope, counts = new { matched = candidates.Count, eligible = count, duplicates,
                excluded = candidates.Count - count, reasons = candidates.Where(c => c.Reason != null).GroupBy(c => c.Reason!).ToDictionary(g => g.Key, g => g.Count()) },
            page = request.Page, hasMore = rows.Length > request.Page * request.Size,
            items = request.Slice(rows).Select(c => new
            {
                userId = c.User.Id, fullName = c.User.GetAttributeValue<string>("fullname"),
                email = request.Flag("include_identity") ? c.User.GetAttributeValue<string>("internalemailaddress") : null,
                businessUnit = c.User.GetAttributeValue<EntityReference>("businessunitid")?.Name, membership = c.Membership,
                eligible = c.Reason == null, reason = request.Flag("include_reason") ? c.Reason : null
            }).ToArray()
        });
    }
}
