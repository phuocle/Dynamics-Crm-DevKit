#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageView
{
    [TestClass]
    public sealed class ManageViewCustomControlTests
    {
        private const string SampleLayoutXml =
            """<grid name="resultset" object="1" jump="name" select="1" icon="1" preview="1"><row name="result" id="accountid"><cell name="name" width="200" /></row></grid>""";

        [TestMethod]
        public async Task BindUpdateUnbind_PowerAppsOneGrid_WithNestedGrid_WorksEndToEnd()
        {
            using var fake = new FakeSdkClient();
            var viewId = Guid.NewGuid();
            var nestedViewId = Guid.NewGuid();
            var currentLayout = SampleLayoutXml;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                {
                    return new EntityCollection([new Entity("savedquery", viewId)
                    {
                        ["name"] = "Active Accounts",
                        ["returnedtypecode"] = "account",
                        ["layoutxml"] = currentLayout,
                        ["fetchxml"] = "<fetch><entity name='account'><attribute name='name'/></entity></fetch>",
                        ["iscustomizable"] = new BooleanManagedProperty(true)
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = e =>
            {
                if (e.LogicalName == "savedquery" && e.Contains("layoutxml"))
                    currentLayout = (string)e["layoutxml"];
            };
            fake.OnExecute = req => req is PublishXmlRequest ? new PublishXmlResponse() : new OrganizationResponse();

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));

            // 1. Dry-run bind
            var dryTool = new ManageUiTool(new SingleResolver(CreateBundle(fake, dryRun: true)));
            var dryRes = await dryTool.InvokeAsync(
                resource: "view",
                action: "bind_control",
                id: viewId.ToString("D"),
                payload: new JsonObject
                {
                    ["enable_editing"] = true,
                    ["enable_grouping"] = true,
                    ["enable_aggregation"] = true,
                    ["nested_grid"] = new JsonObject
                    {
                        ["target_entity"] = "contact",
                        ["view_id"] = nestedViewId.ToString("D"),
                        ["relationship_name"] = "contact_customer_accounts"
                    }
                });
            Assert.IsFalse(dryRes.IsError == true);
            Assert.AreEqual(SampleLayoutXml, currentLayout); // untouched on dry-run

            // 2. Live bind
            var bindRes = await tool.InvokeAsync(
                resource: "view",
                action: "bind_control",
                id: viewId.ToString("D"),
                payload: new JsonObject
                {
                    ["enable_editing"] = true,
                    ["enable_grouping"] = true,
                    ["nested_grid"] = new JsonObject
                    {
                        ["target_entity"] = "contact",
                        ["view_id"] = nestedViewId.ToString("D"),
                        ["relationship_name"] = "contact_customer_accounts"
                    }
                });
            Assert.IsFalse(bindRes.IsError == true);
            StringAssert.Contains(currentLayout, ViewCustomControlOperations.PowerAppsOneGridName);
            StringAssert.Contains(currentLayout, "<EnableEditing type=\"Enum\" static=\"true\">yes</EnableEditing>");
            StringAssert.Contains(currentLayout, "<RelationshipName>contact_customer_accounts</RelationshipName>");

            // 3. Update control (merge)
            var updRes = await tool.InvokeAsync(
                resource: "view",
                action: "update_control",
                id: viewId.ToString("D"),
                payload: new JsonObject
                {
                    ["enable_jump_bar"] = true,
                    ["form_factors"] = new JsonArray(0)
                });
            Assert.IsFalse(updRes.IsError == true);
            StringAssert.Contains(currentLayout, "<EnableJumpBar type=\"Enum\" static=\"true\">yes</EnableJumpBar>");

            // 4. Unbind control
            var unbindRes = await tool.InvokeAsync(
                resource: "view",
                action: "unbind_control",
                id: viewId.ToString("D"));
            Assert.IsFalse(unbindRes.IsError == true);
            Assert.IsFalse(currentLayout.Contains("controlDescriptions", StringComparison.OrdinalIgnoreCase));
        }

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://wu04-test.example.invalid");
            public string ConnectedOrgFriendlyName => "WU04 Test";
            public string ConnectedOrgUniqueName => "wu04test";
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
