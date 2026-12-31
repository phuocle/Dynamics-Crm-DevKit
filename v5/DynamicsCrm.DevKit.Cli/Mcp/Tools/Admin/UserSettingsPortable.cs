#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow
{
    private sealed record Profile(string Key, JsonElement Settings, string? Email = null);
    private sealed record ExportFile(int SchemaVersion, string Kind, DateTimeOffset ExportedAtUtc, string Tool, string Resource, Profile[] Profiles);
    private const string ExportKind = "user_settings_export";

    private Dictionary<string, object?> Select(Dictionary<string, object?> values) => !request.HasSelection ? values :
        values.Where(p => request.Names.Contains(p.Key)).ToDictionary();

    private void ResolvePortableZone(Dictionary<string, object?> values)
    {
        if (!values.TryGetValue("time_zone", out var zone)) return;
        Require(zones.Resolve(zone!, out var code));
        if (!string.Equals(zones.StandardName(code), zone as string, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Portable files require the exact active time zone standard name.");
        values["time_zone"] = code;
    }

    private Dictionary<string, object?> Portable(Dictionary<string, object?> input)
    {
        var result = new Dictionary<string, object?>(input);
        if (input.TryGetValue("time_zone", out var zone))
        {
            Require(zones.Resolve(zone!, out var code));
            result["time_zone"] = zones.StandardName(code) ?? throw new InvalidDataException("Missing timezone standard name.");
        }
        if (input.TryGetValue("transaction_currency_id", out var currency))
        {
            Require(UserSettingsValues.ResolveCurrency(orgService, result));
            var id = (Guid)result["transaction_currency_id"]!;
            var row = orgService.Retrieve("transactioncurrency", id, new ColumnSet("isocurrencycode"));
            var iso = row?.GetAttributeValue<string>("isocurrencycode")?.Trim().ToUpperInvariant();
            if (row?.Id != id || iso?.Length != 3 || !iso.All(char.IsAsciiLetter))
                throw new InvalidDataException($"Could not resolve ISO currency for '{currency}'.");
            result["transaction_currency_id"] = iso;
        }
        return UserSettingsFiles.Values(JsonSerializer.SerializeToElement(result));
    }

    private async Task<CallToolResult> Export()
    {
        var includeIdentity = request.Flag("include_identity");
        var users = Targets().Select(t => t.User!).ToArray();
        if (users.Length == 0) return McpToolResults.Error("No users to export.");
        var path = files.Checked(request.Text("output_path") ?? Path.Combine(files.Resource, "exports",
            $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}-user-settings.json"));
        if (File.Exists(path)) return McpToolResults.Error("Export file already exists. Choose a new output_path.");
        var profiles = users.Select((user, i) =>
        {
            token.ThrowIfCancellationRequested();
            return new Profile($"user-{i + 1:D3}", JsonSerializer.SerializeToElement(Portable(SourceValues(user))),
                includeIdentity ? user.GetAttributeValue<string>("internalemailaddress") : null);
        }).ToArray();
        if (Dry) return McpToolResults.DryRun($"Would export {profiles.Length} profiles.",
            new { action = operation, status = "not_executed", path });
        if (includeIdentity && request.Bulk &&
            await Confirm($"Include email addresses for {users.Length} users in {path}.", users.Length).ConfigureAwait(false) is { } cancelled)
            return cancelled;
        token.ThrowIfCancellationRequested();
        files.Write(path, new ExportFile(1, ExportKind, DateTimeOffset.UtcNow, "manage_admin", "user_setting", profiles));
        return McpToolResults.Success($"Exported {profiles.Length} user settings profiles.",
            new { action = operation, status = "exported", filePath = path, total = profiles.Length, includeIdentity,
                profiles = profiles.Take(20).Select(p => p.Key).ToArray() });
    }

    private Dictionary<string, Dictionary<string, object?>> Import()
    {
        var file = JsonSerializer.Deserialize<ExportFile>(files.Read(request.Text("file_path")!), UserSettingsFiles.Json);
        if (file is not { SchemaVersion: 1, Kind: ExportKind, Tool: "manage_admin", Resource: "user_setting",
            Profiles.Length: >= 1 and <= 100 } || file.ExportedAtUtc == default)
            throw new InvalidDataException("Expected a portable user_settings_export v1 file with 1-100 profiles.");
        var profiles = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        foreach (var profile in file.Profiles)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.Key) ||
                !profiles.TryAdd(profile.Key, Select(UserSettingsFiles.Values(profile.Settings))))
                throw new InvalidDataException("Expected unique nonempty profile keys.");
        }
        var selected = request.Mapping.Count != 0 ? request.Mapping.Select(m => m.Profile).Distinct().ToArray() :
            [request.Text("profile") ?? (profiles.Count == 1 ? profiles.Keys.Single() :
                throw new InvalidDataException("Choose a profile or supply user_mapping."))];
        foreach (var key in selected)
        {
            if (!profiles.TryGetValue(key, out var values) || values.Count == 0)
                throw new InvalidDataException($"Missing or empty profile selection '{key}'.");
            ResolvePortableZone(values);
            Require(UserSettingsValues.ResolveCurrency(orgService, values));
        }
        return selected.ToDictionary(key => key, key => profiles[key]);
    }
}
