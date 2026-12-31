#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed record UserSettingsSelection(string Source, string[] Names, bool OnlyDifferences)
{
    // An explicit allowlist keeps Send As and future writable options out of copy.
    private static readonly Dictionary<string, string[]> Groups = new()
    {
        ["timezone"] = ["time_zone"],
        ["regional"] = ["locale_id", "date_format_string", "date_format_code", "date_separator", "long_date_format_code", "time_format_string", "time_separator", "am_symbol", "pm_symbol"],
        ["language"] = ["ui_language_id", "help_language_id"],
        ["number"] = ["number_separator", "decimal_symbol", "number_group_format", "negative_format_code"],
        ["currency"] = ["transaction_currency_id", "currency_format_code", "currency_decimal_precision", "negative_currency_format_code"],
        ["calendar"] = ["workday_start_time", "workday_stop_time", "show_week_number", "default_calendar_view"],
        ["display"] =
        [
            "paging_limit", "default_pane", "default_tab", "advanced_find_mode", "default_search_experience",
            "enable_high_contrast", "country_code_prefixing_enabled", "default_country_code", "report_script_errors"
        ]
    };
    internal static readonly string[] GroupNames = Groups.Keys.ToArray();
    internal static readonly string[] Keys = Groups.Values.SelectMany(group => group).ToArray();

    internal static CallToolResult? Parse(McpPayload payload, string? source, out UserSettingsSelection? selection)
    {
        selection = null;
        if (string.IsNullOrEmpty(source) || (Guid.TryParse(source, out var id) && id == Guid.Empty))
            return McpToolResults.Error("Supply payload.source_user as a user GUID, email or domain name.");
        var only = payload.GetJsonElement("only_differences");
        if (payload.HasKey("only_differences") && only is not { ValueKind: JsonValueKind.True or JsonValueKind.False })
            return McpToolResults.Error("only_differences must be a Boolean.");

        if (Select(payload, out var selected) is { } error) return error;
        selection = new(source, selected, only?.GetBoolean() ?? true);
        return null;
    }

    internal static CallToolResult? Select(McpPayload payload, out string[] selected)
    {
        selected = [];
        var names = new HashSet<string>();
        foreach (var key in new[] { "groups", "setting_names" })
        {
            if (!payload.HasKey(key)) continue;
            if (payload.GetJsonElement(key) is not { ValueKind: JsonValueKind.Array } items || items.GetArrayLength() == 0)
                return McpToolResults.Error($"payload.{key} must be a nonempty string array.");
            var allowed = key == "groups" ? GroupNames : Keys;
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not string name || !allowed.Contains(name))
                    return McpToolResults.Error($"Invalid selection in payload.{key}. Send As cannot be copied.",
                        $"Allowed values: {string.Join(", ", allowed)}.");
                if (key == "groups") names.UnionWith(Groups[name]);
                else names.Add(name);
            }
        }
        if (names.Count == 0)
            foreach (var group in new[] { "timezone", "regional", "language", "number" })
                names.UnionWith(Groups[group]);
        selected = Keys.Where(names.Contains).ToArray();
        return null;
    }

    internal CallToolResult Compare(Entity source, Entity target, object targetUser, string? warning)
    {
        var rows = Names.Select(name =>
        {
            var sourceValue = UserSettingsValues.Read(source, name);
            var targetValue = UserSettingsValues.Read(target, name);
            return new { name, sourceValue, targetValue, different = !Equals(sourceValue, targetValue), skipped = sourceValue == null };
        }).ToArray();
        var differences = rows.Count(row => row.different);
        return McpToolResults.Success($"Found {differences} differences across {rows.Length} settings.", new
        {
            action = "compare", sourceUserId = source.Id, targetUser, warning, total = rows.Length, differences,
            settings = rows.Where(row => !OnlyDifferences || row.different).ToArray()
        }, warning);
    }

    internal CallToolResult? ReadSource(Entity source, Dictionary<string, object?> desired)
    {
        foreach (var name in Names)
        {
            var value = UserSettingsValues.Read(source, name);
            // Missing or unreadable source values must never erase target data.
            if (value == null) continue;
            if (UserSettingsInput.ReadValue(name, JsonSerializer.SerializeToElement(value)) is not { } parsed)
                return McpToolResults.Error($"Unsupported source value for '{name}'.", "Review compare and narrow the selection.");
            desired.Add(name, parsed);
        }
        return null;
    }
}
