#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dashboard;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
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
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDashboard
{
    [TestClass]
    public sealed class ManageDashboardToolBoostTests
    {
        // ── L294.1 / L564.2: Power BI Embedded (type=103) ───────────────────────

        [TestMethod]
        public async Task ManageDashboard_PowerBi_Type103_ListAndDetail_SupportedAndIdentifiedAsPowerBi()
        {
            Assert.AreEqual("powerbi", ManageDashboardTool.DetectDashboardKind(103, "none", null));

            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var pbiId = Guid.NewGuid();
            var stdId = Guid.NewGuid();
            var capturedTypeFilters = new List<object[]>();

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "systemform")
                {
                    var typeCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "type");
                    if (typeCond != null)
                        capturedTypeFilters.Add(typeCond.Values.ToArray());

                    var idCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "formid");
                    if (idCond != null && idCond.Values.FirstOrDefault() is Guid reqId && reqId == pbiId)
                    {
                        return new EntityCollection([new Entity("systemform", pbiId)
                        {
                            ["name"] = "Executive Power BI",
                            ["type"] = new OptionSetValue(103),
                            ["objecttypecode"] = "none",
                            ["isdefault"] = false,
                            ["ismanaged"] = false,
                            ["formxml"] = "<form><tabs /></form>"
                        }]);
                    }

                    if (typeCond?.Operator == ConditionOperator.Equal && typeCond.Values.Contains(103))
                    {
                        return new EntityCollection([new Entity("systemform", pbiId)
                        {
                            ["name"] = "Executive Power BI",
                            ["type"] = new OptionSetValue(103),
                            ["objecttypecode"] = "none",
                            ["isdefault"] = false,
                            ["ismanaged"] = false
                        }]);
                    }

                    return new EntityCollection([
                        new Entity("systemform", stdId)
                        {
                            ["name"] = "Standard Sales",
                            ["type"] = new OptionSetValue(0),
                            ["objecttypecode"] = "none"
                        },
                        new Entity("systemform", pbiId)
                        {
                            ["name"] = "Executive Power BI",
                            ["type"] = new OptionSetValue(103),
                            ["objecttypecode"] = "none"
                        }
                    ]);
                }

                return new EntityCollection();
            };

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));

            // 1. list kind='powerbi' queries type=103
            var listPbi = await tool.InvokeAsync(resource: "dashboard", action: "list", payload: new JsonObject { ["kind"] = "powerbi" });
            Assert.IsFalse(listPbi.IsError == true, GetText(listPbi));
            var pbiDashboards = listPbi.StructuredContent!.Value.GetProperty("dashboards");
            Assert.AreEqual(1, pbiDashboards.GetArrayLength());
            Assert.AreEqual("powerbi", pbiDashboards[0].GetProperty("kind").GetString());
            Assert.AreEqual(103, pbiDashboards[0].GetProperty("formType").GetInt32());

            // 2. list kind='all' includes 0, 10, 103
            var listAll = await tool.InvokeAsync(resource: "dashboard", action: "list", payload: new JsonObject { ["kind"] = "all" });
            Assert.IsFalse(listAll.IsError == true, GetText(listAll));
            Assert.IsTrue(capturedTypeFilters.Any(vals => vals.Contains(0) && vals.Contains(10) && vals.Contains(103)));
            Assert.AreEqual(2, listAll.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

            // 3. detail on type=103 returns kind='powerbi'
            var detailRes = await tool.InvokeAsync(resource: "dashboard", action: "detail", id: pbiId.ToString("D"));
            Assert.IsFalse(detailRes.IsError == true, GetText(detailRes));
            var dash = detailRes.StructuredContent!.Value.GetProperty("dashboard");
            Assert.AreEqual("powerbi", dash.GetProperty("kind").GetString());
            Assert.AreEqual(103, dash.GetProperty("formType").GetInt32());
        }

        [TestMethod]
        public async Task ManageDashboard_PowerBi_UpdateExistingType103_IsBlockedWithMakerPortalGuidance()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var pbiId = Guid.NewGuid();
            var updateCalled = false;

            fake.OnRetrieveMultiple = q =>
                q is QueryExpression qe && qe.EntityName == "systemform"
                    ? new EntityCollection([new Entity("systemform", pbiId)
                    {
                        ["name"] = "Executive Power BI",
                        ["type"] = new OptionSetValue(103),
                        ["objecttypecode"] = "none",
                        ["formxml"] = "<form><tabs /></form>"
                    }])
                    : new EntityCollection();
            fake.OnUpdate = _ => updateCalled = true;

            var tool = new ManageUiTool(new SingleResolver(CreateBundle(fake)));
            var res = await tool.InvokeAsync(
                resource: "dashboard",
                action: "update",
                id: pbiId.ToString("D"),
                payload: new JsonObject { ["formxml"] = "<form><tabs /></form>" });

            Assert.IsTrue(res.IsError == true, "Updating an existing type=103 Power BI dashboard must be blocked.");
            Assert.IsFalse(updateCalled, "Dataverse Update must not be called for type=103.");
            var text = GetText(res);
            StringAssert.Contains(text, "103");
            StringAssert.Contains(text, "powerbi");
            StringAssert.Contains(text, "make.powerapps.com");
        }

        // ── L294.2 / L564.3: Personal Dashboard (userform) ──────────────────────

        [TestMethod]
        [DataRow("list")]
        [DataRow("detail")]
        [DataRow("create")]
        [DataRow("update")]
        [DataRow("delete")]
        public async Task ManageDashboard_Personal_KindPowerBi_IsBlockedWithoutCreatingUserForm(string action)
        {
            using var fake = new FakeSdkClient();
            var dataverseTouched = false;
            fake.OnRetrieveMultiple = _ => { dataverseTouched = true; return new EntityCollection(); };
            fake.OnCreate = _ => { dataverseTouched = true; return Guid.NewGuid(); };
            fake.OnUpdate = _ => { dataverseTouched = true; };
            fake.OnDelete = (_, _) => { dataverseTouched = true; };

            var bundle = CreateBundle(fake);
            var res = await ManageDashboardTool.RunAsync(
                bundle,
                action,
                entityName: null,
                id: Guid.NewGuid().ToString("D"),
                name: "My Power BI Personal",
                solutionName: null,
                payload: McpPayload.From(new JsonObject { ["scope"] = "personal", ["kind"] = "powerbi" }),
                resolveWorkspace: () => Task.FromResult(Path.GetTempPath()),
                cancellationToken: CancellationToken.None);

            Assert.IsTrue(res.IsError == true, $"Expected scope='personal' + kind='powerbi' to fail for action '{action}'.");
            Assert.IsFalse(dataverseTouched, "Dataverse must not be touched (no empty userform created).");
            var text = GetText(res);
            StringAssert.Contains(text, "powerbi");
            StringAssert.Contains(text, "personal");
        }

        [TestMethod]
        public async Task ManageDashboard_Personal_RejectsInteractiveKindSetDefaultAndSolutionName()
        {
            using var fake = new FakeSdkClient();
            var dataverseTouched = false;
            fake.OnCreate = _ => { dataverseTouched = true; return Guid.NewGuid(); };
            fake.OnUpdate = _ => { dataverseTouched = true; };

            var bundle = CreateBundle(fake);

            var interactiveRes = await ManageDashboardTool.RunAsync(
                bundle, "create", null, null, "Interactive Personal", null,
                McpPayload.From(new JsonObject { ["scope"] = "personal", ["kind"] = "interactive_multi" }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(interactiveRes.IsError == true);
            StringAssert.Contains(GetText(interactiveRes), "standard");

            var setDefaultRes = await ManageDashboardTool.RunAsync(
                bundle, "set_default", null, Guid.NewGuid().ToString("D"), null, null,
                McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(setDefaultRes.IsError == true);
            StringAssert.Contains(GetText(setDefaultRes), "set_default");

            var solutionRes = await ManageDashboardTool.RunAsync(
                bundle, "create", null, null, "My Personal", "CustomSolution",
                McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(solutionRes.IsError == true);
            StringAssert.Contains(GetText(solutionRes), "solution_name");

            Assert.IsFalse(dataverseTouched);
        }

        [TestMethod]
        public async Task ManageDashboard_Personal_CrudLifecycle_UsesUserFormOnlyAndNeverWritesSystemForm()
        {
            using var fake = new FakeSdkClient();
            var ownerId = Guid.NewGuid();
            var userFormId = Guid.NewGuid();
            var createdEntities = new List<Entity>();
            var updatedEntities = new List<Entity>();
            var deletedRecords = new List<(string Entity, Guid Id)>();
            var publishCalled = false;
            Entity? storedUserForm = null;

            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe)
                {
                    Assert.AreEqual("userform", qe.EntityName, "Personal dashboard operations must query userform, never systemform.");
                    return storedUserForm != null ? new EntityCollection([storedUserForm]) : new EntityCollection();
                }
                return new EntityCollection();
            };
            fake.OnCreate = e =>
            {
                createdEntities.Add(e);
                var id = e.Id != Guid.Empty ? e.Id : userFormId;
                storedUserForm = new Entity("userform", id)
                {
                    ["name"] = e.GetAttributeValue<string>("name"),
                    ["description"] = e.GetAttributeValue<string>("description"),
                    ["type"] = e.GetAttributeValue<OptionSetValue>("type") ?? new OptionSetValue(0),
                    ["ownerid"] = new EntityReference("systemuser", ownerId),
                    ["formxml"] = e.GetAttributeValue<string>("formxml")
                };
                return id;
            };
            fake.OnUpdate = e =>
            {
                updatedEntities.Add(e);
                if (storedUserForm != null && e.Id == storedUserForm.Id)
                {
                    foreach (var attr in e.Attributes)
                        storedUserForm[attr.Key] = attr.Value;
                }
            };
            fake.OnDelete = (entity, id) =>
            {
                deletedRecords.Add((entity, id));
                if (storedUserForm?.Id == id)
                    storedUserForm = null;
            };
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = ownerId } },
                RetrievePrincipalAccessRequest => new RetrievePrincipalAccessResponse
                {
                    Results = new ParameterCollection
                    {
                        ["AccessRights"] = AccessRights.ReadAccess | AccessRights.WriteAccess | AccessRights.DeleteAccess
                    }
                },
                PublishXmlRequest => MarkPublish(),
                _ => new OrganizationResponse()
            };

            OrganizationResponse MarkPublish()
            {
                publishCalled = true;
                return new PublishXmlResponse();
            }

            var tempDir = Path.Combine(Path.GetTempPath(), $"devkit-personal-dash-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var bundle = CreateBundle(fake);

                // 1. Dry-run create makes zero writes
                var dryBundle = CreateBundle(fake, dryRun: true);
                var dryCreate = await ManageDashboardTool.RunAsync(
                    dryBundle, "create", null, null, "My Sales Board", null,
                    McpPayload.From(new JsonObject { ["scope"] = "personal", ["layout"] = "2_column_regular" }),
                    () => Task.FromResult(tempDir), CancellationToken.None);
                Assert.IsFalse(dryCreate.IsError == true, GetText(dryCreate));
                Assert.AreEqual(0, createdEntities.Count);

                // 2. Create personal dashboard on userform (type=0)
                var createRes = await ManageDashboardTool.RunAsync(
                    bundle, "create", null, null, "My Sales Board", null,
                    McpPayload.From(new JsonObject { ["scope"] = "personal", ["description"] = "Personal KPIs", ["layout"] = "2_column_regular" }),
                    () => Task.FromResult(tempDir), CancellationToken.None);
                Assert.IsFalse(createRes.IsError == true, GetText(createRes));
                Assert.AreEqual(1, createdEntities.Count);
                Assert.AreEqual("userform", createdEntities[0].LogicalName);
                Assert.AreEqual(0, ((OptionSetValue)createdEntities[0]["type"]).Value);

                // 3. List & Detail
                var listRes = await ManageDashboardTool.RunAsync(
                    bundle, "list", null, null, null, null,
                    McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                    () => Task.FromResult(tempDir), CancellationToken.None);
                Assert.IsFalse(listRes.IsError == true, GetText(listRes));
                Assert.AreEqual(1, listRes.StructuredContent!.Value.GetProperty("totalCount").GetInt32());
                Assert.AreEqual("personal", listRes.StructuredContent!.Value.GetProperty("scope").GetString());

                var detailRes = await ManageDashboardTool.RunAsync(
                    bundle, "detail", null, userFormId.ToString("D"), null, null,
                    McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                    () => Task.FromResult(tempDir), CancellationToken.None);
                Assert.IsFalse(detailRes.IsError == true, GetText(detailRes));
                Assert.AreEqual(ownerId.ToString("D"), detailRes.StructuredContent!.Value.GetProperty("dashboard").GetProperty("ownerId").GetString());

                // 4. Update personal dashboard
                var updateRes = await ManageDashboardTool.RunAsync(
                    bundle, "update", null, userFormId.ToString("D"), null, null,
                    McpPayload.From(new JsonObject { ["scope"] = "personal", ["formxml"] = "<form><tabs><tab name='t1' /></tabs></form>", ["description"] = "Updated KPIs" }),
                    () => Task.FromResult(tempDir), CancellationToken.None);
                Assert.IsFalse(updateRes.IsError == true, GetText(updateRes));
                Assert.AreEqual("userform", updatedEntities[0].LogicalName);

                // 5. Rename personal dashboard
                var renameRes = await ManageDashboardTool.RunAsync(
                    bundle, "rename", null, userFormId.ToString("D"), "My Sales Board v2", null,
                    McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                    () => Task.FromResult(tempDir), CancellationToken.None);
                Assert.IsFalse(renameRes.IsError == true, GetText(renameRes));
                Assert.AreEqual("userform", updatedEntities[1].LogicalName);
                Assert.AreEqual("My Sales Board v2", updatedEntities[1]["name"]);

                // 6. Delete personal dashboard with confirmation
                var deleteRes = await ManageDashboardTool.RunAsync(
                    bundle, "delete", null, userFormId.ToString("D"), null, null,
                    McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                    () => Task.FromResult(tempDir), CancellationToken.None,
                    askUser: (_, _) => Task.FromResult(new ElicitResult
                    {
                        Action = "accept",
                        Content = new Dictionary<string, System.Text.Json.JsonElement>
                        {
                            ["confirmDeletePersonalDashboard"] = System.Text.Json.JsonDocument.Parse("true").RootElement
                        }
                    }));
                Assert.IsFalse(deleteRes.IsError == true, GetText(deleteRes));
                Assert.AreEqual(1, deletedRecords.Count);
                Assert.AreEqual("userform", deletedRecords[0].Entity);
                var deleteBackupPath = deleteRes.StructuredContent!.Value.GetProperty("backupPath").GetString();
                Assert.IsFalse(string.IsNullOrWhiteSpace(deleteBackupPath));

                // 7. Undo delete re-creates userform from backup
                var undoRes = await ManageDashboardTool.RunAsync(
                    bundle, "undo", null, userFormId.ToString("D"), null, null,
                    McpPayload.From(new JsonObject { ["scope"] = "personal", ["backup_path"] = deleteBackupPath }),
                    () => Task.FromResult(tempDir), CancellationToken.None);
                Assert.IsFalse(undoRes.IsError == true, GetText(undoRes));
                Assert.AreEqual(2, createdEntities.Count);
                Assert.IsTrue(createdEntities.All(e => e.LogicalName == "userform"), "Must never create systemform.");
                Assert.IsTrue(updatedEntities.All(e => e.LogicalName == "userform"), "Must never update systemform.");
                Assert.IsTrue(deletedRecords.All(d => d.Entity == "userform"), "Must never delete systemform.");
                Assert.IsFalse(publishCalled, "Personal dashboards (userform) must not trigger PublishXml.");
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [TestMethod]
        public async Task ManageDashboard_Personal_AccessCheck_BlocksWhenPrincipalLacksWriteOrDeleteAccess()
        {
            using var fake = new FakeSdkClient();
            var callerId = Guid.NewGuid();
            var ownerId = Guid.NewGuid();
            var userFormId = Guid.NewGuid();
            var writeOrDeleteCalled = false;

            fake.OnRetrieveMultiple = q =>
                q is QueryExpression qe && qe.EntityName == "userform"
                    ? new EntityCollection([new Entity("userform", userFormId)
                    {
                        ["name"] = "Shared Read-Only Dashboard",
                        ["type"] = new OptionSetValue(0),
                        ["ownerid"] = new EntityReference("systemuser", ownerId),
                        ["formxml"] = "<form><tabs /></form>"
                    }])
                    : new EntityCollection();
            fake.OnUpdate = _ => writeOrDeleteCalled = true;
            fake.OnDelete = (_, _) => writeOrDeleteCalled = true;
            fake.OnExecute = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = callerId } },
                RetrievePrincipalAccessRequest => new RetrievePrincipalAccessResponse
                {
                    Results = new ParameterCollection { ["AccessRights"] = AccessRights.ReadAccess }
                },
                _ => new OrganizationResponse()
            };

            var bundle = CreateBundle(fake);

            var updateRes = await ManageDashboardTool.RunAsync(
                bundle, "update", null, userFormId.ToString("D"), null, null,
                McpPayload.From(new JsonObject { ["scope"] = "personal", ["formxml"] = "<form><tabs /></form>" }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(updateRes.IsError == true);
            StringAssert.Contains(GetText(updateRes), "WriteAccess");

            var renameRes = await ManageDashboardTool.RunAsync(
                bundle, "rename", null, userFormId.ToString("D"), "Hijacked", null,
                McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(renameRes.IsError == true);
            StringAssert.Contains(GetText(renameRes), "WriteAccess");

            var deleteRes = await ManageDashboardTool.RunAsync(
                bundle, "delete", null, userFormId.ToString("D"), null, null,
                McpPayload.From(new JsonObject { ["scope"] = "personal" }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(deleteRes.IsError == true);
            StringAssert.Contains(GetText(deleteRes), "DeleteAccess");

            Assert.IsFalse(writeOrDeleteCalled, "No mutation may execute when principal lacks required access.");
        }

        // ── L294.3: Dashboard Security Roles (get_roles / set_roles) ────────────

        [TestMethod]
        [DataRow("get_roles")]
        [DataRow("set_roles")]
        public async Task ManageDashboard_Roles_PersonalScope_ReturnsUnsupportedAndDoesNotCallGrantAccess(string action)
        {
            using var fake = new FakeSdkClient();
            var grantAccessCalled = false;
            var dataverseTouched = false;
            fake.OnRetrieveMultiple = _ => { dataverseTouched = true; return new EntityCollection(); };
            fake.OnExecute = req =>
            {
                dataverseTouched = true;
                if (req is GrantAccessRequest) grantAccessCalled = true;
                return new OrganizationResponse();
            };

            var payloadObj = new JsonObject { ["scope"] = "personal" };
            if (action == "set_roles")
                payloadObj["role_ids"] = new JsonArray(Guid.NewGuid().ToString("D"));

            var res = await ManageDashboardTool.RunAsync(
                CreateBundle(fake), action, null, Guid.NewGuid().ToString("D"), null, null,
                McpPayload.From(payloadObj), () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            Assert.IsFalse(grantAccessCalled, "GrantAccess must never be used as a substitute for security roles.");
            Assert.IsFalse(dataverseTouched, "Personal scope role operations should fail fast without calling Dataverse.");
            var text = GetText(res);
            StringAssert.Contains(text, "unsupported");
            StringAssert.Contains(text, "GrantAccess");
        }

        [TestMethod]
        public async Task ManageDashboard_Roles_SetRoles_RejectsDuplicateEmptyAndMalformedRoleIds()
        {
            using var fake = new FakeSdkClient();
            var dataverseTouched = false;
            fake.OnRetrieveMultiple = _ => { dataverseTouched = true; return new EntityCollection(); };
            fake.OnExecute = _ => { dataverseTouched = true; return new OrganizationResponse(); };

            var bundle = CreateBundle(fake);
            var dashId = Guid.NewGuid().ToString("D");
            var dupRole = Guid.NewGuid().ToString("D");

            // Duplicate role_ids
            var dupRes = await ManageDashboardTool.RunAsync(
                bundle, "set_roles", null, dashId, null, null,
                McpPayload.From(new JsonObject { ["role_ids"] = new JsonArray(dupRole, dupRole) }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(dupRes.IsError == true);
            StringAssert.Contains(GetText(dupRes), "Duplicate");

            // Empty GUID
            var emptyRes = await ManageDashboardTool.RunAsync(
                bundle, "set_roles", null, dashId, null, null,
                McpPayload.From(new JsonObject { ["role_ids"] = new JsonArray(Guid.Empty.ToString("D")) }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(emptyRes.IsError == true);
            StringAssert.Contains(GetText(emptyRes), "valid non-empty");

            // Malformed GUID
            var badRes = await ManageDashboardTool.RunAsync(
                bundle, "set_roles", null, dashId, null, null,
                McpPayload.From(new JsonObject { ["role_ids"] = new JsonArray("not-a-guid") }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(badRes.IsError == true);

            // Missing role_ids
            var missingRes = await ManageDashboardTool.RunAsync(
                bundle, "set_roles", null, dashId, null, null,
                McpPayload.From(new JsonObject()),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsTrue(missingRes.IsError == true);
            StringAssert.Contains(GetText(missingRes), "role_ids");

            Assert.IsFalse(dataverseTouched);
        }

        [TestMethod]
        [DataRow("get_roles")]
        [DataRow("set_roles")]
        public async Task ManageDashboard_Roles_SystemWithoutPublicMetadataRelationship_ReturnsUnsupported(string action)
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var dashId = Guid.NewGuid();
            var executedRequests = new List<OrganizationRequest>();
            var updateCalled = false;

            fake.OnRetrieveMultiple = q =>
                q is QueryExpression qe && qe.EntityName == "systemform"
                    ? new EntityCollection([new Entity("systemform", dashId)
                    {
                        ["name"] = "Sales Dashboard",
                        ["type"] = new OptionSetValue(0),
                        ["objecttypecode"] = "none",
                        ["formxml"] = "<form><tabs /></form>"
                    }])
                    : new EntityCollection();
            fake.OnUpdate = _ => updateCalled = true;
            fake.OnExecute = req =>
            {
                executedRequests.Add(req);
                if (req is RetrieveEntityRequest)
                {
                    var meta = new EntityMetadata { LogicalName = "systemform" };
                    typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ManyToManyRelationships))!
                        .SetValue(meta, Array.Empty<ManyToManyRelationshipMetadata>());
                    return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = meta } };
                }
                return new OrganizationResponse();
            };

            var payloadObj = new JsonObject();
            if (action == "set_roles")
                payloadObj["role_ids"] = new JsonArray(Guid.NewGuid().ToString("D"));

            var res = await ManageDashboardTool.RunAsync(
                CreateBundle(fake), action, null, dashId.ToString("D"), null, null,
                McpPayload.From(payloadObj), () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            Assert.IsFalse(updateCalled);
            Assert.IsFalse(executedRequests.Any(r => r is GrantAccessRequest), "Must not fall back to GrantAccess.");
            Assert.IsFalse(executedRequests.Any(r => string.Equals(r.RequestName, "RetrieveDashboardForms", StringComparison.OrdinalIgnoreCase)),
                "Must not call private RetrieveDashboardForms.");
            var text = GetText(res);
            StringAssert.Contains(text, "unsupported");
            StringAssert.Contains(text, "systemform");
            var details = res.StructuredContent!.Value.GetProperty("details");
            Assert.AreEqual("unsupported", details.GetProperty("status").GetString());
            Assert.AreEqual("no_public_systemform_role_relationship", details.GetProperty("reason").GetString());
        }

        [TestMethod]
        [DataRow("get_roles")]
        [DataRow("set_roles")]
        public async Task ManageDashboard_Roles_PowerBiDashboard_ReturnsUnsupported(string action)
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var pbiId = Guid.NewGuid();
            fake.OnRetrieveMultiple = q =>
                q is QueryExpression qe && qe.EntityName == "systemform"
                    ? new EntityCollection([new Entity("systemform", pbiId)
                    {
                        ["name"] = "Exec Power BI",
                        ["type"] = new OptionSetValue(103),
                        ["objecttypecode"] = "none"
                    }])
                    : new EntityCollection();

            var payloadObj = new JsonObject();
            if (action == "set_roles")
                payloadObj["role_ids"] = new JsonArray(Guid.NewGuid().ToString("D"));

            var res = await ManageDashboardTool.RunAsync(
                CreateBundle(fake), action, null, pbiId.ToString("D"), null, null,
                McpPayload.From(payloadObj), () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);

            Assert.IsTrue(res.IsError == true);
            Assert.AreEqual("unsupported", res.StructuredContent!.Value.GetProperty("details").GetProperty("status").GetString());
        }

        [TestMethod]
        public async Task ManageDashboard_Roles_SystemWithPublicMetadataRelationship_GetAndSetRolesPreservesLayoutAndUnchangedRoles()
        {
            using var fake = new FakeSdkClient { MirrorDraftReads = true };
            var dashId = Guid.NewGuid();
            var roleA = Guid.NewGuid();
            var roleB = Guid.NewGuid();
            var roleC = Guid.NewGuid();
            var assignedRoles = new HashSet<Guid> { roleA, roleB };
            var associated = new List<Guid>();
            var disassociated = new List<Guid>();
            var systemFormUpdated = false;

            var roleNames = new Dictionary<Guid, string>
            {
                [roleA] = "Salesperson",
                [roleB] = "Sales Manager",
                [roleC] = "VP of Sales"
            };

            fake.OnRetrieveMultiple = q =>
            {
                if (q is FetchExpression)
                    return new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }]);
                if (q is QueryExpression qe)
                {
                    if (qe.EntityName == "systemform")
                    {
                        return new EntityCollection([new Entity("systemform", dashId)
                        {
                            ["name"] = "Sales Pipeline",
                            ["type"] = new OptionSetValue(0),
                            ["objecttypecode"] = "none",
                            ["formxml"] = "<form><tabs><tab name='preserved_layout' /></tabs></form>"
                        }]);
                    }
                    if (qe.EntityName == "systemformroles")
                    {
                        return new EntityCollection(assignedRoles.Select(r => new Entity("systemformroles", Guid.NewGuid())
                        {
                            ["formid"] = dashId,
                            ["roleid"] = r
                        }).ToList());
                    }
                    if (qe.EntityName == "role")
                    {
                        return new EntityCollection(roleNames.Select(kvp => new Entity("role", kvp.Key) { ["name"] = kvp.Value }).ToList());
                    }
                }
                return new EntityCollection();
            };

            fake.OnUpdate = _ => systemFormUpdated = true;
            fake.OnExecute = req =>
            {
                switch (req)
                {
                    case WhoAmIRequest:
                        return new WhoAmIResponse { Results = new ParameterCollection { ["UserId"] = Guid.NewGuid() } };
                    case PublishXmlRequest:
                        return new PublishXmlResponse();
                    case RetrieveEntityRequest:
                        var rel = new ManyToManyRelationshipMetadata
                        {
                            SchemaName = "systemform_role_association",
                            IntersectEntityName = "systemformroles",
                            Entity1LogicalName = "systemform",
                            Entity1IntersectAttribute = "formid",
                            Entity2LogicalName = "role",
                            Entity2IntersectAttribute = "roleid"
                        };
                        var meta = new EntityMetadata { LogicalName = "systemform" };
                        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ManyToManyRelationships))!
                            .SetValue(meta, new[] { rel });
                        return new RetrieveEntityResponse { Results = new ParameterCollection { ["EntityMetadata"] = meta } };
                    case AssociateRequest assoc:
                        foreach (var r in assoc.RelatedEntities)
                        {
                            associated.Add(r.Id);
                            assignedRoles.Add(r.Id);
                        }
                        return new AssociateResponse();
                    case DisassociateRequest disassoc:
                        foreach (var r in disassoc.RelatedEntities)
                        {
                            disassociated.Add(r.Id);
                            assignedRoles.Remove(r.Id);
                        }
                        return new DisassociateResponse();
                    default:
                        return new OrganizationResponse();
                }
            };

            var bundle = CreateBundle(fake);

            // 1. get_roles returns current [roleA, roleB]
            var getRes = await ManageDashboardTool.RunAsync(
                bundle, "get_roles", null, dashId.ToString("D"), null, null,
                McpPayload.From(null), () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsFalse(getRes.IsError == true, GetText(getRes));
            Assert.AreEqual(2, getRes.StructuredContent!.Value.GetProperty("totalCount").GetInt32());

            // 2. set_roles dry-run makes zero mutations
            var dryRes = await ManageDashboardTool.RunAsync(
                CreateBundle(fake, dryRun: true), "set_roles", null, dashId.ToString("D"), null, null,
                McpPayload.From(new JsonObject { ["role_ids"] = new JsonArray(roleB.ToString("D"), roleC.ToString("D")) }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsFalse(dryRes.IsError == true, GetText(dryRes));
            Assert.AreEqual(0, associated.Count);
            Assert.AreEqual(0, disassociated.Count);

            // 3. set_roles [roleB, roleC]: adds ONLY roleC, removes ONLY roleA, preserves roleB & FormXml layout
            var setRes = await ManageDashboardTool.RunAsync(
                bundle, "set_roles", null, dashId.ToString("D"), null, null,
                McpPayload.From(new JsonObject { ["role_ids"] = new JsonArray(roleB.ToString("D"), roleC.ToString("D")) }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsFalse(setRes.IsError == true, GetText(setRes));
            CollectionAssert.AreEqual(new[] { roleC }, associated);
            CollectionAssert.AreEqual(new[] { roleA }, disassociated);
            Assert.IsFalse(systemFormUpdated, "Dashboard FormXML layout must never be modified during set_roles.");
            var setData = setRes.StructuredContent!.Value;
            Assert.AreEqual("updated", setData.GetProperty("status").GetString());
            Assert.IsTrue(setData.GetProperty("formXmlPreserved").GetBoolean());
            Assert.AreEqual(1, setData.GetProperty("rolesPreserved").GetArrayLength());
            Assert.AreEqual(2, setData.GetProperty("rolesAfter").GetArrayLength());

            // 4. Re-running set_roles with identical [roleB, roleC] is a no-op
            var noOpRes = await ManageDashboardTool.RunAsync(
                bundle, "set_roles", null, dashId.ToString("D"), null, null,
                McpPayload.From(new JsonObject { ["role_ids"] = new JsonArray(roleB.ToString("D"), roleC.ToString("D")) }),
                () => Task.FromResult(Path.GetTempPath()), CancellationToken.None);
            Assert.IsFalse(noOpRes.IsError == true, GetText(noOpRes));
            Assert.AreEqual("no_changes", noOpRes.StructuredContent!.Value.GetProperty("status").GetString());
            Assert.AreEqual(1, associated.Count);
            Assert.AreEqual(1, disassociated.Count);
        }

        private static string GetText(CallToolResult result) =>
            string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

        private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
            new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://wu06-test.example.invalid");
            public string ConnectedOrgFriendlyName => "WU06 Test";
            public string ConnectedOrgUniqueName => "wu06test";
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
