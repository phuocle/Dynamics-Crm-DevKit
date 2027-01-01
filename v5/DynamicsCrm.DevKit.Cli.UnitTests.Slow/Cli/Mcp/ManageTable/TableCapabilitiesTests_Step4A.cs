#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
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
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageTable;

[TestClass]
public sealed class TableCapabilitiesTests_Step4A
{
    private FakeSdkClient _fake = null!;
    private List<EntityMetadata> _entities = null!;
    private Dictionary<string, int> _webResourceTypes = null!;
    private UpdateEntityRequest? _capturedUpdate;
    private int _writeCount;
    private Action<EntityMetadata, UpdateEntityRequest>? _onApplyUpdate;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _entities = new List<EntityMetadata>();
        _webResourceTypes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _capturedUpdate = null;
        _writeCount = 0;
        _onApplyUpdate = null;

        _fake.OnExecute = request => request switch
        {
            RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
            {
                Results = { ["EntityMetadata"] = _entities.ToArray() }
            },
            RetrieveEntityRequest r => new RetrieveEntityResponse
            {
                Results =
                {
                    ["EntityMetadata"] = _entities.FirstOrDefault(e => e.LogicalName == r.LogicalName)
                        ?? throw new InvalidOperationException($"Unknown entity '{r.LogicalName}'")
                }
            },
            UpdateEntityRequest u => HandleUpdate(u),
            CreateEntityRequest => HandleUnexpectedWrite(),
            PublishXmlRequest => new PublishXmlResponse(),
            _ => throw new InvalidOperationException($"Unexpected request '{request.RequestName}'")
        };

