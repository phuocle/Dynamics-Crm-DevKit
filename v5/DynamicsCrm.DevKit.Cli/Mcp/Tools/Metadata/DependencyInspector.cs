#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Metadata
{
    internal static class DependencyInspector
    {
        internal static CallToolResult Inspect(IOrganizationService orgService, int componentType, Guid objectId, string mode)
        {
            try
            {
                var response = mode switch
                {
                    "for_delete" => RetrieveForDelete(orgService, componentType, objectId),
                    "dependent" => ((RetrieveDependentComponentsResponse)orgService.Execute(
                        new RetrieveDependentComponentsRequest { ComponentType = componentType, ObjectId = objectId })).EntityCollection,
                    "required" => ((RetrieveRequiredComponentsResponse)orgService.Execute(
                        new RetrieveRequiredComponentsRequest { ComponentType = componentType, ObjectId = objectId })).EntityCollection,
                    _ => throw new ArgumentOutOfRangeException(nameof(mode))
                };

                var dependencies = response.Entities.Select(Describe).ToArray();

                const int offloadThreshold = 100;
                const int previewCount = 50;
                if (dependencies.Length > offloadThreshold)
                {
                    var outputDir = DevKitWorkspaceHelper.GetResourceDirectory(null, "default", "dependencies");
                    var fullJson = System.Text.Json.JsonSerializer.Serialize(
                        new { mode, componentType, objectId, count = dependencies.Length, hasMore = response.MoreRecords, dependencies },
                        new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                    var filePath = DevKitWorkspaceHelper.WriteUniqueBackupText(outputDir, objectId, $"{mode}.json", fullJson);
                    var preview = dependencies.Take(previewCount).ToArray();
                    return McpToolResults.Success(
                        $"Found {dependencies.Length} dependencies for component {objectId:D} (type {componentType}, mode {mode}; full list written to '{filePath}', showing first {preview.Length} inline).",
                        new { mode, componentType, objectId, count = dependencies.Length, hasMore = response.MoreRecords, truncated = true, filePath, dependencies = preview },
                        hint: McpFileOffloadHint.InspectFile(filePath));
                }

                return McpToolResults.Success(
                    $"Found {dependencies.Length} dependencies for component {objectId:D} (type {componentType}, mode {mode}).",
                    new { mode, componentType, objectId, count = dependencies.Length, hasMore = response.MoreRecords, dependencies });
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResults.ThrowExceptionFriendly(ex);
            }
        }

        internal static EntityCollection RetrieveForDelete(IOrganizationService orgService, int componentType, Guid objectId) =>
            ((RetrieveDependenciesForDeleteResponse)orgService.Execute(
                new RetrieveDependenciesForDeleteRequest { ComponentType = componentType, ObjectId = objectId })).EntityCollection
                ?? throw new InvalidOperationException("Dataverse did not return a deletion dependency collection.");

        internal static object Describe(Entity row) => new
        {
            dependencyId = row.Id == Guid.Empty ? (Guid?)null : row.Id,
            dependencyType = row.GetAttributeValue<OptionSetValue>("dependencytype")?.Value,
            dependent = ReadComponent(row, "dependent"),
            required = ReadComponent(row, "required")
        };

        private static object ReadComponent(Entity row, string side)
        {
            var typeAttribute = side + "componenttype";
            var type = row.GetAttributeValue<OptionSetValue>(typeAttribute)?.Value;
            return new
            {
                objectId = row.GetAttributeValue<Guid?>(side + "componentobjectid"),
                componentType = type,
                componentTypeName = row.FormattedValues.TryGetValue(typeAttribute, out var label)
                    ? label
                    : type is int code ? SolutionComponentDefinitions.FixedTypeNames.GetValueOrDefault(code) : null,
                parentId = row.GetAttributeValue<Guid?>(side + "componentparentid"),
                baseSolutionId = row.GetAttributeValue<Guid?>(side + "componentbasesolutionid")
            };
        }
    }
}
