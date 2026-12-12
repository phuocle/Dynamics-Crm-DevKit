#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageForm;

[TestClass]
public sealed class FormSpecializedControlsTests
{
    private const string BaseFormXml = """
        <form>
          <tabs>
            <tab name="tab_general" id="{11111111-1111-1111-1111-111111111111}" showlabel="true">
              <labels><label description="General" languagecode="1033" /></labels>
              <columns>
                <column width="100%">
                  <sections>
                    <section name="sec_info" id="{22222222-2222-2222-2222-222222222222}" showlabel="true" columns="1">
                      <labels><label description="Info" languagecode="1033" /></labels>
                      <rows>
                        <row>
                          <cell id="{33333333-3333-3333-3333-333333333333}">
                            <labels><label description="Name" languagecode="1033" /></labels>
                            <control id="name" classid="{4273EDBD-AC1D-40d3-9FB2-095C621B552D}" datafieldname="name" />
                          </cell>
                        </row>
                      </rows>
                    </section>
                  </sections>
                </column>
              </columns>
            </tab>
          </tabs>
        </form>
        """;

    [TestMethod]
    public void AddUpdateRemoveQuickViewFormComponentTimelineAndIFrame()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var qvGuid = Guid.NewGuid();
        var fcGuid = Guid.NewGuid();

        var opsJson = $$"""
        [
          {
            "action": "manage_quick_view",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "qv_contact",
            "lookup_field": "primarycontactid",
            "related_entity": "contact",
            "quick_form_id": "{{qvGuid:D}}",
            "label": "Primary Contact"
          },
          {
            "action": "manage_form_component",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "fc_contact",
            "lookup_field": "primarycontactid",
            "related_entity": "contact",
            "related_form_id": "{{fcGuid:D}}",
            "form_factors": [2]
          },
          {
            "action": "manage_timeline",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "default_tab": "Activities",
            "show_notes": true
          },
          {
            "action": "manage_iframe",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "portal",
            "url": "https://portal.example.com/embed",
            "pass_parameters": true,
            "scrolling": "yes"
          }
        ]
        """;

        var ops = ParseOps(opsJson);
        var (modifiedXml, summaries, _) = runner.Run(BaseFormXml, "account", ops);
        Assert.AreEqual(4, summaries.Count);

