#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class FormulaValidationOperationsTests
{
    private static EntityMetadata BuildAccountSchema()
    {
        var meta = new EntityMetadata { LogicalName = "account" };
        var attrs = new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "name" },
            new MemoAttributeMetadata { LogicalName = "description" },
            new IntegerAttributeMetadata { LogicalName = "numberofemployees" },
            new BigIntAttributeMetadata { LogicalName = "versionnumber" },
            new DecimalAttributeMetadata { LogicalName = "creditlimit" },
            new DoubleAttributeMetadata { LogicalName = "address1_latitude" },
            new MoneyAttributeMetadata { LogicalName = "revenue" },
            new BooleanAttributeMetadata { LogicalName = "donotemail" },
            new DateTimeAttributeMetadata { LogicalName = "createdon" },
            new PicklistAttributeMetadata { LogicalName = "industrycode" },
            new StateAttributeMetadata { LogicalName = "statecode" },
            new StatusAttributeMetadata { LogicalName = "statuscode" },
            new LookupAttributeMetadata { LogicalName = "primarycontactid" }
        };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(meta, attrs);
        return meta;
    }

    [TestMethod]
    public void Lexer_CoversCommentsStringsIdentifiersOperatorsAndErrors()
    {
        var schema = BuildAccountSchema();

        // Line comment, block comment, escaped quotes, decimals, two-char operators, semicolon warning
        var r1 = FormulaValidationOperations.AnalyzeFormula(
            "// line comment\n/* block comment */ \"a\"\"b\" & 'na''me'; If(1 <= 2 && 3 >= 2 || 4 <> 5 || 6 != 7, 1.5, 2)",
            schema);
        Assert.IsTrue(r1.Warnings.Any(w => w.Code == "LOCALE_DEPENDENT"));

        // Unterminated block comment
        var r2 = FormulaValidationOperations.AnalyzeFormula("/* unterminated", schema);
        Assert.IsTrue(r2.SyntaxErrors.Any(e => e.Code == "UNTERMINATED_COMMENT"));

        // Unterminated string literal
        var r3 = FormulaValidationOperations.AnalyzeFormula("\"unterminated", schema);
        Assert.IsTrue(r3.SyntaxErrors.Any(e => e.Code == "UNTERMINATED_STRING"));

        // Unterminated single-quoted identifier
        var r4 = FormulaValidationOperations.AnalyzeFormula("'unterminated", schema);
        Assert.IsTrue(r4.SyntaxErrors.Any(e => e.Code == "UNTERMINATED_IDENTIFIER"));

        // Unexpected character
        var r5 = FormulaValidationOperations.AnalyzeFormula("1 @ 2", schema);
        Assert.IsTrue(r5.SyntaxErrors.Any(e => e.Code == "UNEXPECTED_CHARACTER"));

        // Unterminated string after escaped quote
        var r6 = FormulaValidationOperations.AnalyzeFormula("\"abc\"\"def", schema);
        Assert.IsTrue(r6.SyntaxErrors.Any(e => e.Code == "UNTERMINATED_STRING"));
    }

    [TestMethod]
    public void Parser_UnaryPrimaryMemberAccessAndSyntaxErrors()
    {
        var schema = BuildAccountSchema();

        // Valid unary !, +, -
        Assert.IsTrue(FormulaValidationOperations.AnalyzeFormula("!donotemail", schema).Valid);
        Assert.IsTrue(FormulaValidationOperations.AnalyzeFormula("+numberofemployees", schema).Valid);
        Assert.IsTrue(FormulaValidationOperations.AnalyzeFormula("-creditlimit", schema).Valid);

        // Type mismatch unary !, +, -
        var badBang = FormulaValidationOperations.AnalyzeFormula("!name", schema);
        Assert.IsTrue(badBang.TypeErrors.Any(e => e.Code == "TYPE_MISMATCH"));

        var badMinus = FormulaValidationOperations.AnalyzeFormula("-name", schema);
        Assert.IsTrue(badMinus.TypeErrors.Any(e => e.Code == "TYPE_MISMATCH"));

        // Empty parens & unclosed parens
        var emptyParens = FormulaValidationOperations.AnalyzeFormula("()", schema);
        Assert.IsTrue(emptyParens.SyntaxErrors.Any(e => e.Code == "EMPTY_PARENTHESES"));

        var unclosed = FormulaValidationOperations.AnalyzeFormula("(1 + 2", schema);
        Assert.IsTrue(unclosed.SyntaxErrors.Any(e => e.Code == "UNCLOSED_PARENTHESIS"));

        // Unexpected token / trailing operator
        var badExpr = FormulaValidationOperations.AnalyzeFormula("1 +", schema);
        Assert.IsTrue(badExpr.SyntaxErrors.Any(e => e.Code == "EXPECTED_EXPRESSION"));

        var badStart = FormulaValidationOperations.AnalyzeFormula(")", schema);
        Assert.IsTrue(badStart.SyntaxErrors.Any(e => e.Code == "EXPECTED_EXPRESSION"));

        // Member access errors & valid forms
        var badMember = FormulaValidationOperations.AnalyzeFormula("name.", schema);
        Assert.IsTrue(badMember.SyntaxErrors.Any(e => e.Code == "EXPECTED_MEMBER_NAME"));

        Assert.IsTrue(FormulaValidationOperations.AnalyzeFormula("ThisRecord.name", schema).Valid);
        Assert.IsTrue(FormulaValidationOperations.AnalyzeFormula("global_choice.'100000000'", schema).Valid);
        Assert.IsTrue(FormulaValidationOperations.AnalyzeFormula("primarycontactid.fullname", schema).Valid);
        Assert.IsTrue(FormulaValidationOperations.AnalyzeFormula("industrycode.Value", schema).Valid);
        Assert.IsTrue(FormulaValidationOperations.AnalyzeFormula("true && false", schema).Valid);

        var unknownCol = FormulaValidationOperations.AnalyzeFormula("doesnotexist + 1", schema);
        Assert.IsTrue(unknownCol.ReferenceErrors.Any(e => e.Code == "UNKNOWN_COLUMN"));
    }

    [TestMethod]
    public void Parser_BooleanBinaryAndArithmeticTypeChecks()
    {
        var schema = BuildAccountSchema();

        var badAnd = FormulaValidationOperations.AnalyzeFormula("name && donotemail", schema);
        Assert.IsTrue(badAnd.TypeErrors.Any(e => e.Code == "TYPE_MISMATCH"));

        var badAndRight = FormulaValidationOperations.AnalyzeFormula("donotemail && name", schema);
        Assert.IsTrue(badAndRight.TypeErrors.Any(e => e.Code == "TYPE_MISMATCH"));

        var badOr = FormulaValidationOperations.AnalyzeFormula("1 || 2", schema);
        Assert.IsTrue(badOr.TypeErrors.Any(e => e.Code == "TYPE_MISMATCH"));

        var badPow = FormulaValidationOperations.AnalyzeFormula("name ^ 2", schema);
        Assert.IsTrue(badPow.TypeErrors.Any(e => e.Code == "TYPE_MISMATCH"));

        var validPow = FormulaValidationOperations.AnalyzeFormula("numberofemployees ^ 2", schema);
        Assert.AreEqual("float", validPow.InferredAttributeType);
    }

    [TestMethod]
    public void Parser_FunctionCalls_ReturnTypesAndWarnings()
    {
        var schema = BuildAccountSchema();

        // Trailing separator & unclosed function call
        var trailing = FormulaValidationOperations.AnalyzeFormula("Concatenate(name,)", schema);
        Assert.IsTrue(trailing.SyntaxErrors.Any(e => e.Code == "TRAILING_SEPARATOR"));

        var unclosedFn = FormulaValidationOperations.AnalyzeFormula("Concatenate(name", schema);
        Assert.IsTrue(unclosedFn.SyntaxErrors.Any(e => e.Code == "UNCLOSED_PARENTHESIS"));

        // Unsupported function warning
        var unsup = FormulaValidationOperations.AnalyzeFormula("LookUp(account, name = \"a\")", schema);
        Assert.IsTrue(unsup.Warnings.Any(w => w.Code == "UNSUPPORTED_FUNCTION"));

        // Locale-dependent function warning (1 arg) and Text format warning (2 args)
        var loc = FormulaValidationOperations.AnalyzeFormula("Value(name)", schema);
        Assert.IsTrue(loc.Warnings.Any(w => w.Code == "LOCALE_DEPENDENT"));

        var textFmt = FormulaValidationOperations.AnalyzeFormula("Text(revenue, \"#,##0.00\")", schema);
        Assert.IsTrue(textFmt.Warnings.Any(w => w.Code == "LOCALE_DEPENDENT"));
        Assert.AreEqual("string", textFmt.InferredAttributeType);

        // Return type families
        Assert.AreEqual("boolean", FormulaValidationOperations.AnalyzeFormula("IsBlank(name)", schema).InferredAttributeType);
        Assert.AreEqual("integer", FormulaValidationOperations.AnalyzeFormula("Len(name)", schema).InferredAttributeType);
        Assert.AreEqual("integer", FormulaValidationOperations.AnalyzeFormula("Abs(numberofemployees)", schema).InferredAttributeType);
        Assert.AreEqual("decimal", FormulaValidationOperations.AnalyzeFormula("Abs(creditlimit)", schema).InferredAttributeType);
        Assert.AreEqual("float", FormulaValidationOperations.AnalyzeFormula("Sqrt(creditlimit)", schema).InferredAttributeType);
        Assert.AreEqual("datetime", FormulaValidationOperations.AnalyzeFormula("Now()", schema).InferredAttributeType);
        Assert.AreEqual("string", FormulaValidationOperations.AnalyzeFormula("Upper(description)", schema).InferredAttributeType);
        Assert.IsNull(FormulaValidationOperations.AnalyzeFormula("Blank()", schema).InferredAttributeType);
        Assert.IsNull(FormulaValidationOperations.AnalyzeFormula("CustomUnknownFn(1)", schema).InferredAttributeType);

        // If / Switch / Coalesce
        var badIf = FormulaValidationOperations.AnalyzeFormula("If(donotemail)", schema);
        Assert.IsTrue(badIf.SyntaxErrors.Any(e => e.Code == "INVALID_ARG_COUNT"));

        var goodIf = FormulaValidationOperations.AnalyzeFormula("If(donotemail, 1, 2.5)", schema);
        Assert.AreEqual("decimal", goodIf.InferredAttributeType);

        var conflictIf = FormulaValidationOperations.AnalyzeFormula("If(donotemail, \"a\", 1)", schema);
        Assert.IsTrue(conflictIf.TypeErrors.Any(e => e.Code == "TYPE_MISMATCH"));

        var ifWithBlank = FormulaValidationOperations.AnalyzeFormula("If(donotemail, Blank(), \"ok\")", schema);
        Assert.AreEqual("string", ifWithBlank.InferredAttributeType);

        var shortSwitch = FormulaValidationOperations.AnalyzeFormula("Switch(name, \"a\")", schema);
        Assert.IsNull(shortSwitch.InferredAttributeType);

        var goodSwitch = FormulaValidationOperations.AnalyzeFormula("Switch(statecode, 0, \"Active\", 1, \"Inactive\", \"Other\")", schema);
        Assert.AreEqual("string", goodSwitch.InferredAttributeType);

        var goodCoalesce = FormulaValidationOperations.AnalyzeFormula("Coalesce(revenue, creditlimit, 0)", schema);
        Assert.AreEqual("decimal", goodCoalesce.InferredAttributeType);

        // Unknown schema (null entityMetadata)
        var noSchema = FormulaValidationOperations.AnalyzeFormula("somecol + 1", null);
        Assert.IsNotNull(noSchema);
    }

    [TestMethod]
    public void ValidateFormula_NullAndEmptyArgs_AndBlockedTypes()
    {
        var r1 = FormulaValidationOperations.ValidateFormula(null, "", "1 + 1");
        Assert.IsTrue(r1.IsError == true);

        var r2 = FormulaValidationOperations.ValidateFormula(null, "account", "");
        Assert.IsTrue(r2.IsError == true);

        var r3 = FormulaValidationOperations.ValidateFormula(null, "account", "1 + 1", "integer");
        Assert.IsFalse(r3.IsError == true);

        var blocked = FormulaValidationOperations.AnalyzeFormula("revenue", BuildAccountSchema(), "money");
        Assert.IsTrue(blocked.TypeErrors.Any(e => e.Code == "BLOCKED_TARGET_TYPE"));
    }
}
