#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Boost.B;

[TestClass]
public sealed class ImpactAnalysisToolBoostTests
{
    private const string Table = "new_thing";

    private static BoostEnv NewEnv(Action<EntityMetadata>? customize = null, params AttributeMetadata[] extra)
    {
        var env = new BoostEnv("imp");
        var attrs = new List<AttributeMetadata>
        {
            TestMetadata.String("name", "Name"),
            TestMetadata.String("new_col", "My Column"),
        };
        attrs.AddRange(extra);
        var meta = TestMetadata.Entity(Table, "Thing", attrs.ToArray());
        TestMetadata.Set(meta, nameof(EntityMetadata.MetadataId), Guid.NewGuid());
        customize?.Invoke(meta);
        env.Catalog = [meta];
        env.Full[Table] = meta;
        env.Dependencies = new EntityCollection();
        return env;
    }

    private static CallToolResult Run(BoostEnv env, string? name, string? column = null, string options = "{}") =>
        ImpactAnalysisTool.Inspect(env.Bundle, name, column, BoostB.Opts(options), CancellationToken.None);

    private static Entity Form(string name, string? xml, int type = 2) =>
        new("systemform", Guid.NewGuid()) { ["name"] = name, ["formxml"] = xml!, ["type"] = new OptionSetValue(type), ["ismanaged"] = true };

    private static Entity View(string name, string? layout, string? fetch) =>
        new("savedquery", Guid.NewGuid()) { ["name"] = name, ["layoutxml"] = layout!, ["fetchxml"] = fetch!, ["querytype"] = 0 };

    private static Entity Step(string name, string? filtering, string message, int state = 0)
    {
        var e = new Entity("sdkmessageprocessingstep", Guid.NewGuid())
        {
            ["name"] = name, ["stage"] = new OptionSetValue(20), ["mode"] = new OptionSetValue(0), ["statecode"] = new OptionSetValue(state),
            ["msg.name"] = new AliasedValue("sdkmessage", "name", message)
        };
        if (filtering != null) e["filteringattributes"] = filtering;
        return e;
    }

    private static Entity Wf(string name, int category, string? triggers, string? xaml, int state = 1)
    {
        var e = new Entity("workflow", Guid.NewGuid()) { ["name"] = name, ["category"] = new OptionSetValue(category), ["statecode"] = new OptionSetValue(state) };
        if (triggers != null) e["triggeronupdateattributelist"] = triggers;
        if (xaml != null) e["xaml"] = xaml;
        return e;
    }

