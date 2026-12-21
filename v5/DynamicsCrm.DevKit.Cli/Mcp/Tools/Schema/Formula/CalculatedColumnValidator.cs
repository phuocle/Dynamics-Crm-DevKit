#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula
{
    internal interface ICalculatedColumnMetadataProvider
    {
        CalcEntityMetadata? GetEntity(string entityLogicalName);
    }

    internal sealed class CalcEntityMetadata
    {
        public required string LogicalName { get; init; }
        public Dictionary<string, CalcColumnMetadata> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class CalcColumnMetadata
    {
        public required string LogicalName { get; init; }
        public required string AttributeType { get; init; } // String, Memo, Integer, BigInt, Decimal, Double, Money, Boolean, DateTime, Picklist, State, Status, Lookup, Customer, Owner, MultiSelectPicklist, Image, File, Uniqueidentifier, ...
        public int? SourceType { get; init; } // 0=Simple, 1=Calculated, 2=Rollup, 3=PowerFx
        public string? FormulaDefinition { get; init; }
        public string? DateTimeBehavior { get; init; } // UserLocal, DateOnly, TimeZoneIndependent
        public string? DateTimeFormat { get; init; }
        public IReadOnlyList<string> LookupTargets { get; init; } = Array.Empty<string>();
        public Dictionary<int, string> Options { get; } = new(); // value -> label
    }

    internal sealed class DataverseCalculatedColumnMetadataProvider(IOrganizationService orgService) : ICalculatedColumnMetadataProvider
    {
        private readonly Dictionary<string, CalcEntityMetadata?> _cache = new(StringComparer.OrdinalIgnoreCase);

        public CalcEntityMetadata? GetEntity(string entityLogicalName)
        {
            if (string.IsNullOrWhiteSpace(entityLogicalName)) return null;
            var key = entityLogicalName.Trim().ToLowerInvariant();
            if (_cache.TryGetValue(key, out var cached))
                return cached;

            try
            {
                var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = key,
                    EntityFilters = EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                });
                var meta = BuildEntityMetadata(resp.EntityMetadata);
                _cache[key] = meta;
                return meta;
            }
            catch
            {
                _cache[key] = null;
                return null;
            }
        }

        internal static CalcEntityMetadata BuildEntityMetadata(EntityMetadata entityMeta)
        {
            var result = new CalcEntityMetadata { LogicalName = entityMeta.LogicalName };
            if (entityMeta.Attributes == null) return result;

            foreach (var attr in entityMeta.Attributes)
            {
                if (string.IsNullOrWhiteSpace(attr.LogicalName)) continue;
                var typeName = ResolveAttributeTypeName(attr);
                string? dtBehavior = null;
                string? dtFormat = null;
                IReadOnlyList<string> targets = Array.Empty<string>();

                if (attr is DateTimeAttributeMetadata dt)
                {
                    dtBehavior = dt.DateTimeBehavior?.Value;
                    dtFormat = dt.Format?.ToString();
                }
                else if (attr is LookupAttributeMetadata lkp && lkp.Targets != null)
                {
                    targets = lkp.Targets.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
                }

                var col = new CalcColumnMetadata
                {
                    LogicalName = attr.LogicalName,
                    AttributeType = typeName,
                    SourceType = attr.SourceType,
                    FormulaDefinition = attr.SourceType is 1 or 2 or 3 ? FormulaColumnSpec.ReadDefinition(attr) : null,
                    DateTimeBehavior = dtBehavior,
                    DateTimeFormat = dtFormat,
                    LookupTargets = targets
                };

                if (attr is EnumAttributeMetadata enumAttr && enumAttr.OptionSet?.Options != null)
                {
                    foreach (var opt in enumAttr.OptionSet.Options)
                    {
                        if (opt.Value.HasValue)
                            col.Options[opt.Value.Value] = opt.Label?.UserLocalizedLabel?.Label ?? opt.Value.Value.ToString(CultureInfo.InvariantCulture);
                    }
                }

                result.Columns[attr.LogicalName] = col;
            }
            return result;
        }

        private static string ResolveAttributeTypeName(AttributeMetadata attr)
        {
            var typeName = attr.AttributeTypeName?.Value;
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                if (typeName.EndsWith("Type", StringComparison.Ordinal) && typeName.Length > 4)
                    typeName = typeName[..^4];
                if (string.Equals(typeName, "MultiSelectPicklist", StringComparison.OrdinalIgnoreCase))
                    return "MultiSelectPicklist";
                if (string.Equals(typeName, "Image", StringComparison.OrdinalIgnoreCase))
                    return "Image";
                if (string.Equals(typeName, "File", StringComparison.OrdinalIgnoreCase))
                    return "File";
            }
            return attr.AttributeType?.ToString() ?? "Unknown";
        }
    }

    internal sealed class CalculatedTargetColumnSpec
    {
        public required string EntityLogicalName { get; init; }
        public required string AttributeLogicalName { get; init; }
        public required string AttributeType { get; init; } // string, integer, decimal, money, boolean, datetime, picklist
        public string? DateTimeBehavior { get; init; } // UserLocal (default), DateOnly, TimeZoneIndependent
        public IReadOnlyDictionary<int, string>? TargetOptions { get; init; } // For picklist create/update
    }

    internal sealed class CalculatedValidationResult
    {
        public bool IsValid => Errors.Count == 0 && Formula != null;
        public ValidatedCalculatedFormula? Formula { get; init; }
        public List<CalcValidationIssue> Errors { get; } = new();
        public List<CalcValidationIssue> Warnings { get; } = new();
    }

    /// <summary>
    /// Validates a <see cref="CalculatedColumnDefinition"/> against Dataverse table/column metadata
    /// and compiles it to a strongly-typed <see cref="ValidatedCalculatedFormula"/> IR.
    /// Enforces all verified Dataverse guardrails: 7 output types, Memo &amp; Customer rejection,
    /// 1-level N:1 lookup resolution, DateTimeBehavior compatibility, arity/type checks,
    /// option resolution, and cyclical/depth-5 chain detection.
    /// </summary>
    internal static class CalculatedColumnValidator
    {
        private const int MaxCalculatedChainDepth = 5;

        private static readonly HashSet<string> DisallowedReferenceTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "Memo",
            "Customer",
            "MultiSelectPicklist",
            "File",
            "Image",
            "PartyList",
            "CalendarRules",
            "ManagedProperty",
            "EntityName"
        };

        private static readonly HashSet<string> TextOperators = new(StringComparer.Ordinal)
        {
            "Contains", "DoesNotContain", "BeginsWith", "DoesNotBeginWith", "EndsWith", "DoesNotEndWith"
        };

        private static readonly HashSet<string> OrderedComparisonOperators = new(StringComparer.Ordinal)
        {
            "GreaterThan", "GreaterEqual", "LessThan", "LessEqual"
        };

        private static readonly HashSet<string> DateAddSubFunctions = new(StringComparer.Ordinal)
        {
            "AddHours", "AddDays", "AddWeeks", "AddMonths", "AddYears",
            "SubtractHours", "SubtractDays", "SubtractWeeks", "SubtractMonths", "SubtractYears"
        };

        private static readonly HashSet<string> DateDiffFunctions = new(StringComparer.Ordinal)
        {
            "DiffInMinutes", "DiffInHours", "DiffInDays", "DiffInMonths", "DiffInYears"
        };

        public static CalculatedValidationResult Validate(
            CalculatedColumnDefinition definition,
            CalculatedTargetColumnSpec target,
            ICalculatedColumnMetadataProvider metadataProvider,
            IReadOnlyList<CalcValidationIssue>? parseErrors = null)
        {
            var result = new CalculatedValidationResult();
            if (parseErrors != null)
            {
                foreach (var e in parseErrors)
                    result.Errors.Add(e);
            }

            if (!TryMapOutputKind(target.AttributeType, out var outputKind))
            {
                result.Errors.Add(new CalcValidationIssue("attribute_type",
                    $"Calculated columns do not support attribute_type '{target.AttributeType}'. Supported types: string, integer, decimal, money, boolean, datetime, picklist."));
                return result;
            }

            var entityMeta = metadataProvider.GetEntity(target.EntityLogicalName);
            if (entityMeta == null)
            {
                result.Errors.Add(new CalcValidationIssue("entity_name", $"Entity '{target.EntityLogicalName}' metadata could not be loaded."));
                return result;
            }

            var targetBehavior = outputKind == CalcValueKind.DateTime
                ? NormalizeDateTimeBehavior(target.DateTimeBehavior)
                : null;

            // Merge target picklist options (explicit target options take precedence, e.g., on create)
            var targetOptions = new Dictionary<int, string>();
            if (target.TargetOptions != null)
            {
                foreach (var kv in target.TargetOptions)
                    targetOptions[kv.Key] = kv.Value;
            }
            else if (entityMeta.Columns.TryGetValue(target.AttributeLogicalName, out var existingTarget))
            {
                foreach (var kv in existingTarget.Options)
                    targetOptions[kv.Key] = kv.Value;
            }

            if (definition.Branches.Count == 0)
            {
                if (result.Errors.Count == 0)
                    result.Errors.Add(new CalcValidationIssue("branches", "At least one branch or unconditional value is required."));
                return result;
            }

            var referencedLocalColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var referencedLookups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var validatedBranches = new List<ValidatedCalcBranch>(definition.Branches.Count);

            for (var i = 0; i < definition.Branches.Count; i++)
            {
                var branch = definition.Branches[i];
                var bPath = $"branches[{i}]";
                var isElse = branch.IsElse || (branch.Conditions.Count == 0 && definition.Branches.Count == 1);

                if (isElse)
                {
                    if (branch.Conditions.Count > 0)
                        result.Errors.Add(new CalcValidationIssue($"{bPath}.conditions", "An 'is_else' (unconditional) branch cannot specify 'conditions'."));
                    if (i != definition.Branches.Count - 1)
                        result.Errors.Add(new CalcValidationIssue(bPath, "An 'is_else' (unconditional) branch must be the last branch."));
                }
                else if (branch.Conditions.Count == 0)
                {
                    result.Errors.Add(new CalcValidationIssue($"{bPath}.conditions",
                        "Non-else branch must specify at least one condition (or set \"is_else\": true on the final fallback branch)."));
                }

                var vBranch = new ValidatedCalcBranch
                {
                    IsElse = isElse,
                    LogicalOperator = string.Equals(branch.Logic, "or", StringComparison.OrdinalIgnoreCase) ? "Or" : "And",
                    Value = branch.Value != null
                        ? ValidateExpr(branch.Value, outputKind, targetBehavior, targetOptions, entityMeta, target.AttributeLogicalName,
                            metadataProvider, referencedLocalColumns, referencedLookups, result.Errors, result.Warnings)
                        : new ValidatedLiteralExpr(new ValidatedCalcLiteral(CalcValueKind.String, ""))
                };

                if (!isElse)
                {
                    foreach (var cond in branch.Conditions)
                    {
                        var vCond = ValidateCondition(cond, entityMeta, target.AttributeLogicalName,
                            metadataProvider, referencedLocalColumns, referencedLookups, result.Errors);
                        if (vCond != null)
                            vBranch.Conditions.Add(vCond);
                    }
                }

                validatedBranches.Add(vBranch);
            }

            // Check indirect cyclical references and chain depth (Dataverse max = 5)
            CheckCalculatedChainAndCycles(target.AttributeLogicalName, referencedLocalColumns, entityMeta, result.Errors, result.Warnings);

            if (referencedLookups.Count > 5)
            {
                result.Warnings.Add(new CalcValidationIssue("branches",
                    $"Formula joins {referencedLookups.Count} distinct related N:1 lookups ({string.Join(", ", referencedLookups.OrderBy(x => x))}); Dataverse calculated columns with many joins may impact view/sort performance.",
                    IsWarning: true));
            }

            if (result.Errors.Count > 0)
                return result;

            return new CalculatedValidationResult
            {
                Formula = new ValidatedCalculatedFormula
                {
                    EntityLogicalName = entityMeta.LogicalName,
                    AttributeLogicalName = target.AttributeLogicalName.ToLowerInvariant(),
                    OutputKind = outputKind,
                    OutputDateTimeBehavior = targetBehavior,
                    Branches = validatedBranches
                }
            }.WithWarnings(result.Warnings);
        }

        private static ValidatedCalcCondition? ValidateCondition(
            CalcConditionDef cond,
            CalcEntityMetadata primaryEntity,
            string selfAttribute,
            ICalculatedColumnMetadataProvider provider,
            HashSet<string> referencedLocalColumns,
            HashSet<string> referencedLookups,
            List<CalcValidationIssue> errors)
        {
            if (cond.Field == null) return null;

            var leftResolved = ResolveField(cond.Field, $"{cond.Path}.field", primaryEntity, selfAttribute,
                provider, referencedLocalColumns, referencedLookups, errors);
            if (leftResolved == null) return null;

            var (leftAccess, leftCol) = leftResolved.Value;
            var leftKind = MapColumnToValueKind(leftCol.AttributeType);

            if (cond.Operator is "Null" or "NotNull")
            {
                if (cond.HasValue || cond.ValueField != null)
                    errors.Add(new CalcValidationIssue(cond.Path, $"Operator '{cond.Operator}' must not specify 'value' or 'value_field'."));
                return new ValidatedCalcCondition
                {
                    LeftField = leftAccess,
                    Operator = cond.Operator
                };
            }

            if (cond.HasValue && cond.ValueField != null)
            {
                errors.Add(new CalcValidationIssue(cond.Path, "Condition cannot specify both 'value' and 'value_field'."));
                return null;
            }

            if (!cond.HasValue && cond.ValueField == null)
            {
                errors.Add(new CalcValidationIssue(cond.Path, $"Operator '{cond.Operator}' requires either 'value' or 'value_field'."));
                return null;
            }

            // Text operators only on String
            if (TextOperators.Contains(cond.Operator) && leftKind != CalcValueKind.String)
            {
                errors.Add(new CalcValidationIssue($"{cond.Path}.operator",
                    $"Text operator '{cond.Operator}' can only be used on String columns (column '{cond.Field.Display}' is '{leftCol.AttributeType}')."));
                return null;
            }

            // Ordered comparison operators not valid on Boolean / Lookup / Picklist
            if (OrderedComparisonOperators.Contains(cond.Operator) &&
                leftKind is not (CalcValueKind.Integer or CalcValueKind.Decimal or CalcValueKind.Money or CalcValueKind.DateTime))
            {
                errors.Add(new CalcValidationIssue($"{cond.Path}.operator",
                    $"Operator '{cond.Operator}' is not supported on '{leftCol.AttributeType}' column '{cond.Field.Display}'."));
                return null;
            }

            if (cond.ValueField != null)
            {
                var rightResolved = ResolveField(cond.ValueField, $"{cond.Path}.value_field", primaryEntity, selfAttribute,
                    provider, referencedLocalColumns, referencedLookups, errors);
                if (rightResolved == null) return null;

                var (rightAccess, rightCol) = rightResolved.Value;
                var rightKind = MapColumnToValueKind(rightCol.AttributeType);
                if (!AreConditionFieldTypesCompatible(leftKind, rightKind, leftCol.AttributeType, rightCol.AttributeType))
                {
                    errors.Add(new CalcValidationIssue($"{cond.Path}.value_field",
                        $"Cannot compare '{cond.Field.Display}' ({leftCol.AttributeType}) with '{cond.ValueField.Display}' ({rightCol.AttributeType})."));
                    return null;
                }

                // Note: Comparing different DateTimeBehaviors (e.g. TimeZoneIndependent vs UserLocal) in a Condition
                // is allowed by Dataverse (verified in DKCC-E03).
                return new ValidatedCalcCondition
                {
                    LeftField = leftAccess,
                    Operator = cond.Operator,
                    RightField = rightAccess
                };
            }

            // Literal right-hand side
            if (leftKind == null)
            {
                errors.Add(new CalcValidationIssue($"{cond.Path}.value",
                    $"Literal comparison is not supported for '{leftCol.AttributeType}' column '{cond.Field.Display}'. Use 'null'/'not_null' or compare with 'value_field'."));
                return null;
            }

            var literal = ValidateLiteral(cond.Value!, leftKind.Value, leftCol.Options, $"{cond.Path}.value", errors);
            if (literal == null) return null;

            return new ValidatedCalcCondition
            {
                LeftField = leftAccess,
                Operator = cond.Operator,
                RightLiteral = literal
            };
        }

        private static ValidatedCalcExpr ValidateExpr(
            CalcExpr expr,
            CalcValueKind expectedKind,
            string? targetDateTimeBehavior,
            IReadOnlyDictionary<int, string>? targetOptions,
            CalcEntityMetadata primaryEntity,
            string selfAttribute,
            ICalculatedColumnMetadataProvider provider,
            HashSet<string> referencedLocalColumns,
            HashSet<string> referencedLookups,
            List<CalcValidationIssue> errors,
            List<CalcValidationIssue> warnings)
        {
            switch (expr)
            {
                case CalcFieldExpr f:
                {
                    var resolved = ResolveField(f.Field, f.Path, primaryEntity, selfAttribute,
                        provider, referencedLocalColumns, referencedLookups, errors);
                    if (resolved == null)
                        return new ValidatedLiteralExpr(new ValidatedCalcLiteral(expectedKind, ""));

                    var (access, col) = resolved.Value;
                    var colKind = MapColumnToValueKind(col.AttributeType);
                    if (colKind == null || !IsFieldCompatibleForExpectedKind(colKind.Value, expectedKind))
                    {
                        errors.Add(new CalcValidationIssue(f.Path,
                            $"Column '{f.Field.Display}' ({col.AttributeType}) cannot be used where '{expectedKind}' is expected."));
                    }

                    if (expectedKind == CalcValueKind.DateTime && colKind == CalcValueKind.DateTime && targetDateTimeBehavior != null)
                    {
                        var colBehavior = NormalizeDateTimeBehavior(col.DateTimeBehavior);
                        if (!string.Equals(colBehavior, targetDateTimeBehavior, StringComparison.OrdinalIgnoreCase))
                        {
                            errors.Add(new CalcValidationIssue(f.Path,
                                $"DateTimeBehavior mismatch: column '{f.Field.Display}' has Behavior='{colBehavior}' (Format='{col.DateTimeFormat ?? "unknown"}'), " +
                                $"but target Calculated column requires Behavior='{targetDateTimeBehavior}'. Dataverse enforces matching DateTimeBehavior (not just Format) in calculated actions and date functions."));
                        }
                    }

                    return new ValidatedFieldExpr(access);
                }

                case CalcLiteralExpr lit:
                {
                    var validated = ValidateLiteral(lit.Value, expectedKind, targetOptions, lit.Path, errors);
                    return new ValidatedLiteralExpr(validated ?? new ValidatedCalcLiteral(expectedKind, ""));
                }

                case CalcFunctionExpr fn:
                    return ValidateFunctionExpr(fn, expectedKind, targetDateTimeBehavior, primaryEntity, selfAttribute,
                        provider, referencedLocalColumns, referencedLookups, errors, warnings);

                case CalcBinaryOpExpr bin:
                    return ValidateBinaryOpExpr(bin, expectedKind, primaryEntity, selfAttribute,
                        provider, referencedLocalColumns, referencedLookups, errors, warnings);

                default:
                    errors.Add(new CalcValidationIssue(expr.Path, $"Unsupported expression type '{expr.GetType().Name}'."));
                    return new ValidatedLiteralExpr(new ValidatedCalcLiteral(expectedKind, ""));
            }
        }

        private static ValidatedCalcExpr ValidateFunctionExpr(
            CalcFunctionExpr fn,
            CalcValueKind expectedKind,
            string? targetDateTimeBehavior,
            CalcEntityMetadata primaryEntity,
            string selfAttribute,
            ICalculatedColumnMetadataProvider provider,
            HashSet<string> referencedLocalColumns,
            HashSet<string> referencedLookups,
            List<CalcValidationIssue> errors,
            List<CalcValidationIssue> warnings)
        {
            if (fn.Name == "Now")
            {
                if (fn.Args.Count != 0)
                    errors.Add(new CalcValidationIssue(fn.Path, "NOW() does not take any arguments."));
                if (expectedKind != CalcValueKind.DateTime)
                    errors.Add(new CalcValidationIssue(fn.Path, $"NOW() returns DateTime and cannot be used where '{expectedKind}' is expected."));
                if (targetDateTimeBehavior != null && !string.Equals(targetDateTimeBehavior, "UserLocal", StringComparison.OrdinalIgnoreCase))
                    errors.Add(new CalcValidationIssue(fn.Path,
                        $"NOW() is only valid for UserLocal DateTime behavior, not '{targetDateTimeBehavior}'."));
                return new ValidatedNowExpr();
            }

            if (fn.Name == "Concat")
            {
                if (expectedKind != CalcValueKind.String)
                    errors.Add(new CalcValidationIssue(fn.Path, $"CONCAT() returns String and cannot be used on '{expectedKind}' target."));
                if (fn.Args.Count < 2)
                    errors.Add(new CalcValidationIssue(fn.Path, "CONCAT() requires at least 2 arguments."));

                var args = fn.Args.Select(a =>
                    ValidateExpr(a, CalcValueKind.String, null, null, primaryEntity, selfAttribute,
                        provider, referencedLocalColumns, referencedLookups, errors, warnings)).ToList();
                return new ValidatedFunctionExpr("Concat", args);
            }

            if (fn.Name is "TrimLeft" or "TrimRight")
            {
                if (expectedKind != CalcValueKind.String)
                    errors.Add(new CalcValidationIssue(fn.Path, $"{fn.Name.ToUpperInvariant()}() returns String and cannot be used on '{expectedKind}' target."));
                if (fn.Args.Count != 2)
                {
                    errors.Add(new CalcValidationIssue(fn.Path, $"{fn.Name.ToUpperInvariant()}(text, count) requires exactly 2 arguments."));
                    return new ValidatedFunctionExpr(fn.Name, Array.Empty<ValidatedCalcExpr>());
                }

                var textArg = ValidateExpr(fn.Args[0], CalcValueKind.String, null, null, primaryEntity, selfAttribute,
                    provider, referencedLocalColumns, referencedLookups, errors, warnings);
                var countArg = ValidateExpr(fn.Args[1], CalcValueKind.Integer, null, null, primaryEntity, selfAttribute,
                    provider, referencedLocalColumns, referencedLookups, errors, warnings);
                if (countArg is ValidatedLiteralExpr { Literal.IsNegative: true })
                    errors.Add(new CalcValidationIssue(fn.Args[1].Path, $"{fn.Name.ToUpperInvariant()} count cannot be negative."));

                return new ValidatedFunctionExpr(fn.Name, new[] { textArg, countArg });
            }

            if (DateAddSubFunctions.Contains(fn.Name))
            {
                if (expectedKind != CalcValueKind.DateTime)
                    errors.Add(new CalcValidationIssue(fn.Path, $"{fn.Name.ToUpperInvariant()}() returns DateTime and cannot be used on '{expectedKind}' target."));
                if (targetDateTimeBehavior != null &&
                    string.Equals(targetDateTimeBehavior, "DateOnly", StringComparison.OrdinalIgnoreCase) &&
                    fn.Name is "AddHours" or "SubtractHours")
                {
                    errors.Add(new CalcValidationIssue(fn.Path, $"{fn.Name.ToUpperInvariant()}() is not allowed on a DateOnly column."));
                }

                if (fn.Args.Count != 2)
                {
                    errors.Add(new CalcValidationIssue(fn.Path, $"{fn.Name.ToUpperInvariant()}(count, date) requires exactly 2 arguments (integer count first, date second)."));
                    return new ValidatedFunctionExpr(fn.Name, Array.Empty<ValidatedCalcExpr>());
                }

                var countArg = ValidateExpr(fn.Args[0], CalcValueKind.Integer, null, null, primaryEntity, selfAttribute,
                    provider, referencedLocalColumns, referencedLookups, errors, warnings);
                var dateArg = ValidateExpr(fn.Args[1], CalcValueKind.DateTime, targetDateTimeBehavior, null, primaryEntity, selfAttribute,
                    provider, referencedLocalColumns, referencedLookups, errors, warnings);
                return new ValidatedFunctionExpr(fn.Name, new[] { countArg, dateArg });
            }

            if (DateDiffFunctions.Contains(fn.Name))
            {
                if (expectedKind != CalcValueKind.Integer)
                    errors.Add(new CalcValidationIssue(fn.Path, $"{fn.Name.ToUpperInvariant()}() returns Integer and cannot be used on '{expectedKind}' target."));
                if (fn.Args.Count != 2)
                {
                    errors.Add(new CalcValidationIssue(fn.Path, $"{fn.Name.ToUpperInvariant()}(startDate, endDate) requires exactly 2 DateTime arguments."));
                    return new ValidatedFunctionExpr(fn.Name, Array.Empty<ValidatedCalcExpr>());
                }

                var b0 = ResolveDateExprBehavior(fn.Args[0], primaryEntity, provider);
                var b1 = ResolveDateExprBehavior(fn.Args[1], primaryEntity, provider);
                var commonBehavior = b0 ?? b1;

                if (b0 != null && b1 != null && !string.Equals(b0, b1, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new CalcValidationIssue(fn.Path,
                        $"{fn.Name.ToUpperInvariant()} cannot mix DateTimeBehaviors '{b0}' and '{b1}'. Both arguments must share the same DateTimeBehavior."));
                }

                if (fn.Name is "DiffInMinutes" or "DiffInHours" &&
                    string.Equals(commonBehavior, "DateOnly", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new CalcValidationIssue(fn.Path,
                        $"{fn.Name.ToUpperInvariant()}() is not supported on DateOnly fields. Use DIFFINDAYS, DIFFINMONTHS, or DIFFINYEARS."));
                }

                var startArg = ValidateExpr(fn.Args[0], CalcValueKind.DateTime, commonBehavior, null, primaryEntity, selfAttribute,
                    provider, referencedLocalColumns, referencedLookups, errors, warnings);
                var endArg = ValidateExpr(fn.Args[1], CalcValueKind.DateTime, commonBehavior, null, primaryEntity, selfAttribute,
                    provider, referencedLocalColumns, referencedLookups, errors, warnings);
                return new ValidatedFunctionExpr(fn.Name, new[] { startArg, endArg });
            }

            errors.Add(new CalcValidationIssue(fn.Path, $"Unsupported function '{fn.Name}'."));
            return new ValidatedLiteralExpr(new ValidatedCalcLiteral(expectedKind, ""));
        }

        private static ValidatedCalcExpr ValidateBinaryOpExpr(
            CalcBinaryOpExpr bin,
            CalcValueKind expectedKind,
            CalcEntityMetadata primaryEntity,
            string selfAttribute,
            ICalculatedColumnMetadataProvider provider,
            HashSet<string> referencedLocalColumns,
            HashSet<string> referencedLookups,
            List<CalcValidationIssue> errors,
            List<CalcValidationIssue> warnings)
        {
            if (expectedKind is not (CalcValueKind.Integer or CalcValueKind.Decimal or CalcValueKind.Money))
            {
                errors.Add(new CalcValidationIssue(bin.Path,
                    $"Arithmetic operator '{bin.Operator}' is only valid for numeric targets (integer, decimal, money), not '{expectedKind}'."));
            }

            var operandExpected = expectedKind switch
            {
                CalcValueKind.Money when bin.Operator is "Multiply" or "Divide" => expectedKind, // Money or Decimal/Integer factors allowed via numeric literal inference
                _ => expectedKind
            };

            var left = ValidateArithmeticOperand(bin.Left, operandExpected, primaryEntity, selfAttribute,
                provider, referencedLocalColumns, referencedLookups, errors, warnings);
            var right = ValidateArithmeticOperand(bin.Right, operandExpected, primaryEntity, selfAttribute,
                provider, referencedLocalColumns, referencedLookups, errors, warnings);

            if (bin.Operator == "Divide" && right is ValidatedLiteralExpr { Literal.FormattedValue: "0" or "0.0" })
            {
                errors.Add(new CalcValidationIssue(bin.Right.Path, "Division by zero literal is not allowed."));
            }

            return new ValidatedBinaryOpExpr(bin.Operator, left, right);
        }

        private static ValidatedCalcExpr ValidateArithmeticOperand(
            CalcExpr expr,
            CalcValueKind targetNumericKind,
            CalcEntityMetadata primaryEntity,
            string selfAttribute,
            ICalculatedColumnMetadataProvider provider,
            HashSet<string> referencedLocalColumns,
            HashSet<string> referencedLookups,
            List<CalcValidationIssue> errors,
            List<CalcValidationIssue> warnings)
        {
            // For numeric literals inside arithmetic (e.g. `v4_money * 0.9` or `((v4_decimal + 10.5) * 2) / 3`),
            // Dataverse uses Integer for whole numbers ("2", "3") and Decimal for fractional literals ("0.9", "10.5")
            // while setting TargetType to the target column CLR type!
            if (expr is CalcLiteralExpr lit)
            {
                var inferredKind = InferArithmeticLiteralKind(lit.Value, targetNumericKind);
                var validated = ValidateLiteral(lit.Value, inferredKind, null, lit.Path, errors);
                return new ValidatedLiteralExpr(validated ?? new ValidatedCalcLiteral(inferredKind, "0"));
            }

            return ValidateExpr(expr, targetNumericKind, null, null, primaryEntity, selfAttribute,
                provider, referencedLocalColumns, referencedLookups, errors, warnings);
        }

        private static CalcValueKind InferArithmeticLiteralKind(object val, CalcValueKind targetKind)
        {
            if (val is int or long) return CalcValueKind.Integer;
            if (val is decimal dec) return dec == Math.Truncate(dec) && dec is >= int.MinValue and <= int.MaxValue ? CalcValueKind.Integer : CalcValueKind.Decimal;
            if (val is double dbl) return Math.Abs(dbl % 1) < 1e-12 && dbl is >= int.MinValue and <= int.MaxValue ? CalcValueKind.Integer : CalcValueKind.Decimal;
            if (val is string s && int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                return CalcValueKind.Integer;
            return targetKind == CalcValueKind.Integer ? CalcValueKind.Integer : CalcValueKind.Decimal;
        }

        private static string? ResolveDateExprBehavior(CalcExpr expr, CalcEntityMetadata primaryEntity, ICalculatedColumnMetadataProvider provider)
        {
            if (expr is CalcFunctionExpr { Name: "Now" })
                return "UserLocal";
            if (expr is CalcFieldExpr f)
            {
                if (string.IsNullOrEmpty(f.Field.Lookup))
                {
                    if (primaryEntity.Columns.TryGetValue(f.Field.Field, out var col) &&
                        string.Equals(col.AttributeType, "DateTime", StringComparison.OrdinalIgnoreCase))
                        return NormalizeDateTimeBehavior(col.DateTimeBehavior);
                }
                else if (primaryEntity.Columns.TryGetValue(f.Field.Lookup, out var lkp) && lkp.LookupTargets.Count == 1)
                {
                    var targetMeta = provider.GetEntity(lkp.LookupTargets[0]);
                    if (targetMeta != null && targetMeta.Columns.TryGetValue(f.Field.Field, out var rCol) &&
                        string.Equals(rCol.AttributeType, "DateTime", StringComparison.OrdinalIgnoreCase))
                        return NormalizeDateTimeBehavior(rCol.DateTimeBehavior);
                }
            }
            return null;
        }

        private static (ValidatedFieldAccess Access, CalcColumnMetadata Column)? ResolveField(
            CalcFieldRef fieldRef,
            string path,
            CalcEntityMetadata primaryEntity,
            string selfAttribute,
            ICalculatedColumnMetadataProvider provider,
            HashSet<string> referencedLocalColumns,
            HashSet<string> referencedLookups,
            List<CalcValidationIssue> errors)
        {
            if (string.IsNullOrEmpty(fieldRef.Lookup))
            {
                if (string.Equals(fieldRef.Field, selfAttribute, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new CalcValidationIssue(path,
                        $"Calculated column '{selfAttribute}' cannot reference itself (cyclical reference)."));
                    return null;
                }

                if (!primaryEntity.Columns.TryGetValue(fieldRef.Field, out var col))
                {
                    errors.Add(new CalcValidationIssue(path,
                        $"Column '{fieldRef.Field}' does not exist on entity '{primaryEntity.LogicalName}'."));
                    return null;
                }

                if (!CheckReferenceableColumnType(col, fieldRef.Display, path, errors))
                    return null;

                referencedLocalColumns.Add(col.LogicalName);
                return (new ValidatedFieldAccess(primaryEntity.LogicalName, col.LogicalName, null), col);
            }

            // Related N:1 lookup.field
            if (!primaryEntity.Columns.TryGetValue(fieldRef.Lookup, out var lookupCol))
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Lookup column '{fieldRef.Lookup}' does not exist on entity '{primaryEntity.LogicalName}'."));
                return null;
            }

            if (string.Equals(lookupCol.AttributeType, "Customer", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Polymorphic Customer column '{fieldRef.Lookup}' cannot be used in Calculated Columns."));
                return null;
            }

            if (string.Equals(lookupCol.AttributeType, "Owner", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Polymorphic Owner column '{fieldRef.Lookup}' cannot be traversed as a related entity in Calculated Columns."));
                return null;
            }

            if (!string.Equals(lookupCol.AttributeType, "Lookup", StringComparison.OrdinalIgnoreCase) || lookupCol.LookupTargets.Count == 0)
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Column '{fieldRef.Lookup}' on '{primaryEntity.LogicalName}' is '{lookupCol.AttributeType}', not a single-target Lookup."));
                return null;
            }

            if (lookupCol.LookupTargets.Count > 1)
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Polymorphic lookup '{fieldRef.Lookup}' ({string.Join(", ", lookupCol.LookupTargets)}) cannot be referenced in Calculated Columns."));
                return null;
            }

            var targetEntityName = lookupCol.LookupTargets[0];
            var targetEntityMeta = provider.GetEntity(targetEntityName);
            if (targetEntityMeta == null)
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Related entity '{targetEntityName}' (via lookup '{fieldRef.Lookup}') metadata could not be loaded."));
                return null;
            }

            if (!targetEntityMeta.Columns.TryGetValue(fieldRef.Field, out var relatedCol))
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Column '{fieldRef.Field}' does not exist on related entity '{targetEntityName}' (via lookup '{fieldRef.Lookup}')."));
                return null;
            }

            if (!CheckReferenceableColumnType(relatedCol, fieldRef.Display, path, errors))
                return null;

            referencedLookups.Add(lookupCol.LogicalName);
            return (new ValidatedFieldAccess(targetEntityMeta.LogicalName, relatedCol.LogicalName, lookupCol.LogicalName), relatedCol);
        }

        private static bool CheckReferenceableColumnType(CalcColumnMetadata col, string displayName, string path, List<CalcValidationIssue> errors)
        {
            if (string.Equals(col.AttributeType, "Memo", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Column '{displayName}' is Memo (Multiple lines of text), which cannot be used in Calculated Columns."));
                return false;
            }

            if (string.Equals(col.AttributeType, "Customer", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Column '{displayName}' is a polymorphic Customer column, which cannot be used in Calculated Columns."));
                return false;
            }

            if (DisallowedReferenceTypes.Contains(col.AttributeType))
            {
                errors.Add(new CalcValidationIssue(path,
                    $"Column '{displayName}' has unsupported type '{col.AttributeType}' for Calculated Columns."));
                return false;
            }

            return true;
        }

        private static ValidatedCalcLiteral? ValidateLiteral(
            object value,
            CalcValueKind expectedKind,
            IReadOnlyDictionary<int, string>? options,
            string path,
            List<CalcValidationIssue> errors)
        {
            switch (expectedKind)
            {
                case CalcValueKind.String:
                    return new ValidatedCalcLiteral(CalcValueKind.String, Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");

                case CalcValueKind.Boolean:
                {
                    if (value is bool b)
                        return new ValidatedCalcLiteral(CalcValueKind.Boolean, b ? "1" : "0");
                    var s = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim().ToLowerInvariant();
                    if (s is "true" or "1" or "yes")
                        return new ValidatedCalcLiteral(CalcValueKind.Boolean, "1");
                    if (s is "false" or "0" or "no")
                        return new ValidatedCalcLiteral(CalcValueKind.Boolean, "0");
                    errors.Add(new CalcValidationIssue(path, $"Invalid boolean literal '{value}'. Use true/false (or 1/0)."));
                    return null;
                }

                case CalcValueKind.Integer:
                {
                    if (TryParseLong(value, out var intVal) && intVal is >= int.MinValue and <= int.MaxValue)
                    {
                        var i32 = (int)intVal;
                        if (i32 < 0)
                        {
                            var abs = Math.Abs((long)i32).ToString(CultureInfo.InvariantCulture);
                            return new ValidatedCalcLiteral(CalcValueKind.Integer, i32.ToString(CultureInfo.InvariantCulture), true, abs);
                        }
                        return new ValidatedCalcLiteral(CalcValueKind.Integer, i32.ToString(CultureInfo.InvariantCulture));
                    }
                    errors.Add(new CalcValidationIssue(path, $"Invalid integer literal '{value}'."));
                    return null;
                }

                case CalcValueKind.Decimal:
                case CalcValueKind.Money:
                {
                    if (TryParseDecimal(value, out var decVal))
                    {
                        var formatted = decVal.ToString("G29", CultureInfo.InvariantCulture);
                        if (decVal < 0)
                        {
                            var abs = Math.Abs(decVal).ToString("G29", CultureInfo.InvariantCulture);
                            return new ValidatedCalcLiteral(expectedKind, formatted, true, abs);
                        }
                        return new ValidatedCalcLiteral(expectedKind, formatted);
                    }
                    errors.Add(new CalcValidationIssue(path, $"Invalid {expectedKind.ToString().ToLowerInvariant()} literal '{value}'."));
                    return null;
                }

                case CalcValueKind.Picklist:
                {
                    if (TryParseLong(value, out var optVal) && optVal is >= int.MinValue and <= int.MaxValue)
                    {
                        var code = (int)optVal;
                        if (options != null && options.Count > 0 && !options.ContainsKey(code))
                        {
                            errors.Add(new CalcValidationIssue(path,
                                $"Option value {code} is not valid. Available: {string.Join(", ", options.Select(kv => $"{kv.Key} ({kv.Value})"))}."));
                            return null;
                        }
                        return new ValidatedCalcLiteral(CalcValueKind.Picklist, code.ToString(CultureInfo.InvariantCulture));
                    }

                    if (value is string label && options != null && options.Count > 0)
                    {
                        var matches = options.Where(kv => string.Equals(kv.Value, label.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                        if (matches.Count == 1)
                            return new ValidatedCalcLiteral(CalcValueKind.Picklist, matches[0].Key.ToString(CultureInfo.InvariantCulture));
                    }

                    errors.Add(new CalcValidationIssue(path,
                        $"Invalid picklist literal '{value}'. Provide a valid integer option value" +
                        (options != null && options.Count > 0
                            ? $" ({string.Join(", ", options.Select(kv => $"{kv.Key}={kv.Value}"))})"
                            : "") + "."));
                    return null;
                }

                case CalcValueKind.DateTime:
                {
                    var s = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? "";
                    if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
                        return new ValidatedCalcLiteral(CalcValueKind.DateTime, s);
                    errors.Add(new CalcValidationIssue(path, $"Invalid DateTime literal '{value}'. Use ISO-8601 format (e.g. '2026-12-31' or '2026-12-31T00:00:00Z')."));
                    return null;
                }

                default:
                    errors.Add(new CalcValidationIssue(path, $"Unsupported literal kind '{expectedKind}'."));
                    return null;
            }
        }

        private static void CheckCalculatedChainAndCycles(
            string selfAttr,
            HashSet<string> directLocalRefs,
            CalcEntityMetadata entityMeta,
            List<CalcValidationIssue> errors,
            List<CalcValidationIssue> warnings)
        {
            var depCache = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

            HashSet<string> GetDirectCalculatedDeps(string colName)
            {
                if (depCache.TryGetValue(colName, out var cached)) return cached;
                var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                depCache[colName] = deps;

                if (!entityMeta.Columns.TryGetValue(colName, out var col) || col.SourceType != 1 || string.IsNullOrWhiteSpace(col.FormulaDefinition))
                    return deps;

                var decomp = CalculatedColumnXamlDecompiler.Decompile(col.FormulaDefinition);
                CollectLocalFieldRefs(decomp, deps);
                return deps;
            }

            int ComputeDepth(string colName, HashSet<string> visiting, List<string> trail)
            {
                if (string.Equals(colName, selfAttr, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new CalcValidationIssue("branches",
                        $"Cyclical calculated column reference detected: {string.Join(" -> ", trail)} -> {selfAttr}."));
                    return 0;
                }

                if (!entityMeta.Columns.TryGetValue(colName, out var col) || col.SourceType != 1)
                    return 0;

                if (!visiting.Add(colName))
                    return 0;

                var maxChild = 0;
                trail.Add(colName);
                foreach (var dep in GetDirectCalculatedDeps(colName))
                {
                    var d = ComputeDepth(dep, visiting, trail);
                    if (d > maxChild) maxChild = d;
                }
                trail.RemoveAt(trail.Count - 1);
                visiting.Remove(colName);
                return 1 + maxChild;
            }

            var maxDepth = 0;
            foreach (var r in directLocalRefs)
            {
                var depth = ComputeDepth(r, new HashSet<string>(StringComparer.OrdinalIgnoreCase), new List<string> { selfAttr });
                if (depth > maxDepth) maxDepth = depth;
            }

            // Total chain depth including self = 1 + maxDepth
            if (1 + maxDepth > MaxCalculatedChainDepth)
            {
                errors.Add(new CalcValidationIssue("branches",
                    $"Calculated column chain depth ({1 + maxDepth}) exceeds Dataverse maximum of {MaxCalculatedChainDepth}."));
            }
            else if (maxDepth >= 3)
            {
                warnings.Add(new CalcValidationIssue("branches",
                    $"Calculated column chains {1 + maxDepth} levels deep (Dataverse maximum is {MaxCalculatedChainDepth}).",
                    IsWarning: true));
            }
        }

        private static void CollectLocalFieldRefs(CalculatedDecompileResult decomp, HashSet<string> target)
        {
            void WalkExpr(DecompiledExpr? e)
            {
                switch (e)
                {
                    case DecompiledFieldExpr f when string.IsNullOrEmpty(f.LookupName):
                        target.Add(f.AttributeName);
                        break;
                    case DecompiledFnExpr fn:
                        foreach (var a in fn.Args) WalkExpr(a);
                        break;
                    case DecompiledBinOpExpr b:
                        WalkExpr(b.Left);
                        WalkExpr(b.Right);
                        break;
                }
            }

            void WalkCond(DecompiledCondNode? c)
            {
                switch (c)
                {
                    case DecompiledCondAtom a:
                        WalkExpr(a.Left);
                        WalkExpr(a.Right);
                        break;
                    case DecompiledCondLogical l:
                        WalkCond(l.Left);
                        WalkCond(l.Right);
                        break;
                }
            }

            foreach (var b in decomp.Branches)
            {
                WalkCond(b.Condition);
                WalkExpr(b.Value);
            }
        }

        internal static bool TryMapOutputKind(string? attributeType, out CalcValueKind kind)
        {
            kind = default;
            if (string.IsNullOrWhiteSpace(attributeType)) return false;
            switch (attributeType.Trim().ToLowerInvariant())
            {
                case "string": kind = CalcValueKind.String; return true;
                case "integer": kind = CalcValueKind.Integer; return true;
                case "decimal": kind = CalcValueKind.Decimal; return true;
                case "money": kind = CalcValueKind.Money; return true;
                case "boolean": kind = CalcValueKind.Boolean; return true;
                case "datetime": kind = CalcValueKind.DateTime; return true;
                case "picklist": kind = CalcValueKind.Picklist; return true;
                default: return false;
            }
        }

        private static CalcValueKind? MapColumnToValueKind(string attributeType) => attributeType.ToLowerInvariant() switch
        {
            "string" => CalcValueKind.String,
            "integer" or "bigint" => CalcValueKind.Integer,
            "decimal" or "double" or "float" => CalcValueKind.Decimal,
            "money" => CalcValueKind.Money,
            "boolean" => CalcValueKind.Boolean,
            "datetime" => CalcValueKind.DateTime,
            "picklist" or "state" or "status" => CalcValueKind.Picklist,
            _ => null
        };

        private static bool IsFieldCompatibleForExpectedKind(CalcValueKind fieldKind, CalcValueKind expectedKind)
        {
            if (fieldKind == expectedKind) return true;
            // Numeric widening allowed in Calculated arithmetic: Integer/Decimal into Decimal/Money
            if (expectedKind == CalcValueKind.Decimal && fieldKind == CalcValueKind.Integer) return true;
            if (expectedKind == CalcValueKind.Money && fieldKind is CalcValueKind.Integer or CalcValueKind.Decimal) return true;
            return false;
        }

        private static bool AreConditionFieldTypesCompatible(CalcValueKind? left, CalcValueKind? right, string leftType, string rightType)
        {
            if (string.Equals(leftType, rightType, StringComparison.OrdinalIgnoreCase)) return true;
            if (left == null || right == null) return false;
            if (left == right) return true;
            var leftNum = left is CalcValueKind.Integer or CalcValueKind.Decimal or CalcValueKind.Money;
            var rightNum = right is CalcValueKind.Integer or CalcValueKind.Decimal or CalcValueKind.Money;
            return leftNum && rightNum;
        }

        private static string NormalizeDateTimeBehavior(string? behavior)
        {
            if (string.IsNullOrWhiteSpace(behavior)) return "UserLocal";
            var b = behavior.Trim();
            if (b.Equals("DateOnly", StringComparison.OrdinalIgnoreCase)) return "DateOnly";
            if (b.Equals("TimeZoneIndependent", StringComparison.OrdinalIgnoreCase)) return "TimeZoneIndependent";
            return "UserLocal";
        }

        private static bool TryParseLong(object value, out long result)
        {
            switch (value)
            {
                case int i: result = i; return true;
                case long l: result = l; return true;
                case decimal d when d == Math.Truncate(d) && d is >= long.MinValue and <= long.MaxValue:
                    result = (long)d; return true;
                case double dbl when Math.Abs(dbl % 1) < 1e-12 && dbl is >= long.MinValue and <= long.MaxValue:
                    result = (long)dbl; return true;
                case string s:
                    return long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
                default:
                    result = 0; return false;
            }
        }

        private static bool TryParseDecimal(object value, out decimal result)
        {
            switch (value)
            {
                case int i: result = i; return true;
                case long l: result = l; return true;
                case decimal d: result = d; return true;
                case double dbl:
                    result = Convert.ToDecimal(dbl, CultureInfo.InvariantCulture); return true;
                case string s:
                    return decimal.TryParse(s.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out result);
                default:
                    result = 0; return false;
            }
        }
    }

    internal static class CalculatedValidationResultExtensions
    {
        public static CalculatedValidationResult WithWarnings(this CalculatedValidationResult target, IEnumerable<CalcValidationIssue> warnings)
        {
            foreach (var w in warnings) target.Warnings.Add(w);
            return target;
        }
    }
}
