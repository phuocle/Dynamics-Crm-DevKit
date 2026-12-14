#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsRequest(string operation, bool preview, string? target, McpPayload payload)
{
    internal string Operation => operation;
    internal bool Preview => preview;
    internal string? Target => target;
    internal McpPayload Payload => payload;
    internal bool Bulk => ExtendedSelector || operation is "bulk_set" or "bulk_copy" || Targets.Length > 0 || Team != null || Unit != null || Mapping.Count > 0;
    internal string[] Targets { get; private set; } = [];
    internal Guid? Team { get; private set; }
    internal Guid? Unit { get; private set; }
    internal List<(string Profile, string Target)> Mapping { get; } = [];
    internal string[] Names { get; private set; } = [];
    internal bool HasSelection => payload.HasKey("groups") || payload.HasKey("setting_names");
    internal bool Flag(string key) => payload.GetJsonElement(key)?.GetBoolean() ?? false;
    internal string? Text(string key) => payload.GetJsonElement(key)?.GetString()?.Trim();
    internal UserSettingsInput? Legacy { get; private set; }
    internal int? ResetLocaleId { get; private set; }

    internal static readonly string[] PreviewOperations = ["set", "copy", "bulk_set", "bulk_copy", "import", "apply_preset", "reset_regional", "undo"];
    private static readonly string[] Selection = ["groups", "setting_names"];
    private static string[] Users => ["targets", "team_id", "business_unit_id", .. AdvancedSelectors];
    private static string[] Batch => [.. Users, "continue_on_error"];
    internal static bool Handles(string action, McpPayload payload) => action switch
    {
        "preview" or "prepare_batch" => true,
        "undo" => payload.HasKey("targets") || string.Equals(Path.GetFileName(payload.GetString("backup_path").Trim()),
            "manifest.json", StringComparison.OrdinalIgnoreCase),
        "copy" or "set" => false,
        _ => Keys(action) != null
    };

    private static string[]? Keys(string action) => action switch
    {
        "list_targets" => [.. Users, .. Paging, "include_identity", "include_excluded", "include_reason"],
        "validate" => [.. Users, .. Paging, "checks", "output_path"],
        "bulk_compare" => [.. Users, .. Paging, .. Selection, "source_user", "preset", "settings", "overrides", "only_differences", "output_path"],
        "apply_batch" => ["plan_path"],
        "batch_detail" => ["batch_id", "status_filter", .. Paging],
        "resume_batch" or "batch_status" => ["batch_id"],
        "history" => ["days", .. Paging],
        "bulk_set" => [.. Batch, "settings", "sync_date_separator"],
        "bulk_copy" => [.. Batch, .. Selection, "source_user"],
        "apply_preset" => [.. Batch, .. Selection, "preset", "overrides"],
        "reset_regional" => [.. Batch, .. Selection, "locale_id"],
        "list_presets" => ["filter", "max_records"],
        "save_preset" => ["preset", "source_user", "settings", "overwrite", .. Selection],
        "delete_preset" => ["preset"],
        "export" => [.. Users, .. Selection, "output_path", "include_identity"],
        "import" => [.. Batch, .. Selection, "file_path", "profile", "user_mapping"],
        "undo" => ["backup_path", "targets"],
        "set" => ["user_id", "settings", "setting", "value", "sync_date_separator"],
        "copy" => ["source_user", .. Selection],
        _ => null
    };

    internal static CallToolResult? Parse(string action, string? target, McpPayload payload, out UserSettingsRequest request)
    {
        var preview = action == "preview";
        var prepare = action == "prepare_batch";
        var operation = preview || prepare ? payload.GetJsonElement("operation") is { ValueKind: JsonValueKind.String } op
            ? op.GetString()! : "" : action;
        request = new(operation, preview, target?.Trim(), payload) { Preparing = prepare };
        if (prepare && operation is not ("bulk_copy" or "bulk_set" or "apply_preset" or "import" or "reset_regional"))
            return McpToolResults.Error("prepare_batch requires operation bulk_set, bulk_copy, import, apply_preset or reset_regional.");
        if (Keys(operation) is not { } keys || (preview && !PreviewOperations.Contains(operation)))
            return McpToolResults.Error("Invalid user_setting operation.", $"Preview supports {string.Join(", ", PreviewOperations)}.");
        if (payload.ValidateAllowedKeys(preview || prepare ? [.. keys, "operation"] : keys, $"user_setting {operation}",
            "docs://instructions_for_manage_admin") is { } invalid) return invalid;
        try { return request.Validate(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or JsonException or System.Xml.XmlException)
        {
            return McpToolResults.Error(ex.Message);
        }
    }

    private static string Selector(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || (Guid.TryParse(text, out var id) && id == Guid.Empty))
            throw new InvalidDataException("Supply a nonempty user GUID, email or domain name.");
        return text.Trim();
    }

    private CallToolResult? Validate()
    {
        foreach (var key in new[] { "overwrite", "continue_on_error", "include_identity", "sync_date_separator" })
            if (payload.HasKey(key) && payload.GetJsonElement(key) is not { ValueKind: JsonValueKind.True or JsonValueKind.False })
                return McpToolResults.Error($"{key} must be a Boolean.");
        foreach (var key in new[] { "team_id", "business_unit_id", "preset", "file_path", "output_path", "profile", "source_user", "backup_path", "filter" })
            if (payload.HasKey(key) && (payload.GetJsonElement(key) is not { ValueKind: JsonValueKind.String } s || string.IsNullOrWhiteSpace(s.GetString())))
                return McpToolResults.Error($"{key} must be a nonempty string.");
        if (target != null) Selector(target);
        ValidateAdvanced();
        if (target != null && operation is "bulk_set" or "bulk_copy" or "list_presets" or "save_preset" or "delete_preset" or "undo")
            return McpToolResults.Error($"Omit target for {operation}.");
        if (operation is "set" or "copy" or "undo")
        {
            if (UserSettingsInput.Parse(operation, target, payload, out var input) is { } error) return error;
            Legacy = input;
            if (input.Values.ContainsKey("is_send_as_allowed")) return McpToolResults.Error("Send As is excluded from preview.");
        }
        if (operation == "list_presets" && payload.HasKey("max_records") &&
            (payload.GetJsonElement("max_records") is not { ValueKind: JsonValueKind.Number } limit || !limit.TryGetInt32(out var n) || n <= 0))
            return McpToolResults.Error("max_records must be a positive integer.");
        if (operation is "apply_preset" or "save_preset" or "delete_preset") UserSettingsFiles.CheckName(Text("preset"));
        if (payload.HasKey("source_user") || operation == "bulk_copy") Selector(Text("source_user"));
        if (payload.HasKey("targets"))
            Targets = Array("targets").Select(item => Selector(item.ValueKind == JsonValueKind.String ? item.GetString() : null)).ToArray();
        if (payload.HasKey("user_mapping"))
        {
            if (payload.HasKey("profile")) return McpToolResults.Error("Omit profile with user_mapping.");
            foreach (var item in Array("user_mapping"))
            {
                if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != 2 ||
                    !item.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(profile.GetString()) || !item.TryGetProperty("target", out var user) ||
                    user.ValueKind != JsonValueKind.String) return McpToolResults.Error("Each mapping requires a profile and target.");
                Mapping.Add((profile.GetString()!, Selector(user.GetString())));
            }
        }
        Guid? GroupId(string key) => !payload.HasKey(key) ? null : Guid.TryParse(Text(key), out var id) && id != Guid.Empty
            ? id : throw new InvalidDataException($"Supply a nonempty GUID for {key}.");
        Team = GroupId("team_id");
        Unit = GroupId("business_unit_id");
        var selectors = new[] { ExtendedSelector, target != null, Team != null, Unit != null, Targets.Length != 0, Mapping.Count != 0 }.Count(b => b);
        if (Preparing && !Bulk || selectors > 1 || (operation is "list_targets" or "bulk_compare" && !Bulk) || (operation is "import" or "bulk_copy" or "bulk_set" && selectors == 0))
            return McpToolResults.Error("Specify exactly one supported target selector.");
        if (operation == "import" && Text("file_path") == null) return McpToolResults.Error("file_path is required.");
        if (operation == "save_preset" && payload.HasKey("settings") && (payload.HasKey("source_user") || HasSelection))
            return McpToolResults.Error("Use settings alone or select fields from a source user.");
        if (operation == "bulk_set" || (operation is "bulk_compare" or "save_preset" && payload.HasKey("settings")))
        {
            if (!payload.HasKey("settings")) return McpToolResults.Error("settings is required.");
            if (UserSettingsInput.Parse("set", null, payload, out var settings) is { } err) return err;
            if (settings.Values.Keys.Except(UserSettingsSelection.Keys).Any()) return McpToolResults.Error("Send As is excluded.");
            Legacy = settings;
        }
        if (payload.HasKey("overrides")) UserSettingsFiles.Values(payload.GetJsonElement("overrides"), false);
        if (payload.HasKey("locale_id"))
        {
            if (payload.GetJsonElement("locale_id") is not { ValueKind: JsonValueKind.Number } locale ||
                !locale.TryGetInt32(out var lcid) || !RegionalSettingValidation.TryValidateLocaleId(lcid, out _))
                return McpToolResults.Error("locale_id must be a valid Windows LCID integer.");
            ResetLocaleId = lcid;
        }
        if (UserSettingsSelection.Select(payload, out var selected) is { } selectionError) return selectionError;
        Names = selected;
        if (operation == "reset_regional" && HasSelection &&
            !Names.Any(n => RegionalSettingValidation.RegionalResetKeys.Contains(n) || (ResetLocaleId != null && n == "locale_id")))
            return McpToolResults.Error("No regional settings match the selection.");
        return null;
    }

    private JsonElement.ArrayEnumerator Array(string key)
    {
        var limit = key is "targets" or "user_mapping" or "exclude_user_ids" ? Limit : 100;
        if (payload.GetJsonElement(key) is not { ValueKind: JsonValueKind.Array } items || items.GetArrayLength() < 1 || items.GetArrayLength() > limit)
            throw new InvalidDataException($"{key} must contain 1 to {limit} entries.");
        return items.EnumerateArray();
    }
}
