#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.Services.Ai
{
    public enum AiClientKind
    {
        Antigravity,
        Codex,
        Claude,
        ZCode,
        Copilot
    }

    public enum ConfigMergeOutcome
    {
        Created,
        Merged,
        Updated,
        Skipped
    }

    /// <summary>
    /// Single source of truth for DevKit MCP client config schemas, server keys,
    /// instance names, timeouts, and safe JSON/TOML merging. Shared between
    /// <c>devkit mcp --setup-guide</c> and <c>devkit ai init</c>.
    /// </summary>
    internal static class McpClientConfigBuilder
    {
        internal const string ServerKey = "dynamicscrm-devkit";
        internal const string CommandName = "devkit";
        internal const int StartupTimeoutSec = 20;
        internal const int ToolTimeoutSec = 600;
        internal const int TimeoutMs = 600000;

        internal const string AntigravityInstanceName = "devkit-antigravity";
        internal const string CodexInstanceName = "devkit-codex";
        internal const string ClaudeInstanceName = "devkit-claude";
        internal const string ZCodeInstanceName = "devkit-zcode";
        internal const string CopilotInstanceName = "devkit-copilot";

        internal static readonly IReadOnlyList<string> AntigravitySuggestedPrompts =
        [
            "Inspect configured Dataverse environments and verify my connection",
            "List available DevKit workflow playbooks and recommend one for my task",
            "Run a pre-release audit on a Dataverse solution"
        ];

        private static readonly JsonDocumentOptions LenientJsonReadOptions = new()
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        private static readonly JsonSerializerOptions IndentedJsonOptions = new()
        {
            WriteIndented = true
        };

        private static readonly JsonSerializerOptions CompactJsonOptions = new()
        {
            WriteIndented = false
        };

        internal static string GetInstanceName(AiClientKind client) => client switch
        {
            AiClientKind.Antigravity => AntigravityInstanceName,
            AiClientKind.Codex => CodexInstanceName,
            AiClientKind.Claude => ClaudeInstanceName,
            AiClientKind.ZCode => ZCodeInstanceName,
            AiClientKind.Copilot => CopilotInstanceName,
            _ => throw new ArgumentOutOfRangeException(nameof(client), client, null)
        };

        internal static string[] BuildArgs(string instanceName, string? envAlias = null) =>
            string.IsNullOrWhiteSpace(envAlias)
                ? ["mcp", instanceName]
                : ["mcp", instanceName, "--env", envAlias.Trim()];

        internal static JsonArray BuildArgsArray(string instanceName, string? envAlias = null)
        {
            var arr = new JsonArray();
            foreach (var arg in BuildArgs(instanceName, envAlias))
                arr.Add(arg);
            return arr;
        }

        internal static JsonObject BuildAntigravityServerEntry(string? envAlias = null) => new()
        {
            ["command"] = CommandName,
            ["args"] = BuildArgsArray(AntigravityInstanceName, envAlias),
            ["timeoutSeconds"] = ToolTimeoutSec,
            ["tools"] = new JsonObject
            {
                ["get_context"] = new JsonObject
                {
                    ["eager"] = true
                }
            }
        };

        internal static JsonObject BuildClaudeServerEntry(string? envAlias = null) => new()
        {
            ["command"] = CommandName,
            ["args"] = BuildArgsArray(ClaudeInstanceName, envAlias),
            ["timeout"] = TimeoutMs
        };

        internal static JsonObject BuildCopilotServerEntry(string? envAlias = null) => new()
        {
            ["type"] = "stdio",
            ["command"] = CommandName,
            ["args"] = BuildArgsArray(CopilotInstanceName, envAlias)
        };

        internal static JsonObject BuildZCodeServerEntry(string? envAlias = null) => new()
        {
            ["type"] = "stdio",
            ["command"] = CommandName,
            ["args"] = BuildArgsArray(ZCodeInstanceName, envAlias),
            ["timeoutMs"] = TimeoutMs
        };

        internal static JsonObject BuildAntigravityConfigDocument(string? envAlias = null) => new()
        {
            ["mcpServers"] = new JsonObject
            {
                [ServerKey] = BuildAntigravityServerEntry(envAlias)
            }
        };

        internal static JsonObject BuildClaudeConfigDocument(string? envAlias = null) => new()
        {
            ["mcpServers"] = new JsonObject
            {
                [ServerKey] = BuildClaudeServerEntry(envAlias)
            }
        };

        internal static JsonObject BuildCopilotConfigDocument(string? envAlias = null) => new()
        {
            ["servers"] = new JsonObject
            {
                [ServerKey] = BuildCopilotServerEntry(envAlias)
            }
        };

        internal static JsonObject BuildZCodeConfigDocument(string? envAlias = null) => new()
        {
            ["mcp"] = new JsonObject
            {
                ["servers"] = new JsonObject
                {
                    [ServerKey] = BuildZCodeServerEntry(envAlias)
                }
            }
        };

        internal static JsonObject BuildAntigravityPluginJson(string version)
        {
            var prompts = new JsonArray();
            foreach (var p in AntigravitySuggestedPrompts)
                prompts.Add(p);

            return new JsonObject
            {
                ["name"] = "devkit",
                ["version"] = string.IsNullOrWhiteSpace(version) ? "1.0.0" : version,
                ["description"] = "DynamicsCrm.DevKit MCP server, rules, and skills for Dataverse development.",
                ["suggestedPrompts"] = prompts
            };
        }

        internal static string BuildCodexTomlSection(string? envAlias = null, string serverKey = ServerKey, string? instanceName = null)
        {
            var resolvedInstance = string.IsNullOrWhiteSpace(instanceName) ? CodexInstanceName : instanceName.Trim();
            var args = BuildArgs(resolvedInstance, envAlias);
            var formattedArgs = string.Join(", ", args.Select(a => $"\"{EscapeTomlString(a)}\""));

            var sb = new StringBuilder();
            sb.AppendLine($"[mcp_servers.{serverKey}]");
            sb.AppendLine($"command = \"{CommandName}\"");
            sb.AppendLine($"args = [{formattedArgs}]");
            sb.AppendLine($"startup_timeout_sec = {StartupTimeoutSec}");
            sb.Append($"tool_timeout_sec = {ToolTimeoutSec}");
            return sb.ToString();
        }

        internal static string SerializeCompact(JsonNode node) => node.ToJsonString(CompactJsonOptions);

        internal static string SerializeIndented(JsonNode node) => node.ToJsonString(IndentedJsonOptions) + Environment.NewLine;

        internal static string BuildEnvExampleSample() =>
            """
            # Group default, alias org-a
            DEVKIT_AUTH_TYPE=FromPac
            DEVKIT_PAC_PROFILE=PAC_PROFILE_NAME
            DEVKIT_ALIAS=org-a

            # Group 1, alias org-b
            DEVKIT_1_AUTH_TYPE=ClientSecret
            DEVKIT_1_URL=https://org-b.crm.dynamics.com
            DEVKIT_1_CLIENT_ID=APP_ID
            DEVKIT_1_CLIENT_SECRET=APP_SECRET
            DEVKIT_1_ALIAS=org-b
            DEVKIT_1_DRY_RUN=true
            """;

        /// <summary>
        /// Safely merges or creates a JSON MCP client config, touching ONLY the target
        /// <paramref name="serverKey"/> under <paramref name="rootKey"/> (and optional
        /// <paramref name="nestedKey"/>) while preserving all other servers and settings.
        /// </summary>
        internal static string MergeJsonMcpConfig(
            string? existingJson,
            string rootKey,
            string? nestedKey,
            string serverKey,
            JsonObject serverEntry,
            bool overwriteExisting,
            out ConfigMergeOutcome outcome)
        {
            var fileExisted = existingJson != null;
            JsonObject root;

            if (!fileExisted || string.IsNullOrWhiteSpace(existingJson))
            {
                root = new JsonObject();
            }
            else
            {
                var parsed = JsonNode.Parse(existingJson, documentOptions: LenientJsonReadOptions);
                root = parsed as JsonObject
                    ?? throw new InvalidOperationException("Existing JSON config root must be a JSON object.");
            }

            JsonObject container;
            if (string.IsNullOrEmpty(nestedKey))
            {
                container = EnsureObject(root, rootKey);
            }
            else
            {
                var parent = EnsureObject(root, rootKey);
                container = EnsureObject(parent, nestedKey);
            }

            var hasExistingServer = container.TryGetPropertyValue(serverKey, out var existingEntry) && existingEntry != null;
            if (hasExistingServer && !overwriteExisting)
            {
                outcome = ConfigMergeOutcome.Skipped;
                return existingJson!;
            }

            if (hasExistingServer && JsonNode.DeepEquals(existingEntry, serverEntry))
            {
                outcome = ConfigMergeOutcome.Skipped;
                return existingJson!;
            }

            container[serverKey] = serverEntry.DeepClone();
            outcome = !fileExisted
                ? ConfigMergeOutcome.Created
                : (hasExistingServer ? ConfigMergeOutcome.Updated : ConfigMergeOutcome.Merged);

            return SerializeIndented(root);
        }

        /// <summary>
        /// Safely merges or creates Antigravity <c>plugin.json</c>, preserving user fields
        /// and only populating/updating <c>suggestedPrompts</c> when missing or overwriting.
        /// </summary>
        internal static string MergeAntigravityPluginJson(
            string? existingJson,
            string version,
            bool overwriteExisting,
            out ConfigMergeOutcome outcome)
        {
            var defaultDoc = BuildAntigravityPluginJson(version);
            if (existingJson == null || string.IsNullOrWhiteSpace(existingJson))
            {
                outcome = ConfigMergeOutcome.Created;
                return SerializeIndented(defaultDoc);
            }

            var parsed = JsonNode.Parse(existingJson, documentOptions: LenientJsonReadOptions);
            var root = parsed as JsonObject
                ?? throw new InvalidOperationException("Existing plugin.json root must be a JSON object.");

            var hasPrompts = root.TryGetPropertyValue("suggestedPrompts", out var existingPrompts) && existingPrompts != null;
            if (hasPrompts && !overwriteExisting)
            {
                outcome = ConfigMergeOutcome.Skipped;
                return existingJson;
            }

            var defaultPrompts = defaultDoc["suggestedPrompts"]!;
            if (hasPrompts && JsonNode.DeepEquals(existingPrompts, defaultPrompts))
            {
                outcome = ConfigMergeOutcome.Skipped;
                return existingJson;
            }

            if (!root.ContainsKey("name")) root["name"] = defaultDoc["name"]!.DeepClone();
            if (!root.ContainsKey("version")) root["version"] = defaultDoc["version"]!.DeepClone();
            if (!root.ContainsKey("description")) root["description"] = defaultDoc["description"]!.DeepClone();
            root["suggestedPrompts"] = defaultPrompts.DeepClone();

            outcome = hasPrompts ? ConfigMergeOutcome.Updated : ConfigMergeOutcome.Merged;
            return SerializeIndented(root);
        }

        /// <summary>
        /// Safely merges or creates <c>.codex/config.toml</c>, preserving all existing
        /// sections, comments, and keys while upserting ONLY <c>[mcp_servers.&lt;serverKey&gt;]</c>.
        /// </summary>
        internal static string MergeCodexTomlConfig(
            string? existingToml,
            string serverKey,
            string sectionText,
            bool overwriteExisting,
            out ConfigMergeOutcome outcome)
        {
            var normalizedSection = NormalizeNewlines(sectionText).TrimEnd('\n');
            if (existingToml == null || string.IsNullOrWhiteSpace(existingToml))
            {
                outcome = ConfigMergeOutcome.Created;
                return normalizedSection.Replace("\n", Environment.NewLine) + Environment.NewLine;
            }

            var newline = existingToml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var normalizedExisting = NormalizeNewlines(existingToml);
            var lines = normalizedExisting.Split('\n').ToList();

            var startIdx = -1;
            var endIdx = lines.Count;
            for (var i = 0; i < lines.Count; i++)
            {
                var trimmed = lines[i].Trim();
                if (IsTargetTomlSectionHeader(trimmed, serverKey))
                {
                    startIdx = i;
                    endIdx = lines.Count;
                    for (var j = i + 1; j < lines.Count; j++)
                    {
                        var nextTrimmed = lines[j].Trim();
                        if (IsAnyTomlSectionHeader(nextTrimmed) && !IsTargetTomlSectionOrSubtable(nextTrimmed, serverKey))
                        {
                            endIdx = j;
                            break;
                        }
                    }
                    break;
                }
            }

            if (startIdx >= 0)
            {
                if (!overwriteExisting)
                {
                    outcome = ConfigMergeOutcome.Skipped;
                    return existingToml;
                }

                // Preserve trailing blank lines that separate this section from the following section.
                var contentEndIdx = endIdx;
                while (contentEndIdx > startIdx && string.IsNullOrWhiteSpace(lines[contentEndIdx - 1]))
                    contentEndIdx--;

                var existingBlock = string.Join("\n", lines.Skip(startIdx).Take(contentEndIdx - startIdx)).TrimEnd();
                if (string.Equals(existingBlock, normalizedSection, StringComparison.Ordinal))
                {
                    outcome = ConfigMergeOutcome.Skipped;
                    return existingToml;
                }

                var sectionLines = normalizedSection.Split('\n');
                lines.RemoveRange(startIdx, contentEndIdx - startIdx);
                lines.InsertRange(startIdx, sectionLines);

                outcome = ConfigMergeOutcome.Updated;
                var updated = string.Join(newline, lines);
                return updated.EndsWith(newline, StringComparison.Ordinal) ? updated : updated + newline;
            }

            // Append new section cleanly with a blank line separator
            var trimmedExisting = normalizedExisting.TrimEnd('\n');
            var merged = trimmedExisting + "\n\n" + normalizedSection + "\n";
            outcome = ConfigMergeOutcome.Merged;
            return merged.Replace("\n", newline);
        }

        private static JsonObject EnsureObject(JsonObject parent, string key)
        {
            if (parent.TryGetPropertyValue(key, out var existing) && existing is JsonObject obj)
                return obj;
            var created = new JsonObject();
            parent[key] = created;
            return created;
        }

        private static bool IsAnyTomlSectionHeader(string trimmedLine)
        {
            if (trimmedLine.Length < 3 || trimmedLine[0] != '[') return false;
            var commentIdx = trimmedLine.IndexOf('#');
            var headerPart = commentIdx >= 0 ? trimmedLine[..commentIdx].TrimEnd() : trimmedLine;
            return headerPart.EndsWith(']');
        }

        private static bool IsTargetTomlSectionHeader(string trimmedLine, string serverKey)
        {
            if (!IsAnyTomlSectionHeader(trimmedLine)) return false;
            var header = ExtractTomlTableName(trimmedLine);
            return string.Equals(header, $"mcp_servers.{serverKey}", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(header, $"mcp_servers.\"{serverKey}\"", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(header, $"mcp_servers.'{serverKey}'", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsTargetTomlSectionOrSubtable(string trimmedLine, string serverKey)
        {
            if (IsTargetTomlSectionHeader(trimmedLine, serverKey)) return true;
            if (!IsAnyTomlSectionHeader(trimmedLine)) return false;
            var header = ExtractTomlTableName(trimmedLine);
            return header.StartsWith($"mcp_servers.{serverKey}.", StringComparison.OrdinalIgnoreCase) ||
                   header.StartsWith($"mcp_servers.\"{serverKey}\".", StringComparison.OrdinalIgnoreCase) ||
                   header.StartsWith($"mcp_servers.'{serverKey}'.", StringComparison.OrdinalIgnoreCase);
        }

        private static string ExtractTomlTableName(string trimmedLine)
        {
            var commentIdx = trimmedLine.IndexOf('#');
            var headerPart = (commentIdx >= 0 ? trimmedLine[..commentIdx] : trimmedLine).Trim();
            if (headerPart.StartsWith("[[", StringComparison.Ordinal) && headerPart.EndsWith("]]", StringComparison.Ordinal))
                return headerPart[2..^2].Trim();
            if (headerPart.StartsWith('[') && headerPart.EndsWith(']'))
                return headerPart[1..^1].Trim();
            return headerPart;
        }

        private static string NormalizeNewlines(string text) =>
            text.Replace("\r\n", "\n").Replace("\r", "\n");

        private static string EscapeTomlString(string value) =>
            value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
