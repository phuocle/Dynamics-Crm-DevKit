using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public class SearchRecordsTool : McpToolBase
    {
        private const int MaxSkip = 1000;
        private const int MaxFacetsCount = 20;
        private const int MaxOrderByCount = 10;
        private static readonly Regex ValidFieldPattern = new(@"^(@search\.[a-zA-Z0-9_]+|[a-zA-Z_][a-zA-Z0-9_]*)$", RegexOptions.Compiled);
        private static readonly Regex ValidFacetOptionPattern = new(@"^(count:\d+|sort:(count|value)|interval:\d+|values:[^;""'\s]+|timeoffset:[+-]?\d+)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex CrmHitTagPattern = new(@"\{/?crmhit\}", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly IOrganizationService _orgService;
        private readonly IWebApiExecutor _webApi;
        private readonly McpDryRunOptions _options;
        internal string _envFolder = "default";

        private readonly DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver _connections;

        public SearchRecordsTool(IOrganizationService orgService, McpDryRunOptions options, IWebApiExecutor webApi) : this(orgService, options, webApi, null) { }

        [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
        public SearchRecordsTool(IOrganizationService orgService, McpDryRunOptions options, IWebApiExecutor webApi, DynamicsCrm.DevKit.Cli.Mcp.IMcpConnectionResolver connections)
        {
            _connections = connections;
            _orgService = orgService;
            _webApi = webApi;
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        
        [Description(
            "Search Dataverse records or inspect Dataverse Search provisioning status.\n\n" +
            "WHEN TO USE:\n" +
            "- Find records by keywords across one or more searchable tables\n" +
            "- Diagnose whether Dataverse Search and entity indexes are ready\n" +
            "- detail_level='full' → raw API payload saved to {workspace}/.devkit/{envId}/search/ (workspace auto-resolved from MCP roots or server cwd; path returned in the result's filePath); read it with file tools\n\n" +
            "Read docs://data_operations_guide for search operators, filtering and prerequisites.\n\n" +
            "RELATED TOOLS:\n" +
            "- query_data(mode='fetchxml') → deterministic field filters and joins\n" +
            "- inspect_metadata(resource='tables') → discover searchable entity logical names")]
        public System.Threading.Tasks.Task<CallToolResult> InvokeAsync(
            McpServer server,
            [Description("'search' (default) or 'status'.")] string action = "search",
            [Description("Required for search. 1-100 chars. Operators: + (AND), | (OR), - (NOT), * (wildcard), \"phrase\", () (group).")] string search_term = "",
            [Description("Comma-separated Display Names or logical names (e.g. 'Account,contact'). Empty = all searchable.")] string entities = "",
            [Description("Max results to return. 1-100 (default 50).")] int top = 50,
            [Description("OData filter applied after search. e.g. 'statecode eq 0'.")] string filter = "",
            [Description("DETAIL: 'compact' (default) or 'full' — full writes the raw API payload to {workspace}/.devkit/{envId}/search/ (workspace auto-resolved).")] string detail_level = "compact",
            [Description(DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.EnvDescription)] string env = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            return DynamicsCrm.DevKit.Cli.Mcp.McpToolInvocation.InvokeAsync(_connections, env, conn =>
            {
                var worker = new SearchRecordsTool(conn.OrgService, conn.Options, conn.WebApi) { _envFolder = conn.EnvFolderName };
                return worker.search_records(server, action, search_term, entities, top, filter, detail_level);
            }, cancellationToken);
        }

        public async Task<CallToolResult> search_records(
            McpServer server,
            [Description("'search' (default), 'status', 'suggest', or 'autocomplete'.")] string action = "search",
            [Description("Required for search, suggest, and autocomplete. 1-100 chars. Operators: + (AND), | (OR), - (NOT), * (wildcard), \"phrase\", () (group).")] string search_term = "",
            [Description("Comma-separated Display Names or logical names (e.g. 'Account,contact'). Empty = all searchable.")] string entities = "",
            [Description("Max results to return. 1-100 (default 50).")] int top = 50,
            [Description("OData filter applied after search. e.g. 'statecode eq 0'.")] string filter = "",
            [Description("DETAIL: 'compact' (default) or 'full' — full writes the raw API payload to {workspace}/.devkit/{envId}/search/ (workspace auto-resolved).")] string detail_level = "compact",
            [Description("search only: number of results to skip for paging (0-1000).")] int? skip = null,
            [Description("search only: comma/semicolon-separated facet specs (e.g. 'address1_city' or 'address1_city,count:5;industrycode') or JSON string array.")] string facets = "",
            [Description("search/suggest: comma-separated sort clauses (e.g. 'name asc, createdon desc') or JSON string array.")] string orderby = "",
            [Description("suggest/autocomplete: enable fuzzy matching for misspellings.")] bool? fuzzy = null)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(action))
                    return Error("action is required.", "Valid values: 'search', 'status', 'suggest', 'autocomplete'.");

                var detailLevel = (detail_level ?? "compact").Trim().ToLowerInvariant();
                if (detailLevel is not ("compact" or "full"))
                    return Error($"'{detail_level}' is not a valid detail_level.", "Valid values: compact, full.");

                var workspaceFolder = detailLevel == "full" ? await WorkspaceFolderHelper.GetAsync(server) : "";

                var normalized = action.Trim().ToLowerInvariant();
                if (normalized == "search")
                    return ExecuteSearch(search_term, entities, top, filter, detailLevel, workspaceFolder, skip, facets, orderby, fuzzy);
                if (normalized == "status")
                {
                    if (skip.HasValue || !string.IsNullOrWhiteSpace(facets) || !string.IsNullOrWhiteSpace(orderby) || fuzzy.HasValue)
                        return Error("Parameters skip, facets, orderby, and fuzzy are not supported for action='status'.",
                            "Omit search query parameters when checking search status.");
                    return ExecuteStatus(detailLevel, workspaceFolder);
                }
                if (normalized == "suggest")
                    return ExecuteSuggest(search_term, entities, top, filter, detailLevel, workspaceFolder, skip, facets, orderby, fuzzy);
                if (normalized == "autocomplete")
                    return ExecuteAutocomplete(search_term, entities, filter, detailLevel, workspaceFolder, skip, facets, orderby, fuzzy);

                return Error($"Invalid action '{action}'.", "Valid values: 'search', 'status', 'suggest', 'autocomplete'.");
            }
            catch (Exception ex)
            {
                return ThrowExceptionFriendly(ex);
            }
        }

        // ── Action: search ──────────────────────────────────────────────────────

        private CallToolResult ExecuteSearch(string searchTerm, string entities, int top, string filter, string detailLevel, string workspaceFolder,
            int? skip = null, string facets = "", string orderby = "", bool? fuzzy = null)
        {
            if (fuzzy.HasValue)
                return Error("fuzzy is only supported for action='suggest' or action='autocomplete'.",
                    "Omit fuzzy when using action='search'.");

            if (string.IsNullOrWhiteSpace(searchTerm))
                return Error("search_term is required when action='search'.",
                    "Provide 1-100 chars. Operators: + (AND), | (OR), - (NOT), * (wildcard), \"phrase\", () (group).");

            var trimmedTerm = searchTerm.Trim();
            if (trimmedTerm.Length > 100)
                return Error("search_term must be 100 characters or less.",
                    "Provide 1-100 chars. Operators: + (AND), | (OR), - (NOT), * (wildcard), \"phrase\", () (group).");

            if (skip.HasValue && (skip.Value < 0 || skip.Value > MaxSkip))
                return Error($"skip must be between 0 and {MaxSkip}.",
                    $"Provide a skip value from 0 to {MaxSkip} for Dataverse Search paging.");

            var (parsedFacets, facetsError) = ParseFacets(facets);
            if (facetsError != null)
                return Error(facetsError, "Use valid attribute logical names (e.g. 'address1_city' or 'address1_city,count:5;industrycode').");

            var (parsedOrderBy, orderByError) = ParseOrderBy(orderby);
            if (orderByError != null)
                return Error(orderByError, "Use valid attribute names with optional asc/desc (e.g. 'name asc, createdon desc').");

            if (top < 1) top = 1;
            if (top > 100) top = 100;

            var sw = Stopwatch.StartNew();
            var resolvedEntities = ResolveEntityList(entities);
            if (resolvedEntities.Failed != null)
                return BuildEntityResolveError(resolvedEntities.Failed.Value);

            var requestBody = BuildSearchRequestBody(trimmedTerm, resolvedEntities.Values, top, filter, skip, parsedFacets, parsedOrderBy);

            var response = _webApi.ExecuteWebRequest(
                HttpMethod.Post, "searchquery", requestBody, null, "application/json");
            var json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            if (!response.IsSuccessStatusCode)
                return HandleHttpError("search", response, json);

            var wrapper = JsonSerializer.Deserialize<SearchResponseWrapper>(json, _jsonOptions);
            if (wrapper?.Response == null)
                return Error("Unexpected response format from search API.");

            sw.Stop();
            var structured = BuildSearchResult(wrapper.Response, trimmedTerm);
            if (!string.IsNullOrEmpty(structured.ErrorMessage))
                return HandlePayloadError("search", structured);

            if (skip.HasValue)
                structured.Skip = skip.Value;

            if (parsedFacets.Count > 0)
                structured.Facets = ParseSearchFacets(wrapper.Response, parsedFacets);

            structured.DetailLevel = detailLevel;
            // Dry-run: never write the full-payload file — zero disk side effects.
            // Raw attributes stay inline because there is no file to hold them.
            var suppressFile = detailLevel == "full" && _options.DryRun;
            if (detailLevel == "full" && !suppressFile)
                structured.FilePath = WriteFullPayload(workspaceFolder, "search", structured);

            // Inline payload is always compact: primary name only, raw attributes
            // live in the full-payload file (or are dropped in compact mode).
            SetRecordNames(structured);
            if (!suppressFile)
                foreach (var record in structured.Records ?? [])
                    record.Attributes = null;

            return structured.FilePath != null
                ? Success(BuildSearchText(structured, sw.ElapsedMilliseconds), structured, hint: McpFileOffloadHint.InspectFile(structured.FilePath))
                : Success(BuildSearchText(structured, sw.ElapsedMilliseconds), structured);
        }

        // ── Action: suggest ─────────────────────────────────────────────────────

        private CallToolResult ExecuteSuggest(string searchTerm, string entities, int top, string filter, string detailLevel, string workspaceFolder,
            int? skip = null, string facets = "", string orderby = "", bool? fuzzy = null)
        {
            if (skip.HasValue)
                return Error("skip is not supported for action='suggest'.",
                    "Use action='search' for paged search results with skip.");

            if (!string.IsNullOrWhiteSpace(facets))
                return Error("facets is not supported for action='suggest'.",
                    "Use action='search' for faceted search.");

            if (string.IsNullOrWhiteSpace(searchTerm))
                return Error("search_term is required when action='suggest'.",
                    "Provide 1-100 chars for Dataverse Search suggestions.");

            var trimmedTerm = searchTerm.Trim();
            if (trimmedTerm.Length > 100)
                return Error("search_term must be 100 characters or less.",
                    "Provide 1-100 chars for Dataverse Search suggestions.");

            var (parsedOrderBy, orderByError) = ParseOrderBy(orderby);
            if (orderByError != null)
                return Error(orderByError, "Use valid attribute names with optional asc/desc (e.g. 'name asc, createdon desc').");

            if (top < 1) top = 1;
            if (top > 100) top = 100;

            var sw = Stopwatch.StartNew();
            var resolvedEntities = ResolveEntityList(entities);
            if (resolvedEntities.Failed != null)
                return BuildEntityResolveError(resolvedEntities.Failed.Value);

            var requestBody = BuildSuggestRequestBody(trimmedTerm, resolvedEntities.Values, top, filter, parsedOrderBy, fuzzy);

            var response = _webApi.ExecuteWebRequest(
                HttpMethod.Post, "searchsuggest", requestBody, null, "application/json");
            var json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            if (!response.IsSuccessStatusCode)
                return HandleHttpError("suggest", response, json);

            var wrapper = JsonSerializer.Deserialize<SearchResponseWrapper>(json, _jsonOptions);
            if (wrapper?.Response == null)
                return Error("Unexpected response format from searchsuggest API.");

            sw.Stop();
            var structured = BuildSuggestResult(wrapper.Response, trimmedTerm);
            if (!string.IsNullOrEmpty(structured.ErrorMessage))
                return HandlePayloadError("suggest", structured);

            structured.DetailLevel = detailLevel;
            var suppressFile = detailLevel == "full" && _options.DryRun;
            if (detailLevel == "full" && !suppressFile)
                structured.FilePath = WriteFullPayload(workspaceFolder, "suggest", structured);

            return structured.FilePath != null
                ? Success(BuildSuggestText(structured, sw.ElapsedMilliseconds), structured, hint: McpFileOffloadHint.InspectFile(structured.FilePath))
                : Success(BuildSuggestText(structured, sw.ElapsedMilliseconds), structured);
        }

        // ── Action: autocomplete ────────────────────────────────────────────────

        private CallToolResult ExecuteAutocomplete(string searchTerm, string entities, string filter, string detailLevel, string workspaceFolder,
            int? skip = null, string facets = "", string orderby = "", bool? fuzzy = null)
        {
            if (skip.HasValue)
                return Error("skip is not supported for action='autocomplete'.",
                    "Use action='search' for paged search results with skip.");

            if (!string.IsNullOrWhiteSpace(facets))
                return Error("facets is not supported for action='autocomplete'.",
                    "Use action='search' for faceted search.");

            if (!string.IsNullOrWhiteSpace(orderby))
                return Error("orderby is not supported for action='autocomplete'.",
                    "Use action='search' or action='suggest' when ordering results.");

            if (string.IsNullOrWhiteSpace(searchTerm))
                return Error("search_term is required when action='autocomplete'.",
                    "Provide 1-100 chars for Dataverse Search autocomplete.");

            var trimmedTerm = searchTerm.Trim();
            if (trimmedTerm.Length > 100)
                return Error("search_term must be 100 characters or less.",
                    "Provide 1-100 chars for Dataverse Search autocomplete.");

            var sw = Stopwatch.StartNew();
            var resolvedEntities = ResolveEntityList(entities);
            if (resolvedEntities.Failed != null)
                return BuildEntityResolveError(resolvedEntities.Failed.Value);

            var requestBody = BuildAutocompleteRequestBody(trimmedTerm, resolvedEntities.Values, filter, fuzzy);

            var response = _webApi.ExecuteWebRequest(
                HttpMethod.Post, "searchautocomplete", requestBody, null, "application/json");
            var json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            if (!response.IsSuccessStatusCode)
                return HandleHttpError("autocomplete", response, json);

            var wrapper = JsonSerializer.Deserialize<SearchResponseWrapper>(json, _jsonOptions);
            if (wrapper?.Response == null)
                return Error("Unexpected response format from searchautocomplete API.");

            sw.Stop();
            var structured = BuildAutocompleteResult(wrapper.Response, trimmedTerm);
            if (!string.IsNullOrEmpty(structured.ErrorMessage))
                return HandlePayloadError("autocomplete", structured);

            structured.DetailLevel = detailLevel;
            var suppressFile = detailLevel == "full" && _options.DryRun;
            if (detailLevel == "full" && !suppressFile)
                structured.FilePath = WriteFullPayload(workspaceFolder, "autocomplete", structured);

            return structured.FilePath != null
                ? Success(BuildAutocompleteText(structured, sw.ElapsedMilliseconds), structured, hint: McpFileOffloadHint.InspectFile(structured.FilePath))
                : Success(BuildAutocompleteText(structured, sw.ElapsedMilliseconds), structured);
        }

        // ── Action: status ──────────────────────────────────────────────────────

        private CallToolResult ExecuteStatus(string detailLevel, string workspaceFolder)
        {
            var statusJson = ExecuteStatusEndpoint("searchstatus");

            var statusWrapper = JsonSerializer.Deserialize<SearchResponseWrapper>(statusJson, _jsonOptions);
            if (statusWrapper?.Response == null)
                return Error("Unexpected response format from searchstatus API.");

            // searchstatistics is optional — any failure (HTTP fault, network,
            // malformed payload) bubbles up to the top-level catch so the AI can see it.
            string statisticsJson = null;
            var statsJson = ExecuteStatusEndpoint("searchstatistics");
            var statsWrapperLocal = JsonSerializer.Deserialize<SearchResponseWrapper>(statsJson, _jsonOptions);
            if (statsWrapperLocal?.Response != null)
                statisticsJson = statsWrapperLocal.Response;

            var structured = BuildStatusResult(statusWrapper.Response, statisticsJson);
            if (structured.Status == null)
                return Error(structured.ErrorMessage ?? "Unable to parse status response.", null, structured);

            structured.DetailLevel = detailLevel;
            // Dry-run: never write the full-payload file — zero disk side effects.
            // indexedFields stay inline because there is no file to hold them.
            var suppressFile = detailLevel == "full" && _options.DryRun;
            if (detailLevel == "full" && !suppressFile)
                structured.FilePath = WriteFullPayload(workspaceFolder, "status", structured);

            // Inline payload is always compact: indexedFields live in the
            // full-payload file (or are dropped in compact mode).
            if (!suppressFile)
                foreach (var entity in structured.Status.EntityStatusResults ?? [])
                    entity.IndexedFields = null;

            return structured.FilePath != null
                ? Success(BuildStatusText(structured), structured, hint: McpFileOffloadHint.InspectFile(structured.FilePath))
                : Success(BuildStatusText(structured), structured);
        }

        private string ExecuteStatusEndpoint(string endpoint)
        {
            var response = _webApi.ExecuteWebRequest(
                HttpMethod.Get, endpoint, string.Empty, null, "application/json");
            var json = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();

            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"{endpoint} returned {(int)response.StatusCode} {response.ReasonPhrase}: {json}");

            return json;
        }

        // ── Helpers ─────────────────────────────────────────────────────────────

        private CallToolResult BuildEntityResolveError((string Input, ResolveResult<EntityMetadata> Result) failed)
        {
            if (failed.Result.Status == ResolveStatus.Ambiguous)
            {
                var entityMatches = failed.Result.Candidates.Select(c => new TableMatchEntry
                {
                    DisplayName = c.DisplayName ?? "",
                    LogicalName = c.LogicalName ?? "",
                    SchemaName = c.SchemaName ?? ""
                }).ToList();
                return Error(
                    $"entities '{failed.Input}': {failed.Result.Error.Split("\r\n")[0]}",
                    "Re-call with a more specific entities value.",
                    new SearchRecordsResult { EntityMatches = entityMatches });
            }
            return Error(
                $"entities '{failed.Input}': {failed.Result.Error.Split("\r\n")[0]}",
                "Use inspect_metadata(resource='tables') to discover valid entity names.");
        }

        private CallToolResult HandleHttpError(string action, HttpResponseMessage response, string json)
        {
            var message = $"Search API returned {(int)response.StatusCode} {response.ReasonPhrase}.";
            var (category, hint) = ClassifySearchError(response.StatusCode, null, message, json);
            if (category == null)
                return Error(message, null, json);

            var structured = new SearchRecordsResult
            {
                Action = action,
                ErrorCode = ((int)response.StatusCode).ToString(),
                ErrorCategory = category,
                ErrorMessage = message,
                RawResponse = string.IsNullOrWhiteSpace(json) ? null : json
            };
            return Error(message, hint, structured);
        }

        private CallToolResult HandlePayloadError(string action, SearchRecordsResult structured)
        {
            var (category, hint) = ClassifySearchError(null, structured.ErrorCode, structured.ErrorMessage, null);
            if (category == null)
                return Error(structured.ErrorMessage, null, structured);

            structured.ErrorCategory = category;
            return Error(structured.ErrorMessage, hint, structured);
        }

        private static (string Category, string Hint) ClassifySearchError(
            HttpStatusCode? statusCode, string errorCode, string errorMessage, string rawBody)
        {
            if (statusCode == HttpStatusCode.TooManyRequests)
                return ("throttled", "Dataverse Search rate limit (429) reached. Reduce request frequency or retry after a short delay.");

            var combined = $"{errorCode} {errorMessage} {rawBody}".ToLowerInvariant();

            if (combined.Contains("0x80048d0b") || combined.Contains("0x80060203") ||
                combined.Contains("searchnotenabled") || combined.Contains("dataversesearchdisabled") ||
                combined.Contains("search is not enabled") || combined.Contains("search is disabled") ||
                combined.Contains("relevance search is not enabled") || combined.Contains("dataverse search is disabled"))
            {
                return ("search_disabled", "Dataverse Search is disabled for this environment. Check query_data(mode='search_status') or enable Dataverse Search via manage_admin(action='search_index').");
            }

            if (combined.Contains("notprovisioned") || combined.Contains("provisioninginprogress") ||
                combined.Contains("not provisioned") || combined.Contains("provisioning in progress") ||
                combined.Contains("not indexed") || combined.Contains("entitynotindexed") ||
                combined.Contains("searchindexnotready") || combined.Contains("index is not ready") ||
                combined.Contains("index not ready") || combined.Contains("indexing in progress") ||
                combined.Contains("full sync is in progress"))
            {
                return ("index_not_ready", "Dataverse Search index is not ready or the table is not indexed yet. Check query_data(mode='search_status') to inspect index readiness.");
            }

            if (combined.Contains("toomanyrequests") || combined.Contains("throttl") ||
                combined.Contains("rate limit") || combined.Contains("http 429"))
            {
                return ("throttled", "Dataverse Search rate limit reached. Reduce request frequency or retry after a short delay.");
            }

            if (combined.Contains("invalidfacet") || combined.Contains("invalidorderby") ||
                combined.Contains("invalidfield") || combined.Contains("not facetable") ||
                combined.Contains("not sortable") || combined.Contains("not searchable") ||
                combined.Contains("could not find a property") || combined.Contains("cannot find property") ||
                combined.Contains("invalid column") || combined.Contains("invalid field") ||
                combined.Contains("unknown field") || combined.Contains("does not exist on type"))
            {
                return ("invalid_field", "One or more specified fields cannot be used for search, facet, or orderby. Verify indexed fields with query_data(mode='search_status', detail_level='full').");
            }

            return (null, null);
        }

        private static (List<string> Values, string Error) ParseFacets(string facets)
        {
            if (string.IsNullOrWhiteSpace(facets)) return ([], null);

            var rawSpecs = new List<string>();
            var trimmed = facets.Trim();
            if (trimmed.StartsWith('['))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<List<string>>(trimmed, _jsonOptions);
                    if (parsed == null)
                        return (null, "facets must be a valid JSON string array or comma/semicolon-separated facet specs.");
                    rawSpecs.AddRange(parsed.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
                }
                catch (JsonException)
                {
                    return (null, "facets must be a valid JSON string array or comma/semicolon-separated facet specs.");
                }
            }
            else
            {
                foreach (var segment in trimmed.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var parts = segment.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length == 0) continue;
                    if (parts.Length >= 2 && ValidFacetOptionPattern.IsMatch(parts[1]))
                        rawSpecs.Add(string.Join(",", parts));
                    else
                        rawSpecs.AddRange(parts);
                }
            }

            if (rawSpecs.Count == 0) return ([], null);
            if (rawSpecs.Count > MaxFacetsCount)
                return (null, $"Too many facets specified ({rawSpecs.Count}). Maximum allowed is {MaxFacetsCount}.");

            var normalized = new List<string>(rawSpecs.Count);
            foreach (var spec in rawSpecs)
            {
                var parts = spec.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0]) || !ValidFieldPattern.IsMatch(parts[0]))
                    return (null, $"Invalid facet field '{parts.FirstOrDefault() ?? spec}'.");

                for (var i = 1; i < parts.Length; i++)
                {
                    if (!ValidFacetOptionPattern.IsMatch(parts[i]))
                        return (null, $"Invalid facet option '{parts[i]}' in '{spec}'.");
                }
                normalized.Add(string.Join(",", parts));
            }

            return (normalized, null);
        }

        private static (List<string> Values, string Error) ParseOrderBy(string orderby)
        {
            if (string.IsNullOrWhiteSpace(orderby)) return ([], null);

            var rawClauses = new List<string>();
            var trimmed = orderby.Trim();
            if (trimmed.StartsWith('['))
            {
                try
                {
                    var parsed = JsonSerializer.Deserialize<List<string>>(trimmed, _jsonOptions);
                    if (parsed == null)
                        return (null, "orderby must be a valid JSON string array or comma-separated sort clauses.");
                    rawClauses.AddRange(parsed.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()));
                }
                catch (JsonException)
                {
                    return (null, "orderby must be a valid JSON string array or comma-separated sort clauses.");
                }
            }
            else
            {
                rawClauses.AddRange(trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            if (rawClauses.Count == 0) return ([], null);
            if (rawClauses.Count > MaxOrderByCount)
                return (null, $"Too many orderby clauses specified ({rawClauses.Count}). Maximum allowed is {MaxOrderByCount}.");

            var normalized = new List<string>(rawClauses.Count);
            foreach (var clause in rawClauses)
            {
                var tokens = clause.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length is < 1 or > 2)
                    return (null, $"Invalid orderby clause '{clause}'.");

                if (!ValidFieldPattern.IsMatch(tokens[0]))
                    return (null, $"Invalid orderby field '{tokens[0]}'.");

                if (tokens.Length == 2)
                {
                    var dir = tokens[1].ToLowerInvariant();
                    if (dir is not ("asc" or "desc"))
                        return (null, $"Invalid orderby direction '{tokens[1]}' in '{clause}'. Use 'asc' or 'desc'.");
                    normalized.Add($"{tokens[0]} {dir}");
                }
                else
                {
                    normalized.Add(tokens[0]);
                }
            }

            return (normalized, null);
        }

        private (List<string> Values, (string Input, ResolveResult<EntityMetadata> Result)? Failed) ResolveEntityList(string entities)
        {
            if (string.IsNullOrWhiteSpace(entities)) return ([], null);

            var resolved = new List<string>();
            foreach (var input in entities.Split(',').Select(e => e.Trim()).Where(e => !string.IsNullOrEmpty(e)))
            {
                var r = DisplayNameFirstResolver.ResolveEntity(_orgService, input, "query_data(mode='search')");
                if (!r.IsSuccess)
                    return (null, (input, r));
                if (!string.IsNullOrWhiteSpace(r.Value?.LogicalName))
                    resolved.Add(r.Value.LogicalName);
            }

            return (resolved.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), null);
        }

        private static string BuildSearchRequestBody(string searchTerm, List<string> entities, int top, string filter)
            => BuildSearchRequestBody(searchTerm, entities, top, filter, null, null, null);

        private static string BuildSearchRequestBody(string searchTerm, List<string> entities, int top, string filter,
            int? skip, List<string> facets, List<string> orderby)
        {
            var body = new Dictionary<string, object>
            {
                ["search"] = searchTerm,
                ["count"] = true,
                ["top"] = top
            };

            if (entities != null && entities.Count > 0)
                body["entities"] = JsonSerializer.Serialize(
                    entities.Select(e => new SearchEntity { Name = e }).ToList(),
                    _jsonOptions);

            if (!string.IsNullOrWhiteSpace(filter))
                body["filter"] = filter.Trim();

            if (skip.HasValue)
                body["skip"] = skip.Value;

            if (facets != null && facets.Count > 0)
                body["facets"] = JsonSerializer.Serialize(facets, _jsonOptions);

            if (orderby != null && orderby.Count > 0)
                body["orderby"] = JsonSerializer.Serialize(orderby, _jsonOptions);

            return JsonSerializer.Serialize(body, _jsonOptions);
        }

        private static string BuildSuggestRequestBody(string searchTerm, List<string> entities, int top, string filter,
            List<string> orderby, bool? fuzzy)
        {
            var body = new Dictionary<string, object>
            {
                ["search"] = searchTerm,
                ["top"] = top
            };

            if (entities != null && entities.Count > 0)
                body["entities"] = JsonSerializer.Serialize(
                    entities.Select(e => new SearchEntity { Name = e }).ToList(),
                    _jsonOptions);

            if (!string.IsNullOrWhiteSpace(filter))
                body["filter"] = filter.Trim();

            if (orderby != null && orderby.Count > 0)
                body["orderby"] = JsonSerializer.Serialize(orderby, _jsonOptions);

            if (fuzzy.HasValue)
                body["fuzzy"] = fuzzy.Value;

            return JsonSerializer.Serialize(body, _jsonOptions);
        }

        private static string BuildAutocompleteRequestBody(string searchTerm, List<string> entities, string filter, bool? fuzzy)
        {
            var body = new Dictionary<string, object>
            {
                ["search"] = searchTerm
            };

            if (entities != null && entities.Count > 0)
                body["entities"] = JsonSerializer.Serialize(
                    entities.Select(e => new SearchEntity { Name = e }).ToList(),
                    _jsonOptions);

            if (!string.IsNullOrWhiteSpace(filter))
                body["filter"] = filter.Trim();

            if (fuzzy.HasValue)
                body["fuzzy"] = fuzzy.Value;

            return JsonSerializer.Serialize(body, _jsonOptions);
        }

        // ── Result builders ─────────────────────────────────────────────────────

        private static SearchRecordsResult BuildSearchResult(string innerJson, string searchTerm)
        {
            // Malformed JSON bubble ups to top-level catch — do NOT swallow.
            var results = JsonSerializer.Deserialize<SearchQueryResults>(innerJson, _jsonOptions);

            if (results?.Error != null)
            {
                return new SearchRecordsResult
                {
                    Action = "search",
                    SearchTerm = searchTerm,
                    ErrorCode = results.Error.Code,
                    ErrorMessage = results.Error.Message,
                    Records = []
                };
            }

            var records = results?.Value ?? [];
            return new SearchRecordsResult
            {
                Action = "search",
                SearchTerm = searchTerm,
                ReturnedCount = records.Count,
                TotalCount = results?.Count ?? records.Count,
                Records = records.Select(r => new SearchRecordEntry
                {
                    Id = r.Id,
                    EntityName = r.EntityName,
                    ObjectTypeCode = GetObjectTypeCode(r),
                    Score = r.Score,
                    Attributes = r.Attributes ?? [],
                    Highlights = r.Highlights is { Count: > 0 } ? r.Highlights : null
                }).ToList(),
                QueryContext = results?.QueryContext == null ? null : new SearchQueryContextEntry
                {
                    OriginalQuery = results.QueryContext.OriginalQuery,
                    AlteredQuery = results.QueryContext.AlteredQuery,
                    Reason = results.QueryContext.Reason,
                    SpellSuggestions = results.QueryContext.SpellSuggestions
                },
                WarningList = results?.WarningList?.Count > 0 ? results.WarningList : null,
                ErrorList = results?.ErrorList?.Count > 0 ? results.ErrorList : null
            };
        }

        private static Dictionary<string, List<SearchFacetEntry>> ParseSearchFacets(string innerJson, List<string> requestedFacets)
        {
            var facetMap = new Dictionary<string, List<SearchFacetEntry>>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(innerJson))
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (!prop.Name.Equals("Facets", StringComparison.OrdinalIgnoreCase) ||
                            prop.Value.ValueKind != JsonValueKind.Object)
                            continue;

                        foreach (var facetProp in prop.Value.EnumerateObject())
                        {
                            var entries = new List<SearchFacetEntry>();
                            if (facetProp.Value.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var item in facetProp.Value.EnumerateArray())
                                {
                                    if (item.ValueKind != JsonValueKind.Object) continue;
                                    entries.Add(ParseFacetEntry(item));
                                }
                            }
                            facetMap[facetProp.Name] = entries;
                        }
                    }
                }
            }

            foreach (var spec in requestedFacets ?? [])
            {
                var field = spec.Split(',')[0].Trim();
                if (!string.IsNullOrEmpty(field) && !facetMap.ContainsKey(field))
                    facetMap[field] = [];
            }

            return facetMap;
        }

        private static SearchFacetEntry ParseFacetEntry(JsonElement item)
        {
            var entry = new SearchFacetEntry();
            foreach (var p in item.EnumerateObject())
            {
                if (p.Name.Equals("Value", StringComparison.OrdinalIgnoreCase))
                    entry.Value = ExtractJsonScalar(p.Value);
                else if (p.Name.Equals("Count", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out var c))
                    entry.Count = c;
                else if (p.Name.Equals("DisplayValue", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String)
                    entry.DisplayValue = p.Value.GetString();
                else if (p.Name.Equals("From", StringComparison.OrdinalIgnoreCase))
                    entry.From = ExtractJsonScalar(p.Value);
                else if (p.Name.Equals("To", StringComparison.OrdinalIgnoreCase))
                    entry.To = ExtractJsonScalar(p.Value);
            }
            return entry;
        }

        private static object ExtractJsonScalar(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.TryGetInt64(out var l) ? l : value.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.GetRawText()
        };

        private static SearchRecordsResult BuildSuggestResult(string innerJson, string searchTerm)
        {
            var results = JsonSerializer.Deserialize<SearchSuggestResults>(innerJson, _jsonOptions);
            if (results?.Error != null)
            {
                return new SearchRecordsResult
                {
                    Action = "suggest",
                    SearchTerm = searchTerm,
                    ErrorCode = results.Error.Code,
                    ErrorMessage = results.Error.Message,
                    Suggestions = []
                };
            }

            var suggestions = (results?.Value ?? []).Select(s =>
            {
                var doc = s.Document ?? [];
                string entity = null;
                string recordId = null;
                int? otc = null;
                var attrs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

                foreach (var kvp in doc)
                {
                    if (kvp.Key.Equals("@search.entityname", StringComparison.OrdinalIgnoreCase))
                        entity = ToStringScalar(kvp.Value);
                    else if (kvp.Key.Equals("@search.objectid", StringComparison.OrdinalIgnoreCase))
                        recordId = ToStringScalar(kvp.Value);
                    else if (kvp.Key.Equals("@search.objecttypecode", StringComparison.OrdinalIgnoreCase))
                        otc = TryParseIntScalar(kvp.Value);
                    else
                        attrs[kvp.Key] = kvp.Value;
                }

                return new SearchSuggestionEntry
                {
                    Text = s.Text ?? "",
                    Entity = entity,
                    RecordId = recordId,
                    ObjectTypeCode = otc,
                    Attributes = attrs
                };
            }).ToList();

            return new SearchRecordsResult
            {
                Action = "suggest",
                SearchTerm = searchTerm,
                ReturnedCount = suggestions.Count,
                Suggestions = suggestions,
                QueryContext = results?.QueryContext == null ? null : new SearchQueryContextEntry
                {
                    OriginalQuery = results.QueryContext.OriginalQuery,
                    AlteredQuery = results.QueryContext.AlteredQuery,
                    Reason = results.QueryContext.Reason,
                    SpellSuggestions = results.QueryContext.SpellSuggestions
                }
            };
        }

        private static SearchRecordsResult BuildAutocompleteResult(string innerJson, string searchTerm)
        {
            var results = JsonSerializer.Deserialize<SearchAutocompleteResults>(innerJson, _jsonOptions);
            if (results?.Error != null)
            {
                return new SearchRecordsResult
                {
                    Action = "autocomplete",
                    SearchTerm = searchTerm,
                    ErrorCode = results.Error.Code,
                    ErrorMessage = results.Error.Message
                };
            }

            var rawValue = results?.Value ?? "";
            var completed = CrmHitTagPattern.Replace(rawValue, string.Empty).Trim();

            return new SearchRecordsResult
            {
                Action = "autocomplete",
                SearchTerm = searchTerm,
                Value = rawValue,
                CompletedQuery = completed,
                QueryContext = results?.QueryContext == null ? null : new SearchQueryContextEntry
                {
                    OriginalQuery = results.QueryContext.OriginalQuery,
                    AlteredQuery = results.QueryContext.AlteredQuery,
                    Reason = results.QueryContext.Reason,
                    SpellSuggestions = results.QueryContext.SpellSuggestions
                }
            };
        }

        private static string ToStringScalar(object value)
        {
            if (value == null) return null;
            if (value is JsonElement el)
                return el.ValueKind == JsonValueKind.String ? el.GetString() : el.ToString();
            return value.ToString();
        }

        private static int? TryParseIntScalar(object value)
        {
            if (value == null) return null;
            if (value is JsonElement el)
            {
                if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var n)) return n;
                if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out var s)) return s;
                return null;
            }
            if (value is int i) return i;
            return int.TryParse(value.ToString(), out var parsed) ? parsed : null;
        }

        private static SearchRecordsResult BuildStatusResult(string statusJson, string statisticsJson)
        {
            // Malformed JSON bubble ups to top-level catch — do NOT swallow.
            var status = JsonSerializer.Deserialize<SearchStatusValueWrapper>(statusJson, _jsonOptions)?.Value;

            if (status == null)
                return new SearchRecordsResult { Action = "status", ErrorMessage = "Unable to parse status response." };

            SearchStatisticsEntry statistics = null;
            if (!string.IsNullOrEmpty(statisticsJson))
            {
                var stats = JsonSerializer.Deserialize<SearchStatisticsValueWrapper>(statisticsJson, _jsonOptions)?.Value;
                if (stats != null)
                    statistics = new SearchStatisticsEntry
                    {
                        StorageSizeInBytes = stats.StorageSizeInBytes,
                        StorageSizeInMb = stats.StorageSizeInMb,
                        DocumentCount = stats.DocumentCount
                    };
            }

            return new SearchRecordsResult
            {
                Action = "status",
                Status = new SearchStatusEntry
                {
                    Status = status.Status,
                    LockboxStatus = status.LockboxStatus,
                    CmkStatus = status.CmkStatus,
                    EntityStatusResults = status.EntityStatusResults?.Select(e => new SearchEntityStatusEntry
                    {
                        EntityLogicalName = e.EntityLogicalName,
                        ObjectTypeCode = e.ObjectTypeCode,
                        PrimaryNameField = e.PrimaryNameField,
                        EntityStatus = e.EntityStatus,
                        IndexedFields = e.SearchableIndexedFieldInfoMap?.Keys.OrderBy(k => k).ToList()
                    }).ToList(),
                    ManyToManyRelationshipSyncStatus = status.ManyToManyRelationshipSyncStatus?.Select(r => new SearchManyToManyRelationshipEntry
                    {
                        RelationshipName = r.RelationshipName,
                        SearchEntity = r.SearchEntity,
                        RelatedEntity = r.RelatedEntity,
                        IntersectEntity = r.IntersectEntity
                    }).ToList()
                },
                Statistics = statistics
            };
        }

        // ── Compact/full helpers ────────────────────────────────────────────────

        private Dictionary<string, string> _primaryNameMap;

        // Primary name attribute per entity, resolved once per process via
        // RetrieveAllEntities (EntityFilters.Entity) and cached.
        private string GetPrimaryNameAttribute(string entityLogicalName)
        {
            if (string.IsNullOrEmpty(entityLogicalName)) return null;
            if (_primaryNameMap == null)
            {
                var response = (RetrieveAllEntitiesResponse)_orgService.Execute(new RetrieveAllEntitiesRequest
                {
                    EntityFilters = EntityFilters.Entity,
                    RetrieveAsIfPublished = true
                });
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var meta in response.EntityMetadata)
                    if (!string.IsNullOrEmpty(meta.PrimaryNameAttribute))
                        map[meta.LogicalName] = meta.PrimaryNameAttribute;
                _primaryNameMap = map;
            }
            return _primaryNameMap.TryGetValue(entityLogicalName, out var attr) ? attr : null;
        }

        private void SetRecordNames(SearchRecordsResult result)
        {
            if (result.Records == null || result.Records.Count == 0) return;
            foreach (var record in result.Records)
            {
                var primaryAttr = GetPrimaryNameAttribute(record.EntityName);
                if (primaryAttr == null || record.Attributes == null) continue;
                if (record.Attributes.TryGetValue(primaryAttr, out var value))
                    record.Name = value is JsonElement element
                        ? (element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString())
                        : value?.ToString();
            }
        }

        private string WriteFullPayload(string workspaceFolder, string prefix, SearchRecordsResult payload)
        {
            var dir = DevKitWorkspaceHelper.GetResourceDirectory(workspaceFolder, _envFolder, "search");
            Directory.CreateDirectory(dir);
            var filePath = Path.Combine(dir, $"{prefix}_{DateTime.Now:yyyyMMddHHmmss}.json");
            File.WriteAllText(filePath, JsonSerializer.Serialize(payload, _jsonWriteOptions), Encoding.UTF8);
            return Path.GetFullPath(filePath);
        }

        // ── One-line text builders ──────────────────────────────────────────────

        private static string BuildSearchText(SearchRecordsResult r, long elapsedMs)
        {
            var n = r.ReturnedCount ?? 0;
            var total = r.TotalCount ?? n;
            var word = n == 1 ? "result" : "results";
            var trimmed = r.SearchTerm?.Trim('"') ?? "";
            var text = $"Found {n} {word} ({total} total) for \"{trimmed}\" in {elapsedMs}ms.";
            return r.FilePath == null ? text : text + " Full payload written (see filePath).";
        }

        private static string BuildSuggestText(SearchRecordsResult r, long elapsedMs)
        {
            var n = r.ReturnedCount ?? 0;
            var word = n == 1 ? "suggestion" : "suggestions";
            var trimmed = r.SearchTerm?.Trim('"') ?? "";
            var text = $"Found {n} {word} for \"{trimmed}\" in {elapsedMs}ms.";
            return r.FilePath == null ? text : text + " Full payload written (see filePath).";
        }

        private static string BuildAutocompleteText(SearchRecordsResult r, long elapsedMs)
        {
            var trimmed = r.SearchTerm?.Trim('"') ?? "";
            var completed = r.CompletedQuery ?? "";
            var text = string.IsNullOrEmpty(completed)
                ? $"No autocomplete suggestion for \"{trimmed}\" in {elapsedMs}ms."
                : $"Autocomplete for \"{trimmed}\" -> \"{completed}\" in {elapsedMs}ms.";
            return r.FilePath == null ? text : text + " Full payload written (see filePath).";
        }

        private static string BuildStatusText(SearchRecordsResult r)
        {
            var s = r.Status;
            var indexedCount = s.EntityStatusResults?.Count ?? 0;
            var sb = new System.Text.StringBuilder(128);
            sb.Append("Search ").Append(FormatProvisionStatus(s.Status));
            sb.Append(" | ").Append(indexedCount).Append(" indexed entities");
            if (r.Statistics != null)
                sb.Append(" | ").Append(r.Statistics.StorageSizeInMb).Append(" MB, ").Append(r.Statistics.DocumentCount).Append(" docs");
            sb.Append('.');
            if (r.FilePath != null)
                sb.Append(" Full payload written (see filePath).");
            return sb.ToString();
        }

        private static int GetObjectTypeCode(QueryResult result)
        {
            if (result.Attributes != null &&
                result.Attributes.TryGetValue("@search.objecttypecode", out var value))
            {
                if (value is JsonElement element && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var jsonValue))
                    return jsonValue;
                if (value is JsonElement stringElement && stringElement.ValueKind == JsonValueKind.String && int.TryParse(stringElement.GetString(), out var parsedJsonString))
                    return parsedJsonString;
                if (value is int intValue)
                    return intValue;
                if (int.TryParse(value?.ToString(), out var parsed))
                    return parsed;
            }
            return result.ObjectTypeCode;
        }

        // Compatibility formatter retained for callers that consume the original
        // human-readable status contract. BuildStatusResult remains the canonical
        // structured representation used by the MCP action.
        private static string FormatProvisionStatus(string status)
        {
            if (string.IsNullOrEmpty(status)) return "Unknown";
            return status.ToLowerInvariant() switch
            {
                "notprovisioned" => "Not Provisioned",
                "provisioninginprogress" => "Provisioning In Progress",
                "provisioned" => "Provisioned",
                _ => status
            };
        }

        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private static readonly JsonSerializerOptions _jsonWriteOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        #region Search API Models (per Microsoft docs)

        private sealed class SearchResponseWrapper
        {
            [JsonPropertyName("response")]
            public string Response { get; set; }
        }

        private sealed class SearchEntity
        {
            [JsonPropertyName("name")]
            public string Name { get; set; } = "";

            [JsonPropertyName("selectColumns")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<string> SelectColumns { get; set; }

            [JsonPropertyName("searchColumns")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<string> SearchColumns { get; set; }

            [JsonPropertyName("filter")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Filter { get; set; }
        }

        private sealed class SearchQueryResults
        {
            // Verified PascalCase from Dev.AllInOne.Console probe (30.07.2026):
            //   { "Error": null, "Value": [...], "Facets": {},
            //     "QueryContext": {...}, "Count": 1, "WarningList": [],
            //     "ErrorList": [], "FullSyncIsInProgress": null }
            [JsonPropertyName("Error")]
            public SearchErrorDetail Error { get; set; }

            [JsonPropertyName("Value")]
            public List<QueryResult> Value { get; set; }

            [JsonPropertyName("Count")]
            public long Count { get; set; }

            [JsonPropertyName("Facets")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public Dictionary<string, object> Facets { get; set; }

            [JsonPropertyName("QueryContext")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public SearchQueryContext QueryContext { get; set; }

            [JsonPropertyName("WarningList")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<string> WarningList { get; set; }

            [JsonPropertyName("ErrorList")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<string> ErrorList { get; set; }

            [JsonPropertyName("FullSyncIsInProgress")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public bool? FullSyncIsInProgress { get; set; }
        }

        private sealed class SearchQueryContext
        {
            [JsonPropertyName("OriginalQuery")]
            public string OriginalQuery { get; set; }

            [JsonPropertyName("AlteredQuery")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string AlteredQuery { get; set; }

            [JsonPropertyName("Reason")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string Reason { get; set; }

            [JsonPropertyName("SpellSuggestions")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public List<string> SpellSuggestions { get; set; }
        }

        private sealed class SearchErrorDetail
        {
            [JsonPropertyName("Code")]
            public string Code { get; set; }

            [JsonPropertyName("Message")]
            public string Message { get; set; }
        }

        private sealed class QueryResult
        {
            // Exact PascalCase JSON keys returned by Dataverse /searchquery.
            // Verified via Dev.AllInOne.Console probe on 30.07.2026:
            //   "Id": "...",
            //   "EntityName": "account",
            //   "ObjectTypeCode": 0,         <-- server always returns 0 here;
            //                                   real OTC is inside attributes["@search.objecttypecode"]
            //   "Attributes": { ..., "@search.objecttypecode": 1, ... },
            //   "Highlights": { "name": ["..."] },
            //   "Score": 14.69,
            //   "SemanticSearchResult": null
            [JsonPropertyName("Id")]
            public string Id { get; set; } = "";

            [JsonPropertyName("EntityName")]
            public string EntityName { get; set; } = "";

            [JsonPropertyName("ObjectTypeCode")]
            public int ObjectTypeCode { get; set; }

            [JsonPropertyName("Attributes")]
            public Dictionary<string, object> Attributes { get; set; } = [];

            [JsonPropertyName("Highlights")]
            public Dictionary<string, string[]> Highlights { get; set; } = [];

            [JsonPropertyName("Score")]
            public double Score { get; set; }

            [JsonPropertyName("SemanticSearchResult")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public object SemanticSearchResult { get; set; }
        }

        private sealed class SearchSuggestResults
        {
            [JsonPropertyName("Error")]
            public SearchErrorDetail Error { get; set; }

            [JsonPropertyName("Value")]
            public List<SuggestResult> Value { get; set; }

            [JsonPropertyName("QueryContext")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public SearchQueryContext QueryContext { get; set; }
        }

        private sealed class SuggestResult
        {
            [JsonPropertyName("Text")]
            public string Text { get; set; }

            [JsonPropertyName("Document")]
            public Dictionary<string, object> Document { get; set; }
        }

        private sealed class SearchAutocompleteResults
        {
            [JsonPropertyName("Error")]
            public SearchErrorDetail Error { get; set; }

            [JsonPropertyName("Value")]
            public string Value { get; set; }

            [JsonPropertyName("QueryContext")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public SearchQueryContext QueryContext { get; set; }
        }

        #endregion

        #region Status/Statistics API Models

        private sealed class SearchStatusValueWrapper
        {
            [JsonPropertyName("value")]
            public SearchStatusResult Value { get; set; }
        }

        private sealed class SearchStatusResult
        {
            [JsonPropertyName("status")]
            public string Status { get; set; }

            [JsonPropertyName("lockboxstatus")]
            public string LockboxStatus { get; set; }

            [JsonPropertyName("cmkstatus")]
            public string CmkStatus { get; set; }

            [JsonPropertyName("entitystatusresults")]
            public List<EntityStatusInfo> EntityStatusResults { get; set; }

            [JsonPropertyName("manytomanyrelationshipsyncstatus")]
            public List<ManyToManyRelationshipSyncInfo> ManyToManyRelationshipSyncStatus { get; set; }
        }

        private sealed class EntityStatusInfo
        {
            [JsonPropertyName("entitylogicalname")]
            public string EntityLogicalName { get; set; } = "";

            [JsonPropertyName("objecttypecode")]
            public int ObjectTypeCode { get; set; }

            [JsonPropertyName("primarynamefield")]
            public string PrimaryNameField { get; set; }

            [JsonPropertyName("entitystatus")]
            public string EntityStatus { get; set; }

            [JsonPropertyName("searchableindexedfieldinfomap")]
            public Dictionary<string, FieldStatusInfo> SearchableIndexedFieldInfoMap { get; set; }
        }

        private sealed class FieldStatusInfo
        {
            [JsonPropertyName("indexfieldname")]
            public string IndexFieldName { get; set; }
        }

        private sealed class ManyToManyRelationshipSyncInfo
        {
            [JsonPropertyName("relationshipName")]
            public string RelationshipName { get; set; }

            [JsonPropertyName("searchEntity")]
            public string SearchEntity { get; set; }

            [JsonPropertyName("relatedEntity")]
            public string RelatedEntity { get; set; }

            [JsonPropertyName("intersectEntity")]
            public string IntersectEntity { get; set; }
        }

        private sealed class SearchStatisticsValueWrapper
        {
            [JsonPropertyName("value")]
            public SearchStatisticsResult Value { get; set; }
        }

        private sealed class SearchStatisticsResult
        {
            [JsonPropertyName("storagesizeinbytes")]
            public long StorageSizeInBytes { get; set; }

            [JsonPropertyName("storagesizeinmb")]
            public long StorageSizeInMb { get; set; }

            [JsonPropertyName("documentcount")]
            public long DocumentCount { get; set; }
        }

        #endregion
    }
}
