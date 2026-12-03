#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk.Metadata;
using System.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.CrossTool
{
    [TestClass]
    public sealed class FormulaDependenciesTests
    {
        private static MoneyAttributeMetadata MakeMoneyFormula(string logicalName, int sourceType, string formula)
        {
            var attr = new MoneyAttributeMetadata
            {
                LogicalName = logicalName,
                SchemaName = logicalName,
                SourceType = sourceType,
                FormulaDefinition = formula
            };
            return attr;
        }

        [TestMethod]
        public void CalculatedField_ExtractsSameTable_CrossTableLookup_NestedCalculated_AndTimeDependent()
        {
            const string nestedCalcXaml = """
                <Activity xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities">
                  <mxswa:GetEntityProperty Attribute="unitprice" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="salesorderdetail" />
                  <mxswa:GetEntityProperty Attribute="quantity" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="salesorderdetail" />
                  <mxswa:SetEntityProperty Attribute="subtotal" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="salesorderdetail" />
                </Activity>
                """;

            const string mainCalcXaml = """
                <Activity xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities">
                  <mxswa:GetEntityProperty Attribute="subtotal" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="salesorderdetail" />
                  <mxswa:GetEntityProperty Attribute="manualdiscountamount" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="salesorderdetail" />
                  <mxswa:GetEntityProperty Attribute="standardcost" Entity="[InputEntities(&quot;related_productid#product&quot;)]" EntityName="product" />
                  <mxswa:ActivityReference DisplayName="Now" />
                  <mxswa:SetEntityProperty Attribute="netmargin" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="salesorderdetail" />
                </Activity>
                """;

            var nestedAttr = MakeMoneyFormula("subtotal", 1, nestedCalcXaml);
            var mainAttr = MakeMoneyFormula("netmargin", 1, mainCalcXaml);
            var allAttrs = new AttributeMetadata[] { nestedAttr, mainAttr };

            var deps = FormulaReferenceHelper.ExtractDependencies("salesorderdetail", mainAttr, allAttrs);
            Assert.IsNotNull(deps);
            Assert.IsTrue(deps!.TimeDependent);
            Assert.IsTrue(deps.HasCrossTableDependencies);
            Assert.AreEqual(2, deps.ByTable.Count);

            var primary = deps.ByTable[0];
            Assert.AreEqual("salesorderdetail", primary.Table);
            Assert.IsNull(primary.ViaLookup);
            CollectionAssert.AreEquivalent(
                new[] { "manualdiscountamount", "quantity", "subtotal", "unitprice" },
                primary.Columns);
            Assert.IsFalse(primary.Columns.Contains("netmargin")); // self excluded

            var related = deps.ByTable[1];
            Assert.AreEqual("product", related.Table);
            Assert.AreEqual("productid", related.ViaLookup);
            CollectionAssert.AreEquivalent(new[] { "standardcost" }, related.Columns);
        }

        [TestMethod]
        public void RollupField_ExtractsParentAndChildTableColumns()
        {
            const string rollupXaml = """
                <Activity xmlns:mxswa="clr-namespace:Microsoft.Xrm.Sdk.Workflow.Activities">
                  <mxswa:GetEntityProperty Attribute="statecode" Entity="[InputEntities(&quot;related&quot;)]" EntityName="opportunity" />
                  <mxswa:GetEntityProperty Attribute="estimatedvalue" Entity="[InputEntities(&quot;related&quot;)]" EntityName="opportunity" />
                  <mxswa:SetEntityProperty Attribute="openrevenue" Entity="[InputEntities(&quot;primaryEntity&quot;)]" EntityName="account" />
                </Activity>
                """;

            var rollupAttr = MakeMoneyFormula("openrevenue", 2, rollupXaml);
            var deps = FormulaReferenceHelper.ExtractDependencies("account", rollupAttr);
            Assert.IsNotNull(deps);
            Assert.IsFalse(deps!.TimeDependent);
            Assert.IsTrue(deps.HasCrossTableDependencies);
            Assert.AreEqual(1, deps.ByTable.Count);
            Assert.AreEqual("opportunity", deps.ByTable[0].Table);
            CollectionAssert.AreEquivalent(new[] { "estimatedvalue", "statecode" }, deps.ByTable[0].Columns);
        }

        [TestMethod]
        public void PowerFxField_ExtractsLocalColumns_LookupDotAccess_AndTodayTimeFunction()
        {
            var qty = new IntegerAttributeMetadata { LogicalName = "quantity", SchemaName = "Quantity" };
            var price = new MoneyAttributeMetadata { LogicalName = "priceperunit", SchemaName = "PricePerUnit" };
            var parentLookup = new LookupAttributeMetadata { LogicalName = "parentaccountid", SchemaName = "ParentAccountId", Targets = new[] { "account" } };
            var fxAttr = new StringAttributeMetadata
            {
                LogicalName = "cnt_total",
                SchemaName = "cnt_Total",
                SourceType = 3,
                FormulaDefinition = "If(Today() > createdon, priceperunit * quantity + parentaccountid.revenue, 0)"
            };
            var createdOn = new DateTimeAttributeMetadata { LogicalName = "createdon", SchemaName = "CreatedOn" };

            var allAttrs = new AttributeMetadata[] { qty, price, parentLookup, createdOn, fxAttr };
            var deps = FormulaReferenceHelper.ExtractDependencies("salesorderdetail", fxAttr, allAttrs);
            Assert.IsNotNull(deps);
            Assert.IsTrue(deps!.TimeDependent);
            Assert.IsTrue(deps.HasCrossTableDependencies);

            var primary = deps.ByTable.Single(t => t.Table == "salesorderdetail");
            CollectionAssert.AreEquivalent(
                new[] { "createdon", "parentaccountid", "priceperunit", "quantity" },
                primary.Columns);

            var parent = deps.ByTable.Single(t => t.Table == "account");
            Assert.AreEqual("parentaccountid", parent.ViaLookup);
            CollectionAssert.AreEquivalent(new[] { "revenue" }, parent.Columns);
        }
    }
}
