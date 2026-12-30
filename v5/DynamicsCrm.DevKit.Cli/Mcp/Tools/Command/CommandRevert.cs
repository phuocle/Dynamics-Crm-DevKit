#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools
{
    public partial class ManageCommandTool
    {
        private CallToolResult HandleRevert(string commandId, string solutionName)
        {
            if (string.IsNullOrWhiteSpace(commandId))
                return Error("id (command_id) is required for action='revert'.",
                    "Pass the managed appaction GUID. Use manage_commanding(resource='command', action='list') to find command IDs.");
            if (!Guid.TryParse(commandId.Trim(), out var cmdGuid) || cmdGuid == Guid.Empty)
                return Error($"'{commandId.Trim()}' is not a valid GUID.",
                    "Pass a non-empty appaction GUID.");

            var (resolvedSolutionUniqueName, solErr) = ResolveSolutionUniqueName(solutionName);
            if (solErr != null)
                return solErr;

            var existing = RetrieveAppActionOrNull(cmdGuid, "name", "buttonlabeltext", "ismanaged", "contextvalue");
            if (existing == null)
                return Error($"Command '{cmdGuid:D}' not found.",
                    "Use manage_commanding(resource='command', action='list') to find valid command IDs.");

            if (existing.GetAttributeValue<bool?>("ismanaged") != true)
                return Error($"Command '{cmdGuid:D}' is unmanaged and cannot be reverted with RemoveActiveCustomizations.",
                    "Use manage_commanding(resource='command', action='delete') to remove an unmanaged command.");

            var cmdLabel = existing.GetAttributeValue<string>("buttonlabeltext")
                ?? existing.GetAttributeValue<string>("name")
                ?? cmdGuid.ToString("D");
            var contextEntity = existing.GetAttributeValue<string>("contextvalue");

            if (_options.DryRun)
            {
                return DryRun(
                    $"Would revert active customizations on managed appaction '{cmdLabel}' ({cmdGuid:D}).",
                    new ManageCommandResult
                    {
                        Action = "revert",
                        Status = "not_executed",
                        CommandId = cmdGuid.ToString("D"),
                        Message = "The active layer was not removed.",
                        SolutionName = resolvedSolutionUniqueName
                    });
            }

            if (!string.IsNullOrWhiteSpace(resolvedSolutionUniqueName))
            {
                var solQuery = new QueryExpression("solution")
                {
                    NoLock = true,
                    ColumnSet = new ColumnSet("solutionid"),
                    TopCount = 1
                };
                solQuery.Criteria.AddCondition("uniquename", ConditionOperator.Equal, resolvedSolutionUniqueName);
                var sol = _orgService.RetrieveMultiple(solQuery)?.Entities?.FirstOrDefault();
                var (appActionType, _) = SolutionComponentDefinitions.ResolveType(_orgService, "appaction");
                if (sol != null && appActionType > 0)
                {
                    var memberQuery = new QueryExpression("solutioncomponent")
                    {
                        NoLock = true,
                        ColumnSet = new ColumnSet("solutioncomponentid"),
                        TopCount = 1
                    };
                    memberQuery.Criteria.AddCondition("solutionid", ConditionOperator.Equal, sol.Id);
                    memberQuery.Criteria.AddCondition("objectid", ConditionOperator.Equal, cmdGuid);
                    if (_orgService.RetrieveMultiple(memberQuery)?.Entities?.Count > 0)
                    {
                        SolutionComponentCreateHelper.RemoveExistingComponent(
                            _context, _orgService, cmdGuid, appActionType, resolvedSolutionUniqueName);
                    }
                }
            }

            var revertReq = new OrganizationRequest("RemoveActiveCustomizations")
            {
                ["SolutionComponentName"] = "appaction",
                ["ComponentId"] = cmdGuid
            };
            MetadataRetryHelper.RetryOnLockContention<object>(() =>
            {
                DataverseMutationExecutor.Execute(_context, _orgService, revertReq);
                return null!;
            }, "RemoveActiveCustomizations");

            var published = string.IsNullOrWhiteSpace(contextEntity) ||
                PublishHelper.PublishEntity(_context, _orgService, contextEntity);

            var result = new ManageCommandResult
            {
                Action = "revert",
                Status = PublishHelper.Status(published, "reverted"),
                CommandId = cmdGuid.ToString("D"),
                Message = $"Reverted active customizations on managed command '{cmdLabel}' ({cmdGuid:D}).",
                SolutionName = resolvedSolutionUniqueName
            };

            if (PublishHelper.Failed(published))
                return Partial($"Reverted '{cmdLabel}' ({cmdGuid:D}), but publishing table '{contextEntity}' failed. Retry with manage_admin(resource='publish').", result);

            if (!published)
                result.Message += " " + PublishHelper.Skipped;
            return Success(result.Message, result);
        }
    }
}
