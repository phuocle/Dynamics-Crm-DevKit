#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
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

[TestClass]
public sealed class CrossEnvDiffToolBoostTests
{
    private static Entity Sol(string unique, string version, string? friendly = null) =>
        new("solution", Guid.NewGuid()) { ["uniquename"] = unique, ["friendlyname"] = friendly ?? unique, ["version"] = version, ["ismanaged"] = false };

    private static Entity Comp(int type, Guid id) =>
        new("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(type), ["objectid"] = id };

    private static async Task<CallToolResult> Run(BoostEnv src, BoostEnv dst, string? name, string options, string? sourceEnv = null)
    {
        var resolver = new BoostResolver(new() { ["src"] = src.Bundle, ["dst"] = dst.Bundle, ["same"] = src.Bundle });
        return await CrossEnvDiffTool.InspectAsync(resolver, sourceEnv, name, BoostB.Opts(options), CancellationToken.None);
    }

    [TestMethod]
    public async Task InvalidScope_ReturnsError()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        var r = await Run(a, b, "x", "{\"compare_env\":\"dst\",\"scope\":\"bogus\"}");
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "Invalid options.scope");
    }

    [TestMethod]
    public async Task MissingCompareEnv_ListsConfiguredEnvironments()
    {
        using var a = new BoostEnv("a");
        var groups = new List<ConnectionGroupInfo>
        {
            new() { Env = "one", Alias = "DEV" }, new() { Env = "two" }
        };
        var resolver = new BoostResolver(new() { ["src"] = a.Bundle }, groups);
        var r = await CrossEnvDiffTool.InspectAsync(resolver, null, "x", BoostB.Opts("{}"), CancellationToken.None);
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "compare_env is required");
        StringAssert.Contains(BoostB.Text(r), "one (DEV)");

        var none = new BoostResolver(new() { ["src"] = a.Bundle });
        var r2 = await CrossEnvDiffTool.InspectAsync(none, null, "x", BoostB.Opts("{}"), CancellationToken.None);
        Assert.IsTrue(r2.IsError);
        StringAssert.Contains(BoostB.Text(r2), "Configure multiple environments");
    }

    [TestMethod]
    [DataRow("solution")]
    [DataRow("table")]
    public async Task MissingTarget_ReturnsError(string scope)
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        var r = await Run(a, b, null, $"{{\"compare_env\":\"dst\",\"scope\":\"{scope}\"}}");
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "name is required");
    }

    [TestMethod]
    public async Task SameConnection_ReturnsError()
    {
        using var a = new BoostEnv("a");
        using var b = new BoostEnv("b");
        var r = await Run(a, b, "S", "{\"compare_env\":\"same\"}");
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "same connection");
    }

    [TestMethod]
    public async Task ResolverFailures_AreMapped()
    {
        using var a = new BoostEnv("a");
        var resolver = new BoostResolver(new() { ["src"] = a.Bundle });
        var sel = await CrossEnvDiffTool.InspectAsync(resolver, null, "S", BoostB.Opts("{\"compare_env\":\"selection\"}"), CancellationToken.None);
        Assert.IsTrue(sel.IsError);
        StringAssert.Contains(BoostB.Text(sel), "selection failed");
        var boom = await CrossEnvDiffTool.InspectAsync(resolver, null, "S", BoostB.Opts("{\"compare_env\":\"boom\"}"), CancellationToken.None);
        Assert.IsTrue(boom.IsError);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () =>
            await CrossEnvDiffTool.InspectAsync(new CancelResolver(), null, "S", BoostB.Opts("{\"compare_env\":\"x\"}"), cts.Token));
    }

    private sealed class CancelResolver : IMcpConnectionResolver
    {
        public string StartupEnvId => "src";
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => throw new OperationCanceledException();
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }

    [TestMethod]
    public async Task Solution_NotFoundEverywhere_ReturnsError()
    {
        using var a = new BoostEnv("a", "DEV"); using var b = new BoostEnv("b", "UAT");
        var r = await Run(a, b, "Missing", "{\"compare_env\":\"dst\"}");
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "was not found in either");
    }

    [TestMethod]
    public async Task Solution_DiffComponentsVersionsAndActiveLayers()
    {
        using var a = new BoostEnv("a", "DEV"); using var b = new BoostEnv("b", "UAT");
        var shared = Guid.NewGuid(); var onlySrc = Guid.NewGuid(); var onlyDst = Guid.NewGuid(); var layered = Guid.NewGuid();
        a.Add("solution", Sol("MySol", "1.0.0.0"));
        b.Add("solution", Sol("MySol", "2.0.0.0"));
        a.Add("solutioncomponent", Comp(1, shared), Comp(2, onlySrc));
        b.Add("solutioncomponent", Comp(1, shared), Comp(2, onlyDst), Comp(61, layered),
            new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(0), ["objectid"] = Guid.NewGuid() });
        b.Handler = q =>
        {
            if (q.EntityName != "msdyn_componentlayer") return null;
            var id = q.Criteria.Conditions.Single(c => c.AttributeName == "msdyn_componentid").Values[0]?.ToString();
            if (id == layered.ToString("D"))
                return new EntityCollection([new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_solutionname"] = "Active", ["msdyn_order"] = 2 }]);
            return new EntityCollection([new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_solutionname"] = "Base", ["msdyn_order"] = 1 }]);
        };

        var r = await Run(a, b, "MySol", "{\"compare_env\":\"dst\",\"include_active_layers\":true}");
        Assert.IsFalse(r.IsError == true, BoostB.Text(r));
        var d = BoostB.Data(r);
        Assert.AreEqual("solution", d.GetProperty("scope").GetString());
        Assert.IsFalse(d.GetProperty("versionMatches").GetBoolean());
        Assert.AreEqual(1, d.GetProperty("onlyInSourceCount").GetInt32());
        Assert.AreEqual(2, d.GetProperty("onlyInTargetCount").GetInt32());
        Assert.AreEqual(1, d.GetProperty("targetActiveLayersCount").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, d.GetProperty("warnings").ValueKind);
        StringAssert.Contains(BoostB.Text(r), "MySol");
    }

    [TestMethod]
    public async Task Solution_ActiveLayerFailuresBecomeWarnings_AndCapAtFive()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        a.Add("solution", Sol("S", "1.0"));
        b.Add("solution", Sol("S", "1.0"));
        b.Add("solutioncomponent", Enumerable.Range(0, 8).Select(_ => Comp(1, Guid.NewGuid())).ToArray());
        b.ThrowOn.Add("msdyn_componentlayer");
        var r = await Run(a, b, "S", "{\"compare_env\":\"dst\",\"include_active_layers\":true}");
        var d = BoostB.Data(r);
        Assert.IsTrue(d.GetProperty("versionMatches").GetBoolean());
        Assert.AreEqual(5, d.GetProperty("warnings").GetArrayLength());
    }

    [TestMethod]
    public async Task Solution_ActiveLayersDisabled_OrOneSideMissing()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        b.Add("solution", Sol("S", "1.0"));
        b.Add("solutioncomponent", Comp(1, Guid.NewGuid()));
        b.ThrowOn.Add("msdyn_componentlayer");
        var r = await Run(a, b, "S", "{\"compare_env\":\"dst\",\"include_active_layers\":false}");
        var d = BoostB.Data(r);
        Assert.AreEqual(JsonValueKind.Null, d.GetProperty("source").ValueKind);
        Assert.AreEqual(1, d.GetProperty("onlyInTargetCount").GetInt32());
        Assert.AreEqual(0, d.GetProperty("targetActiveLayersCount").GetInt32());
        StringAssert.Contains(BoostB.Text(r), "vmissing");
    }

    [TestMethod]
    public async Task Solution_FriendlyNameFallbackIsUsed()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        a.Add("solution", Sol("unique_a", "1.0", "Friendly"));
        b.Add("solution", Sol("unique_b", "1.0", "Friendly"));
        var r = await Run(a, b, "Friendly", "{\"compare_env\":\"dst\",\"scope\":\"solution\"}");
        Assert.IsFalse(r.IsError == true);
        Assert.AreEqual("unique_a", BoostB.Data(r).GetProperty("source").GetProperty("uniqueName").GetString());
    }

    private static EntityMetadata Table(string name, params AttributeMetadata[] attrs)
    {
        var meta = TestMetadata.Entity(name, name, attrs);
        return meta;
    }

    private static T WithReq<T>(T attr, AttributeRequiredLevel level) where T : AttributeMetadata
    {
        TestMetadata.Set(attr, nameof(AttributeMetadata.RequiredLevel), new AttributeRequiredLevelManagedProperty(level));
        return attr;
    }

    private static T WithAudit<T>(T attr, bool on) where T : AttributeMetadata
    {
        TestMetadata.Set(attr, nameof(AttributeMetadata.IsAuditEnabled), new BooleanManagedProperty(on));
        return attr;
    }

    private static void AddOneToMany(EntityMetadata meta, string schema)
    {
        var rel = new OneToManyRelationshipMetadata { SchemaName = schema };
        TestMetadata.Set(meta, nameof(EntityMetadata.OneToManyRelationships), new[] { rel });
    }

    private static void AddKey(EntityMetadata meta, string logical)
    {
        var key = new EntityKeyMetadata { LogicalName = logical, SchemaName = logical };
        TestMetadata.Set(meta, nameof(EntityMetadata.Keys), new[] { key });
    }

    [TestMethod]
    public async Task Table_NotFoundAnywhere_ReturnsError()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        var r = await Run(a, b, "ghost", "{\"compare_env\":\"dst\",\"scope\":\"table\"}");
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "was not found in either");
    }

    [TestMethod]
    public async Task Table_MissingInOneEnvironment_ReportsPresence()
    {
        using var a = new BoostEnv("a", "DEV"); using var b = new BoostEnv("b", "UAT");
        var meta = Table("new_thing", TestMetadata.String("name"));
        a.Catalog = [meta]; a.Full["new_thing"] = meta;
        var r = await Run(a, b, "new_thing", "{\"compare_env\":\"dst\",\"scope\":\"table\"}");
        var d = BoostB.Data(r);
        Assert.IsTrue(d.GetProperty("existsInSource").GetBoolean());
        Assert.IsFalse(d.GetProperty("existsInCompare").GetBoolean());
        StringAssert.Contains(BoostB.Text(r), "missing in 'UAT'");

        var r2 = await Run(b, a, "new_thing", "{\"compare_env\":\"dst\",\"scope\":\"table\"}");
        StringAssert.Contains(BoostB.Text(r2), "missing in");
    }

    [TestMethod]
    public async Task Table_FullDiff_ColumnsOptionsRelationshipsAndKeys()
    {
        using var a = new BoostEnv("a", "DEV"); using var b = new BoostEnv("b", "UAT");
        var srcMeta = Table("new_thing",
            TestMetadata.String("name", "Name", 100),
            WithReq(WithAudit(TestMetadata.Integer("new_count"), true), AttributeRequiredLevel.None),
            TestMetadata.Boolean("new_flag"),
            TestMetadata.Picklist("new_pick", "Pick", (1, "One"), (2, "Two"), (3, "Three")),
            TestMetadata.Memo("new_onlysrc"));
        var dstMeta = Table("new_thing",
            TestMetadata.String("name", "Name", 200),
            WithReq(WithAudit(TestMetadata.Integer("new_count"), false), AttributeRequiredLevel.ApplicationRequired),
            TestMetadata.WithType(TestMetadata.Memo("new_flag"), AttributeTypeCode.Memo),
            TestMetadata.Picklist("new_pick", "Pick", (1, "Uno"), (2, "Two"), (4, "Four")),
            TestMetadata.Decimal("new_onlydst"));
        TestMetadata.Set(dstMeta.Attributes.Single(x => x.LogicalName == "new_count"), nameof(AttributeMetadata.SourceType), (int?)1);
        AddOneToMany(srcMeta, "rel_src"); AddOneToMany(dstMeta, "rel_dst");
        AddKey(srcMeta, "key_src"); AddKey(dstMeta, "key_dst");
        a.Catalog = [srcMeta]; a.Full["new_thing"] = srcMeta;
        b.Catalog = [dstMeta]; b.Full["new_thing"] = dstMeta;

        var r = await Run(a, b, "new_thing", "{\"compare_env\":\"dst\",\"scope\":\"table\"}");
        Assert.IsFalse(r.IsError == true, BoostB.Text(r));
        var d = BoostB.Data(r);
        var cols = d.GetProperty("columns");
        Assert.AreEqual("new_onlysrc", cols.GetProperty("onlyInSource")[0].GetProperty("logicalName").GetString());
        Assert.AreEqual("new_onlydst", cols.GetProperty("onlyInCompare")[0].GetProperty("logicalName").GetString());
        var changed = cols.GetProperty("changed").EnumerateArray().ToDictionary(e => e.GetProperty("logicalName").GetString()!);
        Assert.IsTrue(changed.ContainsKey("name"));
        Assert.IsTrue(changed["name"].GetProperty("differences").TryGetProperty("maxLength", out _));
        var countDiff = changed["new_count"].GetProperty("differences");
        Assert.IsTrue(countDiff.TryGetProperty("requiredLevel", out _));
        Assert.IsTrue(countDiff.TryGetProperty("isAuditEnabled", out _));
        Assert.IsTrue(countDiff.TryGetProperty("sourceType", out _));
        Assert.IsTrue(changed["new_flag"].GetProperty("differences").TryGetProperty("type", out _));
        var pick = changed["new_pick"].GetProperty("differences").GetProperty("options");
        Assert.AreEqual(1, pick.GetProperty("onlyInSource").GetArrayLength());
        Assert.AreEqual(1, pick.GetProperty("onlyInCompare").GetArrayLength());
        Assert.AreEqual(1, pick.GetProperty("labelChanged").GetArrayLength());
        Assert.AreEqual("rel_src", d.GetProperty("relationships").GetProperty("onlyInSource")[0].GetString());
        Assert.AreEqual("rel_dst", d.GetProperty("relationships").GetProperty("onlyInCompare")[0].GetString());
        Assert.AreEqual("key_src", d.GetProperty("alternateKeys").GetProperty("onlyInSource")[0].GetString());
        Assert.AreEqual("key_dst", d.GetProperty("alternateKeys").GetProperty("onlyInCompare")[0].GetString());
    }

    [TestMethod]
    public async Task Table_ResolvedByDisplayName_AndIdentical()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        var m1 = Table("new_thing", TestMetadata.String("name"));
        var m2 = Table("new_thing", TestMetadata.String("name"));
        a.Catalog = [m1]; a.Full["new_thing"] = m1;
        b.Catalog = [m2]; b.Full["new_thing"] = m2;
        var r = await Run(a, b, null, "{\"compare_env\":\"dst\",\"scope\":\"table\",\"target\":\"new_thing\"}");
        Assert.IsFalse(r.IsError == true);
        Assert.AreEqual(0, BoostB.Data(r).GetProperty("columns").GetProperty("changed").GetArrayLength());
    }

    private static Entity EnvDef(string schema, string display, string? defaultValue, int type = 100000000, bool secretStore = false)
    {
        var e = new Entity("environmentvariabledefinition", Guid.NewGuid())
        {
            ["schemaname"] = schema, ["displayname"] = display, ["type"] = new OptionSetValue(type)
        };
        if (defaultValue != null) e["defaultvalue"] = defaultValue;
        if (secretStore) e["secretstore"] = new OptionSetValue(1);
        return e;
    }

    private static Entity EnvVal(Entity def, string value) =>
        new("environmentvariablevalue", Guid.NewGuid()) { ["environmentvariabledefinitionid"] = def.ToEntityReference(), ["value"] = value };

    [TestMethod]
    public async Task EnvVars_DiffValuesMissingAndSecrets()
    {
        using var a = new BoostEnv("a", "DEV"); using var b = new BoostEnv("b", "UAT");
        var sameA = EnvDef("pre_same", "Same", "x"); var sameB = EnvDef("pre_same", "Same", "x");
        var difA = EnvDef("pre_diff", "Diff", "1"); var difB = EnvDef("pre_diff", "Diff", "2");
        var emptyA = EnvDef("pre_empty", "Empty", "d"); var emptyB = EnvDef("pre_empty", "Empty", null);
        var secA = EnvDef("pre_secret", "Secret", "s1", 100000005); var secB = EnvDef("pre_secret", "Secret", "s2", 100000005);
        var ssA = EnvDef("pre_store", "Store", null, 100000000, true); var ssB = EnvDef("pre_store", "Store", null, 100000000, true);
        a.Add("environmentvariabledefinition", sameA, difA, emptyA, secA, ssA,
            EnvDef("pre_onlysrc", "OnlySrc", "o"), new Entity("environmentvariabledefinition", Guid.NewGuid()),
            EnvDef("other_skip", "Other", "z"));
        b.Add("environmentvariabledefinition", sameB, difB, emptyB, secB, ssB, EnvDef("pre_onlydst", "OnlyDst", "p"));
        a.Add("environmentvariablevalue", EnvVal(sameA, "v"), EnvVal(ssA, "secretval"),
            new Entity("environmentvariablevalue", Guid.NewGuid()));
        b.Add("environmentvariablevalue", EnvVal(sameB, "v"), EnvVal(ssB, "secretval2"));

        var r = await Run(a, b, "pre_", "{\"compare_env\":\"dst\",\"scope\":\"env_vars\"}");
        Assert.IsFalse(r.IsError == true, BoostB.Text(r));
        var d = BoostB.Data(r);
        Assert.AreEqual("pre_", d.GetProperty("filter").GetString());
        Assert.AreEqual(1, d.GetProperty("onlyInSource").GetArrayLength());
        Assert.AreEqual(1, d.GetProperty("onlyInCompare").GetArrayLength());
        Assert.AreEqual(1, d.GetProperty("missingValueInCompare").GetArrayLength());
        var diffs = d.GetProperty("differentValues").EnumerateArray().Select(e => e.GetProperty("schemaName").GetString()).ToArray();
        CollectionAssert.AreEquivalent(new[] { "pre_diff", "pre_empty" }, diffs);
    }

    [TestMethod]
    public async Task EnvVars_NoFilter_MatchesDisplayName()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        a.Add("environmentvariabledefinition", EnvDef("zzz_one", "Findable name", "1"), EnvDef("zzz_two", "Other", "2"));
        var r = await Run(a, b, "findable", "{\"compare_env\":\"dst\",\"scope\":\"env_vars\"}");
        Assert.AreEqual(1, BoostB.Data(r).GetProperty("onlyInSource").GetArrayLength());
        var all = await Run(a, b, "", "{\"compare_env\":\"dst\",\"scope\":\"env_vars\"}");
        Assert.AreEqual(2, BoostB.Data(all).GetProperty("onlyInSource").GetArrayLength());
        Assert.AreEqual(JsonValueKind.Null, BoostB.Data(all).GetProperty("filter").ValueKind);
    }

    private static Entity Role(string name) => new("role", Guid.NewGuid()) { ["name"] = name };

    private static Entity RolePriv(string priv, int mask)
    {
        var e = new Entity("roleprivileges", Guid.NewGuid()) { ["privilegedepthmask"] = mask };
        e["p.name"] = new AliasedValue("privilege", "name", priv);
        return e;
    }

    [TestMethod]
    public async Task Roles_CatalogDiff()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        a.Add("role", Role("Admin"), Role("OnlySrc"), new Entity("role", Guid.NewGuid()));
        b.Add("role", Role("Admin"), Role("OnlyDst"));
        var r = await Run(a, b, null, "{\"compare_env\":\"dst\",\"scope\":\"roles\"}");
        var d = BoostB.Data(r);
        Assert.AreEqual("OnlySrc", d.GetProperty("onlyInSource")[0].GetString());
        Assert.AreEqual("OnlyDst", d.GetProperty("onlyInCompare")[0].GetString());
    }

    [TestMethod]
    public async Task Roles_NamedRoleMissing_ReturnsError()
    {
        using var a = new BoostEnv("a", "DEV"); using var b = new BoostEnv("b", "UAT");
        a.Add("role", Role("Admin"));
        var r = await Run(a, b, "Admin", "{\"compare_env\":\"dst\",\"scope\":\"roles\"}");
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "UAT");
        var r2 = await Run(b, a, "Admin", "{\"compare_env\":\"dst\",\"scope\":\"roles\"}");
        Assert.IsTrue(r2.IsError);
    }

    [TestMethod]
    public async Task Roles_NamedRolePrivilegeDiff()
    {
        using var a = new BoostEnv("a"); using var b = new BoostEnv("b");
        a.Add("role", Role("Admin")); b.Add("role", Role("Admin"));
        a.Add("roleprivileges", RolePriv("prvRead", 8), RolePriv("prvOnlySrc", 1), RolePriv("prvDepth", 2),
            new Entity("roleprivileges", Guid.NewGuid()), RolePriv("prvUnknown", 99));
        b.Add("roleprivileges", RolePriv("prvRead", 8), RolePriv("prvOnlyDst", 4), RolePriv("prvDepth", 1));
        var r = await Run(a, b, "Admin", "{\"compare_env\":\"dst\",\"scope\":\"roles\"}");
        Assert.IsFalse(r.IsError == true, BoostB.Text(r));
        var d = BoostB.Data(r);
        Assert.AreEqual("Admin", d.GetProperty("target").GetString());
        Assert.AreEqual(2, d.GetProperty("onlyInSource").GetArrayLength());
        Assert.AreEqual(1, d.GetProperty("onlyInCompare").GetArrayLength());
        Assert.AreEqual(1, d.GetProperty("depthChanged").GetArrayLength());
    }

    [TestMethod]
    [DataRow(1, "User")]
    [DataRow(2, "BusinessUnit")]
    [DataRow(4, "Parent:ChildBU")]
    [DataRow(8, "Organization")]
    [DataRow(16, "Unknown(16)")]
    public void DepthMaskToLabel_MapsAllValues(int mask, string expected) =>
        Assert.AreEqual(expected, CrossEnvDiffTool.DepthMaskToLabel(mask));

    [TestMethod]
    public void ReadRolePrivilegeMap_PagesUntilNoMoreRecords()
    {
        using var a = new BoostEnv("a");
        var pages = 0;
        a.Handler = q =>
        {
            if (q.EntityName != "roleprivileges") return null;
            pages++;
            var page = new EntityCollection([RolePriv("p" + pages, 1)]) { MoreRecords = pages < 3, PagingCookie = "c" };
            return page;
        };
        var map = CrossEnvDiffTool.ReadRolePrivilegeMap(a.Bundle.OrgService, Guid.NewGuid());
        Assert.AreEqual(3, map.Count);
    }
}
