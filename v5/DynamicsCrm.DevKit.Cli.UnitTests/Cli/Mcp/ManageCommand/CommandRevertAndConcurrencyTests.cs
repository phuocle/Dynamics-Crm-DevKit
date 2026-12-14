#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageCommand
{
    [TestClass]
    public sealed class CommandRevertAndConcurrencyTests
    {
        [TestMethod]
        public async Task Revert_ManagedCommand_RemovesFromSolutionAndExecutesRemoveActiveCustomizations()
        {
            using var fake = new FakeSdkClient();
            var cmdId = Guid.NewGuid();
            var solId = Guid.NewGuid();
            var pubId = Guid.NewGuid();
            var removedFromSolution = false;
            var removeActiveCalled = false;
            var publishedEntity = false;

            fake.OnRetrieve = (entity, id, cols) =>
            {
                if (entity == "publisher")
                {
                    return new Entity("publisher", pubId)
                    {
                        ["customizationprefix"] = "abiz",
                        ["customizationoptionvalueprefix"] = 10000
                    };
                }
                return new Entity(entity, id);
            };
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "solution")
                        return new EntityCollection([new Entity("solution", solId)
                        {
                            ["uniquename"] = "MySol",
                            ["friendlyname"] = "MySol",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", pubId)
                        }]);
                    if (qe.EntityName == "solutioncomponent")
                        return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid())]);
                    if (qe.EntityName == "solutioncomponentdefinition")
                        return new EntityCollection([new Entity("solutioncomponentdefinition", Guid.NewGuid()) { ["solutioncomponenttype"] = 10050, ["primaryentityname"] = "appaction", ["name"] = "App Action" }]);
                }
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("entity name='solution'", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([new Entity("solution", solId)
                        {
                            ["uniquename"] = "MySol",
                            ["friendlyname"] = "MySol",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", pubId)
                        }]);
                    }
                    if (fe.Query.Contains("entity name='appaction'", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([new Entity("appaction", cmdId)
                        {
                            ["appactionid"] = cmdId,
                            ["name"] = "Mscrm.Account.Custom",
                            ["buttonlabeltext"] = "Custom",
                            ["ismanaged"] = true,
                            ["contextvalue"] = "account"
                        }]);
                    }
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is RemoveSolutionComponentRequest rsc && rsc.ComponentId == cmdId && rsc.ComponentType == 10050)
                {
                    removedFromSolution = true;
                    return new RemoveSolutionComponentResponse();
                }
                if (req.RequestName == "RemoveActiveCustomizations")
                {
                    Assert.AreEqual("appaction", req["SolutionComponentName"]);
                    Assert.AreEqual(cmdId, req["ComponentId"]);
                    removeActiveCalled = true;
                    return new OrganizationResponse();
                }
                if (req is PublishXmlRequest pxr && pxr.ParameterXml.Contains("<entity>account</entity>"))
                {
                    publishedEntity = true;
                    return new PublishXmlResponse();
                }
                return new OrganizationResponse();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "command",
                action: "revert",
                id: cmdId.ToString("D"),
                solution_name: "MySol");

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.IsTrue(removedFromSolution);
            Assert.IsTrue(removeActiveCalled);
            Assert.IsTrue(publishedEntity);
        }

        [TestMethod]
        public async Task Revert_UnmanagedCommand_ReturnsError()
        {
            using var fake = new FakeSdkClient();
            var cmdId = Guid.NewGuid();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='appaction'", StringComparison.OrdinalIgnoreCase))
                {
                    return new EntityCollection([new Entity("appaction", cmdId)
                    {
                        ["appactionid"] = cmdId,
                        ["name"] = "abiz.Custom",
                        ["ismanaged"] = false
                    }]);
                }
                return new EntityCollection();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(resource: "command", action: "revert", id: cmdId.ToString("D"));

            Assert.IsTrue(res.IsError == true);
            StringAssert.Contains(GetText(res), "unmanaged");
        }

        [TestMethod]
        public async Task Update_WithExpectedVersion_DetectsStaleConcurrencyConflict()
        {
            using var fake = new FakeSdkClient();
            var cmdId = Guid.NewGuid();
            var updated = false;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='appaction'", StringComparison.OrdinalIgnoreCase))
                {
                    return new EntityCollection([new Entity("appaction", cmdId)
                    {
                        ["appactionid"] = cmdId,
                        ["name"] = "abiz.Custom",
                        ["buttonlabeltext"] = "Old",
                        ["contextvalue"] = "account",
                        ["versionnumber"] = 999L
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = e => { updated = true; };
            fake.OnExecute = req => req is PublishXmlRequest ? new PublishXmlResponse() : new OrganizationResponse();

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));

            // Stale version -> conflict error
            var conflict = await tool.InvokeAsync(
                resource: "command",
                action: "update",
                id: cmdId.ToString("D"),
                payload: new JsonObject { ["label"] = "New", ["expected_version"] = "888" });
            Assert.IsTrue(conflict.IsError == true);
            StringAssert.Contains(GetText(conflict), "Concurrency conflict");
            Assert.IsFalse(updated);

            // Matching version -> succeeds
            var ok = await tool.InvokeAsync(
                resource: "command",
                action: "update",
                id: cmdId.ToString("D"),
                payload: new JsonObject { ["label"] = "New", ["expected_version"] = "999" });
            Assert.IsFalse(ok.IsError == true, GetText(ok));
            Assert.IsTrue(updated);
        }

        [TestMethod]
        public async Task Detail_IncludesVersionNumberAndJavaScriptParameters()
        {
            using var fake = new FakeSdkClient();
            var cmdId = Guid.NewGuid();
            const string jsParams = "[{\"type\":12,\"value\":null},{\"type\":21,\"value\":\"approve\"}]";

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='appaction'", StringComparison.OrdinalIgnoreCase))
                {
                    return new EntityCollection([new Entity("appaction", cmdId)
                    {
                        ["appactionid"] = cmdId,
                        ["name"] = "abiz_test_cmd",
                        ["uniquename"] = "abiz_test_cmd",
                        ["buttonlabeltext"] = "Test",
                        ["contextvalue"] = "abiz_bank",
                        ["location"] = new OptionSetValue(1),
                        ["type"] = new OptionSetValue(0),
                        ["onclickeventtype"] = new OptionSetValue(2),
                        ["onclickeventjavascriptfunctionname"] = "Abiz.Test.run",
                        ["onclickeventjavascriptparameters"] = jsParams,
                        ["visibilitytype"] = new OptionSetValue(0),
                        ["origin"] = new OptionSetValue(0),
                        ["sequence"] = 100m,
                        ["versionnumber"] = 2791151L
                    }]);
                }
                return new EntityCollection();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(resource: "command", action: "detail", id: cmdId.ToString("D"));

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.IsNotNull(res.StructuredContent);
            var cmd = res.StructuredContent!.Value.GetProperty("commands")[0];
            Assert.AreEqual("2791151", cmd.GetProperty("versionNumber").GetString());
            Assert.AreEqual(jsParams, cmd.GetProperty("javaScriptParameters").GetString());
        }

        private static string GetText(ModelContextProtocol.Protocol.CallToolResult res) =>
            string.Join("\n", res.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));

        private static ConnectionBundle CreateBundle(FakeSdkClient fake) =>
            new("default", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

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
