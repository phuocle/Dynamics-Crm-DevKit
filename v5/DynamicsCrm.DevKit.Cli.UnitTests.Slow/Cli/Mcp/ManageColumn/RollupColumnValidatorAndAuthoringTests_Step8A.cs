#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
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
using System.Linq;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageColumn;

/// <summary>
/// DEVKIT-ROLLUP-001 (Step 8A) unit tests covering:
/// - L231.2: check_rollup_limits (manage_schema / column) — read-only, 0 writes, org config vs default fallback (200/50, never 10),
///   unknown/permission-denied handling (never treated as quota available), MetadataId deduplication, RetrieveAsIfPublished=true.
/// - L231.1 / L435.1: calculate_rollup (manage_data / record) — CalculateRollupFieldRequest validation, 0 Update calls,
///   dry-run 0-calculate guarantee, non-rollup rejection (0 writes), missing record &amp; calculation fault handling.
/// </summary>
[TestClass]
public sealed class RollupColumnValidatorAndAuthoringTests_Step8A
{
    private sealed class RollupTestHarness : IDisposable
    {
        public FakeSdkClient Sdk { get; } = new();
        public List<OrganizationRequest> ExecutedRequests { get; } = [];
        public int CreateCount { get; private set; }
        public int UpdateCount { get; private set; }
        public int DeleteCount { get; private set; }

        public Entity? OrganizationRecord { get; set; }
        public Exception? OrganizationQueryException { get; set; }
        public EntityMetadata[]? AllEntities { get; set; }
        public Exception? AllEntitiesException { get; set; }
        public Dictionary<(string Entity, string Attr), AttributeMetadata> Attributes { get; } = new();
        public Func<CalculateRollupFieldRequest, OrganizationResponse>? OnCalculateRollup { get; set; }

        public RollupTestHarness()
        {
            Sdk.OnCreate = _ => { CreateCount++; return Guid.NewGuid(); };
            Sdk.OnUpdate = _ => { UpdateCount++; };
            Sdk.OnDelete = (_, _) => { DeleteCount++; };

            Sdk.OnRetrieveMultiple = query =>
            {
                if (query is QueryExpression qe && string.Equals(qe.EntityName, "organization", StringComparison.OrdinalIgnoreCase))
                {
                    if (OrganizationQueryException != null)
                        throw OrganizationQueryException;
                    return OrganizationRecord != null
                        ? new EntityCollection([OrganizationRecord])
                        : new EntityCollection();
                }

                return new EntityCollection();
            };

            Sdk.OnExecute = request =>
            {
                ExecutedRequests.Add(request);

                if (request is RetrieveAllEntitiesRequest)
                {
                    if (AllEntitiesException != null)
                        throw AllEntitiesException;
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = AllEntities ?? [];
                    return resp;
                }

                if (request is RetrieveEntityRequest rer)
                {
                    var match = (AllEntities ?? []).FirstOrDefault(e =>
                        string.Equals(e.LogicalName, rer.LogicalName, StringComparison.OrdinalIgnoreCase));
                    if (match == null)
                        throw BuildFault(unchecked((int)0x80040217), $"Entity '{rer.LogicalName}' does not exist.");
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = match;
                    return resp;
                }

                if (request is RetrieveAttributeRequest rar)
                {
                    var key = (rar.EntityLogicalName.ToLowerInvariant(), rar.LogicalName.ToLowerInvariant());
                    if (Attributes.TryGetValue(key, out var attr))
                    {
                        var resp = new RetrieveAttributeResponse();
                        resp.Results["AttributeMetadata"] = attr;
                        return resp;
                    }
                    throw BuildFault(unchecked((int)0x80040217), $"Attribute '{rar.LogicalName}' does not exist on '{rar.EntityLogicalName}'.");
                }

                if (request is CalculateRollupFieldRequest calcReq)
                {
                    if (OnCalculateRollup != null)
                        return OnCalculateRollup(calcReq);
                    throw new InvalidOperationException("Unexpected CalculateRollupFieldRequest in test.");
                }

                throw new NotSupportedException($"Unexpected request: {request.GetType().Name}");
            };
        }

