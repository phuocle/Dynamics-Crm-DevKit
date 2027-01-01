#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Theme;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool
{
    [TestClass]
    public sealed class Phase3ThemeAndViewEnhancementsTests
    {
        [TestMethod]
        public async Task Theme_ApplyModern_CreatesXmlWebResourceAndBindsSetting()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var wrId = Guid.NewGuid();
            var settingDefId = Guid.NewGuid();
            var orgSettingId = Guid.NewGuid();
            var created = new List<Entity>();
            Entity? persistedOrgSetting = null;
            OrganizationRequest? savedSettingReq = null;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "settingdefinition")
                    {
                        return new EntityCollection([new Entity("settingdefinition", settingDefId)
                        {
                            ["uniquename"] = "CustomThemeDefinition",
                            ["isoverridable"] = true,
                            ["overridablelevel"] = new OptionSetValue(0)
                        }]);
                    }
                    if (qe.EntityName == "organizationsetting" && persistedOrgSetting != null)
                        return new EntityCollection([persistedOrgSetting]);
                }
                return new EntityCollection();
            };
            fake.OnCreate = e => { created.Add(e); return wrId; };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } };
                if (req.RequestName == "SaveSettingValue")
                {
                    savedSettingReq = req;
                    persistedOrgSetting = new Entity("organizationsetting", orgSettingId)
                    {
                        ["settingdefinitionid"] = new EntityReference("settingdefinition", settingDefId),
                        ["value"] = (string)req["Value"]
                    };
                    return new OrganizationResponse();
                }
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                return new OrganizationResponse();
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));

            // Full CustomTheme -> CustomThemeDefinition
            var res = await tool.InvokeAsync(
                resource: "theme",
                action: "apply_modern",
                payload: new JsonObject
                {
                    ["webresource_name"] = "cnt_customtheme",
                    ["font"] = "'Segoe UI', sans-serif",
                    ["colors"] = new JsonObject
                    {
                        ["base_palette_color"] = "#12783F",
                        ["background"] = "#12783F",
                        ["foreground"] = "#FFFFFF"
                    }
                });

            Assert.IsFalse(res.IsError == true);
            Assert.AreEqual(1, created.Count);
            Assert.AreEqual("webresource", created[0].LogicalName);
            Assert.AreEqual(4, ((OptionSetValue)created[0]["webresourcetype"]).Value);
            Assert.IsNotNull(savedSettingReq);
            Assert.AreEqual("CustomThemeDefinition", savedSettingReq!["SettingName"]);
            Assert.AreEqual("cnt_customtheme", savedSettingReq["Value"]);
            Assert.AreEqual("cnt_customtheme", res.StructuredContent!.Value.GetProperty("persistedValue").GetString());
            Assert.AreEqual("SaveSettingValue", res.StructuredContent!.Value.GetProperty("persistenceMethod").GetString());

            // Invalid HEX rejected
            var badHex = await tool.InvokeAsync(
                resource: "theme",
                action: "apply_modern",
                payload: new JsonObject
                {
                    ["webresource_name"] = "cnt_bad",
                    ["colors"] = new JsonObject { ["background"] = "not-a-hex" }
                });
            Assert.IsTrue(badHex.IsError == true);
        }

        [TestMethod]
        public async Task Theme_ApplyModern_WithAppAndSolution_PublishesAppBeforeReadback_AndNeverDuplicatesUnpublishedAppSetting()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var wrId = Guid.NewGuid();
            var settingDefId = Guid.NewGuid();
            var appModuleId = Guid.NewGuid();
            var appSettingId = Guid.NewGuid();
            var solutionId = Guid.NewGuid();
            var publisherId = Guid.NewGuid();
            const int appSettingComponentType = 10042;

            Entity? unpublishedAppSetting = null;
            Entity? publishedAppSetting = null;
            OrganizationRequest? savedSettingReq = null;
            var appSettingCreateCalled = false;
            var addedComponents = new List<(Guid ComponentId, int ComponentType, string Solution)>();
            var publishedXmls = new List<string>();

            fake.OnRetrieve = (entityName, id, _) =>
            {
                if (entityName == "publisher" && id == publisherId)
                {
                    return new Entity("publisher", publisherId)
                    {
                        ["customizationprefix"] = "abiz",
                        ["customizationoptionvalueprefix"] = 10000
                    };
                }
                throw new InvalidOperationException($"Unexpected Retrieve({entityName}, {id})");
            };
            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "solution")
                    {
                        return new EntityCollection([new Entity("solution", solutionId)
                        {
                            ["uniquename"] = "abiz_union_hub",
                            ["friendlyname"] = "Union Hub",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", publisherId)
                        }]);
                    }
                    if (qe.EntityName == "settingdefinition")
                    {
                        return new EntityCollection([new Entity("settingdefinition", settingDefId)
                        {
                            ["uniquename"] = "CustomThemeDefinition",
                            ["isoverridable"] = true,
                            ["overridablelevel"] = new OptionSetValue(0)
                        }]);
                    }
                    if (qe.EntityName == "appmodule")
                    {
                        return new EntityCollection([new Entity("appmodule", appModuleId)
                        {
                            ["uniquename"] = "abiz_union_hub",
                            ["name"] = "Union Hub"
                        }]);
                    }
                    // Standard RetrieveMultiple only returns published appsetting rows (componentstate=0)
                    if (qe.EntityName == "appsetting" && publishedAppSetting != null)
                        return new EntityCollection([publishedAppSetting]);
                    if (qe.EntityName == "solutioncomponentdefinition")
                    {
                        return new EntityCollection([new Entity("solutioncomponentdefinition", Guid.NewGuid())
                        {
                            ["solutioncomponenttype"] = appSettingComponentType,
                            ["primaryentityname"] = "appsetting",
                            ["name"] = "AppSetting"
                        }]);
                    }
                }
                return new EntityCollection();
            };
            fake.OnCreate = e =>
            {
                if (e.LogicalName == "webresource")
                    return wrId;
                if (e.LogicalName == "appsetting")
                {
                    appSettingCreateCalled = true;
                    throw new InvalidOperationException("0x80072013: Duplicate AppSetting should never be created when SaveSettingValue + PublishAppModule succeeds.");
                }
                return Guid.NewGuid();
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } };
                if (req.RequestName == "SaveSettingValue")
                {
                    // Simulate real Dataverse: SaveSettingValue writes an UNPUBLISHED appsetting (invisible until PublishAppModule)
                    savedSettingReq = req;
                    unpublishedAppSetting = new Entity("appsetting", appSettingId)
                    {
                        ["parentappmoduleid"] = new EntityReference("appmodule", appModuleId),
                        ["settingdefinitionid"] = new EntityReference("settingdefinition", settingDefId),
                        ["value"] = (string)req["Value"]
                    };
                    return new OrganizationResponse();
                }
                if (req is AddSolutionComponentRequest addReq)
                {
                    addedComponents.Add((addReq.ComponentId, addReq.ComponentType, addReq.SolutionUniqueName));
                    return new AddSolutionComponentResponse();
                }
                if (req is PublishXmlRequest pubReq)
                {
                    publishedXmls.Add(pubReq.ParameterXml);
                    // Publishing the AppModule promotes unpublished appsetting -> published
                    if (pubReq.ParameterXml.Contains("<appmodule>", StringComparison.OrdinalIgnoreCase) && unpublishedAppSetting != null)
                        publishedAppSetting = unpublishedAppSetting;
                    return new PublishXmlResponse();
                }
                return new OrganizationResponse();
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "theme",
                action: "apply_modern",
                solution_name: "abiz_union_hub",
                payload: new JsonObject
                {
                    ["webresource_name"] = "abiz_/themes/union_hub_orange.xml",
                    ["app_unique_name"] = "abiz_union_hub",
                    ["font"] = "Segoe UI",
                    ["colors"] = new JsonObject
                    {
                        ["base_palette_color"] = "#D9531E",
                        ["background"] = "#C2410C",
                        ["foreground"] = "#FFFFFF"
                    }
                });

            Assert.IsFalse(res.IsError == true);
            Assert.IsFalse(appSettingCreateCalled);
            Assert.IsNotNull(savedSettingReq);
            Assert.AreEqual("CustomThemeDefinition", savedSettingReq!["SettingName"]);
            Assert.AreEqual("abiz_union_hub", savedSettingReq["AppUniqueName"]);
            Assert.AreEqual("abiz_union_hub", savedSettingReq["SolutionUniqueName"]);
            Assert.IsTrue(addedComponents.Any(c => c.ComponentId == wrId && c.ComponentType == 61 && c.Solution == "abiz_union_hub"));
            Assert.IsTrue(addedComponents.Any(c => c.ComponentId == appSettingId && c.ComponentType == appSettingComponentType && c.Solution == "abiz_union_hub"));
            Assert.IsTrue(publishedXmls.Any(x => x.Contains("<webresource>", StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(publishedXmls.Any(x => x.Contains("<appmodule>", StringComparison.OrdinalIgnoreCase) && x.Contains(appModuleId.ToString("D"), StringComparison.OrdinalIgnoreCase)));

            var sc = res.StructuredContent!.Value;
            Assert.AreEqual("SaveSettingValue", sc.GetProperty("persistenceMethod").GetString());
            Assert.AreEqual("abiz_/themes/union_hub_orange.xml", sc.GetProperty("persistedValue").GetString());
            Assert.AreEqual(appSettingId.ToString("D"), sc.GetProperty("settingOverrideId").GetString());
            Assert.IsTrue(sc.GetProperty("appPublished").GetBoolean());
            Assert.IsTrue(sc.GetProperty("settingAddedToSolution").GetBoolean());
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task Theme_ApplyModern_OnlyRetriesAfterPublishingAndNeverDuplicatesAnOverride(bool defer, bool denied)
        {
            using var fake = new FakeSdkClient();
            var wrId = Guid.NewGuid();
            var settingDefId = Guid.NewGuid();
            var appModuleId = Guid.NewGuid();
            var existingUnpublishedId = Guid.NewGuid();
            Entity? publishedAppSetting = null;
            var updatedExisting = false;
            var createCalled = false;
            int saves = 0, publishes = 0, draftReads = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "settingdefinition")
                    {
                        return new EntityCollection([new Entity("settingdefinition", settingDefId)
                        {
                            ["uniquename"] = "CustomThemeDefinition",
                            ["isoverridable"] = true,
                            ["overridablelevel"] = new OptionSetValue(0)
                        }]);
                    }
                    if (qe.EntityName == "appmodule")
                    {
                        return new EntityCollection([new Entity("appmodule", appModuleId)
                        {
                            ["uniquename"] = "abiz_union_hub",
                            ["name"] = "Union Hub"
                        }]);
                    }
                    if (qe.EntityName == "appsetting" && publishedAppSetting != null)
                        return new EntityCollection([publishedAppSetting]);
                }
                return new EntityCollection();
            };
            fake.OnCreate = e =>
            {
                if (e.LogicalName == "webresource")
                    return wrId;
                if (e.LogicalName == "appsetting")
                {
                    createCalled = true;
                    throw new InvalidOperationException("0x80072013");
                }
                return Guid.NewGuid();
            };
            fake.OnUpdate = e =>
            {
                if (e.LogicalName == "appsetting" && e.Id == existingUnpublishedId)
                {
                    updatedExisting = true;
                    publishedAppSetting = new Entity("appsetting", existingUnpublishedId)
                    {
                        ["parentappmoduleid"] = new EntityReference("appmodule", appModuleId),
                        ["settingdefinitionid"] = new EntityReference("settingdefinition", settingDefId),
                        ["value"] = e["value"]
                    };
                }
            };
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } };
                if (req is RetrieveUnpublishedMultipleRequest { Query: QueryExpression { EntityName: "webresource" } })
                    return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
                if (req is RetrieveUnpublishedMultipleRequest { Query: QueryExpression { EntityName: "appsetting" } query })
                {
                    draftReads++;
                    Assert.AreEqual(appModuleId, query.Criteria.Conditions.Single(c => c.AttributeName == "parentappmoduleid").Values.Single());
                    if (denied) throw new UnauthorizedAccessException("Cannot read override");
                    var resp = new RetrieveUnpublishedMultipleResponse();
                    resp.Results["EntityCollection"] = new EntityCollection([new Entity("appsetting", existingUnpublishedId)
                    {
                        ["parentappmoduleid"] = new EntityReference("appmodule", appModuleId),
                        ["settingdefinitionid"] = new EntityReference("settingdefinition", settingDefId),
                        ["value"] = "old_theme.xml"
                    }]);
                    return resp;
                }
                if (req is PublishXmlRequest)
                {
                    publishes++;
                    return new PublishXmlResponse();
                }
                if (req.RequestName == "SaveSettingValue") saves++;
                return new OrganizationResponse();
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "theme",
                action: "apply_modern",
                payload: new JsonObject
                {
                    ["publish"] = !defer,
                    ["webresource_name"] = "abiz_/themes/union_hub_orange.xml",
                    ["app_unique_name"] = "abiz_union_hub",
                    ["font"] = "Segoe UI",
                    ["colors"] = new JsonObject { ["base_palette_color"] = "#D9531E" }
                });

            Assert.AreEqual(denied ? 0 : 1, saves);
            Assert.IsFalse(createCalled);
            if (defer)
            {
                Assert.IsTrue(res.IsError == true);
                Assert.IsFalse(updatedExisting);
                Assert.AreEqual(0, publishes);
                Assert.AreEqual(denied ? 1 : 2, draftReads);
                return;
            }
            Assert.IsFalse(res.IsError == true);
            Assert.AreEqual(3, publishes);
            Assert.IsTrue(updatedExisting);
            Assert.AreEqual("appsetting_update_fallback", res.StructuredContent!.Value.GetProperty("persistenceMethod").GetString());
            Assert.AreEqual("abiz_/themes/union_hub_orange.xml", res.StructuredContent!.Value.GetProperty("persistedValue").GetString());
        }

        [TestMethod]
        public async Task Theme_ApplyModern_WhenSettingReadbackFails_ReturnsErrorInsteadOfFalseSuccess()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var wrId = Guid.NewGuid();
            var settingDefId = Guid.NewGuid();
            var appModuleId = Guid.NewGuid();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "settingdefinition")
                    {
                        return new EntityCollection([new Entity("settingdefinition", settingDefId)
                        {
                            ["uniquename"] = "CustomThemeDefinition",
                            ["isoverridable"] = true,
                            ["overridablelevel"] = new OptionSetValue(0)
                        }]);
                    }
                    if (qe.EntityName == "appmodule")
                    {
                        return new EntityCollection([new Entity("appmodule", appModuleId)
                        {
                            ["uniquename"] = "abiz_union_hub",
                            ["name"] = "Union Hub"
                        }]);
                    }
                }
                // appsetting always returns 0 records (simulates failed persistence)
                return new EntityCollection();
            };
            fake.OnCreate = e => e.LogicalName == "webresource" ? wrId : Guid.NewGuid();
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } };
                if (req is PublishXmlRequest)
                    return new PublishXmlResponse();
                return new OrganizationResponse();
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "theme",
                action: "apply_modern",
                payload: new JsonObject
                {
                    ["webresource_name"] = "abiz_/themes/union_hub_orange.xml",
                    ["app_unique_name"] = "abiz_union_hub",
                    ["font"] = "Segoe UI",
                    ["colors"] = new JsonObject { ["base_palette_color"] = "#D9531E" }
                });

            Assert.IsTrue(res.IsError == true);
            var text = string.Join("\n", res.Content.OfType<TextContentBlock>().Select(b => b.Text));
            StringAssert.Contains(text, "failed readback verification");
        }

        [TestMethod]
        public async Task Theme_ClassicCloneUpdatePublishAndElicitedDelete()
        {
            using var fake = new FakeSdkClient();
            var defaultThemeId = Guid.NewGuid();
            var customThemeId = Guid.NewGuid();
            var published = false;
            var deleted = new List<Guid>();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe && qe.EntityName == "theme")
                {
                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "themeid");
                    if (idCond != null && (Guid)idCond.Values[0] == customThemeId)
                        return new EntityCollection([new Entity("theme", customThemeId) { ["name"] = "Contoso Theme", ["isdefaulttheme"] = false, ["type"] = true }]);
                    return new EntityCollection([new Entity("theme", defaultThemeId) { ["name"] = "CRM Default Theme", ["isdefaulttheme"] = true, ["type"] = false, ["navbarbackgroundcolor"] = "#002050" }]);
                }
                return new EntityCollection();
            };
            fake.OnCreate = _ => customThemeId;
            fake.OnUpdate = _ => { };
            fake.OnDelete = (_, id) => deleted.Add(id);
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } };
                if (req is PublishThemeRequest)
                {
                    published = true;
                    return new PublishThemeResponse();
                }
                return new OrganizationResponse();
            };

            var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), new OkWebApiExecutor(), null);
            var tool = new ManageUiTool(new SingleResolver(bundle));

            // Clone default theme
            var cloneRes = await tool.InvokeAsync(resource: "theme", action: "clone", payload: new JsonObject { ["new_name"] = "Contoso Theme" });
            Assert.IsFalse(cloneRes.IsError == true);

            // Publish custom theme (live)
            var pubRes = await tool.InvokeAsync(resource: "theme", action: "publish", id: customThemeId.ToString("D"));
            Assert.IsFalse(pubRes.IsError == true);
            Assert.IsTrue(published);

            // Delete without elicitation -> blocked (IsError=false, confirmation_unavailable)
            var delNoElicit = await ManageThemeTool.RunAsync(bundle, "delete", customThemeId.ToString("D"), null, null,
                McpPayload.From(null), askUser: null, CancellationToken.None);
            Assert.IsFalse(delNoElicit.IsError == true);
            Assert.AreEqual("confirmation_unavailable", delNoElicit.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsFalse(delNoElicit.StructuredContent!.Value.GetProperty("executed").GetBoolean());
            Assert.AreEqual(0, deleted.Count);

            // Delete system theme (type=false, even if isdefaulttheme=false) -> fast-fails!
            var systemNonDefaultId = Guid.NewGuid();
            var prevRetrieve = fake.OnRetrieveMultiple;
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "theme")
                {
                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "themeid");
                    if (idCond != null && (Guid)idCond.Values[0] == systemNonDefaultId)
                        return new EntityCollection([new Entity("theme", systemNonDefaultId) { ["name"] = "Legacy System Theme", ["isdefaulttheme"] = false, ["type"] = false }]);
                }
                return prevRetrieve!(q);
            };
            var delSystem = await ManageThemeTool.RunAsync(bundle, "delete", systemNonDefaultId.ToString("D"), null, null,
                McpPayload.From(null), askUser: null, CancellationToken.None);
            Assert.IsTrue(delSystem.IsError == true);
            StringAssert.Contains(string.Join("\n", delSystem.Content.OfType<TextContentBlock>().Select(b => b.Text)), "type=System");

            // Delete with accepted elicitation -> writes JSON backup & succeeds
            var themeBackupDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"devkit-theme-del-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(themeBackupDir);
            try
            {
                var delAccepted = await ManageThemeTool.RunAsync(bundle, "delete", customThemeId.ToString("D"), null, null,
                    McpPayload.From(null),
                    (_, _) => Task.FromResult(new ElicitResult
                    {
                        Action = "accept",
                        Content = new Dictionary<string, JsonElement>
                        {
                            ["confirmDeleteTheme"] = JsonSerializer.Deserialize<JsonElement>("true")
                        }
                    }),
                    CancellationToken.None,
                    () => Task.FromResult(themeBackupDir));
                Assert.IsFalse(delAccepted.IsError == true);
                var backupPath = delAccepted.StructuredContent!.Value.GetProperty("backupPath").GetString();
                Assert.IsTrue(!string.IsNullOrWhiteSpace(backupPath) && System.IO.File.Exists(backupPath), $"Expected theme backup at {backupPath}");
                Assert.AreEqual(1, deleted.Count);
            }
            finally
            {
                if (System.IO.Directory.Exists(themeBackupDir)) System.IO.Directory.Delete(themeBackupDir, true);
            }
        }

        [TestMethod]
        public async Task PersonalView_CreateAndElicitedDelete_AndCopyView_WorkCleanly()
        {
            using var fake = new FakeSdkClient();
            var userQueryId = Guid.NewGuid();
            var copiedId = Guid.NewGuid();
            var created = new List<Entity>();
            var deleted = new List<(string LogicalName, Guid Id)>();

            var accountMeta = new EntityMetadata { LogicalName = "account" };
            typeof(EntityMetadata).GetProperty("PrimaryIdAttribute")!.SetValue(accountMeta, "accountid");
            typeof(EntityMetadata).GetProperty("PrimaryNameAttribute")!.SetValue(accountMeta, "name");
            typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(accountMeta, 1);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "userquery")
                {
                    return new EntityCollection([new Entity("userquery", userQueryId)
                    {
                        ["name"] = "My VIP Accounts",
                        ["returnedtypecode"] = "account",
                        ["querytype"] = 0,
                        ["fetchxml"] = "<fetch><entity name='account'><attribute name='name'/></entity></fetch>",
                        ["layoutxml"] = "<grid name='resultset' object='1'><row name='result' id='accountid'><cell name='name' width='150'/></row></grid>"
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnCreate = e =>
            {
                created.Add(e);
                return created.Count == 1 ? userQueryId : copiedId;
            };
            fake.OnDelete = (entity, id) => deleted.Add((entity, id));
            fake.OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = new ParameterCollection { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = accountMeta } },
                PublishXmlRequest => new PublishXmlResponse(),
                _ => new OrganizationResponse()
            };

            var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), new OkWebApiExecutor(), null);
            var tool = new ManageUiTool(new SingleResolver(bundle));

            // 1. Create Personal View
            var createRes = await tool.InvokeAsync(
                resource: "view",
                action: "create",
                entity_name: "account",
                name: "My VIP Accounts",
                payload: new JsonObject { ["is_personal_view"] = true });
            Assert.IsFalse(createRes.IsError == true);
            Assert.AreEqual("userquery", created[0].LogicalName);

            // 2. Copy Personal View (Save As)
            var copyRes = await tool.InvokeAsync(
                resource: "view",
                action: "copy",
                id: userQueryId.ToString("D"),
                payload: new JsonObject { ["new_name"] = "My VIP Accounts Copy", ["is_personal_view"] = true });
            Assert.IsFalse(copyRes.IsError == true);
            Assert.AreEqual("My VIP Accounts Copy", created[1]["name"]);

            // 3. Delete Personal View without elicitation -> blocked (IsError=false, confirmation_unavailable)!
            var delBlocked = await ViewPersonalAndCopyOperations.DeletePersonalViewAsync(
                bundle, userQueryId, McpPayload.From(null), askUser: null, CancellationToken.None);
            Assert.IsFalse(delBlocked.IsError == true);
            Assert.AreEqual("confirmation_unavailable", delBlocked.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.IsFalse(delBlocked.StructuredContent!.Value.GetProperty("executed").GetBoolean());
            Assert.AreEqual(0, deleted.Count);

            // 4. Delete Personal View with accepted elicitation -> writes JSON backup & succeeds!
            var viewBackupDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"devkit-pview-del-{Guid.NewGuid():N}");
            System.IO.Directory.CreateDirectory(viewBackupDir);
            try
            {
                var delOk = await ViewPersonalAndCopyOperations.DeletePersonalViewAsync(
                    bundle, userQueryId, McpPayload.From(null),
                    (_, _) => Task.FromResult(new ElicitResult
                    {
                        Action = "accept",
                        Content = new Dictionary<string, JsonElement>
                        {
                            ["confirmDeletePersonalView"] = JsonSerializer.Deserialize<JsonElement>("true")
                        }
                    }),
                    CancellationToken.None,
                    () => Task.FromResult(viewBackupDir));
                Assert.IsFalse(delOk.IsError == true);
                var backupPath = delOk.StructuredContent!.Value.GetProperty("backupPath").GetString();
                Assert.IsTrue(!string.IsNullOrWhiteSpace(backupPath) && System.IO.File.Exists(backupPath), $"Expected personal view backup at {backupPath}");
                Assert.AreEqual(1, deleted.Count);
                Assert.AreEqual("userquery", deleted[0].LogicalName);
            }
            finally
            {
                if (System.IO.Directory.Exists(viewBackupDir)) System.IO.Directory.Delete(viewBackupDir, true);
            }
        }

        [TestMethod]
        public async Task ManageUi_ViewCreate_WithCellUpdatesJson_AppliesWidthsToSystemAndPersonalViews()
        {
            using var fake = new FakeSdkClient();
            var created = new List<Entity>();

            var idAttr = new AttributeMetadata { LogicalName = "accountid", SchemaName = "AccountId" };
            typeof(AttributeMetadata).GetProperty("AttributeType")!.SetValue(idAttr, AttributeTypeCode.Uniqueidentifier);
            var nameAttr = new StringAttributeMetadata { LogicalName = "name", SchemaName = "Name" };
            typeof(AttributeMetadata).GetProperty("AttributeType")!.SetValue(nameAttr, AttributeTypeCode.String);
            var phoneAttr = new StringAttributeMetadata { LogicalName = "telephone1", SchemaName = "Telephone1" };
            typeof(AttributeMetadata).GetProperty("AttributeType")!.SetValue(phoneAttr, AttributeTypeCode.String);

            var accountMeta = new EntityMetadata { LogicalName = "account" };
            typeof(EntityMetadata).GetProperty("PrimaryIdAttribute")!.SetValue(accountMeta, "accountid");
            typeof(EntityMetadata).GetProperty("PrimaryNameAttribute")!.SetValue(accountMeta, "name");
            typeof(EntityMetadata).GetProperty("ObjectTypeCode")!.SetValue(accountMeta, 1);
            typeof(EntityMetadata).GetProperty("Attributes")!.SetValue(accountMeta, new[] { idAttr, nameAttr, phoneAttr });

            fake.OnCreate = e =>
            {
                created.Add(e);
                return Guid.NewGuid();
            };
            fake.OnExecute = req => req switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = new ParameterCollection { ["EntityMetadata"] = new[] { accountMeta } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = accountMeta } },
                PublishXmlRequest => new PublishXmlResponse(),
                _ => new OrganizationResponse()
            };

            var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), new OkWebApiExecutor(), null);
            var tool = new ManageUiTool(new SingleResolver(bundle));

            const string fetchXml = "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><attribute name='telephone1'/></entity></fetch>";
            JsonArray BuildUpdates() => new(
                new JsonObject { ["cell_name"] = "name", ["set_attributes"] = new JsonObject { ["width"] = "184" } },
                new JsonObject { ["cell_name"] = "telephone1", ["set_attributes"] = new JsonObject { ["width"] = "117" } });

            var sysResult = await tool.InvokeAsync(
                resource: "view",
                action: "create",
                entity_name: "account",
                name: "System View With Widths",
                payload: new JsonObject
                {
                    ["fetchxml"] = fetchXml,
                    ["cell_updates_json"] = BuildUpdates()
                });
            Assert.IsFalse(sysResult.IsError == true, sysResult.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
            Assert.AreEqual("savedquery", created[0].LogicalName);
            var sysLayout = created[0].GetAttributeValue<string>("layoutxml") ?? "";
            StringAssert.Contains(sysLayout, "width=\"184\"");
            StringAssert.Contains(sysLayout, "width=\"117\"");

            var personalResult = await tool.InvokeAsync(
                resource: "view",
                action: "create",
                entity_name: "account",
                name: "Personal View With Widths",
                payload: new JsonObject
                {
                    ["is_personal_view"] = true,
                    ["fetchxml"] = fetchXml,
                    ["cell_updates_json"] = BuildUpdates()
                });
            Assert.IsFalse(personalResult.IsError == true, personalResult.Content.OfType<TextContentBlock>().FirstOrDefault()?.Text);
            Assert.AreEqual("userquery", created[1].LogicalName);
            var personalLayout = created[1].GetAttributeValue<string>("layoutxml") ?? "";
            StringAssert.Contains(personalLayout, "width=\"184\"");
            StringAssert.Contains(personalLayout, "width=\"117\"");
        }

        private sealed class OkWebApiExecutor : DynamicsCrm.DevKit.Shared.Services.IWebApiExecutor
        {
            public string CurrentAccessToken => "";
            public System.Net.Http.HttpResponseMessage ExecuteWebRequest(
                System.Net.Http.HttpMethod method,
                string queryString,
                string? body,
                Dictionary<string, List<string>> customHeaders,
                string? callerId = null,
                CancellationToken cancellationToken = default) =>
                new(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent("""{"ValidationResults":{"Messages":[]}}""", System.Text.Encoding.UTF8, "application/json")
                };

            public Task<System.Net.Http.HttpResponseMessage> ExecuteWebRequestAsync(
                System.Net.Http.HttpMethod method,
                string queryString,
                string? body,
                Dictionary<string, List<string>> customHeaders,
                string? callerId = null,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, callerId, cancellationToken));
        }

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://wu07-test.example.invalid");
            public string ConnectedOrgFriendlyName => "WU07 Test";
            public string ConnectedOrgUniqueName => "wu07test";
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