        _fake.OnRetrieveMultiple = query =>
        {
            if (query is QueryExpression qe && qe.EntityName == "webresource")
            {
                var nameCond = qe.Criteria.Conditions.FirstOrDefault(c => c.AttributeName == "name");
                var name = nameCond?.Values.FirstOrDefault()?.ToString() ?? "";
                if (_webResourceTypes.TryGetValue(name, out var wrType))
                {
                    return new EntityCollection([new Entity("webresource", Guid.NewGuid())
                    {
                        ["name"] = name,
                        ["webresourcetype"] = new OptionSetValue(wrType)
                    }]);
                }
                return new EntityCollection();
            }
            return new EntityCollection();
        };
    }

    [TestCleanup]
    public void Cleanup() => _fake.Dispose();

    private OrganizationResponse HandleUnexpectedWrite()
    {
        _writeCount++;
        return new CreateEntityResponse { Results = { ["EntityId"] = Guid.NewGuid() } };
    }

    private OrganizationResponse HandleUpdate(UpdateEntityRequest u)
    {
        _writeCount++;
        _capturedUpdate = u;
        var target = _entities.FirstOrDefault(e => e.LogicalName == u.Entity.LogicalName);
        if (target != null)
        {
            if (_onApplyUpdate != null)
            {
                _onApplyUpdate(target, u);
            }
            else
            {
                if (u.Entity.IconVectorName != null) target.IconVectorName = u.Entity.IconVectorName;
                if (u.Entity.IconSmallName != null) target.IconSmallName = u.Entity.IconSmallName;
                if (u.Entity.IconMediumName != null) target.IconMediumName = u.Entity.IconMediumName;
                if (u.Entity.IconLargeName != null) target.IconLargeName = u.Entity.IconLargeName;
                if (u.Entity.AutoRouteToOwnerQueue.HasValue) target.AutoRouteToOwnerQueue = u.Entity.AutoRouteToOwnerQueue;
                if (u.Entity.IsMSTeamsIntegrationEnabled.HasValue) target.IsMSTeamsIntegrationEnabled = u.Entity.IsMSTeamsIntegrationEnabled;
                if (u.Entity.IsEnabledForExternalChannels.HasValue) target.IsEnabledForExternalChannels = u.Entity.IsEnabledForExternalChannels;
                if (u.Entity.IsArchivalEnabled.HasValue) target.IsArchivalEnabled = u.Entity.IsArchivalEnabled;
                if (u.Entity.IsRetentionEnabled.HasValue) target.IsRetentionEnabled = u.Entity.IsRetentionEnabled;
                if (u.Entity.CanCreateViews != null) target.CanCreateViews = u.Entity.CanCreateViews;
                if (u.Entity.CanCreateAttributes != null) target.CanCreateAttributes = u.Entity.CanCreateAttributes;
            }
        }
        return new UpdateEntityResponse();
    }

    private ManageTableTool NewTool(bool dryRun = false) =>
        new(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun));

    private static JsonElement Structured(CallToolResult result) =>
        JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;

    // ── L216.3, L216.4, L215.1, L215.5: Blocked / Read-only properties (0 writes) ──

    [TestMethod]
    public async Task Update_IsReadingPaneEnabled_BlockedWithZeroWrites()
    {
        _entities.Add(TestMetadata.Entity("account", "Account"));
        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IsReadingPaneEnabled = true
        };

        var result = await tool.ManageTableAsync(logical_name: "account");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "IsReadingPaneEnabled");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Update_IsValidForAdvancedFind_BlockedAtTableLevelWithZeroWrites()
    {
        _entities.Add(TestMetadata.Entity("account", "Account"));
        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IsValidForAdvancedFind = false
        };

        var result = await tool.ManageTableAsync(logical_name: "account");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "is_valid_for_advanced_find");
        StringAssert.Contains(result.GetText(), "resource='column'");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Update_IsKnowledgeManagementEnabled_BlockedAsLegacyParatureWithZeroWrites()
    {
        _entities.Add(TestMetadata.Entity("account", "Account"));
        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IsKnowledgeManagementEnabled = true
        };

        var result = await tool.ManageTableAsync(logical_name: "account");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "Parature");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Update_HasEmailAddresses_BlockedAsReadOnlyWithZeroWrites()
    {
        var team = TestMetadata.Entity("team", "Team");
        team.HasEmailAddresses = true;
        team.IsActivityParty = false;
        _entities.Add(team);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            HasEmailAddresses = false
        };

        var result = await tool.ManageTableAsync(logical_name: "team");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "has_email_addresses");
        Assert.AreEqual(0, _writeCount);
    }

    // ── L216.2: Legacy icon names ────────────────────────────────────────────

    [TestMethod]
    public async Task Update_LegacyIconNames_AcceptsWebResourceNamesPreservesIconVectorNameAndReadsBackAllFour()
    {
        var account = TestMetadata.Entity("account", "Account");
        account.IconVectorName = ""; // preserve empty string vs null
        account.IconSmallName = null;
        account.IconMediumName = null;
        account.IconLargeName = null;
        _entities.Add(account);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IconSmallName = "dev_/icons/account_16.png",
            IconMediumName = "dev_/icons/account_32.ico",
            IconLargeName = "dev_/icons/account_64.gif"
        };

        var result = await tool.ManageTableAsync(logical_name: "account");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNotNull(_capturedUpdate);
        Assert.IsNull(_capturedUpdate.Entity.IconVectorName, "IconVectorName must not be overwritten when omitted");
        Assert.AreEqual("dev_/icons/account_16.png", _capturedUpdate.Entity.IconSmallName);
        Assert.AreEqual("dev_/icons/account_32.ico", _capturedUpdate.Entity.IconMediumName);
        Assert.AreEqual("dev_/icons/account_64.gif", _capturedUpdate.Entity.IconLargeName);

        var json = Structured(result);
        var icons = json.GetProperty("icons");
        Assert.AreEqual(JsonValueKind.String, icons.GetProperty("iconVectorName").ValueKind);
        Assert.AreEqual("", icons.GetProperty("iconVectorName").GetString());
        Assert.AreEqual("dev_/icons/account_16.png", icons.GetProperty("iconSmallName").GetString());
        Assert.AreEqual("dev_/icons/account_32.ico", icons.GetProperty("iconMediumName").GetString());
        Assert.AreEqual("dev_/icons/account_64.gif", icons.GetProperty("iconLargeName").GetString());

        var warnings = json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.IsTrue(warnings.Any(w => w != null && w.Contains("IconVectorName", StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    [DataRow("4d09ed8e-631f-467a-acbf-bc3077a6b27a")]
    [DataRow("data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB")]
    [DataRow("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9aw==")]
    [DataRow("dev_/icons/vector.svg")]
    [DataRow("dev_/scripts/form.js")]
    public async Task Update_LegacyIconNames_RejectsGuidBinaryDataUriAndInvalidExtensionsWithZeroWrites(string badValue)
    {
        _entities.Add(TestMetadata.Entity("devkit_invoice", "Invoice"));

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IconSmallName = badValue
        };

        var result = await tool.ManageTableAsync(logical_name: "devkit_invoice");

        Assert.IsTrue(result.IsError == true, $"Expected rejection for '{badValue}'");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Update_LegacyIconNames_RejectsNonImageWebResourceTypeWithZeroWrites()
    {
        _entities.Add(TestMetadata.Entity("devkit_invoice", "Invoice"));
        _webResourceTypes["dev_/icons/fake.png"] = 3; // JScript, not PNG/JPG/GIF/ICO

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IconMediumName = "dev_/icons/fake.png"
        };

        var result = await tool.ManageTableAsync(logical_name: "devkit_invoice");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "webresourcetype=3");
        Assert.AreEqual(0, _writeCount);
    }

    // ── L216.5: Managed properties allowlist & CanBeChanged guard ────────────

    [TestMethod]
    public async Task Update_ManagedProperties_CanBeChangedFalseEvenWhenValueTrue_BlockedWithZeroWrites()
    {
        var account = TestMetadata.Entity("account", "Account");
        account.IsCustomizable = new BooleanManagedProperty(true) { CanBeChanged = false };
        var invoice = TestMetadata.Entity("devkit_invoice", "Invoice");
        invoice.CanCreateAttributes = new BooleanManagedProperty(true) { CanBeChanged = false };
        _entities.AddRange([account, invoice]);

        var accTool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            ManagedPropertiesNode = JsonNode.Parse("{\"IsCustomizable\": false}")
        };
        var accResult = await accTool.ManageTableAsync(logical_name: "account");
        Assert.IsTrue(accResult.IsError == true);
        StringAssert.Contains(accResult.GetText(), "CanBeChanged is false");
        Assert.AreEqual(0, _writeCount);

        var invTool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            ManagedPropertiesNode = JsonNode.Parse("{\"CanCreateAttributes\": false}")
        };
        var invResult = await invTool.ManageTableAsync(logical_name: "devkit_invoice");
        Assert.IsTrue(invResult.IsError == true);
        StringAssert.Contains(invResult.GetText(), "CanBeChanged is false");
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Update_ManagedProperties_RejectsReadOnlyOrUnknownOrCanBeChangedMutationWithZeroWrites()
    {
        var invoice = TestMetadata.Entity("devkit_invoice", "Invoice");
        invoice.CanCreateViews = new BooleanManagedProperty(true) { CanBeChanged = true };
        _entities.Add(invoice);

        // Read-only SDK property
        var readOnlyTool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            ManagedPropertiesNode = JsonNode.Parse("{\"CanBePrimaryEntityInRelationship\": false}")
        };
        Assert.IsTrue((await readOnlyTool.ManageTableAsync(logical_name: "devkit_invoice")).IsError == true);

        // Unknown property
        var unknownTool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            ManagedPropertiesNode = JsonNode.Parse("{\"NotARealProperty\": false}")
        };
        Assert.IsTrue((await unknownTool.ManageTableAsync(logical_name: "devkit_invoice")).IsError == true);

        // Object trying to mutate CanBeChanged
        var mutateCanBeChangedTool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            ManagedPropertiesNode = JsonNode.Parse("{\"CanCreateViews\": {\"value\": false, \"canBeChanged\": false}}")
        };
        Assert.IsTrue((await mutateCanBeChangedTool.ManageTableAsync(logical_name: "devkit_invoice")).IsError == true);
        Assert.AreEqual(0, _writeCount);
    }

    [TestMethod]
    public async Task Update_ManagedProperties_CanBeChangedTrue_UpdatesValueAndPreservesCanBeChanged()
    {
        var invoice = TestMetadata.Entity("devkit_invoice", "Invoice");
        invoice.CanCreateViews = new BooleanManagedProperty(true) { CanBeChanged = true };
        _entities.Add(invoice);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            ManagedPropertiesNode = JsonNode.Parse("{\"CanCreateViews\": false}")
        };

        var result = await tool.ManageTableAsync(logical_name: "devkit_invoice");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNotNull(_capturedUpdate?.Entity.CanCreateViews);
        Assert.IsFalse(_capturedUpdate!.Entity.CanCreateViews.Value);
        Assert.IsTrue(_capturedUpdate.Entity.CanCreateViews.CanBeChanged, "CanBeChanged must remain true and never be mutated");

        var managed = Structured(result).GetProperty("managedProperties").GetProperty("CanCreateViews");
        Assert.AreEqual(JsonValueKind.False, managed.GetProperty("value").ValueKind);
        Assert.AreEqual(JsonValueKind.True, managed.GetProperty("canBeChanged").ValueKind);
    }

    // ── L215.2: AutoRouteToOwnerQueue ────────────────────────────────────────

    [TestMethod]
    public async Task Update_AutoRouteToOwnerQueue_WhenIsValidForQueueTrue_UpdatesOnlyAutoRouteAndReadsBackBoth()
    {
        var task = TestMetadata.Entity("task", "Task");
        task.IsValidForQueue = new BooleanManagedProperty(true);
        task.AutoRouteToOwnerQueue = false;
        _entities.Add(task);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            AutoRouteToOwnerQueue = true
        };

        var result = await tool.ManageTableAsync(logical_name: "task");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.AreEqual(true, _capturedUpdate!.Entity.AutoRouteToOwnerQueue);
        Assert.IsNull(_capturedUpdate.Entity.IsValidForQueue, "IsValidForQueue must NOT be mutated implicitly");

        var json = Structured(result);
        Assert.AreEqual(JsonValueKind.True, json.GetProperty("isValidForQueue").ValueKind);
        Assert.AreEqual(JsonValueKind.True, json.GetProperty("autoRouteToOwnerQueue").ValueKind);
    }

    [TestMethod]
    public async Task Update_AutoRouteToOwnerQueue_WhenIsValidForQueueFalse_BlockedWithZeroWrites()
    {
        var account = TestMetadata.Entity("account", "Account");
        account.IsValidForQueue = new BooleanManagedProperty(false);
        account.AutoRouteToOwnerQueue = false;
        _entities.Add(account);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            AutoRouteToOwnerQueue = true
        };

        var result = await tool.ManageTableAsync(logical_name: "account");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "IsValidForQueue");
        Assert.AreEqual(0, _writeCount);
    }

    // ── L215.3 & L215.4: Teams & External Channels independence ──────────────

    [TestMethod]
    public async Task Update_MsTeamsIntegration_IndependentOfExternalChannels_AndWarnsWhenServerIgnores()
    {
        var account = TestMetadata.Entity("account", "Account");
        account.IsCustomizable = new BooleanManagedProperty(true);
        account.IsMSTeamsIntegrationEnabled = false;
        account.IsEnabledForExternalChannels = true;
        _entities.Add(account);

        // Simulate server ignoring IsMSTeamsIntegrationEnabled change (e.g. tenant Teams not configured)
        _onApplyUpdate = (_, _) => { /* server leaves IsMSTeamsIntegrationEnabled = false */ };

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IsMsTeamsIntegrationEnabled = true
        };

        var result = await tool.ManageTableAsync(logical_name: "account");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.AreEqual(true, _capturedUpdate!.Entity.IsMSTeamsIntegrationEnabled);
        Assert.IsNull(_capturedUpdate.Entity.IsEnabledForExternalChannels, "Must not touch IsEnabledForExternalChannels");

        var json = Structured(result);
        Assert.AreEqual(JsonValueKind.False, json.GetProperty("isMsTeamsIntegrationEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, json.GetProperty("isEnabledForExternalChannels").ValueKind);
        var warnings = json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.IsTrue(warnings.Any(w => w != null && w.Contains("IsMSTeamsIntegrationEnabled", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task Update_ExternalChannels_IndependentOfMsTeamsIntegration()
    {
        var invoice = TestMetadata.Entity("devkit_invoice", "Invoice");
        invoice.IsCustomizable = new BooleanManagedProperty(true);
        invoice.IsMSTeamsIntegrationEnabled = false;
        invoice.IsEnabledForExternalChannels = false;
        _entities.Add(invoice);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IsEnabledForExternalChannels = true
        };

        var result = await tool.ManageTableAsync(logical_name: "devkit_invoice");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.IsNull(_capturedUpdate!.Entity.IsMSTeamsIntegrationEnabled, "Must not touch IsMSTeamsIntegrationEnabled");
        Assert.AreEqual(true, _capturedUpdate.Entity.IsEnabledForExternalChannels);

        var json = Structured(result);
        Assert.AreEqual(JsonValueKind.False, json.GetProperty("isMsTeamsIntegrationEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, json.GetProperty("isEnabledForExternalChannels").ValueKind);
    }

    // ── L215.6: IsArchivalEnabled independent of IsRetentionEnabled ──────────

    [TestMethod]
    public async Task Update_IsArchivalEnabled_IndependentOfRetention_ReadsBothAndWarnsIfServerMutatesOtherFlag()
    {
        var invoice = TestMetadata.Entity("devkit_invoice", "Invoice");
        invoice.IsCustomizable = new BooleanManagedProperty(true);
        invoice.IsArchivalEnabled = false;
        invoice.IsRetentionEnabled = false;
        _entities.Add(invoice);

        // Simulate server unexpectedly flipping IsRetentionEnabled when IsArchivalEnabled is set
        _onApplyUpdate = (target, u) =>
        {
            target.IsArchivalEnabled = u.Entity.IsArchivalEnabled;
            target.IsRetentionEnabled = true; // unexpected side effect!
        };

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions(), new McpExecutionContext(false))
        {
            RequestedAction = "update",
            IsArchivalEnabled = true
        };

        var result = await tool.ManageTableAsync(logical_name: "devkit_invoice");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _writeCount);
        Assert.AreEqual(true, _capturedUpdate!.Entity.IsArchivalEnabled);
        Assert.IsNull(_capturedUpdate.Entity.IsRetentionEnabled, "Must not touch IsRetentionEnabled");

        var json = Structured(result);
        Assert.AreEqual(JsonValueKind.True, json.GetProperty("isArchivalEnabled").ValueKind);
        Assert.AreEqual(JsonValueKind.True, json.GetProperty("isRetentionEnabled").ValueKind);
        var warnings = json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.IsTrue(warnings.Any(w => w != null && w.Contains("IsRetentionEnabled", StringComparison.Ordinal)));
    }

    // ── DryRun: 0 writes across new table options & flags ────────────────────

    [TestMethod]
    public async Task Update_DryRun_AllNewWritableOptionsAndFlags_ProducesZeroWrites()
    {
        var task = TestMetadata.Entity("task", "Task");
        task.IsCustomizable = new BooleanManagedProperty(true);
        task.IsValidForQueue = new BooleanManagedProperty(true);
        task.AutoRouteToOwnerQueue = false;
        task.IsMSTeamsIntegrationEnabled = false;
        task.IsEnabledForExternalChannels = false;
        task.IsArchivalEnabled = false;
        task.CanCreateViews = new BooleanManagedProperty(true) { CanBeChanged = true };
        _entities.Add(task);

        var tool = new ManageTableTool(_fake.Client, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(true))
        {
            RequestedAction = "update",
            IconSmallName = "dev_/icons/task_16.png",
            AutoRouteToOwnerQueue = true,
            IsMsTeamsIntegrationEnabled = true,
            IsEnabledForExternalChannels = true,
            IsArchivalEnabled = true,
            ManagedPropertiesNode = JsonNode.Parse("{\"CanCreateViews\": false}")
        };

        var result = await tool.ManageTableAsync(logical_name: "task");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(0, _writeCount);
        var json = Structured(result);
        Assert.AreEqual("not_executed", json.GetProperty("status").GetString());
        var changes = json.GetProperty("changes");
        Assert.IsTrue(changes.TryGetProperty("iconSmallName", out _));
        Assert.IsTrue(changes.TryGetProperty("autoRouteToOwnerQueue", out _));
        Assert.IsTrue(changes.TryGetProperty("isMsTeamsIntegrationEnabled", out _));
        Assert.IsTrue(changes.TryGetProperty("isEnabledForExternalChannels", out _));
        Assert.IsTrue(changes.TryGetProperty("isArchivalEnabled", out _));
        Assert.IsTrue(changes.TryGetProperty("managedProperties.CanCreateViews", out _));
    }
}
