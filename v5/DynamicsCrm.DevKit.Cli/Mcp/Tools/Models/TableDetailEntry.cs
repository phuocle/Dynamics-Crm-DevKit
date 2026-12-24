using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Models
{
    internal sealed class TableDetailEntry
    {
        [JsonPropertyName("logicalName")]
        public string LogicalName { get; set; }

        [JsonPropertyName("schemaName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SchemaName { get; set; }

        [JsonPropertyName("displayName")]
        public string DisplayName { get; set; }

        [JsonPropertyName("ownershipType")]
        public string OwnershipType { get; set; }

        [JsonPropertyName("tableType")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TableType { get; set; }

        [JsonPropertyName("dataSourceId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? DataSourceId { get; set; }

        [JsonPropertyName("dataProviderId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? DataProviderId { get; set; }

        [JsonPropertyName("virtual_events")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public JsonObject VirtualEvents { get; set; }

        [JsonPropertyName("externalName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ExternalName { get; set; }

        [JsonPropertyName("externalCollectionName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ExternalCollectionName { get; set; }

        [JsonPropertyName("isCustom")]
        public bool IsCustom { get; set; }

        [JsonPropertyName("isActivity")]
        public bool IsActivity { get; set; }

        [JsonPropertyName("capabilitiesSource")]
        public string CapabilitiesSource => "published";

        [JsonPropertyName("draftCapabilities")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, bool?> DraftCapabilities { get; set; }

        [JsonPropertyName("pendingPublish")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[] PendingPublish { get; set; }

        [JsonPropertyName("capabilities")]
        public Dictionary<string, bool?> Capabilities { get; set; }

        [JsonPropertyName("isAuditEnabled")]
        public bool IsAuditEnabled { get; set; }

        [JsonPropertyName("isInteractionCentricEnabled")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsInteractionCentricEnabled { get; set; }

        [JsonPropertyName("enforceStateTransitions")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? EnforceStateTransitions { get; set; }

        [JsonPropertyName("tableOptionsSource")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TableOptionsSource { get; set; }

        [JsonPropertyName("tableOptions")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TableOptionsEntry TableOptions { get; set; }

        [JsonPropertyName("draftTableOptions")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TableOptionsEntry DraftTableOptions { get; set; }

        [JsonPropertyName("pendingOptionChanges")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string[] PendingOptionChanges { get; set; }

        [JsonPropertyName("managedProperties")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, ManagedPropertyEntry> ManagedProperties { get; set; }

        [JsonPropertyName("primaryIdAttribute")]
        public string PrimaryIdAttribute { get; set; }

        [JsonPropertyName("primaryNameAttribute")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string PrimaryNameAttribute { get; set; }

        [JsonPropertyName("metadataId")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Guid? MetadataId { get; set; }

        [JsonPropertyName("entitySetName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string EntitySetName { get; set; }

        [JsonPropertyName("logicalCollectionName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string LogicalCollectionName { get; set; }

        [JsonPropertyName("objectTypeCode")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? ObjectTypeCode { get; set; }

        [JsonPropertyName("attributes")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<TableAttributeEntry> Attributes { get; set; }

        [JsonPropertyName("oneToManyRelationships")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<TableRelationshipEntry> OneToManyRelationships { get; set; }

        [JsonPropertyName("manyToOneRelationships")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<TableRelationshipEntry> ManyToOneRelationships { get; set; }

        [JsonPropertyName("manyToManyRelationships")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<TableManyToManyRelationshipEntry> ManyToManyRelationships { get; set; }

        [JsonPropertyName("alternateKeys")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<TableKeyEntry> AlternateKeys { get; set; }
    }
}
