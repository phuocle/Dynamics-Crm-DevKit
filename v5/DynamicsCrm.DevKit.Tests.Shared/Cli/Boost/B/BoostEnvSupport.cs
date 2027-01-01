#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.B;

/// <summary>Fake Dataverse environment shared by the group B boost tests.</summary>
internal sealed class BoostEnv : IDisposable
{
    private readonly FakeSdkClient _fake = new();
    public ConnectionBundle Bundle { get; }
    public Dictionary<string, List<Entity>> Rows { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ThrowOn { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Func<QueryExpression, EntityCollection?>? Handler { get; set; }
    public EntityMetadata[] Catalog { get; set; } = [];
    public Dictionary<string, EntityMetadata> Full { get; } = new(StringComparer.OrdinalIgnoreCase);
    public EntityCollection? Dependencies { get; set; }
    public Exception? DependencyFailure { get; set; }

    public BoostEnv(string envId, string? alias = null)
    {
        Bundle = new ConnectionBundle(envId, _fake.Client, false, null, _fake.Client, _fake.Client,
            new Info(), null, null);
        Bundle.EnvAlias = alias!;
        _fake.OnRetrieveMultiple = query =>
        {
            if (query is not QueryExpression qe) return new EntityCollection();
            if (ThrowOn.Contains(qe.EntityName)) throw new InvalidOperationException("boom " + qe.EntityName);
            var custom = Handler?.Invoke(qe);
            if (custom != null) return custom;
            var rows = Rows.TryGetValue(qe.EntityName, out var list) ? list : [];
            foreach (var c in qe.Criteria.Conditions.Where(c => c.AttributeName == "name" && c.Operator == ConditionOperator.Equal))
                rows = rows.Where(r => string.Equals(r.GetAttributeValue<string>("name"), c.Values[0]?.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
            return new EntityCollection(rows.Select(r => r).ToList());
        };
        _fake.OnExecute = request =>
        {
            switch (request)
            {
                case RetrieveAllEntitiesRequest:
                    return new RetrieveAllEntitiesResponse { Results = new ParameterCollection { { "EntityMetadata", Catalog } } };
                case RetrieveEntityRequest re:
                    if (!Full.TryGetValue(re.LogicalName, out var meta))
                        throw new InvalidOperationException("no entity " + re.LogicalName);
                    return new RetrieveEntityResponse { Results = new ParameterCollection { { "EntityMetadata", meta } } };
                case RetrieveDependenciesForDeleteRequest:
                    if (DependencyFailure != null) throw DependencyFailure;
                    return new RetrieveDependenciesForDeleteResponse
                    {
                        Results = new ParameterCollection { { "EntityCollection", Dependencies! } }
                    };
                default:
                    throw new InvalidOperationException("unexpected " + request.RequestName);
            }
        };
    }

    public void Add(string entity, params Entity[] rows)
    {
        if (!Rows.TryGetValue(entity, out var list)) Rows[entity] = list = [];
        list.AddRange(rows);
    }

    public void Dispose() => _fake.Dispose();

    private sealed class Info : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://boost-b.example.invalid");
        public string ConnectedOrgFriendlyName => "Boost B";
        public string ConnectedOrgUniqueName => "boostb";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}

internal sealed class BoostResolver(Dictionary<string, ConnectionBundle> map, IReadOnlyList<ConnectionGroupInfo>? groups = null) : IMcpConnectionResolver
{
    public string StartupEnvId => "src";
    public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token)
    {
        var key = string.IsNullOrEmpty(env) ? "src" : env;
        if (key == "selection") throw new McpConnectionSelectionException("selection failed", "pick one", new { x = 1 });
        if (key == "boom") throw new InvalidOperationException("resolver exploded");
        return Task.FromResult(map[key]);
    }
    public IReadOnlyList<ConnectionGroupInfo> ListGroups() => groups ?? [];
    public IDisposable BeginInvocation() => new Lease();
    private sealed class Lease : IDisposable { public void Dispose() { } }
}

internal static class BoostB
{
    public static string Text(CallToolResult r) => string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));
    public static JsonElement Data(CallToolResult r) => r.StructuredContent!.Value;
    public static McpPayload Opts(string json) => McpPayload.From(JsonNode.Parse(json)!.AsObject());
}
