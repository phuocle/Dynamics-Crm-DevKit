#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    internal sealed record Preset(int SchemaVersion, string Kind, string Id, string Name, JsonElement Settings,
        [property: System.Text.Json.Serialization.JsonPropertyName("default_groups")] string[]? DefaultGroups = null, string? Description = null);
    private const string PresetKind = "user_settings_preset";
    private const string Prefix = "UserSettingPresets.";
    private static readonly System.Reflection.Assembly Assembly = typeof(UserSettingsWorkflow).Assembly;
    internal static readonly string[] Builtins = Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
        .Select(name => name[Prefix.Length..^5]).Order().ToArray();

    private string PresetPath(string id) => files.Checked(Path.Combine(files.Presets, UserSettingsFiles.CheckName(id) + ".json"));

    internal static Preset ReadPreset(string json, string id)
    {
        var preset = JsonSerializer.Deserialize<Preset>(json, UserSettingsFiles.Json);
        if (preset is not { SchemaVersion: 1, Kind: PresetKind } || preset.Id != id || string.IsNullOrWhiteSpace(preset.Name) ||
            preset.DefaultGroups is { Length: 0 } || preset.DefaultGroups?.Any(g => !UserSettingsSelection.GroupNames.Contains(g)) == true)
            throw new InvalidDataException($"Invalid preset '{id}'.");
        UserSettingsFiles.Values(preset.Settings);
        return preset;
    }

    internal static Preset Builtin(string id)
    {
        using var reader = new StreamReader(Assembly.GetManifestResourceStream(Prefix + id + ".json")
            ?? throw new InvalidDataException($"Missing preset '{id}'."));
        return ReadPreset(reader.ReadToEnd(), id);
    }

    private Preset LoadPreset(string id)
    {
        var builtin = Builtins.FirstOrDefault(k => string.Equals(id, k, StringComparison.OrdinalIgnoreCase));
        return builtin != null ? Builtin(builtin) : ReadPreset(files.Read(PresetPath(id)), id);
    }

    private CallToolResult ListPresets()
    {
        var filter = request.Text("filter") ?? "";
        files.Checked(Path.Combine(files.Presets, "index.json"));
        var custom = Directory.Exists(files.Presets)
            ? Directory.EnumerateFiles(files.Presets, "*.json").Select(p => Path.GetFileNameWithoutExtension(p)) : [];
        var data = Builtins.Concat(custom).Distinct(StringComparer.OrdinalIgnoreCase).Select(id =>
        {
            token.ThrowIfCancellationRequested();
            var p = LoadPreset(id);
            var type = Builtins.Contains(id, StringComparer.OrdinalIgnoreCase) ? "builtin" : "custom";
            var values = UserSettingsFiles.Values(p.Settings);
            return new { id, p.Name, type, localeId = values.GetValueOrDefault("locale_id"),
                defaultGroups = p.DefaultGroups, settingNames = values.Keys };
        }).Where(p => p.id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        return McpToolResults.Success($"Found {data.Length} user settings presets.", new
        {
            action = operation, total = data.Length, presets = data.Take(request.Payload.GetJsonElement("max_records")?.GetInt32() ?? 50)
                .Select(p => new { p.id, name = p.Name, p.type, p.localeId, p.defaultGroups, p.settingNames }).ToArray()
        });
    }

    private Dictionary<string, object?> PresetValues()
    {
        var preset = LoadPreset(request.Text("preset")!);
        var values = UserSettingsFiles.Values(preset.Settings);
        if (request.HasSelection) values = Select(values);
        else if (preset.DefaultGroups != null)
        {
            var p = McpPayload.From(new JsonObject { ["groups"] = JsonSerializer.SerializeToNode(preset.DefaultGroups) });
            Require(UserSettingsSelection.Select(p, out var names));
            values = values.Where(k => names.Contains(k.Key)).ToDictionary();
        }
        if (request.Payload.GetJsonElement("overrides") is { } fields && fields.TryGetProperty("time_zone", out _))
            values.Remove("time_zone");
        ResolvePortableZone(values);
        if (request.Payload.HasKey("overrides"))
        {
            var overrides = UserSettingsFiles.Values(request.Payload.GetJsonElement("overrides"), false);
            if (overrides.TryGetValue("date_format_string", out var date))
            {
                if (!overrides.ContainsKey("date_separator"))
                    overrides["date_separator"] = RegionalSettingValidation.DateSeparators.Single(((string)date!).Contains);
                if (!overrides.ContainsKey("date_format_code"))
                    overrides["date_format_code"] = RegionalSettingValidation.DateFormatCodeForPattern((string)date!);
            }
            foreach (var pair in overrides) values[pair.Key] = pair.Value;
        }
        if (values.Count == 0) throw new InvalidDataException("No settings match the preset selection.");
        return values;
    }

    private async Task<CallToolResult> ChangePreset()
    {
        var id = request.Text("preset")!;
        if (Builtins.Contains(id, StringComparer.OrdinalIgnoreCase)) return McpToolResults.Error("Built-in presets are read-only.");
        var path = PresetPath(id);
        var delete = operation == "delete_preset";
        var exists = File.Exists(path);
        if (delete && !exists) return McpToolResults.Error("Custom preset not found.");
        if (exists && !delete && !request.Flag("overwrite")) return McpToolResults.Error("Preset exists. Supply overwrite=true to replace it.");
        Preset? preset = null;
        if (!delete)
        {
            var values = request.Legacy?.Values ?? SourceValues(Resolve(request.Text("source_user") ?? who.UserId.ToString()));
            var fields = Portable(values);
            preset = new(1, PresetKind, id, id, JsonSerializer.SerializeToElement(fields));
        }
        if (Dry) return McpToolResults.DryRun($"Would {operation} '{id}'.", new { action = operation, status = "not_executed", path });
        string? backupPath = null;
        if (exists)
        {
            var original = files.Read(path);
            if (await Confirm($"User setting preset '{id}' at {path}.", 1).ConfigureAwait(false) is { } cancelled) return cancelled;
            if (original != files.Read(path)) return McpToolResults.Error("Preset changed during confirmation.");
            backupPath = files.Checked(Path.Combine(files.Presets, "backups", $"{id}-{Guid.NewGuid():N}.json"));
            Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
            File.Copy(path, backupPath);
        }
        token.ThrowIfCancellationRequested();
        if (delete) File.Delete(path);
        else files.Write(path, preset!, exists);
        return McpToolResults.Success($"Preset '{id}' {(delete ? "deleted" : "saved")}.",
            new { action = operation, status = delete ? "deleted" : "saved", path, backupPath });
    }
}
