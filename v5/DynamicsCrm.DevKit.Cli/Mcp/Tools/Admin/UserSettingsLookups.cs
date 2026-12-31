#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal static class UserSettingsLookups
{
    internal static int[] ProvisionedLanguages(IOrganizationService orgService) =>
        ((RetrieveProvisionedLanguagesResponse)orgService.Execute(
            new RetrieveProvisionedLanguagesRequest())).RetrieveProvisionedLanguages;

    internal static CallToolResult List(IOrganizationService orgService, UserSettingsInput input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var action = input.Action;
        var filter = input.Filter ?? "";
        bool Matches(string? value) => value?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;
        if (action == "list_currencies")
        {
            var matches = Currencies(orgService, token).Select(row => new
            {
                id = row.Id, isoCode = row.GetAttributeValue<string>("isocurrencycode"),
                name = row.GetAttributeValue<string>("currencyname"), symbol = row.GetAttributeValue<string>("currencysymbol")
            }).Where(c => Matches(c.isoCode) || Matches(c.name) || Matches(c.symbol) || Matches(c.id.ToString())).ToArray();
            return McpToolResults.Success($"Found {matches.Length} active currencies.",
                new { action, total = matches.Length, currencies = matches.Take(input.MaxRecords).ToArray() });
        }

        // Provisioned UI languages and the CLI's valid formatting LCIDs are different sets.
        var languagesOnly = action == "list_languages";
        var ids = languagesOnly ? ProvisionedLanguages(orgService).AsEnumerable() :
            CultureInfo.GetCultures(CultureTypes.SpecificCultures).Select(culture => culture.LCID);
        var rows = ids.Distinct().Order().Select(lcid =>
        {
            RegionalSettingValidation.TryValidateLocaleId(lcid, out var culture);
            return new { lcid, name = culture?.Name, englishName = culture?.EnglishName, nativeName = culture?.NativeName };
        }).Where(row => (languagesOnly || row.name != null) &&
            (Matches(row.lcid.ToString(CultureInfo.InvariantCulture)) || Matches(row.name) ||
             Matches(row.englishName) || Matches(row.nativeName))).ToArray();
        var page = rows.Take(input.MaxRecords).ToArray();
        return languagesOnly
            ? McpToolResults.Success($"Found {rows.Length} provisioned languages.", new { action, total = rows.Length, languages = page })
            : McpToolResults.Success($"Found {rows.Length} valid formatting locales.", new { action, total = rows.Length, locales = page });
    }

    private static IEnumerable<Entity> Currencies(IOrganizationService orgService, CancellationToken token)
    {
        var query = new QueryExpression("transactioncurrency")
        {
            ColumnSet = new ColumnSet("transactioncurrencyid", "isocurrencycode", "currencyname", "currencysymbol"),
            PageInfo = new PagingInfo { PageNumber = 1, Count = 500 }
        };
        query.Criteria.AddCondition("statecode", ConditionOperator.Equal, 0);
        query.AddOrder("isocurrencycode", OrderType.Ascending);
        query.AddOrder("transactioncurrencyid", OrderType.Ascending);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var page = orgService.RetrieveMultiple(query);
            foreach (var currency in page.Entities) yield return currency;
            if (!page.MoreRecords) yield break;
            query.PageInfo.PagingCookie = page.PagingCookie;
            query.PageInfo.PageNumber++;
        }
    }
}
