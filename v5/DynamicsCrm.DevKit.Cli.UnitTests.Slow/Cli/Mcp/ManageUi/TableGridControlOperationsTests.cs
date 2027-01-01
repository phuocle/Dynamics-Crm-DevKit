#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageUi
{
    [TestClass]
    public sealed class TableGridControlOperationsTests
    {
        [TestMethod]
        public async Task TableGrid_RoundTrip_DetailBindUpdateUnbindUndo_WorksEndToEnd()
        {
            using var fake = new FakeSdkClient();
            Guid? configId = null;
            string? currentXml = null;
            var addedToSolution = false;
            var publishCount = 0;
            var nestedViewId = Guid.NewGuid();
            var entityMetadataId = Guid.NewGuid();

            fake.OnExecute = req =>
            {
                if (req is RetrieveEntityRequest rer)
                {
                    var meta = new EntityMetadata { LogicalName = rer.LogicalName, MetadataId = entityMetadataId };
                    typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, 10542);
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = meta;
                    return resp;
                }
                if (req is AddSolutionComponentRequest addReq)
                {
                    Assert.AreNotEqual(68, addReq.ComponentType, "ComponentType 68 should never be added directly.");
                    Assert.AreEqual(1, addReq.ComponentType);
                    Assert.AreEqual(entityMetadataId, addReq.ComponentId);
                    Assert.IsTrue(addReq.DoNotIncludeSubcomponents);
                    Assert.IsFalse(addReq.AddRequiredComponents);
                    addedToSolution = true;
                    return new AddSolutionComponentResponse();
                }
                if (req is PublishXmlRequest)
                {
                    publishCount++;
                    return new PublishXmlResponse();
                }
                return new OrganizationResponse();
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "customcontroldefaultconfig")
                {
                    Assert.IsFalse(qe.ColumnSet.Columns.Contains("iscustomizable", StringComparer.OrdinalIgnoreCase),
                        "customcontroldefaultconfig does not have an iscustomizable attribute in Dataverse.");
                    if (configId == null)
                        return new EntityCollection();
                    return new EntityCollection([new Entity("customcontroldefaultconfig", configId.Value)
                    {
                        ["primaryentitytypecode"] = 10542,
                        ["controldescriptionxml"] = currentXml,
                        ["ismanaged"] = false
                    }]);
                }
                return new EntityCollection();
            };

            fake.OnCreate = e =>
            {
                Assert.AreEqual("customcontroldefaultconfig", e.LogicalName);
                configId = Guid.NewGuid();
                currentXml = e.GetAttributeValue<string>("controldescriptionxml");
                return configId.Value;
            };

            fake.OnUpdate = e =>
            {
                if (e.LogicalName == "customcontroldefaultconfig")
                    currentXml = e.GetAttributeValue<string>("controldescriptionxml");
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var dryTool = new ManageUiTool(new SingleResolver(CreateBundle(fake, dryRun: true)));

            // 1. Detail when missing
            var detailMissing = await tool.InvokeAsync(resource: "table_grid", action: "detail", entity_name: "abiz_holiday");
            Assert.IsFalse(detailMissing.IsError == true);
            StringAssert.Contains(GetText(detailMissing), "Homepage Grid");

            // 2. Dry-run bind_control
            var dryBind = await dryTool.InvokeAsync(
                resource: "table_grid",
                action: "bind_control",
                entity_name: "abiz_holiday",
                payload: new JsonObject { ["enable_dropdown_color"] = true });
            Assert.IsFalse(dryBind.IsError == true);
            Assert.IsNull(configId);

            // 3. Live bind_control (creates record, associates ComponentType 68, publishes, saves backup)
            var bindRes = await tool.InvokeAsync(
                resource: "table_grid",
                action: "bind_control",
                entity_name: "abiz_holiday",
                solution_name: "AbizSolution",
                payload: new JsonObject
                {
                    ["enable_dropdown_color"] = true,
                    ["enable_editing"] = true,
                    ["grid_customizer_control_full_name"] = "Contoso.HolidayGridCustomizer",
                    ["nested_grid"] = new JsonObject
                    {
                        ["target_entity"] = "abiz_holidaydetail",
                        ["view_id"] = nestedViewId.ToString("D"),
                        ["relationship_name"] = "abiz_holiday_details",
                        ["parent_entity_reference"] = "abiz_holiday_id"
                    }
                });
            Assert.IsTrue(bindRes.IsError != true, GetText(bindRes));
            Assert.IsNotNull(configId);
            Assert.IsTrue(addedToSolution);
            var bindJson = bindRes.StructuredContent!.Value;
            Assert.IsTrue(bindJson.GetProperty("isAddToSolution").GetBoolean());
            Assert.AreEqual("AddSolutionComponentRequest(Entity)", bindJson.GetProperty("addToSolutionMethod").GetString());
            Assert.AreEqual(JsonValueKind.Null, bindJson.GetProperty("solutionWarning").ValueKind);
            Assert.AreEqual(1, publishCount);
            StringAssert.Contains(currentXml, "<data-set name=\"Items\"><columnsDefaultView /></data-set>");
            StringAssert.Contains(currentXml, "<data-set name=\"ChildItems\">");
            Assert.IsFalse(currentXml!.Contains("<ChildItems>", StringComparison.Ordinal));
            StringAssert.Contains(currentXml, "<IsUserView>false</IsUserView>");
            StringAssert.Contains(currentXml, "<EnableViewPicker>false</EnableViewPicker>");
            StringAssert.Contains(currentXml, "<ParentId type=\"Lookup.Simple\">abiz_holiday_id</ParentId>");
            StringAssert.Contains(currentXml, "<EnableDropdownColor type=\"Enum\" static=\"true\">yes</EnableDropdownColor>");
            StringAssert.Contains(currentXml, "<EnableEditing type=\"Enum\" static=\"true\">yes</EnableEditing>");
            StringAssert.Contains(currentXml, "<GridCustomizerControlFullName type=\"SingleLine.Text\" static=\"true\">Contoso.HolidayGridCustomizer</GridCustomizerControlFullName>");
            StringAssert.Contains(currentXml, "<RelationshipName>abiz_holiday_details</RelationshipName>");

            // 4. Detail after bind (verifies data-set:ChildItems round-trips in detail output)
            var detailAfter = await tool.InvokeAsync(resource: "table_grid", action: "detail", entity_name: "abiz_holiday");
            Assert.IsFalse(detailAfter.IsError == true);
            StringAssert.Contains(GetText(detailAfter), "3 custom control binding(s)");
            var detailControls = detailAfter.StructuredContent!.Value.GetProperty("customControls");
            var webDetailParams = detailControls.EnumerateArray().Single(c => c.GetProperty("formFactor").GetInt32() == 2).GetProperty("parameters");
            Assert.IsTrue(webDetailParams.TryGetProperty("data-set:ChildItems", out var detailChildItems));
            StringAssert.Contains(detailChildItems.GetString()!, "<ParentId type=\"Lookup.Simple\">abiz_holiday_id</ParentId>");

            // 5. Update control (merge on Web only, preserving data-set:ChildItems and EnableDropdownColor)
            var updRes = await tool.InvokeAsync(
                resource: "table_grid",
                action: "update_control",
                entity_name: "abiz_holiday",
                payload: new JsonObject
                {
                    ["enable_grouping"] = true,
                    ["form_factors"] = new JsonArray(2)
                });
            Assert.IsFalse(updRes.IsError == true, GetText(updRes));
            StringAssert.Contains(currentXml, "<EnableGrouping type=\"Enum\" static=\"true\">yes</EnableGrouping>");
            StringAssert.Contains(currentXml, "<EnableDropdownColor type=\"Enum\" static=\"true\">yes</EnableDropdownColor>");
            StringAssert.Contains(currentXml, "<GridCustomizerControlFullName type=\"SingleLine.Text\" static=\"true\">Contoso.HolidayGridCustomizer</GridCustomizerControlFullName>");
            StringAssert.Contains(currentXml, "<RelationshipName>abiz_holiday_details</RelationshipName>");
            var webParamsAfterUpdate = System.Xml.Linq.XDocument.Parse(currentXml!).Root!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "2")
                .Element("parameters")!;
            Assert.AreEqual(1, webParamsAfterUpdate.Elements("data-set").Count(ds => (string?)ds.Attribute("name") == "Items"));
            var webChildItemsAfterUpdate = webParamsAfterUpdate.Elements("data-set").Single(ds => (string?)ds.Attribute("name") == "ChildItems");
            Assert.AreEqual("abiz_holiday_id", webChildItemsAfterUpdate.Element("ParentId")!.Value);
            Assert.IsNull(webParamsAfterUpdate.Element("ChildItems"));

            // 5b. Update control WITH new nested_grid replaces data-set:ChildItems cleanly
            var updatedNestedViewId = Guid.NewGuid();
            var updNestedRes = await tool.InvokeAsync(
                resource: "table_grid",
                action: "update_control",
                entity_name: "abiz_holiday",
                payload: new JsonObject
                {
                    ["enable_aggregation"] = true,
                    ["nested_grid"] = new JsonObject
                    {
                        ["target_entity"] = "abiz_document_detail",
                        ["view_id"] = updatedNestedViewId.ToString("D"),
                        ["relationship_name"] = "abiz_document_detail_document_id_abiz_document",
                        ["parent_entity_reference"] = "abiz_document_id"
                    },
                    ["form_factors"] = new JsonArray(2)
                });
            Assert.IsFalse(updNestedRes.IsError == true, GetText(updNestedRes));
            var webParamsAfterNestedUpdate = System.Xml.Linq.XDocument.Parse(currentXml!).Root!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "2")
                .Element("parameters")!;
            Assert.IsNull(webParamsAfterNestedUpdate.Element("ChildItems"));
            var replacedChildItems = webParamsAfterNestedUpdate.Elements("data-set").Single(ds => (string?)ds.Attribute("name") == "ChildItems");
            Assert.AreEqual(updatedNestedViewId.ToString("B").ToUpperInvariant(), replacedChildItems.Element("ViewId")!.Value);
            Assert.AreEqual("abiz_document_detail", replacedChildItems.Element("TargetEntityType")!.Value);
            Assert.AreEqual("false", replacedChildItems.Element("IsUserView")!.Value);
            Assert.AreEqual("false", replacedChildItems.Element("EnableViewPicker")!.Value);
            Assert.AreEqual("abiz_document_detail_document_id_abiz_document", replacedChildItems.Element("RelationshipName")!.Value);
            Assert.AreEqual("Lookup.Simple", replacedChildItems.Element("ParentId")!.Attribute("type")!.Value);
            Assert.AreEqual("abiz_document_id", replacedChildItems.Element("ParentId")!.Value);
            var backupPath = updRes.StructuredContent!.Value.GetProperty("backupPath").GetString()!;
            Assert.IsTrue(File.Exists(backupPath));

            // 6. Partial unbind (Phone=0)
            var partialUnbind = await tool.InvokeAsync(
                resource: "table_grid",
                action: "unbind_control",
                entity_name: "abiz_holiday",
                payload: new JsonObject { ["form_factors"] = new JsonArray(0) });
            Assert.IsFalse(partialUnbind.IsError == true, GetText(partialUnbind));
            Assert.IsFalse(currentXml!.Contains("formFactor=\"0\"", StringComparison.Ordinal));
            Assert.IsTrue(currentXml.Contains("formFactor=\"2\"", StringComparison.Ordinal));

            // 7. Full unbind resets to <controlDescriptions />
            var fullUnbind = await tool.InvokeAsync(
                resource: "table_grid",
                action: "unbind_control",
                entity_name: "abiz_holiday");
            Assert.IsFalse(fullUnbind.IsError == true, GetText(fullUnbind));
            Assert.AreEqual("<controlDescriptions />", currentXml);

            // 8. Undo restores the pre-update_control XML
            var undoRes = await tool.InvokeAsync(
                resource: "table_grid",
                action: "undo",
                payload: new JsonObject { ["backup_path"] = backupPath });
            Assert.IsFalse(undoRes.IsError == true, GetText(undoRes));
            StringAssert.Contains(currentXml, "formFactor=\"0\"");
            StringAssert.Contains(currentXml, "<EnableDropdownColor type=\"Enum\" static=\"true\">yes</EnableDropdownColor>");
            StringAssert.Contains(currentXml, "<GridCustomizerControlFullName type=\"SingleLine.Text\" static=\"true\">Contoso.HolidayGridCustomizer</GridCustomizerControlFullName>");
        }

        [TestMethod]
        public async Task TableGrid_NonCustomizable_ReturnsError()
        {
            using var fake = new FakeSdkClient();
            fake.OnExecute = req =>
            {
                if (req is RetrieveEntityRequest rer)
                {
                    var meta = new EntityMetadata
                    {
                        LogicalName = rer.LogicalName,
                        IsCustomizable = new BooleanManagedProperty(false)
                    };
                    typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, 10542);
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = meta;
                    return resp;
                }
                return new OrganizationResponse();
            };
            fake.OnRetrieveMultiple = q => new EntityCollection([new Entity("customcontroldefaultconfig", Guid.NewGuid())
            {
                ["primaryentitytypecode"] = 10542,
                ["controldescriptionxml"] = "<controlDescriptions />"
            }]);

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "table_grid",
                action: "update_control",
                entity_name: "abiz_holiday",
                payload: new JsonObject { ["enable_dropdown_color"] = true });

            Assert.IsTrue(res.IsError == true);
            StringAssert.Contains(GetText(res), "protected from customization");
        }

        [TestMethod]
        public async Task TableGrid_UpdateControl_WhenEntityAlreadyInSolution_ReportsEntityInSolutionWithoutWarning()
        {
            using var fake = new FakeSdkClient();
            var entityMetadataId = Guid.NewGuid();
            var solutionId = Guid.NewGuid();
            var configId = Guid.NewGuid();
            var currentXml = "<controlDescriptions><controlDescription><customControl id=\"{E7A81278-8635-4d9e-8D4D-59480B391C5B}\"><parameters /></customControl><customControl formFactor=\"2\" name=\"Microsoft.PowerApps.PowerAppsOneGrid\"><parameters><EnableDropdownColor type=\"Enum\" static=\"true\">yes</EnableDropdownColor></parameters></customControl></controlDescription></controlDescriptions>";
            var addSolutionComponentCalled = false;

            fake.OnExecute = req =>
            {
                if (req is RetrieveEntityRequest rer)
                {
                    var meta = new EntityMetadata { LogicalName = rer.LogicalName, MetadataId = entityMetadataId };
                    typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, 10542);
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = meta;
                    return resp;
                }
                if (req is AddSolutionComponentRequest)
                {
                    addSolutionComponentCalled = true;
                    return new AddSolutionComponentResponse();
                }
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                return new OrganizationResponse();
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "customcontroldefaultconfig")
                    {
                        return new EntityCollection([new Entity("customcontroldefaultconfig", configId)
                        {
                            ["primaryentitytypecode"] = 10542,
                            ["controldescriptionxml"] = currentXml,
                            ["ismanaged"] = false
                        }]);
                    }
                    if (qe.EntityName == "solution")
                    {
                        return new EntityCollection([new Entity("solution", solutionId)
                        {
                            ["uniquename"] = "abiz_union_hub",
                            ["ismanaged"] = false
                        }]);
                    }
                    if (qe.EntityName == "solutioncomponent")
                    {
                        return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid())
                        {
                            ["rootcomponentbehavior"] = new OptionSetValue(0)
                        }]);
                    }
                }
                return new EntityCollection();
            };

            fake.OnUpdate = e =>
            {
                if (e.LogicalName == "customcontroldefaultconfig")
                    currentXml = e.GetAttributeValue<string>("controldescriptionxml")!;
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "table_grid",
                action: "update_control",
                entity_name: "abiz_holiday",
                solution_name: "abiz_union_hub",
                payload: new JsonObject
                {
                    ["grid_customizer_control_full_name"] = "abiz_Abiz.UnionHub.GridCellCustomizer",
                    ["form_factors"] = new JsonArray(0, 1, 2),
                    ["publish"] = true
                });

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.IsFalse(addSolutionComponentCalled, "Should not call AddSolutionComponentRequest when Entity is already in solution.");
            var json = res.StructuredContent!.Value;
            Assert.IsTrue(json.GetProperty("isAddToSolution").GetBoolean());
            Assert.AreEqual("entity_in_solution", json.GetProperty("addToSolutionMethod").GetString());
            Assert.AreEqual(JsonValueKind.Null, json.GetProperty("solutionWarning").ValueKind);
        }

        [TestMethod]
        public async Task BindControl_PublishFalse_ReportsPublishedFalse_AndDetailReadsUnpublishedConfig()
        {
            var configId = Guid.NewGuid();
            var publishedXml = "<controlDescriptions />";
            var unpublishedXml = publishedXml;

            using var fake = new FakeSdkClient();
            fake.OnExecute = req =>
            {
                if (req is RetrieveEntityRequest)
                {
                    var meta = new EntityMetadata { LogicalName = "account" };
                    typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, 1);
                    return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = meta } };
                }
                if (req is RetrieveUnpublishedMultipleRequest)
                {
                    return new RetrieveUnpublishedMultipleResponse
                    {
                        Results = new ParameterCollection
                        {
                            ["EntityCollection"] = new EntityCollection([new Entity("customcontroldefaultconfig", configId)
                            {
                                ["primaryentitytypecode"] = 1,
                                ["controldescriptionxml"] = unpublishedXml
                            }])
                        }
                    };
                }
                throw new InvalidOperationException($"Unexpected Execute: {req.RequestName}");
            };
            fake.OnRetrieveMultiple = q => new EntityCollection([new Entity("customcontroldefaultconfig", configId)
            {
                ["primaryentitytypecode"] = 1,
                ["controldescriptionxml"] = publishedXml
            }]);
            fake.OnUpdate = e =>
            {
                if (e.LogicalName == "customcontroldefaultconfig")
                    unpublishedXml = e.GetAttributeValue<string>("controldescriptionxml")!;
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var bindRes = await tool.InvokeAsync(
                resource: "table_grid",
                action: "bind_control",
                entity_name: "account",
                payload: new JsonObject
                {
                    ["custom_control_name"] = PowerAppsGridControlBuilder.PowerAppsOneGridName,
                    ["form_factors"] = new JsonArray(0, 1, 2),
                    ["enable_filtering"] = true,
                    ["publish"] = false
                });

            Assert.IsFalse(bindRes.IsError == true, GetText(bindRes));
            Assert.IsFalse(bindRes.StructuredContent!.Value.GetProperty("published").GetBoolean(),
                "published must be false when payload.publish=false.");

            var detailRes = await tool.InvokeAsync(resource: "table_grid", action: "detail", entity_name: "account");
            Assert.IsFalse(detailRes.IsError == true, GetText(detailRes));
            Assert.AreEqual(3, detailRes.StructuredContent!.Value.GetProperty("customControls").GetArrayLength(),
                "detail must read unpublished customcontroldefaultconfig changes via RetrieveUnpublishedMultipleRequest.");
        }

        private static string GetText(ModelContextProtocol.Protocol.CallToolResult res) =>
            string.Join("\n", res.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(b => b.Text));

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
