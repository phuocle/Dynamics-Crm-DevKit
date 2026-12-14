#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Delete;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;

internal sealed partial class UserSettingsWorkflow(
    ConnectionBundle connection, UserSettingsRequest request, string workspace, CancellationToken token,
    Func<ElicitRequestParams, CancellationToken, Task<ElicitResult>>? askUser)
{
    private readonly IOrganizationService orgService = connection.OrgService;
    private readonly UserSettingsFiles files = new(workspace, connection.EnvFolderName);
    private readonly string operation = request.Operation;
    private readonly UserTimeZones zones = new(connection.OrgService, token);
    private WhoAmIResponse who = null!;
    private string? host;
    private bool Dry => connection.Options.DryRun || connection.Context.MutationsBlocked;
    private sealed class Rejected(CallToolResult error) : Exception
    {
        internal CallToolResult Error => error;
    }
    private static void Require(CallToolResult? error)
    {
        if (error != null) throw new Rejected(error);
    }
    private Entity Resolve(string selector)
    {
        token.ThrowIfCancellationRequested();
        Require(UserSettingsOperations.ResolveUser(orgService, selector, out var user));
        return user;
    }
    private Dictionary<string, object?> SourceValues(Entity user)
    {
        var source = orgService.Retrieve("usersettings", user.Id,
            new ColumnSet(request.Names.Select(k => UserSettingsInput.Columns[k]).ToArray()));
        if (source == null || source.Id != user.Id) throw new InvalidDataException($"Missing source settings for '{user.Id}'.");
        var values = new Dictionary<string, object?>();
        Require(new UserSettingsSelection("", request.Names, true).ReadSource(source, values));
        return values;
    }
    private Task<CallToolResult?> Confirm(string description, int count)
    {
        var large = count > 20;
        return InteractiveConfirmation.ConfirmAsync(askUser, !large && connection.Context.BypassElicitation,
            $"Confirm {operation} in '{connection.EnvFolderName}'. {description}" +
            (large ? $" Type {count} to confirm." : ""), "confirmUserSettings", "Confirm user settings operation",
            operation, cancellationToken: token, treatFalseAsDeclined: true,
            requiredTextField: large ? "confirmCount" : null, requiredTextTitle: large ? "Enter the user count" : null,
            expectedTextValue: large ? count.ToString(CultureInfo.InvariantCulture) : null);
    }

    internal async Task<CallToolResult> Run()
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (operation == "list_presets") return ListPresets();
            if (request.Preview && operation is "set" or "copy")
                return await Single().ConfigureAwait(false);
            who = (WhoAmIResponse)orgService.Execute(new WhoAmIRequest());
            if (who.UserId == Guid.Empty) return McpToolResults.Error("WhoAmI did not return a valid caller.");
            host = McpUndoPipeline.ResolveHost(orgService, connection.EnvironmentHost);
            if (operation is "save_preset" or "delete_preset") return await ChangePreset().ConfigureAwait(false);
            if (operation == "undo")
            {
                var path = files.Checked(request.Text("backup_path")!);
                if (!string.Equals(Path.GetFileName(path), "manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    if (request.Bulk) return McpToolResults.Error("targets requires a bulk manifest.");
                    return await Single().ConfigureAwait(false);
                }
                Require(RoleGateHelper.EnsureSystemAdministrator(orgService));
                if (Path.GetFileName(Path.GetDirectoryName(path)) is { Length: 64 } id && id.All(char.IsAsciiHexDigit))
                    return await RunPrepared(id).ConfigureAwait(false);
                return await UndoBatch(path).ConfigureAwait(false);
            }
            if (request.Bulk || operation is "batch_status" or "batch_detail" or "apply_batch" or "resume_batch" ||
                operation == "history" && request.Target == null) Require(RoleGateHelper.EnsureSystemAdministrator(orgService));
            if (operation == "list_targets") return ListTargets();
            if (operation is "validate" or "bulk_compare") return InspectUsers();
            if (operation == "history") return History();
            if (operation is "batch_status" or "batch_detail" or "apply_batch" or "resume_batch")
                return await RunPrepared().ConfigureAwait(false);
            if (operation == "export") return await Export().ConfigureAwait(false);
            return await PlanBatch().ConfigureAwait(false);
        }
        catch (Rejected ex) { return ex.Error; }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return McpToolResults.Error($"Invalid user_setting {operation} request or file: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return McpToolResults.ThrowExceptionFriendly(ex);
        }
    }

    private async Task<CallToolResult> Single()
    {
        var result = await UserSettingsOperations.RunAsync(connection, request.Legacy!, () => Task.FromResult(workspace),
            token, askUser, request.Preview).ConfigureAwait(false);
        if (!request.Preview || result.IsError == true) return result;
        var data = result.StructuredContent!.Value;
        var changes = data.GetProperty("changes");
        var count = changes.GetArrayLength();
        return McpToolResults.Success($"Previewed {count} changes.", new
        {
            action = "preview", operation, status = "preview",
            counts = new { totalUsers = 1, usersWithChanges = count > 0 ? 1 : 0, unchanged = count > 0 ? 0 : 1, totalChanges = count, blockedUsers = 0 },
            items = new[] { new { user = data.GetProperty("targetUser"), status = count > 0 ? "would_update" : "no_changes", changes } }
        });
    }
}
