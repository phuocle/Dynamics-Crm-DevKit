#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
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
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageForm;

[TestClass]
public sealed class FormSetRolesTests
{
    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public async Task DryRunShowsRoleDiffWithoutWritingOrResolvingWorkspace(bool dryRun, bool serverDryRun)
    {
        using var probe = new Probe(serverDryRun);
        var result = await probe.Apply(dryRun, [probe.NewRoleId]);
        var output = Output(result, "not_executed");
        Assert.AreEqual(probe.NewRoleId, output.GetProperty("rolesAdded")[0].GetProperty("roleId").GetGuid());
        Assert.AreEqual("New Role", output.GetProperty("rolesAdded")[0].GetProperty("name").GetString());
        Assert.AreEqual(probe.OldRoleId, output.GetProperty("rolesRemoved")[0].GetProperty("roleId").GetGuid());
        Assert.AreEqual("Old Role", output.GetProperty("rolesRemoved")[0].GetProperty("name").GetString());
        Assert.IsTrue(output.GetProperty("isFallback").GetBoolean());
        Assert.IsFalse(output.GetProperty("published").GetBoolean());
        Assert.HasCount(0, probe.Writes);
        Assert.AreEqual(0, probe.WorkspaceReads);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SavesBackupAndChangesOnlySelectorsWithRowVersion(bool everyone)
    {
        using var probe = new Probe();
        HashSet<Guid> desired = everyone ? [] : [probe.NewRoleId];
        var output = Output(await probe.Apply(false, desired), "updated");
        var update = (UpdateRequest)probe.Writes[0];
        var publish = (PublishXmlRequest)probe.Writes[1];
        Assert.HasCount(2, probe.Writes);
        Assert.AreEqual(probe.FormId, update.Target.Id);
        Assert.HasCount(1, update.Target.Attributes);
        Assert.AreEqual("813", update.Target.RowVersion);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, update.ConcurrencyBehavior);
        StringAssert.Contains(publish.ParameterXml, "<entity>all_form_roles_fixture</entity>");
        var expected = XElement.Parse(probe.OriginalXml);
        var actual = XElement.Parse(update.Target.GetAttributeValue<string>("formxml"));
        var conditions = actual.Element("DisplayConditions")!;
        Assert.AreEqual("true", conditions.Attribute("FallbackForm")!.Value);
        Assert.AreEqual("3", conditions.Attribute("Order")!.Value);
        Assert.AreEqual(everyone, conditions.Element("Everyone") != null);
        CollectionAssert.AreEqual(desired.ToArray(), conditions.Elements("Role")
            .Select(role => Guid.Parse(role.Attribute("Id")!.Value)).ToArray());
        expected.Element("DisplayConditions")!.Remove();
        conditions.Remove();
        Assert.IsTrue(XNode.DeepEquals(expected, actual));
        var path = output.GetProperty("backupPath").GetString();
        Assert.AreEqual(probe.BackupAtUpdate, path);
        using var backup = JsonDocument.Parse(File.ReadAllText(path!));
        Assert.AreEqual(probe.OriginalXml, backup.RootElement.GetProperty("data").GetProperty("formxml").GetString());
        Assert.IsTrue(output.GetProperty("published").GetBoolean());
    }

    [TestMethod]
    [DataRow("unpublished", "blocked_unpublished")]
    [DataRow("version", "row_version_missing")]
    public async Task BlocksUnsafeWrites(string reason, string status)
    {
        using var probe = new Probe();
        if (reason == "unpublished")
            probe.DraftXml = "<form />";
        else
            probe.RowVersion = null;
        Output(await probe.Apply(false, [probe.NewRoleId]), status, isError: true);
        Assert.HasCount(0, probe.Writes);
        Assert.AreEqual(0, probe.WorkspaceReads);
    }

    [TestMethod]
    public async Task FormattingOnlyXmlDifferencesDoNotTriggerBlockedUnpublished()
    {
        using var probe = new Probe();
        // Pretty-print + add XML declaration + reorder attributes on the draft copy (semantically identical)
        var parsed = System.Xml.Linq.XDocument.Parse(probe.OriginalXml);
        probe.DraftXml = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" + parsed.ToString(System.Xml.Linq.SaveOptions.None);

        var output = Output(await probe.Apply(false, [probe.NewRoleId]), "updated");
        Assert.IsTrue(output.GetProperty("published").GetBoolean());
        Assert.HasCount(2, probe.Writes);
    }

