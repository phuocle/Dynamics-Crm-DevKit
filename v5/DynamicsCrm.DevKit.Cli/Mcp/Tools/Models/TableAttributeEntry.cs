using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Models
{
    internal sealed class TableAttributeEntry
    {
        [JsonPropertyName("logicalName")]
        public string LogicalName { get; set; }

        [JsonPropertyName("schemaName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SchemaName { get; set; }

        [JsonPropertyName("type")]
        public string Type { get; set; }

        /// <summary>
        /// Simple boolean: is the field required (system or application)?
        /// Always emitted in compact/standard/full so AI can decide which fields to populate.
        /// True when <c>RequiredLevel</c> is <c>SystemRequired</c> or <c>ApplicationRequired</c>.
        /// </summary>
        [JsonPropertyName("required")]
        public bool Required { get; set; }

        [JsonPropertyName("requiredLevel")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RequiredLevel { get; set; }

        [JsonPropertyName("isValidForCreate")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsValidForCreate { get; set; }

        [JsonPropertyName("isValidForUpdate")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsValidForUpdate { get; set; }

        [JsonPropertyName("displayName")]
        public string DisplayName { get; set; }

        // ── Clone-friendly detail fields (populated only in detail mode) ──

        [JsonPropertyName("description")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Description { get; set; }

        [JsonPropertyName("maxLength")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? MaxLength { get; set; }

        [JsonPropertyName("canStoreFullImage")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? CanStoreFullImage { get; set; }

        [JsonPropertyName("isPrimaryImage")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsPrimaryImage { get; set; }

        [JsonPropertyName("minValue")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? MinValue { get; set; }

        [JsonPropertyName("maxValue")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? MaxValue { get; set; }

        [JsonPropertyName("precision")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Precision { get; set; }

        [JsonPropertyName("precisionSource")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? PrecisionSource { get; set; }

        [JsonPropertyName("format")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Format { get; set; }

        /// <summary>
        /// Autonumber pattern for string columns (SDK <c>AutoNumberFormat</c>).
        /// Null when the column is a plain text string. Pass it to manage_column's
        /// <c>auto_number_format</c> to clone or change the pattern; seed with
        /// <c>auto_number_seed</c> (environment-only, not in solutions).
        /// </summary>
        [JsonPropertyName("autoNumberFormat")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string AutoNumberFormat { get; set; }

        [JsonPropertyName("behavior")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Behavior { get; set; }

        [JsonPropertyName("trueLabel")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string TrueLabel { get; set; }

        [JsonPropertyName("falseLabel")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FalseLabel { get; set; }

        [JsonPropertyName("lookupTargets")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string> LookupTargets { get; set; }

        [JsonPropertyName("globalOptionSetName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string GlobalOptionSetName { get; set; }

        [JsonPropertyName("isGlobalOptionSet")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsGlobal { get; set; }

        [JsonPropertyName("options")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ChoiceOptionItem> Options { get; set; }

        [JsonPropertyName("isAuditEnabled")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsAuditEnabled { get; set; }

        /// <summary>
        /// Whether the attribute appears in Advanced Find (SDK
        /// <c>IsValidForAdvancedFind</c>, a BooleanManagedProperty — emits its inner Value).
        /// Toggled by the "Searchable"/"Enable for Advanced Find" checkbox in Power Apps UI.
        /// </summary>
        [JsonPropertyName("isValidForAdvancedFind")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsValidForAdvancedFind { get; set; }

        /// <summary>
        /// Whether field-level security is enabled on the attribute (SDK <c>IsSecured</c>).
        /// </summary>
        [JsonPropertyName("isSecured")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsSecured { get; set; }

        /// <summary>
        /// Whether the attribute is enabled for sorting in views (SDK
        /// <c>IsSortableEnabled</c>, a BooleanManagedProperty — emits its inner Value).
        /// Toggled by the "Sortable" checkbox in Power Apps column UI.
        /// </summary>
        [JsonPropertyName("isSortable")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsSortable { get; set; }

        /// <summary>
        /// Whether the attribute is enabled for global filtering in Interactive Dashboards (SDK
        /// <c>IsGlobalFilterEnabled</c>, a BooleanManagedProperty — emits its inner Value).
        /// </summary>
        [JsonPropertyName("isGlobalFilterEnabled")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsGlobalFilterEnabled { get; set; }

        // ── Formula & AI Prompt / Virtual Table fields ──

        [JsonPropertyName("sourceType")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string SourceType { get; set; }

        /// <summary>
        /// True when the column is a Dataverse AI Prompt Column (<c>SourceType == 4</c>).
        /// Omitted (null) for non-prompt columns.
        /// </summary>
        [JsonPropertyName("isPromptColumn")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsPromptColumn { get; set; }

        /// <summary>
        /// External column name mapped on Virtual Table attributes (<c>AttributeMetadata.ExternalName</c>).
        /// Omitted (null) for standard and elastic tables.
        /// </summary>
        [JsonPropertyName("externalName")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ExternalName { get; set; }

        /// <summary>
        /// Default value emitted ONLY when the attribute actually has one. Applies to
        /// the three Dataverse attribute kinds that expose a default-value property:
        /// - Boolean  → <c>true</c>/<c>false</c> (from <c>BooleanAttributeMetadata.DefaultValue</c>)
        /// - Picklist  → option integer value (from <c>PicklistAttributeMetadata.DefaultFormValue</c>)
        /// - Status    → option integer value (from <c>StatusAttributeMetadata.DefaultFormValue</c>)
        /// No default configured (or non-applicable kinds like State / MultiSelect /
        /// string / lookup / …) → the property is omitted entirely from the JSON.
        /// </summary>
        [JsonPropertyName("defaultValue")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public object DefaultValue { get; set; }

        /// <summary>
        /// Source reference for cloning a formula column, formatted as
        /// <c>entityLogicalName:attributeLogicalName</c>. Pass this reference to
        /// <c>manage_column</c> as <c>formula_definition</c>.
        /// </summary>
        [JsonPropertyName("formulaDefinition")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FormulaDefinition { get; set; }

        /// <summary>
        /// Exact Dataverse formula definition for a formula column in full detail.
        /// An unset definition is represented by an empty string.
        /// </summary>
        [JsonPropertyName("rawFormulaDefinition")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string RawFormulaDefinition { get; set; }

        [JsonPropertyName("formulaExpression")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FormulaExpression { get; set; }

        /// <summary>
        /// Human-readable DSL decompiled from a Calculated (<c>SourceType == 1</c>) or
        /// Rollup (<c>SourceType == 2</c>) Column's XAML definition. Omitted when empty or for other column types.
        /// </summary>
        [JsonPropertyName("formulaText")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string FormulaText { get; set; }

        [JsonPropertyName("formulaDependencies")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public FormulaDependenciesInfo FormulaDependencies { get; set; }

        [JsonPropertyName("isAlternateKey")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsAlternateKey { get; set; }
    }

    internal sealed class FormulaDependenciesInfo
    {
        [JsonPropertyName("byTable")]
        public List<FormulaTableDependency> ByTable { get; set; } = new();

        [JsonPropertyName("timeDependent")]
        public bool TimeDependent { get; set; }

        [JsonPropertyName("hasCrossTableDependencies")]
        public bool HasCrossTableDependencies { get; set; }
    }

    internal sealed class FormulaTableDependency
    {
        [JsonPropertyName("table")]
        public string Table { get; set; }

        [JsonPropertyName("viaLookup")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string ViaLookup { get; set; }

        [JsonPropertyName("columns")]
        public List<string> Columns { get; set; } = new();
    }
}
