#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.View;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageView
{
    /// <summary>
    /// Step 6A — DEVKIT-VIEWS-001 (#views) unit tests covering L281.1, L282.1, L282.2, and L509.1.
    /// </summary>
    [TestClass]
    [DoNotParallelize]
    public sealed class ManageViewToolTests_Step6A
    {
        private const string SampleAccountFetch =
            "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><attribute name='telephone1'/></entity></fetch>";

        private const string SampleAccountLayout =
            "<grid name='resultset' object='1' jump='name' select='1' icon='1' preview='1'><row name='result' id='accountid'><cell name='name' width='300'/><cell name='telephone1' width='100'/></row></grid>";

        private IDisposable _cwdScope = null!;
        private string _tempDir = null!;

        [TestInitialize]
        public void Setup()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "devkit-view-step6a-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _cwdScope = WorkspaceFolderHelper.OverrideCurrentDirectory(_tempDir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            _cwdScope?.Dispose();
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        // ══════════════════════════════════════════════════════════════════
        // L281.1 — System view querytype: create restrictions & update lookup
        // ══════════════════════════════════════════════════════════════════

        [TestMethod]
        [DataRow("1", "AdvancedFind")]
        [DataRow("2", "Associated")]
        [DataRow("4", "QuickFind")]
        [DataRow("64", "Lookup")]
        [DataRow("advanced_find", "AdvancedFind")]
        [DataRow("associated", "Associated")]
        [DataRow("quick_find", "QuickFind")]
        [DataRow("lookup", "Lookup")]
        public async Task L281_1_Create_NonPublicQueryType_BlockedWithZeroWrites(string queryType, string expectedLabel)
        {
            using var fake = new FakeSdkClient();
            var writes = 0;
            fake.OnCreate = _ => { writes++; return Guid.NewGuid(); };
            fake.OnUpdate = _ => writes++;
            fake.OnExecute = req =>
            {
                if (req is CreateRequest or UpdateRequest or PublishXmlRequest) writes++;
                return HandleMetadataExecute(req);
            };

            var tool = CreateViewTool(fake);
            var result = await tool.manage_view(
                null!,
                action: "create",
                entity_name: "account",
                view_name: $"Blocked {expectedLabel} View",
                fetchxml: SampleAccountFetch,
                query_type: queryType);

            Assert.IsTrue(result.IsError == true, GetText(result));
            StringAssert.Contains(GetText(result), expectedLabel);
            StringAssert.Contains(GetText(result), "action='update'");
            Assert.AreEqual(0, writes, "Creating non-Public system view must perform 0 writes.");
        }

        [TestMethod]
        public async Task L281_1_Create_DefaultOrPublicQueryType_Succeeds()
        {
            using var fake = new FakeSdkClient();
            var createdViews = new List<Entity>();
            fake.OnCreate = e =>
            {
                createdViews.Add(e);
                return Guid.NewGuid();
            };
            fake.OnExecute = HandleMetadataExecute;

            var tool = CreateViewTool(fake);

            var defaultRes = await tool.manage_view(
                null!,
                action: "create",
                entity_name: "account",
                view_name: "Public Default View",
                fetchxml: SampleAccountFetch);
            Assert.IsFalse(defaultRes.IsError == true, GetText(defaultRes));

            var explicitPublicRes = await tool.manage_view(
                null!,
                action: "create",
                entity_name: "account",
                view_name: "Public Explicit View",
                fetchxml: SampleAccountFetch,
                query_type: "0");
            Assert.IsFalse(explicitPublicRes.IsError == true, GetText(explicitPublicRes));

            Assert.AreEqual(2, createdViews.Count);
            Assert.AreEqual(0, createdViews[0].GetAttributeValue<int>("querytype"));
            Assert.AreEqual(0, createdViews[1].GetAttributeValue<int>("querytype"));
        }

        [TestMethod]
        public async Task L281_1_Update_ByEntityAndQueryType2_WithThreeActiveAssociatedViews_RejectsAmbiguityWithZeroWrites()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var writes = 0;
            var assoc1 = MakeSystemView(Guid.NewGuid(), "Account Associated View", "account", queryType: 2);
            var assoc2 = MakeSystemView(Guid.NewGuid(), "Child Accounts Associated View", "account", queryType: 2);
            var assoc3 = MakeSystemView(Guid.NewGuid(), "Partner Accounts Associated View", "account", queryType: 2);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                    return new EntityCollection([assoc1, assoc2, assoc3]);
                return new EntityCollection();
            };
            fake.OnUpdate = _ => writes++;
            fake.OnExecute = req =>
            {
                if (req is UpdateRequest or PublishXmlRequest) writes++;
                return HandleMetadataExecute(req);
            };

            var tool = CreateViewTool(fake);
            var result = await tool.manage_view(
                null!,
                action: "update",
                entity_name: "account",
                fetchxml: SampleAccountFetch,
                query_type: "2");

            Assert.IsTrue(result.IsError == true, GetText(result));
            StringAssert.Contains(GetText(result), "Ambiguous");
            StringAssert.Contains(GetText(result), "3 Associated views");
            StringAssert.Contains(GetText(result), "id");
            Assert.AreEqual(0, writes, "Ambiguous querytype lookup must perform 0 writes.");

            var details = result.StructuredContent!.Value.GetProperty("details");
            Assert.AreEqual("ambiguous", details.GetProperty("status").GetString());
            Assert.AreEqual(3, details.GetProperty("totalCount").GetInt32());
            Assert.AreEqual(3, details.GetProperty("views").GetArrayLength());
        }

        [TestMethod]
        [DataRow(1, "AdvancedFind")]
        [DataRow(2, "Associated")]
        [DataRow(4, "QuickFind")]
        [DataRow(64, "Lookup")]
        public async Task L281_1_Update_ByExactId_SupportsAllSystemQueryTypes(int queryType, string expectedTypeName)
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var viewId = Guid.NewGuid();
            var isQuickFind = queryType == 4;
            var initialFetch = isQuickFind
                ? "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/></filter></entity></fetch>"
                : SampleAccountFetch;
            var updatedFetch = isQuickFind
                ? "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><attribute name='telephone1'/><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/><condition attribute='telephone1' operator='like' value='{0}'/></filter></entity></fetch>"
                : "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><attribute name='telephone1'/><attribute name='emailaddress1'/></entity></fetch>";

            var view = MakeSystemView(viewId, $"Account {expectedTypeName} View", "account", queryType, initialFetch, SampleAccountLayout);
            Entity? written = null;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                    return new EntityCollection([view]);
                return new EntityCollection();
            };
            fake.OnUpdate = e => written = e;
            fake.OnExecute = HandleMetadataExecute;

            var tool = CreateViewTool(fake);
            var result = await tool.manage_view(
                null!,
                action: "update",
                entity_name: "account",
                view_id: viewId.ToString("D"),
                fetchxml: updatedFetch);

            Assert.IsFalse(result.IsError == true, GetText(result));
            Assert.IsNotNull(written);
            Assert.AreEqual("savedquery", written!.LogicalName);
            Assert.AreEqual(viewId, written.Id);
            var structured = result.StructuredContent!.Value;
            Assert.AreEqual(queryType, structured.GetProperty("queryType").GetInt32());
            Assert.AreEqual(expectedTypeName, structured.GetProperty("queryTypeName").GetString());
        }

        [TestMethod]
        public async Task L281_1_Update_ById_WithMismatchedEntityName_ReturnsErrorWithZeroWrites()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var writes = 0;
            var contactViewId = Guid.NewGuid();
            var contactView = MakeSystemView(contactViewId, "Contact Associated View", "contact", queryType: 2);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                    return new EntityCollection([contactView]);
                return new EntityCollection();
            };
            fake.OnUpdate = _ => writes++;
            fake.OnExecute = req =>
            {
                if (req is UpdateRequest or PublishXmlRequest) writes++;
                return HandleMetadataExecute(req);
            };

            var tool = CreateViewTool(fake);
            var result = await tool.manage_view(
                null!,
                action: "update",
                entity_name: "account",
                view_id: contactViewId.ToString("D"),
                fetchxml: SampleAccountFetch);

            Assert.IsTrue(result.IsError == true, GetText(result));
            StringAssert.Contains(GetText(result), "belongs to table 'contact', not 'account'");
            Assert.AreEqual(0, writes, "Mismatched returnedtypecode must perform 0 writes.");
        }

        [TestMethod]
        public async Task L281_1_Update_ByUniqueEntityAndQueryType_Succeeds()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var lookupViewId = Guid.NewGuid();
            var lookupView = MakeSystemView(lookupViewId, "Account Lookup View", "account", queryType: 64);
            Entity? written = null;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                    return new EntityCollection([lookupView]);
                return new EntityCollection();
            };
            fake.OnUpdate = e => written = e;
            fake.OnExecute = HandleMetadataExecute;

            var tool = CreateViewTool(fake);
            var result = await tool.manage_view(
                null!,
                action: "update",
                entity_name: "account",
                fetchxml: SampleAccountFetch,
                query_type: "lookup");

            Assert.IsFalse(result.IsError == true, GetText(result));
            Assert.IsNotNull(written);
            Assert.AreEqual(lookupViewId, written!.Id);
            Assert.AreEqual(64, result.StructuredContent!.Value.GetProperty("queryType").GetInt32());
        }

        // ══════════════════════════════════════════════════════════════════
        // L282.1 — Personal view set_state + block custom controls on userquery
        // ══════════════════════════════════════════════════════════════════

        [TestMethod]
        public void L282_1_SetState_PersonalView_ActiveInactiveAndAllStatus_ReadsBackAndDoesNotPublish()
        {
            using var fake = new FakeSdkClient();
            var viewId = Guid.NewGuid();
            var stateCode = 0;
            var statusCode = 1;
            var updateRequests = new List<UpdateRequest>();
            var publishCount = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "userquery")
                {
                    return new EntityCollection([new Entity("userquery", viewId)
                    {
                        ["userqueryid"] = viewId,
                        ["name"] = "My Active Accounts",
                        ["returnedtypecode"] = "account",
                        ["querytype"] = 0,
                        ["statecode"] = new OptionSetValue(stateCode),
                        ["statuscode"] = new OptionSetValue(statusCode)
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is UpdateRequest ur)
                {
                    updateRequests.Add(ur);
                    Assert.AreEqual("userquery", ur.Target.LogicalName, "Personal view set_state must target userquery, never savedquery.");
                    stateCode = ur.Target.GetAttributeValue<OptionSetValue>("statecode").Value;
                    statusCode = ur.Target.GetAttributeValue<OptionSetValue>("statuscode").Value;
                    return new UpdateResponse();
                }
                if (req is PublishXmlRequest)
                {
                    publishCount++;
                    return new PublishXmlResponse();
                }
                return HandleMetadataExecute(req);
            };

            var bundle = CreateBundle(fake);

            // 1. Active -> Inactive
            var deactivate = ViewPersonalAndCopyOperations.SetPersonalViewState(
                bundle, viewId, "account",
                McpPayload.From(new JsonObject { ["state"] = "inactive", ["is_personal_view"] = true }),
                solutionName: null);
            Assert.IsFalse(deactivate.IsError == true, GetText(deactivate));
            Assert.AreEqual(1, stateCode);
            Assert.AreEqual(2, statusCode);
            var decJson = deactivate.StructuredContent!.Value;
            Assert.AreEqual("state_changed", decJson.GetProperty("status").GetString());
            Assert.AreEqual("personal", decJson.GetProperty("source").GetString());
            Assert.AreEqual(1, decJson.GetProperty("stateCode").GetInt32());
            Assert.AreEqual(2, decJson.GetProperty("statusCode").GetInt32());
            Assert.IsFalse(decJson.GetProperty("isActive").GetBoolean());
            Assert.IsFalse(decJson.GetProperty("published").GetBoolean());

            // 2. Inactive -> Active (statuscode=1)
            var activate = ViewPersonalAndCopyOperations.SetPersonalViewState(
                bundle, viewId, "account",
                McpPayload.From(new JsonObject { ["state"] = "active", ["scope"] = "personal" }),
                solutionName: null);
            Assert.IsFalse(activate.IsError == true, GetText(activate));
            Assert.AreEqual(0, stateCode);
            Assert.AreEqual(1, statusCode);
            Assert.IsTrue(activate.StructuredContent!.Value.GetProperty("isActive").GetBoolean());

            // 3. Active with statuscode=3 (All)
            var setAll = ViewPersonalAndCopyOperations.SetPersonalViewState(
                bundle, viewId, "account",
                McpPayload.From(new JsonObject { ["state"] = "active", ["status_code"] = 3 }),
                solutionName: null);
            Assert.IsFalse(setAll.IsError == true, GetText(setAll));
            Assert.AreEqual(0, stateCode);
            Assert.AreEqual(3, statusCode);
            Assert.AreEqual(3, setAll.StructuredContent!.Value.GetProperty("statusCode").GetInt32());

            Assert.AreEqual(3, updateRequests.Count);
            Assert.AreEqual(0, publishCount, "Personal view set_state must never publish.");
        }

        [TestMethod]
        public void L282_1_SetState_PersonalView_DryRun_PerformsZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var viewId = Guid.NewGuid();
            var writes = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "userquery")
                {
                    return new EntityCollection([new Entity("userquery", viewId)
                    {
                        ["userqueryid"] = viewId,
                        ["name"] = "My DryRun View",
                        ["returnedtypecode"] = "account",
                        ["statecode"] = new OptionSetValue(0),
                        ["statuscode"] = new OptionSetValue(1)
                    }]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is UpdateRequest) writes++;
                return HandleMetadataExecute(req);
            };

            var dryBundle = CreateBundle(fake, dryRun: true);
            var res = ViewPersonalAndCopyOperations.SetPersonalViewState(
                dryBundle, viewId, "account",
                McpPayload.From(new JsonObject { ["state"] = "inactive" }),
                solutionName: null);

            Assert.IsFalse(res.IsError == true, GetText(res));
            StringAssert.Contains(GetText(res), "[DryRun]");
            Assert.AreEqual("not_executed", res.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(0, writes, "Dry-run personal view set_state must perform 0 writes.");
        }

        [TestMethod]
        [DataRow("bind_control")]
        [DataRow("update_control")]
        [DataRow("unbind_control")]
        public async Task L282_1_CustomControlActions_BlockedOnPersonalView_ByFlagOrUserQueryId_WithZeroWrites(string action)
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var personalViewId = Guid.NewGuid();
            var writes = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "userquery")
                {
                    return new EntityCollection([new Entity("userquery", personalViewId)
                    {
                        ["userqueryid"] = personalViewId,
                        ["name"] = "My Personal View",
                        ["returnedtypecode"] = "account"
                    }]);
                }
                return new EntityCollection(); // savedquery returns empty
            };
            fake.OnUpdate = _ => writes++;
            fake.OnExecute = req =>
            {
                if (req is UpdateRequest or PublishXmlRequest) writes++;
                return HandleMetadataExecute(req);
            };

            var bundle = CreateBundle(fake);

            // Case A: Explicit is_personal_view=true
            var flagRes = await ViewCustomControlOperations.RunAsync(
                bundle, action, personalViewId, "account", null,
                McpPayload.From(new JsonObject { ["is_personal_view"] = true }),
                solutionName: null,
                () => Task.FromResult(_tempDir),
                CancellationToken.None);
            Assert.IsTrue(flagRes.IsError == true, GetText(flagRes));
            StringAssert.Contains(GetText(flagRes), "Personal Views (userquery)");

            // Case B: Explicit scope='personal'
            var scopeRes = await ViewCustomControlOperations.RunAsync(
                bundle, action, personalViewId, "account", null,
                McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                solutionName: null,
                () => Task.FromResult(_tempDir),
                CancellationToken.None);
            Assert.IsTrue(scopeRes.IsError == true, GetText(scopeRes));
            StringAssert.Contains(GetText(scopeRes), "Personal Views (userquery)");

            // Case C: userqueryid passed as id without is_personal_view flag
            var idRes = await ViewCustomControlOperations.RunAsync(
                bundle, action, personalViewId, null, null,
                McpPayload.From(new JsonObject()),
                solutionName: null,
                () => Task.FromResult(_tempDir),
                CancellationToken.None);
            Assert.IsTrue(idRes.IsError == true, GetText(idRes));
            StringAssert.Contains(GetText(idRes), "Personal View (userquery)");
            StringAssert.Contains(GetText(idRes), "userqueryid");

            Assert.AreEqual(0, writes, $"{action} on personal view must perform 0 writes.");
        }

        // ══════════════════════════════════════════════════════════════════
        // L282.2 — Personal view list_shares & share_batch
        // ══════════════════════════════════════════════════════════════════

        [TestMethod]
        public void L282_2_ListShares_ReturnsUsersAndTeams_Pagination_Empty_AndBlocksSystemView_WithZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var viewId = Guid.NewGuid();
            var systemViewId = Guid.NewGuid();
            var u1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var u2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
            var t1 = Guid.Parse("33333333-3333-3333-3333-333333333333");
            var writes = 0;

            var poaRows = new List<Entity>
            {
                new Entity("principalobjectaccess", Guid.NewGuid())
                {
                    ["objectid"] = viewId,
                    ["principalid"] = u1,
                    ["principaltypecode"] = "systemuser",
                    ["accessrightsmask"] = (int)AccessRights.ReadAccess,
                    ["inheritedaccessrightsmask"] = 0
                },
                new Entity("principalobjectaccess", Guid.NewGuid())
                {
                    ["objectid"] = viewId,
                    ["principalid"] = u2,
                    ["principaltypecode"] = "systemuser",
                    ["accessrightsmask"] = (int)(AccessRights.ReadAccess | AccessRights.WriteAccess),
                    ["inheritedaccessrightsmask"] = (int)AccessRights.ReadAccess
                },
                new Entity("principalobjectaccess", Guid.NewGuid())
                {
                    ["objectid"] = viewId,
                    ["principalid"] = t1,
                    ["principaltypecode"] = "team",
                    ["accessrightsmask"] = (int)AccessRights.ReadAccess,
                    ["inheritedaccessrightsmask"] = 0
                }
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is not QueryExpression qe) return new EntityCollection();
                if (qe.EntityName == "userquery")
                {
                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "userqueryid");
                    if (idCond != null && idCond.Values.Contains(viewId))
                    {
                        return new EntityCollection([new Entity("userquery", viewId)
                        {
                            ["userqueryid"] = viewId,
                            ["name"] = "Shared Personal View",
                            ["returnedtypecode"] = "account"
                        }]);
                    }
                    return new EntityCollection();
                }
                if (qe.EntityName == "savedquery")
                {
                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "savedqueryid");
                    if (idCond != null && idCond.Values.Contains(systemViewId))
                    {
                        return new EntityCollection([new Entity("savedquery", systemViewId)
                        {
                            ["savedqueryid"] = systemViewId,
                            ["name"] = "Active Accounts"
                        }]);
                    }
                    return new EntityCollection();
                }
                if (qe.EntityName == "principalobjectaccess")
                    return new EntityCollection(poaRows);
                if (qe.EntityName == "systemuser")
                {
                    var pid = (Guid)qe.Criteria.Conditions.First(c => c.AttributeName == "systemuserid").Values[0];
                    if (pid == u1) return new EntityCollection([new Entity("systemuser", u1) { ["fullname"] = "Alice User" }]);
                    if (pid == u2) return new EntityCollection([new Entity("systemuser", u2) { ["fullname"] = "Bob User" }]);
                    return new EntityCollection();
                }
                if (qe.EntityName == "team")
                {
                    var pid = (Guid)qe.Criteria.Conditions.First(c => c.AttributeName == "teamid").Values[0];
                    if (pid == t1) return new EntityCollection([new Entity("team", t1) { ["name"] = "Sales Team" }]);
                    return new EntityCollection();
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is GrantAccessRequest or ModifyAccessRequest or RevokeAccessRequest or UpdateRequest) writes++;
                return HandleMetadataExecute(req);
            };

            var bundle = CreateBundle(fake);

            // 1. Page 1 (max_records=2) -> 2 of 3, hasMore=true
            var page1 = ViewPersonalSharingOperations.ListShares(
                bundle, viewId, "account",
                McpPayload.From(new JsonObject { ["max_records"] = 2, ["page"] = 1 }));
            Assert.IsFalse(page1.IsError == true, GetText(page1));
            var p1Json = page1.StructuredContent!.Value;
            Assert.AreEqual(3, p1Json.GetProperty("totalCount").GetInt32());
            Assert.AreEqual(2, p1Json.GetProperty("userCount").GetInt32());
            Assert.AreEqual(1, p1Json.GetProperty("teamCount").GetInt32());
            Assert.AreEqual(2, p1Json.GetProperty("returnedCount").GetInt32());
            Assert.IsTrue(p1Json.GetProperty("hasMore").GetBoolean());
            StringAssert.Contains(p1Json.GetProperty("directVsEffectiveNote").GetString()!, "Direct shares");

            // 2. Page 2 (max_records=2) -> 1 of 3 (team), hasMore=false
            var page2 = ViewPersonalSharingOperations.ListShares(
                bundle, viewId, "account",
                McpPayload.From(new JsonObject { ["max_records"] = 2, ["page"] = 2 }));
            Assert.IsFalse(page2.IsError == true, GetText(page2));
            var p2Json = page2.StructuredContent!.Value;
            Assert.AreEqual(1, p2Json.GetProperty("returnedCount").GetInt32());
            Assert.IsFalse(p2Json.GetProperty("hasMore").GetBoolean());
            var teamEntry = p2Json.GetProperty("shares")[0];
            Assert.AreEqual("team", teamEntry.GetProperty("principalType").GetString());
            Assert.AreEqual("Sales Team", teamEntry.GetProperty("principalName").GetString());

            // 3. Empty share list handled gracefully
            poaRows.Clear();
            var emptyRes = ViewPersonalSharingOperations.ListShares(bundle, viewId, "account", McpPayload.From(null));
            Assert.IsFalse(emptyRes.IsError == true, GetText(emptyRes));
            Assert.AreEqual(0, emptyRes.StructuredContent!.Value.GetProperty("totalCount").GetInt32());
            Assert.AreEqual(0, emptyRes.StructuredContent!.Value.GetProperty("shares").GetArrayLength());

            // 4. Blocks savedquery (system view)
            var sysRes = ViewPersonalSharingOperations.ListShares(bundle, systemViewId, null, McpPayload.From(null));
            Assert.IsTrue(sysRes.IsError == true, GetText(sysRes));
            StringAssert.Contains(GetText(sysRes), "System View (savedquery)");

            Assert.AreEqual(0, writes, "list_shares is read-only and must perform 0 writes.");
        }

        [TestMethod]
        public void L282_2_ShareBatch_DeduplicatesU1U1T1_AndReportsPerPrincipalResultsAndErrors()
        {
            using var fake = new FakeSdkClient();
            var v1 = Guid.NewGuid();
            var u1 = Guid.Parse("aaaaaaaa-1111-1111-1111-111111111111");
            var t1 = Guid.Parse("bbbbbbbb-2222-2222-2222-222222222222");
            var uDenied = Guid.Parse("cccccccc-3333-3333-3333-333333333333");
            var grantCalls = new List<GrantAccessRequest>();
            var modifyCalls = new List<ModifyAccessRequest>();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is not QueryExpression qe) return new EntityCollection();
                if (qe.EntityName == "userquery")
                {
                    return new EntityCollection([new Entity("userquery", v1)
                    {
                        ["userqueryid"] = v1,
                        ["name"] = "Pipeline Personal View",
                        ["returnedtypecode"] = "account",
                        ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid())
                    }]);
                }
                if (qe.EntityName == "systemuser")
                {
                    var pid = (Guid)qe.Criteria.Conditions.First(c => c.AttributeName == "systemuserid").Values[0];
                    if (pid == u1) return new EntityCollection([new Entity("systemuser", u1) { ["fullname"] = "User One" }]);
                    if (pid == uDenied) return new EntityCollection([new Entity("systemuser", uDenied) { ["fullname"] = "Denied User" }]);
                    return new EntityCollection();
                }
                if (qe.EntityName == "team")
                {
                    var pid = (Guid)qe.Criteria.Conditions.First(c => c.AttributeName == "teamid").Values[0];
                    if (pid == t1) return new EntityCollection([new Entity("team", t1) { ["name"] = "Team One" }]);
                    return new EntityCollection();
                }
                return new EntityCollection();
            };

            fake.OnExecute = req =>
            {
                if (req is RetrieveSharedPrincipalsAndAccessRequest)
                {
                    return new RetrieveSharedPrincipalsAndAccessResponse
                    {
                        Results = new ParameterCollection
                        {
                            ["PrincipalAccesses"] = new[]
                            {
                                new PrincipalAccess
                                {
                                    Principal = new EntityReference("team", t1),
                                    AccessMask = AccessRights.ReadAccess
                                }
                            }
                        }
                    };
                }
                if (req is GrantAccessRequest grant)
                {
                    if (grant.PrincipalAccess.Principal.Id == uDenied)
                        throw new FaultException("Caller lacks prvShareUserQuery privilege for this principal.");
                    grantCalls.Add(grant);
                    return new GrantAccessResponse();
                }
                if (req is ModifyAccessRequest modify)
                {
                    modifyCalls.Add(modify);
                    return new ModifyAccessResponse();
                }
                return HandleMetadataExecute(req);
            };

            var bundle = CreateBundle(fake);

            // Part 1: Exact spec case — userquery=V1, recipients=[U1, U1, T1] -> 2 unique principals (U1 granted, T1 modified)
            var dedupPayload = McpPayload.From(new JsonObject
            {
                ["recipients"] = new JsonArray(
                    new JsonObject { ["user_id"] = u1.ToString("D"), ["access_rights"] = "read" },
                    new JsonObject { ["user_id"] = u1.ToString("D"), ["access_rights"] = "write" },
                    new JsonObject { ["team_id"] = t1.ToString("D"), ["access_rights"] = "read,write" })
            });

            var dedupRes = ViewPersonalSharingOperations.ShareBatch(bundle, v1, "account", dedupPayload);
            Assert.IsFalse(dedupRes.IsError == true, GetText(dedupRes));
            var json = dedupRes.StructuredContent!.Value;
            Assert.AreEqual(3, json.GetProperty("inputCount").GetInt32());
            Assert.AreEqual(2, json.GetProperty("uniquePrincipalCount").GetInt32());
            Assert.AreEqual(1, json.GetProperty("duplicatesMergedCount").GetInt32());
            Assert.AreEqual(1, json.GetProperty("grantedCount").GetInt32());
            Assert.AreEqual(1, json.GetProperty("modifiedCount").GetInt32());
            Assert.AreEqual(0, json.GetProperty("failedCount").GetInt32());

            Assert.AreEqual(1, grantCalls.Count, "U1 should be granted exactly once after deduplication.");
            Assert.AreEqual(AccessRights.ReadAccess | AccessRights.WriteAccess, grantCalls[0].PrincipalAccess.AccessMask);
            Assert.AreEqual(1, modifyCalls.Count, "T1 already had ReadAccess so it should use ModifyAccessRequest.");
            Assert.AreEqual(AccessRights.ReadAccess | AccessRights.WriteAccess, modifyCalls[0].PrincipalAccess.AccessMask);

            // Part 2: Partial failure — one principal fails permission check while U1 still succeeds
            grantCalls.Clear();
            var partialPayload = McpPayload.From(new JsonObject
            {
                ["recipients"] = new JsonArray(
                    new JsonObject { ["user_id"] = u1.ToString("D"), ["access_rights"] = "read" },
                    new JsonObject { ["user_id"] = uDenied.ToString("D"), ["access_rights"] = "read" })
            });

            var partialRes = ViewPersonalSharingOperations.ShareBatch(bundle, v1, "account", partialPayload);
            StringAssert.StartsWith(GetText(partialRes), "[Partial]");
            var pJson = partialRes.StructuredContent!.Value;
            Assert.AreEqual("partial", pJson.GetProperty("status").GetString());
            Assert.AreEqual(1, pJson.GetProperty("grantedCount").GetInt32());
            Assert.AreEqual(1, pJson.GetProperty("failedCount").GetInt32());

            var results = pJson.GetProperty("results").EnumerateArray().ToList();
            Assert.AreEqual("granted", results.Single(r => r.GetProperty("principalId").GetString() == u1.ToString("D")).GetProperty("status").GetString());
            var deniedEntry = results.Single(r => r.GetProperty("principalId").GetString() == uDenied.ToString("D"));
            Assert.AreEqual("error", deniedEntry.GetProperty("status").GetString());
            StringAssert.Contains(deniedEntry.GetProperty("error").GetString()!, "prvShareUserQuery");
        }

        [TestMethod]
        public void L282_2_ShareBatch_DryRunWithUserIdsAndTeamIds_PerformsZeroWrites()
        {
            using var fake = new FakeSdkClient();
            var v1 = Guid.NewGuid();
            var u1 = Guid.NewGuid();
            var t1 = Guid.NewGuid();
            var writes = 0;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is not QueryExpression qe) return new EntityCollection();
                if (qe.EntityName == "userquery")
                    return new EntityCollection([new Entity("userquery", v1) { ["userqueryid"] = v1, ["name"] = "DryRun Shared", ["returnedtypecode"] = "account" }]);
                if (qe.EntityName == "systemuser")
                    return new EntityCollection([new Entity("systemuser", u1) { ["fullname"] = "Dry User" }]);
                if (qe.EntityName == "team")
                    return new EntityCollection([new Entity("team", t1) { ["name"] = "Dry Team" }]);
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is RetrieveSharedPrincipalsAndAccessRequest)
                    return new RetrieveSharedPrincipalsAndAccessResponse { Results = new ParameterCollection { ["PrincipalAccesses"] = Array.Empty<PrincipalAccess>() } };
                if (req is GrantAccessRequest or ModifyAccessRequest)
                    writes++;
                return HandleMetadataExecute(req);
            };

            var dryBundle = CreateBundle(fake, dryRun: true);
            var payload = McpPayload.From(new JsonObject
            {
                ["user_ids"] = new JsonArray(u1.ToString("D"), u1.ToString("D")),
                ["team_ids"] = new JsonArray(t1.ToString("D")),
                ["access_rights"] = "read"
            });

            var res = ViewPersonalSharingOperations.ShareBatch(dryBundle, v1, "account", payload);
            Assert.IsFalse(res.IsError == true, GetText(res));
            StringAssert.Contains(GetText(res), "[DryRun]");
            Assert.AreEqual(2, res.StructuredContent!.Value.GetProperty("uniquePrincipalCount").GetInt32());
            Assert.AreEqual(1, res.StructuredContent!.Value.GetProperty("duplicatesMergedCount").GetInt32());
            Assert.AreEqual(0, writes, "Dry-run share_batch must perform 0 writes.");
        }

        // ══════════════════════════════════════════════════════════════════
        // L509.1 — Quick Find view (querytype=4) LayoutXML + FetchXML update
        // ══════════════════════════════════════════════════════════════════

        [TestMethod]
        public async Task L509_1_QuickFind_UpdateLayoutXmlAndFetchXml_PreservesFindColumnsAndUpdatesDisplay()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var qfViewId = Guid.NewGuid();
            const string currentQfFetch =
                "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><filter type='and'><condition attribute='statecode' operator='eq' value='0'/></filter><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/><condition attribute='accountnumber' operator='like' value='{0}'/></filter></entity></fetch>";
            const string newQfFetch =
                "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><attribute name='telephone1'/><attribute name='emailaddress1'/><filter type='and'><condition attribute='statecode' operator='eq' value='0'/></filter><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/><condition attribute='accountnumber' operator='like' value='{0}'/><condition attribute='telephone1' operator='like' value='{0}'/></filter></entity></fetch>";
            const string newQfLayout =
                "<grid name='resultset' object='1' jump='name' select='1' icon='1' preview='1'><row name='result' id='accountid'><cell name='name' width='300'/><cell name='telephone1' width='120'/><cell name='emailaddress1' width='200'/></row></grid>";

            var qfView = MakeSystemView(qfViewId, "Quick Find Active Accounts", "account", queryType: 4, currentQfFetch, SampleAccountLayout);
            Entity? written = null;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                    return new EntityCollection([qfView]);
                return new EntityCollection();
            };
            fake.OnUpdate = e => written = e;
            fake.OnExecute = HandleMetadataExecute;

            var tool = CreateViewTool(fake);
            var res = await tool.manage_view(
                null!,
                action: "update",
                entity_name: "account",
                view_id: qfViewId.ToString("D"),
                fetchxml: newQfFetch,
                layoutxml: newQfLayout);

            Assert.IsFalse(res.IsError == true, GetText(res));
            Assert.IsNotNull(written);
            StringAssert.Contains(written!.GetAttributeValue<string>("layoutxml"), "emailaddress1");
            StringAssert.Contains(written.GetAttributeValue<string>("fetchxml"), "isquickfindfields=\"1\"");

            var qfCols = res.StructuredContent!.Value.GetProperty("quickFindColumns").EnumerateArray().Select(e => e.GetString()).ToList();
            CollectionAssert.AreEquivalent(new[] { "name", "accountnumber", "telephone1" }, qfCols);
        }

        [TestMethod]
        public async Task L509_1_QuickFind_RemovingFindConditions_BlockedWithZeroWrites()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var qfViewId = Guid.NewGuid();
            var writes = 0;
            const string currentQfFetch =
                "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><filter type='or' isquickfindfields='1'><condition attribute='name' operator='like' value='{0}'/></filter></entity></fetch>";
            const string emptyQfFilterFetch =
                "<fetch><entity name='account'><attribute name='accountid'/><attribute name='name'/><filter type='or' isquickfindfields='1'></filter></entity></fetch>";

            var qfView = MakeSystemView(qfViewId, "Quick Find Active Accounts", "account", queryType: 4, currentQfFetch, SampleAccountLayout);

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "savedquery")
                    return new EntityCollection([qfView]);
                return new EntityCollection();
            };
            fake.OnUpdate = _ => writes++;
            fake.OnExecute = req =>
            {
                if (req is UpdateRequest or PublishXmlRequest) writes++;
                return HandleMetadataExecute(req);
            };

            var tool = CreateViewTool(fake);
            var res = await tool.manage_view(
                null!,
                action: "update",
                entity_name: "account",
                view_id: qfViewId.ToString("D"),
                fetchxml: emptyQfFilterFetch);

            Assert.IsTrue(res.IsError == true, GetText(res));
            StringAssert.Contains(GetText(res), "isquickfindfields");
            Assert.AreEqual(0, writes, "Removing Quick Find conditions must be blocked with 0 writes.");
        }

        // ══════════════════════════════════════════════════════════════════
        // Test Helpers
        // ══════════════════════════════════════════════════════════════════

        private static ManageViewTool CreateViewTool(FakeSdkClient fake, bool dryRun = false) =>
            new(fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(false, bypassElicitation: true), new OkWebApiExecutor());

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private static Entity MakeSystemView(Guid id, string name, string entity, int queryType,
            string fetchXml = SampleAccountFetch, string layoutXml = SampleAccountLayout) =>
            new("savedquery", id)
            {
                ["savedqueryid"] = id,
                ["name"] = name,
                ["returnedtypecode"] = entity,
                ["querytype"] = queryType,
                ["statecode"] = new OptionSetValue(0),
                ["isdefault"] = false,
                ["ismanaged"] = false,
                ["iscustomizable"] = new BooleanManagedProperty(true),
                ["fetchxml"] = fetchXml,
                ["layoutxml"] = layoutXml
            };

        private static OrganizationResponse HandleMetadataExecute(OrganizationRequest req)
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                return new RetrieveAllEntitiesResponse
                {
                    Results = new ParameterCollection
                    {
                        ["EntityMetadata"] = new[] { MakeAccountMetadata(), MakeContactMetadata() }
                    }
                };
            }
            if (req is RetrieveEntityRequest read)
            {
                var meta = string.Equals(read.LogicalName, "contact", StringComparison.OrdinalIgnoreCase)
                    ? MakeContactMetadata()
                    : MakeAccountMetadata();
                return new RetrieveEntityResponse
                {
                    Results = new ParameterCollection { ["EntityMetadata"] = meta }
                };
            }
            if (req is PublishXmlRequest)
                return new PublishXmlResponse();
            return new OrganizationResponse();
        }

        private static EntityMetadata MakeAccountMetadata()
        {
            var meta = new EntityMetadata
            {
                MetadataId = Guid.NewGuid(),
                LogicalName = "account",
                SchemaName = "Account",
                DisplayName = MakeLabel("Account")
            };
            SetProp(meta, "PrimaryIdAttribute", "accountid");
            SetProp(meta, "PrimaryNameAttribute", "name");
            SetProp(meta, "ObjectTypeCode", 1);
            SetProp(meta, "Attributes", new AttributeMetadata[]
            {
                IdAttr("accountid"),
                new StringAttributeMetadata { LogicalName = "name", SchemaName = "Name", DisplayName = MakeLabel("Account Name"), Format = StringFormat.Text },
                new StringAttributeMetadata { LogicalName = "accountnumber", SchemaName = "AccountNumber", DisplayName = MakeLabel("Account Number"), Format = StringFormat.Text },
                new StringAttributeMetadata { LogicalName = "telephone1", SchemaName = "Telephone1", DisplayName = MakeLabel("Phone"), Format = StringFormat.Phone },
                new StringAttributeMetadata { LogicalName = "emailaddress1", SchemaName = "EmailAddress1", DisplayName = MakeLabel("Email"), Format = StringFormat.Email },
                new StateAttributeMetadata { LogicalName = "statecode", SchemaName = "StateCode", DisplayName = MakeLabel("Status") }
            });
            return meta;
        }

        private static EntityMetadata MakeContactMetadata()
        {
            var meta = new EntityMetadata
            {
                MetadataId = Guid.NewGuid(),
                LogicalName = "contact",
                SchemaName = "Contact",
                DisplayName = MakeLabel("Contact")
            };
            SetProp(meta, "PrimaryIdAttribute", "contactid");
            SetProp(meta, "PrimaryNameAttribute", "fullname");
            SetProp(meta, "ObjectTypeCode", 2);
            SetProp(meta, "Attributes", new AttributeMetadata[]
            {
                IdAttr("contactid"),
                new StringAttributeMetadata { LogicalName = "fullname", SchemaName = "FullName", DisplayName = MakeLabel("Full Name"), Format = StringFormat.Text }
            });
            return meta;
        }

        private static AttributeMetadata IdAttr(string logicalName)
        {
            var attr = new AttributeMetadata { LogicalName = logicalName, SchemaName = logicalName, DisplayName = MakeLabel(logicalName) };
            SetProp(attr, "AttributeType", AttributeTypeCode.Uniqueidentifier);
            return attr;
        }

        private static Label MakeLabel(string text) => new(new LocalizedLabel(text, 1033), Array.Empty<LocalizedLabel>());

        private static void SetProp(object target, string property, object value) =>
            target.GetType().GetProperty(property)!.SetValue(target, value);

        private static string GetText(CallToolResult result) =>
            result.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

        private sealed class OkWebApiExecutor : IWebApiExecutor
        {
            public string CurrentAccessToken => "";

            public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string? body, Dictionary<string, List<string>>? customHeaders, string contentType = "application/json", CancellationToken cancellationToken = default) =>
                new(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"ValidationResults\":{\"Messages\":[]}}", Encoding.UTF8, "application/json")
                };

            public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string? body, Dictionary<string, List<string>>? customHeaders, string contentType = "application/json", CancellationToken cancellationToken = default) =>
                Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));
        }

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://step6a-test.example.invalid");
            public string ConnectedOrgFriendlyName => "Step6A Test";
            public string ConnectedOrgUniqueName => "step6atest";
            public Version ConnectedOrgVersion => new(9, 2);
            public Guid TenantId => Guid.Empty;
            public string EnvironmentId => "test";
        }
    }
}
