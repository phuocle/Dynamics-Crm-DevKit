#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;

[TestClass]
public sealed class Phase1PublisherSolutionTests_Step11
{
    [TestMethod]
    public async Task Detail_ReadsWebsiteAndContactFields()
    {
        using var fake = new FakeSdkClient();
        var pubId = Guid.NewGuid();
        var publisher = CreatePublisherEntity(pubId, "P1", "Publisher One", "p1", 10000,
            websiteUrl: "https://p1.example.org",
            email: "contact@p1.example.org",
            phone: "+1-555-0101",
            addressLine1: "100 Main St",
            addressLine2: "Suite 400",
            city: "Seattle",
            stateOrProvince: "WA",
            postalCode: "98101",
            country: "USA");

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName == "publisher" ? new EntityCollection([publisher]) : new EntityCollection();
        };

        var res = await PublisherManagement.RunAsync(CreateBundle(fake), "detail", "P1",
            McpPayload.From(null), null, null, CancellationToken.None);

        Assert.IsFalse(res.IsError == true);
        var pub = res.StructuredContent!.Value.GetProperty("publisher");
        Assert.AreEqual("https://p1.example.org", pub.GetProperty("websiteUrl").GetString());
        Assert.AreEqual("contact@p1.example.org", pub.GetProperty("email").GetString());
        Assert.AreEqual("+1-555-0101", pub.GetProperty("phone").GetString());
        Assert.AreEqual("100 Main St", pub.GetProperty("addressLine1").GetString());
        Assert.AreEqual("Suite 400", pub.GetProperty("addressLine2").GetString());
        Assert.AreEqual("Seattle", pub.GetProperty("city").GetString());
        Assert.AreEqual("WA", pub.GetProperty("stateOrProvince").GetString());
        Assert.AreEqual("98101", pub.GetProperty("postalCode").GetString());
        Assert.AreEqual("USA", pub.GetProperty("country").GetString());
        Assert.AreEqual("p1", pub.GetProperty("prefix").GetString());
        Assert.AreEqual(10000, pub.GetProperty("optionValuePrefix").GetInt32());
    }

    [TestMethod]
    public async Task Create_WritesAndReadsBackWebsiteAndContactFields()
    {
        using var fake = new FakeSdkClient();
        var created = new List<Entity>();
        var createdId = Guid.NewGuid();
        Entity? stored = null;

        fake.OnRetrieveMultiple = _ => new EntityCollection();
        fake.OnCreate = e =>
        {
            created.Add(e);
            stored = CloneWithId(e, createdId);
            return createdId;
        };
        fake.OnRetrieve = (entityName, id, _) =>
        {
            Assert.AreEqual("publisher", entityName);
            Assert.AreEqual(createdId, id);
            return stored!;
        };

        var payload = new JsonObject
        {
            ["display_name"] = "Contoso Apps",
            ["unique_name"] = "ContosoApps",
            ["prefix"] = "cnta",
            ["option_value_prefix"] = 20000,
            ["website_url"] = "https://contoso.example.org/support",
            ["email"] = "support@contoso.example.org",
            ["phone"] = "+1-555-0199",
            ["address_line1"] = "1 Microsoft Way",
            ["address_line2"] = "Bldg 9",
            ["city"] = "Redmond",
            ["state_or_province"] = "WA",
            ["postal_code"] = "98052",
            ["country"] = "United States"
        };

        var res = await PublisherManagement.RunAsync(CreateBundle(fake), "create", null,
            McpPayload.From(payload), null, null, CancellationToken.None);

        Assert.IsFalse(res.IsError == true);
        Assert.AreEqual(1, created.Count);
        var entity = created[0];
        Assert.AreEqual("https://contoso.example.org/support", entity["supportingwebsiteurl"]);
        Assert.AreEqual("support@contoso.example.org", entity["emailaddress"]);
        Assert.AreEqual("+1-555-0199", entity["address1_telephone1"]);
        Assert.AreEqual("1 Microsoft Way", entity["address1_line1"]);
        Assert.AreEqual("Bldg 9", entity["address1_line2"]);
        Assert.AreEqual("Redmond", entity["address1_city"]);
        Assert.AreEqual("WA", entity["address1_stateorprovince"]);
        Assert.AreEqual("98052", entity["address1_postalcode"]);
        Assert.AreEqual("United States", entity["address1_country"]);

        var root = res.StructuredContent!.Value;
        Assert.AreEqual("created", root.GetProperty("status").GetString());
        Assert.AreEqual("https://contoso.example.org/support", root.GetProperty("websiteUrl").GetString());
        Assert.AreEqual("support@contoso.example.org", root.GetProperty("email").GetString());
        var pub = root.GetProperty("publisher");
        Assert.AreEqual("https://contoso.example.org/support", pub.GetProperty("websiteUrl").GetString());
        Assert.AreEqual("support@contoso.example.org", pub.GetProperty("email").GetString());
        Assert.AreEqual("+1-555-0199", pub.GetProperty("phone").GetString());
        Assert.AreEqual("Redmond", pub.GetProperty("city").GetString());
        Assert.AreEqual("98052", pub.GetProperty("postalCode").GetString());
        Assert.AreEqual("United States", pub.GetProperty("country").GetString());
    }

    [TestMethod]
    public async Task Update_SingleFieldPatch_PreservesOmittedContactFieldsAndPrefix()
    {
        using var fake = new FakeSdkClient();
        var pubId = Guid.NewGuid();
        var stored = CreatePublisherEntity(pubId, "P1", "Publisher One", "p1", 10000,
            websiteUrl: "https://old.example.org",
            email: "keep@example.org",
            phone: "+1-555-0100",
            city: "Austin");
        var updated = new List<Entity>();

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName == "publisher" ? new EntityCollection([stored]) : new EntityCollection();
        };
        fake.OnUpdate = e =>
        {
            updated.Add(e);
            foreach (var kvp in e.Attributes)
                stored[kvp.Key] = kvp.Value;
        };
        fake.OnRetrieve = (_, _, _) => stored;

        var res = await PublisherManagement.RunAsync(CreateBundle(fake), "update", "P1",
            McpPayload.From(new JsonObject { ["website_url"] = "https://example.org" }),
            null, null, CancellationToken.None);

        Assert.IsFalse(res.IsError == true);
        Assert.AreEqual(1, updated.Count);
        Assert.AreEqual(1, updated[0].Attributes.Count, "Only the patched website field should be written.");
        Assert.AreEqual("https://example.org", updated[0]["supportingwebsiteurl"]);
        Assert.IsFalse(updated[0].Contains("emailaddress"));
        Assert.IsFalse(updated[0].Contains("address1_telephone1"));
        Assert.IsFalse(updated[0].Contains("address1_city"));
        Assert.IsFalse(updated[0].Contains("customizationprefix"));
        Assert.IsFalse(updated[0].Contains("customizationoptionvalueprefix"));

        var pub = res.StructuredContent!.Value.GetProperty("publisher");
        Assert.AreEqual("https://example.org", pub.GetProperty("websiteUrl").GetString());
        Assert.AreEqual("keep@example.org", pub.GetProperty("email").GetString());
        Assert.AreEqual("+1-555-0100", pub.GetProperty("phone").GetString());
        Assert.AreEqual("Austin", pub.GetProperty("city").GetString());
        Assert.AreEqual("p1", pub.GetProperty("prefix").GetString());
        Assert.AreEqual(10000, pub.GetProperty("optionValuePrefix").GetInt32());
    }

    [TestMethod]
    public async Task Update_ExplicitClearWithNullAndEmptyString_ClearsOnlySpecifiedFields()
    {
        using var fake = new FakeSdkClient();
        var pubId = Guid.NewGuid();
        var stored = CreatePublisherEntity(pubId, "P1", "Publisher One", "p1", 10000,
            websiteUrl: "https://example.org",
            email: "keep@example.org",
            phone: "+1-555-0100",
            city: "Seattle");
        var updated = new List<Entity>();

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName == "publisher" ? new EntityCollection([stored]) : new EntityCollection();
        };
        fake.OnUpdate = e =>
        {
            updated.Add(e);
            foreach (var kvp in e.Attributes)
                stored[kvp.Key] = kvp.Value;
        };
        fake.OnRetrieve = (_, _, _) => stored;

        var clearPayload = new JsonObject
        {
            ["website_url"] = null,
            ["phone"] = ""
        };

        var res = await PublisherManagement.RunAsync(CreateBundle(fake), "update", "P1",
            McpPayload.From(clearPayload), null, null, CancellationToken.None);

        Assert.IsFalse(res.IsError == true);
        Assert.AreEqual(1, updated.Count);
        Assert.AreEqual(2, updated[0].Attributes.Count);
        Assert.IsTrue(updated[0].Contains("supportingwebsiteurl"));
        Assert.IsNull(updated[0]["supportingwebsiteurl"]);
        Assert.IsTrue(updated[0].Contains("address1_telephone1"));
        Assert.IsNull(updated[0]["address1_telephone1"]);
        Assert.IsFalse(updated[0].Contains("emailaddress"));
        Assert.IsFalse(updated[0].Contains("address1_city"));
        Assert.IsFalse(updated[0].Contains("customizationprefix"));

        var pub = res.StructuredContent!.Value.GetProperty("publisher");
        Assert.AreEqual(JsonValueKind.Null, pub.GetProperty("websiteUrl").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, pub.GetProperty("phone").ValueKind);
        Assert.AreEqual("keep@example.org", pub.GetProperty("email").GetString());
        Assert.AreEqual("Seattle", pub.GetProperty("city").GetString());
        Assert.AreEqual("p1", pub.GetProperty("prefix").GetString());

        // Re-clearing already-null fields should be a no-op with 0 additional writes
        var noop = await PublisherManagement.RunAsync(CreateBundle(fake), "update", "P1",
            McpPayload.From(new JsonObject { ["website_url"] = null, ["phone"] = "   " }),
            null, null, CancellationToken.None);
        Assert.IsFalse(noop.IsError == true);
        Assert.AreEqual("no_changes", noop.StructuredContent!.Value.GetProperty("status").GetString());
        Assert.AreEqual(1, updated.Count);
    }

    [TestMethod]
    public async Task Validation_RejectsInvalidUrlEmailAndOverLength_WithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var pubId = Guid.NewGuid();
        var stored = CreatePublisherEntity(pubId, "P1", "Publisher One", "p1", 10000);
        var creates = 0;
        var updates = 0;

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName == "publisher" ? new EntityCollection([stored]) : new EntityCollection();
        };
        fake.OnCreate = _ => { creates++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => updates++;

        var conn = CreateBundle(fake);

        var invalidPayloads = new JsonObject[]
        {
            new() { ["website_url"] = "ftp://example.org" },
            new() { ["website_url"] = "not-a-url" },
            new() { ["website_url"] = "https://example.org/has space" },
            new() { ["website_url"] = "https://example.org/" + new string('a', 185) }, // > 200
            new() { ["email"] = "not-an-email" },
            new() { ["email"] = "user@localhost" },
            new() { ["email"] = "user@domain." },
            new() { ["email"] = new string('a', 92) + "@example.org" }, // > 100
            new() { ["phone"] = new string('1', 51) }, // > 50
            new() { ["address_line1"] = new string('a', 251) }, // > 250
            new() { ["address_line2"] = new string('b', 251) }, // > 250
            new() { ["city"] = new string('c', 81) }, // > 80
            new() { ["state_or_province"] = new string('s', 51) }, // > 50
            new() { ["postal_code"] = new string('9', 21) }, // > 20
            new() { ["country"] = new string('x', 81) }, // > 80
            new() { ["website_url"] = "https://a.example.org", ["supporting_website_url"] = "https://b.example.org" }
        };

        foreach (var bad in invalidPayloads)
        {
            var updateRes = await PublisherManagement.RunAsync(conn, "update", "P1",
                McpPayload.From(bad), null, null, CancellationToken.None);
            Assert.IsTrue(updateRes.IsError == true, $"Expected update error for payload: {bad.ToJsonString()}");

            var createPayload = (JsonObject)bad.DeepClone();
            createPayload["display_name"] = "New Pub";
            createPayload["prefix"] = "npub";
            var createRes = await PublisherManagement.RunAsync(conn, "create", null,
                McpPayload.From(createPayload), null, null, CancellationToken.None);
            Assert.IsTrue(createRes.IsError == true, $"Expected create error for payload: {bad.ToJsonString()}");
        }

        Assert.AreEqual(0, creates, "Invalid payloads must never create a publisher.");
        Assert.AreEqual(0, updates, "Invalid payloads must never update a publisher.");
    }

    [TestMethod]
    public async Task DryRun_CreateAndUpdate_PreviewContactChangesWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var pubId = Guid.NewGuid();
        var stored = CreatePublisherEntity(pubId, "P1", "Publisher One", "p1", 10000,
            websiteUrl: "https://old.example.org",
            email: "keep@example.org",
            phone: "+1-555-0100");
        var creates = 0;
        var updates = 0;

        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            return qe.EntityName == "publisher" ? new EntityCollection([stored]) : new EntityCollection();
        };
        fake.OnCreate = _ => { creates++; return Guid.NewGuid(); };
        fake.OnUpdate = _ => updates++;

        var dryConn = CreateBundle(fake, dryRun: true);

        var dryCreate = await PublisherManagement.RunAsync(dryConn, "create", null,
            McpPayload.From(new JsonObject
            {
                ["display_name"] = "Preview Pub",
                ["prefix"] = "prev",
                ["website_url"] = "https://preview.example.org",
                ["email"] = "preview@example.org",
                ["city"] = "Denver"
            }), null, null, CancellationToken.None);

        Assert.IsFalse(dryCreate.IsError == true);
        var createRoot = dryCreate.StructuredContent!.Value;
        Assert.AreEqual("not_executed", createRoot.GetProperty("status").GetString());
        Assert.AreEqual("https://preview.example.org", createRoot.GetProperty("websiteUrl").GetString());
        Assert.AreEqual("preview@example.org", createRoot.GetProperty("email").GetString());
        Assert.AreEqual("Denver", createRoot.GetProperty("city").GetString());
        Assert.AreEqual(0, creates);

        var dryUpdate = await PublisherManagement.RunAsync(dryConn, "update", "P1",
            McpPayload.From(new JsonObject
            {
                ["website_url"] = "https://example.org",
                ["phone"] = null
            }), null, null, CancellationToken.None);

        Assert.IsFalse(dryUpdate.IsError == true);
        var updateRoot = dryUpdate.StructuredContent!.Value;
        Assert.AreEqual("not_executed", updateRoot.GetProperty("status").GetString());
        var changes = updateRoot.GetProperty("changes");
        Assert.AreEqual("https://example.org", changes.GetProperty("websiteUrl").GetString());
        Assert.AreEqual(JsonValueKind.Null, changes.GetProperty("phone").ValueKind);
        Assert.IsFalse(changes.TryGetProperty("email", out _));
        Assert.AreEqual(0, updates);
    }

    [TestMethod]
    public void AllowedPayloadKeys_ExposesAllWebsiteAndContactKeys()
    {
        var keys = new HashSet<string>(PublisherManagement.AllowedPayloadKeys, StringComparer.OrdinalIgnoreCase);
        foreach (var expected in new[]
        {
            "unique_name", "display_name", "description", "prefix", "option_value_prefix",
            "website_url", "email", "phone", "address_line1", "address_line2",
            "city", "state_or_province", "postal_code", "country",
            "max_records", "include_microsoft", "backup_path"
        })
        {
            Assert.IsTrue(keys.Contains(expected), $"Expected AllowedPayloadKeys to contain '{expected}'.");
        }
    }

    private static Entity CreatePublisherEntity(
        Guid id,
        string uniqueName,
        string displayName,
        string prefix,
        int optionValuePrefix,
        string? websiteUrl = null,
        string? email = null,
        string? phone = null,
        string? addressLine1 = null,
        string? addressLine2 = null,
        string? city = null,
        string? stateOrProvince = null,
        string? postalCode = null,
        string? country = null)
    {
        var e = new Entity("publisher", id)
        {
            ["uniquename"] = uniqueName,
            ["friendlyname"] = displayName,
            ["customizationprefix"] = prefix,
            ["customizationoptionvalueprefix"] = optionValuePrefix,
            ["isreadonly"] = false
        };
        if (websiteUrl != null) e["supportingwebsiteurl"] = websiteUrl;
        if (email != null) e["emailaddress"] = email;
        if (phone != null) e["address1_telephone1"] = phone;
        if (addressLine1 != null) e["address1_line1"] = addressLine1;
        if (addressLine2 != null) e["address1_line2"] = addressLine2;
        if (city != null) e["address1_city"] = city;
        if (stateOrProvince != null) e["address1_stateorprovince"] = stateOrProvince;
        if (postalCode != null) e["address1_postalcode"] = postalCode;
        if (country != null) e["address1_country"] = country;
        return e;
    }

    private static Entity CloneWithId(Entity source, Guid id)
    {
        var clone = new Entity(source.LogicalName, id);
        foreach (var kvp in source.Attributes)
            clone[kvp.Key] = kvp.Value;
        return clone;
    }

    private static ConnectionBundle CreateBundle(FakeSdkClient fake, bool dryRun = false) =>
        new("default", fake.Client, dryRun, null, fake.Client, fake.Client, new FakeConnInfo(), null, null);

    private sealed class FakeConnInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://wu01-test.example.invalid");
        public string ConnectedOrgFriendlyName => "WU01 Test";
        public string ConnectedOrgUniqueName => "wu01test";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "test";
    }
}
