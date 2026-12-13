#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Command;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageCommand
{
    [TestClass]
    public sealed class CommandParameterBuilderTests
    {
        [TestMethod]
        public void ParseAndCompile_CrmAndTypedStaticParameters_WorksForBothRibbonAndModernCommand()
        {
            var json = """
                [
                  "primarycontrol",
                  "SelectedControl",
                  "SelectedControlSelectedItemReferences",
                  {"type": "string", "value": "approve"},
                  {"bool": true},
                  {"int": 42},
                  {"decimal": 12.5}
                ]
                """;

            var (specs, err) = CommandParameterBuilder.ParseJson(json);
            Assert.IsNull(err);
            Assert.IsNotNull(specs);
            Assert.HasCount(7, specs);

            // Classic Ribbon XML
            var xmlElements = CommandParameterBuilder.ToRibbonXmlElements(specs);
            Assert.AreEqual("CrmParameter", xmlElements[0].Name.LocalName);
            Assert.AreEqual("PrimaryControl", xmlElements[0].Attribute("Value")!.Value);
            Assert.AreEqual("SelectedControl", xmlElements[1].Attribute("Value")!.Value);
            Assert.AreEqual("SelectedControlSelectedItemReferences", xmlElements[2].Attribute("Value")!.Value);
            Assert.AreEqual("StringParameter", xmlElements[3].Name.LocalName);
            Assert.AreEqual("approve", xmlElements[3].Attribute("Value")!.Value);
            Assert.AreEqual("BoolParameter", xmlElements[4].Name.LocalName);
            Assert.AreEqual("true", xmlElements[4].Attribute("Value")!.Value);
            Assert.AreEqual("IntParameter", xmlElements[5].Name.LocalName);
            Assert.AreEqual("42", xmlElements[5].Attribute("Value")!.Value);
            Assert.AreEqual("DecimalParameter", xmlElements[6].Name.LocalName);
            Assert.AreEqual("12.5", xmlElements[6].Attribute("Value")!.Value);

            // Modern appaction JSON
            var (modernJson, modernErr) = CommandParameterBuilder.ToModernAppActionJson(specs);
            Assert.IsNull(modernErr);
            Assert.AreEqual(
                "[{\"type\":5,\"value\":null},{\"type\":12,\"value\":null},{\"type\":24,\"value\":null},{\"type\":21,\"value\":\"approve\"},{\"type\":18,\"value\":true},{\"type\":20,\"value\":42},{\"type\":19,\"value\":12.5}]",
                modernJson);
        }

        [TestMethod]
        public void ParseAndCompile_EmptyArray_AndValidationErrors_Work()
        {
            var (empty, errEmpty) = CommandParameterBuilder.ParseJson("[]");
            Assert.IsNull(errEmpty);
            Assert.IsEmpty(empty!);
            Assert.AreEqual(0, CommandParameterBuilder.ToRibbonXmlElements(empty!).Length);
            var (emptyJson, emptyModErr) = CommandParameterBuilder.ToModernAppActionJson(empty!);
            Assert.IsNull(emptyModErr);
            Assert.AreEqual("[]", emptyJson);

            var (_, unknownErr) = CommandParameterBuilder.ParseJson("[\"NotARealParam\"]");
            Assert.IsNotNull(unknownErr);
            StringAssert.Contains(unknownErr, "Unknown CrmParameter");

            var (_, badIntErr) = CommandParameterBuilder.ParseJson("[{\"type\":\"int\",\"value\":\"abc\"}]");
            Assert.IsNotNull(badIntErr);

            // CrmParameter valid in RibbonDiffXml but unsupported in appaction
            var (ribbonOnly, _) = CommandParameterBuilder.ParseJson("[\"CommandProperties\"]");
            var (_, modUnsupported) = CommandParameterBuilder.ToModernAppActionJson(ribbonOnly!);
            Assert.IsNotNull(modUnsupported);
            StringAssert.Contains(modUnsupported, "not supported by Dataverse modern appaction");
        }

        [TestMethod]
        public void RibbonButtonOperations_AddAndUpdate_CustomParametersAndEnableParameters_Work()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieve = (entity, id, cols) => entity switch
            {
                "appmodule" => new Entity("appmodule", id) { ["uniquename"] = "UnionHub", ["name"] = "Union Hub" },
                "webresource" => new Entity("webresource", id) { ["name"] = "abiz_/h.js", ["webresourcetype"] = new OptionSetValue(3) },
                _ => new Entity(entity, id)
            };
            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe && fe.Query.Contains("webresource", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection([new Entity("webresource", Guid.NewGuid()) { ["name"] = "abiz_/h.js" }]);
                return new EntityCollection();
            };

            var btnOps = new RibbonButtonOperations(new RibbonValidation(fake.Client), 1033);
            var doc = XDocument.Parse("<RibbonDiffXml><CustomActions /><Templates><RibbonTemplates Id=\"Mscrm.Templates\" /></Templates><CommandDefinitions /><RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions><LocLabels /></RibbonDiffXml>");

            var addOp = JsonDocument.Parse("""
                {
                  "action": "add_button",
                  "surface": "sub_grid",
                  "label": "Approve",
                  "library": "abiz_/h.js",
                  "function": "Abiz.approve",
                  "parameters": ["PrimaryControl", "SelectedControl", {"type": "string", "value": "approve"}],
                  "enable_library": "abiz_/h.js",
                  "enable_function": "Abiz.canApprove",
                  "enable_parameters": ["PrimaryControl"]
                }
                """).RootElement;

            var (err, _, _) = btnOps.ExecuteAddButton(doc, "abiz_holiday", addOp);
            Assert.IsNull(err);

            var jsFunc = doc.Descendants("JavaScriptFunction").Single();
            Assert.AreEqual(2, jsFunc.Elements("CrmParameter").Count());
            Assert.AreEqual("approve", jsFunc.Element("StringParameter")!.Attribute("Value")!.Value);

            var customRule = doc.Descendants("CustomRule").Single();
            Assert.AreEqual(1, customRule.Elements("CrmParameter").Count());
            Assert.AreEqual("PrimaryControl", customRule.Element("CrmParameter")!.Attribute("Value")!.Value);

            // Update parameters only
            var updOp = JsonDocument.Parse("""
                {
                  "action": "update_button",
                  "label": "Approve",
                  "parameters": [],
                  "enable_parameters": ["SelectedControl", {"bool": true}]
                }
                """).RootElement;

            var (updErr, _, _) = btnOps.ExecuteUpdateButton(doc, "abiz_holiday", updOp);
            Assert.IsNull(updErr);
            Assert.IsEmpty(jsFunc.Elements().ToList());
            Assert.AreEqual("SelectedControl", customRule.Element("CrmParameter")!.Attribute("Value")!.Value);
            Assert.AreEqual("true", customRule.Element("BoolParameter")!.Attribute("Value")!.Value);
        }

        [TestMethod]
        public async Task ManageCommanding_Command_CreateAndUpdateWithCustomJavaScriptParameters_Works()
        {
            using var fake = new FakeSdkClient();
            var appId = Guid.NewGuid();
            var wrId = Guid.NewGuid();
            var cmdId = Guid.NewGuid();
            string? createdParams = null;
            string? updatedParams = null;

            fake.OnRetrieve = (entity, id, cols) => entity switch
            {
                "appmodule" => new Entity("appmodule", id) { ["uniquename"] = "UnionHub", ["name"] = "Union Hub" },
                "webresource" => new Entity("webresource", id) { ["name"] = "abiz_/h.js", ["webresourcetype"] = new OptionSetValue(3) },
                _ => new Entity(entity, id)
            };
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "webresource")
                    return new EntityCollection([new Entity("webresource", wrId) { ["webresourceid"] = wrId, ["name"] = "abiz_/h.js", ["displayname"] = "abiz_/h.js" }]);
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("entity name='appmodule'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("appmodule", appId) { ["appmoduleid"] = appId, ["uniquename"] = "UnionHub", ["name"] = "Union Hub" }]);
                    if (fe.Query.Contains("entity name='webresource'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("webresource", wrId) { ["webresourceid"] = wrId, ["name"] = "abiz_/h.js" }]);
                    if (fe.Query.Contains("entity name='entity'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("entity", Guid.NewGuid()) { ["entityid"] = Guid.NewGuid(), ["logicalname"] = "abiz_holiday" }]);
                    if (fe.Query.Contains("entity name='appaction'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("appaction", cmdId) { ["appactionid"] = cmdId, ["name"] = "abiz.Approve", ["contextvalue"] = "abiz_holiday" }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is RetrieveEntityRequest rer)
                {
                    var resp = new RetrieveEntityResponse();
                    var meta = new EntityMetadata { LogicalName = rer.LogicalName, MetadataId = Guid.NewGuid() };
                    resp.Results["EntityMetadata"] = meta;
                    return resp;
                }
                if (req is RetrieveAllEntitiesRequest)
                {
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[] { new EntityMetadata { LogicalName = "abiz_holiday" } };
                    return resp;
                }
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                return new OrganizationResponse();
            };
            fake.OnCreate = e =>
            {
                createdParams = e.GetAttributeValue<string>("onclickeventjavascriptparameters");
                return cmdId;
            };
            fake.OnUpdate = e =>
            {
                updatedParams = e.GetAttributeValue<string>("onclickeventjavascriptparameters");
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var createRes = await tool.InvokeAsync(
                resource: "command",
                action: "create",
                entity_name: "abiz_holiday",
                payload: new JsonObject
                {
                    ["app_id"] = appId.ToString("D"),
                    ["location"] = "sub_grid",
                    ["label"] = "Approve",
                    ["onclick_type"] = "javascript",
                    ["javascript_webresource"] = "abiz_/h.js",
                    ["javascript_function"] = "Abiz.approve",
                    ["javascript_parameters"] = new JsonArray("PrimaryControl", "SelectedControl", new JsonObject { ["type"] = "string", ["value"] = "approve" })
                });

            Assert.IsFalse(createRes.IsError == true, string.Join("\n", createRes.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text)));
            Assert.AreEqual("[{\"type\":5,\"value\":null},{\"type\":12,\"value\":null},{\"type\":21,\"value\":\"approve\"}]", createdParams);

            var updateRes = await tool.InvokeAsync(
                resource: "command",
                action: "update",
                id: cmdId.ToString("D"),
                payload: new JsonObject
                {
                    ["javascript_parameters"] = new JsonArray("SelectedControlSelectedItemReferences", new JsonObject { ["bool"] = false })
                });

            Assert.IsFalse(updateRes.IsError == true, string.Join("\n", updateRes.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text)));
            Assert.AreEqual("[{\"type\":24,\"value\":null},{\"type\":18,\"value\":false}]", updatedParams);
        }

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
