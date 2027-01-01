#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using FakeItEasy;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

/// <summary>
/// DEVKIT-CURRENCY-001 (L553.1) unit tests for <see cref="CurrencyOperations"/>.
/// </summary>
[TestClass]
public sealed class CurrencyOperationsTests
{
    private sealed class CurrencyStore
    {
        public Guid BaseCurrencyId { get; } = Guid.NewGuid();
        public Guid EurId { get; } = Guid.NewGuid();
        public Guid InactiveJpyId { get; } = Guid.NewGuid();
        public bool IsAdmin { get; set; } = true;
        public List<Entity> Currencies { get; } = [];
        public List<Entity> Created { get; } = [];
        public List<Entity> Updated { get; } = [];
        public List<string> TouchedNonCurrencyEntities { get; } = [];

        public CurrencyStore()
        {
            Currencies.Add(MakeCurrency(BaseCurrencyId, "USD", "US Dollar", "$", 2, 1.0m, 0, 1));
            Currencies.Add(MakeCurrency(EurId, "EUR", "Euro", "€", 2, 0.92m, 0, 1));
            Currencies.Add(MakeCurrency(InactiveJpyId, "JPY", "Japanese Yen", "¥", 0, 150.0m, 1, 2));
        }

        public static Entity MakeCurrency(Guid id, string iso, string name, string symbol, int precision, decimal rate, int state = 0, int status = 1) =>
            new("transactioncurrency", id)
            {
                ["transactioncurrencyid"] = id,
                ["isocurrencycode"] = iso,
                ["currencyname"] = name,
                ["currencysymbol"] = symbol,
                ["currencyprecision"] = precision,
                ["exchangerate"] = rate,
                ["statecode"] = new OptionSetValue(state),
                ["statuscode"] = new OptionSetValue(status)
            };

        public void Wire(FakeSdkClient fake)
        {
            fake.OnExecute = req =>
            {
                if (req is WhoAmIRequest)
                    return new WhoAmIResponse { Results = { ["UserId"] = Guid.NewGuid() } };
                return new OrganizationResponse();
            };

            fake.OnRetrieve = (entityName, id, _) =>
            {
                if (entityName == "transactioncurrency")
                {
                    var found = Currencies.FirstOrDefault(c => c.Id == id);
                    if (found != null) return CloneEntity(found);
                    throw new InvalidOperationException($"Currency {id} not found.");
                }
                throw new InvalidOperationException($"Unexpected Retrieve on {entityName}");
            };

            fake.OnRetrieveMultiple = query =>
            {
                if (query is FetchExpression)
                {
                    return IsAdmin
                        ? new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "System Administrator" }])
                        : new EntityCollection([new Entity("role", Guid.NewGuid()) { ["name"] = "Basic User" }]);
                }

                if (query is QueryExpression qe)
                {
                    if (qe.EntityName == "organization")
                    {
                        var baseCur = Currencies.First(c => c.Id == BaseCurrencyId);
                        return new EntityCollection([
                            new Entity("organization", Guid.NewGuid())
                            {
                                ["basecurrencyid"] = new EntityReference("transactioncurrency", BaseCurrencyId)
                                {
                                    Name = baseCur.GetAttributeValue<string>("currencyname")
                                }
                            }
                        ]);
                    }

                    if (qe.EntityName == "transactioncurrency")
                    {
                        IEnumerable<Entity> rows = Currencies;
                        foreach (var cond in qe.Criteria.Conditions)
                        {
                            if (cond.AttributeName == "statecode" && cond.Operator == ConditionOperator.Equal && cond.Values.Count > 0)
                            {
                                var targetState = Convert.ToInt32(cond.Values[0]);
                                rows = rows.Where(c => (c.GetAttributeValue<OptionSetValue>("statecode")?.Value ?? 0) == targetState);
                            }
                            else if (cond.AttributeName == "isocurrencycode" && cond.Operator == ConditionOperator.Equal && cond.Values.Count > 0)
                            {
                                var iso = cond.Values[0]?.ToString() ?? "";
                                rows = rows.Where(c => string.Equals(c.GetAttributeValue<string>("isocurrencycode"), iso, StringComparison.OrdinalIgnoreCase));
                            }
                        }

                        var ordered = rows
                            .OrderBy(c => c.GetAttributeValue<string>("isocurrencycode"), StringComparer.OrdinalIgnoreCase)
                            .Select(CloneEntity)
                            .ToList();
                        if (qe.TopCount.HasValue)
                            ordered = ordered.Take(qe.TopCount.Value).ToList();
                        return new EntityCollection(ordered);
                    }
                }

