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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageForm;

[TestClass]
public sealed class FormDeleteTests
{
    private const string Table = "all_form_delete_fixture";
    private const string OriginalXml = """
        <form>
          <DisplayConditions FallbackForm="true" Order="2">
            <Role Id="{22222222-2222-2222-2222-222222222222}" />
          </DisplayConditions>
        </form>
        """;

    [TestMethod]
    public async Task HonorsServerDryRun()
    {
        using var probe = new Probe(dryRun: true);
        var result = Output(await probe.Invoke(null), "not_executed");
        Assert.AreEqual(probe.FormId, result.GetProperty("formId").GetGuid());
        Assert.AreEqual(Table, result.GetProperty("entity").GetString());
        Assert.AreEqual(60, result.GetProperty("dependencyCheck").GetProperty("componentType").GetInt32());
        Assert.AreEqual(0, result.GetProperty("dependencyCheck").GetProperty("count").GetInt32());
        Assert.IsFalse(result.GetProperty("published").GetBoolean());
        Assert.AreEqual(1, probe.DependencyReads);
        Assert.HasCount(0, probe.Writes);
        Assert.HasCount(0, probe.Backups());
    }

    [TestMethod]
    [DataRow("managed", "blocked_managed")]
    [DataRow("unknown-managed", "managed_status_unknown")]
    [DataRow("other-type", "blocked_form_type")]
    [DataRow("dialog", "blocked_form_type")]
    [DataRow("default", "blocked_default")]
    [DataRow("protected", "blocked_protected")]
    public async Task RejectsProtectedTargetsAtInitialLookup(string scenario, string status)
    {
        using var probe = new Probe { Scenario = scenario };
        Output(await probe.Delete(false), status, error: true);
        Assert.AreEqual(1, probe.Lookups);
        Assert.AreEqual(0, probe.TableReads);
        Assert.AreEqual(0, probe.DependencyReads);
        Assert.AreEqual(0, probe.WorkspaceReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow("last-form", "blocked_last_form")]
    [DataRow("last-active", "blocked_last_active")]
    [DataRow("last-fallback", "blocked_last_fallback")]
    [DataRow("unpublished", "blocked_unpublished")]
    [DataRow("changed-protection", "blocked_managed")]
    public async Task RejectsUnsafeTableOrDraftBeforeCheckingDependencies(string scenario, string status)
    {
        using var probe = new Probe { Scenario = scenario };
        Output(await probe.Delete(false), status, error: true);
        Assert.AreEqual(0, probe.DependencyReads);
        Assert.AreEqual(0, probe.WorkspaceReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow(false, 1)]
    [DataRow(true, 0)]
    public async Task RejectsDependenciesAndIncompleteResults(bool more, int count)
    {
        using var probe = new Probe { DependencyCount = count, MoreDependencies = more };
        var details = Output(await probe.Delete(false), "blocked_dependencies", error: true).GetProperty("dependencyCheck");
        Assert.AreEqual(count, details.GetProperty("count").GetInt32());
        Assert.AreEqual(more, details.GetProperty("hasMore").GetBoolean());
        if (count == 1)
            Assert.AreEqual(probe.DependentId, details.GetProperty("dependencies")[0].GetProperty("dependent").GetProperty("objectId").GetGuid());
        Assert.AreEqual(0, probe.WorkspaceReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    [DataRow("dependency-response")]
    [DataRow("row-version")]
    [DataRow("backup")]
    public async Task StopsWhenDependencyCheckVersionOrBackupFails(string scenario)
    {
        using var probe = new Probe { Scenario = scenario };
        var result = await probe.Delete(false);
        Assert.IsTrue(result.IsError == true);
        Assert.AreEqual(scenario == "backup" ? 1 : 0, probe.WorkspaceReads);
        Assert.HasCount(0, probe.Writes);
    }

    [TestMethod]
    public async Task BacksUpExactFormXmlBeforeDeletingByGuidAndVerifiesAfterScopedPublish()
    {
        using var probe = new Probe();
        var result = Output(await probe.Delete(false), "deleted");
        var request = (DeleteRequest)probe.Writes[0];
        Assert.AreEqual("systemform", request.Target.LogicalName);
        Assert.AreEqual(probe.FormId, request.Target.Id);
        Assert.AreEqual("813", request.Target.RowVersion);
        Assert.AreEqual(ConcurrencyBehavior.IfRowVersionMatches, request.ConcurrencyBehavior);
        StringAssert.Contains(((PublishXmlRequest)probe.Writes[1]).ParameterXml, $"<entity>{Table}</entity>");
        Assert.AreEqual(2, probe.Lookups); // Original GUID lookup and published readback.
        Assert.HasCount(2, probe.Writes);
        Assert.IsTrue(result.GetProperty("published").GetBoolean());
        var path = result.GetProperty("backupPath").GetString()!;
        Assert.AreEqual(probe.BackupAtDelete, path);
        StringAssert.EndsWith(path, "-delete.formxml.json");
        using var backup = JsonDocument.Parse(File.ReadAllText(path));
        Assert.AreEqual(2, backup.RootElement.GetProperty("schemaVersion").GetInt32());
        var data = backup.RootElement.GetProperty("data");
        Assert.AreEqual(OriginalXml, data.GetProperty("formxml").GetString());
        Assert.AreEqual(probe.FormId, data.GetProperty("formId").GetGuid());
    }

    [TestMethod]
    [DataRow("delete", "delete_unconfirmed", 1, false)]
    [DataRow("publish", "deleted_publish_failed", 2, false)]
    [DataRow("readback", "delete_readback_mismatch", 2, true)]
    public async Task ReportsPartialOutcomesWithBackupAndWithoutRetrying(string scenario, string status, int writes, bool published)
    {
        using var probe = new Probe { Scenario = scenario };
        var result = Output(await probe.Delete(false), status, error: true);
        Assert.HasCount(writes, probe.Writes);
        Assert.AreEqual(probe.BackupAtDelete, result.GetProperty("backupPath").GetString());
        Assert.AreEqual(published, result.GetProperty("published").GetBoolean());
    }

    [TestMethod]
    public async Task RejectsInvalidGuidAndPayloadBeforeQueryingDataverse()
    {
        using var probe = new Probe();
        foreach (var id in new[] { null, "not-a-guid", Guid.Empty.ToString() })
        {
            var result = await probe.Tool.InvokeAsync(resource: "form", action: "delete", id: id);
            Assert.IsTrue(result.IsError == true);
            StringAssert.Contains(Message(result), "non-empty Main Form GUID");
        }

        foreach (var payload in new[] { """{"dry_run":"false"}""", """{"dry_run":null}""", """{"state":"inactive"}""" })
            Assert.IsTrue((await probe.Invoke(JsonNode.Parse(payload)!.AsObject())).IsError == true);
        var withName = await probe.Tool.InvokeAsync(resource: "form", action: "delete", id: probe.FormId.ToString(), name: "Target");
        StringAssert.Contains(Message(withName), "selects by GUID");
        Assert.AreEqual(0, probe.Lookups);
    }

    private static JsonElement Output(CallToolResult result, string status, bool error = false)
    {
        Assert.AreEqual(error, result.IsError == true, Message(result));
        var content = result.StructuredContent!.Value;
        if (content.TryGetProperty("details", out var details))
            content = details;
        Assert.AreEqual(status, content.GetProperty("status").GetString());
        return content;
    }

    private static string Message(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    private sealed class Probe : IDisposable
    {
        private readonly DirectoryInfo _workspace = Directory.CreateTempSubdirectory("devkit-form-delete-");
        private readonly FakeSdkClient _fake = new();
        private readonly Guid _peerId = Guid.NewGuid();
        private readonly ConnectionBundle _connection;
        private bool _deleted;
        public ManageUiTool Tool { get; }
        public Guid FormId { get; } = Guid.NewGuid();
        public Guid DependentId { get; } = Guid.NewGuid();
        public string? Scenario { get; init; }
        public int DependencyCount { get; init; }
        public bool MoreDependencies { get; init; }
        public int Lookups { get; private set; }
        public int TableReads { get; private set; }
        public int DependencyReads { get; private set; }
        public int WorkspaceReads { get; private set; }
        public string? BackupAtDelete { get; private set; }
        public List<OrganizationRequest> Writes { get; } = [];

        public Probe(bool dryRun = false)
        {
            _connection = new ConnectionBundle("default", _fake.Client, dryRun, null, _fake.Client, _fake.Client, null!, null!, null!);
            Tool = new ManageUiTool(new Resolver(_connection));
            _fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                    return new EntityCollection([new Entity("role") { ["name"] = "System Administrator" }]);
                var lookup = (QueryExpression)query;
                Assert.AreEqual("systemform", lookup.EntityName);
                if (lookup.TopCount != 1)
                    return ReadTable(lookup, unpublished: false);
                Lookups++;
                Assert.AreEqual("formid", lookup.Criteria.Conditions.Single().AttributeName);
                Assert.AreEqual(FormId, lookup.Criteria.Conditions.Single().Values[0]);
                return new EntityCollection(_deleted && Scenario != "readback" ? [] : [Target(unpublished: false)]);
            };
            _fake.OnExecute = request =>
            {
                switch (request)
                {
                    case WhoAmIRequest:
                        return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                    case RetrieveUnpublishedMultipleRequest drafts:
                        return new RetrieveUnpublishedMultipleResponse { Results = { ["EntityCollection"] = ReadTable((QueryExpression)drafts.Query, true) } };
                    case RetrieveDependenciesForDeleteRequest dependencies:
                        DependencyReads++;
                        Assert.AreEqual(60, dependencies.ComponentType);
                        Assert.AreEqual(FormId, dependencies.ObjectId);
                        if (Scenario == "dependency-response")
                            return new RetrieveDependenciesForDeleteResponse();
                        Entity[] rows = DependencyCount == 0 ? [] : [new Entity("dependency")
                        {
                            ["dependentcomponentobjectid"] = DependentId,
                            ["dependentcomponenttype"] = new OptionSetValue(80)
                        }];
                        return new RetrieveDependenciesForDeleteResponse
                        {
                            Results = { ["EntityCollection"] = new EntityCollection(rows) { MoreRecords = MoreDependencies } }
                        };
                    case DeleteRequest delete:
                        Writes.Add(delete);
                        BackupAtDelete = Backups().Single();
                        if (Scenario == "delete")
                            throw new InvalidOperationException("Simulated row-version conflict.");
                        _deleted = true;
                        return new DeleteResponse();
                    case RetrieveEntityRequest read:
                        return TestMetadata.PublishedTable(read);
                    case PublishXmlRequest publish:
                        Writes.Add(publish);
                        if (Scenario == "publish")
                            throw new InvalidOperationException("Simulated publish failure.");
                        return new PublishXmlResponse();
                    default:
                        throw new AssertFailedException($"Unexpected SDK request {request.RequestName}.");
                }
            };
        }

        private Entity Target(bool unpublished) => new("systemform", FormId)
        {
            RowVersion = Scenario == "row-version" ? null : "813",
            ["name"] = "Target",
            ["objecttypecode"] = Table,
            ["type"] = new OptionSetValue(Scenario == "other-type" ? 0 : Scenario == "dialog" ? 8 : 2),
            ["ismanaged"] = Scenario == "unknown-managed" ? null : Scenario == "managed" || (unpublished && Scenario == "changed-protection"),
            ["isdefault"] = Scenario == "default",
            ["canbedeleted"] = new BooleanManagedProperty(Scenario != "protected"),
            ["formactivationstate"] = new OptionSetValue(1),
            ["componentstate"] = new OptionSetValue(unpublished && Scenario == "unpublished" ? 1 : 0),
            ["formxml"] = OriginalXml
        };

        private EntityCollection ReadTable(QueryExpression query, bool unpublished)
        {
            TableReads++;
            Assert.AreEqual(Table, query.Criteria.Conditions.Single(c => c.AttributeName == "objecttypecode").Values[0]);
            Assert.AreEqual(2, query.Criteria.Conditions.Single(c => c.AttributeName == "type").Values[0]);
            var target = Target(unpublished);
            return new EntityCollection(Scenario == "last-form" ? [target] : [target, new Entity("systemform", _peerId)
            {
                ["type"] = new OptionSetValue(2),
                ["formactivationstate"] = new OptionSetValue(Scenario == "last-active" ? 0 : 1),
                ["formxml"] = Scenario == "last-fallback" ? "<form/>" : OriginalXml
            }]);
        }

        public Task<CallToolResult> Invoke(JsonObject? payload) =>
            Tool.InvokeAsync(resource: "form", action: "delete", id: FormId.ToString("D"), payload: payload);

        public Task<CallToolResult> Delete(bool dryRun) => FormDelete.RunAsync(_connection, FormId, dryRun, () =>
        {
            WorkspaceReads++;
            if (Scenario == "backup")
            {
                var file = Path.Combine(_workspace.FullName, "not-a-directory");
                File.WriteAllText(file, "");
                return Task.FromResult(file);
            }
            return Task.FromResult(_workspace.FullName);
        }, CancellationToken.None,
            (_, _) => Task.FromResult(new ModelContextProtocol.Protocol.ElicitResult
            {
                Action = "accept",
                Content = new Dictionary<string, System.Text.Json.JsonElement> { ["confirmDeleteForm"] = System.Text.Json.JsonDocument.Parse("true").RootElement }
            }));

        public string[] Backups() => Directory.GetFiles(_workspace.FullName, "*-delete.formxml.json", SearchOption.AllDirectories);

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
