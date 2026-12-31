using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Messages;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDialog;

internal sealed class AuthoringFixture
{
    public Sandbox Org = new();
    public Probe Service => Org.Probe;
    public Guid Id = Guid.NewGuid();
    public string Failure = "";
    public bool Linked;
    public int PublishedReads;
    public Entity? Sent;
    public AddSolutionComponentRequest? Association;
    public string? Publication;
    public AuthoringFixture()
    {
        var query = Service.Query;
        Service.Query = q =>
        {
            if (q.EntityName == "solutioncomponent") return new(Linked ? [new Entity("solutioncomponent") { ["objectid"] = Id, ["solutionid"] = Org.Solution.Id }] : []);
            if (q.EntityName == "systemform" && Org.Published != null)
            {
                PublishedReads++;
                if (Failure == "stale" && PublishedReads == 1) return new();
                if (Failure == "mismatch") return new([Probe.Row()]);
            }
            return query(q);
        };
        Service.CreateHandler = e =>
        {
            Sent = e;
            var row = Probe.Row();
            row.Id = Id;
            foreach (var a in e.Attributes) row[a.Key] = a.Value;
            row["iscustomizable"] = new BooleanManagedProperty(true);
            Org.Draft = row;
            if (Failure == "timeout") throw new TimeoutException();
            return Failure == "empty" ? Guid.Empty : Id;
        };
        var message = Service.Message;
        Service.Message = request =>
        {
            if (request is AddSolutionComponentRequest add)
            {
                Service.Writes.Add("link");
                Association = add;
                if (Failure == "link") throw new InvalidOperationException();
                Linked = Failure != "membership";
                return new AddSolutionComponentResponse();
            }
            if (request is PublishXmlRequest publish)
            {
                Service.Writes.Add("publish");
                Publication = publish.ParameterXml;
                if (Failure == "publish") throw new TimeoutException();
                Org.Published = Org.Draft;
                return new PublishXmlResponse();
            }
            return message(request);
        };
    }
    public DialogWriter Writer => new(Service.Bundle, CancellationToken.None);
    public CallToolResult Create(bool publish = true) => Writer.Create(DialogCompilerTests.Spec, "Lý do từ chối", "all_in_one", publish);
    public static string Status(CallToolResult r) => r.StructuredContent!.Value.GetProperty("status").GetString()!;
}

[TestClass, DoNotParallelize]
public sealed class DialogCreateTests
{
    private int scale;
    [TestInitialize] public void Setup() { scale = MetadataOperationWaitHelper.WaitScalePercent; MetadataOperationWaitHelper.WaitScalePercent = 0; }
    [TestCleanup] public void Cleanup() => MetadataOperationWaitHelper.WaitScalePercent = scale;

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void CreateUsesServerIdAndReadsBack(bool publish)
    {
        var f = new AuthoringFixture();
        var result = f.Create(publish);
        Assert.AreEqual(publish ? "created" : "created_unpublished", AuthoringFixture.Status(result), result.StructuredContent.ToString());
        Assert.AreEqual(f.Id, result.StructuredContent!.Value.GetProperty("formId").GetGuid());
        CollectionAssert.AreEqual(publish ? new[] { "create", "link", "publish" } : new[] { "create", "link" }, f.Service.Writes);
        Assert.AreEqual("systemform", f.Sent!.LogicalName);
        Assert.AreEqual(8, f.Sent.GetAttributeValue<OptionSetValue>("type").Value);
        Assert.IsFalse(f.Sent.Contains("objecttypecode"));
        Assert.AreEqual(Guid.Empty, f.Sent.Id);
        Assert.AreEqual(60, f.Association!.ComponentType);
        Assert.AreEqual(f.Id, f.Association.ComponentId);
        Assert.AreEqual("all_in_one", f.Association.SolutionUniqueName);
        if (publish) Assert.AreEqual($"<importexportxml><dialogs><dialog>{f.Id:D}</dialog></dialogs></importexportxml>", f.Publication);
        Assert.AreEqual("blocked", AuthoringFixture.Status(f.Create()));
        Assert.AreEqual(1, f.Service.Writes.Count(x => x == "create"));
    }

    [TestMethod]
    [DataRow("link", "created_solution_failed", 2)]
    [DataRow("membership", "created_solution_failed", 2)]
    [DataRow("publish", "created_publish_failed", 3)]
    [DataRow("empty", "write_unknown", 1)]
    [DataRow("timeout", "write_unknown", 1)]
    [DataRow("stale", "created", 3)]
    [DataRow("mismatch", "created_readback_mismatch", 3)]
    public void PartialSuccessNeverRetriesCreate(string failure, string expected, int writes)
    {
        var f = new AuthoringFixture { Failure = failure };
        var result = f.Create();
        Assert.AreEqual(expected, AuthoringFixture.Status(result), result.StructuredContent.ToString());
        Assert.HasCount(writes, f.Service.Writes);
        Assert.AreEqual(1, f.Service.Writes.Count(w => w == "create"));
    }

    [TestMethod]
    public void PolicyAndSuppression()
    {
        var f = new AuthoringFixture();
        f.Service.Dry = true;
        Assert.AreEqual("not_executed", AuthoringFixture.Status(f.Create()));
        f.Service.Dry = false;
        f.Service.Admin = false;
        Assert.AreEqual("blocked", AuthoringFixture.Status(f.Create()));
        Assert.IsEmpty(f.Service.Writes);
        f.Service.Admin = true;
        using (PublishHelper.SuppressPublish()) Assert.AreEqual("created_unpublished", AuthoringFixture.Status(f.Create()));
        Assert.IsFalse(PublishHelper.IsPublishSuppressed);
        Assert.IsNull(f.Publication);
        var d = f.Org.Draft!;
        Assert.AreEqual("blocked", AuthoringFixture.Status(f.Writer.Publish(d.Id, "wrong", DialogRecords.Digest(d))));
        Assert.AreEqual("blocked", AuthoringFixture.Status(f.Writer.Publish(d.Id, d.RowVersion, "wrong")));
        Assert.AreEqual("published", AuthoringFixture.Status(f.Writer.Publish(d.Id, d.RowVersion, DialogRecords.Digest(d))));
    }

    [TestMethod]
    public void Create_RecognizesSolutionComponentSolutionIdAsEntityReference()
    {
        var f = new AuthoringFixture();
        var prevQuery = f.Service.Query;
        f.Service.Query = q =>
        {
            if (q.EntityName == "solutioncomponent")
                return new(f.Linked
                    ? [new Entity("solutioncomponent") { ["objectid"] = f.Id, ["solutionid"] = new EntityReference("solution", f.Org.Solution.Id) }]
                    : []);
            return prevQuery(q);
        };

        var result = f.Create(publish: true);
        Assert.IsFalse(result.IsError == true, result.StructuredContent?.GetRawText());
        Assert.AreEqual("created", AuthoringFixture.Status(result), result.StructuredContent?.GetRawText());
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("isAddToSolution").GetBoolean());
        Assert.IsTrue(result.StructuredContent!.Value.GetProperty("published").GetBoolean());
    }
}
