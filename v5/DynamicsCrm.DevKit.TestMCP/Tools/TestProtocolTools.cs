using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace DynamicsCrm.DevKit.TestMCP.Tools;

[McpServerToolType]
public static class TestProtocolTools
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    [McpServerTool(Name = "test_mcp_capabilities", Title = "Test MCP Client Capabilities", ReadOnly = true, IconSource = TestServerState.TealPngDataUri)]
    [Description("Inspects the connected MCP client's info, negotiated protocol version, session details, and declared capabilities (elicitation form/url, sampling tools/context, roots, extensions).")]
    public static string TestCapabilities(McpServer server)
    {
        var result = new
        {
            server = new
            {
                name = "DynamicsCrm.DevKit.TestMCP",
                version = "4.44.44.44",
                negotiatedProtocolVersion = server.NegotiatedProtocolVersion,
                sessionId = server.SessionId,
                isMrtrSupported = server.IsMrtrSupported,
                loggingLevel = server.LoggingLevel?.ToString()
            },
            client = new
            {
                name = server.ClientInfo?.Name,
                version = server.ClientInfo?.Version
            },
            capabilities = new
            {
                elicitation = server.ClientCapabilities?.Elicitation != null,
                elicitationForm = server.ClientCapabilities?.Elicitation?.Form != null,
                elicitationUrl = server.ClientCapabilities?.Elicitation?.Url != null,
                sampling = server.ClientCapabilities?.Sampling != null,
                samplingTools = server.ClientCapabilities?.Sampling?.Tools != null,
                samplingContext = server.ClientCapabilities?.Sampling?.Context != null,
                roots = server.ClientCapabilities?.Roots != null,
                rootsListChanged = server.ClientCapabilities?.Roots?.ListChanged,
                extensions = server.ClientCapabilities?.Extensions,
                raw = server.ClientCapabilities
            },
            serverCapabilities = new
            {
                toolsListChanged = server.ServerOptions.Capabilities?.Tools?.ListChanged,
                resourcesSubscribe = server.ServerOptions.Capabilities?.Resources?.Subscribe,
                resourcesListChanged = server.ServerOptions.Capabilities?.Resources?.ListChanged,
                promptsListChanged = server.ServerOptions.Capabilities?.Prompts?.ListChanged,
                completions = server.ServerOptions.Capabilities?.Completions != null,
                logging = server.ServerOptions.Capabilities?.Logging != null,
                extensions = server.ServerOptions.Capabilities?.Extensions
            }
        };

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    [McpServerTool(Name = "test_mcp_process", Title = "Test MCP Progress", ReadOnly = true)]
    [Description("Tests MCP progress notifications (notifications/progress). Use when the user asks to 'test mcp process' or 'test mcp progress'. Picks a random step count (10-20) and random per-step delay (2s-10s) by default.")]
    public static async Task<string> TestProcessAsync(
        McpServer server,
        RequestContext<CallToolRequestParams> context,
        [Description("Optional number of steps (1-30). Omit for a random count between 10 and 20.")] int? steps = null,
        [Description("Progress mode: 'determinate' (with total) or 'indeterminate' (without total).")] string mode = "determinate",
        CancellationToken cancellationToken = default)
    {
        var totalSteps = steps.HasValue
            ? Math.Clamp(steps.Value, 1, 30)
            : Random.Shared.Next(10, 21);
        var isIndeterminate = string.Equals(mode, "indeterminate", StringComparison.OrdinalIgnoreCase);

        var token = context.Params?.ProgressToken;
        var sw = Stopwatch.StartNew();
        var notificationsSent = 0;
        var stepDelaysMs = new List<int>(totalSteps);

        if (token.HasValue)
        {
            await server.SendNotificationAsync(
                NotificationMethods.ProgressNotification,
                new ProgressNotificationParams
                {
                    ProgressToken = token.Value,
                    Progress = new ProgressNotificationValue
                    {
                        Progress = 0,
                        Total = isIndeterminate ? null : totalSteps,
                        Message = $"Starting test_mcp_process ({totalSteps} steps, 2s-10s/step, {mode})..."
                    }
                },
                cancellationToken: cancellationToken);
            notificationsSent++;
        }

        for (var i = 1; i <= totalSteps; i++)
        {
            var delayMs = Random.Shared.Next(2000, 10001);
            stepDelaysMs.Add(delayMs);

            if (token.HasValue)
            {
                await server.SendNotificationAsync(
                    NotificationMethods.ProgressNotification,
                    new ProgressNotificationParams
                    {
                        ProgressToken = token.Value,
                        Progress = new ProgressNotificationValue
                        {
                            Progress = i - 1,
                            Total = isIndeterminate ? null : totalSteps,
                            Message = $"Step {i}/{totalSteps}: waiting {delayMs / 1000.0:F1}s..."
                        }
                    },
                    cancellationToken: cancellationToken);
                notificationsSent++;
            }

            await Task.Delay(delayMs, cancellationToken);

            if (token.HasValue)
            {
                await server.SendNotificationAsync(
                    NotificationMethods.ProgressNotification,
                    new ProgressNotificationParams
                    {
                        ProgressToken = token.Value,
                        Progress = new ProgressNotificationValue
                        {
                            Progress = i,
                            Total = isIndeterminate ? null : totalSteps,
                            Message = $"Step {i}/{totalSteps} completed ({delayMs}ms)"
                        }
                    },
                    cancellationToken: cancellationToken);
                notificationsSent++;
            }
        }

        sw.Stop();

        var result = new
        {
            test = "progress",
            client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
            progressTokenPresent = token.HasValue,
            progressToken = token?.ToString(),
            notificationsSent,
            steps = totalSteps,
            stepDelaysMs,
            mode = isIndeterminate ? "indeterminate" : "determinate",
            elapsedMs = sw.ElapsedMilliseconds,
            note = token.HasValue
                ? "Client supplied a progressToken and notifications/progress were sent."
                : "Client did NOT supply a progressToken in _meta; no notifications/progress were sent."
        };

        return JsonSerializer.Serialize(result, JsonOptions);
    }

    [McpServerTool(Name = "test_mcp_elicitation", Title = "Test MCP Elicitation", ReadOnly = true)]
    [Description("Tests MCP elicitation (elicitation/create) by asking the client to render a form with text, checkbox, number, and select inputs. Use when the user asks to 'test mcp elicitation'.")]
    public static async Task<string> TestElicitationAsync(
        McpServer server,
        [Description("Optional custom prompt message shown in the elicitation dialog.")] string? message = null,
        CancellationToken cancellationToken = default)
    {
        var supportsElicitation = server.ClientCapabilities?.Elicitation != null;

        var request = new ElicitRequestParams
        {
            Message = string.IsNullOrWhiteSpace(message)
                ? "MCP Elicitation Test — please enter sample values and submit:"
                : message,
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    ["userName"] = new ElicitRequestParams.StringSchema
                    {
                        Title = "Text Input",
                        Description = "Enter any text (e.g. your name)",
                        MinLength = 1,
                        MaxLength = 100,
                        Default = "PhuocLe"
                    },
                    ["confirmFlag"] = new ElicitRequestParams.BooleanSchema
                    {
                        Title = "Checkbox",
                        Description = "Toggle this boolean checkbox",
                        Default = true
                    },
                    ["sampleCount"] = new ElicitRequestParams.NumberSchema
                    {
                        Title = "Number Input",
                        Description = "Pick a number between 1 and 10",
                        Minimum = 1,
                        Maximum = 10,
                        Default = 3
                    },
                    ["environment"] = new ElicitRequestParams.UntitledSingleSelectEnumSchema
                    {
                        Title = "Environment",
                        Description = "Choose an option",
                        Enum = ["Dev", "UAT", "Prod"],
                        Default = "Dev"
                    }
                },
                Required = ["userName", "confirmFlag"]
            }
        };

        try
        {
            var elicitResult = await server.ElicitAsync(request, cancellationToken);
            var response = new
            {
                test = "elicitation",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredCapability = supportsElicitation,
                supported = true,
                action = elicitResult.Action,
                isAccepted = elicitResult.IsAccepted,
                content = elicitResult.Content
            };
            return JsonSerializer.Serialize(response, JsonOptions);
        }
        catch (Exception ex)
        {
            var response = new
            {
                test = "elicitation",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredCapability = supportsElicitation,
                supported = false,
                errorType = ex.GetType().Name,
                error = ex.Message
            };
            return JsonSerializer.Serialize(response, JsonOptions);
        }
    }

    [McpServerTool(Name = "test_mcp_elicitation_advanced", Title = "Test MCP Elicitation Advanced Schemas", ReadOnly = true)]
    [Description("Tests advanced MCP form elicitation schemas: string formats (email, date), titled single-select (oneOf), untitled multi-select, and titled multi-select.")]
    public static async Task<string> TestElicitationAdvancedAsync(
        McpServer server,
        CancellationToken cancellationToken = default)
    {
        var supportsElicitation = server.ClientCapabilities?.Elicitation != null;

        var request = new ElicitRequestParams
        {
            Message = "MCP Advanced Elicitation Test — formatted strings, titled enums, and multi-select:",
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>
                {
                    ["contactEmail"] = new ElicitRequestParams.StringSchema
                    {
                        Title = "Email (format: email)",
                        Description = "Enter an email address",
                        Format = "email",
                        Default = "test@example.com"
                    },
                    ["targetDate"] = new ElicitRequestParams.StringSchema
                    {
                        Title = "Date (format: date)",
                        Description = "Pick a date (YYYY-MM-DD)",
                        Format = "date",
                        Default = "2026-12-06"
                    },
                    ["titledSingle"] = new ElicitRequestParams.TitledSingleSelectEnumSchema
                    {
                        Title = "Titled Single Select (oneOf)",
                        Description = "Choose one option with display title",
                        OneOf =
                        [
                            new ElicitRequestParams.EnumSchemaOption { Const = "fast", Title = "Fast Mode (Skip deep check)" },
                            new ElicitRequestParams.EnumSchemaOption { Const = "balanced", Title = "Balanced Mode (Recommended)" },
                            new ElicitRequestParams.EnumSchemaOption { Const = "thorough", Title = "Thorough Mode (Full audit)" }
                        ],
                        Default = "balanced"
                    },
                    ["untitledMulti"] = new ElicitRequestParams.UntitledMultiSelectEnumSchema
                    {
                        Title = "Untitled Multi Select",
                        Description = "Select 1 to 3 items",
                        MinItems = 1,
                        MaxItems = 3,
                        Items = new ElicitRequestParams.UntitledEnumItemsSchema
                        {
                            Enum = ["Tools", "Resources", "Prompts", "Apps"]
                        },
                        Default = ["Tools", "Resources"]
                    },
                    ["titledMulti"] = new ElicitRequestParams.TitledMultiSelectEnumSchema
                    {
                        Title = "Titled Multi Select (anyOf)",
                        Description = "Select options with display titles",
                        MinItems = 1,
                        MaxItems = 2,
                        Items = new ElicitRequestParams.TitledEnumItemsSchema
                        {
                            AnyOf =
                            [
                                new ElicitRequestParams.EnumSchemaOption { Const = "stdio", Title = "Stdio Transport" },
                                new ElicitRequestParams.EnumSchemaOption { Const = "http", Title = "Streamable HTTP" },
                                new ElicitRequestParams.EnumSchemaOption { Const = "tasks", Title = "MCP Tasks" }
                            ]
                        },
                        Default = ["stdio"]
                    }
                },
                Required = ["contactEmail", "titledSingle"]
            }
        };

        try
        {
            var elicitResult = await server.ElicitAsync(request, cancellationToken);
            return JsonSerializer.Serialize(new
            {
                test = "elicitation-advanced",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredCapability = supportsElicitation,
                supported = true,
                action = elicitResult.Action,
                isAccepted = elicitResult.IsAccepted,
                content = elicitResult.Content
            }, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                test = "elicitation-advanced",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredCapability = supportsElicitation,
                supported = false,
                errorType = ex.GetType().Name,
                error = ex.Message
            }, JsonOptions);
        }
    }

    [McpServerTool(Name = "test_mcp_confirm_dialog", Title = "Test MCP Confirmation Dialog (Elicitation)", ReadOnly = true)]
    [Description("Tests whether the client can show a blocking user confirmation dialog via MCP Elicitation (elicitation/create), matching the InteractiveConfirmation pattern in DevKit CLI. Modes: 'simple' (checkbox), 'two_factor' (checkbox + type expectedText), or 'message_only' (no input fields). Measures elapsedMs to help detect instant auto-decline without UI (e.g. Codex App).")]
    public static async Task<string> TestConfirmDialogAsync(
        McpServer server,
        [Description("Confirmation mode: 'simple' (default: single required boolean checkbox), 'two_factor' (checkbox + typed confirmation text), or 'message_only' (empty schema, message + client Accept/Decline buttons only).")] string mode = "simple",
        [Description("Optional custom confirmation message shown in the dialog.")] string? message = null,
        [Description("Expected confirmation text when mode is 'two_factor' (default: 'DELETE').")] string expectedText = "DELETE",
        CancellationToken cancellationToken = default)
    {
        var normalizedMode = mode.Trim().ToLowerInvariant() switch
        {
            "two_factor" or "2fa" => "two_factor",
            "message_only" or "empty" => "message_only",
            _ => "simple"
        };

        var supportsForm = server.ClientCapabilities?.Elicitation?.Form != null;
        var supportsMcpAppUi = server.ClientCapabilities?.Extensions?.ContainsKey("io.modelcontextprotocol/ui") == true;
        var properties = new Dictionary<string, ElicitRequestParams.PrimitiveSchemaDefinition>();
        var required = new List<string>();

        if (normalizedMode is "simple" or "two_factor")
        {
            properties["confirm"] = new ElicitRequestParams.BooleanSchema
            {
                Title = "Confirm action",
                Description = "Check this box to confirm you want to proceed (safe no-op test).",
                Default = false
            };
            required.Add("confirm");
        }

        if (normalizedMode == "two_factor")
        {
            var token = string.IsNullOrWhiteSpace(expectedText) ? "DELETE" : expectedText.Trim();
            expectedText = token;
            properties["confirmText"] = new ElicitRequestParams.StringSchema
            {
                Title = $"Type '{token}' to confirm",
                Description = $"Enter '{token}' (case-insensitive) to verify two-factor confirmation.",
                MinLength = 1
            };
            required.Add("confirmText");
        }

        var defaultMessage = normalizedMode switch
        {
            "two_factor" => $"[TestMCP Confirm Dialog - 2FA] Safe no-op test. Check confirm and type '{expectedText}' to approve.",
            "message_only" => "[TestMCP Confirm Dialog - Message Only] Safe no-op test. Accept or Decline this confirmation prompt.",
            _ => "[TestMCP Confirm Dialog - Simple] Safe no-op test. Do you confirm proceeding with this action?"
        };

        var request = new ElicitRequestParams
        {
            Mode = "form",
            Message = string.IsNullOrWhiteSpace(message) ? defaultMessage : message,
            RequestedSchema = new ElicitRequestParams.RequestSchema
            {
                Properties = properties,
                Required = required
            }
        };

        var sw = Stopwatch.StartNew();
        try
        {
            var elicitResult = await server.ElicitAsync(request, cancellationToken);
            sw.Stop();

            var action = elicitResult.Action;
            var isAccepted = elicitResult.IsAccepted;
            var content = elicitResult.Content;
            var likelyAutoDeclined =
                (string.Equals(action, "decline", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(action, "cancel", StringComparison.OrdinalIgnoreCase)) &&
                sw.ElapsedMilliseconds < 500;

            var checkboxChecked = content != null &&
                                  content.TryGetValue("confirm", out var confirmVal) &&
                                  confirmVal.ValueKind == JsonValueKind.True;
            var typedText = content != null &&
                            content.TryGetValue("confirmText", out var textVal) &&
                            textVal.ValueKind == JsonValueKind.String
                ? textVal.GetString()?.Trim()
                : null;
            var textMatched = normalizedMode == "two_factor" &&
                              !string.IsNullOrWhiteSpace(typedText) &&
                              string.Equals(typedText, expectedText, StringComparison.OrdinalIgnoreCase);

            var confirmed = normalizedMode switch
            {
                "message_only" => isAccepted,
                "two_factor" => isAccepted && checkboxChecked && textMatched,
                _ => isAccepted && checkboxChecked
            };

            string? note = null;
            if (likelyAutoDeclined)
            {
                note = supportsMcpAppUi
                    ? $"Client returned '{action}' in {sw.ElapsedMilliseconds}ms (<500ms) — likely auto-declined without showing a dialog (known Codex App behavior). Try 'test_mcp_app' for an iframe dialog fallback."
                    : $"Client returned '{action}' in {sw.ElapsedMilliseconds}ms (<500ms) — likely auto-declined without showing a dialog.";
            }
            else if (confirmed)
            {
                note = "User confirmed the dialog via MCP Elicitation (blocking).";
            }
            else if (isAccepted && normalizedMode == "two_factor" && checkboxChecked && !textMatched)
            {
                note = $"Accepted, but confirmText '{typedText ?? ""}' did not match expected '{expectedText}'.";
            }
            else if (isAccepted && !checkboxChecked && normalizedMode != "message_only")
            {
                note = "Form was accepted, but the 'confirm' checkbox was left unchecked (not confirmed).";
            }

            return JsonSerializer.Serialize(new
            {
                test = "confirm-dialog",
                mode = normalizedMode,
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                capabilities = new
                {
                    elicitationForm = supportsForm,
                    mcpAppUi = supportsMcpAppUi
                },
                supported = true,
                elapsedMs = sw.ElapsedMilliseconds,
                action,
                isAccepted,
                likelyAutoDeclined,
                confirmed,
                expectedText = normalizedMode == "two_factor" ? expectedText : null,
                textMatched = normalizedMode == "two_factor" ? (bool?)textMatched : null,
                content,
                note
            }, JsonOptions);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return JsonSerializer.Serialize(new
            {
                test = "confirm-dialog",
                mode = normalizedMode,
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                capabilities = new
                {
                    elicitationForm = supportsForm,
                    mcpAppUi = supportsMcpAppUi
                },
                supported = false,
                elapsedMs = sw.ElapsedMilliseconds,
                confirmed = false,
                errorType = ex.GetType().Name,
                error = ex.Message,
                note = supportsMcpAppUi
                    ? "MCP Elicitation failed; this client declares io.modelcontextprotocol/ui, so you can test 'test_mcp_app' instead."
                    : "MCP Elicitation failed and this client does not declare io.modelcontextprotocol/ui."
            }, JsonOptions);
        }
    }

    [McpServerTool(Name = "test_mcp_logging", Title = "Test MCP Logging", ReadOnly = true)]
    [Description("Tests MCP logging notifications (notifications/message) across Debug, Info, Warning, and Error levels.")]
    public static async Task<string> TestLoggingAsync(
        McpServer server,
        [Description("Logger name to include in notifications.")] string loggerName = "TestMCP.Logger",
        CancellationToken cancellationToken = default)
    {
        var levels = new[]
        {
            (LoggingLevel.Debug, "TestMCP [Debug] log notification"),
            (LoggingLevel.Info, "TestMCP [Info] log notification"),
            (LoggingLevel.Warning, "TestMCP [Warning] log notification"),
            (LoggingLevel.Error, "TestMCP [Error] log notification")
        };

        foreach (var (level, msg) in levels)
        {
            await server.SendNotificationAsync(
                NotificationMethods.LoggingMessageNotification,
                new LoggingMessageNotificationParams
                {
                    Level = level,
                    Logger = loggerName,
                    Data = JsonSerializer.SerializeToElement(msg)
                },
                cancellationToken: cancellationToken);
        }

        return JsonSerializer.Serialize(new
        {
            test = "logging",
            client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
            currentLoggingLevel = server.LoggingLevel?.ToString(),
            sentCount = levels.Length,
            levels = levels.Select(l => l.Item1.ToString()).ToArray()
        }, JsonOptions);
    }

    [McpServerTool(Name = "test_mcp_logging_level", Title = "Test MCP Logging SetLevel", ReadOnly = true)]
    [Description("Inspects server.LoggingLevel (set by client via logging/setLevel) and sends one notification per level respecting the minimum level if configured.")]
    public static async Task<string> TestLoggingLevelAsync(
        McpServer server,
        CancellationToken cancellationToken = default)
    {
        var current = server.LoggingLevel;
        var allLevels = new[] { LoggingLevel.Debug, LoggingLevel.Info, LoggingLevel.Warning, LoggingLevel.Error };
        var sentLevels = new List<string>();

        foreach (var lvl in allLevels)
        {
            if (current.HasValue && lvl < current.Value) continue;
            await server.SendNotificationAsync(
                NotificationMethods.LoggingMessageNotification,
                new LoggingMessageNotificationParams
                {
                    Level = lvl,
                    Logger = "TestMCP.SetLevel",
                    Data = JsonSerializer.SerializeToElement($"TestMCP [{lvl}] (server.LoggingLevel={current?.ToString() ?? "unset"})")
                },
                cancellationToken: cancellationToken);
            sentLevels.Add(lvl.ToString());
        }

        return JsonSerializer.Serialize(new
        {
            test = "logging-setlevel",
            serverCapabilitiesLogging = server.ServerOptions.Capabilities?.Logging != null,
            configuredLoggingLevel = current?.ToString() ?? "unset",
            sentLevels
        }, JsonOptions);
    }

    [McpServerTool(Name = "test_mcp_sampling", Title = "Test MCP Sampling", ReadOnly = true)]
    [Description("Tests MCP sampling (sampling/createMessage), where the server asks the client's LLM to generate a short response.")]
    public static async Task<string> TestSamplingAsync(
        McpServer server,
        [Description("Prompt to send via sampling/createMessage.")] string prompt = "Reply with exactly: SAMPLING_OK",
        CancellationToken cancellationToken = default)
    {
        var supportsSampling = server.ClientCapabilities?.Sampling != null;

        try
        {
            var messages = new[] { new ChatMessage(ChatRole.User, prompt) };
            var chatOptions = new ChatOptions { MaxOutputTokens = 100 };
            var response = await server.SampleAsync(messages, chatOptions, cancellationToken: cancellationToken);

            return JsonSerializer.Serialize(new
            {
                test = "sampling",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredCapability = supportsSampling,
                supported = true,
                modelId = response.ModelId,
                text = response.Text
            }, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                test = "sampling",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredCapability = supportsSampling,
                supported = false,
                errorType = ex.GetType().Name,
                error = ex.Message
            }, JsonOptions);
        }
    }

    [McpServerTool(Name = "test_mcp_roots", Title = "Test MCP Roots", ReadOnly = true)]
    [Description("Tests MCP roots (roots/list) to see which workspace/directory URIs the client exposes to the server.")]
    public static async Task<string> TestRootsAsync(
        McpServer server,
        CancellationToken cancellationToken = default)
    {
        var supportsRoots = server.ClientCapabilities?.Roots != null;

        try
        {
            var rootsResult = await server.RequestRootsAsync(new ListRootsRequestParams(), cancellationToken);
            return JsonSerializer.Serialize(new
            {
                test = "roots",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredCapability = supportsRoots,
                supported = true,
                roots = rootsResult.Roots.Select(r => new { r.Name, r.Uri }).ToArray()
            }, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                test = "roots",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredCapability = supportsRoots,
                supported = false,
                errorType = ex.GetType().Name,
                error = ex.Message
            }, JsonOptions);
        }
    }

    [McpServerTool(Name = "test_mcp_cancellation", Title = "Test MCP Cancellation", ReadOnly = true)]
    [Description("Runs a cancellable wait loop (default 15s) to test whether cancelling a tool call in the client UI triggers server-side CancellationToken.")]
    public static async Task<string> TestCancellationAsync(
        McpServer server,
        RequestContext<CallToolRequestParams> context,
        [Description("Total duration to wait in seconds (1-60, default 15).")] int durationSeconds = 15,
        CancellationToken cancellationToken = default)
    {
        durationSeconds = Math.Clamp(durationSeconds, 1, 60);
        var token = context.Params?.ProgressToken;
        var sw = Stopwatch.StartNew();

        try
        {
            for (var i = 1; i <= durationSeconds; i++)
            {
                await Task.Delay(1000, cancellationToken);
                if (token.HasValue)
                {
                    await server.SendNotificationAsync(
                        NotificationMethods.ProgressNotification,
                        new ProgressNotificationParams
                        {
                            ProgressToken = token.Value,
                            Progress = new ProgressNotificationValue
                            {
                                Progress = i,
                                Total = durationSeconds,
                                Message = $"Waiting {i}/{durationSeconds}s (cancel now in client UI to test)..."
                            }
                        },
                        cancellationToken: cancellationToken);
                }
            }

            sw.Stop();
            return JsonSerializer.Serialize(new
            {
                test = "cancellation",
                cancelled = false,
                elapsedMs = sw.ElapsedMilliseconds,
                note = "Completed full wait without cancellation."
            }, JsonOptions);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return JsonSerializer.Serialize(new
            {
                test = "cancellation",
                cancelled = true,
                elapsedMs = sw.ElapsedMilliseconds
            }, JsonOptions);
        }
    }

    [McpServerTool(Name = "test_mcp_annotations_readonly", Title = "Test ReadOnly Annotation", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("A no-op tool marked ReadOnly=true, Destructive=false to test client auto-approval behavior.")]
    public static string TestAnnotationsReadOnly() =>
        JsonSerializer.Serialize(new { test = "annotations", mode = "readOnly", executedAtUtc = DateTime.UtcNow }, JsonOptions);

    [McpServerTool(Name = "test_mcp_annotations_destructive", Title = "Test Destructive Annotation", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description("A safe no-op tool marked Destructive=true, OpenWorld=true to test whether the client prompts for confirmation.")]
    public static string TestAnnotationsDestructive() =>
        JsonSerializer.Serialize(new { test = "annotations", mode = "destructive (no-op)", executedAtUtc = DateTime.UtcNow }, JsonOptions);

    [McpServerTool(Name = "test_mcp_elicitation_url", Title = "Test MCP URL Elicitation", ReadOnly = true)]
    [Description("Tests MCP URL-mode elicitation (elicitation/create with mode='url'), where the server asks the client to open an external URL.")]
    public static async Task<string> TestElicitationUrlAsync(
        McpServer server,
        [Description("Optional URL to open (default https://example.com).")] string url = "https://example.com",
        CancellationToken cancellationToken = default)
    {
        var supportsUrl = server.ClientCapabilities?.Elicitation?.Url != null;
        var request = new ElicitRequestParams
        {
            Mode = "url",
            ElicitationId = Guid.NewGuid().ToString("N"),
            Url = url,
            Message = "MCP URL Elicitation Test — please open or decline this URL:"
        };

        try
        {
            var result = await server.ElicitAsync(request, cancellationToken);
            return JsonSerializer.Serialize(new
            {
                test = "elicitation-url",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredUrlCapability = supportsUrl,
                supported = true,
                action = result.Action,
                isAccepted = result.IsAccepted,
                url
            }, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new
            {
                test = "elicitation-url",
                client = new { name = server.ClientInfo?.Name, version = server.ClientInfo?.Version },
                clientDeclaredUrlCapability = supportsUrl,
                supported = false,
                errorType = ex.GetType().Name,
                error = ex.Message
            }, JsonOptions);
        }
    }

    [McpServerTool(Name = "test_mcp_elicitation_url_required", Title = "Test MCP URL Elicitation Required Error (-32042)", ReadOnly = true)]
    [Description("Tests UrlElicitationRequiredException (-32042), where a tool fails requesting the client to complete a URL elicitation flow first.")]
    public static string TestElicitationUrlRequired(
        [Description("Optional URL to include in the required elicitation.")] string url = "https://example.com")
    {
        throw new UrlElicitationRequiredException(
            "URL-mode elicitation is required before this operation can proceed.",
            [
                new ElicitRequestParams
                {
                    Mode = "url",
                    ElicitationId = Guid.NewGuid().ToString("N"),
                    Url = url,
                    Message = "Complete authorization at this URL and retry."
                }
            ]);
    }

    [McpServerTool(Name = "test_mcp_image", Title = "Test MCP Image Content Block", ReadOnly = true)]
    [Description("Returns an ImageContentBlock (PNG) plus a TextContentBlock to test multimodal image rendering in the AI client.")]
    public static CallToolResult TestImage()
    {
        return new CallToolResult
        {
            Content =
            [
                new TextContentBlock { Text = "Returned a 64x64 PNG ImageContentBlock (mimeType: image/png)." },
                ImageContentBlock.FromBytes(TestServerState.TealPngBytes, "image/png")
            ]
        };
    }

    [McpServerTool(Name = "test_mcp_audio", Title = "Test MCP Audio Content Block", ReadOnly = true)]
    [Description("Returns an AudioContentBlock (0.25s 440Hz WAV) plus a TextContentBlock to test multimodal audio handling in the AI client.")]
    public static CallToolResult TestAudio()
    {
        var wavBytes = TestServerState.CreateSampleWavBytes();
        return new CallToolResult
        {
            Content =
            [
                new TextContentBlock { Text = $"Returned a 0.25s 440Hz WAV AudioContentBlock ({wavBytes.Length} bytes, mimeType: audio/wav)." },
                AudioContentBlock.FromBytes(wavBytes, "audio/wav")
            ]
        };
    }

    [McpServerTool(Name = "test_mcp_resource_blocks", Title = "Test MCP ResourceLink & EmbeddedResource Blocks", ReadOnly = true)]
    [Description("Returns ResourceLinkBlock and EmbeddedResourceBlock alongside TextContentBlock to test rich resource content blocks in tool results.")]
    public static CallToolResult TestResourceBlocks()
    {
        return new CallToolResult
        {
            Content =
            [
                new TextContentBlock { Text = "Returned a ResourceLinkBlock (test://info) and an EmbeddedResourceBlock (test://embedded/sample.txt)." },
                new ResourceLinkBlock
                {
                    Uri = "test://info",
                    Name = "test_mcp_info",
                    Title = "TestMCP Server Info",
                    Description = "Linked server info JSON resource.",
                    MimeType = "application/json",
                    Icons =
                    [
                        new Icon
                        {
                            Source = TestServerState.TealPngDataUri,
                            MimeType = "image/png",
                            Sizes = ["64x64"]
                        }
                    ]
                },
                new EmbeddedResourceBlock
                {
                    Resource = new TextResourceContents
                    {
                        Uri = "test://embedded/sample.txt",
                        MimeType = "text/plain",
                        Text = "Embedded resource content delivered inline inside CallToolResult."
                    }
                }
            ]
        };
    }

    [McpServerTool(Name = "test_mcp_content_annotations", Title = "Test MCP Content Block Annotations", ReadOnly = true)]
    [Description("Returns multiple TextContentBlocks with audience (user vs assistant), priority, and lastModified annotations.")]
    public static CallToolResult TestContentAnnotations()
    {
        var now = DateTimeOffset.UtcNow;
        return new CallToolResult
        {
            Content =
            [
                new TextContentBlock
                {
                    Text = "[AUDIENCE=USER_ONLY, PRIORITY=1.0] This note is intended for the human user.",
                    Annotations = new Annotations
                    {
                        Audience = [Role.User],
                        Priority = 1.0f,
                        LastModified = now
                    }
                },
                new TextContentBlock
                {
                    Text = "[AUDIENCE=ASSISTANT_ONLY, PRIORITY=0.9] This note is intended for the AI assistant.",
                    Annotations = new Annotations
                    {
                        Audience = [Role.Assistant],
                        Priority = 0.9f,
                        LastModified = now
                    }
                },
                new TextContentBlock
                {
                    Text = "[AUDIENCE=BOTH, PRIORITY=0.5] Shared diagnostic summary for both user and assistant.",
                    Annotations = new Annotations
                    {
                        Audience = [Role.User, Role.Assistant],
                        Priority = 0.5f,
                        LastModified = now
                    }
                }
            ]
        };
    }

    [McpServerTool(Name = "test_mcp_error", Title = "Test MCP Error Handling", ReadOnly = true)]
    [Description("Tests tool-level error (isError=true) vs JSON-RPC protocol error (McpProtocolException).")]
    public static CallToolResult TestError(
        [Description("Error mode: 'tool_error' (returns CallToolResult with IsError=true) or 'protocol_error' (throws McpProtocolException).")] string mode = "tool_error")
    {
        if (string.Equals(mode, "protocol_error", StringComparison.OrdinalIgnoreCase))
        {
            throw new McpProtocolException("Simulated JSON-RPC protocol error (InvalidParams) from test_mcp_error.", McpErrorCode.InvalidParams);
        }

        return new CallToolResult
        {
            IsError = true,
            Content =
            [
                new TextContentBlock
                {
                    Text = "Simulated tool execution error (isError: true). The client should pass this error back to the model."
                }
            ]
        };
    }

    [McpServerTool(Name = "test_mcp_dynamic_tool", Title = "Test MCP Dynamic Tool ListChanged", ReadOnly = false, Idempotent = true)]
    [Description("Adds or removes 'test_mcp_dynamic_ping' at runtime to trigger notifications/tools/list_changed and test whether the client refreshes its tool list dynamically.")]
    public static string TestDynamicTool(
        McpServer server,
        [Description("Action: 'enable' (add tool), 'disable' (remove tool), or 'status'.")] string action = "enable")
    {
        var collection = server.ServerOptions.ToolCollection;
        if (collection == null)
        {
            return JsonSerializer.Serialize(new
            {
                test = "dynamic-list-changed",
                supported = false,
                error = "ServerOptions.ToolCollection is null."
            }, JsonOptions);
        }

        var normalized = action.Trim().ToLowerInvariant();
        if (normalized == "enable")
        {
            var dynamicTool = McpServerTool.Create(
                () => JsonSerializer.Serialize(new { dynamicTool = TestServerState.DynamicToolName, ok = true, utc = DateTime.UtcNow }, JsonOptions),
                new McpServerToolCreateOptions
                {
                    Name = TestServerState.DynamicToolName,
                    Title = "Dynamic Ping Tool",
                    Description = "Dynamically registered tool for testing notifications/tools/list_changed.",
                    ReadOnly = true
                });

            var added = collection.TryAdd(dynamicTool);
            return JsonSerializer.Serialize(new
            {
                test = "dynamic-list-changed",
                action = "enable",
                changed = added,
                dynamicToolPresent = collection.TryGetPrimitive(TestServerState.DynamicToolName, out _),
                totalToolCount = collection.Count,
                note = added
                    ? "Added test_mcp_dynamic_ping and emitted notifications/tools/list_changed."
                    : "test_mcp_dynamic_ping was already present."
            }, JsonOptions);
        }

        if (normalized == "disable")
        {
            var removed = collection.TryGetPrimitive(TestServerState.DynamicToolName, out var existing) && collection.Remove(existing);
            return JsonSerializer.Serialize(new
            {
                test = "dynamic-list-changed",
                action = "disable",
                changed = removed,
                dynamicToolPresent = collection.TryGetPrimitive(TestServerState.DynamicToolName, out _),
                totalToolCount = collection.Count,
                note = removed
                    ? "Removed test_mcp_dynamic_ping and emitted notifications/tools/list_changed."
                    : "test_mcp_dynamic_ping was not present."
            }, JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            test = "dynamic-list-changed",
            action = "status",
            dynamicToolPresent = collection.TryGetPrimitive(TestServerState.DynamicToolName, out _),
            totalToolCount = collection.Count
        }, JsonOptions);
    }

    [McpServerTool(Name = "test_mcp_counter_bump", Title = "Bump Counter & Notify Subscribers", ReadOnly = false)]
    [Description("Increments the test://counter resource and sends notifications/resources/updated to test resource subscriptions.")]
    public static async Task<string> BumpCounterAsync(
        McpServer server,
        CancellationToken cancellationToken = default)
    {
        var (value, updatedAtUtc) = TestServerState.BumpCounter();
        var wasSubscribed = TestServerState.SubscribedResources.ContainsKey(TestServerState.CounterResourceUri);

        await server.SendNotificationAsync(
            NotificationMethods.ResourceUpdatedNotification,
            new ResourceUpdatedNotificationParams { Uri = TestServerState.CounterResourceUri },
            cancellationToken: cancellationToken);

        return JsonSerializer.Serialize(new
        {
            test = "resource-subscription",
            uri = TestServerState.CounterResourceUri,
            counter = value,
            updatedAtUtc,
            wasSubscribed,
            notificationSent = true
        }, JsonOptions);
    }

    [McpServerTool(Name = "test_mcp_icons", Title = "Test MCP Icons (SEP-973)", ReadOnly = true, IconSource = TestServerState.TealPngDataUri)]
    [Description("Tool with an embedded PNG data-URI icon (SEP-973) to test whether the client renders ServerInfo/Tool/Resource/Prompt icons.")]
    public static string TestIcons(McpServer server)
    {
        return JsonSerializer.Serialize(new
        {
            test = "icons",
            serverHasIcon = server.ServerOptions.ServerInfo?.Icons?.Count > 0,
            iconMimeType = "image/png",
            iconSize = "64x64",
            primitivesWithIcons = new[]
            {
                "ServerInfo (DynamicsCrm.DevKit.TestMCP)",
                "Tools: test_mcp_capabilities, test_mcp_icons",
                "Prompts: test_mcp_prompt, test_mcp_prompt_multi",
                "Resources: ui://test-mcp/dialog.html, test://info, test://echo/{message}, test://counter, test://logo.png"
            }
        }, JsonOptions);
    }

    [McpServerTool(Name = "test_mcp_task", Title = "Test MCP Task (SEP-2663)", ReadOnly = true)]
    [Description("Tests the MCP Tasks extension (io.modelcontextprotocol/tasks) by executing a short multi-step async workload with McpTaskExecutionMode.Optional.")]
    public static async Task<string> TestTaskAsync(
        McpServer server,
        RequestContext<CallToolRequestParams> context,
        [Description("Number of steps (1-10, default 3).")] int steps = 3,
        [Description("Delay per step in milliseconds (100-5000, default 1000).")] int delayMs = 1000,
        CancellationToken cancellationToken = default)
    {
        steps = Math.Clamp(steps, 1, 10);
        delayMs = Math.Clamp(delayMs, 100, 5000);
        var token = context.Params?.ProgressToken;
        var sw = Stopwatch.StartNew();

        for (var i = 1; i <= steps; i++)
        {
            await Task.Delay(delayMs, cancellationToken);
            if (token.HasValue)
            {
                await server.SendNotificationAsync(
                    NotificationMethods.ProgressNotification,
                    new ProgressNotificationParams
                    {
                        ProgressToken = token.Value,
                        Progress = new ProgressNotificationValue
                        {
                            Progress = i,
                            Total = steps,
                            Message = $"MCP Task step {i}/{steps}"
                        }
                    },
                    cancellationToken: cancellationToken);
            }
        }

        sw.Stop();
        return JsonSerializer.Serialize(new
        {
            test = "mcp-task",
            steps,
            delayMs,
            elapsedMs = sw.ElapsedMilliseconds,
            clientDeclaredTasksExtension = server.ClientCapabilities?.Extensions?.ContainsKey("io.modelcontextprotocol/tasks") == true
        }, JsonOptions);
    }

    public sealed record OutputSchemaSample(
        string Status,
        int ItemCount,
        string[] Tags,
        DateTime GeneratedAtUtc);

    public sealed record StructuredContentProbe(
        string Mode,
        string SecretToken,
        string[] Items,
        string Note,
        DateTime GeneratedAtUtc);

    [McpServerTool(
        Name = "test_mcp_output_schema",
        Title = "Test MCP OutputSchema",
        ReadOnly = true,
        UseStructuredContent = true,
        OutputSchemaType = typeof(OutputSchemaSample))]
    [Description("Tests MCP tools/list outputSchema and structuredContent return values (returns POCO, so SDK auto-populates both content[].text and structuredContent).")]
    public static OutputSchemaSample TestOutputSchema() =>
        new("ok", 3, ["mcp", "outputSchema", "structuredContent"], DateTime.UtcNow);

    [McpServerTool(
        Name = "test_mcp_structured_content",
        Title = "Test MCP StructuredContent (No OutputSchema)",
        ReadOnly = true)]
    [Description("Tests whether the client passes CallToolResult.structuredContent to the model when the secret token is NOT duplicated in content[].text (no outputSchema declared). Modes: 'split' (short text summary + structuredContent) or 'structured_only' (empty content[] + structuredContent).")]
    public static CallToolResult TestStructuredContent(
        [Description("Mode: 'split' (default: short summary in content[].text, secretToken ONLY in structuredContent) or 'structured_only' (empty content[], secretToken ONLY in structuredContent).")] string mode = "split")
    {
        var isStructuredOnly = string.Equals(mode, "structured_only", StringComparison.OrdinalIgnoreCase);
        var probe = new StructuredContentProbe(
            Mode: isStructuredOnly ? "structured_only" : "split",
            SecretToken: isStructuredOnly ? "SC-ONLY-TOKEN-9002" : "SC-SPLIT-TOKEN-9001",
            Items: isStructuredOnly ? ["delta", "epsilon"] : ["alpha", "beta", "gamma"],
            Note: isStructuredOnly
                ? "content[] is empty; secretToken exists ONLY in structuredContent."
                : "content[].text has only a short summary; secretToken exists ONLY in structuredContent.",
            GeneratedAtUtc: DateTime.UtcNow);

        return new CallToolResult
        {
            Content = isStructuredOnly
                ? []
                : [new TextContentBlock { Text = "[Summary] Text content has NO secret token. Read structuredContent.secretToken to verify structuredContent support." }],
            StructuredContent = JsonSerializer.SerializeToElement(probe, JsonSerializerOptions.Web)
        };
    }

    [McpServerTool(
        Name = "test_mcp_structured_content_schema",
        Title = "Test MCP StructuredContent (With OutputSchema)",
        ReadOnly = true,
        UseStructuredContent = true,
        OutputSchemaType = typeof(StructuredContentProbe))]
    [Description("Tests whether the client passes CallToolResult.structuredContent to the model when outputSchema IS declared in tools/list, while secretToken is NOT duplicated in content[].text. Modes: 'split' or 'structured_only'.")]
    public static CallToolResult TestStructuredContentWithSchema(
        [Description("Mode: 'split' (default: short summary in content[].text, secretToken ONLY in structuredContent) or 'structured_only' (empty content[], secretToken ONLY in structuredContent).")] string mode = "split")
    {
        var isStructuredOnly = string.Equals(mode, "structured_only", StringComparison.OrdinalIgnoreCase);
        var probe = new StructuredContentProbe(
            Mode: isStructuredOnly ? "structured_only_with_schema" : "split_with_schema",
            SecretToken: isStructuredOnly ? "SC-SCHEMA-ONLY-TOKEN-9004" : "SC-SCHEMA-SPLIT-TOKEN-9003",
            Items: isStructuredOnly ? ["three", "four"] : ["one", "two"],
            Note: isStructuredOnly
                ? "Tool declares outputSchema; content[] is empty; secretToken exists ONLY in structuredContent."
                : "Tool declares outputSchema; content[].text has only a short summary; secretToken exists ONLY in structuredContent.",
            GeneratedAtUtc: DateTime.UtcNow);

        return new CallToolResult
        {
            Content = isStructuredOnly
                ? []
                : [new TextContentBlock { Text = "[Summary] Tool with outputSchema. Text content has NO secret token. Read structuredContent.secretToken to verify structuredContent support." }],
            StructuredContent = JsonSerializer.SerializeToElement(probe, JsonSerializerOptions.Web)
        };
    }
}
