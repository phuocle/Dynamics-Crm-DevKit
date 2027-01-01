using System;
using System.Collections.Generic;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema.Formula;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn;

internal sealed class InMemoryCalculatedMetadataProvider : ICalculatedColumnMetadataProvider
{
    private readonly Dictionary<string, CalcEntityMetadata> _entities = new(StringComparer.OrdinalIgnoreCase);

    public InMemoryCalculatedMetadataProvider(params CalcEntityMetadata[] entities)
    {
        foreach (var e in entities)
            _entities[e.LogicalName] = e;
    }

    public CalcEntityMetadata? GetEntity(string entityLogicalName) =>
        _entities.TryGetValue(entityLogicalName, out var meta) ? meta : null;
}

internal static class CalculatedColumnTestFixtures
{
    internal static InMemoryCalculatedMetadataProvider CreateAccountLabMetadata()
    {
        var account = new CalcEntityMetadata { LogicalName = "account" };
        account.Columns["name"] = new CalcColumnMetadata { LogicalName = "name", AttributeType = "String" };
        account.Columns["sic"] = new CalcColumnMetadata { LogicalName = "sic", AttributeType = "String" };
        account.Columns["v4_string"] = new CalcColumnMetadata { LogicalName = "v4_string", AttributeType = "String" };
        account.Columns["v4_memo"] = new CalcColumnMetadata { LogicalName = "v4_memo", AttributeType = "Memo" };
        account.Columns["v4_integer"] = new CalcColumnMetadata { LogicalName = "v4_integer", AttributeType = "Integer" };
        account.Columns["v4_decimal"] = new CalcColumnMetadata { LogicalName = "v4_decimal", AttributeType = "Decimal" };
        account.Columns["v4_money"] = new CalcColumnMetadata { LogicalName = "v4_money", AttributeType = "Money" };
        account.Columns["creditlimit"] = new CalcColumnMetadata { LogicalName = "creditlimit", AttributeType = "Money" };
        account.Columns["revenue"] = new CalcColumnMetadata { LogicalName = "revenue", AttributeType = "Money" };
        account.Columns["numberofemployees"] = new CalcColumnMetadata { LogicalName = "numberofemployees", AttributeType = "Integer" };
        account.Columns["creditonhold"] = new CalcColumnMetadata { LogicalName = "creditonhold", AttributeType = "Boolean" };
        account.Columns["v4_datetime"] = new CalcColumnMetadata
        {
            LogicalName = "v4_datetime",
            AttributeType = "DateTime",
            DateTimeBehavior = "UserLocal",
            DateTimeFormat = "DateAndTime"
        };
        account.Columns["v4_dateonly"] = new CalcColumnMetadata
        {
            LogicalName = "v4_dateonly",
            AttributeType = "DateTime",
            DateTimeBehavior = "TimeZoneIndependent",
            DateTimeFormat = "DateOnly"
        };
        account.Columns["lastusedincampaign"] = new CalcColumnMetadata
        {
            LogicalName = "lastusedincampaign",
            AttributeType = "DateTime",
            DateTimeBehavior = "UserLocal",
            DateTimeFormat = "DateOnly"
        };
        account.Columns["devkit_src_dateonly"] = new CalcColumnMetadata
        {
            LogicalName = "devkit_src_dateonly",
            AttributeType = "DateTime",
            DateTimeBehavior = "DateOnly",
            DateTimeFormat = "DateOnly"
        };
        account.Columns["primarycontactid"] = new CalcColumnMetadata
        {
            LogicalName = "primarycontactid",
            AttributeType = "Lookup",
            LookupTargets = new[] { "contact" }
        };
        account.Columns["devkit_brcustomer"] = new CalcColumnMetadata
        {
            LogicalName = "devkit_brcustomer",
            AttributeType = "Customer",
            LookupTargets = new[] { "account", "contact" }
        };
        account.Columns["ownerid"] = new CalcColumnMetadata
        {
            LogicalName = "ownerid",
            AttributeType = "Owner",
            LookupTargets = new[] { "systemuser", "team" }
        };
        account.Columns["devkit_brfile"] = new CalcColumnMetadata { LogicalName = "devkit_brfile", AttributeType = "File" };
        account.Columns["devkit_brimage"] = new CalcColumnMetadata { LogicalName = "devkit_brimage", AttributeType = "Image" };
        account.Columns["v4_multipicklist"] = new CalcColumnMetadata { LogicalName = "v4_multipicklist", AttributeType = "MultiSelectPicklist" };

        var optCol = new CalcColumnMetadata { LogicalName = "v4_optionset", AttributeType = "Picklist" };
        optCol.Options[100000000] = "Category A";
        optCol.Options[100000001] = "Category B";
        optCol.Options[100000002] = "Category C";
        optCol.Options[100000003] = "Category D";
        account.Columns["v4_optionset"] = optCol;

        var contact = new CalcEntityMetadata { LogicalName = "contact" };
        contact.Columns["fullname"] = new CalcColumnMetadata { LogicalName = "fullname", AttributeType = "String" };
        contact.Columns["emailaddress1"] = new CalcColumnMetadata { LogicalName = "emailaddress1", AttributeType = "String" };
        contact.Columns["donotemail"] = new CalcColumnMetadata { LogicalName = "donotemail", AttributeType = "Boolean" };
        contact.Columns["creditlimit"] = new CalcColumnMetadata { LogicalName = "creditlimit", AttributeType = "Money" };
        contact.Columns["description"] = new CalcColumnMetadata { LogicalName = "description", AttributeType = "Memo" };
        contact.Columns["birthdate"] = new CalcColumnMetadata
        {
            LogicalName = "birthdate",
            AttributeType = "DateTime",
            DateTimeBehavior = "DateOnly",
            DateTimeFormat = "DateOnly"
        };

        return new InMemoryCalculatedMetadataProvider(account, contact);
    }
}
