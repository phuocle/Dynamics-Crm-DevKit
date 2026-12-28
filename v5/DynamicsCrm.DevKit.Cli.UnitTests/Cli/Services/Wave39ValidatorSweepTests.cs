#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Services;

[TestClass]
public sealed class Wave39ValidatorSweepTests
{
    [TestMethod]
    public void CalculatedColumnValidator_ValidateLiteral_CoversAllKindsAndErrors()
    {
        var mi = typeof(CalculatedColumnValidator).GetMethod("ValidateLiteral", BindingFlags.Static | BindingFlags.NonPublic)!;
        var issues = new List<CalcValidationIssue>();
        var opts = new Dictionary<int, string> { [1] = "High", [2] = "Low" };

        // String
        Assert.IsNotNull(mi.Invoke(null, ["hello", CalcValueKind.String, null, "p", issues]));

        // Boolean
        Assert.IsNotNull(mi.Invoke(null, [true, CalcValueKind.Boolean, null, "p", issues]));
        Assert.IsNotNull(mi.Invoke(null, ["yes", CalcValueKind.Boolean, null, "p", issues]));
        Assert.IsNotNull(mi.Invoke(null, ["no", CalcValueKind.Boolean, null, "p", issues]));
        Assert.IsNull(mi.Invoke(null, ["maybe", CalcValueKind.Boolean, null, "p", issues]));

        // Integer (positive, negative, invalid)
        Assert.IsNotNull(mi.Invoke(null, [42L, CalcValueKind.Integer, null, "p", issues]));
        Assert.IsNotNull(mi.Invoke(null, [-7L, CalcValueKind.Integer, null, "p", issues]));
        Assert.IsNull(mi.Invoke(null, ["notanint", CalcValueKind.Integer, null, "p", issues]));

        // Decimal / Money (positive, negative, invalid)
        Assert.IsNotNull(mi.Invoke(null, [12.34m, CalcValueKind.Decimal, null, "p", issues]));
        Assert.IsNotNull(mi.Invoke(null, [-99.5m, CalcValueKind.Money, null, "p", issues]));
        Assert.IsNull(mi.Invoke(null, ["badmoney", CalcValueKind.Money, null, "p", issues]));

        // Picklist (valid int, invalid int, valid label, invalid label)
        Assert.IsNotNull(mi.Invoke(null, [1L, CalcValueKind.Picklist, opts, "p", issues]));
        Assert.IsNull(mi.Invoke(null, [99L, CalcValueKind.Picklist, opts, "p", issues]));
        Assert.IsNotNull(mi.Invoke(null, ["High", CalcValueKind.Picklist, opts, "p", issues]));
        Assert.IsNull(mi.Invoke(null, ["Unknown", CalcValueKind.Picklist, opts, "p", issues]));

        // DateTime (valid, invalid)
        Assert.IsNotNull(mi.Invoke(null, ["2026-12-31T00:00:00Z", CalcValueKind.DateTime, null, "p", issues]));
        Assert.IsNull(mi.Invoke(null, ["not-a-date", CalcValueKind.DateTime, null, "p", issues]));

        // Unsupported
        Assert.IsNull(mi.Invoke(null, ["x", (CalcValueKind)999, null, "p", issues]));

        Assert.IsTrue(issues.Count >= 7);
    }

    [TestMethod]
    public void BusinessRuleValidator_ResolveBooleanLiteral_CoversAllFormatsAndLabels()
    {
        var mi = typeof(BusinessRuleValidator).GetMethod("ResolveBooleanLiteral", BindingFlags.Static | BindingFlags.NonPublic)!;
        var errors = new List<BusinessRuleValidationIssue>();
        var boolMeta = new BooleanAttributeMetadata
        {
            LogicalName = "donotphone",
            OptionSet = new BooleanOptionSetMetadata(
                new OptionMetadata(new Label(new LocalizedLabel("Allowed", 1033), new[] { new LocalizedLabel("Allowed", 1033) }), 1),
                new OptionMetadata(new Label(new LocalizedLabel("Blocked", 1033), new[] { new LocalizedLabel("Blocked", 1033) }), 0))
        };

        string[] jsons = ["true", "false", "1", "0", "\"yes\"", "\"no\"", "\"Allowed\"", "\"Blocked\"", "\"invalid\"", "42"];
        foreach (var j in jsons)
        {
            using var doc = JsonDocument.Parse(j);
            var res = mi.Invoke(null, [doc.RootElement, "p.val", boolMeta, errors]);
            if (j is "\"invalid\"" or "42")
                Assert.IsNull(res, $"Expected null for {j}");
            else
                Assert.IsNotNull(res, $"Expected value for {j}");
        }
        Assert.AreEqual(2, errors.Count);
    }

