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
    internal const string Guide = "docs://instructions_for_dialogxml";

    internal static Task<CallToolResult> InvokeAsync(IMcpConnectionResolver connections, string? action, string? entity,
        string? id, string? name, string? solution, JsonObject? payload, string? env, CancellationToken ct,
        Func<Task<string>> resolveWorkspace,
        Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser = null)
    {
        static Task<CallToolResult> Reject(string message) => Task.FromResult(McpToolResults.Error(message, Guide));
        action = action?.Trim().ToLowerInvariant();
        if (action == "set_state")
            return Task.FromResult(McpToolResults.Error(
                "Dialog activation state cannot be changed with set_state. Dataverse formactivationstate is supported only for Main forms (type=2), not dialogs (type=8).",
                Guide,
                new { action = "set_state", status = "blocked_unsupported_action", formType = DialogRecords.Type, executed = false }));

        string[] keys = action switch
        {
            "update" => ["spec", "expected_version", "publish", "object_type_code"],
            "undo" => ["backup_path", "expected_version", "publish"],
            "create" => ["spec", "publish", "object_type_code"],
            "publish" => ["expected_version", "expected_digest"],
            "validate" => ["spec", "include_formxml", "expected_version", "object_type_code"],
            "list" => ["include_managed", "max_records", "continuation_token"],
            "detail" => ["include_spec", "include_formxml"],
            "copy" => ["new_name", "description", "publish"],
            "delete" => ["publish"],
            _ => []
        };
        if (keys.Length == 0) return Reject("Dialog requires an explicit action: list, detail, validate, create, publish, update, copy, delete or undo.");
        if (!string.IsNullOrWhiteSpace(entity) && !string.Equals(entity.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(McpToolResults.Error(
                $"Entity-bound dialogs (entity_name='{entity.Trim()}') are blocked. Dialogs (type=8) only support global scope (objecttypecode='none'); omit entity_name or pass 'none'.",
                Guide,
                new { action, status = "blocked_entity_bound", formType = DialogRecords.Type, entityName = entity.Trim(), objectTypeCode = "none", executed = false }));

        var p = McpPayload.From(payload);
        if (p.HasKey("object_type_code"))
        {
            p.TryGetNode("object_type_code", out var otcNode);
            var otc = otcNode is JsonValue otcVal && otcVal.TryGetValue<string>(out var otcText)
                ? otcText?.Trim()
                : otcNode?.ToJsonString();
            if (!string.IsNullOrWhiteSpace(otc) && !string.Equals(otc, "none", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(McpToolResults.Error(
                    $"Entity-bound dialogs (object_type_code='{otc}') are blocked. Dialogs (type=8) only support global scope (objecttypecode='none').",
                    Guide,
                    new { action, status = "blocked_entity_bound", formType = DialogRecords.Type, objectTypeCode = otc, executed = false }));
        }

        if (p.ValidateAllowedKeys(keys, "manage_ui(dialog)", Guide) is { } error) return Task.FromResult(error);
        foreach (string key in keys.Where(p.HasKey))
        {
            if (p.HasDuplicateKey(key)) return Reject($"Duplicate payload.{key}.");
            p.TryGetNode(key, out var value);
            var valid = key switch
            {
                "spec" => value is JsonObject,
                "expected_version" or "expected_digest" or "backup_path" or "new_name" => value is JsonValue version && version.TryGetValue<string>(out var v) && !string.IsNullOrWhiteSpace(v),
                "description" or "object_type_code" => value is JsonValue str && str.TryGetValue<string>(out _),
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
        if (action == "undo" && (name != null || solution != null || id == null || !p.HasKey("backup_path")))
            return Reject("Undo requires id and backup_path (plus expected_version for update undo).");
        if (action == "validate" && (name == null || solution == null || !p.HasKey("spec") || (id != null) != p.HasKey("expected_version")))
            return Reject("Validate requires name, solution_name, spec and, for replacement, id with expected_version.");
        if (action == "delete" && (id == null || name != null || solution != null))
            return Reject("Delete requires id only. Omit name and solution_name.");

        string? copyNewName = null;
        if (action == "copy")
        {
            var payloadNewName = p.GetNullableString("new_name")?.Trim();
            var topName = name?.Trim();
            if (!string.IsNullOrWhiteSpace(payloadNewName) && !string.IsNullOrWhiteSpace(topName) &&
                !string.Equals(payloadNewName, topName, StringComparison.Ordinal))
                return Reject("Specify either name or payload.new_name for dialog copy, not conflicting values.");
            copyNewName = !string.IsNullOrWhiteSpace(payloadNewName) ? payloadNewName : topName;
            if (id == null || string.IsNullOrWhiteSpace(copyNewName))
                return Reject("Copy requires id and a non-empty destination name (name or payload.new_name).");
        }

        return McpToolInvocation.InvokeAsync(connections, env, connection =>
        {
            async Task<CallToolResult> EditAsync()
            {
                var root = await resolveWorkspace().ConfigureAwait(false);
                var writer = new DialogWriter(connection, ct);
                var version = p.GetNullableString("expected_version");
                bool publish = p.GetBool("publish", true);
                if (action == "undo") return writer.Undo(Guid.Parse(id!), version, p.GetString("backup_path"), null, publish, root);
                p.TryGetNode("spec", out var input);
                try { return writer.Update(Guid.Parse(id!), version!, input!.AsObject(), name!.Trim(), solution!.Trim(), publish, root); }
                catch (DialogException ex) { return McpToolResults.Error(ex.Message, Guide, ex.Issue); }
            }
            if (action is "update" or "undo") return EditAsync();
            if (action == "delete")
                return DialogDelete.RunAsync(connection, Guid.Parse(id!), p.GetBool("publish", true), resolveWorkspace, ct, askUser);
            if (action == "copy")
                return Task.FromResult(DialogCopy.Run(connection, Guid.Parse(id!), copyNewName!, p.GetNullableString("description"), solution?.Trim(), p.GetBool("publish", true), ct));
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
