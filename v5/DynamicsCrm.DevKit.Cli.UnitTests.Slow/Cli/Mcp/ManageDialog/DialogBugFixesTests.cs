using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using static DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog.DialogSpecHelper;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageDialog;

[TestClass]
public sealed class DialogBugFixesTests
{
    private string _tempDir = null!;

    [TestInitialize]
    public void Init() => _tempDir = Directory.CreateTempSubdirectory("dialog-bugfixes-").FullName;

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, true);
    }

    private static Task<ElicitResult> AcceptElicitation(ElicitRequestParams req, CancellationToken ct) =>
        Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                ["confirmDeleteDialog"] = JsonSerializer.SerializeToElement(true)
            }
        });

    // BUG-01: integer emits <MinValue>/<MaxValue> and round-trips through Detail, Publish, and Update.
    [TestMethod]
    public void Bug01_IntegerControl_RendersMinMaxAndRoundTripsPublishAndUpdate()
    {
        var s = Spec;
        var c = Field(s);
        c["kind"] = "integer";
        c.Remove("max_length");
        c["min"] = 0;
        c["max"] = 100;

        var f = new AuthoringFixture();
        var created = f.Writer.Create(s, "Integer Dialog", "all_in_one", publish: false);
        Assert.AreEqual("created_unpublished", AuthoringFixture.Status(created), created.StructuredContent.ToString());

        var draftXml = XElement.Parse(f.Org.Draft!.GetAttributeValue<string>("formxml"));
        Assert.AreEqual("0", draftXml.Descendants("MinValue").Single().Value);
        Assert.AreEqual("100", draftXml.Descendants("MaxValue").Single().Value);
        Assert.IsFalse(draftXml.Descendants("Precision").Any());

        var data = created.StructuredContent!.Value;
        var pub = f.Writer.Publish(f.Id, data.GetProperty("version").GetString()!, data.GetProperty("digest").GetString()!);
        Assert.AreEqual("published", AuthoringFixture.Status(pub), pub.StructuredContent.ToString());

        var detailOut = new JsonObject();
        DialogXmlReader.Describe(f.Org.Published!, detailOut, includeXml: false, includeSpec: true, new DialogRecords(f.Service.Bundle, default));
        Assert.IsTrue(detailOut["roundTripSafe"]!.GetValue<bool>(), detailOut.ToJsonString());

        var updatedSpec = JsonNode.Parse(detailOut["spec"]!.ToJsonString())!.AsObject();
        Field(updatedSpec)["max"] = 250;
        var updateReq = f.Service.Message;
        f.Service.Message = req =>
        {
            if (req is not UpdateRequest up) return updateReq(req);
            var row = new Entity("systemform", f.Id) { RowVersion = (int.Parse(f.Org.Draft!.RowVersion) + 1).ToString() };
            foreach (var a in f.Org.Draft.Attributes) row[a.Key] = a.Value;
            foreach (var a in up.Target.Attributes) row[a.Key] = a.Value;
            f.Org.Draft = row;
            return new UpdateResponse();
        };
        var updated = f.Writer.Update(f.Id, pub.StructuredContent!.Value.GetProperty("version").GetString()!, updatedSpec, "Integer Dialog", "all_in_one", true, _tempDir);
        Assert.AreEqual("updated", AuthoringFixture.Status(updated), updated.StructuredContent.ToString());
        var pubXml = XElement.Parse(f.Org.Published!.GetAttributeValue<string>("formxml"));
        Assert.AreEqual("250", pubXml.Descendants("MaxValue").Single().Value);
    }

    // BUG-02: RestoreDeleted re-adds to unmanaged solutions, sets objecttypecode, and verifies published readback.
    [TestMethod]
    public async Task Bug02_RestoreDeleted_ReAddsToUnmanagedSolutionsSetsObjectTypeCodeAndVerifiesReadback()
    {
        var dialogId = Guid.NewGuid();
        var restoredId = Guid.NewGuid();
        var solutionId = Guid.NewGuid();
        var row = Probe.Row("all_restorable");
        row.Id = dialogId;
        row["formid"] = dialogId;
        row["objecttypecode"] = "none";
        row["canbedeleted"] = new BooleanManagedProperty(true);

        var deleted = false;
        Entity? createdEntity = null;
        Entity? publishedRow = null;
        var addedSolutions = new List<string>();

        var probe = new Probe
        {
            Query = q =>
            {
                if (q.EntityName == "systemform")
                {
                    var idCond = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "formid");
                    if (idCond?.Values.FirstOrDefault() is Guid lookupId)
                    {
                        if (lookupId == restoredId && publishedRow != null)
                            return new EntityCollection([publishedRow]);
                        if (lookupId == dialogId && !deleted)
                            return new EntityCollection([row]);
                    }
                    return new EntityCollection();
                }
                if (q.EntityName == "solutioncomponent")
                {
                    var sc = new Entity("solutioncomponent", Guid.NewGuid())
                    {
                        ["objectid"] = dialogId,
                        ["solutionid"] = new EntityReference("solution", solutionId),
                        ["sol.uniquename"] = new AliasedValue("solution", "uniquename", "all_in_one")
                    };
                    return new EntityCollection([sc]);
                }
                return new EntityCollection();
            },
            CreateHandler = e =>
            {
                createdEntity = e;
                return restoredId;
            }
        };
        probe.Message = req =>
        {
            if (req is RetrieveUnpublishedMultipleRequest unpub && unpub.Query is QueryExpression uq)
                return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = probe.Query(uq) } };
            if (req is RetrieveDependenciesForDeleteRequest)
                return new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is DeleteRequest)
            {
                deleted = true;
                return new DeleteResponse();
            }
            if (req is AddSolutionComponentRequest addComp)
            {
                addedSolutions.Add(addComp.SolutionUniqueName);
                return new AddSolutionComponentResponse();
            }
            if (req is PublishXmlRequest)
            {
                publishedRow = new Entity("systemform", restoredId) { RowVersion = "19" };
                publishedRow["formid"] = restoredId;
                publishedRow["ismanaged"] = false;
                publishedRow["iscustomizable"] = new BooleanManagedProperty(true);
                foreach (var kv in createdEntity!.Attributes) publishedRow[kv.Key] = kv.Value;
                return new PublishXmlResponse();
            }
            throw new NotSupportedException(req.RequestName);
        };

        var del = await DialogOperations.InvokeAsync(
            probe, "delete", null, dialogId.ToString(), null, null, null, null,
            CancellationToken.None, () => Task.FromResult(_tempDir), AcceptElicitation);
        Assert.AreEqual("deleted", AuthoringFixture.Status(del), del.StructuredContent?.GetRawText());
        var backupPath = del.StructuredContent!.Value.GetProperty("backupPath").GetString()!;

        var undo = await DialogOperations.InvokeAsync(
            probe, "undo", null, dialogId.ToString(), null, null,
            new JsonObject { ["backup_path"] = backupPath, ["publish"] = true },
            null, CancellationToken.None, () => Task.FromResult(_tempDir));
        Assert.AreNotEqual(true, undo.IsError, undo.StructuredContent?.GetRawText());
        var undoData = undo.StructuredContent!.Value;
        Assert.AreEqual("restored", undoData.GetProperty("status").GetString());
        Assert.AreEqual(restoredId, undoData.GetProperty("formId").GetGuid());
        Assert.AreEqual("none", createdEntity!.GetAttributeValue<string>("objecttypecode"));
        Assert.IsTrue(undoData.GetProperty("isAddToSolution").GetBoolean());
        Assert.IsTrue(undoData.GetProperty("published").GetBoolean());
        Assert.AreEqual("published_match", undoData.GetProperty("readback").GetString());
        CollectionAssert.AreEqual(new[] { "all_in_one" }, addedSolutions);
    }

    // BUG-03: local OptionSet round-trips through Detail, Publish, and Lossless without weakening global validation.
    [TestMethod]
    public void Bug03_LocalOptionSet_RoundTripsInDetailPublishAndLossless()
    {
        var localChoices = new OptionSetMetadata { Name = "contact_grade", IsGlobal = false, OptionSetType = OptionSetType.Picklist };
        localChoices.Options.Add(new OptionMetadata(new Label("A", 1033), 100000000));
        localChoices.Options.Add(new OptionMetadata(new Label("B", 1033), 100000001));

        var f = new AuthoringFixture();
        var baseMsg = f.Service.Message;
        f.Service.Message = req => req switch
        {
            RetrieveOptionSetRequest { Name: "contact_grade" } => new RetrieveOptionSetResponse { Results = { ["OptionSetMetadata"] = localChoices } },
            RetrieveAttributeRequest { EntityLogicalName: "contact", LogicalName: "grade" } =>
                new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = new PicklistAttributeMetadata { LogicalName = "grade", OptionSet = localChoices } } },
            _ => baseMsg(req)
        };

        var s = Spec;
        var c = Field(s);
        c["kind"] = "choice";
        c.Remove("max_length");
        c["default_value"] = 100000000;
        c["source"] = JsonNode.Parse("""{"mode":"local","entity":"contact","column":"grade"}""");

        var created = f.Writer.Create(s, "Local Choice Dialog", "all_in_one", publish: false);
        Assert.AreEqual("created_unpublished", AuthoringFixture.Status(created), created.StructuredContent.ToString());

        var records = new DialogRecords(f.Service.Bundle, default);
        var detailOut = new JsonObject();
        DialogXmlReader.Describe(f.Org.Draft!, detailOut, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(detailOut["roundTripSafe"]!.GetValue<bool>(), detailOut.ToJsonString());
        var projectedSource = Field(detailOut["spec"]!.AsObject())["source"]!.AsObject();
        Assert.AreEqual("local", projectedSource["mode"]!.GetValue<string>());
        Assert.AreEqual("contact", projectedSource["entity"]!.GetValue<string>());
        Assert.AreEqual("grade", projectedSource["column"]!.GetValue<string>());

        var data = created.StructuredContent!.Value;
        var pub = f.Writer.Publish(f.Id, data.GetProperty("version").GetString()!, data.GetProperty("digest").GetString()!);
        Assert.AreEqual("published", AuthoringFixture.Status(pub), pub.StructuredContent.ToString());

        var lossless = DialogCompiler.Lossless(f.Org.Published!, DialogXmlReader.Parse(f.Org.Published!.GetAttributeValue<string>("formxml")), records);
        Assert.AreEqual("local", lossless.Tabs[0].Sections[0].Controls[0].Source!.Mode);
    }

    // BUG-04: TwoOptions (checkbox / boolean_select) accepts numeric 0/1 and round-trips existing 0/1 XML.
    [TestMethod]
    [DataRow("checkbox", 0, false)]
    [DataRow("checkbox", 1, true)]
    [DataRow("boolean_select", 0, false)]
    [DataRow("boolean_select", 1, true)]
    public void Bug04_TwoOptionsNumericDefault_RoundTripsLosslessly(string kind, int numericDefault, bool expectedBool)
    {
        var s = Spec;
        var c = Field(s);
        c["kind"] = kind;
        c.Remove("max_length");
        c["default_value"] = numericDefault;
        c["source"] = JsonNode.Parse("""{"mode":"dynamic","initializer":"App.load","options":[{"value":0,"label":"No"},{"value":1,"label":"Yes"}]}""");
        s["events"]!.AsArray().Add(JsonNode.Parse("""{"name":"onload","function":"App.load","library":"all_/test.js"}"""));

        var xml = DialogCompiler.Build(DialogCompiler.Parse(s));
        Assert.AreEqual(expectedBool ? "true" : "false", xml.Descendants("DefaultValue").Single().Value);

        // Also simulate an existing Dataverse/DDB dialog with raw numeric "0"/"1" in <DefaultValue>
        xml.Descendants("DefaultValue").Single().Value = numericDefault.ToString();
        var row = Probe.Row();
        row["uniquename"] = s["unique_name"]!.GetValue<string>();
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        row["iscustomizable"] = new BooleanManagedProperty(true);

        var detailOut = new JsonObject();
        DialogXmlReader.Describe(row, detailOut, includeXml: false, includeSpec: true);
        Assert.IsTrue(detailOut["roundTripSafe"]!.GetValue<bool>(), detailOut.ToJsonString());
        Assert.AreEqual(expectedBool, Field(detailOut["spec"]!.AsObject())["default_value"]!.GetValue<bool>());
    }

    // BUG-05: DialogEdit.Update and DialogEdit.Undo preserve structured DialogIssue diagnostics on DialogException.
    [TestMethod]
    public void Bug05_DialogEditUpdate_PreservesStructuredDialogIssueOnMergeError()
    {
        var f = new AuthoringFixture();
        Assert.AreEqual("created", AuthoringFixture.Status(f.Create()));

        // Rename an existing control id to trigger D8_MERGE DialogException inside Update
        var mutated = Spec;
        Field(mutated)["id"] = "all_renamed_control";
        var res = f.Writer.Update(f.Id, "17", mutated, "Lý do từ chối", "all_in_one", true, _tempDir);
        var data = res.StructuredContent!.Value;
        Assert.AreEqual("blocked", data.GetProperty("status").GetString());
        var diagnostics = data.GetProperty("diagnostics");
        Assert.AreEqual(JsonValueKind.Array, diagnostics.ValueKind, data.GetRawText());
        Assert.AreEqual(1, diagnostics.GetArrayLength());
        Assert.AreEqual("D8_MERGE", diagnostics[0].GetProperty("Code").GetString());
        Assert.AreEqual("/spec", diagnostics[0].GetProperty("Path").GetString());
    }

    // BUG-06: DialogMerge.Identities does not throw NullReferenceException on spacer cells without <control>.
    [TestMethod]
    public void Bug06_DialogMergeIdentities_HandlesSpacerCellWithoutNre()
    {
        var xml = DialogCompiler.Build(DialogCompiler.Parse(Spec));
        var rows = xml.Descendants("section").First().Element("rows")!;
        rows.Add(new XElement("row", new XElement("cell", new XAttribute("id", Guid.NewGuid().ToString("B").ToUpperInvariant()))));

        // Build(..., prior: xml) invokes Identities(prior); must not throw NullReferenceException.
        var rebuilt = DialogCompiler.Build(DialogCompiler.Parse(Spec), prior: xml);
        Assert.IsNotNull(rebuilt);
    }

    // BUG-07: Multi-entity lookup aggregates all distinct target views and round-trips losslessly.
    [TestMethod]
    public void Bug07_MultiEntityLookup_AggregatesAvailableViewsAndRoundTripsLosslessly()
    {
        var userDefault = Guid.NewGuid();
        var userAlt = Guid.NewGuid();
        var teamDefault = Guid.NewGuid();
        var teamAlt = Guid.NewGuid();
        var byName = new Dictionary<string, (Guid Id, string Entity)>
        {
            ["Users"] = (userDefault, "systemuser"),
            ["Managers"] = (userAlt, "systemuser"),
            ["Teams"] = (teamDefault, "team"),
            ["OwnerTeams"] = (teamAlt, "team")
        };
        var byId = byName.Values.ToDictionary(v => v.Id, v => v.Entity);

        var probe = new Probe
        {
            Query = q =>
            {
                if (q.EntityName == "savedquery")
                {
                    var nameCond = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "name");
                    if (nameCond?.Values.FirstOrDefault() is string name && byName.TryGetValue(name, out var hit))
                        return new([new Entity("savedquery", hit.Id) { ["statecode"] = new OptionSetValue(0), ["returnedtypecode"] = hit.Entity, ["querytype"] = 64 }]);
                    var idCond = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "savedqueryid");
                    if (idCond?.Values.FirstOrDefault() is Guid gid && byId.TryGetValue(gid, out var ent))
                        return new([new Entity("savedquery", gid) { ["statecode"] = new OptionSetValue(0), ["returnedtypecode"] = ent, ["querytype"] = 64 }]);
                }
                return new EntityCollection();
            }
        };

        var s = Spec;
        var c = Field(s);
        c.Remove("max_length");
        c["kind"] = "lookup";
        c["targets"] = JsonNode.Parse("""[{"entity":"systemuser","default_view":"Users","available_views":["Managers","Users"]},{"entity":"team","default_view":"Teams","available_views":["OwnerTeams","Teams"]}]""");

        var records = new DialogRecords(probe.Bundle, default);
        var xml = DialogCompiler.ResolveAndBuild(DialogCompiler.Parse(s), records);
        var expectedIds = new[] { userDefault, userAlt, teamDefault, teamAlt }.Select(x => x.ToString("B").ToUpperInvariant());
        Assert.AreEqual(string.Join(",", expectedIds), xml.Descendants("AvailableViewIds").Single().Value);

        var row = Probe.Row();
        row["uniquename"] = s["unique_name"]!.GetValue<string>();
        row["formxml"] = xml.ToString(SaveOptions.DisableFormatting);
        row["iscustomizable"] = new BooleanManagedProperty(true);

        var detailOut = new JsonObject();
        DialogXmlReader.Describe(row, detailOut, includeXml: false, includeSpec: true, records);
        Assert.IsTrue(detailOut["roundTripSafe"]!.GetValue<bool>(), detailOut.ToJsonString());
    }

    // BUG-08: DialogDelete surfaces publishNotRequired = true.
    [TestMethod]
    public async Task Bug08_DialogDelete_SurfacesPublishNotRequiredTrue()
    {
        var dialogId = Guid.NewGuid();
        var row = Probe.Row("all_del_pub");
        row.Id = dialogId;
        row["formid"] = dialogId;
        row["canbedeleted"] = new BooleanManagedProperty(true);

        var probe = new Probe
        {
            Query = q => q.EntityName == "systemform" ? new EntityCollection([row]) : new EntityCollection()
        };
        probe.Message = req => req switch
        {
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            DeleteRequest => new DeleteResponse(),
            _ => throw new NotSupportedException(req.RequestName)
        };

        var result = await DialogOperations.InvokeAsync(
            probe, "delete", null, dialogId.ToString(), null, null,
            new JsonObject { ["publish"] = false }, null,
            CancellationToken.None, () => Task.FromResult(_tempDir), AcceptElicitation);
        Assert.AreEqual("deleted", AuthoringFixture.Status(result), result.StructuredContent?.GetRawText());
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("publishNotRequired").GetBoolean());
    }

    // BUG-09: DialogCopy returns Partial copied_solution_failed before publishing when solution link fails,
    // and returns Partial copied_readback_mismatch when published readback fails.
    [TestMethod]
    public async Task Bug09_DialogCopy_FailedSolutionLinkReturnsPartialBeforePublish()
    {
        var sourceId = Guid.NewGuid();
        var copiedId = Guid.NewGuid();
        var solId = Guid.NewGuid();
        var xml = DialogCompiler.Build(DialogCompiler.Parse(Spec)).ToString(SaveOptions.DisableFormatting);
        var sourceRow = Probe.Row("all_src");
        sourceRow.Id = sourceId;
        sourceRow["formid"] = sourceId;
        sourceRow["formxml"] = xml;

        var probe = new Probe
        {
            Query = q =>
            {
                if (q.EntityName == "systemform") return new EntityCollection([sourceRow]);
                if (q.EntityName == "solution")
                    return new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "all_in_one", ["ismanaged"] = false }]);
                return new EntityCollection();
            }
        };
        probe.Message = req => req switch
        {
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            CopySystemFormRequest => new CopySystemFormResponse { Results = { ["Id"] = copiedId } },
            AddSolutionComponentRequest => throw new InvalidOperationException("Simulated solution failure"),
            PublishXmlRequest => throw new AssertFailedException("PublishXmlRequest must not run after solution link failure."),
            _ => throw new NotSupportedException(req.RequestName)
        };

        var result = await probe.Run("copy", new JsonObject { ["new_name"] = "Copied Dialog" }, id: sourceId.ToString(), solution: "all_in_one");
        Assert.AreEqual("copied_solution_failed", AuthoringFixture.Status(result), result.StructuredContent?.GetRawText());
        Assert.IsFalse(result.StructuredContent!.Value.GetProperty("published").GetBoolean());
        Assert.IsFalse(result.StructuredContent!.Value.GetProperty("isAddToSolution").GetBoolean());
    }

    [TestMethod]
    public async Task Bug09_DialogCopy_MissingPublishedReadbackReturnsPartialMismatch()
    {
        var sourceId = Guid.NewGuid();
        var copiedId = Guid.NewGuid();
        var xml = DialogCompiler.Build(DialogCompiler.Parse(Spec)).ToString(SaveOptions.DisableFormatting);
        var sourceRow = Probe.Row("all_src2");
        sourceRow.Id = sourceId;
        sourceRow["formid"] = sourceId;
        sourceRow["formxml"] = xml;

        var draftCopy = Probe.Row("all_copy2");
        draftCopy.Id = copiedId;
        draftCopy["formid"] = copiedId;
        draftCopy["formxml"] = xml;

        var probe = new Probe
        {
            Query = q =>
            {
                // Published RetrieveMultiple returns sourceRow only; copiedId is missing from published store!
                if (q.EntityName == "systemform")
                {
                    var idCond = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "formid");
                    if (idCond?.Values.FirstOrDefault() is Guid gid && gid == sourceId)
                        return new EntityCollection([sourceRow]);
                }
                return new EntityCollection();
            }
        };
        probe.Message = req => req switch
        {
            RetrieveUnpublishedMultipleRequest unpub when unpub.Query is QueryExpression uq && uq.EntityName == "systemform" =>
                new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = new EntityCollection([draftCopy]) } },
            WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
            CopySystemFormRequest => new CopySystemFormResponse { Results = { ["Id"] = copiedId } },
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new NotSupportedException(req.RequestName)
        };

        var result = await probe.Run("copy", new JsonObject { ["new_name"] = "Copied Unverified" }, id: sourceId.ToString());
        Assert.AreEqual("copied_readback_mismatch", AuthoringFixture.Status(result), result.StructuredContent?.GetRawText());
        Assert.IsFalse(result.StructuredContent!.Value.GetProperty("published").GetBoolean());
        Assert.AreEqual("mismatch", result.StructuredContent!.Value.GetProperty("readback").GetString());
    }
}
