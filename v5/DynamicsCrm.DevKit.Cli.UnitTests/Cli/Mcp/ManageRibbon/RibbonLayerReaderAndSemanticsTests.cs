#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ribbon;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRibbon
{
    [TestClass]
    public sealed class RibbonLayerReaderAndSemanticsTests
    {
        [TestMethod]
        public void TryReadUnmanagedRibbonDiffXml_AssemblesLayerWithoutOrderingByDiffType()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "ribbondiffs")
                    {
                        Assert.IsFalse(qe.Orders.Any(o => string.Equals(o.AttributeName, "difftype", StringComparison.OrdinalIgnoreCase)),
                            "Must never sort by difftype picklist (0x80040250).");
                        return new EntityCollection([
                            new Entity("ribbondiffs", Guid.NewGuid())
                            {
                                ["difftype"] = new OptionSetValue(0),
                                ["rdx"] = "<CustomAction Id=\"abiz.account.Btn.CustomAction\" Location=\"Mscrm.Form.account.MainTab.Save.Controls._children\" Sequence=\"85\"><CommandUIDefinition><Button Id=\"abiz.account.Btn\" Command=\"abiz.account.Btn.Cmd\" LabelText=\"$LocLabels:abiz.account.Btn.Label\" Sequence=\"85\" /></CommandUIDefinition></CustomAction>"
                            },
                            new Entity("ribbondiffs", Guid.NewGuid())
                            {
                                ["difftype"] = new OptionSetValue(3),
                                ["rdx"] = "<LocLabel Id=\"abiz.account.Btn.Label\"><Titles><Title description=\"Review\" languagecode=\"1033\" /></Titles></LocLabel>"
                            }
                        ]);
                    }
                    if (qe.EntityName == "ribboncommands")
                    {
                        return new EntityCollection([
                            new Entity("ribboncommands", Guid.NewGuid())
                            {
                                ["command"] = "abiz.account.Btn.Cmd",
                                ["commanddefinition"] = "<CommandDefinition Id=\"abiz.account.Btn.Cmd\"><EnableRules /><DisplayRules /><Actions><JavaScriptFunction FunctionName=\"Abiz.review\" Library=\"$webresource:abiz_/review.js\" /></Actions></CommandDefinition>"
                            }
                        ]);
                    }
                    if (qe.EntityName == "ribbonrules")
                    {
                        return new EntityCollection([
                            new Entity("ribbonrules", Guid.NewGuid())
                            {
                                ["ruletype"] = new OptionSetValue(1),
                                ["ruledefinition"] = "<EnableRule Id=\"abiz.account.Btn.Enable\"><CustomRule FunctionName=\"Abiz.canReview\" Library=\"$webresource:abiz_/review.js\" /></EnableRule>"
                            }
                        ]);
                    }
                }
                return new EntityCollection();
            };

            var xml = RibbonLayerReader.TryReadUnmanagedRibbonDiffXml(fake.Client, "account");
            Assert.IsNotNull(xml);
            StringAssert.Contains(xml, "abiz.account.Btn.CustomAction");
            StringAssert.Contains(xml, "abiz.account.Btn.Cmd");
            StringAssert.Contains(xml, "abiz.account.Btn.Enable");
            StringAssert.Contains(xml, "Review");
        }

        [TestMethod]
        public void ReadManagedLabelsAndProvenance_ResolvesEntityTokenAndSkipsSystem()
        {
            using var fake = new FakeSdkClient();
            var msdynSolId = Guid.NewGuid();
            var sysSolId = Guid.NewGuid();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribbondiffs")
                {
                    var isLabel = qe.Criteria.Conditions.Any(c => c.AttributeName == "difftype" && Equals(c.Values[0], 3));
                    if (isLabel)
                    {
                        return new EntityCollection([
                            new Entity("ribbondiffs", Guid.NewGuid())
                            {
                                ["rdx"] = "<LocLabel Id=\"AIBuilder.{!EntityLogicalName}.Label\"><Titles><Title description=\"AI Predict\" languagecode=\"1033\" /></Titles></LocLabel>"
                            }
                        ]);
                    }

                    return new EntityCollection([
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["solutionid"] = sysSolId,
                            ["rdx"] = "<CustomAction Id=\"CA1\"><CommandUIDefinition><Button Id=\"Mscrm.Form.account.Save\" /></CommandUIDefinition></CustomAction>"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["solutionid"] = msdynSolId,
                            ["rdx"] = "<CustomAction Id=\"CA2\"><CommandUIDefinition><Button Id=\"AIBuilder.{!EntityLogicalName}.Btn\" /></CommandUIDefinition></CustomAction>"
                        }
                    ]);
                }
                if (q is QueryExpression sq && sq.EntityName == "solution")
                {
                    return new EntityCollection([
                        new Entity("solution", sysSolId) { ["uniquename"] = "System" },
                        new Entity("solution", msdynSolId) { ["uniquename"] = "msdyn_AIBuilder" }
                    ]);
                }
                return new EntityCollection();
            };

            var labels = RibbonLayerReader.ReadManagedLocLabels(fake.Client, "account");
            Assert.AreEqual("AI Predict", labels["AIBuilder.account.Label"]);

            var prov = RibbonLayerReader.ReadManagedProvenance(fake.Client, "account");
            Assert.IsFalse(prov.ContainsKey("Mscrm.Form.account.Save"));
            Assert.AreEqual("msdyn_AIBuilder", prov["AIBuilder.account.Btn"]);
        }

        [TestMethod]
        public void ValidateRibbonSemantics_DetectsBlockersAndDeprecatedWarnings()
        {
            var badXml = """
                <RibbonDiffXml>
                  <CommandDefinitions>
                    <CommandDefinition Id="Cmd.BadJs">
                      <Actions>
                        <JavaScriptFunction FunctionName="123BadName" Library="$webresource:">
                          <StringParameter Name="bad" Value="x" />
                        </JavaScriptFunction>
                      </Actions>
                    </CommandDefinition>
                    <CommandDefinition Id="Cmd.BadUrl">
                      <Actions>
                        <Url Address="https://">
                          <CrmParameter Value="SelectedControlSelectedItemReferences" />
                        </Url>
                      </Actions>
                    </CommandDefinition>
                    <CommandDefinition Id="Cmd.Dep">
                      <Actions>
                        <JavaScriptFunction FunctionName="Abiz.run" Library="$webresource:abiz_/a.js">
                          <CrmParameter Value="PrimaryEntityTypeCode" />
                        </JavaScriptFunction>
                      </Actions>
                    </CommandDefinition>
                  </CommandDefinitions>
                  <RuleDefinitions>
                    <EnableRules>
                      <EnableRule Id="Rule.Empty" />
                      <EnableRule Id="Rule.BadOr">
                        <OrRule>
                          <Or><CustomRule FunctionName="Abiz.ok" Library="$webresource:abiz_/a.js" Default="notbool" /></Or>
                        </OrRule>
                      </EnableRule>
                    </EnableRules>
                    <DisplayRules />
                  </RuleDefinitions>
                </RibbonDiffXml>
                """;

            var (errors, warnings) = RibbonValidation.ValidateRibbonSemantics(badXml);
            Assert.IsTrue(errors.Any(e => e.Contains("not a valid JavaScript identifier")), string.Join("\n", errors));
            Assert.IsTrue(errors.Any(e => e.Contains("Library names no web resource")));
            Assert.IsTrue(errors.Any(e => e.Contains("cannot have a Name attribute")));
            Assert.IsTrue(errors.Any(e => e.Contains("Url has no Address")));
            Assert.IsTrue(errors.Any(e => e.Contains("must have a Name attribute")));
            Assert.IsTrue(errors.Any(e => e.Contains("not allowed inside <Url>")));
            Assert.IsTrue(errors.Any(e => e.Contains("has no steps")));
            Assert.IsTrue(errors.Any(e => e.Contains("at least 2 <Or> alternatives")));
            Assert.IsTrue(errors.Any(e => e.Contains("Default=\"notbool\" is not true or false")));
            Assert.IsTrue(warnings.Any(w => w.Contains("PrimaryEntityTypeCode is deprecated")));
        }

        [TestMethod]
        public async Task RibbonUpdate_WithPublishScopeEntity_UsesPublishXmlInsteadOfPublishAll()
        {
            using var fake = new FakeSdkClient();
            var publishXmlCalled = false;
            var publishAllCalled = false;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("logicalname", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("entity", Guid.NewGuid()) { ["logicalname"] = "account" }]);
                    if (fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase) || fe.Query.Contains("role", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (req is RetrieveAllEntitiesRequest)
                {
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[] { new Microsoft.Xrm.Sdk.Metadata.EntityMetadata { LogicalName = "account" } };
                    return resp;
                }
                if (req is RetrieveEntityRequest rer)
                {
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = new Microsoft.Xrm.Sdk.Metadata.EntityMetadata { LogicalName = rer.LogicalName };
                    return resp;
                }
                if (req is RetrieveMultipleRequest rmq)
                {
                    return new RetrieveMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                }
                if (req is ImportSolutionRequest)
                    return new ImportSolutionResponse();
                if (req is PublishXmlRequest pxr)
                {
                    publishXmlCalled = pxr.ParameterXml.Contains("<entity>account</entity>", StringComparison.OrdinalIgnoreCase);
                    return new PublishXmlResponse();
                }
                if (req is PublishAllXmlAsyncRequest)
                {
                    publishAllCalled = true;
                    return new PublishAllXmlAsyncResponse { Results = { ["AsyncOperationId"] = Guid.NewGuid() } };
                }
                if (req is RetrieveOrganizationInfoRequest)
                {
                    return new RetrieveOrganizationInfoResponse();
                }
                return new OrganizationResponse();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "ribbon",
                action: "update",
                entity_name: "account",
                payload: new JsonObject
                {
                    ["publish_scope"] = "entity",
                    ["ribbonxml"] = "<RibbonDiffXml><CustomActions /><Templates><RibbonTemplates Id=\"Mscrm.Templates\" /></Templates><CommandDefinitions /><RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions><LocLabels /></RibbonDiffXml>"
                });

            Assert.IsFalse(res.IsError == true, string.Join("\n", res.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text)));
            Assert.IsTrue(publishXmlCalled, "Expected PublishXmlRequest for account.");
            Assert.IsFalse(publishAllCalled, "PublishAllXmlAsyncRequest must not be called when publish_scope='entity'.");
        }

        [TestMethod]
        public void TryReadUnmanagedRibbonLayer_EmptyTables_ReturnsSucceededWithoutSolutionFallback()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = _ => new EntityCollection();

            var (succeeded, xml) = RibbonLayerReader.TryReadUnmanagedRibbonLayer(fake.Client, "abiz_bank");
            Assert.IsTrue(succeeded);
            Assert.AreEqual(RibbonLayerReader.EmptyRibbonDiffXml, xml);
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
