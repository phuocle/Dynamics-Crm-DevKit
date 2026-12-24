#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin
{
    /// <summary>
    /// DEVKIT-CURRENCY-001 (L553.1): Transaction Currency management (<c>manage_admin / currency</c>)
    /// for <c>list</c>, <c>detail</c>, <c>create</c>, <c>update</c>, and <c>set_rate</c> on Dataverse <c>transactioncurrency</c>.
    /// Protects the organization's base currency exchange rate, enforces ISO code uniqueness, decimal precision (0..4),
    /// and positive exchange rates without calling external rate providers or modifying <c>usersettings</c>.
    /// </summary>
    internal static class CurrencyOperations
    {
        internal const string TransactionCurrencyEntity = "transactioncurrency";
        internal const string OrganizationEntity = "organization";

        internal const int MinPrecision = 0;
        internal const int MaxPrecision = 4;
        internal const int MaxExchangeRateScale = 10;
        internal const decimal MaxExchangeRate = 100_000_000_000m;
        internal const int MaxNameLength = 100;
        internal const int MaxSymbolLength = 10;

        internal static readonly string[] AllowedPayloadKeys =
        [
            "iso_code",
            "name",
            "symbol",
            "precision",
            "exchange_rate",
            "filter",
            "max_records",
            "include_inactive"
        ];

        private static readonly ColumnSet CurrencyColumns = new(
            "transactioncurrencyid",
            "isocurrencycode",
            "currencyname",
            "currencysymbol",
            "currencyprecision",
            "exchangerate",
            "statecode",
            "statuscode");

        internal static async Task<CallToolResult> RunAsync(
            ConnectionBundle conn,
            string action,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var effectiveAction = string.IsNullOrWhiteSpace(action) ? "list" : action.Trim().ToLowerInvariant();
                return effectiveAction switch
                {
                    "list" => HandleList(conn.OrgService, payload, cancellationToken),
                    "detail" => HandleDetail(conn.OrgService, target, payload),
                    "create" => await HandleCreateAsync(conn, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "update" => await HandleUpdateAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    "set_rate" => await HandleSetRateAsync(conn, target, payload, askUser, cancellationToken).ConfigureAwait(false),
                    _ => McpToolResults.Error(
                        $"Invalid action '{action}' for manage_admin(resource='currency').",
                        "Valid actions: 'list' (default), 'detail', 'create', 'update', 'set_rate'.")
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        private static CallToolResult HandleList(
            IOrganizationService orgService,
            McpPayload payload,
            CancellationToken cancellationToken)
        {
            var maxRecords = Math.Clamp(payload.GetInt("max_records", 100), 1, 500);
            var includeInactive = payload.GetBool("include_inactive", false);
            var filter = payload.GetNullableString("filter")?.Trim();

            var query = new QueryExpression(TransactionCurrencyEntity)
            {
                ColumnSet = CurrencyColumns,
                PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
            };
            query.AddOrder("isocurrencycode", OrderType.Ascending);
            query.AddOrder("transactioncurrencyid", OrderType.Ascending);

            if (!includeInactive)
                query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);

            var all = new List<Entity>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = orgService.RetrieveMultiple(query);
                if (page?.Entities != null)
                    all.AddRange(page.Entities);
                if (page?.MoreRecords != true || page.Entities == null || page.Entities.Count == 0)
                    break;
                query.PageInfo.PageNumber++;
                query.PageInfo.PagingCookie = page.PagingCookie;
            }

            var baseCurrency = GetBaseCurrencyInfo(orgService, all);

            IEnumerable<Entity> filtered = all;
            if (!string.IsNullOrEmpty(filter))
            {
                filtered = all.Where(e =>
                    ContainsIgnoreCase(e.GetAttributeValue<string>("isocurrencycode"), filter) ||
                    ContainsIgnoreCase(e.GetAttributeValue<string>("currencyname"), filter) ||
                    ContainsIgnoreCase(e.GetAttributeValue<string>("currencysymbol"), filter) ||
                    ContainsIgnoreCase(e.Id.ToString("D"), filter));
            }

            var matched = filtered.ToList();
            var hasMore = matched.Count > maxRecords;
            var items = matched.Take(maxRecords).Select(e => FormatCurrency(e, baseCurrency.Id)).ToArray();

            return McpToolResults.Success(
                $"Found {items.Length} transaction currenc{(items.Length == 1 ? "y" : "ies")}{(hasMore ? " (more available)" : "")}.",
                new
                {
                    action = "list",
                    total_count = items.Length,
                    total_matched = matched.Count,
                    has_more = hasMore,
                    include_inactive = includeInactive,
                    base_currency = FormatBaseCurrency(baseCurrency),
                    currencies = items
                });
        }

        private static CallToolResult HandleDetail(
            IOrganizationService orgService,
            string? target,
            McpPayload payload)
        {
            if (!TryResolveCurrency(orgService, target, payload, out var currency, out var error))
                return error!;

            var baseCurrency = GetBaseCurrencyInfo(orgService, [currency!]);
            var isBase = baseCurrency.Id != Guid.Empty && currency!.Id == baseCurrency.Id;
            var isoCode = currency!.GetAttributeValue<string>("isocurrencycode") ?? "";
            var name = currency.GetAttributeValue<string>("currencyname") ?? currency.Id.ToString("D");

            return McpToolResults.Success(
                $"Read transaction currency '{isoCode}' ({name}, {currency.Id:D}, isBase={isBase}).",
                new
                {
                    action = "detail",
                    transactioncurrency_id = currency.Id.ToString("D"),
                    iso_code = isoCode,
                    name,
                    symbol = currency.GetAttributeValue<string>("currencysymbol") ?? "",
                    precision = currency.GetAttributeValue<int?>("currencyprecision"),
                    exchange_rate = currency.GetAttributeValue<decimal?>("exchangerate"),
                    state = FormatState(currency),
                    status = FormatStatus(currency),
                    is_base_currency = isBase,
                    base_currency = FormatBaseCurrency(baseCurrency)
                });
        }

        private static async Task<CallToolResult> HandleCreateAsync(
            ConnectionBundle conn,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryValidateIsoCode(payload.GetNullableString("iso_code"), out var isoCode, out var isoError))
                return isoError!;

            if (!TryValidateName(payload.GetNullableString("name"), out var name, out var nameError))
                return nameError!;

            if (!TryValidateSymbol(payload.GetNullableString("symbol"), out var symbol, out var symbolError))
                return symbolError!;

            if (!TryParsePrecision(payload, out var precision, out var precisionError))
                return precisionError!;

            if (!TryParseExchangeRate(payload, out var rawRate, out var normalizedRate, out var wasRounded, out var rateError))
                return rateError!;

            // Block duplicate ISO code before any write
            var duplicate = FindCurrencyByIsoCode(conn.OrgService, isoCode);
            if (duplicate != null)
            {
                return McpToolResults.Error(
                    $"Transaction currency with ISO code '{isoCode}' already exists ({duplicate.Id:D}).",
                    "Use action='update' or action='set_rate' to modify an existing currency instead of creating a duplicate.",
                    new
                    {
                        action = "create",
                        status = "blocked_duplicate_iso_code",
                        executed = false,
                        iso_code = isoCode,
                        existing_transactioncurrency_id = duplicate.Id.ToString("D")
                    });
            }

            var baseCurrency = GetBaseCurrencyInfo(conn.OrgService, null);

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would CREATE transaction currency '{isoCode}' ({name}, symbol='{symbol}', precision={precision}, exchange_rate={normalizedRate.ToString(CultureInfo.InvariantCulture)}).",
                    new
                    {
                        action = "create",
                        status = "not_executed",
                        executed = false,
                        iso_code = isoCode,
                        name,
                        symbol,
                        precision,
                        previous_exchange_rate = (decimal?)null,
                        exchange_rate = normalizedRate,
                        requested_exchange_rate = rawRate,
                        was_rounded = wasRounded,
                        is_base_currency = false,
                        base_currency = FormatBaseCurrency(baseCurrency),
                        note = "Dry-run preview only. Does not modify base currency or user personal settings."
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Create transaction currency \"{isoCode}\" ({name}) in {conn.EnvFolderName}?\n" +
                $"• Symbol: {symbol} | Precision: {precision}\n" +
                $"• Exchange rate: {normalizedRate.ToString(CultureInfo.InvariantCulture)}" +
                (wasRounded ? $" (rounded from {rawRate.ToString(CultureInfo.InvariantCulture)} to {MaxExchangeRateScale} decimal places)" : "") + "\n" +
                $"• Base currency: {FormatBaseCurrencyLabel(baseCurrency)} (unchanged)\n" +
                "• User personal currency defaults (usersettings) will NOT be modified.",
                "confirmCreateCurrency",
                "Yes, create transaction currency",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Create transaction currency {isoCode} ({name})").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Creating transaction currency '{isoCode}' ({name})",
                    new
                    {
                        action = "create",
                        iso_code = isoCode,
                        name,
                        symbol,
                        precision,
                        exchange_rate = normalizedRate,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var entity = new Entity(TransactionCurrencyEntity)
            {
                ["isocurrencycode"] = isoCode,
                ["currencyname"] = name,
                ["currencysymbol"] = symbol,
                ["currencyprecision"] = precision,
                ["exchangerate"] = normalizedRate
            };

            var createdId = DataverseMutationExecutor.Create(conn.Context, conn.OrgService, entity);
            var readBack = TryRetrieveCurrency(conn.OrgService, createdId);

            var finalIso = readBack?.GetAttributeValue<string>("isocurrencycode") ?? isoCode;
            var finalName = readBack?.GetAttributeValue<string>("currencyname") ?? name;
            var finalSymbol = readBack?.GetAttributeValue<string>("currencysymbol") ?? symbol;
            var finalPrecision = readBack?.GetAttributeValue<int?>("currencyprecision") ?? precision;
            var finalRate = readBack?.GetAttributeValue<decimal?>("exchangerate") ?? normalizedRate;

            return McpToolResults.Success(
                $"Created transaction currency '{finalIso}' ({finalName}, {createdId:D}, rate={finalRate.ToString(CultureInfo.InvariantCulture)}).",
                new
                {
                    action = "create",
                    status = "created",
                    executed = true,
                    transactioncurrency_id = createdId.ToString("D"),
                    iso_code = finalIso,
                    name = finalName,
                    symbol = finalSymbol,
                    precision = finalPrecision,
                    previous_exchange_rate = (decimal?)null,
                    exchange_rate = finalRate,
                    requested_exchange_rate = rawRate,
                    was_rounded = wasRounded,
                    is_base_currency = false,
                    base_currency = FormatBaseCurrency(baseCurrency)
                });
        }

        private static async Task<CallToolResult> HandleUpdateAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryResolveCurrency(conn.OrgService, target, payload, out var existing, out var resolveError))
                return resolveError!;

            var hasIsoCode = payload.HasKey("iso_code");
            var hasName = payload.HasKey("name");
            var hasSymbol = payload.HasKey("symbol");
            var hasPrecision = payload.HasKey("precision");
            var hasExchangeRate = payload.HasKey("exchange_rate");

            if (!hasIsoCode && !hasName && !hasSymbol && !hasPrecision && !hasExchangeRate)
                return McpToolResults.Error(
                    "Provide at least one field to update: payload.name, payload.symbol, payload.precision, payload.exchange_rate, or payload.iso_code.");

            var currencyId = existing!.Id;
            var currentIso = existing.GetAttributeValue<string>("isocurrencycode") ?? "";
            var currentName = existing.GetAttributeValue<string>("currencyname") ?? "";
            var currentSymbol = existing.GetAttributeValue<string>("currencysymbol") ?? "";
            var currentPrecision = existing.GetAttributeValue<int?>("currencyprecision");
            var currentRate = existing.GetAttributeValue<decimal?>("exchangerate");

            var baseCurrency = GetBaseCurrencyInfo(conn.OrgService, [existing]);
            var isBaseCurrency = baseCurrency.Id != Guid.Empty && currencyId == baseCurrency.Id;

            if (hasExchangeRate && isBaseCurrency)
            {
                return McpToolResults.Error(
                    $"Cannot change exchange_rate of the organization's base currency '{currentIso}' ({currencyId:D}).",
                    "The base currency exchange rate is fixed at 1.0 in Dataverse and cannot be modified.",
                    new
                    {
                        action = "update",
                        status = "blocked_base_currency_rate",
                        executed = false,
                        transactioncurrency_id = currencyId.ToString("D"),
                        iso_code = currentIso,
                        is_base_currency = true,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });
            }

            var update = new Entity(TransactionCurrencyEntity, currencyId);
            var changedFields = new List<string>();

            var targetIso = currentIso;
            if (hasIsoCode)
            {
                if (!TryValidateIsoCode(payload.GetNullableString("iso_code"), out var parsedIso, out var isoError))
                    return isoError!;
                if (!string.Equals(parsedIso, currentIso, StringComparison.OrdinalIgnoreCase))
                {
                    var dup = FindCurrencyByIsoCode(conn.OrgService, parsedIso);
                    if (dup != null && dup.Id != currencyId)
                    {
                        return McpToolResults.Error(
                            $"Cannot change ISO code to '{parsedIso}': another currency ({dup.Id:D}) already uses ISO code '{parsedIso}'.",
                            "Choose a unique 3-letter ISO currency code.",
                            new
                            {
                                action = "update",
                                status = "blocked_duplicate_iso_code",
                                executed = false,
                                transactioncurrency_id = currencyId.ToString("D"),
                                iso_code = parsedIso,
                                existing_transactioncurrency_id = dup.Id.ToString("D")
                            });
                    }
                    update["isocurrencycode"] = parsedIso;
                    changedFields.Add("iso_code");
                    targetIso = parsedIso;
                }
            }

            var targetName = currentName;
            if (hasName)
            {
                if (!TryValidateName(payload.GetNullableString("name"), out var parsedName, out var nameError))
                    return nameError!;
                if (!string.Equals(parsedName, currentName, StringComparison.Ordinal))
                {
                    update["currencyname"] = parsedName;
                    changedFields.Add("name");
                    targetName = parsedName;
                }
            }

            var targetSymbol = currentSymbol;
            if (hasSymbol)
            {
                if (!TryValidateSymbol(payload.GetNullableString("symbol"), out var parsedSymbol, out var symbolError))
                    return symbolError!;
                if (!string.Equals(parsedSymbol, currentSymbol, StringComparison.Ordinal))
                {
                    update["currencysymbol"] = parsedSymbol;
                    changedFields.Add("symbol");
                    targetSymbol = parsedSymbol;
                }
            }

            var targetPrecision = currentPrecision;
            if (hasPrecision)
            {
                if (!TryParsePrecision(payload, out var parsedPrecision, out var precisionError))
                    return precisionError!;
                if (parsedPrecision != currentPrecision)
                {
                    update["currencyprecision"] = parsedPrecision;
                    changedFields.Add("precision");
                    targetPrecision = parsedPrecision;
                }
            }

            var targetRate = currentRate;
            decimal? requestedRate = null;
            var wasRounded = false;
            if (hasExchangeRate)
            {
                if (!TryParseExchangeRate(payload, out var rawRate, out var normalizedRate, out wasRounded, out var rateError))
                    return rateError!;
                requestedRate = rawRate;
                if (!currentRate.HasValue || currentRate.Value != normalizedRate)
                {
                    update["exchangerate"] = normalizedRate;
                    changedFields.Add("exchange_rate");
                    targetRate = normalizedRate;
                }
            }

            if (changedFields.Count == 0)
            {
                return McpToolResults.Success(
                    $"Transaction currency '{currentIso}' ({currencyId:D}) already matches the requested values (no changes).",
                    new
                    {
                        action = "update",
                        status = "no_changes",
                        executed = false,
                        transactioncurrency_id = currencyId.ToString("D"),
                        iso_code = currentIso,
                        previous_exchange_rate = currentRate,
                        exchange_rate = currentRate,
                        is_base_currency = isBaseCurrency,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });
            }

            var beforeSnapshot = new
            {
                iso_code = currentIso,
                name = currentName,
                symbol = currentSymbol,
                precision = currentPrecision,
                exchange_rate = currentRate
            };
            var proposedSnapshot = new
            {
                iso_code = targetIso,
                name = targetName,
                symbol = targetSymbol,
                precision = targetPrecision,
                exchange_rate = targetRate
            };

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would UPDATE transaction currency '{currentIso}' ({currencyId:D}): {string.Join(", ", changedFields)}.",
                    new
                    {
                        action = "update",
                        status = "not_executed",
                        executed = false,
                        transactioncurrency_id = currencyId.ToString("D"),
                        changed_fields = changedFields,
                        before = beforeSnapshot,
                        after = proposedSnapshot,
                        previous_exchange_rate = currentRate,
                        exchange_rate = targetRate,
                        requested_exchange_rate = requestedRate,
                        was_rounded = wasRounded,
                        is_base_currency = isBaseCurrency,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Update transaction currency \"{currentIso}\" ({currencyId:D}) in {conn.EnvFolderName}?\n" +
                $"• Changed fields: {string.Join(", ", changedFields)}\n" +
                (changedFields.Contains("exchange_rate")
                    ? $"• Exchange rate: {FormatDecimal(currentRate)} -> {FormatDecimal(targetRate)}\n"
                    : "") +
                $"• Base currency: {FormatBaseCurrencyLabel(baseCurrency)} (unchanged)\n" +
                "• User personal currency defaults (usersettings) will NOT be modified.",
                "confirmUpdateCurrency",
                "Yes, update transaction currency",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Update transaction currency {currentIso}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Updating transaction currency '{currentIso}' ({currencyId:D})",
                    new
                    {
                        action = "update",
                        transactioncurrency_id = currencyId.ToString("D"),
                        iso_code = currentIso,
                        changed_fields = changedFields,
                        before = beforeSnapshot,
                        after = proposedSnapshot,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });

            cancellationToken.ThrowIfCancellationRequested();
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);
            var readBack = TryRetrieveCurrency(conn.OrgService, currencyId);

            var finalIso = readBack?.GetAttributeValue<string>("isocurrencycode") ?? targetIso;
            var finalName = readBack?.GetAttributeValue<string>("currencyname") ?? targetName;
            var finalSymbol = readBack?.GetAttributeValue<string>("currencysymbol") ?? targetSymbol;
            var finalPrecision = readBack?.GetAttributeValue<int?>("currencyprecision") ?? targetPrecision;
            var finalRate = readBack?.GetAttributeValue<decimal?>("exchangerate") ?? targetRate;

            return McpToolResults.Success(
                $"Updated transaction currency '{finalIso}' ({currencyId:D}): {string.Join(", ", changedFields)}.",
                new
                {
                    action = "update",
                    status = "updated",
                    executed = true,
                    transactioncurrency_id = currencyId.ToString("D"),
                    changed_fields = changedFields,
                    before = beforeSnapshot,
                    after = new
                    {
                        iso_code = finalIso,
                        name = finalName,
                        symbol = finalSymbol,
                        precision = finalPrecision,
                        exchange_rate = finalRate
                    },
                    previous_exchange_rate = currentRate,
                    exchange_rate = finalRate,
                    requested_exchange_rate = requestedRate,
                    was_rounded = wasRounded,
                    is_base_currency = isBaseCurrency,
                    base_currency = FormatBaseCurrency(baseCurrency)
                });
        }

        private static async Task<CallToolResult> HandleSetRateAsync(
            ConnectionBundle conn,
            string? target,
            McpPayload payload,
            Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser,
            CancellationToken cancellationToken)
        {
            if (!TryParseExchangeRate(payload, out var rawRate, out var normalizedRate, out var wasRounded, out var rateError))
                return rateError!;

            if (!TryResolveCurrency(conn.OrgService, target, payload, out var existing, out var resolveError))
                return resolveError!;

            var currencyId = existing!.Id;
            var isoCode = existing.GetAttributeValue<string>("isocurrencycode") ?? "";
            var name = existing.GetAttributeValue<string>("currencyname") ?? "";
            var symbol = existing.GetAttributeValue<string>("currencysymbol") ?? "";
            var precision = existing.GetAttributeValue<int?>("currencyprecision");
            var previousRate = existing.GetAttributeValue<decimal?>("exchangerate");

            var baseCurrency = GetBaseCurrencyInfo(conn.OrgService, [existing]);
            var isBaseCurrency = baseCurrency.Id != Guid.Empty && currencyId == baseCurrency.Id;

            if (isBaseCurrency)
            {
                return McpToolResults.Error(
                    $"Cannot set exchange_rate on the organization's base currency '{isoCode}' ({currencyId:D}).",
                    "The base currency exchange rate is fixed at 1.0 in Dataverse and cannot be modified.",
                    new
                    {
                        action = "set_rate",
                        status = "blocked_base_currency_rate",
                        executed = false,
                        transactioncurrency_id = currencyId.ToString("D"),
                        iso_code = isoCode,
                        previous_exchange_rate = previousRate,
                        is_base_currency = true,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });
            }

            if (previousRate.HasValue && previousRate.Value == normalizedRate)
            {
                return McpToolResults.Success(
                    $"Transaction currency '{isoCode}' ({currencyId:D}) already has exchange_rate={normalizedRate.ToString(CultureInfo.InvariantCulture)} (no changes).",
                    new
                    {
                        action = "set_rate",
                        status = "no_changes",
                        executed = false,
                        transactioncurrency_id = currencyId.ToString("D"),
                        iso_code = isoCode,
                        name,
                        symbol,
                        precision,
                        previous_exchange_rate = previousRate,
                        exchange_rate = previousRate,
                        requested_exchange_rate = rawRate,
                        was_rounded = wasRounded,
                        is_base_currency = false,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });
            }

            if (conn.Options.DryRun || conn.Context.MutationsBlocked)
            {
                return McpToolResults.DryRun(
                    $"Would SET exchange_rate of transaction currency '{isoCode}' ({currencyId:D}) from {FormatDecimal(previousRate)} to {normalizedRate.ToString(CultureInfo.InvariantCulture)}.",
                    new
                    {
                        action = "set_rate",
                        status = "not_executed",
                        executed = false,
                        transactioncurrency_id = currencyId.ToString("D"),
                        iso_code = isoCode,
                        name,
                        symbol,
                        precision,
                        previous_exchange_rate = previousRate,
                        exchange_rate = normalizedRate,
                        requested_exchange_rate = rawRate,
                        was_rounded = wasRounded,
                        is_base_currency = false,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });
            }

            if (RoleGateHelper.EnsureSystemAdministrator(conn.OrgService) is { } gate)
                return gate;

            var confirm = await InteractiveConfirmation.RequestAsync(
                askUser,
                $"Update exchange rate for transaction currency \"{isoCode}\" ({name}, {currencyId:D}) in {conn.EnvFolderName}?\n" +
                $"• Previous exchange rate: {FormatDecimal(previousRate)}\n" +
                $"• New exchange rate: {normalizedRate.ToString(CultureInfo.InvariantCulture)}" +
                (wasRounded ? $" (rounded from {rawRate.ToString(CultureInfo.InvariantCulture)} to {MaxExchangeRateScale} decimal places)" : "") + "\n" +
                $"• Base currency: {FormatBaseCurrencyLabel(baseCurrency)} (unchanged)\n" +
                "• User personal currency defaults (usersettings) will NOT be modified.",
                "confirmSetCurrencyRate",
                "Yes, update currency exchange rate",
                cancellationToken,
                conn.Context.BypassElicitation,
                actionDescription: $"Set exchange rate for {isoCode} to {normalizedRate.ToString(CultureInfo.InvariantCulture)}").ConfigureAwait(false);

            if (confirm.Decision != ConfirmationDecision.Accepted)
                return InteractiveConfirmation.BuildBlockedResult(
                    confirm,
                    $"Setting exchange rate for transaction currency '{isoCode}' ({currencyId:D})",
                    new
                    {
                        action = "set_rate",
                        transactioncurrency_id = currencyId.ToString("D"),
                        iso_code = isoCode,
                        previous_exchange_rate = previousRate,
                        exchange_rate = normalizedRate,
                        base_currency = FormatBaseCurrency(baseCurrency)
                    });

            cancellationToken.ThrowIfCancellationRequested();
            var update = new Entity(TransactionCurrencyEntity, currencyId)
            {
                ["exchangerate"] = normalizedRate
            };
            DataverseMutationExecutor.Update(conn.Context, conn.OrgService, update);

            var readBack = TryRetrieveCurrency(conn.OrgService, currencyId);
            var finalRate = readBack?.GetAttributeValue<decimal?>("exchangerate") ?? normalizedRate;

            return McpToolResults.Success(
                $"Updated exchange_rate of transaction currency '{isoCode}' ({currencyId:D}) from {FormatDecimal(previousRate)} to {finalRate.ToString(CultureInfo.InvariantCulture)}.",
                new
                {
                    action = "set_rate",
                    status = "updated",
                    executed = true,
                    transactioncurrency_id = currencyId.ToString("D"),
                    iso_code = isoCode,
                    name,
                    symbol,
                    precision,
                    previous_exchange_rate = previousRate,
                    exchange_rate = finalRate,
                    requested_exchange_rate = rawRate,
                    was_rounded = wasRounded,
                    is_base_currency = false,
                    base_currency = FormatBaseCurrency(baseCurrency)
                });
        }

        // ── Validation Helpers ──────────────────────────────────────────────

        private static bool TryValidateIsoCode(string? raw, out string isoCode, out CallToolResult? error)
        {
            isoCode = "";
            error = null;
            var trimmed = raw?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                error = McpToolResults.Error(
                    "payload.iso_code is required and must be a 3-letter ISO 4217 currency code (e.g., 'VND', 'EUR', 'JPY').");
                return false;
            }
            if (trimmed.Length != 3 || !trimmed.All(c => c is >= 'A' and <= 'Z'))
            {
                error = McpToolResults.Error(
                    $"Invalid payload.iso_code '{raw?.Trim()}': must be exactly 3 ASCII letters (ISO 4217, e.g., 'VND', 'USD', 'EUR').");
                return false;
            }
            isoCode = trimmed;
            return true;
        }

        private static bool TryValidateName(string? raw, out string name, out CallToolResult? error)
        {
            name = "";
            error = null;
            var trimmed = raw?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                error = McpToolResults.Error("payload.name is required and cannot be empty.");
                return false;
            }
            if (trimmed.Length > MaxNameLength)
            {
                error = McpToolResults.Error($"payload.name exceeds the maximum length of {MaxNameLength} characters.");
                return false;
            }
            name = trimmed;
            return true;
        }

        private static bool TryValidateSymbol(string? raw, out string symbol, out CallToolResult? error)
        {
            symbol = "";
            error = null;
            var trimmed = raw?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                error = McpToolResults.Error("payload.symbol is required and cannot be empty.");
                return false;
            }
            if (trimmed.Length > MaxSymbolLength)
            {
                error = McpToolResults.Error($"payload.symbol exceeds the maximum length of {MaxSymbolLength} characters.");
                return false;
            }
            symbol = trimmed;
            return true;
        }

        private static bool TryParsePrecision(McpPayload payload, out int precision, out CallToolResult? error)
        {
            precision = 0;
            error = null;

            if (!payload.TryGetNode("precision", out var node) || node == null)
            {
                error = McpToolResults.Error(
                    $"payload.precision is required and must be an integer between {MinPrecision} and {MaxPrecision}.");
                return false;
            }

            if (node is not JsonValue value)
            {
                error = McpToolResults.Error(
                    $"payload.precision must be an integer between {MinPrecision} and {MaxPrecision}.");
                return false;
            }

            bool parsedOk = false;
            int parsed = 0;

            if (value.TryGetValue<int>(out var intVal))
            {
                parsed = intVal;
                parsedOk = true;
            }
            else if (value.TryGetValue<long>(out var longVal))
            {
                if (longVal is >= int.MinValue and <= int.MaxValue)
                {
                    parsed = (int)longVal;
                    parsedOk = true;
                }
            }
            else if (value.TryGetValue<JsonElement>(out var je))
            {
                if (je.ValueKind == JsonValueKind.Number && je.TryGetInt32(out var jeInt))
                {
                    parsed = jeInt;
                    parsedOk = true;
                }
                else if (je.ValueKind == JsonValueKind.String &&
                         int.TryParse(je.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var jeStrInt))
                {
                    parsed = jeStrInt;
                    parsedOk = true;
                }
            }
            else if (value.TryGetValue<string>(out var strVal) &&
                     int.TryParse(strVal.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var strInt))
            {
                parsed = strInt;
                parsedOk = true;
            }

            if (!parsedOk)
            {
                error = McpToolResults.Error(
                    $"Invalid payload.precision '{node.ToJsonString()}': must be an integer between {MinPrecision} and {MaxPrecision}.");
                return false;
            }

            if (parsed < MinPrecision || parsed > MaxPrecision)
            {
                error = McpToolResults.Error(
                    $"payload.precision={parsed} is out of range: Dataverse currency precision must be between {MinPrecision} and {MaxPrecision}.");
                return false;
            }

            precision = parsed;
            return true;
        }

        private static bool TryParseExchangeRate(
            McpPayload payload,
            out decimal rawRate,
            out decimal normalizedRate,
            out bool wasRounded,
            out CallToolResult? error)
        {
            rawRate = 0m;
            normalizedRate = 0m;
            wasRounded = false;
            error = null;

            if (!payload.TryGetNode("exchange_rate", out var node) || node == null)
            {
                error = McpToolResults.Error(
                    "payload.exchange_rate is required and must be a positive decimal number (> 0).");
                return false;
            }

            if (node is not JsonValue value)
            {
                error = McpToolResults.Error(
                    "payload.exchange_rate must be a positive decimal number (> 0).");
                return false;
            }

            decimal parsed = 0m;
            bool parsedOk = false;

            if (value.TryGetValue<decimal>(out var decVal))
            {
                parsed = decVal;
                parsedOk = true;
            }
            else if (value.TryGetValue<int>(out var intVal))
            {
                parsed = intVal;
                parsedOk = true;
            }
            else if (value.TryGetValue<long>(out var longVal))
            {
                parsed = longVal;
                parsedOk = true;
            }
            else if (value.TryGetValue<double>(out var dblVal))
            {
                if (double.IsNaN(dblVal) || double.IsInfinity(dblVal))
                {
                    error = McpToolResults.Error("payload.exchange_rate must be a finite positive decimal number (> 0).");
                    return false;
                }
                try
                {
                    parsed = Convert.ToDecimal(dblVal);
                    parsedOk = true;
                }
                catch (OverflowException)
                {
                    error = McpToolResults.Error($"payload.exchange_rate overflows Dataverse decimal range (max {MaxExchangeRate.ToString(CultureInfo.InvariantCulture)}).");
                    return false;
                }
            }
            else if (value.TryGetValue<float>(out var fltVal))
            {
                if (float.IsNaN(fltVal) || float.IsInfinity(fltVal))
                {
                    error = McpToolResults.Error("payload.exchange_rate must be a finite positive decimal number (> 0).");
                    return false;
                }
                try
                {
                    parsed = Convert.ToDecimal(fltVal);
                    parsedOk = true;
                }
                catch (OverflowException)
                {
                    error = McpToolResults.Error($"payload.exchange_rate overflows Dataverse decimal range (max {MaxExchangeRate.ToString(CultureInfo.InvariantCulture)}).");
                    return false;
                }
            }
            else if (value.TryGetValue<JsonElement>(out var je))
            {
                if (je.ValueKind == JsonValueKind.Number)
                {
                    if (je.TryGetDecimal(out var jeDec))
                    {
                        parsed = jeDec;
                        parsedOk = true;
                    }
                    else
                    {
                        error = McpToolResults.Error($"payload.exchange_rate '{je.GetRawText()}' is out of Dataverse decimal range.");
                        return false;
                    }
                }
                else if (je.ValueKind == JsonValueKind.String)
                {
                    var s = je.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(s) &&
                        decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var jeStrDec))
                    {
                        parsed = jeStrDec;
                        parsedOk = true;
                    }
                }
            }
            else if (value.TryGetValue<string>(out var strVal))
            {
                var s = strVal.Trim();
                if (!string.IsNullOrEmpty(s) &&
                    decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var strDec))
                {
                    parsed = strDec;
                    parsedOk = true;
                }
            }

            if (!parsedOk)
            {
                error = McpToolResults.Error(
                    $"Invalid payload.exchange_rate '{node.ToJsonString()}': must be a positive decimal number (> 0).");
                return false;
            }

            if (parsed <= 0m)
            {
                error = McpToolResults.Error(
                    $"Invalid payload.exchange_rate={parsed.ToString(CultureInfo.InvariantCulture)}: exchange rate must be strictly positive (> 0).",
                    "Provide a positive decimal exchange rate relative to the organization's base currency.");
                return false;
            }

            if (parsed > MaxExchangeRate)
            {
                error = McpToolResults.Error(
                    $"payload.exchange_rate={parsed.ToString(CultureInfo.InvariantCulture)} exceeds Dataverse maximum ({MaxExchangeRate.ToString(CultureInfo.InvariantCulture)}).");
                return false;
            }

            var rounded = Math.Round(parsed, MaxExchangeRateScale, MidpointRounding.AwayFromZero);
            if (rounded <= 0m)
            {
                error = McpToolResults.Error(
                    $"Invalid payload.exchange_rate={parsed.ToString(CultureInfo.InvariantCulture)}: rounds to 0 at Dataverse's maximum {MaxExchangeRateScale}-decimal scale.",
                    "Provide a positive exchange rate >= 0.0000000001.");
                return false;
            }

            rawRate = parsed;
            normalizedRate = rounded;
            wasRounded = rounded != parsed;
            return true;
        }

        // ── Dataverse Query & Formatting Helpers ────────────────────────────

        private readonly record struct BaseCurrencyInfo(Guid Id, string? IsoCode, string? Name);

        private static BaseCurrencyInfo GetBaseCurrencyInfo(
            IOrganizationService orgService,
            IEnumerable<Entity>? knownCurrencies)
        {
            var orgQuery = new QueryExpression(OrganizationEntity)
            {
                ColumnSet = new ColumnSet("organizationid", "basecurrencyid"),
                TopCount = 1
            };
            var orgResult = orgService.RetrieveMultiple(orgQuery);
            var org = orgResult?.Entities?.FirstOrDefault();
            var baseRef = org?.GetAttributeValue<EntityReference>("basecurrencyid");
            if (baseRef == null || baseRef.Id == Guid.Empty)
                return new BaseCurrencyInfo(Guid.Empty, null, null);

            var baseId = baseRef.Id;
            string? baseName = baseRef.Name;
            string? baseIso = null;

            var matched = knownCurrencies?.FirstOrDefault(e => e.Id == baseId);
            if (matched != null)
            {
                baseIso = matched.GetAttributeValue<string>("isocurrencycode");
                baseName ??= matched.GetAttributeValue<string>("currencyname");
            }
            else
            {
                var fetched = TryRetrieveCurrency(orgService, baseId);
                if (fetched != null)
                {
                    baseIso = fetched.GetAttributeValue<string>("isocurrencycode");
                    baseName ??= fetched.GetAttributeValue<string>("currencyname");
                }
            }

            return new BaseCurrencyInfo(baseId, baseIso, baseName);
        }

        private static bool TryResolveCurrency(
            IOrganizationService orgService,
            string? target,
            McpPayload payload,
            out Entity? currency,
            out CallToolResult? error)
        {
            currency = null;
            error = null;

            var selector = !string.IsNullOrWhiteSpace(target)
                ? target.Trim()
                : payload.GetNullableString("iso_code")?.Trim();

            if (string.IsNullOrWhiteSpace(selector))
            {
                error = McpToolResults.Error(
                    "target (transactioncurrency GUID or 3-letter ISO code) is required.",
                    "Pass the currency GUID or ISO code in target (e.g., 'VND' or a transactioncurrencyid GUID).");
                return false;
            }

            if (Guid.TryParse(selector, out var id))
            {
                if (id == Guid.Empty)
                {
                    error = McpToolResults.Error("target must be a non-empty transactioncurrency GUID or 3-letter ISO code.");
                    return false;
                }
                var fetched = TryRetrieveCurrency(orgService, id);
                if (fetched == null)
                {
                    error = McpToolResults.Error($"Transaction currency '{id:D}' was not found.");
                    return false;
                }
                currency = fetched;
                return true;
            }

            var isoCode = selector.ToUpperInvariant();
            var query = new QueryExpression(TransactionCurrencyEntity)
            {
                ColumnSet = CurrencyColumns,
                TopCount = 2
            };
            query.Criteria.AddCondition("isocurrencycode", ConditionOperator.Equal, isoCode);

            var matches = orgService.RetrieveMultiple(query)?.Entities;
            if (matches == null || matches.Count == 0)
            {
                error = McpToolResults.Error($"Transaction currency with ISO code '{isoCode}' was not found.");
                return false;
            }
            if (matches.Count > 1)
            {
                error = McpToolResults.Error(
                    $"Multiple transaction currencies matched ISO code '{isoCode}'.",
                    "Pass the exact transactioncurrencyid GUID in target to disambiguate.");
                return false;
            }

            currency = matches[0];
            return true;
        }

        private static Entity? FindCurrencyByIsoCode(IOrganizationService orgService, string isoCode)
        {
            var query = new QueryExpression(TransactionCurrencyEntity)
            {
                ColumnSet = new ColumnSet("transactioncurrencyid", "isocurrencycode", "currencyname"),
                TopCount = 1
            };
            query.Criteria.AddCondition("isocurrencycode", ConditionOperator.Equal, isoCode);
            return orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault();
        }

        private static Entity? TryRetrieveCurrency(IOrganizationService orgService, Guid id)
        {
            try
            {
                return orgService.Retrieve(TransactionCurrencyEntity, id, CurrencyColumns);
            }
            catch
            {
                return null;
            }
        }

        private static object FormatCurrency(Entity currency, Guid baseCurrencyId) => new
        {
            transactioncurrency_id = currency.Id.ToString("D"),
            iso_code = currency.GetAttributeValue<string>("isocurrencycode") ?? "",
            name = currency.GetAttributeValue<string>("currencyname") ?? "",
            symbol = currency.GetAttributeValue<string>("currencysymbol") ?? "",
            precision = currency.GetAttributeValue<int?>("currencyprecision"),
            exchange_rate = currency.GetAttributeValue<decimal?>("exchangerate"),
            state = FormatState(currency),
            status = FormatStatus(currency),
            is_base_currency = baseCurrencyId != Guid.Empty && currency.Id == baseCurrencyId
        };

        private static object? FormatBaseCurrency(BaseCurrencyInfo info) =>
            info.Id == Guid.Empty
                ? null
                : new
                {
                    transactioncurrency_id = info.Id.ToString("D"),
                    iso_code = info.IsoCode,
                    name = info.Name
                };

        private static string FormatBaseCurrencyLabel(BaseCurrencyInfo info)
        {
            if (info.Id == Guid.Empty) return "(unknown)";
            var label = !string.IsNullOrWhiteSpace(info.IsoCode)
                ? info.IsoCode
                : info.Name ?? info.Id.ToString("D");
            return $"{label} ({info.Id:D})";
        }

        private static string FormatState(Entity currency)
        {
            var state = currency.GetAttributeValue<OptionSetValue>("statecode")?.Value;
            return state switch
            {
                0 => "Active",
                1 => "Inactive",
                _ => state?.ToString(CultureInfo.InvariantCulture) ?? "Active"
            };
        }

        private static int? FormatStatus(Entity currency) =>
            currency.GetAttributeValue<OptionSetValue>("statuscode")?.Value;

        private static string FormatDecimal(decimal? value) =>
            value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : "(null)";

        private static bool ContainsIgnoreCase(string? value, string filter) =>
            !string.IsNullOrEmpty(value) && value.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }
}
