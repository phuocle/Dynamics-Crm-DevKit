using DynamicsCrm.DevKit.Cli.Mcp.Tools.Models;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Workflow;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.GetBusinessRules;

internal sealed class TestAccountMetadataProvider : IBusinessRuleMetadataProvider
{
    private readonly EntityMetadata _account;
    private readonly List<ExistingEntityBusinessRule> _activeRules;
    private readonly HashSet<string> _formFields;

    public static readonly Guid AccountFormId = Guid.Parse("38c60f9f-e1db-f011-8406-0022480b95a5");

    private TestAccountMetadataProvider(EntityMetadata account, List<ExistingEntityBusinessRule> activeRules, HashSet<string> formFields)
    {
        _account = account;
        _activeRules = activeRules;
        _formFields = formFields;
    }

    internal static TestAccountMetadataProvider CreateDefault(
        List<ExistingEntityBusinessRule>? activeRules = null,
        HashSet<string>? formFields = null)
    {
        var entity = BuildAccountMetadata();
        var defaultFormFields = formFields ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "v4_string", "v4_memo", "v4_boolean", "v4_integer", "v4_decimal", "v4_float",
            "v4_money", "v4_dateonly", "v4_datetime", "v4_optionset", "v4_lookup",
            "devkit_brcustomer", "creditonhold", "creditlimit", "numberofemployees",
            "accountcategorycode", "lastusedincampaign", "sic", "stockexchange",
            "address1_city", "address1_country"
        };
        return new TestAccountMetadataProvider(entity, activeRules ?? [], defaultFormFields);
    }

    public EntityMetadata? GetEntityMetadata(string logicalName) =>
        logicalName.Equals("account", StringComparison.OrdinalIgnoreCase) ? _account : null;

    public BusinessRuleFormInfo? ResolveForm(string entityLogicalName, string formInput, out string? error)
    {
        error = null;
        if (formInput.Equals("Account DevKitV4", StringComparison.OrdinalIgnoreCase) ||
            formInput.Equals(AccountFormId.ToString("D"), StringComparison.OrdinalIgnoreCase))
            return new BusinessRuleFormInfo(AccountFormId, "Account DevKitV4", _formFields);
        error = $"Main form '{formInput}' was not found on table '{entityLogicalName}'.";
        return null;
    }

    public string? ResolveLookupRecordName(string targetEntityLogicalName, Guid recordId, out string? error)
    {
        error = null;
        if (targetEntityLogicalName == "contact" && recordId == Guid.Parse("ac4ba319-fd9d-f111-b8dd-6045bd05941e"))
            return "Abagail Keebler";
        if (targetEntityLogicalName == "account" && recordId == Guid.Parse("4b4d8c4a-bda2-f111-aaac-000d3a3ae456"))
            return "Langworth, Daniel and Ruecker";
        error = $"Record '{targetEntityLogicalName}' ({recordId:D}) not found.";
        return null;
    }

    public List<ExistingEntityBusinessRule> GetActiveEntityScopeBusinessRules(string entityLogicalName, int? objectTypeCode, Guid? excludeWorkflowId) =>
        _activeRules.Where(r => !excludeWorkflowId.HasValue || r.WorkflowId != excludeWorkflowId.Value).ToList();

    internal static EntityMetadata BuildAccountMetadata()
    {
        var entity = new EntityMetadata { LogicalName = "account" };
        SetProp(entity, nameof(EntityMetadata.ObjectTypeCode), 1);
        SetProp(entity, nameof(EntityMetadata.PrimaryNameAttribute), "name");

        var attrs = new AttributeMetadata[]
        {
            Make<StringAttributeMetadata>("name", AttributeTypeCode.String),
            Make<StringAttributeMetadata>("v4_string", AttributeTypeCode.String),
            Make<MemoAttributeMetadata>("v4_memo", AttributeTypeCode.Memo),
            MakeBool("v4_boolean"),
            MakeBool("creditonhold"),
            Make<IntegerAttributeMetadata>("v4_integer", AttributeTypeCode.Integer),
            Make<IntegerAttributeMetadata>("numberofemployees", AttributeTypeCode.Integer),
            Make<DecimalAttributeMetadata>("v4_decimal", AttributeTypeCode.Decimal),
            Make<DoubleAttributeMetadata>("v4_float", AttributeTypeCode.Double),
            Make<MoneyAttributeMetadata>("v4_money", AttributeTypeCode.Money),
            Make<MoneyAttributeMetadata>("creditlimit", AttributeTypeCode.Money),
            MakeDate("v4_dateonly", DateTimeBehavior.DateOnly),
            MakeDate("lastusedincampaign", DateTimeBehavior.DateOnly),
            MakeDate("v4_datetime", DateTimeBehavior.UserLocal),
            MakePicklist("v4_optionset", (100000000, "Category_A"), (100000001, "Category_B"), (100000002, "Category_C"), (100000003, "Category_D")),
            MakePicklist("accountcategorycode", (1, "Preferred Customer"), (2, "Standard")),
            MakeLookup("v4_lookup", AttributeTypeCode.Lookup, "contact"),
            MakeLookup("devkit_brcustomer", AttributeTypeCode.Customer, "account", "contact"),
            MakeLookup("ownerid", AttributeTypeCode.Owner, "systemuser", "team"),
            Make<StringAttributeMetadata>("sic", AttributeTypeCode.String),
            Make<StringAttributeMetadata>("stockexchange", AttributeTypeCode.String),
            Make<StringAttributeMetadata>("address1_city", AttributeTypeCode.String),
            Make<StringAttributeMetadata>("address1_country", AttributeTypeCode.String),
            Make<MultiSelectPicklistAttributeMetadata>("v4_multiselect", AttributeTypeCode.Virtual),
            Make<FileAttributeMetadata>("devkit_brfile", AttributeTypeCode.Virtual),
            Make<ImageAttributeMetadata>("devkit_brimage", AttributeTypeCode.Virtual),
            MakeCalculatedString("devkit_primarycontactemailcalc", sourceType: 1),
            MakeCalculatedString("devkit_primarycontactjobtitlefx", sourceType: 3)
        };
        SetProp(entity, nameof(EntityMetadata.Attributes), attrs);
        return entity;
    }

    private static T Make<T>(string logicalName, AttributeTypeCode typeCode) where T : AttributeMetadata, new()
    {
        var a = new T { LogicalName = logicalName };
        SetProp(a, nameof(AttributeMetadata.AttributeType), typeCode);
        SetProp(a, nameof(AttributeMetadata.IsValidForCreate), true);
        SetProp(a, nameof(AttributeMetadata.IsValidForUpdate), true);
        return a;
    }

    private static StringAttributeMetadata MakeCalculatedString(string logicalName, int sourceType)
    {
        var a = Make<StringAttributeMetadata>(logicalName, AttributeTypeCode.String);
        SetProp(a, nameof(AttributeMetadata.SourceType), sourceType);
        return a;
    }

    private static BooleanAttributeMetadata MakeBool(string logicalName)
    {
        var a = Make<BooleanAttributeMetadata>(logicalName, AttributeTypeCode.Boolean);
        a.OptionSet = new BooleanOptionSetMetadata(
            new OptionMetadata(new Label("Yes", 1033), 1),
            new OptionMetadata(new Label("No", 1033), 0));
        return a;
    }

    private static DateTimeAttributeMetadata MakeDate(string logicalName, DateTimeBehavior behavior)
    {
        var a = Make<DateTimeAttributeMetadata>(logicalName, AttributeTypeCode.DateTime);
        a.DateTimeBehavior = behavior;
        a.Format = behavior == DateTimeBehavior.DateOnly ? DateTimeFormat.DateOnly : DateTimeFormat.DateAndTime;
        return a;
    }

    private static PicklistAttributeMetadata MakePicklist(string logicalName, params (int Code, string Label)[] options)
    {
        var a = Make<PicklistAttributeMetadata>(logicalName, AttributeTypeCode.Picklist);
        var set = new OptionSetMetadata();
        foreach (var (code, label) in options)
            set.Options.Add(new OptionMetadata(new Label(label, 1033), code));
        a.OptionSet = set;
        return a;
    }

    private static LookupAttributeMetadata MakeLookup(string logicalName, AttributeTypeCode typeCode, params string[] targets)
    {
        var a = Make<LookupAttributeMetadata>(logicalName, typeCode);
        a.Targets = targets;
        return a;
    }

    private static void SetProp(object target, string propName, object? value)
    {
        var prop = target.GetType().GetProperty(propName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.IsNotNull(prop, $"Property {propName} not found on {target.GetType().Name}");
        prop.SetValue(target, value);
    }
}
