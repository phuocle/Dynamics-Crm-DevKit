#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli;

[TestClass]
public sealed class FormulaColumnSpecCoverageTests_Step8A
{
    // =========================================================================
    // L232.1 [B]: Block money and memo as target attribute_type (0 writes)
    // =========================================================================

    [TestMethod]
    public void L232_1_PowerFx_BlocksMoneyAndMemoTargetTypes_ZeroWrites()
    {
        var entity = CreateAccountWithFormulaColumns();
        var org = new TrackingFormulaOrgService(entity);
        var tool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);

        // CREATE blocked for money (0 writes)
        var moneyCreate = tool.manage_column(
            entity_name: "account",
            attribute_type: "money",
            display_name: "Total Amount",
            solution_name: "devkit",
            formula_expression: "amount + fee");
        AssertError(moneyCreate, "not supported");

        // CREATE blocked for memo (0 writes)
        var memoCreate = tool.manage_column(
            entity_name: "account",
            attribute_type: "memo",
            display_name: "Full Summary",
            solution_name: "devkit",
            formula_expression: "firstname & \" \" & lastname");
        AssertError(memoCreate, "not supported");

        Assert.AreEqual(0, org.WriteCount, "Blocked money/memo Power Fx creates must execute 0 writes.");

        // validate_formula reports BLOCKED_TARGET_TYPE for both money and memo
        var moneyAnalysis = FormulaValidationOperations.AnalyzeFormula("amount + fee", entity, expectedAttributeType: "money");
        Assert.IsFalse(moneyAnalysis.Valid);
        Assert.IsTrue(moneyAnalysis.TypeErrors.Any(e => e.Code == "BLOCKED_TARGET_TYPE"));

