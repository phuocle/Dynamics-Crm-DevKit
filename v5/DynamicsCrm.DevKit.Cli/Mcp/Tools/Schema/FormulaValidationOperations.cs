#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema
{
    /// <summary>
    /// Local read-only Power Fx formula validation and deterministic type inference for DEVKIT-FORMULA-001:
    /// - L232.1 [B]: Blocks money and memo as target attribute_type (0 writes); allows referencing money columns inside expressions outputting decimal/string.
    /// - L232.2: Deterministic attribute_type inference from target table column schema; rejects ambiguous or conflicting types.
    /// - L232.3: Read-only validate_formula operation (0 writes) separating syntax, reference, type errors, warnings, and server-side verification notice.
    /// </summary>
    internal static class FormulaValidationOperations
    {
        internal static readonly string[] ValidateFormulaAllowedKeys = ["formula_expression", "attribute_type"];

        internal const string DefaultServerVerificationNotice =
            "Local validation checks Power Fx syntax, target-table column references, deterministic type inference, and known Dataverse limitations. " +
            "Final Power Fx compilation, related-table dereferences, choice/option-set literals, and runtime semantics are verified server-side by Dataverse on create/update.";

        private static readonly HashSet<string> SupportedPowerFxTargetTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "string", "integer", "decimal", "float", "double", "boolean", "datetime", "picklist"
        };

        private static readonly HashSet<string> BlockedPowerFxTargetTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            "money", "currency", "memo", "ntext"
        };

        private static readonly HashSet<string> UnsupportedPowerFxFunctions = new(StringComparer.OrdinalIgnoreCase)
        {
            "Patch", "Collect", "ClearCollect", "Clear", "Remove", "RemoveIf", "Update", "UpdateIf",
            "Set", "UpdateContext", "Navigate", "Back", "Notify", "Launch", "Download", "Reset", "Refresh",
            "User", "LookUp", "Filter", "Search", "Sort", "SortByColumns", "ForAll", "With",
            "CountRows", "Sum", "Average", "Min", "Max", "First", "Last", "Table", "Split",
            "Match", "MatchAll", "JSON", "ParseJSON", "Param", "Host", "Location", "Compass", "Acceleration"
        };

        private static readonly HashSet<string> LocaleDependentFunctions = new(StringComparer.OrdinalIgnoreCase)
        {
            "Value", "DateValue", "DateTimeValue", "TimeValue", "Weekday", "WeekNum"
        };

        // =========================================================================
        // Public/Internal Result Models
        // =========================================================================

        internal sealed class FormulaDiagnostic
        {
            [JsonPropertyName("code")]
            public string Code { get; init; } = "";

            [JsonPropertyName("message")]
            public string Message { get; init; } = "";

            [JsonPropertyName("token")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? Token { get; init; }

            [JsonPropertyName("position")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? Position { get; init; }

            [JsonPropertyName("length")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public int? Length { get; init; }
        }

        internal sealed class FormulaValidationResult
        {
            [JsonPropertyName("valid")]
            public bool Valid { get; init; }

            [JsonPropertyName("entityName")]
            public string EntityName { get; init; } = "";

            [JsonPropertyName("formulaExpression")]
            public string FormulaExpression { get; init; } = "";

            [JsonPropertyName("declaredAttributeType")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? DeclaredAttributeType { get; init; }

            [JsonPropertyName("inferredAttributeType")]
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public string? InferredAttributeType { get; init; }

            [JsonPropertyName("syntaxErrors")]
            public List<FormulaDiagnostic> SyntaxErrors { get; init; } = new();

            [JsonPropertyName("referenceErrors")]
            public List<FormulaDiagnostic> ReferenceErrors { get; init; } = new();

            [JsonPropertyName("typeErrors")]
            public List<FormulaDiagnostic> TypeErrors { get; init; } = new();

            [JsonPropertyName("warnings")]
            public List<FormulaDiagnostic> Warnings { get; init; } = new();

            [JsonPropertyName("requiresServerVerification")]
            public bool RequiresServerVerification { get; init; } = true;

            [JsonPropertyName("serverVerificationNotice")]
            public string ServerVerificationNotice { get; init; } = DefaultServerVerificationNotice;
        }

        // =========================================================================
        // MCP Entry Points (0 writes!)
        // =========================================================================

        /// <summary>
        /// Entry point for ManageSchemaTool.cs:
        /// manage_schema(resource="column", action="validate_formula", entity_name="...", payload={ formula_expression, attribute_type? }).
        /// Strictly read-only (0 Dataverse writes).
        /// </summary>
        internal static CallToolResult RunValidateFormula(
            ConnectionBundle connection,
            string? entityName,
            McpPayload payload,
            CancellationToken cancellationToken = default)
        {
            var formulaExpression = payload.GetNullableString("formula_expression");
            var expectedType = payload.GetString("attribute_type");
            return ValidateFormula(connection.OrgService, entityName, formulaExpression, expectedType);
        }

        /// <summary>
        /// Read-only formula validation entry point using an IOrganizationService (0 Dataverse writes).
        /// </summary>
        internal static CallToolResult ValidateFormula(
            IOrganizationService? orgService,
            string? entityName,
            string? formulaExpression,
            string? expectedAttributeType = null)
        {
            if (string.IsNullOrWhiteSpace(entityName))
                return McpToolResults.Error(
                    "entity_name is required for 'validate_formula'.",
                    "Specify the target table logical or display name (e.g. entity_name='account').");

            if (string.IsNullOrWhiteSpace(formulaExpression))
                return McpToolResults.Error(
                    "formula_expression is required for 'validate_formula'.",
                    "Pass payload.formula_expression with a Power Fx formula to validate.");

            EntityMetadata? entityMetadata = null;
            var resolvedEntityName = entityName.Trim();

            if (orgService != null)
            {
                var resolved = DisplayNameFirstResolver.ResolveEntity(
                    orgService,
                    resolvedEntityName,
                    "manage_schema(resource='column', action='validate_formula')");
                if (!resolved.IsSuccess)
                    return McpToolResults.Error(
                        resolved.Error.Split("\r\n")[0],
                        "Use inspect_metadata(resource='tables') to find valid table names.");

                resolvedEntityName = resolved.Value.LogicalName;
                entityMetadata = RetrieveEntityWithAttributes(orgService, resolvedEntityName) ?? resolved.Value;
            }

            var analysis = AnalyzeFormula(formulaExpression, entityMetadata, expectedAttributeType, resolvedEntityName);
            var summary = analysis.Valid
                ? $"Formula is locally valid for '{analysis.EntityName}'" +
                  (analysis.InferredAttributeType != null ? $" (inferred type: {analysis.InferredAttributeType})." : ".") +
                  (analysis.Warnings.Count > 0 ? $" {analysis.Warnings.Count} warning(s)." : "")
                : $"Formula validation found {analysis.SyntaxErrors.Count} syntax error(s), " +
                  $"{analysis.ReferenceErrors.Count} reference error(s), and {analysis.TypeErrors.Count} type error(s) for '{analysis.EntityName}'.";

            return McpToolResults.Success(summary, analysis);
        }

        private static EntityMetadata? RetrieveEntityWithAttributes(IOrganizationService orgService, string entityLogicalName)
        {
            try
            {
                var resp = (RetrieveEntityResponse)orgService.Execute(new RetrieveEntityRequest
                {
                    LogicalName = entityLogicalName,
                    EntityFilters = EntityFilters.Entity | EntityFilters.Attributes,
                    RetrieveAsIfPublished = true
                });
                return resp?.EntityMetadata;
            }
            catch
            {
                return null;
            }
        }

        // =========================================================================
        // Pure Local Power Fx Analyzer (Lexer + Parser + Type Checker)
        // =========================================================================

        internal static FormulaValidationResult AnalyzeFormula(
            string? formulaExpression,
            EntityMetadata? entityMetadata,
            string? expectedAttributeType = null,
            string? entityNameOverride = null)
        {
            var entityName = !string.IsNullOrWhiteSpace(entityNameOverride)
                ? entityNameOverride.Trim()
                : entityMetadata?.LogicalName ?? "";

            var normalizedExpr = NormalizeExpression(formulaExpression);
            var declaredType = NormalizeTargetType(expectedAttributeType);

            var syntaxErrors = new List<FormulaDiagnostic>();
            var referenceErrors = new List<FormulaDiagnostic>();
            var typeErrors = new List<FormulaDiagnostic>();
            var warnings = new List<FormulaDiagnostic>();

            // L232.1: Validate declared target attribute_type first
            if (!string.IsNullOrEmpty(declaredType))
            {
                if (BlockedPowerFxTargetTypes.Contains(declaredType))
                {
                    typeErrors.Add(new FormulaDiagnostic
                    {
                        Code = "BLOCKED_TARGET_TYPE",
                        Message = $"Target attribute_type '{declaredType}' is blocked for Power Fx formula columns (Dataverse Power Fx formula columns do not support Currency/money or Multiline Text/memo as output types). " +
                                  "You may reference Currency/money columns inside an expression that outputs 'decimal' or 'string'.",
                        Token = declaredType
                    });
                }
                else if (!SupportedPowerFxTargetTypes.Contains(declaredType))
                {
                    typeErrors.Add(new FormulaDiagnostic
                    {
                        Code = "UNSUPPORTED_TARGET_TYPE",
                        Message = $"Target attribute_type '{declaredType}' is not supported for Power Fx formula columns. " +
                                  "Supported target types: string, integer, decimal, float, double, boolean, datetime, picklist.",
                        Token = declaredType
                    });
                }
            }

            if (string.IsNullOrWhiteSpace(normalizedExpr))
            {
                syntaxErrors.Add(new FormulaDiagnostic
                {
                    Code = "EMPTY_EXPRESSION",
                    Message = "formula_expression must contain a non-empty Power Fx expression.",
                    Position = 0,
                    Length = 0
                });

                return BuildResult(entityName, normalizedExpr, declaredType, null, syntaxErrors, referenceErrors, typeErrors, warnings);
            }

            // Build column schema lookup from EntityMetadata.Attributes (when loaded)
            var schemaLoaded = entityMetadata?.Attributes != null && entityMetadata.Attributes.Length > 0;
            var columns = new Dictionary<string, AttributeMetadata>(StringComparer.OrdinalIgnoreCase);
            if (schemaLoaded)
            {
                foreach (var attr in entityMetadata!.Attributes)
                {
                    if (!string.IsNullOrWhiteSpace(attr.LogicalName))
                        columns[attr.LogicalName] = attr;
                    if (!string.IsNullOrWhiteSpace(attr.SchemaName) && !columns.ContainsKey(attr.SchemaName))
                        columns[attr.SchemaName] = attr;
                }
            }

            // Lex
            var tokens = Lex(normalizedExpr, syntaxErrors, warnings);

            // Parse + Type Check
            ExprType inferredExprType = ExprType.Unknown;
            if (syntaxErrors.Count == 0)
            {
                var parser = new Parser(tokens, columns, schemaLoaded, syntaxErrors, referenceErrors, typeErrors, warnings);
                inferredExprType = parser.ParseRoot();
            }

            var inferredAttrType = MapExprTypeToAttributeType(inferredExprType);

            // Cross-check inferred type against declared attribute_type (L232.2)
            if (syntaxErrors.Count == 0 && referenceErrors.Count == 0 && !string.IsNullOrEmpty(declaredType) &&
                SupportedPowerFxTargetTypes.Contains(declaredType) && inferredAttrType != null)
            {
                if (!AreTypesCompatible(inferredAttrType, declaredType))
                {
                    typeErrors.Add(new FormulaDiagnostic
                    {
                        Code = "TARGET_TYPE_MISMATCH",
                        Message = $"Expression deterministically evaluates to '{inferredAttrType}', which conflicts with declared attribute_type '{declaredType}'.",
                        Token = declaredType
                    });
                }
            }

            return BuildResult(entityName, normalizedExpr, declaredType, inferredAttrType, syntaxErrors, referenceErrors, typeErrors, warnings);
        }

        internal static bool AreTypesCompatible(string inferredType, string declaredType)
        {
            var inf = NormalizeTargetType(inferredType) ?? "";
            var dec = NormalizeTargetType(declaredType) ?? "";
            if (inf == dec) return true;

            // float and double are the same Dataverse group
            if (inf is "float" or "double" && dec is "float" or "double") return true;

            // Integer expressions can safely widen into decimal or float/double
            if (inf == "integer" && dec is "decimal" or "float" or "double") return true;

            // Decimal expressions can widen into float/double (but NOT narrow to integer)
            if (inf == "decimal" && dec is "float" or "double") return true;

            return false;
        }

        private static FormulaValidationResult BuildResult(
            string entityName,
            string formulaExpression,
            string? declaredType,
            string? inferredType,
            List<FormulaDiagnostic> syntaxErrors,
            List<FormulaDiagnostic> referenceErrors,
            List<FormulaDiagnostic> typeErrors,
            List<FormulaDiagnostic> warnings)
        {
            return new FormulaValidationResult
            {
                Valid = syntaxErrors.Count == 0 && referenceErrors.Count == 0 && typeErrors.Count == 0,
                EntityName = entityName,
                FormulaExpression = formulaExpression,
                DeclaredAttributeType = string.IsNullOrEmpty(declaredType) ? null : declaredType,
                InferredAttributeType = inferredType,
                SyntaxErrors = syntaxErrors,
                ReferenceErrors = referenceErrors,
                TypeErrors = typeErrors,
                Warnings = warnings,
                RequiresServerVerification = true,
                ServerVerificationNotice = DefaultServerVerificationNotice
            };
        }

        private static string NormalizeExpression(string? expression)
        {
            var value = expression?.Trim() ?? "";
            return value.StartsWith('=') ? value.Substring(1).TrimStart() : value;
        }

        private static string? NormalizeTargetType(string? attributeType)
        {
            if (string.IsNullOrWhiteSpace(attributeType))
                return null;
            return attributeType.Trim().ToLowerInvariant();
        }

        // =========================================================================
        // Internal Expression Type System
        // =========================================================================

        private enum ExprType
        {
            Unknown,
            Blank,
            String,
            Integer,
            Decimal,
            Float,
            Boolean,
            DateTime,
            Picklist
        }

        private static string? MapExprTypeToAttributeType(ExprType t) => t switch
        {
            ExprType.String => "string",
            ExprType.Integer => "integer",
            ExprType.Decimal => "decimal",
            ExprType.Float => "float",
            ExprType.Boolean => "boolean",
            ExprType.DateTime => "datetime",
            ExprType.Picklist => "picklist",
            _ => null
        };

        private static ExprType MapAttributeMetadataToExprType(AttributeMetadata attr) => attr switch
        {
            StringAttributeMetadata or MemoAttributeMetadata => ExprType.String,
            IntegerAttributeMetadata or BigIntAttributeMetadata => ExprType.Integer,
            DecimalAttributeMetadata or MoneyAttributeMetadata => ExprType.Decimal, // L232.1/L232.2: Money referenced in Power Fx computes as Decimal
            DoubleAttributeMetadata => ExprType.Float,
            BooleanAttributeMetadata => ExprType.Boolean,
            DateTimeAttributeMetadata => ExprType.DateTime,
            PicklistAttributeMetadata or StateAttributeMetadata or StatusAttributeMetadata => ExprType.Picklist,
            _ => ExprType.Unknown
        };

        private static bool IsNumeric(ExprType t) => t is ExprType.Integer or ExprType.Decimal or ExprType.Float;

        private static ExprType CombineNumeric(ExprType left, ExprType right, bool isDivision)
        {
            if (left == ExprType.Float || right == ExprType.Float)
                return ExprType.Float;
            if (left == ExprType.Decimal || right == ExprType.Decimal || isDivision)
                return ExprType.Decimal;
            if (left == ExprType.Integer && right == ExprType.Integer)
                return ExprType.Integer;
            return ExprType.Unknown;
        }

        // =========================================================================
        // Lexer
        // =========================================================================

        private enum TokenKind
        {
            Identifier,
            QuotedIdentifier,
            Number,
            StringLiteral,
            LParen,
            RParen,
            Comma,
            Semicolon,
            Dot,
            Plus,
            Minus,
            Star,
            Slash,
            Caret,
            Ampersand,
            Equals,
            NotEquals,
            Less,
            LessOrEqual,
            Greater,
            GreaterOrEqual,
            AndAnd,
            OrOr,
            Bang,
            EndOfInput
        }

        private sealed record Token(TokenKind Kind, string Text, int Position, int Length, bool IsDecimalLiteral = false);

        private static List<Token> Lex(string input, List<FormulaDiagnostic> syntaxErrors, List<FormulaDiagnostic> warnings)
        {
            var tokens = new List<Token>();
            int i = 0;
            int n = input.Length;

            while (i < n)
            {
                char c = input[i];

                // Whitespace
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                // Line comment //
                if (c == '/' && i + 1 < n && input[i + 1] == '/')
                {
                    i += 2;
                    while (i < n && input[i] != '\r' && input[i] != '\n') i++;
                    continue;
                }

                // Block comment /* ... */
                if (c == '/' && i + 1 < n && input[i + 1] == '*')
                {
                    int start = i;
                    i += 2;
                    bool closed = false;
                    while (i + 1 < n)
                    {
                        if (input[i] == '*' && input[i + 1] == '/')
                        {
                            i += 2;
                            closed = true;
                            break;
                        }
                        i++;
                    }
                    if (!closed)
                    {
                        syntaxErrors.Add(new FormulaDiagnostic
                        {
                            Code = "UNTERMINATED_COMMENT",
                            Message = "Unterminated block comment '/* ... */'.",
                            Token = "/*",
                            Position = start,
                            Length = n - start
                        });
                        break;
                    }
                    continue;
                }

                // String literal "..." (with "" escape)
                if (c == '"')
                {
                    int start = i++;
                    bool closed = false;
                    while (i < n)
                    {
                        if (input[i] == '"')
                        {
                            if (i + 1 < n && input[i + 1] == '"')
                            {
                                i += 2;
                                continue;
                            }
                            i++;
                            closed = true;
                            break;
                        }
                        i++;
                    }
                    if (!closed)
                    {
                        syntaxErrors.Add(new FormulaDiagnostic
                        {
                            Code = "UNTERMINATED_STRING",
                            Message = "Unterminated string literal.",
                            Token = input.Substring(start),
                            Position = start,
                            Length = n - start
                        });
                        break;
                    }
                    tokens.Add(new Token(TokenKind.StringLiteral, input.Substring(start, i - start), start, i - start));
                    continue;
                }

                // Single-quoted identifier '...' (with '' escape)
                if (c == '\'')
                {
                    int start = i++;
                    bool closed = false;
                    while (i < n)
                    {
                        if (input[i] == '\'')
                        {
                            if (i + 1 < n && input[i + 1] == '\'')
                            {
                                i += 2;
                                continue;
                            }
                            i++;
                            closed = true;
                            break;
                        }
                        i++;
                    }
                    if (!closed)
                    {
                        syntaxErrors.Add(new FormulaDiagnostic
                        {
                            Code = "UNTERMINATED_IDENTIFIER",
                            Message = "Unterminated single-quoted identifier.",
                            Token = input.Substring(start),
                            Position = start,
                            Length = n - start
                        });
                        break;
                    }
                    var inner = input.Substring(start + 1, i - start - 2).Replace("''", "'");
                    tokens.Add(new Token(TokenKind.QuotedIdentifier, inner, start, i - start));
                    continue;
                }

                // Number literal
                if (char.IsDigit(c))
                {
                    int start = i;
                    bool hasDot = false;
                    while (i < n && char.IsDigit(input[i])) i++;
                    if (i < n && input[i] == '.' && i + 1 < n && char.IsDigit(input[i + 1]))
                    {
                        hasDot = true;
                        i++;
                        while (i < n && char.IsDigit(input[i])) i++;
                    }
                    tokens.Add(new Token(TokenKind.Number, input.Substring(start, i - start), start, i - start, hasDot));
                    continue;
                }

                // Identifier
                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < n && (char.IsLetterOrDigit(input[i]) || input[i] == '_')) i++;
                    tokens.Add(new Token(TokenKind.Identifier, input.Substring(start, i - start), start, i - start));
                    continue;
                }

                // Two-char operators
                if (i + 1 < n)
                {
                    var two = input.Substring(i, 2);
                    TokenKind? twoKind = two switch
                    {
                        "<>" => TokenKind.NotEquals,
                        "!=" => TokenKind.NotEquals,
                        "<=" => TokenKind.LessOrEqual,
                        ">=" => TokenKind.GreaterOrEqual,
                        "&&" => TokenKind.AndAnd,
                        "||" => TokenKind.OrOr,
                        _ => null
                    };
                    if (twoKind.HasValue)
                    {
                        tokens.Add(new Token(twoKind.Value, two, i, 2));
                        i += 2;
                        continue;
                    }
                }

                // Single-char operators/punctuation
                TokenKind? singleKind = c switch
                {
                    '(' => TokenKind.LParen,
                    ')' => TokenKind.RParen,
                    ',' => TokenKind.Comma,
                    ';' => TokenKind.Semicolon,
                    '.' => TokenKind.Dot,
                    '+' => TokenKind.Plus,
                    '-' => TokenKind.Minus,
                    '*' => TokenKind.Star,
                    '/' => TokenKind.Slash,
                    '^' => TokenKind.Caret,
                    '&' => TokenKind.Ampersand,
                    '=' => TokenKind.Equals,
                    '<' => TokenKind.Less,
                    '>' => TokenKind.Greater,
                    '!' => TokenKind.Bang,
                    _ => null
                };

                if (singleKind.HasValue)
                {
                    if (singleKind.Value == TokenKind.Semicolon)
                    {
                        warnings.Add(new FormulaDiagnostic
                        {
                            Code = "LOCALE_DEPENDENT",
                            Message = "Semicolon ';' argument/statement separator is locale-dependent in Power Fx; use invariant comma ',' separators for Dataverse formula definitions.",
                            Token = ";",
                            Position = i,
                            Length = 1
                        });
                    }
                    tokens.Add(new Token(singleKind.Value, c.ToString(), i, 1));
                    i++;
                    continue;
                }

                syntaxErrors.Add(new FormulaDiagnostic
                {
                    Code = "UNEXPECTED_CHARACTER",
                    Message = $"Unexpected character '{c}' at position {i}.",
                    Token = c.ToString(),
                    Position = i,
                    Length = 1
                });
                i++;
            }

            tokens.Add(new Token(TokenKind.EndOfInput, "", n, 0));
            return tokens;
        }

        // =========================================================================
        // Recursive-Descent Parser + Type Inference
        // =========================================================================

        private sealed class Parser
        {
            private readonly List<Token> _tokens;
            private readonly Dictionary<string, AttributeMetadata> _columns;
            private readonly bool _schemaLoaded;
            private readonly List<FormulaDiagnostic> _syntaxErrors;
            private readonly List<FormulaDiagnostic> _referenceErrors;
            private readonly List<FormulaDiagnostic> _typeErrors;
            private readonly List<FormulaDiagnostic> _warnings;
            private int _pos;

            public Parser(
                List<Token> tokens,
                Dictionary<string, AttributeMetadata> columns,
                bool schemaLoaded,
                List<FormulaDiagnostic> syntaxErrors,
                List<FormulaDiagnostic> referenceErrors,
                List<FormulaDiagnostic> typeErrors,
                List<FormulaDiagnostic> warnings)
            {
                _tokens = tokens;
                _columns = columns;
                _schemaLoaded = schemaLoaded;
                _syntaxErrors = syntaxErrors;
                _referenceErrors = referenceErrors;
                _typeErrors = typeErrors;
                _warnings = warnings;
            }

            private Token Current => _tokens[_pos];
            private Token Peek(int offset) => _pos + offset < _tokens.Count ? _tokens[_pos + offset] : _tokens[^1];
            private Token Advance()
            {
                var t = _tokens[_pos];
                if (_pos < _tokens.Count - 1) _pos++;
                return t;
            }

            public ExprType ParseRoot()
            {
                var result = ParseOr();
                if (Current.Kind != TokenKind.EndOfInput && _syntaxErrors.Count == 0)
                {
                    _syntaxErrors.Add(new FormulaDiagnostic
                    {
                        Code = "UNEXPECTED_TOKEN",
                        Message = $"Unexpected token '{Current.Text}' at position {Current.Position}.",
                        Token = Current.Text,
                        Position = Current.Position,
                        Length = Current.Length
                    });
                }
                return result;
            }

            private ExprType ParseOr()
            {
                var left = ParseAnd();
                while (Current.Kind == TokenKind.OrOr)
                {
                    var op = Advance();
                    var right = ParseAnd();
                    ValidateBooleanBinary(op, left, right);
                    left = ExprType.Boolean;
                }
                return left;
            }

            private ExprType ParseAnd()
            {
                var left = ParseComparison();
                while (Current.Kind == TokenKind.AndAnd)
                {
                    var op = Advance();
                    var right = ParseComparison();
                    ValidateBooleanBinary(op, left, right);
                    left = ExprType.Boolean;
                }
                return left;
            }

            private ExprType ParseComparison()
            {
                var left = ParseConcat();
                while (Current.Kind is TokenKind.Equals or TokenKind.NotEquals
                    or TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual)
                {
                    var op = Advance();
                    var right = ParseConcat();
                    if (op.Kind is TokenKind.Less or TokenKind.LessOrEqual or TokenKind.Greater or TokenKind.GreaterOrEqual)
                    {
                        if (left != ExprType.Unknown && right != ExprType.Unknown &&
                            left != ExprType.Blank && right != ExprType.Blank)
                        {
                            var validOrder =
                                (IsNumeric(left) && IsNumeric(right)) ||
                                (left == ExprType.DateTime && right == ExprType.DateTime) ||
                                (left == ExprType.String && right == ExprType.String);
                            if (!validOrder)
                            {
                                _typeErrors.Add(new FormulaDiagnostic
                                {
                                    Code = "TYPE_MISMATCH",
                                    Message = $"Operator '{op.Text}' cannot compare '{left}' with '{right}'.",
                                    Token = op.Text,
                                    Position = op.Position,
                                    Length = op.Length
                                });
                            }
                        }
                    }
                    left = ExprType.Boolean;
                }
                return left;
            }

            private ExprType ParseConcat()
            {
                var left = ParseAdditive();
                while (Current.Kind == TokenKind.Ampersand)
                {
                    Advance();
                    ParseAdditive();
                    left = ExprType.String;
                }
                return left;
            }

            private ExprType ParseAdditive()
            {
                var left = ParseMultiplicative();
                while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
                {
                    var op = Advance();
                    var right = ParseMultiplicative();
                    if (left == ExprType.Unknown || right == ExprType.Unknown)
                    {
                        left = ExprType.Unknown;
                    }
                    else if (IsNumeric(left) && IsNumeric(right))
                    {
                        left = CombineNumeric(left, right, isDivision: false);
                    }
                    else if (left == ExprType.DateTime && IsNumeric(right))
                    {
                        left = ExprType.DateTime;
                    }
                    else
                    {
                        _typeErrors.Add(new FormulaDiagnostic
                        {
                            Code = "TYPE_MISMATCH",
                            Message = $"Arithmetic operator '{op.Text}' is not supported between '{left}' and '{right}'.",
                            Token = op.Text,
                            Position = op.Position,
                            Length = op.Length
                        });
                        left = ExprType.Unknown;
                    }
                }
                return left;
            }

            private ExprType ParseMultiplicative()
            {
                var left = ParsePower();
                while (Current.Kind is TokenKind.Star or TokenKind.Slash)
                {
                    var op = Advance();
                    var right = ParsePower();
                    if (left == ExprType.Unknown || right == ExprType.Unknown)
                    {
                        left = ExprType.Unknown;
                    }
                    else if (IsNumeric(left) && IsNumeric(right))
                    {
                        left = CombineNumeric(left, right, isDivision: op.Kind == TokenKind.Slash);
                    }
                    else
                    {
                        _typeErrors.Add(new FormulaDiagnostic
                        {
                            Code = "TYPE_MISMATCH",
                            Message = $"Arithmetic operator '{op.Text}' requires numeric operands, got '{left}' and '{right}'.",
                            Token = op.Text,
                            Position = op.Position,
                            Length = op.Length
                        });
                        left = ExprType.Unknown;
                    }
                }
                return left;
            }

            private ExprType ParsePower()
            {
                var left = ParseUnary();
                if (Current.Kind == TokenKind.Caret)
                {
                    var op = Advance();
                    var right = ParsePower();
                    if (left != ExprType.Unknown && right != ExprType.Unknown && (!IsNumeric(left) || !IsNumeric(right)))
                    {
                        _typeErrors.Add(new FormulaDiagnostic
                        {
                            Code = "TYPE_MISMATCH",
                            Message = $"Exponent operator '^' requires numeric operands, got '{left}' and '{right}'.",
                            Token = op.Text,
                            Position = op.Position,
                            Length = op.Length
                        });
                        return ExprType.Unknown;
                    }
                    return ExprType.Float;
                }
                return left;
            }

            private ExprType ParseUnary()
            {
                if (Current.Kind == TokenKind.Bang)
                {
                    var op = Advance();
                    var operand = ParseUnary();
                    if (operand != ExprType.Unknown && operand != ExprType.Boolean && operand != ExprType.Blank)
                    {
                        _typeErrors.Add(new FormulaDiagnostic
                        {
                            Code = "TYPE_MISMATCH",
                            Message = $"Logical negation '!' requires a boolean operand, got '{operand}'.",
                            Token = op.Text,
                            Position = op.Position,
                            Length = op.Length
                        });
                    }
                    return ExprType.Boolean;
                }
                if (Current.Kind is TokenKind.Plus or TokenKind.Minus)
                {
                    var op = Advance();
                    var operand = ParseUnary();
                    if (operand != ExprType.Unknown && !IsNumeric(operand))
                    {
                        _typeErrors.Add(new FormulaDiagnostic
                        {
                            Code = "TYPE_MISMATCH",
                            Message = $"Unary '{op.Text}' requires a numeric operand, got '{operand}'.",
                            Token = op.Text,
                            Position = op.Position,
                            Length = op.Length
                        });
                        return ExprType.Unknown;
                    }
                    return operand;
                }
                return ParsePrimary();
            }

            private ExprType ParsePrimary()
            {
                var tok = Current;

                if (tok.Kind == TokenKind.Number)
                {
                    Advance();
                    return tok.IsDecimalLiteral ? ExprType.Decimal : ExprType.Integer;
                }

                if (tok.Kind == TokenKind.StringLiteral)
                {
                    Advance();
                    return ExprType.String;
                }

                if (tok.Kind == TokenKind.LParen)
                {
                    var open = Advance();
                    if (Current.Kind == TokenKind.RParen)
                    {
                        _syntaxErrors.Add(new FormulaDiagnostic
                        {
                            Code = "EMPTY_PARENTHESES",
                            Message = "Empty parentheses '()' are not valid in Power Fx.",
                            Token = "()",
                            Position = open.Position,
                            Length = 2
                        });
                        Advance();
                        return ExprType.Unknown;
                    }
                    var inner = ParseOr();
                    if (Current.Kind != TokenKind.RParen)
                    {
                        _syntaxErrors.Add(new FormulaDiagnostic
                        {
                            Code = "UNCLOSED_PARENTHESIS",
                            Message = $"Expected closing ')' for '(' at position {open.Position}.",
                            Token = "(",
                            Position = open.Position,
                            Length = 1
                        });
                    }
                    else
                    {
                        Advance();
                    }
                    return inner;
                }

                if (tok.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier)
                {
                    // Function call: Identifier(...)
                    if (tok.Kind == TokenKind.Identifier && Peek(1).Kind == TokenKind.LParen)
                        return ParseFunctionCall();

                    return ParseIdentifierOrMemberAccess();
                }

                _syntaxErrors.Add(new FormulaDiagnostic
                {
                    Code = "EXPECTED_EXPRESSION",
                    Message = tok.Kind == TokenKind.EndOfInput
                        ? $"Unexpected end of expression at position {tok.Position}."
                        : $"Unexpected token '{tok.Text}' at position {tok.Position}.",
                    Token = string.IsNullOrEmpty(tok.Text) ? null : tok.Text,
                    Position = tok.Position,
                    Length = tok.Length
                });
                if (tok.Kind != TokenKind.EndOfInput)
                    Advance();
                return ExprType.Unknown;
            }

            private ExprType ParseIdentifierOrMemberAccess()
            {
                var root = Advance();
                var segments = new List<Token> { root };

                while (Current.Kind == TokenKind.Dot)
                {
                    Advance();
                    if (Current.Kind is TokenKind.Identifier or TokenKind.QuotedIdentifier)
                    {
                        segments.Add(Advance());
                    }
                    else
                    {
                        _syntaxErrors.Add(new FormulaDiagnostic
                        {
                            Code = "EXPECTED_MEMBER_NAME",
                            Message = $"Expected member identifier after '.' at position {Current.Position}.",
                            Token = ".",
                            Position = Current.Position,
                            Length = Current.Length
                        });
                        return ExprType.Unknown;
                    }
                }

                // Boolean literals
                if (segments.Count == 1 && root.Kind == TokenKind.Identifier)
                {
                    if (string.Equals(root.Text, "true", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(root.Text, "false", StringComparison.OrdinalIgnoreCase))
                        return ExprType.Boolean;
                }

                // ThisRecord.<column>
                if (segments.Count >= 2 && string.Equals(root.Text, "ThisRecord", StringComparison.OrdinalIgnoreCase))
                {
                    var colTok = segments[1];
                    return ResolveColumnToken(colTok, hasMoreSegments: segments.Count > 2);
                }

                // Choice/OptionSet enum literal like global_xxx.'100000000' or OptionSet.Value
                if (segments.Count == 2 && segments[1].Kind == TokenKind.QuotedIdentifier &&
                    int.TryParse(segments[1].Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                {
                    return ExprType.Picklist;
                }

                return ResolveColumnToken(root, hasMoreSegments: segments.Count > 1);
            }

            private ExprType ResolveColumnToken(Token colTok, bool hasMoreSegments)
            {
                if (!_schemaLoaded)
                    return ExprType.Unknown;

                if (_columns.TryGetValue(colTok.Text, out var attr))
                {
                    if (hasMoreSegments)
                    {
                        // Lookup dereference (e.g. primarycontactid.fullname) or choice member — requires server-side resolution
                        if (attr is LookupAttributeMetadata)
                            return ExprType.Unknown;
                        if (attr is PicklistAttributeMetadata or StateAttributeMetadata or StatusAttributeMetadata)
                            return ExprType.Picklist;
                    }
                    return MapAttributeMetadataToExprType(attr);
                }

                _referenceErrors.Add(new FormulaDiagnostic
                {
                    Code = "UNKNOWN_COLUMN",
                    Message = $"Column '{colTok.Text}' does not exist on the target table.",
                    Token = colTok.Text,
                    Position = colTok.Position,
                    Length = colTok.Length
                });
                return ExprType.Unknown;
            }

            private ExprType ParseFunctionCall()
            {
                var fnTok = Advance();
                var openParen = Advance(); // '('
                var args = new List<ExprType>();

                if (Current.Kind != TokenKind.RParen)
                {
                    while (true)
                    {
                        args.Add(ParseOr());
                        if (Current.Kind is TokenKind.Comma or TokenKind.Semicolon)
                        {
                            Advance();
                            if (Current.Kind == TokenKind.RParen)
                            {
                                _syntaxErrors.Add(new FormulaDiagnostic
                                {
                                    Code = "TRAILING_SEPARATOR",
                                    Message = $"Missing argument before ')' in call to '{fnTok.Text}'.",
                                    Token = ")",
                                    Position = Current.Position,
                                    Length = 1
                                });
                                break;
                            }
                            continue;
                        }
                        break;
                    }
                }

                if (Current.Kind != TokenKind.RParen)
                {
                    _syntaxErrors.Add(new FormulaDiagnostic
                    {
                        Code = "UNCLOSED_PARENTHESIS",
                        Message = $"Expected closing ')' for function call '{fnTok.Text}' starting at position {openParen.Position}.",
                        Token = fnTok.Text,
                        Position = openParen.Position,
                        Length = 1
                    });
                }
                else
                {
                    Advance();
                }

                var fnName = fnTok.Text;
                if (UnsupportedPowerFxFunctions.Contains(fnName))
                {
                    _warnings.Add(new FormulaDiagnostic
                    {
                        Code = "UNSUPPORTED_FUNCTION",
                        Message = $"Function '{fnName}' is not supported in Dataverse Power Fx formula columns.",
                        Token = fnName,
                        Position = fnTok.Position,
                        Length = fnTok.Length
                    });
                    return ExprType.Unknown;
                }

                if (LocaleDependentFunctions.Contains(fnName) && args.Count <= 1)
                {
                    _warnings.Add(new FormulaDiagnostic
                    {
                        Code = "LOCALE_DEPENDENT",
                        Message = $"Function '{fnName}' depends on user/environment locale when called without an explicit language tag.",
                        Token = fnName,
                        Position = fnTok.Position,
                        Length = fnTok.Length
                    });
                }

                return InferFunctionReturnType(fnTok, args);
            }

            private ExprType InferFunctionReturnType(Token fnTok, List<ExprType> args)
            {
                var name = fnTok.Text.ToLowerInvariant();
                switch (name)
                {
                    case "blank":
                        return ExprType.Blank;

                    case "concatenate":
                    case "text":
                    case "left":
                    case "right":
                    case "mid":
                    case "lower":
                    case "upper":
                    case "proper":
                    case "trim":
                    case "trimends":
                    case "replace":
                    case "substitute":
                    case "char":
                    case "plaintext":
                    case "encodeurl":
                        if (name == "text" && args.Count >= 2)
                        {
                            _warnings.Add(new FormulaDiagnostic
                            {
                                Code = "LOCALE_DEPENDENT",
                                Message = "Text() with a format string may behave differently across locales unless an explicit language tag is supplied.",
                                Token = fnTok.Text,
                                Position = fnTok.Position,
                                Length = fnTok.Length
                            });
                        }
                        return ExprType.String;

                    case "and":
                    case "or":
                    case "not":
                    case "isblank":
                    case "startswith":
                    case "endswith":
                    case "boolean":
                        return ExprType.Boolean;

                    case "len":
                    case "find":
                    case "int":
                    case "year":
                    case "month":
                    case "day":
                    case "hour":
                    case "minute":
                    case "second":
                    case "weekday":
                    case "weeknum":
                    case "isoweeknum":
                    case "timezoneoffset":
                    case "datediff":
                        return ExprType.Integer;

                    case "decimal":
                    case "value":
                    case "round":
                    case "roundup":
                    case "rounddown":
                    case "abs":
                    case "mod":
                        return name == "abs" && args.Count == 1 && args[0] == ExprType.Integer
                            ? ExprType.Integer
                            : ExprType.Decimal;

                    case "float":
                    case "power":
                    case "sqrt":
                    case "exp":
                    case "ln":
                    case "log":
                        return ExprType.Float;

                    case "now":
                    case "today":
                    case "utcnow":
                    case "utctoday":
                    case "date":
                    case "datetime":
                    case "dateadd":
                    case "datevalue":
                    case "datetimevalue":
                    case "edate":
                    case "eomonth":
                        return ExprType.DateTime;

                    case "if":
                        return InferIfReturnType(fnTok, args);

                    case "coalesce":
                        return InferUnifiedReturnType(fnTok, args);

                    case "switch":
                        return InferSwitchReturnType(fnTok, args);

                    default:
                        return ExprType.Unknown;
                }
            }

            private ExprType InferIfReturnType(Token fnTok, List<ExprType> args)
            {
                if (args.Count < 2)
                {
                    _syntaxErrors.Add(new FormulaDiagnostic
                    {
                        Code = "INVALID_ARG_COUNT",
                        Message = "If() requires at least 2 arguments (condition, thenResult).",
                        Token = fnTok.Text,
                        Position = fnTok.Position,
                        Length = fnTok.Length
                    });
                    return ExprType.Unknown;
                }

                // Result branches are at odd indices (1, 3, ...) plus optional trailing else at even index (args.Count - 1 when args.Count is odd)
                var branchTypes = new List<ExprType>();
                for (int i = 1; i < args.Count; i += 2)
                    branchTypes.Add(args[i]);
                if (args.Count % 2 == 1)
                    branchTypes.Add(args[^1]);

                return InferUnifiedReturnType(fnTok, branchTypes);
            }

            private ExprType InferSwitchReturnType(Token fnTok, List<ExprType> args)
            {
                if (args.Count < 3)
                    return ExprType.Unknown;

                var branchTypes = new List<ExprType>();
                for (int i = 2; i < args.Count; i += 2)
                    branchTypes.Add(args[i]);
                if (args.Count % 2 == 0)
                    branchTypes.Add(args[^1]);

                return InferUnifiedReturnType(fnTok, branchTypes);
            }

            private ExprType InferUnifiedReturnType(Token fnTok, List<ExprType> branchTypes)
            {
                ExprType? unified = null;
                foreach (var bt in branchTypes)
                {
                    if (bt == ExprType.Blank)
                        continue;
                    if (bt == ExprType.Unknown)
                        return ExprType.Unknown;

                    if (!unified.HasValue)
                    {
                        unified = bt;
                    }
                    else if (unified.Value == bt)
                    {
                        continue;
                    }
                    else if (IsNumeric(unified.Value) && IsNumeric(bt))
                    {
                        unified = CombineNumeric(unified.Value, bt, isDivision: false);
                    }
                    else
                    {
                        _typeErrors.Add(new FormulaDiagnostic
                        {
                            Code = "TYPE_MISMATCH",
                            Message = $"Incompatible branch types '{unified.Value}' and '{bt}' in '{fnTok.Text}()'.",
                            Token = fnTok.Text,
                            Position = fnTok.Position,
                            Length = fnTok.Length
                        });
                        return ExprType.Unknown;
                    }
                }
                return unified ?? ExprType.Unknown;
            }

            private void ValidateBooleanBinary(Token op, ExprType left, ExprType right)
            {
                if (left != ExprType.Unknown && left != ExprType.Boolean && left != ExprType.Blank)
                {
                    _typeErrors.Add(new FormulaDiagnostic
                    {
                        Code = "TYPE_MISMATCH",
                        Message = $"Logical operator '{op.Text}' requires boolean operands, got '{left}'.",
                        Token = op.Text,
                        Position = op.Position,
                        Length = op.Length
                    });
                }
                if (right != ExprType.Unknown && right != ExprType.Boolean && right != ExprType.Blank)
                {
                    _typeErrors.Add(new FormulaDiagnostic
                    {
                        Code = "TYPE_MISMATCH",
                        Message = $"Logical operator '{op.Text}' requires boolean operands, got '{right}'.",
                        Token = op.Text,
                        Position = op.Position,
                        Length = op.Length
                    });
                }
            }
        }
    }
}
