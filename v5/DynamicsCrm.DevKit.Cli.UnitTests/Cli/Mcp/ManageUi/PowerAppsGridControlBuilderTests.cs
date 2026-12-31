#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageUi
{
    [TestClass]
    public sealed class PowerAppsGridControlBuilderTests
    {
        private const string SampleDatasetManifest = """
            <manifest>
              <control namespace="Microsoft.PowerApps" constructor="PowerAppsOneGrid" version="1.0.0" display-name-key="PowerAppsOneGrid" control-type="standard">
                <data-set name="Items" display-name-key="Items" />
                <property name="EnableDropdownColor" display-name-key="EnableDropdownColor" of-type="Enum" usage="input" required="false">
                  <value name="Yes" display-name-key="Yes">yes</value>
                  <value name="No" display-name-key="No">no</value>
                </property>
                <property name="AccessibleLabel" display-name-key="AccessibleLabel" of-type="SingleLine.Text" usage="input" required="false" />
                <property name="LookupFilterBeginsWith" display-name-key="LookupFilterBeginsWith" of-type="Enum" usage="input" required="false">
                  <value name="Yes" display-name-key="Yes">yes</value>
                  <value name="No" display-name-key="No">no</value>
                </property>
              </control>
            </manifest>
            """;

        [TestMethod]
        public void BuildParameterElements_AllTypedOptions_ProducesExpectedXml()
        {
            var nestedViewId = Guid.NewGuid();
            var payload = McpPayload.From(new JsonObject
            {
                ["enable_dropdown_color"] = true,
                ["enable_status_icons"] = false,
                ["enable_type_icons"] = true,
                ["enable_status_column"] = false,
                ["enable_editing"] = true,
                ["disable_child_items_editing"] = true,
                ["enable_filtering"] = true,
                ["enable_sorting"] = false,
                ["enable_grouping"] = true,
                ["enable_aggregation"] = true,
                ["enable_column_moving"] = false,
                ["enable_multiple_selection"] = true,
                ["enable_range_selection"] = false,
                ["enable_jump_bar"] = "AUTO",
                ["enable_pagination"] = true,
                ["navigation_types_allowed"] = "primaryonly",
                ["reflow_behavior"] = "gridonly",
                ["show_avatar"] = false,
                ["show_column_names_for_list_view"] = true,
                ["enable_banded_rows_for_list_view"] = true,
                ["number_of_list_columns"] = 3,
                ["show_footer"] = false,
                ["show_column_headers"] = true,
                ["date_time_format"] = "shortdatetime",
                ["date_only_format"] = "longdate",
                ["grid_customizer_control_full_name"] = "Contoso.GridCustomizer",
                ["nested_grid"] = new JsonObject
                {
                    ["target_entity"] = "contact",
                    ["view_id"] = nestedViewId.ToString("D"),
                    ["relationship_name"] = "contact_customer_accounts",
                    ["parent_entity_reference"] = "parentcustomerid"
                }
            });

            var elements = PowerAppsGridControlBuilder.BuildParameterElements(payload);
            string GetVal(string name) => elements.Single(e => e.Name.LocalName == name).Value;
            string GetTypeAttr(string name) => elements.Single(e => e.Name.LocalName == name).Attribute("type")!.Value;

            Assert.AreEqual("yes", GetVal("EnableDropdownColor"));
            Assert.AreEqual("no", GetVal("EnableStatusIcons"));
            Assert.AreEqual("yes", GetVal("EnableTypeIcons"));
            Assert.AreEqual("no", GetVal("EnableStatusColumn"));
            Assert.AreEqual("yes", GetVal("EnableEditing"));
            Assert.AreEqual("yes", GetVal("DisableChildItemsEditing"));
            Assert.AreEqual("yes", GetVal("EnableFiltering"));
            Assert.AreEqual("no", GetVal("EnableSorting"));
            Assert.AreEqual("yes", GetVal("EnableGrouping"));
            Assert.AreEqual("yes", GetVal("EnableAggregation"));
            Assert.AreEqual("no", GetVal("EnableColumnMoving"));
            Assert.AreEqual("yes", GetVal("EnableMultipleSelection"));
            Assert.AreEqual("no", GetVal("EnableRangeSelection"));
            Assert.AreEqual("auto", GetVal("EnableJumpBar"));
            Assert.AreEqual("yes", GetVal("EnablePagination"));
            Assert.AreEqual("primaryOnly", GetVal("NavigationTypesAllowed"));
            Assert.AreEqual("GridOnly", GetVal("ReflowBehavior"));
            Assert.AreEqual("no", GetVal("ShowAvatar"));
            Assert.AreEqual("yes", GetVal("ShowColumnNamesForListView"));
            Assert.AreEqual("yes", GetVal("EnableBandedRowsForListView"));
            Assert.AreEqual("3", GetVal("NumberOfListColumns"));
            Assert.AreEqual("Whole.None", GetTypeAttr("NumberOfListColumns"));
            Assert.AreEqual("no", GetVal("ShowFooter"));
            Assert.AreEqual("yes", GetVal("ShowColumnHeaders"));
            Assert.AreEqual("shortDateTime", GetVal("DateTimeFormat"));
            Assert.AreEqual("longDate", GetVal("DateOnlyFormat"));
            Assert.AreEqual("Contoso.GridCustomizer", GetVal("GridCustomizerControlFullName"));
            Assert.AreEqual("SingleLine.Text", GetTypeAttr("GridCustomizerControlFullName"));

            Assert.IsNull(elements.FirstOrDefault(e => e.Name.LocalName == "ChildItems"));
            var childItems = elements.Single(e => e.Name.LocalName == "data-set" && (string?)e.Attribute("name") == "ChildItems");
            Assert.AreEqual(nestedViewId.ToString("B").ToUpperInvariant(), childItems.Element("ViewId")!.Value);
            Assert.AreEqual("contact", childItems.Element("TargetEntityType")!.Value);
            Assert.AreEqual("false", childItems.Element("IsUserView")!.Value);
            Assert.AreEqual("false", childItems.Element("EnableViewPicker")!.Value);
            Assert.AreEqual("contact_customer_accounts", childItems.Element("RelationshipName")!.Value);
            var parentId = childItems.Element("ParentId")!;
            Assert.AreEqual("Lookup.Simple", parentId.Attribute("type")!.Value);
            Assert.AreEqual("parentcustomerid", parentId.Value);
            Assert.IsNull(childItems.Element("ParentEntityReference"));
        }

        [TestMethod]
        public void BuildParameterElements_NestedGridWithoutParentRef_AndMergeReplacesLegacyChildItems()
        {
            var nestedViewId = Guid.NewGuid();
            var payload = McpPayload.From(new JsonObject
            {
                ["enable_jump_bar"] = true,
                ["nested_grid"] = new JsonObject
                {
                    ["target_entity"] = "contact",
                    ["view_id"] = nestedViewId.ToString("D"),
                    ["relationship_name"] = "contact_customer_accounts"
                }
            });

            var elements = PowerAppsGridControlBuilder.BuildParameterElements(payload);
            Assert.AreEqual("yes", elements.Single(e => e.Name.LocalName == "EnableJumpBar").Value);
            var ds = elements.Single(e => e.Name.LocalName == "data-set");
            Assert.AreEqual("ChildItems", ds.Attribute("name")!.Value);
            Assert.AreEqual("contact", ds.Element("TargetEntityType")!.Value);
            Assert.AreEqual("false", ds.Element("IsUserView")!.Value);
            Assert.AreEqual("false", ds.Element("EnableViewPicker")!.Value);
            Assert.IsNull(ds.Element("ParentId"));

            // Merging replaces legacy simple <ChildItems> and existing <data-set name="ChildItems">
            var paramRoot = XElement.Parse("""
                <parameters>
                  <data-set name="Items"><columnsDefaultView /></data-set>
                  <ChildItems><TargetEntityType>old</TargetEntityType></ChildItems>
                </parameters>
                """);
            PowerAppsGridControlBuilder.MergeParameters(paramRoot, elements);
            Assert.IsNull(paramRoot.Element("ChildItems"));
            Assert.AreEqual(1, paramRoot.Elements("data-set").Count(e => (string?)e.Attribute("name") == "ChildItems"));
            Assert.AreEqual(1, paramRoot.Elements("data-set").Count(e => (string?)e.Attribute("name") == "Items"));
        }

        [TestMethod]
        public void BuildParameterElements_InvalidEnumOrInt_ThrowsActionableErrors()
        {
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                PowerAppsGridControlBuilder.BuildParameterElements(McpPayload.From(new JsonObject { ["enable_jump_bar"] = "maybe" })));
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                PowerAppsGridControlBuilder.BuildParameterElements(McpPayload.From(new JsonObject { ["reflow_behavior"] = "InvalidMode" })));
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                PowerAppsGridControlBuilder.BuildParameterElements(McpPayload.From(new JsonObject { ["navigation_types_allowed"] = "some" })));
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                PowerAppsGridControlBuilder.BuildParameterElements(McpPayload.From(new JsonObject { ["number_of_list_columns"] = 0 })));
        }

        [TestMethod]
        public void TryResolveManifest_ValidatesExtraParametersAgainstManifest()
        {
            using var fake = new FakeSdkClient();
            fake.OnRetrieveMultiple = q =>
            {
                if (q is QueryExpression qe && qe.EntityName == "customcontrol")
                {
                    return new EntityCollection([new Entity("customcontrol", Guid.NewGuid())
                    {
                        ["name"] = PowerAppsGridControlBuilder.PowerAppsOneGridName,
                        ["version"] = "1.0.0",
                        ["manifest"] = SampleDatasetManifest
                    }]);
                }
                return new EntityCollection();
            };

            var manifest = PowerAppsGridControlBuilder.TryResolveManifest(fake.Client, PowerAppsGridControlBuilder.PowerAppsOneGridName);
            Assert.IsNotNull(manifest);
            Assert.AreEqual("dataset", manifest.Kind);

            var validPayload = McpPayload.From(new JsonObject
            {
                ["parameters"] = new JsonObject
                {
                    ["accessiblelabel"] = "Holiday Grid",
                    ["LookupFilterBeginsWith"] = "YES"
                }
            });
            var built = PowerAppsGridControlBuilder.BuildParameterElements(validPayload, manifest);
            var accessible = built.Single(e => e.Name.LocalName == "AccessibleLabel");
            Assert.AreEqual("Holiday Grid", accessible.Value);
            Assert.AreEqual("SingleLine.Text", accessible.Attribute("type")!.Value);

            var lookupFilter = built.Single(e => e.Name.LocalName == "LookupFilterBeginsWith");
            Assert.AreEqual("yes", lookupFilter.Value);
            Assert.AreEqual("Enum", lookupFilter.Attribute("type")!.Value);

            var unknownParam = McpPayload.From(new JsonObject
            {
                ["parameters"] = new JsonObject { ["DoesNotExist"] = "123" }
            });
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                PowerAppsGridControlBuilder.BuildParameterElements(unknownParam, manifest));

            var invalidOption = McpPayload.From(new JsonObject
            {
                ["parameters"] = new JsonObject { ["LookupFilterBeginsWith"] = "invalid_choice" }
            });
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                PowerAppsGridControlBuilder.BuildParameterElements(invalidOption, manifest));
        }

        [TestMethod]
        public void ApplyAndUnbind_ControlDescriptions_PreservesFallbackAndMerges()
        {
            var doc = new XDocument(new XElement("controlDescriptions"));
            var p1 = PowerAppsGridControlBuilder.BuildParameterElements(McpPayload.From(new JsonObject
            {
                ["enable_dropdown_color"] = true,
                ["enable_editing"] = true
            }));
            PowerAppsGridControlBuilder.ApplyControlDescriptionsBinding(
                doc.Root!, PowerAppsGridControlBuilder.PowerAppsOneGridName, [0, 1, 2], p1, mergeExisting: false);

            var desc = doc.Root!.Element("controlDescription")!;
            Assert.IsNotNull(desc.Elements("customControl").FirstOrDefault(c =>
                (string?)c.Attribute("id") == PowerAppsGridControlBuilder.ReadOnlyGridControlId));
            Assert.AreEqual(3, desc.Elements("customControl").Count(c => c.Attribute("name") != null));

            // Merge only enable_grouping on Web (2)
            var p2 = PowerAppsGridControlBuilder.BuildParameterElements(McpPayload.From(new JsonObject
            {
                ["enable_grouping"] = true
            }));
            PowerAppsGridControlBuilder.ApplyControlDescriptionsBinding(
                doc.Root!, PowerAppsGridControlBuilder.PowerAppsOneGridName, [2], p2, mergeExisting: true);

            var webParams = desc.Elements("customControl").Single(c => (string?)c.Attribute("formFactor") == "2").Element("parameters")!;
            Assert.AreEqual("yes", webParams.Element("EnableDropdownColor")!.Value);
            Assert.AreEqual("yes", webParams.Element("EnableEditing")!.Value);
            Assert.AreEqual("yes", webParams.Element("EnableGrouping")!.Value);
            var itemsDatasets = webParams.Elements("data-set").Where(ds => (string?)ds.Attribute("name") == "Items").ToList();
            Assert.HasCount(1, itemsDatasets);
            Assert.AreEqual("data-set", webParams.Elements().First().Name.LocalName);
            Assert.IsNotNull(itemsDatasets[0].Element("columnsDefaultView"));

            // Partial unbind factor 0
            var (changed, unbound) = PowerAppsGridControlBuilder.UnbindControlDescriptions(doc.Root!, [0], keepEmptyRoot: true);
            Assert.IsTrue(changed);
            CollectionAssert.AreEquivalent(new[] { 0 }, unbound);
            Assert.AreEqual(2, desc.Elements("customControl").Count(c => c.Attribute("name") != null));

            // Full unbind keeps empty <controlDescriptions />
            var (changedAll, _) = PowerAppsGridControlBuilder.UnbindControlDescriptions(doc.Root!, null, keepEmptyRoot: true);
            Assert.IsTrue(changedAll);
            Assert.AreEqual("<controlDescriptions />", doc.ToString(SaveOptions.DisableFormatting));
        }

        [TestMethod]
        public void ApplyControlDescriptionsBinding_PreservesExistingItemsDataset_AndSkipsNonPowerAppsOneGrid()
        {
            var doc = XDocument.Parse("""
                <controlDescriptions>
                  <controlDescription>
                    <customControl id="{E7A81278-8635-4d9e-8D4D-59480B391C5B}"><parameters /></customControl>
                    <customControl formFactor="2" name="Microsoft.PowerApps.PowerAppsOneGrid">
                      <parameters>
                        <data-set name="Items"><columnsDefaultView /><CustomChild>kept</CustomChild></data-set>
                        <EnableEditing type="Enum" static="true">yes</EnableEditing>
                      </parameters>
                    </customControl>
                  </controlDescription>
                </controlDescriptions>
                """);

            var p = PowerAppsGridControlBuilder.BuildParameterElements(McpPayload.From(new JsonObject
            {
                ["enable_dropdown_color"] = true
            }));
            PowerAppsGridControlBuilder.ApplyControlDescriptionsBinding(
                doc.Root!, PowerAppsGridControlBuilder.PowerAppsOneGridName, [2], p, mergeExisting: true);

            var webParams = doc.Root!.Descendants("customControl")
                .Single(c => (string?)c.Attribute("formFactor") == "2")
                .Element("parameters")!;
            var items = webParams.Elements("data-set").Where(ds => (string?)ds.Attribute("name") == "Items").ToList();
            Assert.HasCount(1, items);
            Assert.AreEqual("kept", items[0].Element("CustomChild")!.Value);
            Assert.AreEqual("yes", webParams.Element("EnableDropdownColor")!.Value);

            // Non-PowerAppsOneGrid should not get an automatic Items dataset
            var otherDoc = new XDocument(new XElement("controlDescriptions"));
            PowerAppsGridControlBuilder.ApplyControlDescriptionsBinding(
                otherDoc.Root!, "Contoso.CustomGrid", [2], p, mergeExisting: false);
            var otherParams = otherDoc.Root!.Descendants("customControl")
                .Single(c => (string?)c.Attribute("formFactor") == "2")
                .Element("parameters")!;
            Assert.IsEmpty(otherParams.Elements("data-set").ToList());
        }
    }
}
