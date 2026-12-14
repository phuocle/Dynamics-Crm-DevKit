#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed record UserSettingsBackup(Guid UserId, string Path,
    Dictionary<string, object?> Previous, Dictionary<string, object?> Requested)
{
    internal static CallToolResult? Load(string path, string workspace, string? host, Guid organizationId,
        out UserSettingsBackup? backup, string? batchAction = null)
    {
        backup = null;
        if (string.IsNullOrWhiteSpace(host) || organizationId == Guid.Empty)
            return McpToolResults.Error("Cannot verify the environment host and organization for user_setting undo.");

        var (loaded, error) = McpUndoPipeline.LoadEnvelope(path, workspace, "user_setting", host, batchAction == null ? ["set", "copy", "apply_preset", "import", "reset_regional"] : [batchAction], ".json");
        if (error != null) return error;
        var envelope = loaded!.Envelope;
        var data = envelope.Data;
        if (envelope.Tool != "manage_admin" || !envelope.UndoSupported ||
            !Guid.TryParse(envelope.ObjectId, out var id) || id == Guid.Empty ||
            McpUndoPipeline.GetGuid(data, "userId") != id || McpUndoPipeline.GetGuid(data, "organizationId") != organizationId)
            return McpToolResults.Error("Invalid user_setting backup identity, tool, undo flag or organization.");

        if (!ReadValues(data, "previousValues", out var previous) ||
            !ReadValues(data, "requestedValues", out var requested) ||
            previous.Count != requested.Count || !previous.Keys.All(requested.ContainsKey))
            return McpToolResults.Error("Invalid user_setting backup. Expected matching, typed previousValues and requestedValues.");
        if (!string.Equals(envelope.Action.Trim(), "set", StringComparison.OrdinalIgnoreCase) &&
            previous.Keys.Except(UserSettingsSelection.Keys).Any())
            return McpToolResults.Error("Invalid user_setting copy backup. Only copyable settings may be restored.");
        backup = new(id, loaded.ResolvedPath, previous, requested);
        return null;
    }

    internal static bool CanRestore(UserSettingsChangePlan plan) =>
        ReadValues(JsonSerializer.SerializeToElement(new { previousValues = plan.Previous }), "previousValues", out _);

    private static bool ReadValues(JsonElement data, string name, out Dictionary<string, object?> values)
    {
        values = new();
        if (!data.TryGetProperty(name, out var fields) || fields.ValueKind != JsonValueKind.Object) return false;
        foreach (var field in fields.EnumerateObject())
        {
            if (!UserSettingsInput.Columns.ContainsKey(field.Name)) return false;
            // Previous values may be null or a legacy format outside the curated set choices.
            object? value = field.Value.ValueKind switch
            {
                JsonValueKind.Null when name == "previousValues" => null,
                JsonValueKind.String when name == "previousValues" && field.Name is
                    "date_format_string" or "date_separator" or "time_format_string" or "time_separator" => field.Value.GetString(),
                JsonValueKind.String when name == "previousValues" && field.Name is "number_separator" or "decimal_symbol"
                    && field.Value.GetString() is { Length: 1 } symbol && !char.IsControl(symbol[0]) => symbol,
                _ => UserSettingsInput.ReadValue(field.Name, field.Value)
            };
            if ((value == null && field.Value.ValueKind != JsonValueKind.Null) ||
                (value == null && name != "previousValues") ||
                (field.Name is "time_zone" or "transaction_currency_id" && value is string) ||
                !values.TryAdd(field.Name, value)) return false;
        }
        return values.Count > 0;
    }
}