    [TestMethod]
    public async Task BlockedUnpublishedIncludesOffendingFormDetail()
    {
        using var probe = new Probe { DraftXml = "<form><tabs /></form>" };
        var result = Output(await probe.Apply(false, [probe.NewRoleId]), "blocked_unpublished", isError: true);
        var unpublished = result.GetProperty("unpublishedForms");
        Assert.AreEqual(1, unpublished.GetArrayLength());
        Assert.AreEqual(probe.FormId, unpublished[0].GetProperty("formId").GetGuid());
        Assert.AreEqual("formxml_differs", unpublished[0].GetProperty("reason").GetString());
    }

    [TestMethod]
    public async Task NoChangeAndUnresolvedDesiredRolesDoNotPublish()
    {
        using var probe = new Probe();
        Output(await probe.Apply(false, [probe.OldRoleId]), "no_changes");
        var missing = await probe.Apply(false, [Guid.NewGuid()]);
        Assert.IsTrue(missing.IsError == true);
        StringAssert.Contains(Text(missing), "Security role(s) not found");
        Assert.HasCount(0, probe.Writes);
        Assert.AreEqual(0, probe.WorkspaceReads);
    }

    [TestMethod]
    [DataRow(false, true, "updated_publish_failed")]
    [DataRow(true, false, "updated_readback_mismatch")]
    public async Task RetainsBackupWhenPublishOrReadbackFails(bool publishSucceeds, bool advancePublished, string status)
    {
        using var probe = new Probe { PublishSucceeds = publishSucceeds, AdvancePublished = advancePublished };
        var result = Output(await probe.Apply(false, [probe.NewRoleId]), status, isError: true);
        Assert.AreEqual(probe.BackupAtUpdate, result.GetProperty("backupPath").GetString());
        Assert.AreEqual(publishSucceeds, result.GetProperty("published").GetBoolean());
    }

    [TestMethod]
    public async Task RouterHonorsServerDryRunAndRejectsInvalidSetRolesPayload()
    {
        using var probe = new Probe(dryRun: true);
        var tool = new ManageUiTool(new Resolver(probe.Connection));
        var desired = new JsonObject { ["role_ids"] = new JsonArray(probe.NewRoleId.ToString()) };
        Output(await tool.InvokeAsync(resource: "form", action: " SET_ROLES ", id: probe.FormId.ToString(), payload: desired),
            "not_executed");
        var invalidPayloads = new (string JSON, string Error)[]
        {
            ("{}", "must be an array"),
            ("{\"role_ids\":[123]}", "distinct non-empty"),
            ($$"""{"role_ids":["{{probe.NewRoleId}}","{{probe.NewRoleId:B}}"]}""", "distinct non-empty"),
            ("{\"role_ids\":[],\"dry_run\":\"false\"}", "Unknown option/payload key"),
            ("{\"role_ids\":[],\"dry_run\":null}", "Unknown option/payload key")
        };
        foreach (var (json, error) in invalidPayloads)
        {
            var result = await tool.InvokeAsync(resource: "form", action: "set_roles", id: probe.FormId.ToString(),
                payload: JsonNode.Parse(json)!.AsObject());
            Assert.IsTrue(result.IsError == true);
            StringAssert.Contains(Text(result), error);
        }
        Assert.HasCount(0, probe.Writes);
    }

    private static JsonElement Output(CallToolResult result, string status, bool isError = false)
    {
        Assert.AreEqual(isError, result.IsError == true, Text(result));
        var data = result.StructuredContent!.Value;
        if (data.TryGetProperty("details", out var details))
            data = details;
        Assert.AreEqual(status, data.GetProperty("status").GetString());
        return data;
    }

