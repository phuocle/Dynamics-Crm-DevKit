#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.CrossTool
{
    [TestClass]
    public sealed class MetadataAndQueryUxTests
    {
        private readonly List<string> _filesToClean = new();

        [TestCleanup]
        public void Cleanup()
        {
            foreach (var f in _filesToClean)
            {
                try { if (File.Exists(f)) File.Delete(f); } catch { }
            }
        }

        private static string GetText(CallToolResult res) =>
            string.Join("\n", res.Content.OfType<TextContentBlock>().Select(b => b.Text));

        private static JsonElement GetStructured(CallToolResult res) =>
            JsonDocument.Parse(res.StructuredContent!.Value.GetRawText()).RootElement;

        // ── Item 1: inspect_metadata(resource="solution_components") options.component_type ──

        [TestMethod]
        public async Task SolutionComponents_ComponentTypeFilter_SingleInt_CommaString_AndArray()
        {
            var solId = Guid.NewGuid();
            var entityCompId = Guid.NewGuid();
            var wrCompId = Guid.NewGuid();
            QueryExpression? lastComponentQuery = null;

            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "solution")
                {
                    return new EntityCollection([
                        new Entity("solution", solId)
                        {
                            ["uniquename"] = "abiz_union_hub",
                            ["friendlyname"] = "Union Hub",
                            ["version"] = "1.0.0.0",
                            ["ismanaged"] = false
                        }
                    ]);
                }
                if (q is QueryExpression cqe && cqe.EntityName == "solutioncomponent")
                {
                    lastComponentQuery = cqe;
                    var all = new[]
                    {
                        new Entity("solutioncomponent", Guid.NewGuid())
                        {
                            ["objectid"] = entityCompId,
                            ["componenttype"] = new OptionSetValue(1),
                            ["rootcomponentbehavior"] = new OptionSetValue(0)
                        },
                        new Entity("solutioncomponent", Guid.NewGuid())
                        {
                            ["objectid"] = wrCompId,
                            ["componenttype"] = new OptionSetValue(61),
                            ["rootcomponentbehavior"] = new OptionSetValue(0)
                        }
                    };
                    var typeCond = cqe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "componenttype");
                    if (typeCond == null)
                        return new EntityCollection(all);
                    var allowed = typeCond.Values.Select(Convert.ToInt32).ToHashSet();
                    return new EntityCollection(all.Where(e => allowed.Contains(e.GetAttributeValue<OptionSetValue>("componenttype").Value)).ToList());
                }
                if (q is QueryExpression wqe && wqe.EntityName == "webresource")
                {
                    return new EntityCollection([
                        new Entity("webresource", wrCompId) { ["name"] = "abiz_/app.js" }
                    ]);
                }
                return new EntityCollection();
            };
            fake.OnExecute = req =>
            {
                if (req is RetrieveMetadataChangesRequest)
                {
                    var em = new EntityMetadata { MetadataId = entityCompId, LogicalName = "abiz_member" };
                    var col = new EntityMetadataCollection();
                    col.Add(em);
                    return new RetrieveMetadataChangesResponse { Results = { ["EntityMetadata"] = col } };
                }
                return new OrganizationResponse();
            };

            var bundle = new ConnectionBundle("default", fake.Client, false, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);
            var tool = new InspectMetadataTool(new SingleResolver(bundle));

            // 1. Single int
            var res1 = await tool.InvokeAsync("solution_components", "abiz_union_hub", options: new JsonObject { ["component_type"] = 1 });
            Assert.IsFalse(res1.IsError == true, GetText(res1));
            var cond1 = lastComponentQuery!.Criteria.Conditions.Single(c => c.AttributeName == "componenttype");
            Assert.AreEqual(ConditionOperator.Equal, cond1.Operator);
            Assert.AreEqual(1, cond1.Values[0]);
            var sc1 = GetStructured(res1);
            Assert.AreEqual(1, sc1.GetProperty("totalComponents").GetInt32());
            CollectionAssert.AreEqual(new[] { 1 }, sc1.GetProperty("componentTypes").EnumerateArray().Select(x => x.GetInt32()).ToArray());
            Assert.AreEqual(1, sc1.GetProperty("components").GetArrayLength());
            StringAssert.Contains(GetText(res1), "(filtered by component_type: 1)");

            // 2. Comma-separated string (with duplicates & whitespace)
            var res2 = await tool.InvokeAsync("solution_components", "abiz_union_hub", options: new JsonObject { ["component_type"] = "61, 1, 61" });
            Assert.IsFalse(res2.IsError == true, GetText(res2));
            var cond2 = lastComponentQuery!.Criteria.Conditions.Single(c => c.AttributeName == "componenttype");
            Assert.AreEqual(ConditionOperator.In, cond2.Operator);
            CollectionAssert.AreEqual(new[] { 1, 61 }, cond2.Values.Select(Convert.ToInt32).ToArray());
            Assert.AreEqual(2, GetStructured(res2).GetProperty("totalComponents").GetInt32());
            StringAssert.Contains(GetText(res2), "(filtered by component_type: 1, 61)");

            // 3. JSON array (mixed int + numeric string)
            var res3 = await tool.InvokeAsync("solution_components", "abiz_union_hub", options: new JsonObject
            {
                ["component_type"] = new JsonArray { 61, "1" }
            });
            Assert.IsFalse(res3.IsError == true, GetText(res3));
            var cond3 = lastComponentQuery!.Criteria.Conditions.Single(c => c.AttributeName == "componenttype");
            Assert.AreEqual(ConditionOperator.In, cond3.Operator);
            CollectionAssert.AreEqual(new[] { 1, 61 }, cond3.Values.Select(Convert.ToInt32).ToArray());

            // 4. Null / omitted -> unfiltered, no componentTypes property or suffix
            var res4 = await tool.InvokeAsync("solution_components", "abiz_union_hub", options: new JsonObject { ["component_type"] = null });
            Assert.IsFalse(res4.IsError == true, GetText(res4));
            Assert.IsFalse(lastComponentQuery!.Criteria.Conditions.Any(c => c.AttributeName == "componenttype"));
            Assert.IsFalse(GetStructured(res4).TryGetProperty("componentTypes", out _));
            Assert.IsFalse(GetText(res4).Contains("filtered by component_type", StringComparison.Ordinal));

            // JSON Schema treats numbers with no fractional part as integers.
            foreach (var json in new[] { "1.0", "10e-1", "0.01e2", """[1, 1.0, 1e0, "+001"]""" })
            {
                var result = await tool.InvokeAsync("solution_components", "abiz_union_hub",
                    options: new JsonObject { ["component_type"] = JsonNode.Parse(json) });
                Assert.IsFalse(result.IsError == true, GetText(result));
                Assert.AreEqual("[1]", GetStructured(result).GetProperty("componentTypes").GetRawText());
            }
            var boundary = await tool.InvokeAsync("solution_components", "abiz_union_hub",
                options: JsonNode.Parse("""{"component_type":[2147483647.0,"+002147483647"]}""")!.AsObject());
            Assert.IsFalse(boundary.IsError == true, GetText(boundary));
            Assert.AreEqual(int.MaxValue, GetStructured(boundary).GetProperty("componentTypes")[0].GetInt32());
        }

        [TestMethod]
        public async Task SolutionComponents_ComponentTypeFilter_InvalidValues_FailWithoutConnecting()
        {
            var resolveCalled = false;
            var tool = new InspectMetadataTool(new ThrowingResolver(() => resolveCalled = true));

            JsonNode?[] invalidInputs =
            [
                JsonValue.Create(0),
                JsonValue.Create(-1),
                JsonValue.Create(3_000_000_000L),
                JsonNode.Parse("2147483648.0"),
                JsonNode.Parse("1.00000000000000000000000000001"),
                JsonNode.Parse("[1, 6.15e1]"),
                JsonNode.Parse("""["9999999999"]"""),
                JsonValue.Create("2147483648"),
                JsonValue.Create("1,3000000000"),
                JsonValue.Create("1.0"),
                JsonValue.Create("abc"),
                JsonValue.Create("1,"),
                JsonValue.Create("   "),
                JsonValue.Create(true),
                new JsonArray(),
                new JsonArray { 0 },
                new JsonArray { "bad" },
                new JsonArray { true },
                new JsonArray { new JsonObject() },
                new JsonObject()
            ];

            foreach (var bad in invalidInputs)
            {
                var res = await tool.InvokeAsync("solution_components", "abiz_union_hub", options: new JsonObject { ["component_type"] = bad });
                Assert.IsTrue(res.IsError == true, $"Expected error for component_type={bad?.ToJsonString()}");
                StringAssert.Contains(GetText(res), "options.component_type");
            }
            Assert.IsFalse(resolveCalled, "Invalid component_type should fail before resolving Dataverse connection.");
        }

        [TestMethod]
        [DataRow("component_layers")]
        [DataRow("dependencies")]
        public async Task InspectMetadata_SingleComponent_AcceptsIntegralJsonNumbers(string resource)
        {
            var tool = new InspectMetadataTool(new ThrowingResolver(() => Assert.Fail("Unexpected connection")));
            foreach (var json in new[] { "61.0", "61e0", "2147483647.0" })
            {
                var result = await tool.InvokeAsync(resource, options: new JsonObject { ["component_type"] = JsonNode.Parse(json) });
                // The missing object_id is checked only after component_type has passed.
                StringAssert.Contains(GetText(result), "options.object_id");
            }
        }

        [TestMethod]
        [DataRow("component_layers")]
        [DataRow("dependencies")]
        public async Task InspectMetadata_SingleComponent_RejectsListsBeforeConnecting(string resource)
        {
            var tool = new InspectMetadataTool(new ThrowingResolver(() => Assert.Fail("Unexpected connection")));
            foreach (var value in new JsonNode[] { "1,60", new JsonArray(1, 60) })
            {
                var result = await tool.InvokeAsync(resource, options: new JsonObject
                {
                    ["component_type"] = value,
                    ["object_id"] = Guid.NewGuid().ToString()
                });
                Assert.IsTrue(result.IsError);
                StringAssert.Contains(GetText(result), "options.component_type");
            }
        }

        [TestMethod]
        public void InspectMetadata_Schema_DocumentsComponentTypeForSolutionComponents()
        {
            var method = typeof(InspectMetadataTool).GetMethod(nameof(InspectMetadataTool.InvokeAsync))!;
            var tool = McpServerTool.Create(method, _ => new InspectMetadataTool(new ThrowingResolver(() => { })));
            McpInputSchemaEnricher.Enrich(tool.ProtocolTool);
            using var doc = JsonDocument.Parse(tool.ProtocolTool.InputSchema.GetRawText());
            var desc = doc.RootElement.GetProperty("properties").GetProperty("options").GetProperty("properties")
                .GetProperty("component_type").GetProperty("description").GetString() ?? "";
            StringAssert.Contains(desc, "solution_components");
        }

        // ── Item 2: query_data(mode="fetchxml") preserves lookup GUIDs ──

        [TestMethod]
        public async Task FetchXml_PreservesLookupGuidsAndLogicalNames_InlineAndJsonExport_WithoutBreakingImportJson()
        {
            var rec1Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
            var rec2Id = Guid.Parse("22222222-2222-2222-2222-222222222222");
            var userA = Guid.Parse("aaaaaaaa-1111-1111-1111-111111111111");
            var userB = Guid.Parse("bbbbbbbb-2222-2222-2222-222222222222");
            var teamId = Guid.Parse("cccccccc-3333-3333-3333-333333333333");
            var managerId = Guid.Parse("dddddddd-4444-4444-4444-444444444444");

            var e1 = new Entity("abiz_member", rec1Id)
            {
                ["abiz_user_id"] = new EntityReference("systemuser", userA) { Name = "Dũng Nguyễn Trung" },
                ["ownerid"] = new EntityReference("systemuser", userA) { Name = "Dũng Nguyễn Trung" },
                ["owninguser"] = new EntityReference("systemuser", userA),
                ["u.parentsystemuserid"] = new AliasedValue("systemuser", "parentsystemuserid", new EntityReference("systemuser", managerId) { Name = "Manager" })
            };
            e1.FormattedValues["abiz_user_id"] = "Dũng Nguyễn Trung";
            e1.FormattedValues["ownerid"] = "Dũng Nguyễn Trung";
            e1.FormattedValues["u.parentsystemuserid"] = "Manager";

            var e2 = new Entity("abiz_member", rec2Id)
            {
                ["abiz_user_id"] = new EntityReference("systemuser", userB) { Name = "Dũng Nguyễn Trung" },
                ["ownerid"] = new EntityReference("team", teamId) { Name = "Dũng Nguyễn Trung" }
            };
            e2.FormattedValues["abiz_user_id"] = "Dũng Nguyễn Trung";
            e2.FormattedValues["ownerid"] = "Dũng Nguyễn Trung";

            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = _ => new EntityCollection([e1, e2]);

            var tool = new ExecuteFetchXmlTool(fake.Client) { _envFolder = "test_ux_lookup" };
            const string fetch = "<fetch><entity name='abiz_member'><attribute name='abiz_user_id'/></entity></fetch>";

            // 1. JSON export + inline records
            var res = await tool.ExecuteWithExportAsync(null, fetch, 100, false, "json", true);
            Assert.IsFalse(res.IsError == true, GetText(res));
            var sc = GetStructured(res);
            var exportPath = sc.GetProperty("exportPath").GetString()!;
            _filesToClean.Add(exportPath);

            var exported = JsonDocument.Parse(File.ReadAllText(exportPath)).RootElement;
            var r1 = exported[0];
            var r2 = exported[1];

            // Display names remain intact
            Assert.AreEqual("Dũng Nguyễn Trung", r1.GetProperty("abiz_user_id").GetString());
            Assert.AreEqual("Dũng Nguyễn Trung", r2.GetProperty("abiz_user_id").GetString());
            // Companion GUIDs distinguish the two identical display names
            Assert.AreEqual(userA.ToString("D"), r1.GetProperty("_abiz_user_id_value").GetString());
            Assert.AreEqual("systemuser", r1.GetProperty("_abiz_user_id_logicalname").GetString());
            Assert.AreEqual(userB.ToString("D"), r2.GetProperty("_abiz_user_id_value").GetString());
            // Polymorphic ownerid preserves logical name
            Assert.AreEqual("systemuser", r1.GetProperty("_ownerid_logicalname").GetString());
            Assert.AreEqual(teamId.ToString("D"), r2.GetProperty("_ownerid_value").GetString());
            Assert.AreEqual("team", r2.GetProperty("_ownerid_logicalname").GetString());
            // Lookup without FormattedValues also emits companion keys
            Assert.AreEqual(userA.ToString("D"), r1.GetProperty("_owninguser_value").GetString());
            // Aliased lookup emits alias._field_value and alias._field_logicalname
            Assert.AreEqual("Manager", r1.GetProperty("u.parentsystemuserid").GetString());
            Assert.AreEqual(managerId.ToString("D"), r1.GetProperty("u._parentsystemuserid_value").GetString());
            Assert.AreEqual("systemuser", r1.GetProperty("u._parentsystemuserid_logicalname").GetString());

            // 2. import_json stays untouched
            var impRes = await tool.ExecuteWithExportAsync(null, fetch, 100, false, "import_json", true);
            Assert.IsFalse(impRes.IsError == true, GetText(impRes));
            var impPath = GetStructured(impRes).GetProperty("exportPath").GetString()!;
            _filesToClean.Add(impPath);
            var impRow = JsonDocument.Parse(File.ReadAllText(impPath)).RootElement[0];
            Assert.AreEqual(userA.ToString("D"), impRow.GetProperty("abiz_user_id@systemuser").GetString());
            Assert.IsFalse(impRow.TryGetProperty("_abiz_user_id_value", out _));
        }

        // ── Item 3: query_data(mode="sql") _x002e_ decoding & detail_level ──

        [TestMethod]
        public async Task Sql_DecodesJoinedKeys_AndSupportsCompactDetailLevel()
        {
            var acctId = "11111111-1111-1111-1111-111111111111";
            var parentId = "22222222-2222-2222-2222-222222222222";
            var payload = $$"""
            {
              "value": [
                {
                  "@odata.etag": "W/\"1\"",
                  "accountid": "{{acctId}}",
                  "_parentaccountid_value": "{{parentId}}",
                  "_parentaccountid_value@Microsoft.Dynamics.CRM.lookuplogicalname": "account",
                  "_parentaccountid_value@OData.Community.Display.V1.FormattedValue": "Parent",
                  "u_x002e_internalemailaddress": "ada@example.com",
                  "u_x002e_statecode@OData.Community.Display.V1.FormattedValue": "Active",
                  "u.name": "Direct",
                  "u_x002e_name": "EncodedCollision"
                }
              ]
            }
            """;

            using var fake = new FakeSdkClient();
            fake.OnExecute = req =>
            {
                if (req is RetrieveEntityRequest)
                {
                    var em = new EntityMetadata { LogicalName = "account", EntitySetName = "accounts" };
                    return new RetrieveEntityResponse { Results = { ["EntityMetadata"] = em } };
                }
                return new OrganizationResponse();
            };

            var webApi = new FakeWebApi();
            var metadata = new MetadataService(fake.Client);
            var sqlTool = new ExecuteSqlTool(webApi, metadata) { _envFolder = "test_ux_sql" };

            // 1. Full: decodes _x002e_, keeps annotations, avoids collision overwrite
            webApi.Responses.Enqueue(payload);
            var fullRes = await sqlTool.ExecuteWithExportAsync(null, "SELECT a.accountid, u.internalemailaddress FROM account a INNER JOIN systemuser u ON a.ownerid = u.systemuserid", 10, false, "none", true, detail_level: "full");
            Assert.IsFalse(fullRes.IsError == true, GetText(fullRes));
            var fullRow = GetStructured(fullRes).GetProperty("rows")[0];
            Assert.AreEqual("ada@example.com", fullRow.GetProperty("u.internalemailaddress").GetString());
            Assert.IsFalse(fullRow.TryGetProperty("u_x002e_internalemailaddress", out _));
            Assert.AreEqual("Active", fullRow.GetProperty("u.statecode@OData.Community.Display.V1.FormattedValue").GetString());
            Assert.AreEqual("W/\"1\"", fullRow.GetProperty("@odata.etag").GetString());
            Assert.AreEqual("Direct", fullRow.GetProperty("u.name").GetString());
            Assert.AreEqual("EncodedCollision", fullRow.GetProperty("u_x002e_name").GetString());

            // 2. Compact: decodes _x002e_, strips all @ annotations/etag
            webApi.Responses.Enqueue(payload);
            var compactRes = await sqlTool.ExecuteWithExportAsync(null, "SELECT a.accountid FROM account a", 10, false, "none", true, detail_level: "compact");
            Assert.IsFalse(compactRes.IsError == true, GetText(compactRes));
            var compactRow = GetStructured(compactRes).GetProperty("rows")[0];
            Assert.AreEqual("ada@example.com", compactRow.GetProperty("u.internalemailaddress").GetString());
            Assert.AreEqual(parentId, compactRow.GetProperty("_parentaccountid_value").GetString());
            Assert.IsFalse(compactRow.EnumerateObject().Any(p => p.Name.Contains('@')));

            // 3. Compact + import_json still resolves lookuplogicalname from raw rows
            webApi.Responses.Enqueue(payload);
            var impRes = await sqlTool.ExecuteWithExportAsync(null, "SELECT a.accountid FROM account a", 10, false, "import_json", true, detail_level: "compact");
            Assert.IsFalse(impRes.IsError == true, GetText(impRes));
            var impPath = GetStructured(impRes).GetProperty("exportPath").GetString()!;
            _filesToClean.Add(impPath);
            var impRow = JsonDocument.Parse(File.ReadAllText(impPath)).RootElement[0];
            Assert.AreEqual(parentId, impRow.GetProperty("parentaccountid@account").GetString());

            // 4. Invalid detail_level returns error
            var badRes = await sqlTool.ExecuteWithExportAsync(null, "SELECT a.accountid FROM account a", 10, false, "none", true, detail_level: "verbose");
            Assert.IsTrue(badRes.IsError == true);
            StringAssert.Contains(GetText(badRes), "detail_level");
        }

        [TestMethod]
        public async Task Docs_DocumentLookupCompanionKeysAndSqlOutputShape()
        {
            var reader = new ReadInstructionTool();

            var fetchDoc = await reader.read_instruction(JsonValue.Create("docs://data_operations_guide"), JsonValue.Create("fetchxml_query"));
            Assert.IsFalse(fetchDoc.IsError == true);
            var fetchText = fetchDoc.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
            StringAssert.Contains(fetchText, "_<field>_value");
            StringAssert.Contains(fetchText, "_<field>_logicalname");
            StringAssert.Contains(fetchText, "rows");

            var sqlDoc = await reader.read_instruction(JsonValue.Create("docs://instructions_for_sql"), JsonValue.Create("paging_limits"));
            Assert.IsFalse(sqlDoc.IsError == true);
            var sqlText = sqlDoc.StructuredContent!.Value.GetProperty("content").GetString() ?? "";
            StringAssert.Contains(sqlText, "_x002e_");
            StringAssert.Contains(sqlText, "detail_level='compact'");
            StringAssert.Contains(sqlText, "records");
        }

        // ── Helpers ──

        private sealed class FakeWebApi : IWebApiExecutor
        {
            public Queue<string> Responses { get; } = new();
            public string CurrentAccessToken => "fake";
            public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string? body,
                Dictionary<string, List<string>> customHeaders, string? contentType = null, CancellationToken cancellationToken = default)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Responses.Dequeue()) });
            public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string? body,
                Dictionary<string, List<string>> customHeaders, string? contentType = null, CancellationToken cancellationToken = default)
                => throw new NotSupportedException();
        }

        private sealed class FakeConnInfo : IMcpConnectionInfo
        {
            public Uri ConnectedOrgUri => new("https://ux-test.example.invalid");
            public string ConnectedOrgFriendlyName => "UX Test";
            public string ConnectedOrgUniqueName => "uxtest";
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

        private sealed class ThrowingResolver(Action onResolve) : IMcpConnectionResolver
        {
            public string StartupEnvId => "default";
            public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken token)
            {
                onResolve();
                throw new InvalidOperationException("Should not connect");
            }
            public IReadOnlyList<ConnectionGroupInfo> ListGroups() => [];
            public IDisposable BeginInvocation() => new Lease();
            private sealed class Lease : IDisposable { public void Dispose() { } }
        }
    }
}