        public ConnectionBundle CreateConnection(bool dryRun = false) =>
            new(
                "test-env",
                Sdk.Client,
                dryRun,
                null,
                Sdk.Client,
                Sdk.Client,
                new StubConnectionInfo(),
                new StubWebApi(),
                new MetadataService(Sdk.Client),
                dispose: null,
                bypassElicitation: true);

        public void AssertZeroWrites()
        {
            Assert.AreEqual(0, CreateCount, "Expected 0 Create calls.");
            Assert.AreEqual(0, UpdateCount, "Expected 0 Update calls.");
            Assert.AreEqual(0, DeleteCount, "Expected 0 Delete calls.");
            var mutatingRequests = ExecutedRequests
                .Where(r => r is CreateAttributeRequest or UpdateAttributeRequest or DeleteAttributeRequest
                    or PublishXmlRequest or PublishAllXmlRequest or CalculateRollupFieldRequest)
                .ToList();
            Assert.AreEqual(0, mutatingRequests.Count,
                $"Expected 0 mutating Execute requests, found: {string.Join(", ", mutatingRequests.Select(r => r.GetType().Name))}");
        }

        public void Dispose() => Sdk.Dispose();
    }

    private sealed class StubConnectionInfo : IMcpConnectionInfo
    {
        public string ConnectedOrgFriendlyName => "TestOrg";
        public string ConnectedOrgUniqueName => "testorg";
        public Uri ConnectedOrgUri => new("https://testorg.crm.dynamics.com");
        public Version ConnectedOrgVersion => new(9, 2, 0, 0);
        public Guid TenantId => Guid.Parse("11111111-1111-1111-1111-111111111111");
        public string EnvironmentId => "test-env-id";
    }

    private sealed class StubWebApi : IWebApiExecutor
    {
        public string CurrentAccessToken => "stub";
        public System.Net.Http.HttpResponseMessage ExecuteWebRequest(
            System.Net.Http.HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null,
            System.Threading.CancellationToken cancellationToken = default)
            => throw new NotSupportedException("WebAPI should not be called by rollup SDK helpers.");

        public System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> ExecuteWebRequestAsync(
            System.Net.Http.HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null,
            System.Threading.CancellationToken cancellationToken = default)
            => throw new NotSupportedException("WebAPI should not be called by rollup SDK helpers.");
    }

    private static FaultException<OrganizationServiceFault> BuildFault(int errorCode, string message)
    {
        var fault = new OrganizationServiceFault { ErrorCode = errorCode, Message = message };
        return new FaultException<OrganizationServiceFault>(fault, new FaultReason(message));
    }

    private static EntityMetadata BuildEntity(string logicalName, params AttributeMetadata[] attributes)
    {
        var em = new EntityMetadata { LogicalName = logicalName, SchemaName = logicalName };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!
            .SetValue(em, attributes);
        return em;
    }