    [TestMethod]
    public void MissingName_ReturnsError()
    {
        using var env = NewEnv();
        var r = Run(env, "  ");
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "name (entity Display Name");
    }

    [TestMethod]
    public void UnknownTable_ReturnsNotFound()
    {
        using var env = NewEnv();
        var r = Run(env, "doesnotexist");
        Assert.IsTrue(r.IsError);
    }

    [TestMethod]
    public void UnknownColumn_ReturnsError()
    {
        using var env = NewEnv();
        var r = Run(env, Table, "nope");
        Assert.IsTrue(r.IsError);
        StringAssert.Contains(BoostB.Text(r), "Column 'nope' was not found");
    }

    [TestMethod]
    public void RetrieveEntityFailure_IsFriendlyError()
    {
        using var env = NewEnv();
        env.Full.Clear();
        var r = Run(env, Table);
        Assert.IsTrue(r.IsError);
    }

    [TestMethod]
    public void Cancelled_Propagates()
    {
        using var env = NewEnv();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            ImpactAnalysisTool.Inspect(env.Bundle, Table, null, BoostB.Opts("{}"), cts.Token));
    }

    [TestMethod]
    public void TableScope_ListsEverythingWithoutFiltering()
    {
        using var env = NewEnv(m =>
        {
            var n1 = new OneToManyRelationshipMetadata { SchemaName = "r_n1", ReferencingAttribute = "ownerid" };
            var n1b = new OneToManyRelationshipMetadata { SchemaName = "r_1n", ReferencedAttribute = "new_thingid" };
            var nn = new ManyToManyRelationshipMetadata { SchemaName = "r_nn", Entity1LogicalName = Table, Entity2LogicalName = "account", IntersectEntityName = "new_thing_account" };
            TestMetadata.Set(m, nameof(EntityMetadata.ManyToOneRelationships), new[] { n1 });
            TestMetadata.Set(m, nameof(EntityMetadata.OneToManyRelationships), new[] { n1b });
            TestMetadata.Set(m, nameof(EntityMetadata.ManyToManyRelationships), new[] { nn });
            TestMetadata.Set(m, nameof(EntityMetadata.Keys), new[] { new EntityKeyMetadata { LogicalName = "k1", SchemaName = "K1", KeyAttributes = ["name"] } });
        });
        env.Add("systemform", Form("Main", "<form/>"));
        env.Add("savedquery", View("Active", null, null));
        env.Add("savedqueryvisualization", new Entity("savedqueryvisualization", Guid.NewGuid()) { ["name"] = "Chart" });
        env.Add("sdkmessageprocessingstep", Step("Step1", "name,new_col", "Update"));
        env.Add("workflow", Wf("WF", 0, null, null), Wf("Rule", 2, null, null, 0), Wf("Act", 3, null, null), Wf("Bpf", 4, null, null),
            Wf("Flow", 5, null, null), Wf("Other", 9, null, null));
        env.Dependencies = new EntityCollection([new Entity("dependency", Guid.NewGuid()) { ["dependencytype"] = new OptionSetValue(1) }]);

        var r = Run(env, "Thing");
        Assert.IsFalse(r.IsError == true, BoostB.Text(r));
        var d = BoostB.Data(r);
        Assert.AreEqual("table", d.GetProperty("scope").GetString());
        Assert.AreEqual(Table, d.GetProperty("table").GetString());
        var counts = d.GetProperty("riskSummary").GetProperty("counts");
        Assert.AreEqual(1, counts.GetProperty("forms").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("views").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("charts").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("plugins").GetInt32());
        Assert.AreEqual(6, counts.GetProperty("automations").GetInt32());
        Assert.AreEqual(3, counts.GetProperty("relationships").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("alternateKeys").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("sdkDependencies").GetInt32());
        Assert.AreEqual("high", d.GetProperty("riskSummary").GetProperty("level").GetString());
        var cats = d.GetProperty("automations").EnumerateArray().Select(a => a.GetProperty("category").GetString()).ToArray();
        CollectionAssert.AreEqual(new[] { "workflow", "business_rule", "action", "bpf", "modern_flow", "category_9" }, cats);
        Assert.AreEqual(JsonValueKind.Null, d.GetProperty("warnings").ValueKind);
    }

    [TestMethod]
    public void ColumnScope_MatchesFormsViewsChartsPluginsAutomationsAndSchema()
    {
        using var env = NewEnv(m =>
        {
            var n1 = new OneToManyRelationshipMetadata { SchemaName = "r_match", ReferencingAttribute = "new_col" };
            var n1x = new OneToManyRelationshipMetadata { SchemaName = "r_skip", ReferencingAttribute = "other" };
            var o1 = new OneToManyRelationshipMetadata { SchemaName = "r_ref", ReferencedAttribute = "new_col" };
            var o1x = new OneToManyRelationshipMetadata { SchemaName = "r_refskip", ReferencedAttribute = "zzz" };
            TestMetadata.Set(m, nameof(EntityMetadata.ManyToOneRelationships), new[] { n1, n1x });
            TestMetadata.Set(m, nameof(EntityMetadata.OneToManyRelationships), new[] { o1, o1x });
            TestMetadata.Set(m, nameof(EntityMetadata.ManyToManyRelationships), new[] { new ManyToManyRelationshipMetadata { SchemaName = "nn" } });
            TestMetadata.Set(m, nameof(EntityMetadata.Keys), new[]
            {
                new EntityKeyMetadata { LogicalName = "k_hit", SchemaName = "KHit", KeyAttributes = ["new_col"] },
                new EntityKeyMetadata { LogicalName = "k_miss", SchemaName = "KMiss", KeyAttributes = ["name"] },
                new EntityKeyMetadata { LogicalName = "k_null", SchemaName = "KNull" }
            });
        });
        env.Add("systemform",
            Form("WithControl", "<form><control datafieldname=\"new_col\"/><event attribute=\"new_col\"/></form>"),
            Form("NoMatch", "<form><control datafieldname=\"other\"/></form>"),
            Form("BrokenXml", "<form><control new_col"),
            Form("BrokenNoMatch", "<broken other"),
            Form("Empty", " "));
        env.Add("savedquery",
            View("InLayout", "<grid><cell name=\"new_col\"/></grid>", "<fetch><entity><order attribute=\"new_col\"/><filter><condition attribute=\"new_col\" operator=\"eq\" value=\"1\"/></filter></entity></fetch>"),
            View("BrokenLayout", "<grid><cell name=\"new_col\"", "<fetch new_col"),
            View("Nothing", "<grid><cell name=\"zzz\"/></grid>", "<fetch><entity/></fetch>"));
        env.Add("savedqueryvisualization",
            new Entity("savedqueryvisualization", Guid.NewGuid()) { ["name"] = "Hit", ["datadescription"] = "<x>new_col</x>" },
            new Entity("savedqueryvisualization", Guid.NewGuid()) { ["name"] = "Miss", ["datadescription"] = "<x>other</x>" },
            new Entity("savedqueryvisualization", Guid.NewGuid()) { ["name"] = "Null" });
        env.Add("sdkmessageprocessingstep",
            Step("Explicit", "name, NEW_COL", "Update"),
            Step("AllUpdates", null, "Update"),
            Step("CreateOnly", null, "Create"),
            Step("OtherFilter", "name", "Update", 1));
        env.Add("workflow",
            Wf("Trigger", 0, "new_col,name", null),
            Wf("Xaml", 2, null, "<Activity>new_col</Activity>", 0),
            Wf("Neither", 0, "name", "<Activity>other</Activity>"));
        env.Dependencies = new EntityCollection([
            new Entity("dependency", Guid.NewGuid()) { ["dependencytype"] = new OptionSetValue(2) },
            new Entity("dependency", Guid.NewGuid())
        ]);

        var r = Run(env, Table, "my column");
        Assert.IsFalse(r.IsError == true, BoostB.Text(r));
        var d = BoostB.Data(r);
        Assert.AreEqual("column", d.GetProperty("scope").GetString());
        Assert.AreEqual("new_col", d.GetProperty("column").GetString());
        var counts = d.GetProperty("riskSummary").GetProperty("counts");
        Assert.AreEqual(2, counts.GetProperty("forms").GetInt32());
        Assert.AreEqual(2, counts.GetProperty("views").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("charts").GetInt32());
        Assert.AreEqual(2, counts.GetProperty("plugins").GetInt32());
        Assert.AreEqual(2, counts.GetProperty("automations").GetInt32());
        Assert.AreEqual(2, counts.GetProperty("relationships").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("alternateKeys").GetInt32());
        Assert.AreEqual(2, counts.GetProperty("sdkDependencies").GetInt32());
        var matchTypes = d.GetProperty("plugins").EnumerateArray().Select(p => p.GetProperty("matchType").GetString()).ToArray();
        CollectionAssert.AreEquivalent(new[] { "filtering_attribute", "unfiltered_update_all_columns" }, matchTypes);
        var view = d.GetProperty("views")[0].GetProperty("usages").EnumerateArray().Select(u => u.GetString()).ToArray();
        CollectionAssert.AreEquivalent(new[] { "column", "filter", "sort" }, view);
    }

    [TestMethod]
    public void FeatureTogglesAndMaxItems_AreHonored()
    {
        using var env = NewEnv();
        env.Add("systemform", Form("A", "<form/>"), Form("B", "<form/>"), Form("C", "<form/>"));
        env.Add("savedquery", View("V1", null, null), View("V2", null, null));
        env.Add("savedqueryvisualization", new Entity("savedqueryvisualization", Guid.NewGuid()));
        env.Add("sdkmessageprocessingstep", Step("S1", null, "Update"), Step("S2", null, "Update"));
        env.Add("workflow", Wf("W1", 0, null, null), Wf("W2", 0, null, null));
        var r = Run(env, Table, null, "{\"max_items_per_category\":1,\"include_sdk_dependencies\":false}");
        var counts = BoostB.Data(r).GetProperty("riskSummary").GetProperty("counts");
        Assert.AreEqual(1, counts.GetProperty("forms").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("views").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("plugins").GetInt32());
        Assert.AreEqual(1, counts.GetProperty("automations").GetInt32());
        Assert.AreEqual(0, counts.GetProperty("sdkDependencies").GetInt32());

        var off = Run(env, Table, null,
            "{\"include_forms\":false,\"include_views\":false,\"include_formulas\":false,\"include_plugins\":false,\"include_workflows\":false,\"include_sdk_dependencies\":false}");
        var c2 = BoostB.Data(off).GetProperty("riskSummary");
        Assert.AreEqual(0, c2.GetProperty("totalReferences").GetInt32());
        Assert.AreEqual("low", c2.GetProperty("level").GetString());
    }

    [TestMethod]
    public void ScanFailures_BecomeWarnings()
    {
        using var env = NewEnv();
        foreach (var t in new[] { "systemform", "savedquery", "savedqueryvisualization", "sdkmessageprocessingstep", "workflow" })
            env.ThrowOn.Add(t);
        env.DependencyFailure = new InvalidOperationException("dep boom");
        var r = Run(env, Table);
        Assert.IsFalse(r.IsError == true, BoostB.Text(r));
        var warnings = BoostB.Data(r).GetProperty("warnings").EnumerateArray().Select(w => w.GetString()!).ToArray();
        Assert.AreEqual(6, warnings.Length);
        Assert.IsTrue(warnings.Any(w => w.StartsWith("Form scan skipped")));
        Assert.IsTrue(warnings.Any(w => w.StartsWith("View scan skipped")));
        Assert.IsTrue(warnings.Any(w => w.StartsWith("Chart scan skipped")));
        Assert.IsTrue(warnings.Any(w => w.StartsWith("Plugin step scan skipped")));
        Assert.IsTrue(warnings.Any(w => w.StartsWith("Automation scan skipped")));
        Assert.IsTrue(warnings.Any(w => w.StartsWith("SDK dependency check skipped")));
    }

    [TestMethod]
    public void FormulaColumns_AreScannedAtTableAndColumnLevel()
    {
        var formula = TestMetadata.String("new_calc", "Calc");
        TestMetadata.Set(formula, nameof(AttributeMetadata.SourceType), (int?)3);
        TestMetadata.Set(formula, "FormulaDefinition", "Concatenate(new_col, \"-\", name)");
        var noDef = TestMetadata.String("new_nodef", "NoDef");
        TestMetadata.Set(noDef, nameof(AttributeMetadata.SourceType), (int?)2);
        using var env = NewEnv(null, formula, noDef);

        var table = Run(env, Table);
        Assert.IsFalse(table.IsError == true, BoostB.Text(table));
        var formulas = BoostB.Data(table).GetProperty("formulas");
        Assert.AreEqual(1, formulas.GetArrayLength());
        Assert.AreEqual("powerfx", formulas[0].GetProperty("formulaKind").GetString());

        var col = Run(env, Table, "new_col");
        var colFormulas = BoostB.Data(col).GetProperty("formulas");
        Assert.AreEqual(1, colFormulas.GetArrayLength());
        Assert.AreEqual("new_calc", colFormulas[0].GetProperty("column").GetString());

        var self = Run(env, Table, "new_calc");
        Assert.AreEqual(0, BoostB.Data(self).GetProperty("formulas").GetArrayLength());
        Assert.AreNotEqual(JsonValueKind.Null, BoostB.Data(self).GetProperty("selfFormulaDependencies").ValueKind);
    }
}
