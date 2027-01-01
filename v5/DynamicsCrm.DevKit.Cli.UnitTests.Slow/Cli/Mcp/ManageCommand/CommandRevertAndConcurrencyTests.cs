#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageCommand
{
    [TestClass]
    public sealed class CommandRevertAndConcurrencyTests
    {
        [TestMethod]
        [DataRow(null, false)]
        [DataRow(true, false)]
        [DataRow(false, false)]
        [DataRow(true, true)]
        public async Task Revert_ManagedCommand_RemovesFromSolutionAndExecutesRemoveActiveCustomizations(bool? publish, bool fail)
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
                if (req is RetrieveEntityRequest read) return TestMetadata.PublishedTable(read);
                if (req is PublishXmlRequest pxr && pxr.ParameterXml.Contains("<entity>account</entity>"))
                {
                    publishedEntity = true;
                    if (fail) throw new InvalidOperationException("Publish fault");
                    return new PublishXmlResponse();
                }
                return new OrganizationResponse();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "command",
                action: "revert",
                id: cmdId.ToString("D"),
                solution_name: "MySol", payload: publish.HasValue ? new System.Text.Json.Nodes.JsonObject { ["publish"] = publish.Value } : null);

            Assert.AreEqual(fail, res.IsError == true, GetText(res));
            Assert.IsTrue(removedFromSolution);
            Assert.IsTrue(removeActiveCalled);
            Assert.AreEqual(publish != false, publishedEntity);
            Assert.AreEqual(fail ? "reverted_publish_failed" : "reverted", res.StructuredContent!.Value.GetProperty("status").GetString());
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
            fake.OnExecute = req => req is RetrieveEntityRequest read ? TestMetadata.PublishedTable(read) : req is PublishXmlRequest ? new PublishXmlResponse() : new OrganizationResponse();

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

        [TestMethod]
        public async Task Update_ManagedCommand_AddsSolutionComponentBeforeUpdating()
        {
            using var fake = new FakeSdkClient();
            var cmdId = Guid.NewGuid();
            var solId = Guid.NewGuid();
            var pubId = Guid.NewGuid();
            var callOrder = new List<string>();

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
                    if (qe.EntityName == "solutioncomponentdefinition")
                        return new EntityCollection([new Entity("solutioncomponentdefinition", Guid.NewGuid()) { ["solutioncomponenttype"] = 10050, ["primaryentityname"] = "appaction", ["name"] = "App Action" }]);
                }
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("entity name='solution'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("solution", solId)
                        {
                            ["uniquename"] = "MySol",
                            ["friendlyname"] = "MySol",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", pubId)
                        }]);
                    if (fe.Query.Contains("entity name='appaction'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("appaction", cmdId)
                        {
                            ["appactionid"] = cmdId,
                            ["name"] = "Mscrm.Account.ManagedBtn",
                            ["buttonlabeltext"] = "Old",
                            ["contextvalue"] = "account",
                            ["ismanaged"] = true
                        }]);
                }
                return new EntityCollection();
            };
            fake.OnUpdate = _ => callOrder.Add("Update");
            fake.OnExecute = req =>
            {
                if (req is AddSolutionComponentRequest)
                {
                    callOrder.Add("AddSolutionComponent");
                    return new AddSolutionComponentResponse();
                }
                if (req is RetrieveEntityRequest read) return TestMetadata.PublishedTable(read);
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                return new OrganizationResponse();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "command",
                action: "update",
                id: cmdId.ToString("D"),
                solution_name: "MySol",
                payload: new JsonObject { ["label"] = "Updated Managed" });

            Assert.IsFalse(res.IsError == true, GetText(res));
            CollectionAssert.AreEqual(new[] { "AddSolutionComponent", "Update" }, callOrder);
        }

        [TestMethod]
        public async Task Detail_IncludeRules_DegradesGracefullyOnNonAuthError_AndRethrowsOnPrivilegeDenied()
        {
            using var fake = new FakeSdkClient();
            var cmdId = Guid.NewGuid();
            var throwAuthError = false;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("entity name='appactionrule'", StringComparison.OrdinalIgnoreCase))
                    {
                        if (throwAuthError)
                            throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                                new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040220), Message = "Principal user is missing prvReadappactionrule privilege" },
                                "Privilege denied");
                        throw new InvalidOperationException("Simulated intersect query failure on appactionrule.");
                    }
                    if (fe.Query.Contains("entity name='appaction'", StringComparison.OrdinalIgnoreCase))
                    {
                        return new EntityCollection([new Entity("appaction", cmdId)
                        {
                            ["appactionid"] = cmdId,
                            ["name"] = "abiz_rule_fallback",
                            ["uniquename"] = "abiz_rule_fallback",
                            ["buttonlabeltext"] = "Fallback",
                            ["contextvalue"] = "account",
                            ["location"] = new OptionSetValue(1),
                            ["type"] = new OptionSetValue(0),
                            ["onclickeventtype"] = new OptionSetValue(0),
                            ["visibilitytype"] = new OptionSetValue(0),
                            ["origin"] = new OptionSetValue(0),
                            ["sequence"] = 100m
                        }]);
                    }
                }
                return new EntityCollection();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));

            // Non-auth error -> degrades gracefully to empty rules list
            var fallbackRes = await tool.InvokeAsync(
                resource: "command",
                action: "detail",
                id: cmdId.ToString("D"),
                payload: new JsonObject { ["include_rules"] = true });
            Assert.IsFalse(fallbackRes.IsError == true, GetText(fallbackRes));

            // Auth/privilege error (0x80040220) -> must propagate as error
            throwAuthError = true;
            var authRes = await tool.InvokeAsync(
                resource: "command",
                action: "detail",
                id: cmdId.ToString("D"),
                payload: new JsonObject { ["include_rules"] = true });
            Assert.IsTrue(authRes.IsError == true, "PrivilegeDenied error on appactionrule must not be swallowed.");
        }

        [TestMethod]
        public async Task List_RibbonStyle_LoadsLocLabelsFromRibbonLayerReaderWithoutExportSolution()
        {
            using var fake = new FakeSdkClient();
            var exportCalled = false;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribbondiffs")
                {
                    var isManaged = qe.Criteria.Conditions.Any(c => c.AttributeName == "ismanaged" && Equals(c.Values[0], true));
                    if (isManaged)
                    {
                        return new EntityCollection([
                            new Entity("ribbondiffs", Guid.NewGuid())
                            {
                                ["difftype"] = new OptionSetValue(3),
                                ["rdx"] = "<LocLabel Id=\"Mscrm.Form.{!EntityLogicalName}.ManagedBtn.Label\"><Titles><Title description=\"Managed Action\" languagecode=\"1033\" /></Titles></LocLabel>"
                            }
                        ]);
                    }
                    return new EntityCollection([
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["difftype"] = new OptionSetValue(3),
                            ["rdx"] = "<LocLabel Id=\"abiz.account.CustomBtn.Label\"><Titles><Title description=\"Custom Action\" languagecode=\"1033\" /></Titles></LocLabel>"
                        }
                    ]);
                }
                return new EntityCollection();
            };

            byte[] MakeRibbonXmlZip(string xml)
            {
                using var ms = new System.IO.MemoryStream();
                using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                {
                    using var sw = new System.IO.StreamWriter(zip.CreateEntry("RibbonXml.xml").Open());
                    sw.Write(xml);
                }
                return ms.ToArray();
            }

            fake.OnExecute = req =>
            {
                if (req is ExportSolutionRequest)
                {
                    exportCalled = true;
                    return new ExportSolutionResponse();
                }
                if (req is Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesRequest)
                {
                    var resp = new Microsoft.Xrm.Sdk.Messages.RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[] { new Microsoft.Xrm.Sdk.Metadata.EntityMetadata { LogicalName = "account" } };
                    return resp;
                }
                if (req is RetrieveEntityRibbonRequest)
                {
                    var resp = new RetrieveEntityRibbonResponse();
                    resp.Results["CompressedEntityXml"] = MakeRibbonXmlZip(
                        "<RibbonDefinitions><RibbonDefinition><UI><Ribbon><Tabs><Tab Id=\"Mscrm.Form.account.MainTab\"><Groups><Group Id=\"Mscrm.Form.account.MainTab.Save\"><Controls>" +
                        "<Button Id=\"abiz.account.CustomBtn\" Sequence=\"10\" LabelText=\"$LocLabels:abiz.account.CustomBtn.Label\" />" +
                        "<Button Id=\"Mscrm.Form.account.ManagedBtn\" Sequence=\"20\" LabelText=\"$LocLabels:Mscrm.Form.account.ManagedBtn.Label\" SolutionUniqueName=\"System\" />" +
                        "</Controls></Group></Groups></Tab></Tabs></Ribbon></UI></RibbonDefinition></RibbonDefinitions>");
                    return resp;
                }
                return new OrganizationResponse();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "command",
                action: "list",
                entity_name: "account",
                payload: new JsonObject { ["location"] = "form" });

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.IsFalse(exportCalled, "Ribbon-style command list must not call ExportSolutionRequest when ribbondiffs is readable.");
            var commands = res.StructuredContent!.Value.GetProperty("commands");
            Assert.AreEqual(2, commands.GetArrayLength());
            Assert.AreEqual("Custom Action", commands[0].GetProperty("buttonLabel").GetString());
            Assert.AreEqual("Managed Action", commands[1].GetProperty("buttonLabel").GetString());
        }

        [TestMethod]
        public async Task Revert_ManagedCommand_RetriesOnCustomizationLock0x8004f00e()
        {
            using var fake = new FakeSdkClient();
            var cmdId = Guid.NewGuid();
            var revertAttempts = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("entity name='appaction'", StringComparison.OrdinalIgnoreCase))
                {
                    return new EntityCollection([new Entity("appaction", cmdId)
                    {
                        ["appactionid"] = cmdId,
                        ["name"] = "Mscrm.Account.Locked",
                        ["buttonlabeltext"] = "Locked",
                        ["ismanaged"] = true,
                        ["contextvalue"] = "account"
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req.RequestName == "RemoveActiveCustomizations")
                {
                    revertAttempts++;
                    if (revertAttempts == 1)
                        throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = unchecked((int)0x8004f00e), Message = "Customization lock active" },
                            "Busy");
                    return new OrganizationResponse();
                }
                if (req is RetrieveEntityRequest read) return TestMetadata.PublishedTable(read);
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                return new OrganizationResponse();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(resource: "command", action: "revert", id: cmdId.ToString("D"));

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.AreEqual(2, revertAttempts, "Expected RemoveActiveCustomizations to retry once after 0x8004f00e.");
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