        var memoAnalysis = FormulaValidationOperations.AnalyzeFormula("firstname & \" \" & lastname", entity, expectedAttributeType: "memo");
        Assert.IsFalse(memoAnalysis.Valid);
        Assert.IsTrue(memoAnalysis.TypeErrors.Any(e => e.Code == "BLOCKED_TARGET_TYPE"));
    }

    [TestMethod]
    public void L232_1_PowerFx_AllowsMoneyColumnReferenceOutputtingDecimalOrString()
    {
        var entity = CreateAccountWithFormulaColumns();

        // Referencing Money column 'revenue' in arithmetic -> infers decimal (valid)
        var decAnalysis = FormulaValidationOperations.AnalyzeFormula("revenue * 1.1", entity, expectedAttributeType: "decimal");
        Assert.IsTrue(decAnalysis.Valid, "Referencing money column in decimal output formula must be allowed.");
        Assert.AreEqual("decimal", decAnalysis.InferredAttributeType);
        Assert.AreEqual(0, decAnalysis.TypeErrors.Count);

        // Referencing Money column 'revenue' in Text output -> infers string (valid)
        var strAnalysis = FormulaValidationOperations.AnalyzeFormula("\"$\" & revenue", entity, expectedAttributeType: "string");
        Assert.IsTrue(strAnalysis.Valid, "Referencing money column in string output formula must be allowed.");
        Assert.AreEqual("string", strAnalysis.InferredAttributeType);
        Assert.AreEqual(0, strAnalysis.TypeErrors.Count);
    }

    // =========================================================================
    // L232.2: Deterministic attribute_type inference & conflict/ambiguity rejection
    // =========================================================================

    [TestMethod]
    public void L232_2_DeterministicInference_DecimalStringBooleanDateTime()
    {
        var entity = CreateAccountWithFormulaColumns();

        // Decimal + Decimal -> decimal
        var decResult = FormulaValidationOperations.AnalyzeFormula("amount + fee", entity);
        Assert.IsTrue(decResult.Valid);
        Assert.AreEqual("decimal", decResult.InferredAttributeType);

        // String concat -> string
        var strResult = FormulaValidationOperations.AnalyzeFormula("firstname & \" \" & lastname", entity);
        Assert.IsTrue(strResult.Valid);
        Assert.AreEqual("string", strResult.InferredAttributeType);

        // Comparison -> boolean
        var boolResult = FormulaValidationOperations.AnalyzeFormula("amount > fee", entity);
        Assert.IsTrue(boolResult.Valid);
        Assert.AreEqual("boolean", boolResult.InferredAttributeType);

        // DateAdd -> datetime
        var dtResult = FormulaValidationOperations.AnalyzeFormula("DateAdd(createdon, 7)", entity);
        Assert.IsTrue(dtResult.Valid);
        Assert.AreEqual("datetime", dtResult.InferredAttributeType);

        // CREATE with omitted attribute_type infers 'decimal' deterministically (DryRun, 0 writes)
        var org = new TrackingFormulaOrgService(entity);
        var dryTool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = true }, new McpExecutionContext(false), null!);
        var createRes = dryTool.manage_column(
            entity_name: "account",
            display_name: "Total Amount",
            solution_name: "devkit",
            formula_expression: "amount + fee");
        AssertSuccess(createRes, "Would CREATE Decimal column");
        Assert.AreEqual(0, org.WriteCount);
    }

    [TestMethod]
    public void L232_2_AmbiguousOrConflictingType_Rejected_NeverGuessesFromName_ZeroWrites()
    {
        var entity = CreateAccountWithFormulaColumns();
        var org = new TrackingFormulaOrgService(entity);
        var tool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);

        // Ambiguous lookup dereference with omitted attribute_type -> rejected even when display_name suggests a type
        var ambiguousRes = tool.manage_column(
            entity_name: "account",
            display_name: "Total Price Count",
            solution_name: "devkit",
            formula_expression: "primarycontactid.creditlimit");
        AssertError(ambiguousRes, "Cannot infer attribute_type");
        Assert.AreEqual(0, org.WriteCount);

        // Conflicting declared attribute_type: string concat declared as integer -> rejected (0 writes)
        var conflictStrInt = tool.manage_column(
            entity_name: "account",
            attribute_type: "integer",
            display_name: "Bad Int",
            solution_name: "devkit",
            formula_expression: "firstname & \" \" & lastname");
        AssertError(conflictStrInt, "conflicts with declared attribute_type 'integer'");
        Assert.AreEqual(0, org.WriteCount);

        // Conflicting declared attribute_type: Decimal + Decimal declared as boolean -> rejected (0 writes)
        var conflictDecBool = tool.manage_column(
            entity_name: "account",
            attribute_type: "boolean",
            display_name: "Bad Bool",
            solution_name: "devkit",
            formula_expression: "amount + fee");
        AssertError(conflictDecBool, "conflicts with declared attribute_type 'boolean'");
        Assert.AreEqual(0, org.WriteCount);
    }

    // =========================================================================
    // L232.3: Read-only validate_formula (0 writes)
    // =========================================================================

    [TestMethod]
    public void L232_3_ValidateFormula_ValidExpression_ZeroWrites()
    {
        var entity = CreateAccountWithFormulaColumns();
        var org = new TrackingFormulaOrgService(entity);
        var tool = new ManageColumnTool(org, new McpDryRunOptions { DryRun = false }, new McpExecutionContext(false), null!);

        var res = tool.validate_formula("account", "=amount + fee", "decimal");
        AssertSuccess(res, "locally valid");
        Assert.AreEqual(0, org.WriteCount, "validate_formula must never write metadata.");

        var json = JsonSerializer.Serialize(res.StructuredContent);
        StringAssert.Contains(json, "\"valid\":true");
        StringAssert.Contains(json, "\"inferredAttributeType\":\"decimal\"");
        StringAssert.Contains(json, "\"requiresServerVerification\":true");
        StringAssert.Contains(json, "\"serverVerificationNotice\":");
    }

    [TestMethod]
    public void L232_3_ValidateFormula_SeparatesSyntaxReferenceTypeErrorsAndWarnings_ZeroWrites()
    {
        var entity = CreateAccountWithFormulaColumns();

        // 1. Syntax/parser error with token & position
        var syntaxRes = FormulaValidationOperations.AnalyzeFormula("amount + (fee * 2", entity);
        Assert.IsFalse(syntaxRes.Valid);
        Assert.IsTrue(syntaxRes.SyntaxErrors.Count > 0);
        Assert.IsNotNull(syntaxRes.SyntaxErrors[0].Position);
        Assert.AreEqual(0, syntaxRes.ReferenceErrors.Count);

        // 2. Missing column reference error identifying exact token 'missing_fee'
        var refRes = FormulaValidationOperations.AnalyzeFormula("amount + missing_fee", entity);
        Assert.IsFalse(refRes.Valid);
        Assert.AreEqual(0, refRes.SyntaxErrors.Count);
        Assert.AreEqual(1, refRes.ReferenceErrors.Count);
        Assert.AreEqual("UNKNOWN_COLUMN", refRes.ReferenceErrors[0].Code);
        Assert.AreEqual("missing_fee", refRes.ReferenceErrors[0].Token);
        Assert.AreEqual(9, refRes.ReferenceErrors[0].Position);

        // 3. Type mismatch error (incompatible branches in If)
        var typeRes = FormulaValidationOperations.AnalyzeFormula("If(amount > 0, \"Yes\", 123)", entity);
        Assert.IsFalse(typeRes.Valid);
        Assert.AreEqual(0, typeRes.SyntaxErrors.Count);
        Assert.AreEqual(0, typeRes.ReferenceErrors.Count);
        Assert.IsTrue(typeRes.TypeErrors.Any(e => e.Code == "TYPE_MISMATCH"));

        // 4. Unsupported function warning (Patch)
        var unsupRes = FormulaValidationOperations.AnalyzeFormula("Patch(account, ThisRecord)", entity);
        Assert.IsTrue(unsupRes.Warnings.Any(w => w.Code == "UNSUPPORTED_FUNCTION" && w.Token == "Patch"));

        // 5. Locale-dependent warnings (semicolon separator & Value without language tag)
        var semiRes = FormulaValidationOperations.AnalyzeFormula("If(amount > 0; \"Yes\"; \"No\")", entity);
        Assert.IsTrue(semiRes.Warnings.Any(w => w.Code == "LOCALE_DEPENDENT" && w.Token == ";"));

        var valueRes = FormulaValidationOperations.AnalyzeFormula("Value(firstname)", entity);
        Assert.IsTrue(valueRes.Warnings.Any(w => w.Code == "LOCALE_DEPENDENT" && w.Token == "Value"));

        // Always includes server verification notice
        Assert.IsTrue(valueRes.RequiresServerVerification);
        Assert.IsFalse(string.IsNullOrWhiteSpace(valueRes.ServerVerificationNotice));
    }

    [TestMethod]
    public void L232_3_ValidateFormula_RunValidateFormulaWorksInReadOnlyMode_ZeroWrites()
    {
        var entity = CreateAccountWithFormulaColumns();
        var org = new TrackingFormulaOrgService(entity);
        var bundle = new ConnectionBundle(
            envId: "default",
            client: null!,
            dryRun: true,
            impersonating: null,
            orgService: org,
            orgServiceAsync: null!,
            connectionInfo: null!,
            webApi: null!,
            metadata: null!);

        var payload = McpPayload.From(JsonNode.Parse("{\"formula_expression\":\"amount + fee\",\"attribute_type\":\"decimal\"}")!.AsObject());
        var res = FormulaValidationOperations.RunValidateFormula(bundle, "account", payload, CancellationToken.None);

        AssertSuccess(res, "locally valid");
        Assert.AreEqual(0, org.WriteCount, "validate_formula must execute 0 writes even when called via ConnectionBundle.");
    }

    // =========================================================================
    // Test Helpers
    // =========================================================================

    private static EntityMetadata CreateAccountWithFormulaColumns()
    {
        var entity = new EntityMetadata { LogicalName = "account", SchemaName = "Account" };
        var attrs = new AttributeMetadata[]
        {
            new DecimalAttributeMetadata { LogicalName = "amount", SchemaName = "Amount" },
            new DecimalAttributeMetadata { LogicalName = "fee", SchemaName = "Fee" },
            new MoneyAttributeMetadata { LogicalName = "revenue", SchemaName = "Revenue" },
            new StringAttributeMetadata { LogicalName = "firstname", SchemaName = "FirstName" },
            new StringAttributeMetadata { LogicalName = "lastname", SchemaName = "LastName" },
            new DateTimeAttributeMetadata { LogicalName = "createdon", SchemaName = "CreatedOn" },
            new LookupAttributeMetadata { LogicalName = "primarycontactid", SchemaName = "PrimaryContactId" }
        };
        var prop = typeof(EntityMetadata).GetProperty("Attributes", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        prop?.SetValue(entity, attrs);
        return entity;
    }

    private static void AssertError(CallToolResult result, string expectedText)
    {
        Assert.IsTrue(result.IsError == true, $"Expected error containing '{expectedText}', got success: {GetText(result)}");
        StringAssert.Contains(GetText(result), expectedText);
    }

    private static void AssertSuccess(CallToolResult result, string expectedText)
    {
        Assert.IsFalse(result.IsError == true, $"Expected success containing '{expectedText}', got error: {GetText(result)}");
        StringAssert.Contains(GetText(result), expectedText);
    }

    private static string GetText(CallToolResult result) =>
        result.Content?.OfType<TextContentBlock>().FirstOrDefault()?.Text ?? "";

    private sealed class TrackingFormulaOrgService : IOrganizationService
    {
        private readonly EntityMetadata _entity;
        public int WriteCount { get; private set; }

        public TrackingFormulaOrgService(EntityMetadata entity) => _entity = entity;

        public Guid Create(Entity entity) { WriteCount++; return Guid.NewGuid(); }
        public void Update(Entity entity) { WriteCount++; }
        public void Delete(string entityName, Guid id) { WriteCount++; }
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { WriteCount++; }
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { WriteCount++; }
        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (string.Equals(entityName, "publisher", StringComparison.OrdinalIgnoreCase))
                return new Entity("publisher", id) { ["customizationprefix"] = "devkit", ["customizationoptionvalueprefix"] = 10000 };
            return new Entity(entityName, id);
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is QueryExpression qe)
            {
                if (string.Equals(qe.EntityName, "organization", StringComparison.OrdinalIgnoreCase))
                    return new EntityCollection(new[] { new Entity("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } });

                if (string.Equals(qe.EntityName, "solution", StringComparison.OrdinalIgnoreCase))
                {
                    var pubId = Guid.NewGuid();
                    var sol = new Entity("solution", Guid.NewGuid())
                    {
                        ["uniquename"] = "devkit",
                        ["friendlyname"] = "DevKit",
                        ["ismanaged"] = false,
                        ["publisherid"] = new EntityReference("publisher", pubId),
                        ["pub.customizationprefix"] = new AliasedValue("publisher", "customizationprefix", "devkit"),
                        ["pub.customizationoptionvalueprefix"] = new AliasedValue("publisher", "customizationoptionvalueprefix", 10000)
                    };
                    return new EntityCollection(new[] { sol });
                }
            }
            return new EntityCollection();
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            switch (request)
            {
                case RetrieveAllEntitiesRequest:
                {
                    var resp = new RetrieveAllEntitiesResponse();
                    resp.Results["EntityMetadata"] = new[] { _entity };
                    return resp;
                }
                case RetrieveEntityRequest req when string.Equals(req.LogicalName, _entity.LogicalName, StringComparison.OrdinalIgnoreCase):
                {
                    var resp = new RetrieveEntityResponse();
                    resp.Results["EntityMetadata"] = _entity;
                    return resp;
                }
                case RetrieveAttributeRequest req:
                {
                    var match = _entity.Attributes?.FirstOrDefault(a => string.Equals(a.LogicalName, req.LogicalName, StringComparison.OrdinalIgnoreCase));
                    if (match == null)
                        throw new InvalidOperationException($"Attribute '{req.LogicalName}' does not exist.");
                    var resp = new RetrieveAttributeResponse();
                    resp.Results["AttributeMetadata"] = match;
                    return resp;
                }
                case CreateAttributeRequest:
                case UpdateAttributeRequest:
                case PublishXmlRequest:
                {
                    WriteCount++;
                    return new OrganizationResponse();
                }
                default:
                    throw new NotSupportedException($"Unexpected request: {request.GetType().Name}");
            }
        }
    }
}
