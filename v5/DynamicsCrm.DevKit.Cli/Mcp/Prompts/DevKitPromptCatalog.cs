#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Prompts
{
    public sealed class PromptArgumentDescriptor
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = "";

        [JsonPropertyName("description")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Description { get; init; }

        [JsonPropertyName("required")]
        public bool Required { get; init; }
    }

    public sealed class PromptDescriptor
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = "";

        [JsonPropertyName("title")]
        public string Title { get; init; } = "";

        [JsonPropertyName("description")]
        public string Description { get; init; } = "";

        [JsonPropertyName("arguments")]
        public IReadOnlyList<PromptArgumentDescriptor> Arguments { get; init; } = Array.Empty<PromptArgumentDescriptor>();
    }

    public sealed class PromptListResult
    {
        [JsonPropertyName("count")]
        public int Count { get; init; }

        [JsonPropertyName("prompts")]
        public IReadOnlyList<PromptDescriptor> Prompts { get; init; } = Array.Empty<PromptDescriptor>();

        [JsonPropertyName("summary")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Summary { get; init; }
    }

    public sealed class PromptRenderResult
    {
        [JsonPropertyName("name")]
        public string Name { get; init; } = "";

        [JsonPropertyName("title")]
        public string Title { get; init; } = "";

        [JsonPropertyName("description")]
        public string Description { get; init; } = "";

        [JsonPropertyName("uri")]
        public string Uri { get; init; } = "";

        [JsonPropertyName("arguments")]
        public IReadOnlyList<PromptArgumentDescriptor> Arguments { get; init; } = Array.Empty<PromptArgumentDescriptor>();

        [JsonPropertyName("missingRequiredArguments")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<string>? MissingRequiredArguments { get; init; }

        [JsonPropertyName("usedPlaceholders")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool UsedPlaceholders { get; init; }

        [JsonPropertyName("content")]
        public string Content { get; init; } = "";

        [JsonPropertyName("summary")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Summary { get; init; }
    }

    /// <summary>
    /// Single source of truth for built-in MCP prompt discovery and rendering.
    /// Reflects directly over <see cref="McpServerPromptTypeAttribute"/> /
    /// <see cref="McpServerPromptAttribute"/> methods so native MCP prompts/list +
    /// prompts/get, get_context(action='prompts'), CLI --prompts, and --export-skills
    /// never drift.
    /// </summary>
    internal static class DevKitPromptCatalog
    {
        internal sealed record RegisteredPrompt(
            PromptDescriptor Descriptor,
            MethodInfo Method,
            ParameterInfo[] Parameters);

        private static readonly Lazy<IReadOnlyList<RegisteredPrompt>> CachedEntries = new(DiscoverPrompts);

        internal static IReadOnlyList<RegisteredPrompt> Entries => CachedEntries.Value;

        internal static IReadOnlyList<PromptDescriptor> GetCatalog() =>
            Entries.Select(e => e.Descriptor).ToArray();

        internal static CallToolResult ListPromptsResult()
        {
            var prompts = GetCatalog();
            var names = string.Join(", ", prompts.Select(p => p.Name));
            return McpToolResults.Success(
                $"Found {prompts.Count} built-in MCP prompt(s): {names}.",
                new PromptListResult
                {
                    Count = prompts.Count,
                    Prompts = prompts
                },
                hint: "Call get_context(action='prompts', input='<prompt_name>', arguments={...}) to render any playbook offline, or invoke /<prompt_name> in clients with native MCP prompt support.");
        }

        internal static CallToolResult RenderPromptResult(string nameOrUri, JsonNode? argumentsNode = null)
        {
            var raw = (nameOrUri ?? "").Trim();
            var normalized = raw.StartsWith("prompt://", StringComparison.OrdinalIgnoreCase)
                ? raw["prompt://".Length..].Trim().TrimEnd('/')
                : raw;

            if (string.IsNullOrWhiteSpace(normalized))
                return ListPromptsResult();

            var entry = Entries.FirstOrDefault(e =>
                string.Equals(e.Descriptor.Name, normalized, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                var available = Entries.Select(e => e.Descriptor.Name).ToArray();
                return McpToolResults.Error(
                    $"Prompt '{raw}' not found.",
                    $"Available prompts: {string.Join(", ", available)}. Call get_context(action='prompts') to inspect arguments.",
                    details: new { code = "prompt_not_found", name = raw, availablePrompts = available });
            }

            if (!TryParseArgumentsObject(argumentsNode, out var argMap, out var argParseError))
                return argParseError!;

            var validParamNames = entry.Descriptor.Arguments
                .Select(a => a.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (argMap != null)
            {
                var unknownKeys = argMap.Keys
                    .Where(k => !validParamNames.Contains(k))
                    .ToArray();
                if (unknownKeys.Length > 0)
                {
                    return McpToolResults.Error(
                        $"Unknown argument(s) for prompt '{entry.Descriptor.Name}': {string.Join(", ", unknownKeys)}.",
                        $"Valid arguments for '{entry.Descriptor.Name}': {string.Join(", ", entry.Descriptor.Arguments.Select(a => a.Required ? $"{a.Name} (required)" : $"{a.Name} (optional)"))}.",
                        details: new { code = "unknown_prompt_argument", prompt = entry.Descriptor.Name, unknownKeys, arguments = entry.Descriptor.Arguments });
                }
            }

            var hasSuppliedArgs = argMap != null && argMap.Count > 0;
            var invokeArgs = new object?[entry.Parameters.Length];
            var missingRequired = new List<string>();
            var usedPlaceholders = false;

            for (var i = 0; i < entry.Parameters.Length; i++)
            {
                var param = entry.Parameters[i];
                var paramName = param.Name ?? $"arg{i}";
                var isRequired = IsRequiredParameter(param);

                string? value = null;
                var hasValue = argMap != null && argMap.TryGetValue(paramName, out value) && !string.IsNullOrWhiteSpace(value);

                if (hasValue)
                {
                    invokeArgs[i] = value;
                }
                else if (!isRequired)
                {
                    invokeArgs[i] = param.HasDefaultValue ? param.DefaultValue : null;
                }
                else if (hasSuppliedArgs)
                {
                    missingRequired.Add(paramName);
                }
                else
                {
                    missingRequired.Add(paramName);
                    invokeArgs[i] = $"<{paramName}>";
                    usedPlaceholders = true;
                }
            }

            if (missingRequired.Count > 0 && !usedPlaceholders)
            {
                return McpToolResults.Error(
                    $"Missing required argument(s) for prompt '{entry.Descriptor.Name}': {string.Join(", ", missingRequired)}.",
                    $"Pass arguments as a JSON object, e.g. get_context(action='prompts', input='{entry.Descriptor.Name}', arguments={BuildSampleArgsJson(entry.Descriptor)}).",
                    details: new { code = "missing_prompt_arguments", prompt = entry.Descriptor.Name, missingRequiredArguments = missingRequired, arguments = entry.Descriptor.Arguments });
            }

            string rendered;
            try
            {
                var result = entry.Method.Invoke(null, invokeArgs);
                rendered = result?.ToString() ?? "";
            }
            catch (TargetInvocationException ex) when (ex.InnerException is ArgumentException argEx)
            {
                return McpToolResults.Error(
                    argEx.Message,
                    $"Check argument values for prompt '{entry.Descriptor.Name}' and retry.",
                    details: new { code = "invalid_prompt_argument", prompt = entry.Descriptor.Name });
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                return McpToolResults.ThrowException(ex.InnerException);
            }

            var payload = new PromptRenderResult
            {
                Name = entry.Descriptor.Name,
                Title = entry.Descriptor.Title,
                Description = entry.Descriptor.Description,
                Uri = $"prompt://{entry.Descriptor.Name}",
                Arguments = entry.Descriptor.Arguments,
                MissingRequiredArguments = missingRequired.Count > 0 ? missingRequired : null,
                UsedPlaceholders = usedPlaceholders,
                Content = rendered
            };

            var summary = usedPlaceholders
                ? $"Prompt '{entry.Descriptor.Name}' rendered with placeholder(s) for required argument(s): {string.Join(", ", missingRequired)}."
                : $"Prompt '{entry.Descriptor.Name}' ({entry.Descriptor.Title}).";
            var hint = usedPlaceholders
                ? $"Collect {string.Join(", ", missingRequired)} from the user, or re-call get_context(action='prompts', input='{entry.Descriptor.Name}', arguments={BuildSampleArgsJson(entry.Descriptor)})."
                : null;

            return McpToolResults.Success(summary, payload, hint: hint);
        }

        internal static string ToKebabCase(string snakeOrName)
        {
            if (string.IsNullOrWhiteSpace(snakeOrName)) return "";
            var sb = new StringBuilder(snakeOrName.Length);
            foreach (var ch in snakeOrName.Trim())
            {
                if (ch == '_' || ch == ' ')
                    sb.Append('-');
                else
                    sb.Append(char.ToLowerInvariant(ch));
            }
            return sb.ToString();
        }

        internal static string BuildSkillMarkdown(PromptDescriptor prompt)
        {
            var kebabName = ToKebabCase(prompt.Name);
            var sb = new StringBuilder();
            sb.AppendLine("---");
            sb.AppendLine($"name: {kebabName}");
            sb.AppendLine($"description: {EscapeYamlScalar(prompt.Description)}");
            sb.AppendLine("---");
            sb.AppendLine();
            sb.AppendLine($"# {prompt.Title}");
            sb.AppendLine();
            sb.AppendLine(prompt.Description);
            sb.AppendLine();
            sb.AppendLine("## How to Run");
            sb.AppendLine();
            sb.AppendLine($"This skill maps directly to the built-in DevKit MCP prompt `{prompt.Name}`.");
            sb.AppendLine();
            sb.AppendLine($"1. Retrieve the up-to-date playbook instructions from the `devkit` MCP server via:");
            sb.AppendLine($"   `get_context(action=\"prompts\", input=\"{prompt.Name}\", arguments={BuildSampleArgsJson(prompt)})`");
            sb.AppendLine($"   (or omit `arguments` to preview required placeholders before asking the user).");
            sb.AppendLine($"2. Follow the returned workflow steps using the `devkit` MCP tools.");
            if (prompt.Arguments.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("## Arguments");
                sb.AppendLine();
                sb.AppendLine("| Argument | Required | Description |");
                sb.AppendLine("|---|---|---|");
                foreach (var arg in prompt.Arguments)
                {
                    var desc = (arg.Description ?? "").Replace("|", "\\|");
                    sb.AppendLine($"| `{arg.Name}` | {(arg.Required ? "Yes" : "No")} | {desc} |");
                }
            }
            return sb.ToString();
        }

        private static string EscapeYamlScalar(string value)
        {
            var clean = (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (clean.Contains(':') || clean.Contains('#') || clean.Contains('"') || clean.Contains('\'') || clean.StartsWith('-'))
                return "\"" + clean.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            return clean;
        }

        private static string BuildSampleArgsJson(PromptDescriptor prompt)
        {
            var required = prompt.Arguments.Where(a => a.Required).ToList();
            var sampleArgs = required.Count > 0 ? required : prompt.Arguments.Take(3).ToList();
            var pairs = sampleArgs.Select(a => $"\"{a.Name}\":\"<{a.Name}>\"");
            return "{" + string.Join(",", pairs) + "}";
        }

        private static bool TryParseArgumentsObject(
            JsonNode? argumentsNode,
            out Dictionary<string, string?>? map,
            out CallToolResult? error)
        {
            map = null;
            error = null;

            if (argumentsNode == null || argumentsNode.GetValueKind() == JsonValueKind.Null)
                return true;

            JsonObject? obj = argumentsNode as JsonObject;
            if (obj == null && argumentsNode is JsonValue val && val.TryGetValue<string>(out var rawJson))
            {
                if (string.IsNullOrWhiteSpace(rawJson))
                    return true;
                try
                {
                    obj = JsonNode.Parse(rawJson) as JsonObject;
                }
                catch (JsonException)
                {
                    obj = null;
                }
            }

            if (obj == null)
            {
                error = McpToolResults.Error(
                    "Parameter 'arguments' must be a JSON object.",
                    "Pass prompt arguments as a JSON object, e.g. {\"entity_name\":\"account\"}.",
                    details: new { code = "invalid_prompt_arguments_type" });
                return false;
            }

            map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, node) in obj)
            {
                if (node == null || node.GetValueKind() == JsonValueKind.Null)
                {
                    map[key] = null;
                    continue;
                }

                if (node is JsonValue jv)
                {
                    if (jv.TryGetValue<string>(out var s)) map[key] = s;
                    else if (jv.TryGetValue<bool>(out var b)) map[key] = b ? "true" : "false";
                    else if (jv.TryGetValue<long>(out var l)) map[key] = l.ToString(CultureInfo.InvariantCulture);
                    else if (jv.TryGetValue<double>(out var d)) map[key] = d.ToString(CultureInfo.InvariantCulture);
                    else map[key] = jv.ToJsonString();
                }
                else
                {
                    map[key] = node.ToJsonString();
                }
            }

            return true;
        }

        private static bool IsRequiredParameter(ParameterInfo param) =>
            !param.IsOptional && !param.HasDefaultValue;

        private static bool IsInjectedParameter(ParameterInfo param)
        {
            var type = param.ParameterType;
            return type == typeof(CancellationToken)
                || type == typeof(IServiceProvider)
                || type == typeof(McpServer)
                || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(RequestContext<>));
        }

        private static IReadOnlyList<RegisteredPrompt> DiscoverPrompts()
        {
            var assembly = typeof(McpServerHost).Assembly;
            var promptTypes = assembly.GetTypes()
                .Where(t => t.GetCustomAttribute<McpServerPromptTypeAttribute>() != null);

            var entries = new List<RegisteredPrompt>();
            foreach (var type in promptTypes)
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                {
                    var attr = method.GetCustomAttribute<McpServerPromptAttribute>();
                    if (attr == null) continue;

                    var name = attr.Name ?? method.Name;
                    var title = attr.Title ?? name;
                    var desc = method.GetCustomAttribute<DescriptionAttribute>()?.Description ?? "";
                    var parameters = method.GetParameters().Where(p => !IsInjectedParameter(p)).ToArray();
                    var args = parameters.Select(p => new PromptArgumentDescriptor
                    {
                        Name = p.Name ?? "",
                        Description = p.GetCustomAttribute<DescriptionAttribute>()?.Description,
                        Required = IsRequiredParameter(p)
                    }).ToArray();

                    entries.Add(new RegisteredPrompt(
                        new PromptDescriptor
                        {
                            Name = name,
                            Title = title,
                            Description = desc,
                            Arguments = args
                        },
                        method,
                        parameters));
                }
            }

            return entries
                .OrderBy(e => e.Descriptor.Name, StringComparer.Ordinal)
                .ToArray();
        }
    }
}