                return new EntityCollection();
            };

            fake.OnCreate = entity =>
            {
                if (entity.LogicalName != "transactioncurrency")
                    TouchedNonCurrencyEntities.Add($"create:{entity.LogicalName}");

                var id = entity.Id == Guid.Empty ? Guid.NewGuid() : entity.Id;
                var stored = new Entity(entity.LogicalName, id)
                {
                    ["transactioncurrencyid"] = id,
                    ["statecode"] = new OptionSetValue(0),
                    ["statuscode"] = new OptionSetValue(1)
                };
                foreach (var kv in entity.Attributes)
                    stored[kv.Key] = kv.Value;

                Currencies.Add(stored);
                Created.Add(CloneEntity(stored));
                return id;
            };

            fake.OnUpdate = entity =>
            {
                if (entity.LogicalName != "transactioncurrency")
                    TouchedNonCurrencyEntities.Add($"update:{entity.LogicalName}");

                var existing = Currencies.First(c => c.Id == entity.Id);
                foreach (var kv in entity.Attributes)
                    existing[kv.Key] = kv.Value;
                Updated.Add(CloneEntity(entity));
            };
        }

        private static Entity CloneEntity(Entity src)
        {
            var copy = new Entity(src.LogicalName, src.Id);
            foreach (var kv in src.Attributes)
                copy[kv.Key] = kv.Value;
            return copy;
        }
    }

    private static ConnectionBundle MakeBundle(FakeSdkClient fake, bool dryRun = false, bool bypass = true)
    {
        var connInfo = A.Fake<IMcpConnectionInfo>();
        A.CallTo(() => connInfo.ConnectedOrgUri).Returns(new Uri("https://test.crm.dynamics.com"));
        return new ConnectionBundle("default", fake.Client, dryRun, null, fake.Client, fake.Client, connInfo, null, null, bypassElicitation: bypass);
    }

    private static JsonElement Struct(CallToolResult r) =>
        JsonDocument.Parse(r.StructuredContent!.Value.GetRawText()).RootElement;

    private static string Text(CallToolResult r) =>
        string.Join("\n", r.Content.OfType<TextContentBlock>().Select(b => b.Text));

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> DeclineHandler() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "decline" });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> CancelHandler() =>
        (_, _) => Task.FromResult(new ElicitResult { Action = "cancel" });

    private static Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>> AcceptHandler(string field) =>
        (_, _) => Task.FromResult(new ElicitResult
        {
            Action = "accept",
            Content = new Dictionary<string, JsonElement>
            {
                [field] = JsonDocument.Parse("true").RootElement
            }
        });

    [TestMethod]
    public async Task List_And_Detail_ByGuidAndIsoCode_IdentifyBaseCurrency()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        // Default list excludes inactive
        var list = await CurrencyOperations.RunAsync(bundle, "", null, McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(list.IsError == true, Text(list));
        var listJson = Struct(list);
        Assert.AreEqual(2, listJson.GetProperty("total_count").GetInt32());
        Assert.AreEqual("USD", listJson.GetProperty("base_currency").GetProperty("iso_code").GetString());
        var currencies = listJson.GetProperty("currencies").EnumerateArray().ToArray();
        Assert.IsTrue(currencies.Single(c => c.GetProperty("iso_code").GetString() == "USD").GetProperty("is_base_currency").GetBoolean());
        Assert.IsFalse(currencies.Single(c => c.GetProperty("iso_code").GetString() == "EUR").GetProperty("is_base_currency").GetBoolean());

        // List with include_inactive=true and filter
        var listAll = await CurrencyOperations.RunAsync(bundle, "list", null,
            McpPayload.From(new JsonObject { ["include_inactive"] = true, ["filter"] = "yen" }),
            null, CancellationToken.None);
        Assert.IsFalse(listAll.IsError == true, Text(listAll));
        Assert.AreEqual(1, Struct(listAll).GetProperty("total_count").GetInt32());
        Assert.AreEqual("JPY", Struct(listAll).GetProperty("currencies")[0].GetProperty("iso_code").GetString());

        // Detail by GUID
        var detailByGuid = await CurrencyOperations.RunAsync(bundle, "detail", store.BaseCurrencyId.ToString("D"),
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detailByGuid.IsError == true, Text(detailByGuid));
        var guidJson = Struct(detailByGuid);
        Assert.AreEqual("USD", guidJson.GetProperty("iso_code").GetString());
        Assert.IsTrue(guidJson.GetProperty("is_base_currency").GetBoolean());
        Assert.AreEqual(1.0m, guidJson.GetProperty("exchange_rate").GetDecimal());

        // Detail by ISO code (case-insensitive)
        var detailByIso = await CurrencyOperations.RunAsync(bundle, "detail", "eur",
            McpPayload.From(null), null, CancellationToken.None);
        Assert.IsFalse(detailByIso.IsError == true, Text(detailByIso));
        var isoJson = Struct(detailByIso);
        Assert.AreEqual(store.EurId.ToString("D"), isoJson.GetProperty("transactioncurrency_id").GetString());
        Assert.IsFalse(isoJson.GetProperty("is_base_currency").GetBoolean());
        Assert.AreEqual(0.92m, isoJson.GetProperty("exchange_rate").GetDecimal());
    }

    [TestMethod]
    public async Task Create_ValidNewCurrency_ReReadsAndDoesNotTouchUserSettingsOrBaseCurrency()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake, bypass: false);

        var result = await CurrencyOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "vnd",
                ["name"] = "Vietnamese Dong",
                ["symbol"] = "₫",
                ["precision"] = 0,
                ["exchange_rate"] = 25450.5m
            }),
            AcceptHandler("confirmCreateCurrency"), CancellationToken.None);

        Assert.IsFalse(result.IsError == true, Text(result));
        var json = Struct(result);
        Assert.AreEqual("created", json.GetProperty("status").GetString());
        Assert.AreEqual("VND", json.GetProperty("iso_code").GetString());
        Assert.AreEqual("Vietnamese Dong", json.GetProperty("name").GetString());
        Assert.AreEqual("₫", json.GetProperty("symbol").GetString());
        Assert.AreEqual(0, json.GetProperty("precision").GetInt32());
        Assert.AreEqual(25450.5m, json.GetProperty("exchange_rate").GetDecimal());
        Assert.IsFalse(json.GetProperty("is_base_currency").GetBoolean());
        Assert.AreEqual("USD", json.GetProperty("base_currency").GetProperty("iso_code").GetString());
        Assert.IsTrue(Guid.TryParse(json.GetProperty("transactioncurrency_id").GetString(), out var createdId));
        Assert.AreNotEqual(Guid.Empty, createdId);

        Assert.AreEqual(1, store.Created.Count);
        Assert.AreEqual(0, store.Updated.Count);
        Assert.AreEqual(0, store.TouchedNonCurrencyEntities.Count);
    }

    [TestMethod]
    public async Task Create_DuplicateIsoCode_IsBlockedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        var result = await CurrencyOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "EUR",
                ["name"] = "Duplicate Euro",
                ["symbol"] = "€",
                ["precision"] = 2,
                ["exchange_rate"] = 0.95m
            }),
            null, CancellationToken.None);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(Text(result), "already exists");
        Assert.AreEqual("blocked_duplicate_iso_code", Struct(result).GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(0, store.Created.Count);
        Assert.AreEqual(0, store.Updated.Count);
    }

    [TestMethod]
    public async Task Create_And_SetRate_RejectZeroAndNegativeExchangeRate_IncludingVndZeroExample()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        // Verbatim mock test example: ISO=VND, exchange_rate=0 -> error, 0 writes, base currency & user settings unchanged
        var vndZero = await CurrencyOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "VND",
                ["name"] = "Vietnamese Dong",
                ["symbol"] = "₫",
                ["precision"] = 0,
                ["exchange_rate"] = 0
            }),
            null, CancellationToken.None);
        Assert.IsTrue(vndZero.IsError == true);
        StringAssert.Contains(Text(vndZero), "positive");

        var createNeg = await CurrencyOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "VND",
                ["name"] = "Vietnamese Dong",
                ["symbol"] = "₫",
                ["precision"] = 0,
                ["exchange_rate"] = -12.5m
            }),
            null, CancellationToken.None);
        Assert.IsTrue(createNeg.IsError == true);

        var setZero = await CurrencyOperations.RunAsync(bundle, "set_rate", "EUR",
            McpPayload.From(new JsonObject { ["exchange_rate"] = 0 }),
            null, CancellationToken.None);
        Assert.IsTrue(setZero.IsError == true);

        var setNeg = await CurrencyOperations.RunAsync(bundle, "set_rate", "EUR",
            McpPayload.From(new JsonObject { ["exchange_rate"] = -0.5m }),
            null, CancellationToken.None);
        Assert.IsTrue(setNeg.IsError == true);

        Assert.AreEqual(0, store.Created.Count);
        Assert.AreEqual(0, store.Updated.Count);
        Assert.AreEqual(0, store.TouchedNonCurrencyEntities.Count);
    }

    [TestMethod]
    public async Task PrecisionValidation_And_ExchangeRateRounding()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        // Out-of-range precision (<0, >4) and non-integer rejected
        foreach (var badPrecision in new JsonNode[] { -1, 5, 1.5, "abc" })
        {
            var bad = await CurrencyOperations.RunAsync(bundle, "create", null,
                McpPayload.From(new JsonObject
                {
                    ["iso_code"] = "SGD",
                    ["name"] = "Singapore Dollar",
                    ["symbol"] = "S$",
                    ["precision"] = badPrecision.DeepClone(),
                    ["exchange_rate"] = 1.35m
                }),
                null, CancellationToken.None);
            Assert.IsTrue(bad.IsError == true, $"Expected precision {badPrecision} to fail.");
        }

        // Exchange rate rounding to 0 at 10 decimal places is rejected
        var underflow = await CurrencyOperations.RunAsync(bundle, "set_rate", "EUR",
            McpPayload.From(new JsonObject { ["exchange_rate"] = "0.00000000001" }),
            null, CancellationToken.None);
        Assert.IsTrue(underflow.IsError == true);
        StringAssert.Contains(Text(underflow), "rounds to 0");

        // Exchange rate > 10 decimal places rounds AwayFromZero to 10 decimal places
        var rounded = await CurrencyOperations.RunAsync(bundle, "set_rate", "EUR",
            McpPayload.From(new JsonObject { ["exchange_rate"] = "0.91234567895" }),
            null, CancellationToken.None);
        Assert.IsFalse(rounded.IsError == true, Text(rounded));
        var roundedJson = Struct(rounded);
        Assert.AreEqual(0.9123456790m, roundedJson.GetProperty("exchange_rate").GetDecimal());
        Assert.IsTrue(roundedJson.GetProperty("was_rounded").GetBoolean());

        // Valid precision boundary 4 succeeds
        var prec4 = await CurrencyOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "KWD",
                ["name"] = "Kuwaiti Dinar",
                ["symbol"] = "KD",
                ["precision"] = 4,
                ["exchange_rate"] = 0.3075m
            }),
            null, CancellationToken.None);
        Assert.IsFalse(prec4.IsError == true, Text(prec4));
        Assert.AreEqual(4, Struct(prec4).GetProperty("precision").GetInt32());
    }

    [TestMethod]
    public async Task SetRate_And_UpdateRate_OnBaseCurrency_AreBlockedWithZeroWrites()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        var setBase = await CurrencyOperations.RunAsync(bundle, "set_rate", "USD",
            McpPayload.From(new JsonObject { ["exchange_rate"] = 1.25m }),
            null, CancellationToken.None);
        Assert.IsTrue(setBase.IsError == true);
        StringAssert.Contains(Text(setBase), "base currency");
        Assert.AreEqual("blocked_base_currency_rate", Struct(setBase).GetProperty("details").GetProperty("status").GetString());

        var updateBaseRate = await CurrencyOperations.RunAsync(bundle, "update", store.BaseCurrencyId.ToString("D"),
            McpPayload.From(new JsonObject { ["exchange_rate"] = 2.0m }),
            null, CancellationToken.None);
        Assert.IsTrue(updateBaseRate.IsError == true);
        StringAssert.Contains(Text(updateBaseRate), "base currency");
        Assert.AreEqual("blocked_base_currency_rate", Struct(updateBaseRate).GetProperty("details").GetProperty("status").GetString());

        Assert.AreEqual(0, store.Updated.Count);
        Assert.AreEqual(0, store.Created.Count);
    }

    [TestMethod]
    public async Task SetRate_And_Update_OnNonBaseCurrency_ReturnBeforeAndAfterValues()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        var setRate = await CurrencyOperations.RunAsync(bundle, "set_rate", "EUR",
            McpPayload.From(new JsonObject { ["exchange_rate"] = 0.95m }),
            null, CancellationToken.None);
        Assert.IsFalse(setRate.IsError == true, Text(setRate));
        var setJson = Struct(setRate);
        Assert.AreEqual("updated", setJson.GetProperty("status").GetString());
        Assert.AreEqual(store.EurId.ToString("D"), setJson.GetProperty("transactioncurrency_id").GetString());
        Assert.AreEqual(0.92m, setJson.GetProperty("previous_exchange_rate").GetDecimal());
        Assert.AreEqual(0.95m, setJson.GetProperty("exchange_rate").GetDecimal());
        Assert.AreEqual("USD", setJson.GetProperty("base_currency").GetProperty("iso_code").GetString());

        // Update metadata + rate
        var update = await CurrencyOperations.RunAsync(bundle, "update", "EUR",
            McpPayload.From(new JsonObject { ["name"] = "Euro (EU)", ["precision"] = 3, ["exchange_rate"] = 0.96m }),
            null, CancellationToken.None);
        Assert.IsFalse(update.IsError == true, Text(update));
        var updJson = Struct(update);
        Assert.AreEqual("updated", updJson.GetProperty("status").GetString());
        Assert.AreEqual("Euro", updJson.GetProperty("before").GetProperty("name").GetString());
        Assert.AreEqual("Euro (EU)", updJson.GetProperty("after").GetProperty("name").GetString());
        Assert.AreEqual(0.95m, updJson.GetProperty("previous_exchange_rate").GetDecimal());
        Assert.AreEqual(0.96m, updJson.GetProperty("exchange_rate").GetDecimal());

        // Update changing ISO code to duplicate is blocked
        var dupIsoUpdate = await CurrencyOperations.RunAsync(bundle, "update", "EUR",
            McpPayload.From(new JsonObject { ["iso_code"] = "USD" }),
            null, CancellationToken.None);
        Assert.IsTrue(dupIsoUpdate.IsError == true);
        Assert.AreEqual("blocked_duplicate_iso_code", Struct(dupIsoUpdate).GetProperty("details").GetProperty("status").GetString());
        Assert.AreEqual(2, store.Updated.Count);
    }

    [TestMethod]
    public async Task DryRun_PreviewsWithoutExecutingAnyWrites()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var dryBundle = MakeBundle(fake, dryRun: true);

        var dryCreate = await CurrencyOperations.RunAsync(dryBundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "VND",
                ["name"] = "Vietnamese Dong",
                ["symbol"] = "₫",
                ["precision"] = 0,
                ["exchange_rate"] = 25000m
            }),
            null, CancellationToken.None);
        Assert.IsFalse(dryCreate.IsError == true, Text(dryCreate));
        Assert.AreEqual("not_executed", Struct(dryCreate).GetProperty("status").GetString());

        var dryUpdate = await CurrencyOperations.RunAsync(dryBundle, "update", "EUR",
            McpPayload.From(new JsonObject { ["name"] = "Euro New" }),
            null, CancellationToken.None);
        Assert.IsFalse(dryUpdate.IsError == true, Text(dryUpdate));
        Assert.AreEqual("not_executed", Struct(dryUpdate).GetProperty("status").GetString());

        var drySetRate = await CurrencyOperations.RunAsync(dryBundle, "set_rate", "EUR",
            McpPayload.From(new JsonObject { ["exchange_rate"] = 0.99m }),
            null, CancellationToken.None);
        Assert.IsFalse(drySetRate.IsError == true, Text(drySetRate));
        Assert.AreEqual("not_executed", Struct(drySetRate).GetProperty("status").GetString());
        Assert.AreEqual(0.92m, Struct(drySetRate).GetProperty("previous_exchange_rate").GetDecimal());
        Assert.AreEqual(0.99m, Struct(drySetRate).GetProperty("exchange_rate").GetDecimal());

        Assert.AreEqual(0, store.Created.Count);
        Assert.AreEqual(0, store.Updated.Count);
    }

    [TestMethod]
    public async Task ConfirmationCancelledOrDeclined_BlocksWrites()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake, bypass: false);

        var declinedCreate = await CurrencyOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "VND",
                ["name"] = "Vietnamese Dong",
                ["symbol"] = "₫",
                ["precision"] = 0,
                ["exchange_rate"] = 25000m
            }),
            DeclineHandler(), CancellationToken.None);
        Assert.IsFalse(declinedCreate.IsError == true);
        Assert.AreEqual("confirmation_declined", Struct(declinedCreate).GetProperty("status").GetString());

        var cancelledSetRate = await CurrencyOperations.RunAsync(bundle, "set_rate", "EUR",
            McpPayload.From(new JsonObject { ["exchange_rate"] = 0.99m }),
            CancelHandler(), CancellationToken.None);
        Assert.IsFalse(cancelledSetRate.IsError == true);
        Assert.AreEqual("confirmation_declined", Struct(cancelledSetRate).GetProperty("status").GetString());

        var unavailableUpdate = await CurrencyOperations.RunAsync(bundle, "update", "EUR",
            McpPayload.From(new JsonObject { ["name"] = "Euro New" }),
            null, CancellationToken.None);
        Assert.IsFalse(unavailableUpdate.IsError == true);
        Assert.AreEqual("confirmation_unavailable", Struct(unavailableUpdate).GetProperty("status").GetString());

        Assert.AreEqual(0, store.Created.Count);
        Assert.AreEqual(0, store.Updated.Count);
    }

    [TestMethod]
    public async Task MissingSystemAdministratorPermission_BlocksWritesWithZeroMutations()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore { IsAdmin = false };
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        var createDenied = await CurrencyOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "VND",
                ["name"] = "Vietnamese Dong",
                ["symbol"] = "₫",
                ["precision"] = 0,
                ["exchange_rate"] = 25000m
            }),
            null, CancellationToken.None);
        Assert.IsTrue(createDenied.IsError == true);
        StringAssert.Contains(Text(createDenied), "System Administrator");

        var setRateDenied = await CurrencyOperations.RunAsync(bundle, "set_rate", "EUR",
            McpPayload.From(new JsonObject { ["exchange_rate"] = 0.99m }),
            null, CancellationToken.None);
        Assert.IsTrue(setRateDenied.IsError == true);
        StringAssert.Contains(Text(setRateDenied), "System Administrator");

        var updateDenied = await CurrencyOperations.RunAsync(bundle, "update", "EUR",
            McpPayload.From(new JsonObject { ["name"] = "Euro New" }),
            null, CancellationToken.None);
        Assert.IsTrue(updateDenied.IsError == true);
        StringAssert.Contains(Text(updateDenied), "System Administrator");

        Assert.AreEqual(0, store.Created.Count);
        Assert.AreEqual(0, store.Updated.Count);
    }

    [TestMethod]
    public async Task UserSettingsLookups_ListCurrencies_StillReadsNewlyCreatedCurrency()
    {
        using var fake = new FakeSdkClient();
        var store = new CurrencyStore();
        store.Wire(fake);
        var bundle = MakeBundle(fake);

        var created = await CurrencyOperations.RunAsync(bundle, "create", null,
            McpPayload.From(new JsonObject
            {
                ["iso_code"] = "VND",
                ["name"] = "Vietnamese Dong",
                ["symbol"] = "₫",
                ["precision"] = 0,
                ["exchange_rate"] = 25450m
            }),
            null, CancellationToken.None);
        Assert.IsFalse(created.IsError == true, Text(created));

        var parseErr = UserSettingsInput.Parse("list_currencies", null, McpPayload.From(null), out var lookupInput);
        Assert.IsNull(parseErr);

        var lookupResult = UserSettingsLookups.List(fake.Client, lookupInput, CancellationToken.None);
        Assert.IsFalse(lookupResult.IsError == true, Text(lookupResult));
        var lookupJson = Struct(lookupResult);
        var codes = lookupJson.GetProperty("currencies")
            .EnumerateArray()
            .Select(c => c.GetProperty("isoCode").GetString())
            .ToArray();

        CollectionAssert.Contains(codes, "USD");
        CollectionAssert.Contains(codes, "EUR");
        CollectionAssert.Contains(codes, "VND");
        CollectionAssert.DoesNotContain(codes, "JPY"); // inactive excluded by UserSettingsLookups
    }
}
