using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Models
{
    internal sealed class GetSolutionComponentsResult
    {
        [JsonPropertyName("solution")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SolutionInfoEntry Solution { get; set; }

        [JsonPropertyName("totalComponents")]
        public int TotalComponents { get; set; }

        [JsonPropertyName("componentTypes")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<int> ComponentTypes { get; set; }

        [JsonPropertyName("includeActiveLayers")]
        public bool IncludeActiveLayers { get; set; }

        [JsonPropertyName("activeLayersOnly")]
        public bool ActiveLayersOnly { get; set; }

        [JsonPropertyName("activeLayerCount")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ActiveLayerCount { get; set; }

        [JsonPropertyName("fullEntities")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> FullEntities { get; set; }

        [JsonPropertyName("summary")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SolutionComponentSummaryEntry> Summary { get; set; }

        [JsonPropertyName("components")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SolutionComponentEntry> Components { get; set; }

        [JsonPropertyName("filePath")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FilePath { get; set; }

        [JsonPropertyName("truncated")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? Truncated { get; set; }

        [JsonPropertyName("savedToFile")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SavedToFile { get; set; }

        [JsonPropertyName("fileSizeBytes")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? FileSizeBytes { get; set; }

        [JsonPropertyName("countsByComponentType")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, int> CountsByComponentType { get; set; }

        [JsonPropertyName("componentsWithActiveLayer")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ActiveLayerComponentSummary> ComponentsWithActiveLayer { get; set; }

        [JsonPropertyName("componentsTruncated")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? ComponentsTruncated { get; set; }

        [JsonPropertyName("componentsPreviewCount")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ComponentsPreviewCount { get; set; }

        [JsonPropertyName("solutionMatches")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SolutionMatchEntry> SolutionMatches { get; set; }
    }

    internal sealed class ActiveLayerComponentSummary
    {
        [JsonPropertyName("objectId")]
        public string ObjectId { get; set; }

        [JsonPropertyName("componentType")]
        public int ComponentType { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; }
    }
}