        var doc = XDocument.Parse(modifiedXml);
        Assert.IsNotNull(doc.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "qv_contact"));
        Assert.IsNotNull(doc.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "fc_contact"));
        Assert.IsNotNull(doc.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "notescontrol"));
        Assert.IsNotNull(doc.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "IFRAME_portal"));
        Assert.IsTrue(doc.Descendants("customControl").Any(c => (string?)c.Attribute("name") == "MscrmControls.Form.FormControl"));

        // Duplicate timeline rejected
        var dupTimeline = ParseOps("""[{"action":"manage_timeline","manage_action":"add","tab":"tab_general","section":"sec_info"}]""");
        Assert.ThrowsExactly<InvalidOperationException>(() => runner.Run(modifiedXml, "account", dupTimeline));

        // Remove form component cleans up controlDescription
        var removeFc = ParseOps("""[{"action":"manage_form_component","manage_action":"remove","control_id":"fc_contact"}]""");
        var (afterRemove, _, _) = runner.Run(modifiedXml, "account", removeFc);
        var docAfter = XDocument.Parse(afterRemove);
        Assert.IsNull(docAfter.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "fc_contact"));
        Assert.IsFalse(docAfter.Descendants("customControl").Any(c => (string?)c.Attribute("name") == "MscrmControls.Form.FormControl"));
    }

    [TestMethod]
    public void CustomControlParameters_ValidatesStaticInputsAndDatasetBinding()
    {
        using var fake = new FakeSdkClient();
        var parameters = new FormCustomControlParameters(fake.Client, "account");
        var inputProperty = new CustomControlProperty("caption", "SingleLine.Text", null,
            ["SingleLine.Text"], "input", true, null, []);
        var dataset = new CustomControlDataset("Records", false, []);
        var component = new CustomControlDefinition(Guid.NewGuid(), "Example.Pcf", "1.0.0", "dataset",
            [], [inputProperty], [dataset], null);
        using var inputDoc = JsonDocument.Parse("""{"caption":{"value":"Items"}}""");
        var input = inputDoc.RootElement.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.Clone());
        var existing = XElement.Parse($"""<parameters><caption static="true" type="SingleLine.Text">Old</caption><data-set name="Records"><TargetEntityType>account</TargetEntityType><ViewId>{Guid.NewGuid():D}</ViewId></data-set></parameters>""");

        var built = parameters.Build(component, input, existing, null, null);
        Assert.AreEqual("Items", built.Element("caption")?.Value);
        Assert.AreEqual("true", (string?)built.Element("caption")?.Attribute("static"));

        using var invalidInputDoc = JsonDocument.Parse("""{"caption":{"value":true}}""");
        var invalidInput = invalidInputDoc.RootElement.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.Clone());
        Assert.ThrowsExactly<InvalidOperationException>(() => parameters.Build(component, invalidInput, existing, null, null));
        Assert.ThrowsExactly<InvalidOperationException>(() => parameters.Build(component, new(), new XElement("parameters"), null, null));
        Assert.ThrowsExactly<InvalidOperationException>(() => parameters.Build(component, new Dictionary<string, JsonElement>
        {
            ["unknown"] = JsonDocument.Parse("1").RootElement.Clone()
        }, existing, null, null));
    }

    [TestMethod]
    public void CustomControlParameters_BindsRequiredDatasetPropertySets()
    {
        var metadata = TestMetadata.Entity("account", "Account", new StringAttributeMetadata { LogicalName = "name" });
        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request is RetrieveEntityRequest
            ? new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } }
            : throw new InvalidOperationException(request.RequestName);

        var propertySet = new CustomControlProperty("primaryName", "SingleLine.Text", null,
            ["SingleLine.Text"], "input", true, null, []);
        var component = new CustomControlDefinition(Guid.NewGuid(), "Dataset.Pcf", "1.0", "dataset", [], [],
            [new CustomControlDataset("Records", false, [propertySet])], null);
        var existing = XElement.Parse($"""<parameters><data-set name="Records"><TargetEntityType>account</TargetEntityType><ViewId>{Guid.NewGuid():D}</ViewId></data-set></parameters>""");
        using var validDoc = JsonDocument.Parse("""{"Records":{"property_sets":{"primaryName":{"field":"name"}}}}""");
        var validInput = validDoc.RootElement.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.Clone());

        var built = new FormCustomControlParameters(fake.Client, "account").Build(component, validInput, existing, null, null);
        Assert.AreEqual("name", built.Element("data-set")?.Element("primaryName")?.Value);

        using var invalidDoc = JsonDocument.Parse("""{"Records":{"source":"other"}}""");
        var invalidInput = invalidDoc.RootElement.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.Clone());
        Assert.ThrowsExactly<InvalidOperationException>(() => new FormCustomControlParameters(fake.Client, "account").Build(component, invalidInput, existing, null, null));
        Assert.ThrowsExactly<InvalidOperationException>(() => new FormCustomControlParameters(fake.Client, "account").Build(component, new(), existing, null, null));
    }

    [TestMethod]
    public void CustomControlParameters_MapsMetadataAndLiteralTypes()
    {
        var helper = typeof(FormCustomControlParameters);
        var resolve = helper.GetMethod("ResolveType", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.AreEqual("SingleLine.Email", resolve.Invoke(null, [new StringAttributeMetadata { Format = StringFormat.Email }]));
        Assert.AreEqual("SingleLine.Phone", resolve.Invoke(null, [new StringAttributeMetadata { Format = StringFormat.Phone }]));
        Assert.AreEqual("SingleLine.TextArea", resolve.Invoke(null, [new StringAttributeMetadata { Format = StringFormat.TextArea }]));
        Assert.AreEqual("SingleLine.Ticker", resolve.Invoke(null, [new StringAttributeMetadata { Format = StringFormat.TickerSymbol }]));
        Assert.AreEqual("SingleLine.URL", resolve.Invoke(null, [new StringAttributeMetadata { Format = StringFormat.Url }]));
        Assert.AreEqual("Whole.None", resolve.Invoke(null, [new IntegerAttributeMetadata()]));
        Assert.AreEqual("DateAndTime.DateAndTime", resolve.Invoke(null, [new DateTimeAttributeMetadata()]));
        Assert.AreEqual("Multiple", resolve.Invoke(null, [new MemoAttributeMetadata()]));
        Assert.AreEqual("Decimal", resolve.Invoke(null, [new DecimalAttributeMetadata()]));
        Assert.AreEqual("FP", resolve.Invoke(null, [new DoubleAttributeMetadata()]));
        Assert.AreEqual("Currency", resolve.Invoke(null, [new MoneyAttributeMetadata()]));
        Assert.AreEqual("TwoOptions", resolve.Invoke(null, [new BooleanAttributeMetadata()]));
        Assert.AreEqual("MultiSelectOptionSet", resolve.Invoke(null, [new MultiSelectPicklistAttributeMetadata()]));
        Assert.AreEqual("OptionSet", resolve.Invoke(null, [new PicklistAttributeMetadata()]));
        Assert.IsNull(resolve.Invoke(null, [new UniqueIdentifierAttributeMetadata()]));

        var accepts = helper.GetMethod("AcceptsLiteral", BindingFlags.NonPublic | BindingFlags.Static)!;
        bool Accept(string type, string json, string[]? options = null)
        {
            using var document = JsonDocument.Parse(json);
            var property = new CustomControlProperty("value", type, null, [type], "input", false, null, options ?? []);
            return (bool)accepts.Invoke(null, [property, type, document.RootElement])!;
        }
        Assert.IsTrue(Accept("TwoOptions", "true"));
        Assert.IsTrue(Accept("Whole.None", "2"));
        Assert.IsFalse(Accept("Whole.None", "2.5"));
        Assert.IsTrue(Accept("Decimal", "2.5"));
        Assert.IsTrue(Accept("FP", "2.5"));
        Assert.IsTrue(Accept("Enum", "\"compact\"", ["compact"]));
        Assert.IsTrue(Accept("DateAndTime.DateOnly", "\"2026-12-12\""));
        Assert.IsTrue(Accept("DateAndTime.DateAndTime", "\"2026-12-12T10:00:00Z\""));
        Assert.IsFalse(Accept("unsupported", "null"));
    }

    [TestMethod]
    public void CustomControlParameters_InfersAndValidatesBoundFieldAndObjectInput()
    {
        var metadata = TestMetadata.Entity("account", "Account", new StringAttributeMetadata { LogicalName = "name", Format = StringFormat.Text });
        using var fake = new FakeSdkClient();
        fake.OnExecute = request => request is RetrieveEntityRequest
            ? new RetrieveEntityResponse { Results = { ["EntityMetadata"] = metadata } }
            : throw new InvalidOperationException(request.RequestName);
        var helperType = typeof(FormCustomControlParameters);
        var property = new CustomControlProperty("value", "SingleLine.Text", null, ["SingleLine.Text"], "bound", true, null, []);
        var component = new CustomControlDefinition(Guid.NewGuid(), "Bound.Pcf", "1", "field", [], [property], [], null);
        var builder = new FormCustomControlParameters(fake.Client, "account");

        var inferred = builder.Build(component, new(), null, "name", null);
        Assert.AreEqual("name", inferred.Element("value")?.Value);

        var noCandidate = new CustomControlDefinition(Guid.NewGuid(), "NoBound.Pcf", "1", "field", [],
            [new CustomControlProperty("value", "Whole.None", null, ["Whole.None"], "bound", false, null, [])], [], null);
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build(noCandidate, new(), null, "name", null));
        var ambiguous = new CustomControlDefinition(Guid.NewGuid(), "Ambiguous.Pcf", "1", "field", [],
            [property, property with { Name = "other" }], [], null);
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build(ambiguous, new(), null, "name", null));

        var incompatible = new CustomControlDefinition(Guid.NewGuid(), "WrongType.Pcf", "1", "field", [],
            [new CustomControlProperty("value", "Whole.None", null, ["Whole.None"], "bound", false, null, [])], [], null);
        using var fieldInputDoc = JsonDocument.Parse("""{"value":{"field":"name"}}""");
        var fieldInput = fieldInputDoc.RootElement.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.Clone());
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build(incompatible, fieldInput, null, "name", null));
        using var bothValuesDoc = JsonDocument.Parse("""{"value":{"field":"name","value":"literal"}}""");
        var bothValues = bothValuesDoc.RootElement.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.Clone());
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build(component, bothValues, null, "name", null));

        using var wrongKindDoc = JsonDocument.Parse("""{"value":{"value":"x"}}""");
        var wrongKindInput = wrongKindDoc.RootElement.EnumerateObject().ToDictionary(pair => pair.Name, pair => pair.Value.Clone());
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build(component, wrongKindInput, null, "name", null));

        var readObject = helperType.GetMethod("ReadObject", BindingFlags.NonPublic | BindingFlags.Static)!;
        using var missingDoc = JsonDocument.Parse("{}");
        Assert.AreEqual(0, ((Dictionary<string, JsonElement>)readObject.Invoke(null, [missingDoc.RootElement, "map"])!).Count);
        using var arrayDoc = JsonDocument.Parse("""{"map":[]}""");
        Assert.ThrowsExactly<TargetInvocationException>(() => readObject.Invoke(null, [arrayDoc.RootElement, "map"]));
        using var duplicateDoc = JsonDocument.Parse("""{"map":{"a":1,"a":2}}""");
        Assert.ThrowsExactly<TargetInvocationException>(() => readObject.Invoke(null, [duplicateDoc.RootElement, "map"]));

        var datasetComponent = new CustomControlDefinition(Guid.NewGuid(), "TwoSets.Pcf", "1", "dataset", [], [],
            [new CustomControlDataset("Records", false, []), new CustomControlDataset("Secondary", true, [])], null);
        var validDataset = XElement.Parse($"""<parameters><data-set name="Records"><TargetEntityType>account</TargetEntityType><ViewId>{Guid.NewGuid():D}</ViewId></data-set></parameters>""");
        Assert.ThrowsExactly<InvalidOperationException>(() => builder.Build(datasetComponent, new(), validDataset, null, null));
    }

    private static List<JsonElement> ParseOps(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }
}
