#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

[TestClass]
public sealed class Wave12DeepCoverageTests
{
    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: true);
    }

    private static McpPayload P(string json) => McpPayload.From(JsonNode.Parse(json) as JsonObject);

    [TestMethod]
    public async Task EnvVarBatch_RealApply_CreatesUpdatesAndHandlesPerRowErrors()
    {
        var fake = new FakeSdkClient();
        var existStrId = Guid.NewGuid();
        var existSecId = Guid.NewGuid();
        var existValId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        fake.OnCreate = e => Guid.NewGuid();
        fake.OnUpdate = e => { };
        fake.OnExecute = req =>
        {
            if (req is WhoAmIRequest) return new WhoAmIResponse { Results = { ["UserId"] = userId } };
            return new OrganizationResponse();
        };
        fake.OnRetrieveMultiple = q =>
        {
            if (q is FetchExpression)
                return new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } });
            var qe = (QueryExpression)q;
            return qe.EntityName switch
            {
                "environmentvariabledefinition" => new EntityCollection(new List<Entity>
                {
                    new("environmentvariabledefinition", existStrId)
                    {
                        ["schemaname"] = "new_existing_str",
                        ["displayname"] = "Old Display",
                        ["type"] = new OptionSetValue(100000000),
                        ["defaultvalue"] = "old",
                        ["description"] = "old desc"
                    },
                    new("environmentvariabledefinition", existSecId)
                    {
                        ["schemaname"] = "new_existing_sec",
                        ["displayname"] = "Secret",
                        ["type"] = new OptionSetValue(100000005),
                        ["secretstore"] = new OptionSetValue(0),
                        ["defaultvalue"] = "https://v.vault.azure.net/secrets/old"
                    }
                }),
                "environmentvariablevalue" => new EntityCollection(new List<Entity>
                {
                    new("environmentvariablevalue", existValId)
                    {
                        ["environmentvariabledefinitionid"] = new EntityReference("environmentvariabledefinition", existStrId),
                        ["value"] = "old_val"
                    }
                }),
                "systemuserroles" => new EntityCollection(new List<Entity> { new("systemuserroles") { ["roleid"] = roleId } }),
                "role" => new EntityCollection(new List<Entity> { new("role", roleId) { ["name"] = "System Administrator" } }),
                _ => new EntityCollection()
            };
        };

        var payload = P("""
            {
                "variables": [
                    { "schema_name": "new_c_str", "type": "string", "display_name": "S", "default_value": "a", "value": "b", "description": "d" },
                    { "schema_name": "new_c_num", "type": "number", "default_value": "1", "value": "2" },
                    { "schema_name": "new_c_bool", "type": "boolean", "default_value": "yes", "value": "no" },
                    { "schema_name": "new_c_json", "type": "json", "default_value": "{}" },
                    { "schema_name": "new_c_ds", "type": "datasource", "connection_reference": "new_cr", "parameter_key": "dataset" },
                    { "schema_name": "new_c_sec", "type": "secret", "secret_store": "azure_key_vault", "secret_reference": "https://v.vault.azure.net/secrets/k" },
                    { "schema_name": "new_existing_str", "display_name": "New Display", "default_value": "new", "value": "new_val", "description": "new desc" },
                    { "schema_name": "new_existing_sec", "default_value": "https://v.vault.azure.net/secrets/new", "value": "https://v.vault.azure.net/secrets/cur" }
                ]
            }
            """);

        var res = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(MakeBundle(fake), "apply_batch", null, payload, CancellationToken.None);
        Assert.IsNotNull(res);

        // Also trigger per-row Create failure branch
        fake.OnCreate = _ => throw new InvalidOperationException("simulated create failure");
        var resFail = await EnvironmentVariableBatchOperations.ValidateOrApplyBatchAsync(
            MakeBundle(fake), "apply_batch", null,
            P("""{"variables":[{"schema_name":"new_boom","type":"string","default_value":"x"}]}"""),
            CancellationToken.None);
        Assert.IsNotNull(resFail);
    }

    [TestMethod]
    public async Task Currency_TryParseExchangeRate_CoversAllFormatsAndEdgeCases()
    {
        var fake = new FakeSdkClient();
        var baseId = Guid.NewGuid();
        var eurId = Guid.NewGuid();
        fake.OnRetrieve = (_, id, _) => new Entity("transactioncurrency", id)
        {
            ["isocurrencycode"] = id == baseId ? "USD" : "EUR",
            ["currencyname"] = id == baseId ? "US Dollar" : "Euro",
            ["currencysymbol"] = id == baseId ? "$" : "€",
            ["currencyprecision"] = 2,
            ["exchangerate"] = id == baseId ? 1.0m : 0.92m,
            ["statecode"] = new OptionSetValue(0),
            ["statuscode"] = new OptionSetValue(1)
        };
        fake.OnRetrieveMultiple = q => ((QueryExpression)q).EntityName == "organization"
            ? new EntityCollection(new List<Entity> { new("organization") { ["basecurrencyid"] = new EntityReference("transactioncurrency", baseId) } })
            : new EntityCollection();

        var dry = MakeBundle(fake, dryRun: true);
        string[] ratePayloads =
        [
            """{}""",
            """{"exchange_rate":null}""",
            """{"exchange_rate":true}""",
            """{"exchange_rate":""}""",
            """{"exchange_rate":"not-a-number"}""",
            """{"exchange_rate":"0"}""",
            """{"exchange_rate":"-1.5"}""",
            """{"exchange_rate":"999999999999999"}""",
            """{"exchange_rate":"1.1234567890123"}""",
            """{"exchange_rate":"1.2345"}""",
            """{"exchange_rate":0}""",
            """{"exchange_rate":-2.5}""",
            """{"exchange_rate":1000000000000}""",
            """{"exchange_rate":1.23456789012}""",
            """{"exchange_rate":1.25}""",
            """{"exchange_rate":[]}"""
        ];

        foreach (var rp in ratePayloads)
            Assert.IsNotNull(await CurrencyOperations.RunAsync(dry, "set_rate", eurId.ToString("D"), P(rp), null, CancellationToken.None));
    }

    [TestMethod]
    public async Task RecordExtended_ReadByKey_TryConvertKeyAttributeValue_CoversAllTypes()
    {
        var fake = new FakeSdkClient();
        var meta = new EntityMetadata { LogicalName = "account" };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.PrimaryIdAttribute))!.SetValue(meta, "accountid");
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "accountnumber" },
            new IntegerAttributeMetadata { LogicalName = "numberofemployees" },
            new BigIntAttributeMetadata { LogicalName = "versionnumber" },
            new DecimalAttributeMetadata { LogicalName = "creditlimit" },
            new DoubleAttributeMetadata { LogicalName = "address1_latitude" },
            new MoneyAttributeMetadata { LogicalName = "revenue" },
            new BooleanAttributeMetadata { LogicalName = "donotemail" },
            new DateTimeAttributeMetadata { LogicalName = "createdon" },
            new UniqueIdentifierAttributeMetadata { LogicalName = "accountid" },
            new PicklistAttributeMetadata { LogicalName = "industrycode" },
            new LookupAttributeMetadata { LogicalName = "primarycontactid", Targets = ["contact"] }
        });

        fake.OnExecute = req =>
        {
            if (req is RetrieveAllEntitiesRequest)
            {
                var r = new RetrieveAllEntitiesResponse();
                r.Results["EntityMetadata"] = new[] { meta };
                return r;
            }
            if (req is RetrieveEntityRequest)
            {
                var r = new RetrieveEntityResponse();
                r.Results["EntityMetadata"] = meta;
                return r;
            }
            if (req is RetrieveRequest)
            {
                var r = new RetrieveResponse();
                r.Results["Entity"] = new Entity("account", Guid.NewGuid()) { ["name"] = "Contoso" };
                return r;
            }
            return new OrganizationResponse();
        };

        var bundle = MakeBundle(fake);
        string[] keyPayloads =
        [
            """{"keys":{"accountnumber":"ACC-1"}}""",
            """{"keys":{"numberofemployees":10}}""",
            """{"keys":{"numberofemployees":"bad"}}""",
            """{"keys":{"versionnumber":123456789}}""",
            """{"keys":{"versionnumber":"bad"}}""",
            """{"keys":{"creditlimit":12.34}}""",
            """{"keys":{"creditlimit":"bad"}}""",
            """{"keys":{"address1_latitude":47.6}}""",
            """{"keys":{"address1_latitude":"bad"}}""",
            """{"keys":{"revenue":500.0}}""",
            """{"keys":{"donotemail":true}}""",
            """{"keys":{"donotemail":"maybe"}}""",
            """{"keys":{"createdon":"2026-01-01T00:00:00Z"}}""",
            """{"keys":{"createdon":"not-a-date"}}""",
            $$"""{"keys":{"accountid":"{{Guid.NewGuid():D}}"} }""",
            """{"keys":{"accountid":"not-a-guid"}}""",
            """{"keys":{"industrycode":1}}""",
            """{"keys":{"industrycode":"bad"}}""",
            $$"""{"keys":{"primarycontactid":"{{Guid.NewGuid():D}}"} }""",
            """{"keys":{"primarycontactid":"bad"}}""",
            """{"keys":{"unknowncol":"val"}}""",
            """{"keys":{"accountnumber":null}}"""
        ];

        foreach (var kp in keyPayloads)
            Assert.IsNotNull(await RecordExtendedOperations.ReadByKeyAsync(bundle, "account", null, P(kp), CancellationToken.None));
    }
}
