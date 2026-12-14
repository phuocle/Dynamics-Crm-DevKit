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
                    publishXmlCalled = pxr.ParameterXml.Contains("<entity>account</entity>", StringComparison.OrdinalIgnoreCase)
                        && pxr.ParameterXml.Contains("<ribbons><ribbon></ribbon></ribbons>", StringComparison.OrdinalIgnoreCase);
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

        [TestMethod]
        public async Task RibbonList_ReadsUnmanagedRibbonDiffsWithoutExportSolution()
        {
            using var fake = new FakeSdkClient();
            var exportCalled = false;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribbondiffs")
                {
                    Assert.IsFalse(qe.Orders.Any(o => string.Equals(o.AttributeName, "difftype", StringComparison.OrdinalIgnoreCase)));
                    return new EntityCollection([
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["entity"] = "account",
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<CustomAction Id=\"ca1\" Location=\"Mscrm.Form.account.MainTab.Save.Controls._children\" Sequence=\"85\" />"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["entity"] = "account",
                            ["difftype"] = new OptionSetValue(3),
                            ["rdx"] = "<LocLabel Id=\"lbl1\"><Titles><Title description=\"Go\" languagecode=\"1033\" /></Titles></LocLabel>"
                        },
                        new Entity("ribbondiffs", Guid.NewGuid())
                        {
                            ["entity"] = "contact",
                            ["difftype"] = new OptionSetValue(0),
                            ["rdx"] = "<HideCustomAction HideActionId=\"hide1\" Location=\"Mscrm.Form.contact.Delete\" />"
                        }
                    ]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is ExportSolutionRequest) exportCalled = true;
                return new OrganizationResponse();
            };

            var tool = new ManageCommandingTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(resource: "ribbon", action: "list");

            var text = string.Join("\n", res.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            Assert.IsFalse(res.IsError == true, text);
            Assert.IsFalse(exportCalled, "ribbon list must not call ExportSolutionRequest when ribbondiffs returns unmanaged entities.");
            StringAssert.Contains(text, "2 entities with ribbon customizations: account (1 buttons), contact (0 buttons).");
        }

        [TestMethod]
        public async Task RibbonUpdate_DryRunWithBlockedContext_DoesNotMutateOrExportSolution()
        {
            using var fake = new FakeSdkClient();
            var solutionMutatedOrExported = false;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "ribbondiffs")
                    return new EntityCollection();
                if (q is FetchExpression fe)
                {
                    if (fe.Query.Contains("entity name='solution'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "devkit_ribbon" }]);
                    if (fe.Query.Contains("logicalname", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("entity", Guid.NewGuid()) { ["logicalname"] = "account" }]);
                    if (fe.Query.Contains("entity name='webresource'", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("webresource", Guid.NewGuid()) { ["name"] = "abiz_/btn.js" }]);
                    if (fe.Query.Contains("systemuserroles", StringComparison.OrdinalIgnoreCase) || fe.Query.Contains("role", StringComparison.OrdinalIgnoreCase))
                        return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is ExportSolutionRequest or RemoveSolutionComponentRequest or AddSolutionComponentRequest or ImportSolutionRequest)
                    solutionMutatedOrExported = true;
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
                return new OrganizationResponse();
            };

            var dryBundle = new ConnectionBundle("default", fake.Client, true, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
            var tool = new ManageCommandingTool(new SingleResolver(dryBundle));

            var rawRes = await tool.InvokeAsync(
                resource: "ribbon",
                action: "update",
                entity_name: "account",
                payload: new JsonObject
                {
                    ["ribbonxml"] = RibbonLayerReader.EmptyRibbonDiffXml
                });

            var rawText = string.Join("\n", rawRes.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            Assert.IsFalse(rawRes.IsError == true, rawText);
            StringAssert.Contains(rawText, "[DryRun]");
            Assert.IsFalse(solutionMutatedOrExported, "Dry-run ribbon update (raw) must never mutate or export devkit_ribbon.");

            var opsRes = await tool.InvokeAsync(
                resource: "ribbon",
                action: "update",
                entity_name: "account",
                payload: new JsonObject
                {
                    ["operations"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["action"] = "add_button",
                            ["surface"] = "form",
                            ["label"] = "Dry Button",
                            ["library"] = "abiz_/btn.js",
                            ["function"] = "Abiz.run",
                            ["enable_library"] = "abiz_/btn.js",
                            ["enable_function"] = "Abiz.canRun"
                        }
                    }
                });

            var opsText = string.Join("\n", opsRes.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            Assert.IsFalse(opsRes.IsError == true, opsText);
            StringAssert.Contains(opsText, "[DryRun]");
            Assert.IsFalse(solutionMutatedOrExported, "Dry-run ribbon update (operations) must never mutate or export devkit_ribbon.");
        }

        [TestMethod]
        public async Task RibbonUpdate_PublishScopeEntity_ConditionalDoubleImport_ReimportsOnceWhenLayerStale()
        {
            using var fake = new FakeSdkClient();
            var importCount = 0;
            var publishXmlCount = 0;

            const string expectedRibbonXml =
                "<RibbonDiffXml><CustomActions><CustomAction Id=\"devkit.account.Test.Form.CustomAction\" Location=\"Mscrm.Form.account.MainTab.Save.Controls._children\" Sequence=\"85\"><CommandUIDefinition><Button Id=\"devkit.account.Test.Form.Button\" Command=\"devkit.account.Test.Form.Command\" LabelText=\"Test\" Sequence=\"85\" /></CommandUIDefinition></CustomAction></CustomActions><Templates><RibbonTemplates Id=\"Mscrm.Templates\" /></Templates><CommandDefinitions><CommandDefinition Id=\"devkit.account.Test.Form.Command\"><EnableRules /><DisplayRules /><Actions><JavaScriptFunction FunctionName=\"Abiz.run\" Library=\"$webresource:abiz_/a.js\" /></Actions></CommandDefinition></CommandDefinitions><RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions><LocLabels /></RibbonDiffXml>";

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    // Simulate stale Dataverse layer after 1st import; synced after 2nd import.
                    if (importCount < 2)
                        return new EntityCollection();

                    if (qe.EntityName == "ribbondiffs")
                        return new EntityCollection([
                            new Entity("ribbondiffs", Guid.NewGuid())
                            {
                                ["difftype"] = new OptionSetValue(0),
                                ["rdx"] = "<CustomAction Id=\"devkit.account.Test.Form.CustomAction\" Location=\"Mscrm.Form.account.MainTab.Save.Controls._children\" Sequence=\"85\" />"
                            }
                        ]);
                    if (qe.EntityName == "ribboncommands")
                        return new EntityCollection([
                            new Entity("ribboncommands", Guid.NewGuid())
                            {
                                ["command"] = "devkit.account.Test.Form.Command",
                                ["commanddefinition"] = "<CommandDefinition Id=\"devkit.account.Test.Form.Command\"><EnableRules /><DisplayRules /><Actions><JavaScriptFunction FunctionName=\"Abiz.run\" Library=\"$webresource:abiz_/a.js\" /></Actions></CommandDefinition>"
                            }
                        ]);
                    return new EntityCollection();
                }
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
                if (req is ImportSolutionRequest)
                {
                    importCount++;
                    // Simulate 0x8004f00e lock on very first attempt to verify busy retry too.
                    if (importCount == 1)
                        throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                            new OrganizationServiceFault { ErrorCode = unchecked((int)0x8004f00e), Message = "Another solution import is running" },
                            "Solution lock");
                    return new ImportSolutionResponse();
                }
                if (req is PublishXmlRequest pxr)
                {
                    Assert.IsTrue(pxr.ParameterXml.Contains("<entity>account</entity>", StringComparison.OrdinalIgnoreCase));
                    Assert.IsTrue(pxr.ParameterXml.Contains("<ribbons><ribbon></ribbon></ribbons>", StringComparison.OrdinalIgnoreCase));
                    publishXmlCount++;
                    return new PublishXmlResponse();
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
                    ["ribbonxml"] = expectedRibbonXml
                });

            var text = string.Join("\n", res.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            Assert.IsFalse(res.IsError == true, text);
            // Attempt 1 threw 0x8004f00e (busy retry), attempt 2 succeeded -> verify saw importCount==2 -> already synced!
            Assert.AreEqual(2, importCount, "Expected busy retry on 0x8004f00e.");
            Assert.AreEqual(1, publishXmlCount);
        }

        [TestMethod]
        public async Task RibbonUpdate_PublishScopeEntity_ReimportsOnceWhenFirstPublishIsStale()
        {
            using var fake = new FakeSdkClient();
            var successfulImports = 0;
            var publishXmlCount = 0;

            const string expectedRibbonXml =
                "<RibbonDiffXml><CustomActions><CustomAction Id=\"devkit.account.Sync.Form.CustomAction\" Location=\"Mscrm.Form.account.MainTab.Save.Controls._children\" Sequence=\"85\" /></CustomActions><Templates><RibbonTemplates Id=\"Mscrm.Templates\" /></Templates><CommandDefinitions /><RuleDefinitions><TabDisplayRules /><DisplayRules /><EnableRules /></RuleDefinitions><LocLabels /></RibbonDiffXml>";

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    if (successfulImports < 2)
                        return new EntityCollection(); // Stale after 1st import
                    if (qe.EntityName == "ribbondiffs")
                        return new EntityCollection([
                            new Entity("ribbondiffs", Guid.NewGuid())
                            {
                                ["difftype"] = new OptionSetValue(0),
                                ["rdx"] = "<CustomAction Id=\"devkit.account.Sync.Form.CustomAction\" Location=\"Mscrm.Form.account.MainTab.Save.Controls._children\" Sequence=\"85\" />"
                            }
                        ]);
                    return new EntityCollection();
                }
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
                if (req is ImportSolutionRequest)
                {
                    successfulImports++;
                    return new ImportSolutionResponse();
                }
                if (req is PublishXmlRequest)
                {
                    publishXmlCount++;
                    return new PublishXmlResponse();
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
                    ["ribbonxml"] = expectedRibbonXml
                });

            var text = string.Join("\n", res.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));
            Assert.IsFalse(res.IsError == true, text);
            Assert.AreEqual(2, successfulImports, "Expected conditional second import when published layer was stale.");
            Assert.AreEqual(2, publishXmlCount, "Expected second PublishXml after conditional re-import.");
            StringAssert.Contains(text, "Re-imported once to sync Dataverse ribbon layer");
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
