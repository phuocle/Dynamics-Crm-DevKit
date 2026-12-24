using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.SearchRecords;

/// <summary>
/// Unit tests for DEVKIT-SEARCH-DATA-001 (L454.1: skip/facets/orderby; L454.2: suggest/autocomplete,
/// error classification for disabled/not-ready/429/invalid-field, and strict read-only safety).
/// </summary>
[TestClass]
public sealed class SearchRecordsToolTests_AdvancedSearch
{
    private const string AccountEntity = "accountsearchtarget";
    private const string ContactEntity = "contactsearchtarget";

    private FakeSdkClient _fake = null!;
    private RecordingSearchApi _searchApi = null!;
    private List<OrganizationRequest> _executedOrgRequests = null!;

    [TestInitialize]
    public void Setup()
    {
        _fake = new FakeSdkClient();
        _searchApi = new RecordingSearchApi();
        _executedOrgRequests = new List<OrganizationRequest>();

        _fake.OnExecute = request =>
        {
            _executedOrgRequests.Add(request);
            return request switch
            {
                RetrieveAllEntitiesRequest => new RetrieveAllEntitiesResponse
                {
                    Results =
                    {
                        ["EntityMetadata"] = new[]
                        {
                            TestMetadata.Entity(AccountEntity, "Account Search Target"),
                            TestMetadata.Entity(ContactEntity, "Contact Search Target")
                        }
                    }
                },
                _ => new OrganizationResponse()
            };
        };
    }

    [TestCleanup]
    public void Cleanup()
    {
        _fake.Dispose();
        _searchApi.Dispose();
    }

    private sealed class RecordingSearchApi : IWebApiExecutor, IDisposable
    {
        public Dictionary<string, string> Bodies { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, HttpStatusCode> StatusCodes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<(HttpMethod Method, string Endpoint, string Body)> Calls { get; } = new();
        private readonly List<HttpResponseMessage> _responses = new();

        public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string contentType = null, CancellationToken cancellationToken = default)
        {
            var key = queryString.Split('(')[0].Split('?')[0];
            Calls.Add((method, key, body ?? string.Empty));
            var status = StatusCodes.GetValueOrDefault(key, HttpStatusCode.OK);
            var content = Bodies.GetValueOrDefault(key, "{}");
            var response = new HttpResponseMessage(status) { Content = new StringContent(content) };
            _responses.Add(response);
            return response;
        }

