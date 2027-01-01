#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.App;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageApp
{
    [TestClass]
    public sealed class ManageAppPagesAndBpfTests
    {
        [TestMethod]
        public async Task InspectMetadata_Pages_ListsAndFiltersCustomAndGenerativePages()
        {
            using var fake = new FakeSdkClient();
            var customPageId = Guid.NewGuid();
            var genPageId = Guid.NewGuid();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "canvasapp")
                {
                    var all = new List<Entity>
                    {
                        new("canvasapp", customPageId)
                        {
                            ["name"] = "cnt_orderwizard_12345",
                            ["displayname"] = "Order Wizard",
                            ["canvasapptype"] = new OptionSetValue(2),
                            ["ismanaged"] = false
                        },
                        new("canvasapp", genPageId)
                        {
                            ["name"] = "cnt_genoverview_67890",
                            ["displayname"] = "AI Overview",
                            ["canvasapptype"] = new OptionSetValue(3),
                            ["ismanaged"] = false
                        }
                    };
                    var typeCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "canvasapptype");
                    if (typeCond != null && typeCond.Values.Count > 0)
                    {
                        var wanted = (int)typeCond.Values[0];
                        all = all.Where(e => e.GetAttributeValue<OptionSetValue>("canvasapptype")?.Value == wanted).ToList();
                    }
                    return new EntityCollection(all);
                }
                return new EntityCollection();
            };

            var tool = new InspectMetadataTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(resource: "pages", options: new JsonObject { ["kind"] = "generative_page" });
            Assert.IsFalse(res.IsError == true);
            Assert.AreEqual(1, res.StructuredContent!.Value.GetProperty("totalCount").GetInt32());
            Assert.AreEqual("generative_page", res.StructuredContent!.Value.GetProperty("pages")[0].GetProperty("kind").GetString());
        }

        [TestMethod]
        public void AppNavigationOperations_AddPageTarget_SetsPageAttributeAndMarksAppComponent()
        {
            var doc = XDocument.Parse("""
                <SiteMap>
                  <Area Id="area_main" Title="Main">
                    <Group Id="grp_pages" Title="Pages" />
                  </Area>
                </SiteMap>
                """);

            var ops = JsonDocument.Parse("""
                [
                  {
                    "action": "add_item",
                    "area": "area_main",
                    "group": "grp_pages",
                    "page": "cnt_orderwizard_12345",
                    "label": "Order Wizard"
                  }
                ]
                """).RootElement.EnumerateArray().ToList();

            var result = AppNavigationOperationsHelper.ApplyOperations(doc, ops, 1033);
            Assert.AreEqual(1, result.ChangedOperations);
            Assert.AreEqual(1, result.ComponentItems.Count);
            var subArea = doc.Descendants("SubArea").Single();
            Assert.AreEqual("cnt_orderwizard_12345", subArea.Attribute("Page")?.Value);
        }

        [TestMethod]
        public async Task ManageApp_AddComponents_SupportsPageIdsAndBpfIds()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var appId = Guid.NewGuid();
            var appUniqueId = Guid.NewGuid();
            var pageId = Guid.NewGuid();
            var bpfId = Guid.NewGuid();
            AddAppComponentsRequest? capturedAdd = null;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    return qe.EntityName switch
                    {
                        "appmodule" => new EntityCollection([new Entity("appmodule", appId)
                        {
                            ["appmoduleidunique"] = appUniqueId,
                            ["name"] = "Sales Hub",
                            ["uniquename"] = "SalesHub"
                        }]),
                        "canvasapp" => new EntityCollection([new Entity("canvasapp", pageId) { ["name"] = "cnt_orderwizard" }]),
                        "workflow" => new EntityCollection([new Entity("workflow", bpfId) { ["name"] = "Order BPF", ["category"] = new OptionSetValue(4) }]),
                        "appmodulecomponent" => new EntityCollection(),
                        _ => new EntityCollection()
                    };
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is AddAppComponentsRequest addReq)
                {
                    capturedAdd = addReq;
                    return new AddAppComponentsResponse();
                }
                if (req is ValidateAppRequest)
                    return new ValidateAppResponse();
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                return new OrganizationResponse();
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "app",
                action: "add_components",
                id: appId.ToString("D"),
                payload: new JsonObject
                {
                    ["page_ids"] = new JsonArray("cnt_orderwizard"),
                    ["bpf_ids"] = new JsonArray("Order BPF")
                });

            Assert.IsFalse(res.IsError == true);
            Assert.IsNotNull(capturedAdd);
            Assert.IsTrue(capturedAdd!.Components.Any(c => c.Id == pageId));
            Assert.IsTrue(capturedAdd.Components.Any(c => c.Id == bpfId));
        }

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://wu05-test.example.invalid");
            public string ConnectedOrgFriendlyName => "WU05 Test";
            public string ConnectedOrgUniqueName => "wu05test";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test";
        }

        private sealed class SingleResolver(ConnectionBundle connection) : IMcpConnectionResolver
        {
            public string StartupEnvId => connection.EnvId;
            public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
            public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
            public IDisposable BeginInvocation() => new Lease();
            private sealed class Lease : IDisposable { public void Dispose() { } }
        }
    }
}
