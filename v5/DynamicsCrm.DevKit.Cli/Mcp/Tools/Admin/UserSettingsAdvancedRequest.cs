#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsRequest
{
    internal static readonly string[] Actions =
        ["list_targets", "bulk_compare", "validate", "prepare_batch", "apply_batch", "batch_status", "resume_batch", "history", "batch_detail"];
    internal static readonly string[] Checks = ["timezone", "language", "currency", "regional", "number", "display", "calendar", "identity", "email", "effective"];
    internal static readonly string[] Statuses = ["updated", "unchanged", "failed", "pending", "uncertain", "conflict", "restored", "blocked", "skipped"];
    private static readonly string[] AdvancedSelectors = ["role_id", "role_name", "role_membership", "role_scope", "fetch_xml",
        "all_users", "exclude_self", "exclude_admins", "exclude_user_ids"];
    private static readonly string[] Paging = ["page", "max_records"];
    internal bool Preparing { get; private init; }
    internal bool ExtendedSelector => payload.HasKey("role_id") || payload.HasKey("role_name") ||
        payload.HasKey("all_users") || payload.HasKey("fetch_xml");
    internal bool Extended => Preparing || operation is "list_targets" or "validate" or "bulk_compare" || AdvancedSelectors.Any(payload.HasKey);
    internal int Limit => Preparing || operation is "list_targets" or "bulk_compare" or "validate" ||
        preview && operation is not ("undo" or "set" or "copy") ? 5000 : 100;
    internal bool Organization => Flag("all_users") || Fetch?.Unrestricted == true;
    internal UserSettingsFetchXml? Fetch { get; private set; }
    internal string[] Rules { get; private set; } = Checks;
    internal HashSet<Guid> Exclusions { get; } = [];
    internal int Number(string key, int fallback) => payload.GetJsonElement(key)?.GetInt32() ?? fallback;
    internal int Page => Number("page", 1);
    internal int Size => Number("max_records", 50);
    internal IEnumerable<T> Slice<T>(IEnumerable<T> rows) => rows.Skip((Page - 1) * Size).Take(Size);

    internal JsonObject SelectorSnapshot()
    {
        var result = new JsonObject();
        foreach (var key in Users)
            if (payload.GetJsonElement(key) is { } value) result[key] = JsonNode.Parse(value.GetRawText());
        return result;
    }

    private void ValidateAdvanced()
    {
        foreach (var key in new[] { "all_users", "exclude_self", "exclude_admins", "include_excluded", "include_reason", "only_differences" })
            if (payload.HasKey(key) && payload.GetJsonElement(key) is not { ValueKind: JsonValueKind.True or JsonValueKind.False })
                throw new InvalidDataException($"{key} must be a Boolean.");
        foreach (var key in new[] { "role_id", "role_name", "role_scope", "role_membership", "fetch_xml", "status_filter", "batch_id", "plan_path" })
            if (payload.HasKey(key) && (payload.GetJsonElement(key) is not { ValueKind: JsonValueKind.String } || string.IsNullOrWhiteSpace(Text(key))))
                throw new InvalidDataException($"Invalid {key}.");
        if (operation is "history" or "list_targets" or "validate" or "batch_detail" or "bulk_compare")
            foreach (var key in new[] { "page", "max_records", "days" })
                if (payload.HasKey(key) && (payload.GetJsonElement(key) is not { ValueKind: JsonValueKind.Number } value ||
                    !value.TryGetInt32(out var number) || number < 1 || number > (key == "max_records" ? 100 : 10000)))
                    throw new InvalidDataException($"Invalid {key}. Use positive integers and page sizes up to 100.");
        if (operation is "apply_batch" && Text("plan_path") == null) throw new InvalidDataException("plan_path is required.");
        if (operation is "batch_detail" or "batch_status" or "resume_batch" &&
            (Text("batch_id") is not { Length: 64 } batch || !batch.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("Supply the batch_id returned by prepare_batch.");
        if (Text("status_filter") is string status && !Statuses.Contains(status)) throw new InvalidDataException("Invalid status_filter.");
        if (target != null && (Preparing || Actions.Contains(operation) && operation is not ("history" or "validate")))
            throw new InvalidDataException($"Omit target for {operation}.");
        if (operation == "bulk_compare" && (new[] { "source_user", "preset", "settings" }.Count(payload.HasKey) != 1 ||
            payload.HasKey("overrides") && !payload.HasKey("preset") ||
            payload.HasKey("settings") && HasSelection))
            throw new InvalidDataException("Supply one baseline: preset, source_user or explicit settings. Select fields only for preset/source.");
        if (payload.HasKey("checks"))
        {
            Rules = Array("checks").Select(e => e.ValueKind == JsonValueKind.String && Checks.Contains(e.GetString())
                ? e.GetString()! : throw new InvalidDataException("Invalid validation check.")).Distinct().ToArray();
        }
        if (payload.HasKey("exclude_user_ids"))
            foreach (var e in Array("exclude_user_ids"))
                if (e.ValueKind == JsonValueKind.String && Guid.TryParse(e.GetString(), out var id) && id != Guid.Empty)
                    Exclusions.Add(id);
                else throw new InvalidDataException("exclude_user_ids requires nonempty GUIDs.");
        if (new[] { "role_id", "role_name", "all_users", "fetch_xml" }.Count(payload.HasKey) > 1)
            throw new InvalidDataException("Choose one target selector.");
        if (payload.HasKey("all_users") && !Flag("all_users")) throw new InvalidDataException("all_users must be explicitly true.");
        if (!ExtendedSelector && !payload.HasKey("targets") && !payload.HasKey("team_id") && !payload.HasKey("business_unit_id") &&
            AdvancedSelectors.Any(payload.HasKey)) throw new InvalidDataException("Exclusions require a selector.");
        if (Text("role_id") is string role && (!Guid.TryParse(role, out var roleId) || roleId == Guid.Empty))
            throw new InvalidDataException("Invalid role_id.");
        if ((payload.HasKey("role_scope") || payload.HasKey("role_membership")) && !payload.HasKey("role_id") && !payload.HasKey("role_name") ||
            Text("role_scope") is not (null or "exact" or "role_family") ||
            Text("role_membership") is not (null or "direct" or "team" or "effective"))
            throw new InvalidDataException("Invalid role scope or membership.");
        if (Text("fetch_xml") is string xml) Fetch = UserSettingsFetchXml.Parse(xml);
        if (Organization && !Preparing && !preview && operation is "bulk_set" or "bulk_copy" or "import" or "apply_preset" or "reset_regional")
            throw new InvalidDataException("Use prepare_batch and apply_batch for organization-wide writes.");
    }
}