    private static string Text(CallToolResult result) => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private sealed class Probe : IDisposable
    {
        private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("devkit-form-roles-");
        private readonly FakeSdkClient _fake = new();
        private string _publishedXml;
        public ConnectionBundle Connection { get; }
        public Guid FormId { get; } = Guid.NewGuid();
        public Guid OldRoleId { get; } = Guid.NewGuid();
        public Guid NewRoleId { get; } = Guid.NewGuid();
        public string OriginalXml { get; }
        public string DraftXml { get; set; }
        public string? RowVersion { get; set; } = "813";
        public bool PublishSucceeds { get; set; } = true;
        public bool AdvancePublished { get; set; } = true;
        public string? BackupAtUpdate { get; private set; }
        public int WorkspaceReads { get; private set; }
        public List<OrganizationRequest> Writes { get; } = [];

        public Probe(bool dryRun = false)
        {
            Connection = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client,
                null!, null!, null!);
            OriginalXml = $$"""
                <form showImage="true"><!-- Preserved layout -->
                  <tabs><tab name="tab_general" id="{D2B7AB0D-AD02-4B3E-9C61-C72D8D9F2A11}" showlabel="true" locklevel="0" expanded="true">
                    <columns><column width="100%"><sections /></column></columns>
                  </tab></tabs>
                  <DisplayConditions FallbackForm="true" Order="3"><Role Id="{{OldRoleId:B}}" /></DisplayConditions>
                </form>
                """;
            _publishedXml = DraftXml = OriginalXml;
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
                var request = (QueryExpression)query;
                if (request.EntityName == "role")
                {
                    var wanted = request.Criteria.Conditions.Single().Values.Cast<Guid>().ToHashSet();
                    return new EntityCollection(new[]
                    {
                        new Entity("role", OldRoleId) { ["name"] = "Old Role" },
                        new Entity("role", NewRoleId) { ["name"] = "New Role" }
                    }.Where(role => wanted.Contains(role.Id)).ToArray());
                }
                Assert.AreEqual("systemform", request.EntityName);
                return new EntityCollection([new Entity("systemform", FormId)
                {
                    ["type"] = new OptionSetValue(2),
                    ["formxml"] = _publishedXml,
                    ["objecttypecode"] = "all_form_roles_fixture",
                    ["name"] = "Test Form",
                    ["iscustomizable"] = new BooleanManagedProperty(true)
                }]);
            };
            _fake.OnExecute = request =>
            {
                switch (request)
                {
                    case WhoAmIRequest:
                        return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                    case RetrieveUnpublishedRequest unpublished:
                        Assert.AreEqual(FormId, unpublished.Target.Id);
                        return new RetrieveUnpublishedResponse
                        {
                            Results =
                            {
                                ["Entity"] = new Entity("systemform", FormId) { RowVersion = RowVersion, ["formxml"] = DraftXml }
                            }
                        };
                    case UpdateRequest update:
                        BackupAtUpdate = Directory.GetFiles(_workspace.FullName, "*-set_roles.formxml.json", SearchOption.AllDirectories).Single();
                        Writes.Add(update);
                        DraftXml = update.Target.GetAttributeValue<string>("formxml");
                        return new UpdateResponse();
                    case RetrieveEntityRequest read:
                        return TestMetadata.PublishedTable(read);
                    case PublishXmlRequest publish:
                        Writes.Add(publish);
                        if (!PublishSucceeds)
                            throw new InvalidOperationException("Simulated publish failure.");
                        if (AdvancePublished)
                            _publishedXml = DraftXml;
                        return new PublishXmlResponse();
                    default:
                        throw new AssertFailedException($"Unexpected SDK request {request.RequestName}.");
                }
            };
        }

        public Task<CallToolResult> Apply(bool dryRun, HashSet<Guid> roleIds) => FormSecurityRoles.SetAsync(
            Connection, FormId, roleIds, dryRun, () =>
            {
                WorkspaceReads++;
                return Task.FromResult(_workspace.FullName);
            }, CancellationToken.None);

        public void Dispose()
        {
            _fake.Dispose();
            _workspace.Delete(recursive: true);
        }
    }

    private sealed class Resolver(ConnectionBundle connection) : IMcpConnectionResolver
    {
        public string StartupEnvId => connection.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) => Task.FromResult(connection);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
