#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog;

/// <summary>
/// Step 6A coverage for DEVKIT-DIALOGS-001 (#dialogs): L275.1 (copy, delete, set_state block)
/// and L275.2 (entity-bound dialog create/update block while keeping global dialogs working).
/// </summary>
[TestClass, DoNotParallelize]
public sealed class ManageFormFakeXrmEasyFullCoverageTests_DialogStep6A
{
    private int _waitScale;
    private string _tempDir = null!;

    [TestInitialize]
    public void Setup()
    {
        _waitScale = MetadataOperationWaitHelper.WaitScalePercent;
        MetadataOperationWaitHelper.WaitScalePercent = 0;
        _tempDir = Directory.CreateTempSubdirectory("devkit-dialog-step6a-").FullName;
    }

    [TestCleanup]
    public void Cleanup()
    {
        MetadataOperationWaitHelper.WaitScalePercent = _waitScale;
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptDelete =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                ["confirmDeleteDialog"] = JsonDocument.Parse("true").RootElement
            }
        });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> CancelDelete =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "cancel" });

    private static string DetailsStatus(CallToolResult result)
    {
        var root = result.StructuredContent!.Value;
        if (root.TryGetProperty("status", out var s)) return s.GetString()!;
        if (root.TryGetProperty("details", out var d) && d.TryGetProperty("status", out var ds)) return ds.GetString()!;
        return "";
    }

    private static XElement BuildRichDialogXml()
    {
        var xml = DialogFixtures.Gold;
        var field = xml.Descendants("control").Single(c => (string?)c.Attribute("id") == "all_reason");
        var controlUid = field.Attribute("uniqueid")!.Value;

        // Add second wizard tab with tabfooter button
        var step2Tab = new XElement("tab",
            new XAttribute("id", "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}"),
            new XAttribute("name", "all_step2"),
            new XAttribute("visible", "false"),
            new XAttribute("expanded", "true"),
            new XAttribute("verticallayout", "true"),
            new XAttribute("locklevel", "0"),
            new XElement("labels", new XElement("label", new XAttribute("description", "Step 2"), new XAttribute("languagecode", "1033"))),
            new XElement("columns",
                new XElement("column", new XAttribute("width", "100%"),
                    new XElement("sections",
                        new XElement("section",
                            new XAttribute("id", "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}"),
                            new XAttribute("name", "all_step2_sec"),
                            new XAttribute("showlabel", "false"),
                            new XAttribute("visible", "true"),
                            new XAttribute("labelwidth", "115"),
                            new XAttribute("celllabelalignment", "Left"),
                            new XAttribute("celllabelposition", "Top"),
                            new XElement("labels", new XElement("label", new XAttribute("description", "Section 2"), new XAttribute("languagecode", "1033"))),
                            new XElement("rows",
                                new XElement("row",
                                    new XElement("cell",
                                        new XAttribute("id", "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}"),
                                        new XElement("labels", new XElement("label", new XAttribute("description", "Summary"), new XAttribute("languagecode", "1033"))),
                                        new XElement("control",
                                            new XAttribute("uniqueid", "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}"),
                                            new XAttribute("id", "all_summary"),
                                            new XAttribute("classid", "{39354E4A-5015-4D74-8031-EA9EB73A1322}"),
                                            new XAttribute("isunbound", "true"))))))))),
            new XElement("tabfooter",
                new XAttribute("id", "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}"),
                new XElement("rows",
                    new XElement("row",
                        new XElement("cell",
                            new XAttribute("id", "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}"),
                            new XElement("labels", new XElement("label", new XAttribute("description", "Finish"), new XAttribute("languagecode", "1033"))),
                            new XElement("control",
                                new XAttribute("uniqueid", "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}"),
                                new XAttribute("id", "all_finish"),
                                new XAttribute("classid", "{00AD73DA-BD4D-49C6-88A8-2F4F4CAD4A20}"),
                                new XAttribute("isunbound", "true")))))));
        xml.Element("tabs")!.Add(step2Tab);

        // Add PCF controlDescription bound to all_reason
        xml.Add(new XElement("controlDescriptions",
            new XElement("controlDescription",
                new XAttribute("forControl", controlUid),
                new XElement("customControl",
                    new XAttribute("formFactor", "0"),
                    new XAttribute("name", "Sample.ReasonPcf"),
                    new XElement("parameters",
                        new XElement("value", "all_reason"))))));

        return xml;
    }

    /// <summary>Rewrites all internal XML GUIDs while keeping structure/buttons/params/events/wizard/PCF identical.</summary>
    private static string CloneXmlWithFreshIds(string xmlText)
    {
        var doc = XElement.Parse(xmlText);
        var guidMap = new Dictionary<Guid, string>();
        string Remap(string raw)
        {
            if (!Guid.TryParse(raw, out var oldId)) return raw;
            if (!guidMap.TryGetValue(oldId, out var fresh))
            {
                fresh = "{" + Guid.NewGuid().ToString("D").ToUpperInvariant() + "}";
                guidMap[oldId] = fresh;
            }
            return fresh;
        }

        foreach (var el in doc.DescendantsAndSelf())
        {
            foreach (var attr in el.Attributes())
            {
                var isIdentity = attr.Name.LocalName is "handlerUniqueId" or "uniqueid" or "forControl"
                    || (attr.Name.LocalName == "id" && el.Name.LocalName is not ("control" or "data"));
                if (isIdentity)
                    attr.Value = Remap(attr.Value);
            }
        }
        return doc.ToString(SaveOptions.DisableFormatting);
    }

    // =========================================================================
    // L275.1: Dialog copy (CopySystemFormRequest only, no manual Create fallback)
    // =========================================================================

    [TestMethod]
    public async Task L275_1_DialogCopy_SupportedCopySystemFormRequest_PreservesXmlAndDoesNotOverwriteSource()
    {
        var sourceId = Guid.NewGuid();
        var copiedId = Guid.NewGuid();
        var richXml = BuildRichDialogXml().ToString(SaveOptions.DisableFormatting);
        var sourceRow = new Entity("systemform", sourceId)
        {
            ["formid"] = sourceId,
            ["type"] = new OptionSetValue(8),
            ["name"] = "D1 Source Dialog",
            ["uniquename"] = "all_d1_source",
            ["objecttypecode"] = "none",
            ["formactivationstate"] = new OptionSetValue(0),
            ["ismanaged"] = false,
            ["iscustomizable"] = new BooleanManagedProperty(true),
            ["canbedeleted"] = new BooleanManagedProperty(true),
            ["formxml"] = richXml,
            RowVersion = "17"
        };

        var store = new Dictionary<Guid, Entity> { [sourceId] = sourceRow };
        var copyRequests = new List<CopySystemFormRequest>();
        var probe = new Probe
        {
            Query = q =>
            {
                if (q.EntityName == "systemform")
                {
                    var idCond = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "formid");
                    if (idCond != null && idCond.Values.FirstOrDefault() is Guid lookupId && store.TryGetValue(lookupId, out var hit))
                        return new EntityCollection([hit]);
                }
                return new EntityCollection();
            }
        };
        probe.Message = req =>
        {
            if (req is RetrieveUnpublishedMultipleRequest unpub && unpub.Query is QueryExpression uq)
                return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = probe.Query(uq) } };
            if (req is CopySystemFormRequest copyReq)
            {
                copyRequests.Add(copyReq);
                probe.Writes.Add("copy_system_form");
                var targetName = copyReq.Target?.GetAttributeValue<string>("name") ?? "Copied";
                var clonedRow = new Entity("systemform", copiedId)
                {
                    ["formid"] = copiedId,
                    ["type"] = new OptionSetValue(8),
                    ["name"] = targetName,
                    ["uniquename"] = "all_d1_copy",
                    ["objecttypecode"] = "none",
                    ["formactivationstate"] = new OptionSetValue(0),
                    ["ismanaged"] = false,
                    ["iscustomizable"] = new BooleanManagedProperty(true),
                    ["canbedeleted"] = new BooleanManagedProperty(true),
                    ["formxml"] = CloneXmlWithFreshIds(richXml),
                    RowVersion = "18"
                };
                store[copiedId] = clonedRow;
                return new CopySystemFormResponse { Results = { ["Id"] = copiedId } };
            }
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is PublishXmlRequest)
            {
                probe.Writes.Add("publish");
                return new PublishXmlResponse();
            }
            throw new NotSupportedException(req.RequestName);
        };

        var result = await probe.Run("copy", new JsonObject { ["new_name"] = "D1 Copy Dialog" }, id: sourceId.ToString());
        Assert.AreNotEqual(true, result.IsError, result.StructuredContent?.GetRawText());
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("copied", data.GetProperty("status").GetString());
        Assert.AreEqual(copiedId, data.GetProperty("formId").GetGuid());
        Assert.AreNotEqual(sourceId, data.GetProperty("formId").GetGuid());
        Assert.AreEqual(sourceId, data.GetProperty("sourceFormId").GetGuid());
        Assert.AreEqual("D1 Copy Dialog", data.GetProperty("name").GetString());
        Assert.AreEqual("none", data.GetProperty("objectTypeCode").GetString());
        Assert.IsTrue(data.GetProperty("xmlEquivalent").GetBoolean());
        Assert.IsTrue(data.GetProperty("published").GetBoolean());

        var preserved = data.GetProperty("preserved");
        Assert.IsTrue(preserved.GetProperty("footerButtons").GetInt32() >= 3);
        Assert.IsTrue(preserved.GetProperty("parameters").GetInt32() >= 1);
        Assert.IsTrue(preserved.GetProperty("events").GetInt32() >= 2);
        Assert.IsTrue(preserved.GetProperty("tabs").GetInt32() >= 2);
        Assert.IsTrue(preserved.GetProperty("pcfControls").GetInt32() >= 1);

        // Source D1 must remain untouched, and 0 CreateRequest calls were issued.
        Assert.AreEqual("D1 Source Dialog", sourceRow.GetAttributeValue<string>("name"));
        Assert.AreEqual(richXml, sourceRow.GetAttributeValue<string>("formxml"));
        Assert.HasCount(1, copyRequests);
        Assert.AreEqual(sourceId, copyRequests[0].SourceId);
        Assert.AreEqual(0, probe.Writes.Count(w => w == "create"));
    }

    [TestMethod]
    public async Task L275_1_DialogCopy_CopySystemFormRequestRejected_ReturnsCleanErrorAndZeroCreateCalls()
    {
        var sourceId = Guid.NewGuid();
        var sourceRow = Probe.Row("all_d1_reject");
        sourceRow.Id = sourceId;
        sourceRow["formid"] = sourceId;

        var probe = new Probe
        {
            Query = q => q.EntityName == "systemform" ? new EntityCollection([sourceRow]) : new EntityCollection(),
            Message = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                if (req is CopySystemFormRequest)
                    throw new FaultException<OrganizationServiceFault>(
                        new OrganizationServiceFault { Message = "CopySystemForm is not supported for form type 8." },
                        new FaultReason("CopySystemForm is not supported for form type 8."));
                throw new NotSupportedException(req.RequestName);
            }
        };

        var result = await probe.Run("copy", new JsonObject { ["new_name"] = "Should Not Fallback" }, id: sourceId.ToString());
        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("copy_unsupported", DetailsStatus(result));
        Assert.AreEqual(0, probe.Writes.Count(w => w == "create"));
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(2)]
    [DataRow(7)]
    public async Task L275_1_DialogCopy_NonType8Form_BlockedWithZeroWrites(int formType)
    {
        var row = Probe.Row("non_dialog", type: formType);
        row["formid"] = row.Id;
        var probe = new Probe
        {
            Query = q => q.EntityName == "systemform" ? new EntityCollection([row]) : new EntityCollection()
        };

        var result = await probe.Run("copy", new JsonObject { ["new_name"] = "Invalid Copy" }, id: row.Id.ToString());
        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("blocked_form_type", DetailsStatus(result));
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task L275_1_DialogCopy_DryRun_ZeroWrites()
    {
        var row = Probe.Row("all_d1_dry");
        row["formid"] = row.Id;
        var probe = new Probe
        {
            Dry = true,
            Query = q => q.EntityName == "systemform" ? new EntityCollection([row]) : new EntityCollection()
        };

        var result = await probe.Run("copy", new JsonObject { ["new_name"] = "Dry Copy" }, id: row.Id.ToString());
        Assert.AreEqual("not_executed", DetailsStatus(result));
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task L275_1_DialogCopy_MissingDestinationName_RejectedBeforeConnection()
    {
        var probe = new Probe();
        var result = await probe.Run("copy", new JsonObject(), id: Guid.NewGuid().ToString());
        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(0, probe.Resolutions);
        Assert.IsEmpty(probe.Writes);
    }

    // =========================================================================
    // L275.1: Dialog delete (CanBeDeleted, ismanaged, dependencies, dry_run, confirm, Envelope v2)
    // =========================================================================

    [TestMethod]
    public async Task L275_1_DialogDelete_CanBeDeletedTrueAndZeroDependencies_SavesEnvelopeV2BackupDeletesAndSupportsUndo()
    {
        var dialogId = Guid.NewGuid();
        var restoredId = Guid.NewGuid();
        var row = Probe.Row("all_deletable");
        row.Id = dialogId;
        row["formid"] = dialogId;
        row["canbedeleted"] = new BooleanManagedProperty(true);

        var deleted = false;
        Entity? restoredRow = null;
        RetrieveDependenciesForDeleteRequest? depRequest = null;
        DeleteRequest? deleteRequest = null;

        var probe = new Probe
        {
            Query = q =>
            {
                if (q.EntityName == "systemform")
                {
                    var idCond = q.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "formid");
                    if (idCond?.Values.FirstOrDefault() is Guid lookupId)
                    {
                        if (lookupId == restoredId && restoredRow != null)
                            return new EntityCollection([restoredRow]);
                        if (lookupId == dialogId && !deleted)
                            return new EntityCollection([row]);
                        return new EntityCollection();
                    }
                    return deleted ? new EntityCollection() : new EntityCollection([row]);
                }
                return new EntityCollection();
            },
            CreateHandler = e =>
            {
                restoredRow = new Entity("systemform", restoredId) { RowVersion = "18" };
                restoredRow["formid"] = restoredId;
                restoredRow["ismanaged"] = false;
                restoredRow["iscustomizable"] = new BooleanManagedProperty(true);
                foreach (var kv in e.Attributes) restoredRow[kv.Key] = kv.Value;
                return restoredId;
            }
        };
        probe.Message = req =>
        {
            if (req is RetrieveUnpublishedMultipleRequest unpub && unpub.Query is QueryExpression uq)
                return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = probe.Query(uq) } };
            if (req is RetrieveDependenciesForDeleteRequest depReq)
            {
                depRequest = depReq;
                return new RetrieveDependenciesForDeleteResponse
                {
                    Results = { ["EntityCollection"] = new EntityCollection() }
                };
            }
            if (req is WhoAmIRequest)
                return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
            if (req is DeleteRequest delReq)
            {
                deleteRequest = delReq;
                probe.Writes.Add("delete");
                deleted = true;
                return new DeleteResponse();
            }
            if (req is PublishXmlRequest)
            {
                probe.Writes.Add("publish");
                return new PublishXmlResponse();
            }
            throw new NotSupportedException(req.RequestName);
        };

        var result = await DialogOperations.InvokeAsync(
            probe, "delete", null, dialogId.ToString(), null, null, null, null,
            CancellationToken.None, () => Task.FromResult(_tempDir), AcceptDelete);

        Assert.AreNotEqual(true, result.IsError, result.StructuredContent?.GetRawText());
        var data = result.StructuredContent!.Value;
        Assert.AreEqual("deleted", data.GetProperty("status").GetString());
        Assert.AreEqual(dialogId, data.GetProperty("formId").GetGuid());
        Assert.IsNotNull(depRequest);
        Assert.AreEqual(60, depRequest!.ComponentType);
        Assert.AreEqual(dialogId, depRequest.ObjectId);
        Assert.IsNotNull(deleteRequest);
        Assert.AreEqual("systemform", deleteRequest!.Target.LogicalName);
        Assert.AreEqual(dialogId, deleteRequest.Target.Id);

        // Verify Envelope v2 backup was saved before deletion
        var backupPath = data.GetProperty("backupPath").GetString()!;
        Assert.IsTrue(File.Exists(backupPath), $"Expected Envelope v2 backup at {backupPath}");
        var envelope = JsonSerializer.Deserialize<BackupEnvelope>(File.ReadAllText(backupPath), McpUndoPipeline.EnvelopeJsonOptions)!;
        Assert.AreEqual(2, envelope.SchemaVersion);
        Assert.AreEqual("manage_ui", envelope.Tool);
        Assert.AreEqual("dialog", envelope.Resource);
        Assert.AreEqual("delete", envelope.Action);
        Assert.AreEqual(dialogId.ToString("D"), envelope.ObjectId);
        Assert.IsTrue(envelope.UndoSupported);

        // Verify undo restores the deleted dialog from the Envelope v2 backup
        var undoResult = await DialogOperations.InvokeAsync(
            probe, "undo", null, dialogId.ToString(), null, null,
            new JsonObject { ["backup_path"] = backupPath, ["publish"] = true },
            null, CancellationToken.None, () => Task.FromResult(_tempDir));
        Assert.AreNotEqual(true, undoResult.IsError, undoResult.StructuredContent?.GetRawText());
        Assert.AreEqual("restored", undoResult.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(restoredId, undoResult.StructuredContent!.Value.GetProperty("formId").GetGuid());
    }

    [TestMethod]
    [DataRow("canbedeleted_false", "blocked_protected")]
    [DataRow("managed", "blocked_managed")]
    [DataRow("non_type_8", "blocked_form_type")]
    public async Task L275_1_DialogDelete_BlockedByProtectionOrType_ZeroWrites(string scenario, string expectedStatus)
    {
        var row = Probe.Row("all_protected", type: scenario == "non_type_8" ? 2 : 8);
        row["formid"] = row.Id;
        row["ismanaged"] = scenario == "managed";
        row["canbedeleted"] = new BooleanManagedProperty(scenario != "canbedeleted_false");

        var probe = new Probe
        {
            Query = q => q.EntityName == "systemform" ? new EntityCollection([row]) : new EntityCollection()
        };

        var result = await DialogOperations.InvokeAsync(
            probe, "delete", null, row.Id.ToString(), null, null, null, null,
            CancellationToken.None, () => Task.FromResult(_tempDir), AcceptDelete);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(expectedStatus, DetailsStatus(result));
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task L275_1_DialogDelete_BlockedWhenDependenciesExist_ZeroWrites()
    {
        var row = Probe.Row("all_has_dep");
        row["formid"] = row.Id;
        row["canbedeleted"] = new BooleanManagedProperty(true);

        RetrieveDependenciesForDeleteRequest? depRequest = null;
        var probe = new Probe
        {
            Query = q => q.EntityName == "systemform" ? new EntityCollection([row]) : new EntityCollection(),
            Message = req =>
            {
                if (req is RetrieveDependenciesForDeleteRequest depReq)
                {
                    depRequest = depReq;
                    var blocker = new Entity("dependency")
                    {
                        ["dependentcomponentobjectid"] = Guid.NewGuid(),
                        ["dependentcomponenttype"] = new OptionSetValue(80)
                    };
                    return new RetrieveDependenciesForDeleteResponse
                    {
                        Results = { ["EntityCollection"] = new EntityCollection([blocker]) }
                    };
                }
                throw new NotSupportedException(req.RequestName);
            }
        };

        var result = await DialogOperations.InvokeAsync(
            probe, "delete", null, row.Id.ToString(), null, null, null, null,
            CancellationToken.None, () => Task.FromResult(_tempDir), AcceptDelete);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("blocked_dependencies", DetailsStatus(result));
        Assert.IsNotNull(depRequest);
        Assert.AreEqual(60, depRequest!.ComponentType);
        Assert.AreEqual(row.Id, depRequest.ObjectId);
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task L275_1_DialogDelete_DryRun_ZeroWrites()
    {
        var row = Probe.Row("all_dry_del");
        row["formid"] = row.Id;
        row["canbedeleted"] = new BooleanManagedProperty(true);

        var probe = new Probe
        {
            Dry = true,
            Query = q => q.EntityName == "systemform" ? new EntityCollection([row]) : new EntityCollection(),
            Message = req => req is RetrieveDependenciesForDeleteRequest
                ? new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } }
                : throw new NotSupportedException(req.RequestName)
        };

        var result = await DialogOperations.InvokeAsync(
            probe, "delete", null, row.Id.ToString(), null, null, null, null,
            CancellationToken.None, () => Task.FromResult(_tempDir), AcceptDelete);

        Assert.AreEqual("not_executed", DetailsStatus(result));
        Assert.IsEmpty(probe.Writes);
    }

    [TestMethod]
    public async Task L275_1_DialogDelete_CancelledConfirmation_ZeroWrites()
    {
        var row = Probe.Row("all_cancel_del");
        row["formid"] = row.Id;
        row["canbedeleted"] = new BooleanManagedProperty(true);

        var probe = new Probe
        {
            Query = q => q.EntityName == "systemform" ? new EntityCollection([row]) : new EntityCollection(),
            Message = req => req switch
            {
                WhoAmIRequest => new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } },
                RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
                _ => throw new NotSupportedException(req.RequestName)
            }
        };

        var result = await DialogOperations.InvokeAsync(
            probe, "delete", null, row.Id.ToString(), null, null, null, null,
            CancellationToken.None, () => Task.FromResult(_tempDir), CancelDelete);

        Assert.AreEqual("confirmation_declined", DetailsStatus(result));
        Assert.IsEmpty(probe.Writes);
        Assert.IsEmpty(Directory.GetFiles(_tempDir, "*", SearchOption.AllDirectories));
    }

    // =========================================================================
    // L275.1: set_state blocked on dialog (Main-only formactivationstate)
    // =========================================================================

    [TestMethod]
    public async Task L275_1_DialogSetState_BlockedWithZeroWrites()
    {
        var probe = new Probe();
        var ui = new ManageUiTool(probe);
        var result = await ui.InvokeAsync(
            resource: "dialog",
            action: "set_state",
            id: Guid.NewGuid().ToString(),
            payload: new JsonObject { ["state"] = "inactive" });

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("blocked_unsupported_action", DetailsStatus(result));
        StringAssert.Contains(result.StructuredContent.ToString(), "formactivationstate");
        Assert.AreEqual(0, probe.Resolutions);
        Assert.IsEmpty(probe.Writes);
    }

    // =========================================================================
    // L275.2: Entity-bound dialog blocked before write; global dialog works
    // =========================================================================

    [TestMethod]
    [DataRow("create")]
    [DataRow("update")]
    public async Task L275_2_DialogEntityBoundEntityName_BlockedBeforeWriteWithZeroWrites(string action)
    {
        var f = new AuthoringFixture();
        var ui = new ManageUiTool(f.Service);
        var payload = new JsonObject { ["spec"] = DialogCompilerTests.Spec.DeepClone() };
        if (action == "update") payload["expected_version"] = "17";

        var result = await ui.InvokeAsync(
            resource: "dialog",
            action: action,
            entity_name: "account",
            id: action == "update" ? f.Id.ToString() : null,
            name: "Entity Bound Dialog",
            solution_name: "all_in_one",
            payload: payload);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("blocked_entity_bound", DetailsStatus(result));
        StringAssert.Contains(result.StructuredContent!.Value.GetProperty("error").GetString()!, "objecttypecode='none'");
        Assert.AreEqual(0, f.Service.Resolutions);
        Assert.IsEmpty(f.Service.Writes);
    }

    [TestMethod]
    [DataRow("account")]
    [DataRow("contact")]
    public async Task L275_2_DialogEntityBoundObjectTypeCodePayload_BlockedBeforeWriteWithZeroWrites(string otc)
    {
        var f = new AuthoringFixture();
        var ui = new ManageUiTool(f.Service);
        var payload = new JsonObject
        {
            ["spec"] = DialogCompilerTests.Spec.DeepClone(),
            ["object_type_code"] = otc
        };

        var result = await ui.InvokeAsync(
            resource: "dialog",
            action: "create",
            name: "Entity Bound OTC Dialog",
            solution_name: "all_in_one",
            payload: payload);

        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual("blocked_entity_bound", DetailsStatus(result));
        StringAssert.Contains(result.StructuredContent!.Value.GetProperty("error").GetString()!, "objecttypecode='none'");
        Assert.AreEqual(0, f.Service.Resolutions);
        Assert.IsEmpty(f.Service.Writes);
    }

    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("none")]
    [DataRow("NONE")]
    public async Task L275_2_DialogCreate_GlobalEntityName_SucceedsNormally(string? entityName)
    {
        var f = new AuthoringFixture();
        var ui = new ManageUiTool(f.Service);
        var payload = new JsonObject { ["spec"] = DialogCompilerTests.Spec.DeepClone() };

        var result = await ui.InvokeAsync(
            resource: "dialog",
            action: "create",
            entity_name: entityName,
            name: "Global Dialog",
            solution_name: "all_in_one",
            payload: payload);

        Assert.AreNotEqual(true, result.IsError, result.StructuredContent?.GetRawText());
        Assert.AreEqual("created", AuthoringFixture.Status(result));
        Assert.IsFalse(f.Sent!.Contains("objecttypecode"));
        CollectionAssert.AreEqual(new[] { "create", "link", "publish" }, f.Service.Writes);
    }
}