        public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string contentType = null, CancellationToken cancellationToken = default)
            => Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));

        public string CurrentAccessToken => "fake-token";

        public void Dispose()
        {
            foreach (var response in _responses) response.Dispose();
        }
    }

    private SearchRecordsTool NewTool(bool dryRun = false) =>
        new(_fake.Client, new McpDryRunOptions { DryRun = dryRun }, _searchApi);

    // ──────────────────────────────────────────────
    // L454.1: skip, facets, orderby
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Search_MultiPageWithSkipFacetsOrderBy_SendsParametersAndReturnsPagedHitsAndFacets()
    {
        _searchApi.Bodies["searchquery"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new
            {
                Value = new[]
                {
                    new
                    {
                        Id = "11111111-1111-1111-1111-111111111111",
                        EntityName = AccountEntity,
                        ObjectTypeCode = 0,
                        Score = 9.5,
                        Attributes = new Dictionary<string, object>
                        {
                            ["@search.objecttypecode"] = 1,
                            ["name"] = "Contoso Seattle"
                        },
                        Highlights = new Dictionary<string, string[]>()
                    }
                },
                Count = 25,
                Facets = new Dictionary<string, object>
                {
                    ["address1_city"] = new[]
                    {
                        new { Value = "Seattle", Count = 15, DisplayValue = "Seattle" },
                        new { Value = "Redmond", Count = 10, DisplayValue = "Redmond" }
                    }
                }
            })
        });

        var result = await NewTool().search_records(
            null!,
            action: "search",
            search_term: "Contoso",
            entities: AccountEntity,
            top: 10,
            skip: 10,
            facets: "address1_city",
            orderby: "name asc");

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _searchApi.Calls.Count);
        Assert.AreEqual("searchquery", _searchApi.Calls[0].Endpoint);

        var req = JsonDocument.Parse(_searchApi.Calls[0].Body).RootElement;
        Assert.AreEqual(10, req.GetProperty("top").GetInt32());
        Assert.AreEqual(10, req.GetProperty("skip").GetInt32());
        CollectionAssert.AreEqual(
            new[] { "address1_city" },
            JsonSerializer.Deserialize<List<string>>(req.GetProperty("facets").GetString()!));
        CollectionAssert.AreEqual(
            new[] { "name asc" },
            JsonSerializer.Deserialize<List<string>>(req.GetProperty("orderby").GetString()!));

        var payload = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual(10, payload.GetProperty("skip").GetInt32());
        Assert.AreEqual(25, payload.GetProperty("totalCount").GetInt64());
        Assert.AreEqual(1, payload.GetProperty("records").GetArrayLength());

        var cityFacets = payload.GetProperty("facets").GetProperty("address1_city");
        Assert.AreEqual(2, cityFacets.GetArrayLength());
        Assert.AreEqual("Seattle", cityFacets[0].GetProperty("value").GetString());
        Assert.AreEqual(15, cityFacets[0].GetProperty("count").GetInt64());
        Assert.AreEqual("Seattle", cityFacets[0].GetProperty("displayValue").GetString());
    }

    [TestMethod]
    public async Task Search_EmptyFacetsReturned_PreservesRequestedFacetKeyWithEmptyArray()
    {
        _searchApi.Bodies["searchquery"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new
            {
                Value = Array.Empty<object>(),
                Count = 0,
                Facets = new Dictionary<string, object>
                {
                    ["address1_city"] = Array.Empty<object>()
                }
            })
        });

        var result = await NewTool().search_records(
            null!,
            action: "search",
            search_term: "nohits",
            facets: "address1_city, industrycode");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var payload = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        var facets = payload.GetProperty("facets");
        Assert.AreEqual(0, facets.GetProperty("address1_city").GetArrayLength());
        Assert.AreEqual(0, facets.GetProperty("industrycode").GetArrayLength());
    }

    [TestMethod]
    public async Task Search_OmittedNewParameters_PreservesBackwardCompatibleOutputShape()
    {
        _searchApi.Bodies["searchquery"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new
            {
                Value = new[]
                {
                    new
                    {
                        Id = "11111111-1111-1111-1111-111111111111",
                        EntityName = AccountEntity,
                        ObjectTypeCode = 0,
                        Score = 5.0,
                        Attributes = new Dictionary<string, object>
                        {
                            ["@search.objecttypecode"] = 1,
                            ["name"] = "Contoso"
                        },
                        Highlights = new Dictionary<string, string[]>()
                    }
                },
                Count = 1,
                Facets = new Dictionary<string, object>()
            })
        });

        var result = await NewTool().search_records(
            null!,
            action: "search",
            search_term: "Contoso");

        Assert.IsFalse(result.IsError == true, result.GetText());

        var req = JsonDocument.Parse(_searchApi.Calls[0].Body).RootElement;
        Assert.IsFalse(req.TryGetProperty("skip", out _));
        Assert.IsFalse(req.TryGetProperty("facets", out _));
        Assert.IsFalse(req.TryGetProperty("orderby", out _));

        var payload = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.IsFalse(payload.TryGetProperty("skip", out _));
        Assert.IsFalse(payload.TryGetProperty("facets", out _));
        Assert.IsFalse(payload.TryGetProperty("suggestions", out _));
        Assert.IsFalse(payload.TryGetProperty("value", out _));
        Assert.IsFalse(payload.TryGetProperty("completedQuery", out _));
        Assert.IsFalse(payload.TryGetProperty("errorCategory", out _));
    }

    [TestMethod]
    public async Task Search_FacetsWithOptionsAndJsonArray_ParsesAndSerializesCorrectly()
    {
        _searchApi.Bodies["searchquery"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new { Value = Array.Empty<object>(), Count = 0, Facets = new { } })
        });

        var result = await NewTool().search_records(
            null!,
            action: "search",
            search_term: "Contoso",
            facets: "address1_city,count:5;industrycode,sort:count",
            orderby: "[\"name asc\",\"createdon DESC\"]");

        Assert.IsFalse(result.IsError == true, result.GetText());
        var req = JsonDocument.Parse(_searchApi.Calls[0].Body).RootElement;
        CollectionAssert.AreEqual(
            new[] { "address1_city,count:5", "industrycode,sort:count" },
            JsonSerializer.Deserialize<List<string>>(req.GetProperty("facets").GetString()!));
        CollectionAssert.AreEqual(
            new[] { "name asc", "createdon desc" },
            JsonSerializer.Deserialize<List<string>>(req.GetProperty("orderby").GetString()!));
    }

    [TestMethod]
    public async Task Search_InvalidSkipNegativeOrAboveMax_ReturnsValidationError()
    {
        var negative = await NewTool().search_records(null!, action: "search", search_term: "Contoso", skip: -1);
        var tooLarge = await NewTool().search_records(null!, action: "search", search_term: "Contoso", skip: 1001);

        Assert.IsTrue(negative.IsError == true);
        StringAssert.Contains(negative.GetText(), "skip must be between 0 and 1000");

        Assert.IsTrue(tooLarge.IsError == true);
        StringAssert.Contains(tooLarge.GetText(), "skip must be between 0 and 1000");
        Assert.AreEqual(0, _searchApi.Calls.Count);
    }

    [TestMethod]
    public async Task Search_InvalidFacetOrOrderBySyntax_ReturnsValidationError()
    {
        var badFacet = await NewTool().search_records(null!, action: "search", search_term: "Contoso", facets: "bad field!");
        var badFacetOpt = await NewTool().search_records(null!, action: "search", search_term: "Contoso", facets: "address1_city,count:abc");
        var badOrderDir = await NewTool().search_records(null!, action: "search", search_term: "Contoso", orderby: "name sideways");
        var badOrderField = await NewTool().search_records(null!, action: "search", search_term: "Contoso", orderby: "bad$col asc");

        Assert.IsTrue(badFacet.IsError == true);
        StringAssert.Contains(badFacet.GetText(), "Invalid facet field");

        Assert.IsTrue(badFacetOpt.IsError == true);
        StringAssert.Contains(badFacetOpt.GetText(), "Invalid facet");

        Assert.IsTrue(badOrderDir.IsError == true);
        StringAssert.Contains(badOrderDir.GetText(), "Invalid orderby direction");

        Assert.IsTrue(badOrderField.IsError == true);
        StringAssert.Contains(badOrderField.GetText(), "Invalid orderby field");

        Assert.AreEqual(0, _searchApi.Calls.Count);
    }

    [TestMethod]
    public async Task Search_InvalidFieldReturnedByDataverse_ClassifiesAsInvalidFieldError()
    {
        _searchApi.StatusCodes["searchquery"] = HttpStatusCode.BadRequest;
        _searchApi.Bodies["searchquery"] = """{"error":{"code":"InvalidOrderBy","message":"The field 'unknown_col' is not sortable."}}""";

        var result = await NewTool().search_records(null!, action: "search", search_term: "Contoso", orderby: "unknown_col asc");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "400");
        StringAssert.Contains(result.GetText(), "search_status");
        var payload = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual("invalid_field", payload.GetProperty("details").GetProperty("errorCategory").GetString());
    }

    [TestMethod]
    public async Task Search_FuzzyParameterRejectedInSearchMode()
    {
        var result = await NewTool().search_records(null!, action: "search", search_term: "Contoso", fuzzy: true);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "fuzzy is only supported for action='suggest' or action='autocomplete'");
        Assert.AreEqual(0, _searchApi.Calls.Count);
    }

    // ──────────────────────────────────────────────
    // L454.2: suggest & autocomplete + error paths
    // ──────────────────────────────────────────────

    [TestMethod]
    public async Task Suggest_ValidQuery_CallsSearchSuggestAndReturnsDistinctSuggestionSchema()
    {
        _searchApi.Bodies["searchsuggest"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new
            {
                Value = new[]
                {
                    new
                    {
                        Text = "{crmhit}Contoso{/crmhit} Ltd",
                        Document = new Dictionary<string, object>
                        {
                            ["@search.objectid"] = "22222222-2222-2222-2222-222222222222",
                            ["@search.entityname"] = AccountEntity,
                            ["@search.objecttypecode"] = 1,
                            ["name"] = "Contoso Ltd",
                            ["address1_city"] = "Seattle"
                        }
                    }
                },
                QueryContext = new { OriginalQuery = "con" }
            })
        });

        var result = await NewTool().search_records(
            null!,
            action: "suggest",
            search_term: "con",
            entities: AccountEntity,
            top: 5,
            filter: "statecode eq 0",
            orderby: "name asc",
            fuzzy: true);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _searchApi.Calls.Count);
        Assert.AreEqual("searchsuggest", _searchApi.Calls[0].Endpoint);

        var req = JsonDocument.Parse(_searchApi.Calls[0].Body).RootElement;
        Assert.AreEqual("con", req.GetProperty("search").GetString());
        Assert.AreEqual(5, req.GetProperty("top").GetInt32());
        Assert.AreEqual("statecode eq 0", req.GetProperty("filter").GetString());
        Assert.IsTrue(req.GetProperty("fuzzy").GetBoolean());
        CollectionAssert.AreEqual(
            new[] { "name asc" },
            JsonSerializer.Deserialize<List<string>>(req.GetProperty("orderby").GetString()!));

        var payload = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual("suggest", payload.GetProperty("action").GetString());
        Assert.AreEqual(1, payload.GetProperty("returnedCount").GetInt32());
        Assert.IsFalse(payload.TryGetProperty("records", out _));
        Assert.IsFalse(payload.TryGetProperty("value", out _));
        Assert.IsFalse(payload.TryGetProperty("completedQuery", out _));

        var suggestion = payload.GetProperty("suggestions")[0];
        Assert.AreEqual("{crmhit}Contoso{/crmhit} Ltd", suggestion.GetProperty("text").GetString());
        Assert.AreEqual(AccountEntity, suggestion.GetProperty("entity").GetString());
        Assert.AreEqual("22222222-2222-2222-2222-222222222222", suggestion.GetProperty("recordId").GetString());
        Assert.AreEqual(1, suggestion.GetProperty("objectTypeCode").GetInt32());
        Assert.AreEqual("Contoso Ltd", suggestion.GetProperty("attributes").GetProperty("name").GetString());
        Assert.AreEqual("Seattle", suggestion.GetProperty("attributes").GetProperty("address1_city").GetString());
    }

    [TestMethod]
    public async Task Autocomplete_ValidQuery_CallsSearchAutocompleteAndReturnsDistinctCompletionSchema()
    {
        _searchApi.Bodies["searchautocomplete"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new
            {
                Value = "{crmhit}contoso{/crmhit} corp",
                QueryContext = new { OriginalQuery = "con" }
            })
        });

        var result = await NewTool().search_records(
            null!,
            action: "autocomplete",
            search_term: "con",
            entities: AccountEntity,
            filter: "statecode eq 0",
            fuzzy: true);

        Assert.IsFalse(result.IsError == true, result.GetText());
        Assert.AreEqual(1, _searchApi.Calls.Count);
        Assert.AreEqual("searchautocomplete", _searchApi.Calls[0].Endpoint);

        var req = JsonDocument.Parse(_searchApi.Calls[0].Body).RootElement;
        Assert.AreEqual("con", req.GetProperty("search").GetString());
        Assert.AreEqual("statecode eq 0", req.GetProperty("filter").GetString());
        Assert.IsTrue(req.GetProperty("fuzzy").GetBoolean());
        Assert.IsFalse(req.TryGetProperty("top", out _));
        Assert.IsFalse(req.TryGetProperty("skip", out _));
        Assert.IsFalse(req.TryGetProperty("facets", out _));
        Assert.IsFalse(req.TryGetProperty("orderby", out _));

        var payload = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual("autocomplete", payload.GetProperty("action").GetString());
        Assert.AreEqual("{crmhit}contoso{/crmhit} corp", payload.GetProperty("value").GetString());
        Assert.AreEqual("contoso corp", payload.GetProperty("completedQuery").GetString());
        Assert.IsFalse(payload.TryGetProperty("suggestions", out _));
        Assert.IsFalse(payload.TryGetProperty("records", out _));
        Assert.IsFalse(payload.TryGetProperty("facets", out _));
        Assert.IsFalse(payload.TryGetProperty("skip", out _));
    }

    [TestMethod]
    public async Task SuggestAndAutocomplete_DifferentSchemas_VerifiedSideBySide()
    {
        _searchApi.Bodies["searchsuggest"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new
            {
                Value = new[]
                {
                    new
                    {
                        Text = "Contoso",
                        Document = new Dictionary<string, object>
                        {
                            ["@search.objectid"] = "33333333-3333-3333-3333-333333333333",
                            ["@search.entityname"] = AccountEntity
                        }
                    }
                }
            })
        });
        _searchApi.Bodies["searchautocomplete"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new { Value = "contoso" })
        });

        var suggestResult = await NewTool().search_records(null!, action: "suggest", search_term: "con");
        var autocompleteResult = await NewTool().search_records(null!, action: "autocomplete", search_term: "con");

        var suggestJson = JsonDocument.Parse(suggestResult.StructuredContent!.Value.GetRawText()).RootElement;
        var autocompleteJson = JsonDocument.Parse(autocompleteResult.StructuredContent!.Value.GetRawText()).RootElement;

        Assert.IsTrue(suggestJson.TryGetProperty("suggestions", out _));
        Assert.IsFalse(suggestJson.TryGetProperty("completedQuery", out _));
        Assert.IsFalse(suggestJson.TryGetProperty("value", out _));

        Assert.IsTrue(autocompleteJson.TryGetProperty("completedQuery", out _));
        Assert.IsTrue(autocompleteJson.TryGetProperty("value", out _));
        Assert.IsFalse(autocompleteJson.TryGetProperty("suggestions", out _));
    }

    [TestMethod]
    public async Task Suggest_RejectsDisallowedSkipAndFacetsParameters()
    {
        var withSkip = await NewTool().search_records(null!, action: "suggest", search_term: "con", skip: 5);
        var withFacets = await NewTool().search_records(null!, action: "suggest", search_term: "con", facets: "address1_city");

        Assert.IsTrue(withSkip.IsError == true);
        StringAssert.Contains(withSkip.GetText(), "skip is not supported for action='suggest'");

        Assert.IsTrue(withFacets.IsError == true);
        StringAssert.Contains(withFacets.GetText(), "facets is not supported for action='suggest'");
        Assert.AreEqual(0, _searchApi.Calls.Count);
    }

    [TestMethod]
    public async Task Autocomplete_RejectsDisallowedSkipFacetsAndOrderByParameters()
    {
        var withSkip = await NewTool().search_records(null!, action: "autocomplete", search_term: "con", skip: 5);
        var withFacets = await NewTool().search_records(null!, action: "autocomplete", search_term: "con", facets: "address1_city");
        var withOrderBy = await NewTool().search_records(null!, action: "autocomplete", search_term: "con", orderby: "name asc");

        Assert.IsTrue(withSkip.IsError == true);
        StringAssert.Contains(withSkip.GetText(), "skip is not supported for action='autocomplete'");

        Assert.IsTrue(withFacets.IsError == true);
        StringAssert.Contains(withFacets.GetText(), "facets is not supported for action='autocomplete'");

        Assert.IsTrue(withOrderBy.IsError == true);
        StringAssert.Contains(withOrderBy.GetText(), "orderby is not supported for action='autocomplete'");
        Assert.AreEqual(0, _searchApi.Calls.Count);
    }

    [TestMethod]
    public async Task Status_RejectsSearchQueryParameters()
    {
        var result = await NewTool().search_records(null!, action: "status", skip: 5);

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "not supported for action='status'");
        Assert.AreEqual(0, _searchApi.Calls.Count);
    }

    [TestMethod]
    public async Task Suggest_SearchDisabled_ClassifiesAsSearchDisabledError()
    {
        _searchApi.Bodies["searchsuggest"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new
            {
                Error = new { Code = "0x80048d0b", Message = "Dataverse Search is not enabled for this environment." }
            })
        });

        var result = await NewTool().search_records(null!, action: "suggest", search_term: "con");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "search_status");
        var payload = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual("search_disabled", payload.GetProperty("details").GetProperty("errorCategory").GetString());
    }

    [TestMethod]
    public async Task Autocomplete_IndexNotReady_ClassifiesAsIndexNotReadyError()
    {
        _searchApi.StatusCodes["searchautocomplete"] = HttpStatusCode.ServiceUnavailable;
        _searchApi.Bodies["searchautocomplete"] = """{"error":{"code":"SearchIndexNotReady","message":"ProvisioningInProgress: search index is not ready."}}""";

        var result = await NewTool().search_records(null!, action: "autocomplete", search_term: "con");

        Assert.IsTrue(result.IsError == true);
        StringAssert.Contains(result.GetText(), "503");
        StringAssert.Contains(result.GetText(), "search_status");
        var payload = JsonDocument.Parse(result.StructuredContent!.Value.GetRawText()).RootElement;
        Assert.AreEqual("index_not_ready", payload.GetProperty("details").GetProperty("errorCategory").GetString());
    }

    [TestMethod]
    public async Task SearchAndSuggest_Http429Throttled_ClassifiesAsThrottledError()
    {
        _searchApi.StatusCodes["searchquery"] = HttpStatusCode.TooManyRequests;
        _searchApi.Bodies["searchquery"] = "Rate limit exceeded";
        _searchApi.StatusCodes["searchsuggest"] = HttpStatusCode.TooManyRequests;
        _searchApi.Bodies["searchsuggest"] = "Rate limit exceeded";

        var searchResult = await NewTool().search_records(null!, action: "search", search_term: "Contoso");
        var suggestResult = await NewTool().search_records(null!, action: "suggest", search_term: "Con");

        Assert.IsTrue(searchResult.IsError == true);
        StringAssert.Contains(searchResult.GetText(), "429");
        Assert.AreEqual("throttled", JsonDocument.Parse(searchResult.StructuredContent!.Value.GetRawText()).RootElement
            .GetProperty("details").GetProperty("errorCategory").GetString());

        Assert.IsTrue(suggestResult.IsError == true);
        StringAssert.Contains(suggestResult.GetText(), "429");
        Assert.AreEqual("throttled", JsonDocument.Parse(suggestResult.StructuredContent!.Value.GetRawText()).RootElement
            .GetProperty("details").GetProperty("errorCategory").GetString());
    }

    [TestMethod]
    public async Task AllSearchModes_ReadOnlyAndNeverInvokeRetrieveTotalRecordCount()
    {
        _searchApi.Bodies["searchquery"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new { Value = Array.Empty<object>(), Count = 0, Facets = new { } })
        });
        _searchApi.Bodies["searchsuggest"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new { Value = Array.Empty<object>() })
        });
        _searchApi.Bodies["searchautocomplete"] = JsonSerializer.Serialize(new
        {
            response = JsonSerializer.Serialize(new { Value = "" })
        });
        _searchApi.Bodies["searchstatus"] = """{"response":"{\"value\":{\"status\":\"Provisioned\",\"entitystatusresults\":[]}}"}""";
        _searchApi.Bodies["searchstatistics"] = """{"response":"{\"value\":{\"storagesizeinbytes\":0,\"storagesizeinmb\":0,\"documentcount\":0}}"}""";

        var tool = NewTool();
        await tool.search_records(null!, action: "search", search_term: "Contoso", entities: AccountEntity, skip: 10, facets: "address1_city", orderby: "name asc");
        await tool.search_records(null!, action: "suggest", search_term: "Con", entities: AccountEntity, orderby: "name asc", fuzzy: true);
        await tool.search_records(null!, action: "autocomplete", search_term: "Con", entities: AccountEntity, fuzzy: false);
        await tool.search_records(null!, action: "status");

        var allowedEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "searchquery", "searchsuggest", "searchautocomplete", "searchstatus", "searchstatistics"
        };
        Assert.IsTrue(_searchApi.Calls.All(c => allowedEndpoints.Contains(c.Endpoint)),
            "Only read-only Dataverse Search endpoints may be called.");

        Assert.IsFalse(_executedOrgRequests.Any(r =>
            r is CreateRequest or UpdateRequest or DeleteRequest or UpsertRequest ||
            string.Equals(r.RequestName, "RetrieveTotalRecordCount", StringComparison.OrdinalIgnoreCase)),
            "Search operations must be strictly read-only and must never call RetrieveTotalRecordCount.");
    }
}
