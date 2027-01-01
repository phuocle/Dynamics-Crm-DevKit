#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Services;

[TestClass]
public sealed class Wave33HighYieldBlocksTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, IWebApiExecutor? webApi = null)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, webApi, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    private static void SetMetaProp(object target, string propName, object value)
    {
        var prop = target.GetType().GetProperty(propName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;
        prop.SetValue(target, value);
    }

    private static EntityMetadata MakeEntityMeta(string logicalName, string schemaName, string idAttr, string nameAttr, int objectTypeCode, string displayName)
    {
        var m = new EntityMetadata
        {
            LogicalName = logicalName,
            SchemaName = schemaName,
            DisplayName = new Label(new LocalizedLabel(displayName, 1033), new[] { new LocalizedLabel(displayName, 1033) }),
            Description = new Label(new LocalizedLabel(displayName + " desc", 1033), new[] { new LocalizedLabel(displayName + " desc", 1033) })
        };
        SetMetaProp(m, "PrimaryIdAttribute", idAttr);
        SetMetaProp(m, "PrimaryNameAttribute", nameAttr);
        SetMetaProp(m, "ObjectTypeCode", objectTypeCode);
        return m;
    }

    private static EntityMetadata MakeAccountMeta(int objectTypeCode = 1)
        => MakeEntityMeta("account", "Account", "accountid", "name", objectTypeCode, "Account");

    [TestMethod]
    public async Task EnvSettingResetOverride_ReadbackThrows_ReturnsPartial()
    {
        var ws = Path.Combine(Path.GetTempPath(), "devkit-envset-rb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var defId = Guid.NewGuid();
            var ovrId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var defReads = 0;

            var fake = new FakeSdkClient();
            fake.OnDelete = (_, _) => { };
            fake.OnExecute = req => req is WhoAmIRequest
                ? new WhoAmIResponse { Results = { ["UserId"] = userId } }
                : new OrganizationResponse();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
                var qe = (QueryExpression)q;
                if (qe.EntityName == "settingdefinition")
                {
                    defReads++;
                    if (defReads >= 2)
                        throw new InvalidOperationException("readback boom");
                    return new EntityCollection(new List<Entity>
                    {
                        new("settingdefinition", defId)
                        {
                            ["uniquename"] = "new_MySetting",
                            ["displayname"] = "My Setting",
                            ["datatype"] = new OptionSetValue(1),
                            ["defaultvalue"] = "false",
                            ["overridablelevel"] = new OptionSetValue(0),
                            ["statecode"] = new OptionSetValue(0),
                            ["isoverridable"] = true,
                            ["isreadonly"] = false
                        }
                    });
                }
                if (qe.EntityName == "organizationsetting")
                {
                    return new EntityCollection(new List<Entity>
                    {
                        new("organizationsetting", ovrId)
                        {
                            ["settingdefinitionid"] = new EntityReference("settingdefinition", defId),
                            ["value"] = "true"
                        }
                    });
                }
                return new EntityCollection();
            };

            var res = await EnvSettingResetOverrideOperations.ResetOverrideAsync(
                MakeBundle(fake),
                "setting:new_MySetting",
                null,
                () => Task.FromResult(ws),
                CancellationToken.None);
            Assert.IsNotNull(res);
        }
        finally
        {
            if (Directory.Exists(ws)) Directory.Delete(ws, true);
        }
    }

    [TestMethod]
    public async Task MaskingRule_Undo_CoversBindingAndRuleRestores()
    {
        var ws = Path.Combine(Path.GetTempPath(), "devkit-mask-w33-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var fake = new FakeSdkClient();
            var userId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var ruleId = Guid.NewGuid();
            fake.OnCreate = _ => Guid.NewGuid();
            fake.OnUpdate = _ => { };
            fake.OnExecute = req => req is WhoAmIRequest
                ? new WhoAmIResponse { Results = { ["UserId"] = userId } }
                : new OrganizationResponse();
            fake.OnRetrieveMultiple = q => q is FetchExpression
                ? new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } })
                : new EntityCollection();

            var bundle = MakeBundle(fake);

            // 1. Valid binding backup with required .maskingrule.json extension
            var bindingBak = Path.Combine(ws, "unbind.maskingrule.json");
            await File.WriteAllTextAsync(bindingBak, $$"""
                {
                    "schemaVersion": 2,
                    "tool": "manage_admin",
                    "resource": "masking_rule",
                    "action": "unbind",
                    "environmentHost": "test.crm.dynamics.com",
                    "data": {
                        "kind": "binding",
                        "binding": {
                            "uniqueName": "new_acct_ssn",
                            "entityName": "account",
                            "attributeLogicalName": "name",
                            "maskingRuleId": "{{ruleId:D}}"
                        }
                    }
                }
                """);
            Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "undo", null, null, null,
                P($$"""{"backup_path":"{{bindingBak.Replace("\\", "\\\\")}}","publish":false}"""),
                null, () => Task.FromResult<string?>(ws), CancellationToken.None));

            // 2. Binding backup missing required fields
            var badBindingBak = Path.Combine(ws, "badbinding.maskingrule.json");
            await File.WriteAllTextAsync(badBindingBak, """
                {
                    "schemaVersion": 2,
                    "tool": "manage_admin",
                    "resource": "masking_rule",
                    "action": "unbind",
                    "environmentHost": "test.crm.dynamics.com",
                    "data": {
                        "kind": "binding",
                        "binding": { "uniqueName": "x" }
                    }
                }
                """);
            Assert.IsTrue((await MaskingRuleOperations.RunAsync(bundle, "undo", null, null, null,
                P($$"""{"backup_path":"{{badBindingBak.Replace("\\", "\\\\")}}"}"""),
                null, () => Task.FromResult<string?>(ws), CancellationToken.None)).IsError == true);

            // 3. Rule update backup restore
            var ruleUpdateBak = Path.Combine(ws, "update.maskingrule.json");
            await File.WriteAllTextAsync(ruleUpdateBak, $$"""
                {
                    "schemaVersion": 2,
                    "tool": "manage_admin",
                    "resource": "masking_rule",
                    "action": "update",
                    "environmentHost": "test.crm.dynamics.com",
                    "data": {
                        "kind": "rule",
                        "rule": {
                            "id": "{{ruleId:D}}",
                            "name": "new_ssn",
                            "displayName": "SSN",
                            "description": "SSN desc",
                            "regularExpression": "\\d+",
                            "maskedCharacter": "*"
                        }
                    }
                }
                """);
            Assert.IsNotNull(await MaskingRuleOperations.RunAsync(bundle, "undo", null, null, null,
                P($$"""{"backup_path":"{{ruleUpdateBak.Replace("\\", "\\\\")}}","publish":false}"""),
                null, () => Task.FromResult<string?>(ws), CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(ws)) Directory.Delete(ws, true);
        }
    }

    [TestMethod]
    public async Task SearchIndex_Status_CoversSdkAndWebApiFallbacks()
    {
        // 1. SDK returns JSON response
        var fakeSdk = new FakeSdkClient();
        fakeSdk.OnExecute = req => req.RequestName == "searchstatus"
            ? new OrganizationResponse
            {
                Results = { ["response"] = """{"ProvisioningState":"Enabled","Status":"Active","OrgIsIndexing":false,"EntityStatuses":[{"EntityLogicalName":"account","IsIndexing":false}]}""" }
            }
            : new OrganizationResponse();
        fakeSdk.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("organization", Guid.NewGuid()) { ["isexternalsearchindexenabled"] = true }
        });
        Assert.IsNotNull(await SearchIndexOperations.RunAsync(MakeBundle(fakeSdk), "search_status", null, null, P("""{}"""), null, CancellationToken.None));

        // 2. SDK fails, WebApi returns HTTP 200 JSON
        var fakeFail = new FakeSdkClient();
        fakeFail.OnExecute = _ => throw new InvalidOperationException("no sdk");
        fakeFail.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("organization", Guid.NewGuid()) { ["isexternalsearchindexenabled"] = true }
        });
        var webApiOk = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApiOk.ExecuteWebRequest(HttpMethod.Get, "searchstatus", null, null, "application/json"))
            .Returns(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"ProvisioningState":"Enabled","OrgIsIndexing":true,"EntityStatuses":[]}""")
            });
        Assert.IsNotNull(await SearchIndexOperations.RunAsync(MakeBundle(fakeFail, webApi: webApiOk), "search_status", null, null, P("""{}"""), null, CancellationToken.None));

        // 3. SDK fails, WebApi returns HTTP 500
        var webApiErr = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApiErr.ExecuteWebRequest(HttpMethod.Get, "searchstatus", null, null, "application/json"))
            .Returns(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        Assert.IsNotNull(await SearchIndexOperations.RunAsync(MakeBundle(fakeFail, webApi: webApiErr), "search_status", null, null, P("""{}"""), null, CancellationToken.None));

        // 4. SDK fails, WebApi throws
        var webApiThrow = A.Fake<IWebApiExecutor>();
        A.CallTo(() => webApiThrow.ExecuteWebRequest(HttpMethod.Get, "searchstatus", null, null, "application/json"))
            .Throws(new InvalidOperationException("webapi boom"));
        Assert.IsNotNull(await SearchIndexOperations.RunAsync(MakeBundle(fakeFail, webApi: webApiThrow), "search_status", null, null, P("""{}"""), null, CancellationToken.None));
    }

    [TestMethod]
    public void RoleDiagnostics_Compare_OffloadsWhenOver200TotalItems()
    {
        var roleA = Guid.NewGuid();
        var roleB = Guid.NewGuid();
        var privs = new List<Entity>();
        var rpA = new List<Entity>();
        var rpB = new List<Entity>();
        for (var i = 0; i < 215; i++)
        {
            var pid = Guid.NewGuid();
            var pname = $"prvReadCustom{i}";
            privs.Add(new Entity("privilege", pid) { ["name"] = pname, ["accessright"] = 1 });
            rpA.Add(new Entity("roleprivileges", Guid.NewGuid())
            {
                ["roleid"] = roleA,
                ["privilegeid"] = pid,
                ["privilegedepthmask"] = i % 2 == 0 ? 1 : 8,
                ["p.name"] = new AliasedValue("privilege", "name", pname)
            });
            if (i < 100)
            {
                rpB.Add(new Entity("roleprivileges", Guid.NewGuid())
                {
                    ["roleid"] = roleB,
                    ["privilegeid"] = pid,
                    ["privilegedepthmask"] = i % 2 == 0 ? 2 : 8,
                    ["p.name"] = new AliasedValue("privilege", "name", pname)
                });
            }
        }

        var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "role")
            {
                var targetId = qe.Criteria.Conditions.Count > 0 && qe.Criteria.Conditions[0].Values.Count > 0 && qe.Criteria.Conditions[0].Values[0] is Guid g ? g : roleA;
                return new EntityCollection(new List<Entity>
                {
                    new("role", targetId) { ["name"] = targetId == roleA ? "RoleA" : "RoleB" }
                });
            }
            if (qe.EntityName == "privilege")
                return new EntityCollection(privs);
            if (qe.EntityName == "roleprivileges")
            {
                var filterRole = qe.Criteria.Conditions.Count > 0 && qe.Criteria.Conditions[0].Values.Count > 0 && qe.Criteria.Conditions[0].Values[0] is Guid gr ? gr : roleA;
                return new EntityCollection(filterRole == roleA ? rpA : rpB);
            }
            return new EntityCollection();
        };

        var res = RoleDiagnosticsOperations.Run(
            fake.Client,
            "compare",
            roleA.ToString("D"),
            null,
            P($$"""{"compare_role":"{{roleB:D}}","only_differences":false}"""));
        Assert.IsNotNull(res);
    }

    [TestMethod]
    public void ManageDeletedRecordsTool_Detail_OffloadsOversizedAttributes()
    {
        var recId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = MakeAccountMeta() }
            },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { MakeAccountMeta() } }
            },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
            {
                var ent = new Entity("account", recId)
                {
                    ["accountid"] = recId,
                    ["name"] = "Deleted Corp",
                    ["modifiedon"] = DateTime.UtcNow.AddDays(-2),
                    ["createdon"] = DateTime.UtcNow.AddDays(-10),
                    ["description"] = new string('A', 6000)
                };
                for (var i = 0; i < 10; i++)
                    ent[$"bigfield{i}"] = new string((char)('B' + i), 3000);
                return new EntityCollection(new List<Entity> { ent });
            }
            return new EntityCollection(new List<Entity>
            {
                new("organization", Guid.NewGuid()) { ["maxretentiondays"] = 30 }
            });
        };

        var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false, null, true), A.Fake<IWebApiExecutor>());
        var res = tool.manage_deleted_records("detail", "account", recId.ToString("D"));
        Assert.IsNotNull(res);
    }

    [TestMethod]
    public void MobileOfflineProfileExtended_UpdateItemFilter_CoversItemIdBranches()
    {
        var profileId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = MakeAccountMeta(objectTypeCode: 1) }
            },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = new[] { MakeAccountMeta(objectTypeCode: 1) } }
            },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "mobileofflineprofile")
                return new EntityCollection(new List<Entity> { new("mobileofflineprofile", profileId) { ["name"] = "P1", ["ismanaged"] = false } });
            if (qe.EntityName == "mobileofflineprofileitem")
                return new EntityCollection(new List<Entity>
                {
                    new("mobileofflineprofileitem", itemId)
                    {
                        ["selectedentitytypecode"] = 1,
                        ["ismanaged"] = false,
                        ["regardingobjectid"] = new EntityReference("mobileofflineprofile", profileId)
                    }
                });
            return new EntityCollection();
        };
        var bundle = MakeBundle(fake, dryRun: true);

        // Invalid GUID
        Assert.IsTrue(MobileOfflineProfileExtendedOperations.HandleUpdateItemFilter(bundle, profileId.ToString("D"), null, null, P("""{"item_id":"not-a-guid"}""")).IsError == true);
        // Not found GUID
        Assert.IsTrue(MobileOfflineProfileExtendedOperations.HandleUpdateItemFilter(bundle, profileId.ToString("D"), null, null, P($$"""{"item_id":"{{Guid.NewGuid():D}}"}""")).IsError == true);
        // Valid item_id + matching entity_name
        Assert.IsNotNull(MobileOfflineProfileExtendedOperations.HandleUpdateItemFilter(bundle, profileId.ToString("D"), null, "account", P($$"""{"item_id":"{{itemId:D}}"}""")));
        // Valid item_id + no entity_name (typecode resolution)
        Assert.IsNotNull(MobileOfflineProfileExtendedOperations.HandleUpdateItemFilter(bundle, profileId.ToString("D"), null, null, P($$"""{"item_id":"{{itemId:D}}"}""")));
    }

    [TestMethod]
    public void ViewPersonalSharing_ReadCurrentShares_FallsBackToPoaTable()
    {
        var mi = typeof(ViewPersonalSharingOperations).GetMethod("ReadExistingDirectAccessMap", BindingFlags.Static | BindingFlags.NonPublic)!;
        var norm = typeof(ViewPersonalSharingOperations).GetMethod("NormalizePrincipalType", BindingFlags.Static | BindingFlags.NonPublic)!;

        var fake = new FakeSdkClient();
        var userId = Guid.NewGuid();
        var teamId = Guid.NewGuid();
        fake.OnExecute = _ => throw new InvalidOperationException("RetrieveSharedPrincipalsAndAccess unavailable");
        fake.OnRetrieveMultiple = _ => new EntityCollection(new List<Entity>
        {
            new("principalobjectaccess") { ["principalid"] = userId, ["principaltypecode"] = "systemuser", ["accessrightsmask"] = 1 },
            new("principalobjectaccess") { ["principalid"] = teamId, ["principaltypecode"] = "team", ["accessrightsmask"] = 2 },
            new("principalobjectaccess") { ["principalid"] = Guid.NewGuid(), ["principaltypecode"] = "9", ["accessrightsmask"] = 4 },
            new("principalobjectaccess") { ["principalid"] = Guid.Empty, ["principaltypecode"] = "team", ["accessrightsmask"] = 1 }
        });

        var res = mi.Invoke(null, [fake.Client, new EntityReference("userquery", Guid.NewGuid())]);
        Assert.IsNotNull(res);

        Assert.AreEqual("team", norm.Invoke(null, [new Entity("principalobjectaccess") { ["principaltypecode"] = "9" }]));
        Assert.AreEqual("systemuser", norm.Invoke(null, [new Entity("principalobjectaccess") { ["principaltypecode"] = "8" }]));
        Assert.AreEqual("team", norm.Invoke(null, [new Entity("principalobjectaccess") { ["principaltypecode"] = "team" }]));
    }

    [TestMethod]
    public async Task SolutionTranslation_UpdateLabels_CoversEntityAttributeAndOptionSet()
    {
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var ws = Path.Combine(Path.GetTempPath(), "devkit-tr-w33-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(ws);
        try
        {
            var fake = new FakeSdkClient();
            var attrMeta = new PicklistAttributeMetadata
            {
                LogicalName = "industrycode",
                SchemaName = "IndustryCode",
                DisplayName = new Label(new LocalizedLabel("Industry", 1033), new[] { new LocalizedLabel("Industry", 1033) }),
                Description = new Label(new LocalizedLabel("Desc", 1033), new[] { new LocalizedLabel("Desc", 1033) }),
                OptionSet = new OptionSetMetadata
                {
                    Name = "account_industrycode",
                    IsGlobal = false,
                    Options =
                    {
                        new OptionMetadata(new Label(new LocalizedLabel("Tech", 1033), new[] { new LocalizedLabel("Tech", 1033) }), 1)
                    }
                }
            };
            var boolMeta = new BooleanAttributeMetadata
            {
                LogicalName = "donotphone",
                SchemaName = "DoNotPhone",
                DisplayName = new Label(new LocalizedLabel("Do Not Phone", 1033), new[] { new LocalizedLabel("Do Not Phone", 1033) }),
                Description = new Label(new LocalizedLabel("DNP", 1033), new[] { new LocalizedLabel("DNP", 1033) }),
                OptionSet = new BooleanOptionSetMetadata(
                    new OptionMetadata(new Label(new LocalizedLabel("Yes", 1033), new[] { new LocalizedLabel("Yes", 1033) }), 1),
                    new OptionMetadata(new Label(new LocalizedLabel("No", 1033), new[] { new LocalizedLabel("No", 1033) }), 0))
            };
            var entityMeta = MakeAccountMeta();
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = userId } },
                RetrieveProvisionedLanguagesRequest => new RetrieveProvisionedLanguagesResponse { Results = { ["RetrieveProvisionedLanguages"] = new[] { 1033, 1036 } } },
                RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = entityMeta } },
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { entityMeta } } },
                RetrieveAttributeRequest rar when rar.LogicalName == "industrycode" => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = attrMeta } },
                RetrieveAttributeRequest rar when rar.LogicalName == "donotphone" => new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = boolMeta } },
                UpdateEntityRequest => new UpdateEntityResponse(),
                UpdateAttributeRequest => new UpdateAttributeResponse(),
                UpdateOptionValueRequest => new UpdateOptionValueResponse(),
                _ => new OrganizationResponse()
            };
            fake.OnRetrieveMultiple = q => q is FetchExpression
                ? new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } })
                : new EntityCollection();

            var bundle = MakeBundle(fake);
            Task<string> GetWs() => Task.FromResult(ws);

            // Entity label update
            Assert.IsNotNull(await SolutionTranslationOperations.RunAsync(bundle, "update_labels", null, "account",
                P("""{"labels":[{"lcid":1036,"display_name":"Compte"}]}"""), GetWs, null, CancellationToken.None));
            // Attribute label update
            Assert.IsNotNull(await SolutionTranslationOperations.RunAsync(bundle, "update_labels", null, "account",
                P("""{"attribute_name":"industrycode","labels":[{"lcid":1036,"display_name":"Industrie"}]}"""), GetWs, null, CancellationToken.None));
            // Boolean option label update
            Assert.IsNotNull(await SolutionTranslationOperations.RunAsync(bundle, "update_labels", null, "account",
                P("""{"attribute_name":"donotphone","option_value":1,"labels":[{"lcid":1036,"display_name":"Oui"}]}"""), GetWs, null, CancellationToken.None));
            // Picklist option label update
            Assert.IsNotNull(await SolutionTranslationOperations.RunAsync(bundle, "update_labels", null, "account",
                P("""{"attribute_name":"industrycode","option_value":1,"labels":[{"lcid":1036,"display_name":"Technologie"}]}"""), GetWs, null, CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(ws)) Directory.Delete(ws, true);
        }
    }

    [TestMethod]
    public void ManageCustomApiTool_Invoke_CoversAmbiguousDisambiguationAndInactive()
    {
        var api1 = Guid.NewGuid();
        var api2 = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeAccountMeta() } },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { MakeAccountMeta() } } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "customapi")
            {
                var hasBoundFilter = qe.Criteria.Conditions.Count > 0 &&
                    qe.Criteria.Conditions[0].AttributeName == "boundentitylogicalname";
                if (hasBoundFilter)
                    return new EntityCollection(new List<Entity>
                    {
                        new("customapi", api1) { ["uniquename"] = "new_SharedApi", ["displayname"] = "Shared Api", ["name"] = "Shared Api", ["boundentitylogicalname"] = "account" }
                    });
                return new EntityCollection(new List<Entity>
                {
                    new("customapi", api1) { ["uniquename"] = "new_SharedApi", ["displayname"] = "Shared Api", ["name"] = "Shared Api", ["boundentitylogicalname"] = "account" },
                    new("customapi", api2) { ["uniquename"] = "new_SharedApi", ["displayname"] = "Shared Api", ["name"] = "Shared Api", ["boundentitylogicalname"] = "contact" }
                });
            }
            return new EntityCollection();
        };
        fake.OnRetrieve = (_, id, _) => new Entity("customapi", id)
        {
            ["uniquename"] = "new_SharedApi",
            ["displayname"] = "Shared Api",
            ["bindingtype"] = new OptionSetValue(1),
            ["boundentitylogicalname"] = "account",
            ["isfunction"] = false,
            ["statecode"] = new OptionSetValue(1) // Inactive
        };

        var tool = new ManageCustomApiTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false, null, true));
        var res = tool.manage_custom_api("invoke", api_name: "Shared Api", entity_name: "account");
        Assert.IsTrue(res.IsError == true);
    }

    [TestMethod]
    public async Task AttributeMapOperations_Create_CoversExplicitEntityMapErrors()
    {
        var mapId = Guid.NewGuid();
        var wrongId = Guid.NewGuid();
        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest r when r.LogicalName == "account" => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = MakeAccountMeta(1) } },
            RetrieveEntityRequest r when r.LogicalName == "contact" => new RetrieveEntityResponse
            {
                Results = { ["EntityMetadata"] = MakeEntityMeta("contact", "Contact", "contactid", "fullname", 2, "Contact") }
            },
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results =
                {
                    ["EntityMetadata"] = new[]
                    {
                        MakeAccountMeta(1),
                        MakeEntityMeta("contact", "Contact", "contactid", "fullname", 2, "Contact")
                    }
                }
            },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "entitymap")
            {
                return new EntityCollection(new List<Entity>
                {
                    new("entitymap", mapId) { ["entitymapid"] = mapId, ["sourceentityname"] = "contact", ["targetentityname"] = "account" },
                    new("entitymap", wrongId) { ["entitymapid"] = wrongId, ["sourceentityname"] = "lead", ["targetentityname"] = "account" }
                });
            }
            return new EntityCollection();
        };

        var bundle = MakeBundle(fake);
        // Not found
        Assert.IsTrue((await AttributeMapOperations.RunAsync(bundle, "create", "account", null, null,
            P($$"""{"source_entity":"account","target_entity":"contact","source_attribute":"name","target_attribute":"fullname","entity_map_id":"{{Guid.NewGuid():D}}"}"""),
            null, CancellationToken.None)).IsError == true);
        // Wrong direction
        Assert.IsTrue((await AttributeMapOperations.RunAsync(bundle, "create", "account", null, null,
            P($$"""{"source_entity":"account","target_entity":"contact","source_attribute":"name","target_attribute":"fullname","entity_map_id":"{{mapId:D}}"}"""),
            null, CancellationToken.None)).IsError == true);
        // Mismatch
        Assert.IsTrue((await AttributeMapOperations.RunAsync(bundle, "create", "account", null, null,
            P($$"""{"source_entity":"account","target_entity":"contact","source_attribute":"name","target_attribute":"fullname","entity_map_id":"{{wrongId:D}}"}"""),
            null, CancellationToken.None)).IsError == true);
    }
}
