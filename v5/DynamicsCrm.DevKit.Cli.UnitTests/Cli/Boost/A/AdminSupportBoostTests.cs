#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.A;

internal sealed class BoostConnInfo : IMcpConnectionInfo
{
    public const string Host = "wu01-test.example.invalid";
    public Uri ConnectedOrgUri => new($"https://{Host}");
    public string ConnectedOrgFriendlyName => "WU01 Test";
    public string ConnectedOrgUniqueName => "wu01test";
    public Version ConnectedOrgVersion => new(9, 2);
    public Guid TenantId => Guid.Empty;
    public string EnvironmentId => "test";
}

/// <summary>In-memory entity store wired into a FakeSdkClient.</summary>
internal sealed class BoostStore : IDisposable
{
    private static readonly HashSet<string> IgnoredAttributes = new(StringComparer.OrdinalIgnoreCase) { "isvisible", "ismanaged" };

    public FakeSdkClient Fake { get; } = new() { MirrorDraftReads = true };
    public Dictionary<string, List<Entity>> Data { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Entity> Created { get; } = new();
    public List<Entity> Updated { get; } = new();
    public List<(string Entity, Guid Id)> Deleted { get; } = new();
    public List<OrganizationRequest> Executed { get; } = new();
    public bool IsAdmin { get; set; } = true;
    public byte[]? ExportBytes { get; set; } = new byte[] { 0x50, 0x4B, 3, 4 };
    public Func<OrganizationRequest, OrganizationResponse?>? ExecuteOverride { get; set; }

    public BoostStore()
    {
        Fake.OnRetrieveMultiple = Query;
        Fake.OnRetrieve = (name, id, _) =>
        {
            var hit = List(name).FirstOrDefault(e => e.Id == id);
            return hit ?? throw new InvalidOperationException("not found");
        };
        Fake.OnCreate = e =>
        {
            if (e.Id == Guid.Empty) e.Id = Guid.NewGuid();
            Created.Add(e);
            return e.Id;
        };
        Fake.OnUpdate = e => Updated.Add(e);
        Fake.OnDelete = (n, id) => Deleted.Add((n, id));
        Fake.OnExecute = Execute;
    }

    public List<Entity> List(string name)
    {
        if (!Data.TryGetValue(name, out var l)) Data[name] = l = new List<Entity>();
        return l;
    }

    public ConnectionBundle Bundle(bool dryRun = false, bool bypass = true) =>
        new("default", Fake.Client, dryRun, null, Fake.Client, Fake.Client, new BoostConnInfo(), null, null, bypassElicitation: bypass);

    private OrganizationResponse Execute(OrganizationRequest req)
    {
        if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
        Executed.Add(req);
        var over = ExecuteOverride?.Invoke(req);
        if (over != null) return over;
        if (req is ExportSolutionRequest)
            return new ExportSolutionResponse { Results = { ["ExportSolutionFile"] = ExportBytes! } };
        if (req is CloneAsPatchRequest)
            return new CloneAsPatchResponse { Results = { ["SolutionId"] = Guid.NewGuid() } };
        if (req is CloneAsSolutionRequest)
            return new CloneAsSolutionResponse { Results = { ["SolutionId"] = Guid.NewGuid() } };
        return new OrganizationResponse();
    }

    private EntityCollection Query(QueryBase q)
    {
        if (q is FetchExpression)
        {
            var role = new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" };
            return IsAdmin ? new EntityCollection(new List<Entity> { role }) : new EntityCollection();
        }
        var qe = (QueryExpression)q;
        IEnumerable<Entity> rows = List(qe.EntityName).Where(e => Match(e, qe.Criteria));
        if (qe.TopCount is int top) rows = rows.Take(top);
        return new EntityCollection(rows.ToList());
    }

    private static bool Match(Entity e, FilterExpression f)
    {
        var results = new List<bool>();
        foreach (var c in f.Conditions) results.Add(Cond(e, c));
        foreach (var sub in f.Filters) results.Add(Match(e, sub));
        if (results.Count == 0) return true;
        return f.FilterOperator == LogicalOperator.Or ? results.Any(r => r) : results.All(r => r);
    }

    private static bool Cond(Entity e, ConditionExpression c)
    {
        if (IgnoredAttributes.Contains(c.AttributeName) || c.Operator != ConditionOperator.Equal || c.Values.Count == 0) return true;
        object? value = c.AttributeName == e.LogicalName + "id" ? e.Id : (e.Contains(c.AttributeName) ? e[c.AttributeName] : null);
        if (value is EntityReference er) value = er.Id;
        return value != null && string.Equals(value.ToString(), c.Values[0]?.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => Fake.Dispose();

    // ---- helpers ----
    public static string Text(CallToolResult r) => r.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    public static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    public static string Status(CallToolResult r) => Struct(r).GetProperty("status").GetString()!;

    public static McpPayload P(JsonObject? o = null) => McpPayload.From(o);

    public static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Accept(params (string Key, object Value)[] fields) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = fields.ToDictionary(f => f.Key, f => JsonSerializer.SerializeToElement(f.Value))
        });

    public static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> Decline() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });
}
