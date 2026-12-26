#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.CanvasApp
{
    internal sealed record CanvasAppExtractResult(
        Guid CanvasAppId,
        string Name,
        string DisplayName,
        int CanvasAppType,
        string Kind,
        bool IsManaged,
        string? Description,
        string? DatabaseReferencesJson,
        string? ConnectionReferencesJson,
        string? CdsDependenciesJson,
        byte[] MsappBytes,
        string? FileName);

    /// <summary>
    /// Extracts Canvas App (0), Component Library (1), and Custom Page (2) metadata
    /// along with the full .msapp package from canvasapp.document via Dataverse file block download.
    /// </summary>
    internal static class CanvasAppExtractor
    {
        private static readonly ColumnSet ReadColumns = new(
            "canvasappid",
            "name",
            "displayname",
            "canvasapptype",
            "ismanaged",
            "description",
            "databasereferences",
            "connectionreferences",
            "cdsdependencies");

        public static string MapKind(int canvasAppType) => canvasAppType switch
        {
            0 => "canvas_app",
            1 => "component_library",
            2 => "custom_page",
            3 => "generative_page",
            _ => $"unknown({canvasAppType})"
        };

        public static CanvasAppExtractResult Extract(IOrganizationService orgService, Guid canvasAppId)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (canvasAppId == Guid.Empty)
                throw new ArgumentException("canvasAppId cannot be empty.", nameof(canvasAppId));

            var entity = orgService.Retrieve("canvasapp", canvasAppId, ReadColumns)
                ?? throw new InvalidOperationException($"CanvasApp '{canvasAppId:D}' was not found.");

            return BuildExtractResult(orgService, entity);
        }

        public static CanvasAppExtractResult ExtractByName(IOrganizationService orgService, string name)
        {
            ArgumentNullException.ThrowIfNull(orgService);
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("name is required.", nameof(name));

            var trimmed = name.Trim();
            var query = new QueryExpression("canvasapp")
            {
                NoLock = true,
                TopCount = 1,
                ColumnSet = ReadColumns,
                Criteria = new FilterExpression
                {
                    Conditions = { new ConditionExpression("name", ConditionOperator.Equal, trimmed) }
                }
            };

            var entity = orgService.RetrieveMultiple(query)?.Entities?.FirstOrDefault()
                ?? throw new InvalidOperationException($"CanvasApp with name '{trimmed}' was not found.");

            return BuildExtractResult(orgService, entity);
        }

        public static string SaveToDirectory(CanvasAppExtractResult extracted, string outputDirectory)
        {
            ArgumentNullException.ThrowIfNull(extracted);
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("outputDirectory is required.", nameof(outputDirectory));

            Directory.CreateDirectory(outputDirectory);
            var safeName = SanitizeFileName(extracted.Name);
            var msappPath = Path.Combine(outputDirectory, $"{safeName}.msapp");
            File.WriteAllBytes(msappPath, extracted.MsappBytes);

            var metaPath = Path.Combine(outputDirectory, $"{safeName}.meta.json");
            var metaJson = JsonSerializer.Serialize(new
            {
                extracted.CanvasAppId,
                extracted.Name,
                extracted.DisplayName,
                extracted.CanvasAppType,
                extracted.Kind,
                extracted.IsManaged,
                extracted.Description,
                extracted.DatabaseReferencesJson,
                extracted.ConnectionReferencesJson,
                extracted.CdsDependenciesJson,
                msappFile = Path.GetFileName(msappPath),
                msappBytes = extracted.MsappBytes.Length
            }, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(metaPath, metaJson);

            return msappPath;
        }

        private static string SanitizeFileName(string name)
        {
            var invalid = new System.Collections.Generic.HashSet<char>(Path.GetInvalidFileNameChars())
            {
                '<', '>', ':', '"', '/', '\\', '|', '?', '*'
            };
            var chars = name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            var cleaned = new string(chars).Trim('.');
            return string.IsNullOrWhiteSpace(cleaned) ? "canvasapp" : cleaned;
        }

        private static CanvasAppExtractResult BuildExtractResult(IOrganizationService orgService, Entity entity)
        {
            var typeVal = entity.GetAttributeValue<OptionSetValue>("canvasapptype")?.Value ?? -1;
            var appName = entity.GetAttributeValue<string>("name")?.Trim() ?? entity.Id.ToString("D");
            var displayName = entity.GetAttributeValue<string>("displayname")?.Trim() ?? appName;

            var (data, fileName) = FileColumnTransferHelper.Download(
                orgService,
                new EntityReference("canvasapp", entity.Id),
                "document");

            return new CanvasAppExtractResult(
                CanvasAppId: entity.Id,
                Name: appName,
                DisplayName: displayName,
                CanvasAppType: typeVal,
                Kind: MapKind(typeVal),
                IsManaged: entity.GetAttributeValue<bool>("ismanaged"),
                Description: entity.GetAttributeValue<string>("description"),
                DatabaseReferencesJson: entity.GetAttributeValue<string>("databasereferences"),
                ConnectionReferencesJson: entity.GetAttributeValue<string>("connectionreferences"),
                CdsDependenciesJson: entity.GetAttributeValue<string>("cdsdependencies"),
                MsappBytes: data,
                FileName: fileName);
        }
    }
}
