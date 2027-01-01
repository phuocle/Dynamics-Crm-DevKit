#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Diagnostics;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata;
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
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Helper;

[TestClass]
public class McpProgressPhase2Tests
{
    [TestMethod]
    public async Task BulkRecordDelete_EmitsProgressOnlyAfterConfirmation()
    {
        using var fake = new FakeSdkClient();
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var id3 = Guid.NewGuid();
        var meta = MakeEntityMeta("account", "accountid", "name", optimisticConcurrency: true);

        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            ExecuteTransactionRequest => new ExecuteTransactionResponse { Results = { ["Responses"] = new OrganizationResponseCollection() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection(
        [
            new Entity("account", id1) { ["name"] = "A1", ["versionnumber"] = 10L, RowVersion = "10" },
            new Entity("account", id2) { ["name"] = "A2", ["versionnumber"] = 11L, RowVersion = "11" },
            new Entity("account", id3) { ["name"] = "A3", ["versionnumber"] = 12L, RowVersion = "12" }
        ]);

        var idsElem = JsonSerializer.Deserialize<JsonElement>($"[\"{id1:D}\",\"{id2:D}\",\"{id3:D}\"]");
        var previewTrue = JsonSerializer.Deserialize<JsonElement>("true");
        var previewFalse = JsonSerializer.Deserialize<JsonElement>("false");

        // 1. Preview -> 0 notifications
        var previewSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(previewSent, "bd-prev")))
        {
            var res = await BulkRecordDelete.RunAsync(CreateBundle(fake), "account", idsElem, null, previewTrue, null, CancellationToken.None, batchSize: 2, maxParallelism: 1);
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(0, previewSent.Count);

        // 2. Declined -> 0 notifications
        var declinedSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(declinedSent, "bd-dec")))
        {
            var res = await BulkRecordDelete.RunAsync(CreateBundle(fake), "account", idsElem, null, previewFalse,
                (_, _) => Task.FromResult(new ElicitResult { Action = "decline" }), CancellationToken.None, batchSize: 2, maxParallelism: 1);
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(0, declinedSent.Count);

        // 3. Accepted -> 2 batches (0/2 -> 1/2 -> 2/2)
        var liveSent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(liveSent, "bd-live")))
        {
            var res = await BulkRecordDelete.RunAsync(CreateBundle(fake), "account", idsElem, null, previewFalse,
                (_, _) => Task.FromResult(new ElicitResult
                {
                    Action = "accept",
                    Content = new Dictionary<string, JsonElement>
                    {
                        ["confirmDelete"] = JsonSerializer.Deserialize<JsonElement>("true")
                    }
                }),
                CancellationToken.None, batchSize: 2, maxParallelism: 1);
            Assert.IsFalse(res.IsError == true);
        }
        Assert.AreEqual(3, liveSent.Count);
        CollectionAssert.AreEqual(new[] { 0f, 1f, 2f }, liveSent.Select(p => p.Progress.Progress).ToList());
        Assert.IsTrue(liveSent.All(p => p.Progress.Total == 2f));
    }

    [TestMethod]
    public void HealthCheckInspector_EmitsProgressAcrossChecksAndActiveLayers()
    {
        using var fake = new FakeSdkClient();
        var solId = Guid.NewGuid();
        var comp1 = Guid.NewGuid();
        var comp2 = Guid.NewGuid();

        fake.OnExecute = _ => new RetrieveMissingDependenciesResponse { Results = { ["EntityCollection"] = new EntityCollection() } };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is QueryExpression qe)
            {
                return qe.EntityName switch
                {
                    "solution" => new EntityCollection([new Entity("solution", solId) { ["uniquename"] = "DemoSol", ["ismanaged"] = false }]),
                    "solutioncomponent" => new EntityCollection(
                    [
                        new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(1), ["objectid"] = comp1 },
                        new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(1), ["objectid"] = comp2 }
                    ]),
                    "msdyn_componentlayer" => new EntityCollection([new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_solutionname"] = "Active" }]),
                    _ => new EntityCollection()
                };
            }
            return new EntityCollection();
        };

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "hc-1")))
        {
            var res = HealthCheckInspector.Inspect(
                fake.Client,
                McpPayload.From(new JsonObject { ["solution_name"] = "DemoSol" }),
                CancellationToken.None);
            Assert.IsFalse(res.IsError == true);
        }

        Assert.IsTrue(sent.Count >= 6, $"Expected >= 6 progress notifications, got {sent.Count}.");
        Assert.AreEqual(100f, sent[^1].Progress.Progress);
        Assert.IsTrue(sent.Any(p => (p.Progress.Message ?? "").Contains("active layers", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void HealthCheckInspector_RejectsUnknownOptionsAndMissingSolution()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        var badSeverity = HealthCheckInspector.Inspect(fake.Client,
            McpPayload.From(new JsonObject { ["severity_filter"] = "fatal" }), CancellationToken.None);
        Assert.IsTrue(badSeverity.IsError == true);
        StringAssert.Contains(HealthCheckText(badSeverity), "Invalid options.severity_filter");

        var badCheck = HealthCheckInspector.Inspect(fake.Client,
            McpPayload.From(new JsonObject { ["checks"] = new JsonArray("not_a_check") }), CancellationToken.None);
        Assert.IsTrue(badCheck.IsError == true);
        StringAssert.Contains(HealthCheckText(badCheck), "Unknown health check");

        var missingSolution = HealthCheckInspector.Inspect(fake.Client,
            McpPayload.From(new JsonObject { ["solution_name"] = "Missing" }), CancellationToken.None);
        Assert.IsTrue(missingSolution.IsError == true);
        StringAssert.Contains(HealthCheckText(missingSolution), "Solution 'Missing' was not found");

    }

    [TestMethod]
    public void HealthCheckInspector_ReportsPluginEnvironmentAndAuditFindings()
    {
        using var fake = new FakeSdkClient();
        var definitionId = Guid.NewGuid();
        var currentDefinitionId = Guid.NewGuid();
        fake.OnRetrieveMultiple = query => query is QueryExpression qe
            ? qe.EntityName switch
            {
                "sdkmessageprocessingstep" => new EntityCollection(new[]
                {
                    new Entity("sdkmessageprocessingstep", Guid.NewGuid())
                    {
                        ["name"] = "Update plugin",
                        ["filteringattributes"] = "",
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                    }
                }),
                "environmentvariabledefinition" => new EntityCollection(new[]
                {
                    new Entity("environmentvariabledefinition", definitionId)
                    {
                        ["schemaname"] = "dev_MissingValue",
                        ["displayname"] = "Missing value"
                    },
                    new Entity("environmentvariabledefinition", Guid.NewGuid())
                    {
                        ["schemaname"] = "dev_DefaultValue",
                        ["defaultvalue"] = "default"
                    },
                    new Entity("environmentvariabledefinition", currentDefinitionId)
                    {
                        ["schemaname"] = "dev_CurrentValue"
                    }
                }),
                "environmentvariablevalue" => new EntityCollection(new[]
                {
                    new Entity("environmentvariablevalue", Guid.NewGuid())
                    {
                        ["value"] = "configured",
                        ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", currentDefinitionId)
                    }
                }),
                "organization" => new EntityCollection(new[]
                {
                    new Entity("organization") { ["isauditenabled"] = false }
                }),
                "plugintracelog" => new EntityCollection(new[]
                {
                    new Entity("plugintracelog", Guid.NewGuid()) { ["exceptiondetails"] = "recent failure" }
                }),
                _ => new EntityCollection()
            }
            : new EntityCollection();

        var result = HealthCheckInspector.Inspect(fake.Client,
            McpPayload.From(new JsonObject
            {
                ["checks"] = new JsonArray("plugin_filtering", "env_vars", "audit_summary"),
                ["severity_filter"] = "warning"
            }), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, HealthCheckText(result));
        var text = HealthCheckText(result);
        StringAssert.Contains(text, "status=warnings");
        var findings = result.StructuredContent!.Value.GetRawText();
        StringAssert.Contains(findings, "Unfiltered Update plugin step");
        StringAssert.Contains(findings, "Environment variable without value");
        StringAssert.Contains(findings, "Organization auditing is disabled");
        StringAssert.Contains(findings, "Recent plugin trace exceptions");
    }

    [TestMethod]
    public void HealthCheckInspector_ReportsSkippedChecksWhenOrgQueriesFail()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = _ => throw new InvalidOperationException("offline query failure");

        var result = HealthCheckInspector.Inspect(fake.Client, McpPayload.From(null), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, HealthCheckText(result));
        var json = result.StructuredContent!.Value.GetRawText();
        StringAssert.Contains(json, "active_layers requires options.solution_name");
        StringAssert.Contains(json, "missing_dependencies requires options.solution_name");
        StringAssert.Contains(json, "plugin_filtering skipped: offline query failure");
        StringAssert.Contains(json, "env_vars skipped: offline query failure");
        StringAssert.Contains(json, "audit_summary (organization) skipped: offline query failure");
    }

    [TestMethod]
    public void HealthCheckInspector_ReportsMissingDependenciesAndAppliesErrorFilter()
    {
        using var fake = new FakeSdkClient();
        fake.OnRetrieveMultiple = query => query is QueryExpression qe && qe.EntityName == "solution"
            ? new EntityCollection(new[]
            {
                new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "CoreSol", ["friendlyname"] = "Core Solution" }
            })
            : new EntityCollection();
        fake.OnExecute = _ => new RetrieveMissingDependenciesResponse
        {
            Results =
            {
                ["EntityCollection"] = new EntityCollection(new[]
                {
                    new Entity("dependency", Guid.NewGuid())
                    {
                        ["requiredcomponenttype"] = new OptionSetValue(2),
                        ["requiredcomponentobjectid"] = Guid.NewGuid(),
                        ["requiredcomponentschemaname"] = "account.name",
                        ["dependentcomponentschemaname"] = "contoso.solution"
                    }
                })
            }
        };

        var result = HealthCheckInspector.Inspect(fake.Client,
            McpPayload.From(new JsonObject
            {
                ["solution_name"] = "CoreSol",
                ["checks"] = new JsonArray("missing_dependencies"),
                ["severity_filter"] = "error"
            }), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, HealthCheckText(result));
        StringAssert.Contains(HealthCheckText(result), "status=critical");
        var json = result.StructuredContent!.Value.GetRawText();
        StringAssert.Contains(json, "Missing dependency: account.name");
        StringAssert.Contains(json, "contoso.solution");
        StringAssert.Contains(json, "\"severityFilter\":\"error\"");
    }

    [TestMethod]
    public void HealthCheckInspector_EnrichesMissingDependenciesWithResolvedNamesTypesAndManagedState()
    {
        using var fake = new FakeSdkClient();
        var fspId = Guid.NewGuid();
        var formId = Guid.NewGuid();
        var dataSourceId = Guid.NewGuid();
        var virtualTableId = Guid.NewGuid();
        var managedBaseSolId = Guid.NewGuid();

        fake.OnRetrieveMultiple = query =>
        {
            if (query is not QueryExpression qe)
                return new EntityCollection();

            return qe.EntityName switch
            {
                "solution" when qe.ColumnSet.Columns.Contains("uniquename") => new EntityCollection(new[]
                {
                    new Entity("solution", Guid.NewGuid()) { ["uniquename"] = "abiz_union_hub", ["friendlyname"] = "Union Hub" }
                }),
                "solution" => new EntityCollection(new[]
                {
                    new Entity("solution", managedBaseSolId) { ["ismanaged"] = true }
                }),
                "fieldsecurityprofile" => new EntityCollection(new[]
                {
                    new Entity("fieldsecurityprofile", fspId) { ["name"] = "Union Hub Admins", ["ismanaged"] = false }
                }),
                "systemform" => new EntityCollection(new[]
                {
                    new Entity("systemform", formId) { ["name"] = "Member Main Form", ["objecttypecode"] = "abiz_member", ["ismanaged"] = false }
                }),
                "solutioncomponentdefinition" => new EntityCollection(new[]
                {
                    new Entity("solutioncomponentdefinition", Guid.NewGuid())
                    {
                        ["solutioncomponenttype"] = 183,
                        ["name"] = "EntityDataSource",
                        ["primaryentityname"] = "entitydatasource"
                    }
                }),
                "entitydatasource" => qe.ColumnSet.Columns.Contains("ismanaged")
                    ? throw new InvalidOperationException("entitydatasource does not have ismanaged")
                    : new EntityCollection(new[]
                    {
                        new Entity("entitydatasource", dataSourceId) { ["name"] = "Legacy SQL Source", ["entityname"] = "abiz_legacysql" }
                    }),
                _ => new EntityCollection()
            };
        };

        fake.OnExecute = req => req switch
        {
            RetrieveMissingDependenciesRequest => new RetrieveMissingDependenciesResponse
            {
                Results =
                {
                    ["EntityCollection"] = new EntityCollection(new[]
                    {
                        new Entity("dependency", Guid.NewGuid())
                        {
                            ["requiredcomponenttype"] = new OptionSetValue(70),
                            ["requiredcomponentobjectid"] = fspId,
                            ["dependentcomponenttype"] = new OptionSetValue(60),
                            ["dependentcomponentobjectid"] = formId
                        },
                        new Entity("dependency", Guid.NewGuid())
                        {
                            ["requiredcomponenttype"] = new OptionSetValue(183),
                            ["requiredcomponentobjectid"] = dataSourceId,
                            ["requiredcomponentbasesolutionid"] = managedBaseSolId,
                            ["dependentcomponenttype"] = new OptionSetValue(1),
                            ["dependentcomponentobjectid"] = virtualTableId,
                            ["dependentcomponentschemaname"] = "abiz_virtualmember"
                        }
                    })
                }
            },
            _ => new OrganizationResponse()
        };

        var result = HealthCheckInspector.Inspect(fake.Client,
            McpPayload.From(new JsonObject
            {
                ["solution_name"] = "abiz_union_hub",
                ["checks"] = new JsonArray("missing_dependencies")
            }), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, HealthCheckText(result));
        var root = result.StructuredContent!.Value;
        var details = root.TryGetProperty("details", out var d) ? d : root;
        var findings = details.GetProperty("findings");
        Assert.AreEqual(2, findings.GetArrayLength());

        var first = findings[0];
        StringAssert.Contains(first.GetProperty("title").GetString(), "Union Hub Admins");
        StringAssert.Contains(first.GetProperty("detail").GetString(), "abiz_member / Member Main Form");
        StringAssert.Contains(first.GetProperty("detail").GetString(), "unmanaged");
        var m0 = first.GetProperty("metadata");
        Assert.AreEqual(70, m0.GetProperty("requiredComponentType").GetInt32());
        Assert.AreEqual("FieldSecurityProfile", m0.GetProperty("requiredComponentTypeName").GetString());
        Assert.AreEqual(fspId, m0.GetProperty("requiredObjectId").GetGuid());
        Assert.AreEqual("Union Hub Admins", m0.GetProperty("requiredDisplayName").GetString());
        Assert.AreEqual("Union Hub Admins", m0.GetProperty("requiredSchemaName").GetString());
        Assert.AreEqual(60, m0.GetProperty("dependentComponentType").GetInt32());
        Assert.AreEqual("SystemForm", m0.GetProperty("dependentComponentTypeName").GetString());
        Assert.AreEqual(formId, m0.GetProperty("dependentObjectId").GetGuid());
        Assert.AreEqual("abiz_member / Member Main Form", m0.GetProperty("dependentDisplayName").GetString());
        Assert.AreEqual("Member Main Form", m0.GetProperty("dependentSchemaName").GetString());
        Assert.IsFalse(m0.GetProperty("isManaged").GetBoolean());

        var second = findings[1];
        StringAssert.Contains(second.GetProperty("title").GetString(), "Legacy SQL Source");
        StringAssert.Contains(second.GetProperty("detail").GetString(), "managed");
        var m1 = second.GetProperty("metadata");
        Assert.AreEqual(183, m1.GetProperty("requiredComponentType").GetInt32());
        Assert.AreEqual("EntityDataSource", m1.GetProperty("requiredComponentTypeName").GetString());
        Assert.AreEqual(dataSourceId, m1.GetProperty("requiredObjectId").GetGuid());
        Assert.AreEqual("Legacy SQL Source", m1.GetProperty("requiredDisplayName").GetString());
        Assert.AreEqual("abiz_legacysql", m1.GetProperty("requiredSchemaName").GetString());
        Assert.AreEqual(1, m1.GetProperty("dependentComponentType").GetInt32());
        Assert.AreEqual("Entity", m1.GetProperty("dependentComponentTypeName").GetString());
        Assert.AreEqual(virtualTableId, m1.GetProperty("dependentObjectId").GetGuid());
        Assert.AreEqual("abiz_virtualmember", m1.GetProperty("dependentSchemaName").GetString());
        Assert.IsTrue(m1.GetProperty("isManaged").GetBoolean());
    }

    private static string HealthCheckText(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text));

    [TestMethod]
    public void ImpactAnalysisTool_Emits8StepScanProgress()
    {
        using var fake = new FakeSdkClient();
        var meta = MakeEntityMeta("account", "accountid", "name", optimisticConcurrency: true);

        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { meta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            RetrieveDependenciesForDeleteRequest => new RetrieveDependenciesForDeleteResponse { Results = { ["EntityCollection"] = new EntityCollection() } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "imp-8")))
        {
            var res = ImpactAnalysisTool.Inspect(CreateBundle(fake), "account", null, McpPayload.From(null), CancellationToken.None);
            Assert.IsFalse(res.IsError == true);
        }

        Assert.AreEqual(8, sent.Count);
        CollectionAssert.AreEqual(new[] { 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f }, sent.Select(p => p.Progress.Progress).ToList());
        Assert.IsTrue(sent.All(p => p.Progress.Total == 8f));
    }

    [TestMethod]
    public async Task CrossEnvDiffTool_SolutionScope_EmitsProgressAcrossTwoOrgsAndActiveLayers()
    {
        using var srcFake = new FakeSdkClient();
        using var dstFake = new FakeSdkClient();
        var srcSolId = Guid.NewGuid();
        var dstSolId = Guid.NewGuid();
        var compId = Guid.NewGuid();

        srcFake.OnRetrieveMultiple = q => q is QueryExpression qe
            ? qe.EntityName switch
            {
                "solution" => new EntityCollection([new Entity("solution", srcSolId) { ["uniquename"] = "DemoSol", ["version"] = "1.0.0.0", ["ismanaged"] = false }]),
                "solutioncomponent" => new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(1), ["objectid"] = compId }]),
                _ => new EntityCollection()
            }
            : new EntityCollection();

        dstFake.OnRetrieveMultiple = q => q is QueryExpression qe
            ? qe.EntityName switch
            {
                "solution" => new EntityCollection([new Entity("solution", dstSolId) { ["uniquename"] = "DemoSol", ["version"] = "1.0.0.0", ["ismanaged"] = true }]),
                "solutioncomponent" => new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["componenttype"] = new OptionSetValue(1), ["objectid"] = compId }]),
                "msdyn_componentlayer" => new EntityCollection([new Entity("msdyn_componentlayer", Guid.NewGuid()) { ["msdyn_solutionname"] = "Active" }]),
                _ => new EntityCollection()
            }
            : new EntityCollection();

        var resolver = new MultiResolver(
            CreateBundle(srcFake, envId: "1"),
            CreateBundle(dstFake, envId: "2"));

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "diff-1")))
        {
            var res = await CrossEnvDiffTool.InspectAsync(
                resolver, "1", "DemoSol",
                McpPayload.From(new JsonObject { ["compare_env"] = "2", ["scope"] = "solution", ["include_active_layers"] = true }),
                CancellationToken.None);
            Assert.IsFalse(res.IsError == true);
        }

        Assert.IsTrue(sent.Count >= 5, $"Expected >= 5 progress notifications, got {sent.Count}.");
        Assert.AreEqual(100f, sent[^1].Progress.Progress);
        Assert.IsTrue(sent.Any(p => (p.Progress.Message ?? "").Contains("active layers", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void ManageDeletedRecordsTool_MultiRestore_EmitsProgress()
    {
        using var fake = new FakeSdkClient();
        var meta = MakeEntityMeta("account", "accountid", "name", optimisticConcurrency: true);
        fake.OnExecute = req => req switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse { Results = { ["EntityMetadata"] = new[] { meta } } },
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        var sent = new List<ProgressNotificationParams>();
        using (McpProgressContext.Begin(CreateReporter(sent, "del-res")))
        {
            var tool = new ManageDeletedRecordsTool(fake.Client, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null);
            var res = tool.manage_deleted_records(
                action: "undo",
                entity_name: "account",
                record_ids: [Guid.NewGuid().ToString("D"), Guid.NewGuid().ToString("D")],
                name_prefix: "");
            Assert.IsFalse(res.IsError == true);
        }

        Assert.AreEqual(3, sent.Count);
        CollectionAssert.AreEqual(new[] { 0f, 1f, 2f }, sent.Select(p => p.Progress.Progress).ToList());
        Assert.IsTrue(sent.All(p => p.Progress.Total == 2f));
    }

    private static McpProgressReporter CreateReporter(List<ProgressNotificationParams> sink, string token) =>
        new((p, _) => { sink.Add(p); return Task.CompletedTask; }, new ProgressToken(token), minIntervalMs: 0);

    private static EntityMetadata MakeEntityMeta(string logicalName, string primaryId, string primaryName, bool optimisticConcurrency)
    {
        var meta = new EntityMetadata { LogicalName = logicalName, SchemaName = logicalName, MetadataId = Guid.NewGuid() };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(meta, primaryId);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryNameAttribute))!.SetValue(meta, primaryName);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsOptimisticConcurrencyEnabled))!.SetValue(meta, optimisticConcurrency);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, Array.Empty<AttributeMetadata>());
        return meta;
    }

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false, string envId = "default") =>
        new(envId, fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu01-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU01 Test";
        public string ConnectedOrgUniqueName => "wu01test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }

    private sealed class MultiResolver(ConnectionBundle first, ConnectionBundle second) : IMcpConnectionResolver
    {
        public string StartupEnvId => first.EnvId;
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token) =>
            Task.FromResult(string.Equals(env, second.EnvId, StringComparison.OrdinalIgnoreCase) ? second : first);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
        public IDisposable BeginInvocation() => new Lease();
        private sealed class Lease : IDisposable { public void Dispose() { } }
    }
}
