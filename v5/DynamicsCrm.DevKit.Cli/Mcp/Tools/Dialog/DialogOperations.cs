using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;

internal static class DialogOperations
{
    // Promotion requires a separately recorded sandbox/client proof. Never bind these to request or environment values.
    internal static bool CreateVerified => false;
    internal static bool EditVerified => false;
    internal const string Guide = "docs://instructions_for_dialogxml";

    internal static Task<CallToolResult> InvokeAsync(IMcpConnectionResolver connections, string? action, string? entity,
        string? id, string? name, string? solution, JsonObject? payload, string? env, CancellationToken ct, Func<Task<string>> resolveWorkspace)
    {
        static Task<CallToolResult> Reject(string message) => Task.FromResult(McpToolResults.Error(message, Guide));
        action = action?.Trim().ToLowerInvariant();
        if ((action is "create" or "publish" && !CreateVerified) || (action is "update" or "undo" && !EditVerified))
            return Reject("D8_RELEASE_GATE: Dialog writes await sandbox and client verification. Use validate.");
        string[] keys = action switch
        {
            "update" => ["spec", "expected_version", "publish"],
            "undo" => ["backup_path", "expected_version", "publish"],
            "create" => ["spec", "publish"],
            "publish" => ["expected_version", "expected_digest"],
            "validate" => ["spec", "include_formxml", "expected_version"],
            "list" => ["include_managed", "max_records", "continuation_token"],
            "detail" => ["include_spec", "include_formxml"],
            _ => []
        };
        if (keys.Length == 0) return Reject("Dialog requires an explicit action: list, detail or validate.");
        if (entity != null) return Reject("Omit entity_name for dialogs.");
        var p = McpPayload.From(payload);
        if (p.ValidateAllowedKeys(keys, "manage_ui(dialog)", Guide) is { } error) return Task.FromResult(error);
        foreach (string key in keys.Where(p.HasKey))
        {
            if (p.HasDuplicateKey(key)) return Reject($"Duplicate payload.{key}.");
            p.TryGetNode(key, out var value);
            var valid = key switch
            {
                "spec" => value is JsonObject,
                "expected_version" or "expected_digest" or "backup_path" => value is JsonValue version && version.TryGetValue<string>(out var v) && !string.IsNullOrWhiteSpace(v),
                "max_records" => value is JsonValue n && n.TryGetValue<int>(out var count) && count is >= 1 and <= 200,
                "continuation_token" => value is JsonValue s && s.TryGetValue<string>(out var text) && Guid.TryParseExact(text, "N", out _),
                _ => value is JsonValue flag && flag.TryGetValue<bool>(out _)
            };
            if (!valid) return Reject($"Invalid payload.{key}.");
        }

        if (id != null && (!Guid.TryParse(id, out var guid) || guid == Guid.Empty)) return Reject("Expected nonempty dialog GUID.");
        if (name != null && string.IsNullOrWhiteSpace(name) || solution != null && string.IsNullOrWhiteSpace(solution))
            return Reject("Empty selector.");
        if (action == "list" && id != null || action == "detail" && ((id == null) == (name == null) || solution != null))
            return Reject("List takes optional name and solution_name. Detail takes exactly one id or name.");
        if (action == "create" && (name == null || solution == null || id != null || !p.HasKey("spec")))
            return Reject("Create requires name, solution_name and spec. Omit id.");
        if (action == "publish" && (name != null || solution != null || id == null || !p.HasKey("expected_version") || !p.HasKey("expected_digest")))
            return Reject("Publish requires id, expected_version and expected_digest.");
        if (action == "update" && (name == null || solution == null || id == null || !p.HasKey("spec") || !p.HasKey("expected_version")))
            return Reject("Update requires id, name, solution_name, spec and expected_version.");
        if (action == "undo" && (name != null || solution != null || id == null || !p.HasKey("backup_path") || !p.HasKey("expected_version")))
            return Reject("Undo requires id, backup_path and expected_version.");
        if (action == "validate" && (name == null || solution == null || !p.HasKey("spec") || (id != null) != p.HasKey("expected_version")))
            return Reject("Validate requires name, solution_name, spec and, for replacement, id with expected_version.");
        return McpToolInvocation.InvokeAsync(connections, env, connection =>
        {
            async Task<CallToolResult> EditAsync()
            {
                var root = await resolveWorkspace().ConfigureAwait(false);
                var writer = new DialogWriter(connection, ct);
                var version = p.GetString("expected_version");
                bool publish = p.GetBool("publish", true);
                if (action == "undo") return writer.Undo(Guid.Parse(id!), version, p.GetString("backup_path"), null, publish, root);
                p.TryGetNode("spec", out var input);
                try { return writer.Update(Guid.Parse(id!), version, input!.AsObject(), name!.Trim(), solution!.Trim(), publish, root); }
                catch (DialogException ex) { return McpToolResults.Error(ex.Message, Guide, ex.Issue); }
            }
            if (action is "update" or "undo") return EditAsync();
            var records = new DialogRecords(connection, ct);
            if (action == "create" || action == "publish")
            {
                var writer = new DialogWriter(connection, ct);
                try
                {
                    if (action == "publish") return Task.FromResult(writer.Publish(Guid.Parse(id!), p.GetString("expected_version"), p.GetString("expected_digest")));
                    p.TryGetNode("spec", out var node);
                    return Task.FromResult(writer.Create(node!.AsObject(), name!.Trim(), solution!.Trim(), p.GetBool("publish", true)));
                }
                catch (DialogException ex) { return Task.FromResult(McpToolResults.Error(ex.Message, Guide, ex.Issue)); }
            }
            if (action == "validate")
            {
                p.TryGetNode("spec", out var json);
                return Task.FromResult(new DialogPlan(connection, ct).Preview(json!.AsObject(), name!.Trim(), solution!.Trim(),
                    id == null ? null : Guid.Parse(id), p.GetNullableString("expected_version"), p.GetBool("include_formxml", false)));
            }
            return Task.FromResult(action == "list"
                ? records.List(name?.Trim(), solution?.Trim(), p.GetBool("include_managed", true), p.GetInt("max_records", 50), p.GetNullableString("continuation_token"))
                : records.Detail(id == null ? null : Guid.Parse(id), name?.Trim(), p.GetBool("include_formxml", false), p.GetBool("include_spec", true)));
        }, ct);
    }
}
