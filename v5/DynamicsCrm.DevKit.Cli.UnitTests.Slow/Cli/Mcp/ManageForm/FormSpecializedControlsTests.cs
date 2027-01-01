#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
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

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageForm;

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
        Assert.IsTrue(doc.Descendants("customControl").Any(c => (string?)c.Attribute("name") == "MscrmControls.ModelForm.ModelFormControl"));

        // Duplicate timeline rejected
        var dupTimeline = ParseOps("""[{"action":"manage_timeline","manage_action":"add","tab":"tab_general","section":"sec_info"}]""");
        Assert.ThrowsExactly<InvalidOperationException>(() => runner.Run(modifiedXml, "account", dupTimeline));

        // Remove form component cleans up controlDescription
        var removeFc = ParseOps("""[{"action":"manage_form_component","manage_action":"remove","control_id":"fc_contact"}]""");
        var (afterRemove, _, _) = runner.Run(modifiedXml, "account", removeFc);
        var docAfter = XDocument.Parse(afterRemove);
        Assert.IsNull(docAfter.Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "fc_contact"));
        Assert.IsFalse(docAfter.Descendants("customControl").Any(c => (string?)c.Attribute("name") == "MscrmControls.ModelForm.ModelFormControl"));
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

    [TestMethod]
    public void FormComponent_EmitsFallbackAndAllFormFactors_AndPassesXsdValidation()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var fcGuid = Guid.NewGuid();

        var ops = ParseOps($$"""
        [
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
          }
        ]
        """);

        var (modifiedXml, _, _) = runner.Run(BaseFormXml, "account", ops);
        var (errors, _) = ManageFormTool.ValidateFormXml(modifiedXml);
        Assert.AreEqual(0, errors.Count, string.Join("; ", errors));

        var doc = XDocument.Parse(modifiedXml);
        var ctrl = doc.Descendants("control").First(c => (string?)c.Attribute("id") == "fc_contact");
        var uniqueId = (string?)ctrl.Attribute("uniqueid");
        Assert.IsFalse(string.IsNullOrWhiteSpace(uniqueId));

        var desc = doc.Root!.Element("controlDescriptions")!.Elements("controlDescription")
            .Single(d => string.Equals((string?)d.Attribute("forControl"), uniqueId, StringComparison.OrdinalIgnoreCase));
        var entries = desc.Elements("customControl").ToList();
        Assert.AreEqual(4, entries.Count);
        Assert.IsNull(entries[0].Attribute("formFactor"));
        Assert.AreEqual("{270BD3DB-D9AF-4782-9025-509E298DEC0A}", (string?)entries[0].Attribute("id"));
        Assert.AreEqual("0", (string?)entries[1].Attribute("formFactor"));
        Assert.AreEqual("{270BD3DB-D9AF-4782-9025-509E298DEC0A}", (string?)entries[1].Attribute("id"));
        Assert.AreEqual("1", (string?)entries[2].Attribute("formFactor"));
        Assert.AreEqual("{270BD3DB-D9AF-4782-9025-509E298DEC0A}", (string?)entries[2].Attribute("id"));
        Assert.AreEqual("2", (string?)entries[3].Attribute("formFactor"));
        Assert.AreEqual("MscrmControls.ModelForm.ModelFormControl", (string?)entries[3].Attribute("name"));
        var boundValue = entries[3].Element("parameters")?.Element("value");
        Assert.IsNotNull(boundValue);
        Assert.AreEqual("Lookup.Simple", (string?)boundValue.Attribute("type"));
        Assert.AreEqual("primarycontactid", boundValue.Value);
        var quickForms = entries[3].Element("parameters")?.Element("QuickForms");
        Assert.IsNotNull(quickForms);
        Assert.AreEqual($"<QuickForms><QuickFormIds><QuickFormId entityname=\"contact\">{fcGuid:D}</QuickFormId></QuickFormIds></QuickForms>", quickForms.Value);
    }

    [TestMethod]
    public void FormComponent_UpdatePreservesFactorsAndPolymorphicForms_AndMovePreservesBinding()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var accountFormId = Guid.NewGuid();
        var contactFormId1 = Guid.NewGuid();
        var contactFormId2 = Guid.NewGuid();

        var formWithTwoTabs = BaseFormXml.Replace("</tabs>", """
            <tab name="tab_other" id="{44444444-4444-4444-4444-444444444444}" showlabel="true">
              <labels><label description="Other" languagecode="1033" /></labels>
              <columns><column width="100%"><sections>
                <section name="sec_other" id="{55555555-5555-5555-5555-555555555555}" showlabel="true" columns="1">
                  <labels><label description="Other" languagecode="1033" /></labels>
                  <rows />
                </section>
              </sections></column></columns>
            </tab>
          </tabs>
        """);

        // 1. Add polymorphic customerid Form Component on Web only ([2])
        var addOps = ParseOps($$"""
        [
          {
            "action": "manage_form_component",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "fc_customer",
            "lookup_field": "customerid",
            "related_forms": [
              { "entity": "account", "form_id": "{{accountFormId:D}}" },
              { "entity": "contact", "form_id": "{{contactFormId1:D}}" }
            ],
            "form_factors": [2]
          }
        ]
        """);
        var (xml1, _, _) = runner.Run(formWithTwoTabs, "opportunity", addOps);

        // 2. Update form_factors only -> preserves both polymorphic QuickFormIds
        var updateFactorsOnly = ParseOps("""
        [
          {
            "action": "manage_form_component",
            "manage_action": "update",
            "control_id": "fc_customer",
            "form_factors": [1, 2]
          }
        ]
        """);
        var (xml2, _, _) = runner.Run(xml1, "opportunity", updateFactorsOnly);
        var doc2 = XDocument.Parse(xml2);
        var ccTablet = doc2.Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "1" && (string?)c.Attribute("name") == "MscrmControls.ModelForm.ModelFormControl");
        var qf2 = XDocument.Parse(ccTablet.Element("parameters")!.Element("QuickForms")!.Value);
        Assert.AreEqual("QuickForms", qf2.Root?.Name.LocalName);
        Assert.AreEqual(2, qf2.Descendants("QuickFormId").Count());
        CollectionAssert.AreEqual(
            new[] { accountFormId.ToString("D"), contactFormId1.ToString("D") },
            qf2.Descendants("QuickFormId").Select(e => e.Value).ToArray());
        var custValue = ccTablet.Element("parameters")!.Element("value");
        Assert.IsNotNull(custValue);
        Assert.AreEqual("Lookup.Customer", (string?)custValue.Attribute("type"));
        Assert.AreEqual("customerid", custValue.Value);

        // 3. Add single-entity Form Component on [2], then update related_form_id only -> preserves [2]
        var addSingle = ParseOps($$"""
        [
          {
            "action": "manage_form_component",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "fc_single",
            "lookup_field": "primarycontactid",
            "related_entity": "contact",
            "related_form_id": "{{contactFormId1:D}}",
            "form_factors": [2]
          }
        ]
        """);
        var (xmlSingle1, _, _) = runner.Run(formWithTwoTabs, "account", addSingle);
        var updateFormOnly = ParseOps($$"""
        [
          {
            "action": "manage_form_component",
            "manage_action": "update",
            "control_id": "fc_single",
            "related_form_id": "{{contactFormId2:D}}"
          }
        ]
        """);
        var (xmlSingle2, _, _) = runner.Run(xmlSingle1, "account", updateFormOnly);
        var docSingle2 = XDocument.Parse(xmlSingle2);
        var boundFactors = docSingle2.Descendants("customControl")
            .Where(c => (string?)c.Attribute("name") == "MscrmControls.ModelForm.ModelFormControl")
            .Select(c => (string?)c.Attribute("formFactor"))
            .ToArray();
        CollectionAssert.AreEqual(new[] { "2" }, boundFactors);
        var updatedCc = docSingle2.Descendants("customControl").First(c => (string?)c.Attribute("formFactor") == "2");
        Assert.AreEqual($"<QuickForms><QuickFormIds><QuickFormId entityname=\"contact\">{contactFormId2:D}</QuickFormId></QuickFormIds></QuickForms>", updatedCc.Element("parameters")!.Element("QuickForms")!.Value);
        Assert.AreEqual("Lookup.Simple", (string?)updatedCc.Element("parameters")!.Element("value")?.Attribute("type"));
        Assert.AreEqual("primarycontactid", updatedCc.Element("parameters")!.Element("value")?.Value);

        // 4. Move Form Component to another tab/section keeps controlDescription intact
        var moveOps = ParseOps("""
        [
          {
            "action": "manage_form_component",
            "manage_action": "move",
            "control_id": "fc_single",
            "target_tab": "tab_other",
            "target_section": "sec_other"
          }
        ]
        """);
        var (xmlMoved, _, _) = runner.Run(xmlSingle2, "account", moveOps);
        var docMoved = XDocument.Parse(xmlMoved);
        Assert.IsNotNull(docMoved.Descendants("tab").First(t => (string?)t.Attribute("name") == "tab_other")
            .Descendants("control").FirstOrDefault(c => (string?)c.Attribute("id") == "fc_single"));
        Assert.AreEqual(1, docMoved.Root!.Element("controlDescriptions")!.Elements("controlDescription").Count());
    }

    [TestMethod]
    public void FormComponent_RejectsNonFormComponentPcfControl()
    {
        using var fake = new FakeSdkClient();
        var runner = new FormXmlOperationsRunner(fake.Client);
        var uid = Guid.NewGuid().ToString("B");
        var formWithOtherPcf = $$"""
            <form>
              <controlDescriptions>
                <controlDescription forControl="{{uid}}">
                  <customControl id="{4273EDBD-AC1D-40d3-9FB2-095C621B552D}">
                    <parameters><datafieldname>name</datafieldname></parameters>
                  </customControl>
                  <customControl formFactor="2" name="Contoso.OtherPcfControl">
                    <parameters><value>name</value></parameters>
                  </customControl>
                </controlDescription>
              </controlDescriptions>
              <tabs>
                <tab name="tab_general" id="{11111111-1111-1111-1111-111111111111}" showlabel="true">
                  <labels><label description="General" languagecode="1033" /></labels>
                  <columns><column width="100%"><sections>
                    <section name="sec_info" id="{22222222-2222-2222-2222-222222222222}" showlabel="true" columns="1">
                      <labels><label description="Info" languagecode="1033" /></labels>
                      <rows><row><cell id="{33333333-3333-3333-3333-333333333333}">
                        <labels><label description="Name" languagecode="1033" /></labels>
                        <control id="name" classid="{F9A8A302-114E-466A-B582-6771B2AE0D92}" uniqueid="{{uid}}" datafieldname="name" />
                      </cell></row></rows>
                    </section>
                  </sections></column></columns>
                </tab>
              </tabs>
            </form>
            """;

        foreach (var verb in new[] { "update", "move", "remove" })
        {
            var ops = ParseOps($$"""[{"action":"manage_form_component","manage_action":"{{verb}}","control_id":"name"}]""");
            var ex = Assert.ThrowsExactly<InvalidOperationException>(() => runner.Run(formWithOtherPcf, "account", ops));
            StringAssert.Contains(ex.Message, "not a Form Component");
        }
    }

    [TestMethod]
    public void FormComponent_ResolvesLookupTypeFromAttributeMetadata()
    {
        using var fake = new FakeSdkClient();
        var customerAttr = new LookupAttributeMetadata { LogicalName = "abiz_clientid" };
        typeof(AttributeMetadata).GetProperty(nameof(AttributeMetadata.AttributeType))!
            .SetValue(customerAttr, AttributeTypeCode.Customer);
        fake.OnExecute = request => request is RetrieveAttributeRequest
            ? new RetrieveAttributeResponse { Results = { ["AttributeMetadata"] = customerAttr } }
            : throw new InvalidOperationException(request.RequestName);

        var runner = new FormXmlOperationsRunner(fake.Client);
        var formId = Guid.NewGuid();
        var ops = ParseOps($$"""
        [
          {
            "action": "manage_form_component",
            "manage_action": "add",
            "tab": "tab_general",
            "section": "sec_info",
            "control_id": "fc_client",
            "lookup_field": "abiz_clientid",
            "related_entity": "contact",
            "related_form_id": "{{formId:D}}",
            "form_factors": [2]
          }
        ]
        """);

        var (modifiedXml, _, _) = runner.Run(BaseFormXml, "abiz_bank", ops);
        var doc = XDocument.Parse(modifiedXml);
        var cc = doc.Descendants("customControl").Single(c => (string?)c.Attribute("name") == "MscrmControls.ModelForm.ModelFormControl");
        var valueEl = cc.Element("parameters")?.Element("value");
        Assert.IsNotNull(valueEl);
        Assert.AreEqual("Lookup.Customer", (string?)valueEl.Attribute("type"));
        Assert.AreEqual("abiz_clientid", valueEl.Value);
    }

    private static List<JsonElement> ParseOps(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }
}
