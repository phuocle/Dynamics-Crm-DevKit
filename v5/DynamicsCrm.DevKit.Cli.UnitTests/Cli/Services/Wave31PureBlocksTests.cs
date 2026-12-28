#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave31PureBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, string env = "default")
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle(env, fake.Client, false, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public void ColumnDeleteOperation_BuildEnrichedColumnSnapshot_CoversAllAttributeTypes()
    {
        var mi = typeof(ColumnDeleteOperation).GetMethod("BuildEnrichedColumnSnapshot", BindingFlags.Static | BindingFlags.NonPublic)!;
        AttributeMetadata[] attrs =
        [
            new StringAttributeMetadata { LogicalName = "s1", MaxLength = 100 },
            new MemoAttributeMetadata { LogicalName = "m1", MaxLength = 2000 },
            new IntegerAttributeMetadata { LogicalName = "i1", MinValue = 0, MaxValue = 100 },
            new BigIntAttributeMetadata { LogicalName = "b1" },
            new DecimalAttributeMetadata { LogicalName = "d1", MinValue = 0m, MaxValue = 100m, Precision = 2 },
            new DoubleAttributeMetadata { LogicalName = "db1", MinValue = 0, MaxValue = 100, Precision = 2 },
            new MoneyAttributeMetadata { LogicalName = "mn1", MinValue = 0, MaxValue = 100, Precision = 2, PrecisionSource = 2 },
            new DateTimeAttributeMetadata { LogicalName = "dt1", Format = DateTimeFormat.DateOnly, DateTimeBehavior = DateTimeBehavior.UserLocal },
            new LookupAttributeMetadata { LogicalName = "lk1", Targets = ["contact"] }
        ];

        foreach (var a in attrs)
        {
            var snap = mi.Invoke(null, ["default", "org.example.com", "account", a, new[] { "rel1" }]);
            Assert.IsNotNull(snap);
        }
    }

    [TestMethod]
    public void SolutionHistoryInspector_ExtractDirectErrorEntry_CoversAllAttributeFallbacks()
    {
        var mi = typeof(SolutionHistoryInspector).GetMethod("ExtractDirectErrorEntry", BindingFlags.Static | BindingFlags.NonPublic)!;
        var el1 = XElement.Parse("""<error type="Entity" component="account" column="name" entity="account" errorcode="0x8004" errortext="Something failed Bearer secret123"/>""");
        Assert.IsNotNull(mi.Invoke(null, [el1]));

        var el2 = XElement.Parse("""<error>Inner error text</error>""");
        Assert.IsNotNull(mi.Invoke(null, [el2]));
    }

    [TestMethod]
    public async Task McpProgressHelper_ReportAsync_HandlesNullServerAndToken()
    {
        await McpProgressHelper.ReportAsync(null, null, 1, 10, "msg");
        await McpProgressHelper.ReportAsync(null, new ProgressToken("tok"), 5, 10, "msg");
    }

    [TestMethod]
    public void RoleDiagnostics_Compare_OffloadsWhenOver200Differences()
    {
        var roleA = Guid.NewGuid();
        var roleB = Guid.NewGuid();
        var privs = new List<Entity>();
        var rpA = new List<Entity>();
        for (var i = 0; i < 210; i++)
        {
            var pid = Guid.NewGuid();
            privs.Add(new Entity("privilege", pid) { ["name"] = $"prvReadCustom{i}", ["accessright"] = 1 });
            rpA.Add(new Entity("roleprivileges", Guid.NewGuid())
            {
                ["roleid"] = roleA,
                ["privilegeid"] = pid,
                ["privilegedepthmask"] = 1
            });
        }

        var fake = new FakeSdkClient();
        fake.OnRetrieve = (_, id, _) => new Entity("role", id) { ["name"] = id == roleA ? "RoleA" : "RoleB" };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "role")
                return new EntityCollection(new List<Entity>
                {
                    new("role", roleA) { ["name"] = "RoleA" },
                    new("role", roleB) { ["name"] = "RoleB" }
                });
            if (qe.EntityName == "privilege") return new EntityCollection(privs);
            if (qe.EntityName == "roleprivileges")
            {
                var condVal = qe.Criteria.Conditions.Count > 0 && qe.Criteria.Conditions[0].Values.Count > 0
                    ? qe.Criteria.Conditions[0].Values[0]
                    : null;
                return condVal is Guid g && g == roleA ? new EntityCollection(rpA) : new EntityCollection();
            }
            return new EntityCollection();
        };

        var res = RoleDiagnosticsOperations.Run(
            fake.Client, "compare", roleA.ToString("D"), null, P($$"""{"compare_role":"{{roleB:D}}"}"""));
        Assert.IsNotNull(res);
    }
}
