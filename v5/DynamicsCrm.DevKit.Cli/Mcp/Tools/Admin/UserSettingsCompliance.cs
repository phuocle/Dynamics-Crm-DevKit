#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    private readonly Dictionary<Guid, bool> activeCurrencies = [];
    private int[]? provisioned;
    private sealed record Finding(string rule, string severity, string setting, string message);

    private List<Finding> Diagnose(Entity user, Entity row)
    {
        var findings = new List<Finding>();
        bool Check(string name) => request.Rules.Contains(name);
        object? Read(string name) => UserSettingsValues.Read(row, name);
        void Add(string id, string severity, string key, string message) => findings.Add(new(id, severity, key, message));
        if (Check("timezone") && Read("time_zone") is int code)
        {
            if (zones.StandardName(code) == null) Add("US002", "error", "time_zone", "Missing or retired time zone.");
            else if (zones.Bias(code) is int bias && row.GetAttributeValue<int?>("timezonebias") is int observed && observed != bias)
                Add("US003", "warning", "time_zone", "Stored bias differs from the active definition.");
        }
        if (Check("regional"))
        {
            if (Read("locale_id") is int id && !RegionalSettingValidation.TryValidateLocaleId(id, out _))
                Add("US004", "warning", "locale_id", "Unknown formatting locale.");
            if (Read("date_format_string") is string date && Read("date_separator") is string ds &&
                RegionalSettingValidation.ExtractDateSeparator(date) != null && !date.Contains(ds))
                Add("US007", "warning", "date_separator", "Date separator differs from pattern.");
            if (Read("date_format_string") is string dateForLocale && Read("locale_id") is int lcid &&
                RegionalSettingValidation.TryValidateLocaleId(lcid, out var culture))
            {
                if (!RegionalSettingValidation.TryResolveDateFormatCode(lcid, dateForLocale, out var expectedCode, out _))
                    Add("US018", "warning", "date_format_string", $"Date format '{dateForLocale}' is not supported by locale {lcid} ({culture!.Name}); Dataverse UI may ignore it.");
                else if (Read("date_format_code") is int dateCode && dateCode != expectedCode)
                    Add("US017", "warning", "date_format_code", $"Date format code ({dateCode}) does not match pattern '{dateForLocale}' for locale {lcid} ({culture!.Name}) (expected {expectedCode}).");
            }
            if (Read("time_format_string") is string time && Read("time_separator") is string ts && !time.Contains(ts))
                Add("US008", "warning", "time_separator", "Time separator differs from pattern.");
        }
        if (Check("language"))
        {
            provisioned ??= UserSettingsLookups.ProvisionedLanguages(orgService);
            if (Read("ui_language_id") is int ui && !provisioned.Contains(ui))
                Add("US005", "error", "ui_language_id", "UI language is not provisioned.");
            if (Read("help_language_id") is int help && !provisioned.Contains(help))
                Add("US006", "error", "help_language_id", "Help language is not provisioned.");
        }
        if (Check("number") && Read("number_separator") is string sep && Equals(sep, Read("decimal_symbol")))
            Add("US009", "error", "decimal_symbol", "Decimal and grouping separators match.");
        if (Check("currency"))
        {
            if (Read("transaction_currency_id") is Guid currency)
            {
                if (!activeCurrencies.TryGetValue(currency, out var active))
                    activeCurrencies[currency] = active = UserSettingsValues.ResolveCurrency(orgService, new() { ["transaction_currency_id"] = currency }) == null;
                if (!active) Add("US010", "error", "transaction_currency_id", "Missing or inactive currency.");
            }
            if (Read("currency_decimal_precision") is int digits && digits is < 0 or > 4)
                Add("US011", "warning", "currency_decimal_precision", "Precision outside the CLI supported range.");
        }
        if (Check("display") && Read("paging_limit") is int size && !UserSettingsInput.PageSizes.Contains(size))
            Add("US012", "warning", "paging_limit", "Page size outside the CLI supported set.");
        if (Check("calendar") && Read("workday_start_time") is string start && Read("workday_stop_time") is string stop &&
            (!UserSettingsInput.TryWorkdayTime(start, out var from) || !UserSettingsInput.TryWorkdayTime(stop, out var to) || from >= to))
            Add("US013", "warning", "workday_start_time", "Check workday boundaries.");
        if (Check("identity") && user.GetAttributeValue<Guid>("applicationid") != Guid.Empty)
            Add("US014", "info", "identity", "Review personal options for this application user.");
        if (Check("email") && Read("is_send_as_allowed") is true)
            Add("US015", "info", "is_send_as_allowed", "Send As is enabled.");
        if (Check("effective"))
            foreach (var name in UserSettingsInput.WritableKeys.Where(k => Read(k) == null))
                Add("US016", "info", name, "Effective value unknown.");
        return findings;
    }

    private Dictionary<Guid, Entity> ReadMany(IEnumerable<Guid> ids, string[] columns)
    {
        var result = new Dictionary<Guid, Entity>();
        foreach (var group in ids.Distinct().Chunk(100))
        {
            token.ThrowIfCancellationRequested();
            var query = new QueryExpression("usersettings") { ColumnSet = new ColumnSet(columns) };
            query.Criteria.AddCondition("systemuserid", ConditionOperator.In, group.Cast<object>().ToArray());
            query.AddOrder("systemuserid", OrderType.Ascending);
            foreach (var row in Paged(query))
                if (!group.Contains(UserId(row)) || !result.TryAdd(row.Id, row))
                    throw new InvalidDataException("Unexpected usersettings query result.");
        }
        return result;
    }

    private CallToolResult InspectUsers()
    {
        var users = Targets().Select(t => t.User!).ToArray();
        var baseline = operation == "validate" ? null : request.Legacy?.Values ??
            (request.Text("source_user") is string selector ? SourceValues(Resolve(selector)) : PresetValues());
        if (baseline != null)
        {
            if (baseline.Count == 0) return McpToolResults.Error("The comparison source has no selected values.");
            if (baseline.TryGetValue("time_zone", out var zone))
            {
                Require(zones.Resolve(zone!, out var code));
                baseline["time_zone"] = code;
            }
            Require(UserSettingsValues.ResolveCurrency(orgService, baseline));
        }
        string[] columns = baseline == null ? [.. UserSettingsInput.Columns.Values, "timezonebias"] :
            baseline.Keys.Select(k => UserSettingsInput.Columns[k]).ToArray();
        var rows = ReadMany(users.Select(u => u.Id), columns);
        var items = new List<object>();
        var findings = new List<object>();
        var bySetting = new Dictionary<string, int>();
        int ok = 0, different = 0, errors = 0, warnings = 0, info = 0;
        foreach (var user in users)
        {
            token.ThrowIfCancellationRequested();
            var userId = user.Id;
            rows.TryGetValue(userId, out var row);
            if (baseline == null)
            {
                List<Finding> issues = row == null ? [new("US001", "error", "usersettings", "User settings row not returned.")] : Diagnose(user, row);
                foreach (var issue in issues)
                {
                    if (issue.severity == "error") errors++;
                    else if (issue.severity == "warning") warnings++;
                    else info++;
                    findings.Add(new { userId, issue.rule, issue.severity, issue.setting, issue.message });
                }
                continue;
            }
            var comparisons = baseline.Select(pair =>
            {
                var actual = UserSettingsValues.Read(row, pair.Key);
                var mismatch = actual != null && !Equals(pair.Value, actual);
                if (mismatch) bySetting[pair.Key] = bySetting.GetValueOrDefault(pair.Key) + 1;
                return new { setting = pair.Key, expected = pair.Value, actual, mismatch };
            }).ToArray();
            var status = comparisons.Any(c => c.actual == null) ? "unknown" :
                comparisons.Any(c => c.mismatch) ? "non_compliant" : "compliant";
            if (status == "compliant") ok++;
            if (status == "non_compliant") different++;
            var only = !request.Payload.HasKey("only_differences") || request.Flag("only_differences");
            if (!only || status != "compliant")
                items.Add(new { userId, status, settings = comparisons.Where(c => !only || c.actual == null || c.mismatch).ToArray() });
        }
        var known = ok + different;
        object counts = baseline == null ? new { totalUsers = users.Length, errors, warnings, info } :
            new { totalUsers = users.Length, compliant = ok, nonCompliant = different, unknown = users.Length - known,
                compliancePercent = known == 0 ? (double?)null : Math.Round(100.0 * ok / known, 2) };
        var differencesBySetting = bySetting.Select(k => new { setting = k.Key, affectedUsers = k.Value }).ToArray();
        string? reportPath = null;
        if (!Dry && request.Text("output_path") is string output)
        {
            if (!request.Bulk && users.Any(u => u.Id != who.UserId)) Require(RoleGateHelper.EnsureSystemAdministrator(orgService));
            reportPath = files.Write(output, new { operation, counts, items, findings, differencesBySetting });
        }
        return McpToolResults.Success($"{operation} checked {users.Length} users.", new
        {
            action = operation, status = "completed", counts, differencesBySetting, reportPath, page = request.Page,
            hasMore = items.Count + findings.Count > request.Page * request.Size,
            items = request.Slice(items).ToArray(), findings = request.Slice(findings).ToArray()
        });
    }
}