    [TestMethod]
    public void DataverseBusinessRuleMetadataProvider_CoversFormLookupAndActiveRules()
    {
        var f1 = Guid.NewGuid();
        var f2 = Guid.NewGuid();
        var recId = Guid.NewGuid();
        var wfId = Guid.NewGuid();
        var emptyForms = false;
        var throwLookup = false;
        var throwWf = false;

        var meta = new EntityMetadata { LogicalName = "account", SchemaName = "Account" };
        typeof(EntityMetadata).GetProperty("PrimaryNameAttribute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(meta, "name");
        typeof(EntityMetadata).GetProperty("ObjectTypeCode", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(meta, 1);

        var fake = new FakeSdkClient();
        fake.OnExecute = req => req switch
        {
            RetrieveEntityRequest => new RetrieveEntityResponse { Results = { ["EntityMetadata"] = meta } },
            _ => new OrganizationResponse()
        };
        fake.OnRetrieve = (_, id, _) =>
        {
            if (throwLookup) throw new InvalidOperationException("lookup failed");
            return new Entity("account", id) { ["name"] = "Contoso" };
        };
        fake.OnRetrieveMultiple = q =>
        {
            var qe = (QueryExpression)q;
            if (qe.EntityName == "systemform")
            {
                if (emptyForms) return new EntityCollection();
                return new EntityCollection(new List<Entity>
                {
                    new("systemform", f1) { ["name"] = "Account Main", ["formxml"] = "<form><tabs><tab><sections><section><rows><row><cell><control id='name'/></cell></row></rows></section></sections></tab></tabs></form>" },
                    new("systemform", f2) { ["name"] = "Account Main Alt", ["formxml"] = "<form/>" }
                });
            }
            if (qe.EntityName == "workflow")
            {
                if (throwWf) throw new InvalidOperationException("wf read failed");
                return new EntityCollection(new List<Entity>
                {
                    new("workflow", wfId) { ["name"] = "ExistingRule", ["xaml"] = "<Activity/>" }
                });
            }
            return new EntityCollection();
        };

        var provider = new DataverseBusinessRuleMetadataProvider(fake.Client);

        // ResolveForm: GUID found, exact name, partial unique, ambiguous, not found
        Assert.IsNotNull(provider.ResolveForm("account", f1.ToString("D"), out var e1));
        Assert.IsNull(e1);
        Assert.IsNotNull(provider.ResolveForm("account", "Account Main", out _));
        Assert.IsNotNull(provider.ResolveForm("account", "Alt", out _));
        Assert.IsNull(provider.ResolveForm("account", "Account", out var ambigErr));
        Assert.IsNotNull(ambigErr);
        Assert.IsNull(provider.ResolveForm("account", "NonExistent", out var nfErr));
        Assert.IsNotNull(nfErr);

        emptyForms = true;
        Assert.IsNull(provider.ResolveForm("account", f1.ToString("D"), out var nfGuidErr));
        Assert.IsNotNull(nfGuidErr);

        // ResolveLookupRecordName: success & error
        Assert.AreEqual("Contoso", provider.ResolveLookupRecordName("account", recId, out var lkOk));
        Assert.IsNull(lkOk);
        throwLookup = true;
        Assert.IsNull(provider.ResolveLookupRecordName("account", recId, out var lkErr));
        Assert.IsNotNull(lkErr);

        // GetActiveEntityScopeBusinessRules: null otc, success, catch
        Assert.AreEqual(0, provider.GetActiveEntityScopeBusinessRules("account", null, null).Count);
        Assert.AreEqual(1, provider.GetActiveEntityScopeBusinessRules("account", 1, Guid.NewGuid()).Count);
        throwWf = true;
        Assert.AreEqual(0, provider.GetActiveEntityScopeBusinessRules("account", 1, null).Count);
    }
}