    private static AttributeMetadata BuildAttribute(string logicalName, int? sourceType, Guid? metadataId = null, string kind = "integer")
    {
        AttributeMetadata attr = kind switch
        {
            "money" => new MoneyAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName },
            "decimal" => new DecimalAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName },
            "datetime" => new DateTimeAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName },
            "string" => new StringAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName },
            _ => new IntegerAttributeMetadata { LogicalName = logicalName, SchemaName = logicalName }
        };
        attr.MetadataId = metadataId ?? Guid.NewGuid();
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.SourceType))!
            .SetValue(attr, sourceType);
        return attr;
    }

    private static JsonElement GetStructured(CallToolResult result)
    {
        Assert.IsTrue(result.StructuredContent.HasValue, "Expected StructuredContent on CallToolResult.");
        return result.StructuredContent!.Value;
    }

    private static string GetText(CallToolResult result)
        => string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    // =========================================================================
    // L231.2 — check_rollup_limits (manage_schema / column)
    // =========================================================================

    [TestMethod]
    public void CheckRollupLimits_OrgConfigUnderThreshold_CountsUniqueByMetadataId_AndZeroWrites()
    {
        using var harness = new RollupTestHarness();
        var org = new Entity("organization", Guid.NewGuid());
        org["maxrollupfieldsperorg"] = 150;
        org["maxrollupfieldsperentity"] = 25;
        harness.OrganizationRecord = org;

        var duplicateId = Guid.NewGuid();
        harness.AllEntities =
        [
            BuildEntity("account",
                BuildAttribute("new_total", sourceType: 2, metadataId: duplicateId),
                BuildAttribute("new_total", sourceType: 2, metadataId: duplicateId), // duplicate MetadataId must count once
                BuildAttribute("new_count", sourceType: 2),
                BuildAttribute("new_total_date", sourceType: 0), // companion simple column
                BuildAttribute("new_calc", sourceType: 1)),      // calculated column
            BuildEntity("contact",
                BuildAttribute("new_orders", sourceType: 2),
                BuildAttribute("new_orders_state", sourceType: 0))
        ];

        using var conn = harness.CreateConnection();
        var result = RollupLimitsOperations.Run(conn, "account");

        Assert.IsFalse(result.IsError ?? false);
        harness.AssertZeroWrites();

        var retrieveAllReq = harness.ExecutedRequests.OfType<RetrieveAllEntitiesRequest>().Single();
        Assert.AreEqual(EntityFilters.Attributes, retrieveAllReq.EntityFilters);
        Assert.IsTrue(retrieveAllReq.RetrieveAsIfPublished, "Must include unpublished changes.");

        var root = GetStructured(result);
        Assert.AreEqual("ok", root.GetProperty("status").GetString());
        Assert.IsTrue(root.GetProperty("canCreate").GetBoolean());
        Assert.AreEqual("organization_config", root.GetProperty("limitSource").GetString());

        var orgObj = root.GetProperty("organization");
        Assert.AreEqual(3, orgObj.GetProperty("used").GetInt32());
        Assert.AreEqual(150, orgObj.GetProperty("limit").GetInt32());
        Assert.AreEqual(147, orgObj.GetProperty("remaining").GetInt32());
        Assert.AreEqual("organization_config", orgObj.GetProperty("limitSource").GetString());

        var entityObj = root.GetProperty("entity");
        Assert.AreEqual("account", entityObj.GetProperty("logicalName").GetString());
        Assert.AreEqual(2, entityObj.GetProperty("used").GetInt32());
        Assert.AreEqual(25, entityObj.GetProperty("limit").GetInt32());
        Assert.AreEqual(23, entityObj.GetProperty("remaining").GetInt32());
        Assert.AreEqual("organization_config", entityObj.GetProperty("limitSource").GetString());
    }

    [TestMethod]
    public void CheckRollupLimits_DefaultFallback_Uses200And50_NeverHardCodes10()
    {
        using var harness = new RollupTestHarness();
        // Organization record present, but limit attributes are omitted/null.
        harness.OrganizationRecord = new Entity("organization", Guid.NewGuid());

        // 12 rollup columns on account: proves >10 is allowed under default 50/table limit.
        var attrs = Enumerable.Range(1, 12)
            .Select(i => BuildAttribute($"new_rollup_{i}", sourceType: 2))
            .ToArray();
        harness.AllEntities = [BuildEntity("account", attrs)];

        using var conn = harness.CreateConnection();
        var result = RollupLimitsOperations.Run(conn, "account");

        Assert.IsFalse(result.IsError ?? false);
        harness.AssertZeroWrites();

        var root = GetStructured(result);
        Assert.AreEqual("ok", root.GetProperty("status").GetString());
        Assert.IsTrue(root.GetProperty("canCreate").GetBoolean(), "12/50 rollups must be allowed (never hard-coded to 10).");
        Assert.AreEqual("default_fallback", root.GetProperty("limitSource").GetString());
        Assert.AreEqual(200, root.GetProperty("organization").GetProperty("limit").GetInt32());
        Assert.AreEqual(188, root.GetProperty("organization").GetProperty("remaining").GetInt32());
        Assert.AreEqual(50, root.GetProperty("entity").GetProperty("limit").GetInt32());
        Assert.AreEqual(38, root.GetProperty("entity").GetProperty("remaining").GetInt32());
        Assert.IsTrue(root.GetProperty("warnings").GetArrayLength() > 0, "Should warn that fallback defaults were used.");
    }

    [TestMethod]
    public void CheckRollupLimits_NearLimit_AtLimit_And_Exceeded()
    {
        // 1) Near limit: 47/50 on table
        using (var harness = new RollupTestHarness())
        {
            var org = new Entity("organization", Guid.NewGuid());
            org["maxrollupfieldsperorg"] = 200;
            org["maxrollupfieldsperentity"] = 50;
            harness.OrganizationRecord = org;
            harness.AllEntities = [BuildEntity("account", Enumerable.Range(1, 47).Select(i => BuildAttribute($"new_r{i}", 2)).ToArray())];

            using var conn = harness.CreateConnection();
            var result = RollupLimitsOperations.Run(conn, "account");
            harness.AssertZeroWrites();

            var root = GetStructured(result);
            Assert.AreEqual("near_limit", root.GetProperty("status").GetString());
            Assert.IsTrue(root.GetProperty("canCreate").GetBoolean());
            Assert.AreEqual(3, root.GetProperty("entity").GetProperty("remaining").GetInt32());
            Assert.IsTrue(root.GetProperty("warnings").GetArrayLength() > 0);
        }

        // 2) At limit: 20/20 on table
        using (var harness = new RollupTestHarness())
        {
            var org = new Entity("organization", Guid.NewGuid());
            org["maxrollupfieldsperorg"] = 200;
            org["maxrollupfieldsperentity"] = 20;
            harness.OrganizationRecord = org;
            harness.AllEntities = [BuildEntity("account", Enumerable.Range(1, 20).Select(i => BuildAttribute($"new_r{i}", 2)).ToArray())];

            using var conn = harness.CreateConnection();
            var result = RollupLimitsOperations.Run(conn, "account");
            harness.AssertZeroWrites();

            var root = GetStructured(result);
            Assert.AreEqual("at_limit", root.GetProperty("status").GetString());
            Assert.IsFalse(root.GetProperty("canCreate").GetBoolean());
            Assert.AreEqual(0, root.GetProperty("entity").GetProperty("remaining").GetInt32());
        }

        // 3) Exceeded: 52/50 on table
        using (var harness = new RollupTestHarness())
        {
            var org = new Entity("organization", Guid.NewGuid());
            org["maxrollupfieldsperorg"] = 200;
            org["maxrollupfieldsperentity"] = 50;
            harness.OrganizationRecord = org;
            harness.AllEntities = [BuildEntity("account", Enumerable.Range(1, 52).Select(i => BuildAttribute($"new_r{i}", 2)).ToArray())];

            using var conn = harness.CreateConnection();
            var result = RollupLimitsOperations.Run(conn, "account");
            harness.AssertZeroWrites();

            var root = GetStructured(result);
            Assert.AreEqual("exceeded", root.GetProperty("status").GetString());
            Assert.IsFalse(root.GetProperty("canCreate").GetBoolean());
            Assert.AreEqual(0, root.GetProperty("entity").GetProperty("remaining").GetInt32());
        }
    }

    [TestMethod]
    public void CheckRollupLimits_OrgQueryDenied_ReturnsUnknown_AndNeverTreatsAsQuotaAvailable()
    {
        using var harness = new RollupTestHarness();
        harness.OrganizationQueryException = BuildFault(unchecked((int)0x80040220), "Principal user is missing prvReadOrganization privilege.");
        harness.AllEntities = [BuildEntity("account", BuildAttribute("new_total", sourceType: 2))];

        using var conn = harness.CreateConnection();
        var result = RollupLimitsOperations.Run(conn, "account");

        Assert.IsFalse(result.IsError ?? false);
        harness.AssertZeroWrites();

        var root = GetStructured(result);
        Assert.AreEqual("unknown", root.GetProperty("status").GetString());
        Assert.AreEqual("unknown", root.GetProperty("limitSource").GetString());
        Assert.IsFalse(root.GetProperty("canCreate").GetBoolean(), "Unknown limits must NEVER be treated as quota available.");
        Assert.AreEqual(1, root.GetProperty("organization").GetProperty("used").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, root.GetProperty("organization").GetProperty("limit").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, root.GetProperty("organization").GetProperty("remaining").ValueKind);
        Assert.IsTrue(root.GetProperty("warnings").GetArrayLength() > 0);
        Assert.IsTrue(root.GetProperty("errors").GetArrayLength() > 0);
    }

    [TestMethod]
    public void CheckRollupLimits_MetadataQueryFails_ReturnsUnknown_AndCanCreateFalse()
    {
        using var harness = new RollupTestHarness();
        var org = new Entity("organization", Guid.NewGuid());
        org["maxrollupfieldsperorg"] = 200;
        org["maxrollupfieldsperentity"] = 50;
        harness.OrganizationRecord = org;
        harness.AllEntitiesException = BuildFault(unchecked((int)0x80040220), "Metadata read denied.");

        using var conn = harness.CreateConnection();
        var result = RollupLimitsOperations.Run(conn, "account");

        harness.AssertZeroWrites();
        var root = GetStructured(result);
        Assert.AreEqual("unknown", root.GetProperty("status").GetString());
        Assert.IsFalse(root.GetProperty("canCreate").GetBoolean(), "Unknown counts must NEVER be treated as quota available.");
        Assert.AreEqual(JsonValueKind.Null, root.GetProperty("organization").GetProperty("used").ValueKind);
        Assert.IsTrue(root.GetProperty("warnings").GetArrayLength() > 0);
    }

    [TestMethod]
    public void CheckRollupLimits_DryRunMode_StillReadOnlyAndZeroWrites()
    {
        using var harness = new RollupTestHarness();
        var org = new Entity("organization", Guid.NewGuid());
        org["maxrollupfieldsperorg"] = 200;
        org["maxrollupfieldsperentity"] = 50;
        harness.OrganizationRecord = org;
        harness.AllEntities = [BuildEntity("account", BuildAttribute("new_total", sourceType: 2))];

        using var conn = harness.CreateConnection(dryRun: true);
        var result = RollupLimitsOperations.Run(conn, entityName: null);

        Assert.IsFalse(result.IsError ?? false);
        harness.AssertZeroWrites();
        var root = GetStructured(result);
        Assert.AreEqual("ok", root.GetProperty("status").GetString());
        Assert.IsTrue(root.GetProperty("canCreate").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, root.GetProperty("entity").ValueKind);
    }

    // =========================================================================
    // L231.1 / L435.1 — calculate_rollup (manage_data / record)
    // =========================================================================

    [TestMethod]
    public void CalculateRollup_LiveSuccess_ReturnsValueAndState_AndZeroUpdateCalls()
    {
        using var harness = new RollupTestHarness();
        var accountId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var calculatedAt = new DateTime(2026, 12, 24, 5, 30, 0, DateTimeKind.Utc);

        harness.AllEntities = [BuildEntity("account")];
        harness.Attributes[("account", "new_total")] = BuildAttribute("new_total", sourceType: 2, kind: "integer");

        CalculateRollupFieldRequest? capturedReq = null;
        harness.OnCalculateRollup = req =>
        {
            capturedReq = req;
            var entity = new Entity("account", accountId);
            entity["new_total"] = 120;
            entity["new_total_date"] = calculatedAt;
            entity["new_total_state"] = 1;
            entity.FormattedValues["new_total"] = "120";
            var resp = new CalculateRollupFieldResponse();
            resp.Results["Entity"] = entity;
            return resp;
        };

        using var conn = harness.CreateConnection(dryRun: false);
        var payload = McpPayload.From(new JsonObject { ["field_name"] = "new_total" });
        var result = RollupCalculateOperations.Execute(conn, "account", accountId.ToString("D"), payload);

        Assert.IsFalse(result.IsError ?? false, GetText(result));
        Assert.IsNotNull(capturedReq, "CalculateRollupFieldRequest must be executed in live mode.");
        Assert.AreEqual("account", capturedReq!.Target.LogicalName);
        Assert.AreEqual(accountId, capturedReq.Target.Id);
        Assert.AreEqual("new_total", capturedReq.FieldName);
        Assert.AreEqual(0, harness.UpdateCount, "calculate_rollup must NEVER overwrite the column via Update.");
        Assert.AreEqual(0, harness.CreateCount);
        Assert.AreEqual(0, harness.DeleteCount);

        var root = GetStructured(result);
        Assert.AreEqual("calculated", root.GetProperty("status").GetString());
        Assert.AreEqual("account", root.GetProperty("entity").GetString());
        Assert.AreEqual(accountId.ToString("D"), root.GetProperty("recordId").GetString());
        Assert.AreEqual("new_total", root.GetProperty("fieldName").GetString());
        Assert.AreEqual(120, root.GetProperty("value").GetInt32());
        Assert.AreEqual("120", root.GetProperty("formattedValue").GetString());
        Assert.AreEqual(1, root.GetProperty("state").GetInt32());
        Assert.AreEqual("Calculated", root.GetProperty("stateLabel").GetString());
        Assert.AreEqual(calculatedAt.ToString("O"), root.GetProperty("lastCalculatedOn").GetString());
        Assert.AreEqual(JsonValueKind.Null, root.GetProperty("errorCode").ValueKind);
    }

    [TestMethod]
    public void CalculateRollup_LiveOverflowState_AndMoneyValue_AcceptsColumnNameFallback()
    {
        using var harness = new RollupTestHarness();
        var accountId = Guid.NewGuid();
        harness.AllEntities = [BuildEntity("account")];
        harness.Attributes[("account", "new_revenue_sum")] = BuildAttribute("new_revenue_sum", sourceType: 2, kind: "money");

        harness.OnCalculateRollup = _ =>
        {
            var entity = new Entity("account", accountId);
            entity["new_revenue_sum"] = new Money(999.50m);
            entity["new_revenue_sum_state"] = 2; // OverflowError
            var resp = new CalculateRollupFieldResponse();
            resp.Results["Entity"] = entity;
            return resp;
        };

        using var conn = harness.CreateConnection(dryRun: false);
        var payload = McpPayload.From(new JsonObject { ["column_name"] = "new_revenue_sum" });
        var result = RollupCalculateOperations.Execute(conn, "account", accountId.ToString("D"), payload);

        Assert.IsFalse(result.IsError ?? false);
        Assert.AreEqual(0, harness.UpdateCount);

        var root = GetStructured(result);
        Assert.AreEqual("calculation_error", root.GetProperty("status").GetString());
        Assert.AreEqual(999.50m, root.GetProperty("value").GetDecimal());
        Assert.AreEqual(2, root.GetProperty("state").GetInt32());
        Assert.AreEqual("OverflowError", root.GetProperty("stateLabel").GetString());
        Assert.AreEqual(2, root.GetProperty("errorCode").GetInt32());
    }

    [TestMethod]
    public void CalculateRollup_DryRun_ReturnsPreview_WithZeroCalculateAndZeroWriteCalls()
    {
        using var harness = new RollupTestHarness();
        var accountId = Guid.NewGuid();
        harness.AllEntities = [BuildEntity("account")];
        harness.Attributes[("account", "new_total")] = BuildAttribute("new_total", sourceType: 2, kind: "integer");

        var calculateInvoked = false;
        harness.OnCalculateRollup = _ =>
        {
            calculateInvoked = true;
            throw new AssertFailedException("CalculateRollupFieldRequest must NOT be called in dry_run mode.");
        };

        using var conn = harness.CreateConnection(dryRun: true);
        var payload = McpPayload.From(new JsonObject { ["field_name"] = "new_total" });
        var result = RollupCalculateOperations.Execute(conn, "account", accountId.ToString("D"), payload);

        Assert.IsFalse(result.IsError ?? false);
        Assert.IsFalse(calculateInvoked, "Dry-run must not invoke CalculateRollupField.");
        harness.AssertZeroWrites();

        Assert.IsTrue(GetText(result).Contains("[DryRun]", StringComparison.Ordinal));
        var root = GetStructured(result);
        Assert.AreEqual("not_executed", root.GetProperty("status").GetString());
        Assert.IsTrue(root.GetProperty("dryRun").GetBoolean());
        Assert.AreEqual("new_total", root.GetProperty("fieldName").GetString());
    }

    [TestMethod]
    public void CalculateRollup_RejectsNonRollupColumn_WithZeroWrites()
    {
        using var harness = new RollupTestHarness();
        var accountId = Guid.NewGuid();
        harness.AllEntities = [BuildEntity("account")];
        harness.Attributes[("account", "name")] = BuildAttribute("name", sourceType: 0, kind: "string");
        harness.Attributes[("account", "new_calc")] = BuildAttribute("new_calc", sourceType: 1, kind: "decimal");

        using var conn = harness.CreateConnection(dryRun: false);

        // Simple column (SourceType=0)
        var resSimple = RollupCalculateOperations.Execute(
            conn, "account", accountId.ToString("D"), McpPayload.From(new JsonObject { ["field_name"] = "name" }));
        Assert.IsTrue(resSimple.IsError ?? false);
        Assert.AreEqual("not_rollup_column", GetStructured(resSimple).GetProperty("details").GetProperty("errorKind").GetString());

        // Calculated column (SourceType=1)
        var resCalc = RollupCalculateOperations.Execute(
            conn, "account", accountId.ToString("D"), McpPayload.From(new JsonObject { ["field_name"] = "new_calc" }));
        Assert.IsTrue(resCalc.IsError ?? false);
        Assert.AreEqual("not_rollup_column", GetStructured(resCalc).GetProperty("details").GetProperty("errorKind").GetString());

        harness.AssertZeroWrites();
    }

    [TestMethod]
    public void CalculateRollup_MissingRecord_And_CalculationFault_ReturnClearErrors()
    {
        using var harness = new RollupTestHarness();
        var missingId = Guid.NewGuid();
        harness.AllEntities = [BuildEntity("account")];
        harness.Attributes[("account", "new_total")] = BuildAttribute("new_total", sourceType: 2, kind: "integer");

        // 1) Missing record (0x80040217)
        harness.OnCalculateRollup = _ => throw BuildFault(unchecked((int)0x80040217), $"account With Id = {missingId:D} Does Not Exist");
        using var conn = harness.CreateConnection(dryRun: false);
        var resNotFound = RollupCalculateOperations.Execute(
            conn, "account", missingId.ToString("D"), McpPayload.From(new JsonObject { ["field_name"] = "new_total" }));
        Assert.IsTrue(resNotFound.IsError ?? false);
        Assert.AreEqual("record_not_found", GetStructured(resNotFound).GetProperty("details").GetProperty("errorKind").GetString());
        Assert.AreEqual(0, harness.UpdateCount);

        // 2) Calculation fault
        harness.OnCalculateRollup = _ => throw BuildFault(unchecked((int)0x80048306), "Rollup calculation failed due to recursion limit.");
        var resFault = RollupCalculateOperations.Execute(
            conn, "account", missingId.ToString("D"), McpPayload.From(new JsonObject { ["field_name"] = "new_total" }));
        Assert.IsTrue(resFault.IsError ?? false);
        var faultDetails = GetStructured(resFault).GetProperty("details");
        Assert.AreEqual("calculation_fault", faultDetails.GetProperty("errorKind").GetString());
        Assert.AreEqual(unchecked((int)0x80048306), faultDetails.GetProperty("errorCode").GetInt32());
        Assert.AreEqual(0, harness.UpdateCount);
    }

    [TestMethod]
    public void CalculateRollup_InvalidInputs_FailFastWithZeroSdkCalls()
    {
        using var harness = new RollupTestHarness();
        using var conn = harness.CreateConnection(dryRun: false);

        var r1 = RollupCalculateOperations.Execute(conn, "", Guid.NewGuid().ToString("D"), McpPayload.From(new JsonObject { ["field_name"] = "new_total" }));
        Assert.IsTrue(r1.IsError ?? false);

        var r2 = RollupCalculateOperations.Execute(conn, "account", "not-a-guid", McpPayload.From(new JsonObject { ["field_name"] = "new_total" }));
        Assert.IsTrue(r2.IsError ?? false);

        var r3 = RollupCalculateOperations.Execute(conn, "account", Guid.Empty.ToString("D"), McpPayload.From(new JsonObject { ["field_name"] = "new_total" }));
        Assert.IsTrue(r3.IsError ?? false);

        var r4 = RollupCalculateOperations.Execute(conn, "account", Guid.NewGuid().ToString("D"), McpPayload.From(new JsonObject()));
        Assert.IsTrue(r4.IsError ?? false);

        var r5 = RollupCalculateOperations.Execute(conn, "account", Guid.NewGuid().ToString("D"),
            McpPayload.From(new JsonObject { ["field_name"] = "new_a", ["column_name"] = "new_b" }));
        Assert.IsTrue(r5.IsError ?? false);

        Assert.AreEqual(0, harness.ExecutedRequests.Count);
        harness.AssertZeroWrites();
    }
}
