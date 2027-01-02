#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Form;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageForm
{
    [TestClass]
    public sealed class FormBpfCustomControlTests
    {
        private const string BpfEntity = "abiz_document_approval_bpf";
        private const string TargetEntity = "abiz_document";
        private const string RelationshipSchemaName = "bpf_abiz_document_abiz_document_approval_bpf";
        private const string FieldName = "abiz_debug_context";
        private const string SecondaryFieldName = "abiz_secondary_text";
        private const string ControlId = "bpf_abiz_document_abiz_document_approval_bpf:abiz_debug_context";
        private const string OobTextClassId = "{4273EDBD-AC1D-40d3-9FB2-095C621B552D}";
        private const string CustomHostClassId = "{F9A8A302-114E-466A-B582-6771B2AE0D92}";
        private const string CustomControlName = "abiz_Abiz.Controls.GridCellCustomizer";

        private const string Stage2CellId = "{22220007-a1b2-4c3d-8e4f-5a6b7c8d9e07}";
        private const string Stage3CellId = "{22220006-a1b2-4c3d-8e4f-5a6b7c8d9e06}";

        private const string MultiStageBpfMainFormXml = """
            <form>
              <tabs>
                <tab name="StageStep2" verticallayout="true" id="{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2}">
                  <labels><label description="Ready for Posting" languagecode="1033" /></labels>
                  <columns>
                    <column width="100%">
                      <sections>
                        <section name="StageStep2_section1" columns="1" id="{bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb2}">
                          <labels><label description="Ready for Posting" languagecode="1033" /></labels>
                          <rows>
                            <row>
                              <cell id="{22220007-a1b2-4c3d-8e4f-5a6b7c8d9e07}" showlabel="true" visible="true">
                                <labels><label description="Debug Context" languagecode="1033" /></labels>
                                <control id="bpf_abiz_document_abiz_document_approval_bpf:abiz_debug_context"
                                         classid="{4273EDBD-AC1D-40d3-9FB2-095C621B552D}"
                                         datafieldname="abiz_debug_context"
                                         relationship="bpf_abiz_document_abiz_document_approval_bpf"
                                         isrequired="false"
                                         disabled="false" />
                              </cell>
                            </row>
                          </rows>
                        </section>
                      </sections>
                    </column>
                  </columns>
                </tab>
                <tab name="StageStep3" verticallayout="true" id="{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3}">
                  <labels><label description="Posted" languagecode="1033" /></labels>
                  <columns>
                    <column width="100%">
                      <sections>
                        <section name="StageStep3_section1" columns="1" id="{bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbb3}">
                          <labels><label description="Posted" languagecode="1033" /></labels>
                          <rows>
                            <row>
                              <cell id="{22220006-a1b2-4c3d-8e4f-5a6b7c8d9e06}" showlabel="true" visible="true">
                                <labels><label description="Debug Context" languagecode="1033" /></labels>
                                <control id="bpf_abiz_document_abiz_document_approval_bpf:abiz_debug_context"
                                         classid="{4273EDBD-AC1D-40d3-9FB2-095C621B552D}"
                                         datafieldname="abiz_debug_context"
                                         relationship="bpf_abiz_document_abiz_document_approval_bpf"
                                         isrequired="false"
                                         disabled="false" />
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

        private const string BpfMainFormXml = """
            <form>
              <tabs>
                <tab name="StageStep1" verticallayout="true" id="{aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa}">
                  <labels><label description="Posted" languagecode="1033" /></labels>
                  <columns>
                    <column width="100%">
                      <sections>
                        <section name="StageStep1_section" columns="1" id="{bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb}">
                          <labels><label description="Posted" languagecode="1033" /></labels>
                          <rows>
                            <row>
                              <cell id="{cccccccc-cccc-cccc-cccc-cccccccccccc}" showlabel="true" visible="true">
                                <labels><label description="Debug Context" languagecode="1033" /></labels>
                                <control id="bpf_abiz_document_abiz_document_approval_bpf:abiz_debug_context"
                                         classid="{4273EDBD-AC1D-40d3-9FB2-095C621B552D}"
                                         datafieldname="abiz_debug_context"
                                         relationship="bpf_abiz_document_abiz_document_approval_bpf"
                                         isrequired="false"
                                         disabled="false" />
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

        private const string TypeGroupManifest = """
            <manifest>
              <control namespace="Abiz.Controls" constructor="GridCellCustomizer" version="1.0.0" display-name-key="GridCellCustomizer" description-key="GridCellCustomizer" control-type="standard">
                <type-group name="text_types">
                  <type>SingleLine.Text</type>
                  <type>Multiple</type>
                </type-group>
                <property name="value" display-name-key="Value" of-type-group="text_types" usage="bound" required="true" />
                <property name="secondary" display-name-key="Secondary" of-type-group="text_types" usage="input" required="false" />
              </control>
            </manifest>
            """;

        [TestMethod]
        public void ManageCustomControl_BpfStageControl_BindUpdateUnbind_ResolvesRelationshipEntityAndPreservesAttributes()
        {
            using var fake = CreateFakeClient(
                manyToOne: [CreateRelationship(RelationshipSchemaName, TargetEntity, BpfEntity)],
                targetAttributes:
                [
                    CreateStringAttribute(FieldName, StringFormat.Text),
                    CreateStringAttribute(SecondaryFieldName, StringFormat.Text)
                ]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            // 1. bind on all 3 form factors
            var bindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [0, 1, 2],
                  "parameters": {
                    "value": { "field": "{{FieldName}}" }
                  }
                }]
                """);

            var (boundXml, bindSummaries, _) = runner.Run(BpfMainFormXml, BpfEntity, bindOps);
            Assert.HasCount(1, bindSummaries);
            StringAssert.Contains(bindSummaries[0], CustomControlName);

            var boundDoc = XDocument.Parse(boundXml);
            var boundControl = boundDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == ControlId);
            Assert.AreEqual(CustomHostClassId, boundControl.Attribute("classid")!.Value);
            Assert.IsTrue(Guid.TryParse(boundControl.Attribute("uniqueid")?.Value, out var uniqueGuid) && uniqueGuid != Guid.Empty);
            AssertPreservedBpfAttributes(boundControl);

            var uniqueId = boundControl.Attribute("uniqueid")!.Value;
            var desc = boundDoc.Root!.Element("controlDescriptions")!.Elements("controlDescription")
                .Single(d => (string?)d.Attribute("forControl") == uniqueId);

            var fallback = desc.Elements("customControl").Single(c =>
                c.Attribute("formFactor") == null && c.Attribute("name") == null);
            Assert.AreEqual(OobTextClassId, fallback.Attribute("id")!.Value);
            Assert.AreEqual(FieldName, fallback.Element("parameters")!.Element("datafieldname")!.Value);

            foreach (var factor in new[] { "0", "1", "2" })
            {
                var factorCtrl = desc.Elements("customControl").Single(c => (string?)c.Attribute("formFactor") == factor);
                Assert.AreEqual(CustomControlName, factorCtrl.Attribute("name")!.Value);
                var valueParam = factorCtrl.Element("parameters")!.Element("value")!;
                Assert.AreEqual("SingleLine.Text", valueParam.Attribute("type")!.Value);
                Assert.AreEqual(FieldName, valueParam.Value);
            }

            // 2. update on Web (2) with another field on the related target entity
            var updateOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "update",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [2],
                  "parameters": {
                    "secondary": { "field": "{{SecondaryFieldName}}" }
                  }
                }]
                """);

            var (updatedXml, _, _) = runner.Run(boundXml, BpfEntity, updateOps);
            var updatedDoc = XDocument.Parse(updatedXml);
            var updatedControl = updatedDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == ControlId);
            Assert.AreEqual(CustomHostClassId, updatedControl.Attribute("classid")!.Value);
            AssertPreservedBpfAttributes(updatedControl);

            var webParams = updatedDoc.Root!.Element("controlDescriptions")!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "2")
                .Element("parameters")!;
            Assert.AreEqual(FieldName, webParams.Element("value")!.Value);
            Assert.AreEqual(SecondaryFieldName, webParams.Element("secondary")!.Value);
            Assert.AreEqual("SingleLine.Text", webParams.Element("secondary")!.Attribute("type")!.Value);

            // 3. partial unbind on Phone (0)
            var partialUnbindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "unbind",
                  "control_id": "{{ControlId}}",
                  "form_factors": [0]
                }]
                """);

            var (partialXml, _, _) = runner.Run(updatedXml, BpfEntity, partialUnbindOps);
            var partialDoc = XDocument.Parse(partialXml);
            var partialControl = partialDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == ControlId);
            AssertPreservedBpfAttributes(partialControl);

            var phoneCtrl = partialDoc.Root!.Element("controlDescriptions")!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "0");
            Assert.IsNull(phoneCtrl.Attribute("name"));
            Assert.AreEqual(OobTextClassId, phoneCtrl.Attribute("id")!.Value);

            // 4. full unbind restores OOB classid, removes controlDescriptions, and preserves BPF attributes
            var fullUnbindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "unbind",
                  "control_id": "{{ControlId}}"
                }]
                """);

            var (unboundXml, _, _) = runner.Run(partialXml, BpfEntity, fullUnbindOps);
            var unboundDoc = XDocument.Parse(unboundXml);
            var unboundControl = unboundDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == ControlId);
            Assert.AreEqual(OobTextClassId, unboundControl.Attribute("classid")!.Value);
            AssertPreservedBpfAttributes(unboundControl);
            Assert.IsNull(unboundDoc.Root!.Element("controlDescriptions"));
        }

        [TestMethod]
        public void ManageCustomControl_BpfStageControl_InferredBoundProperty_ResolvesRelationshipEntity()
        {
            using var fake = CreateFakeClient(
                manyToOne: [CreateRelationship(RelationshipSchemaName, TargetEntity, BpfEntity)],
                targetAttributes: [CreateStringAttribute(FieldName, StringFormat.Text)]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            var bindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [2]
                }]
                """);

            var (boundXml, _, _) = runner.Run(BpfMainFormXml, BpfEntity, bindOps);
            var boundDoc = XDocument.Parse(boundXml);
            var webCtrl = boundDoc.Root!.Element("controlDescriptions")!
                .Descendants("customControl").Single(c => (string?)c.Attribute("formFactor") == "2");
            Assert.AreEqual(FieldName, webCtrl.Element("parameters")!.Element("value")!.Value);
        }

        [TestMethod]
        public void ManageCustomControl_BpfStageControl_OneToManyFallback_ResolvesReferencingEntity()
        {
            using var fake = CreateFakeClient(
                manyToOne: [],
                oneToMany: [CreateRelationship(RelationshipSchemaName, BpfEntity, TargetEntity)],
                targetAttributes: [CreateStringAttribute(FieldName, StringFormat.Text)]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            var bindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [2],
                  "parameters": {
                    "value": { "field": "{{FieldName}}" }
                  }
                }]
                """);

            var (boundXml, _, _) = runner.Run(BpfMainFormXml, BpfEntity, bindOps);
            var boundDoc = XDocument.Parse(boundXml);
            var boundControl = boundDoc.Descendants("control").Single(c => (string?)c.Attribute("id") == ControlId);
            Assert.AreEqual(CustomHostClassId, boundControl.Attribute("classid")!.Value);
            AssertPreservedBpfAttributes(boundControl);
        }

        [TestMethod]
        public void ManageCustomControl_BpfStageControl_UnknownRelationship_ThrowsClearError()
        {
            using var fake = CreateFakeClient(
                manyToOne: [],
                targetAttributes: [CreateStringAttribute(FieldName, StringFormat.Text)]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            var bindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [2],
                  "parameters": {
                    "value": { "field": "{{FieldName}}" }
                  }
                }]
                """);

            var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
                runner.Run(BpfMainFormXml, BpfEntity, bindOps));
            StringAssert.Contains(ex.Message, RelationshipSchemaName);
            StringAssert.Contains(ex.Message, BpfEntity);
        }

        [TestMethod]
        public void ManageCustomControl_BpfStageControl_IncompatibleTypeGroup_ThrowsErrorWithTargetEntity()
        {
            using var fake = CreateFakeClient(
                manyToOne: [CreateRelationship(RelationshipSchemaName, TargetEntity, BpfEntity)],
                targetAttributes: [new IntegerAttributeMetadata { LogicalName = FieldName, Format = IntegerFormat.None }]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            var bindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [2],
                  "parameters": {
                    "value": { "field": "{{FieldName}}" }
                  }
                }]
                """);

            var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
                runner.Run(BpfMainFormXml, BpfEntity, bindOps));
            StringAssert.Contains(ex.Message, $"{TargetEntity}.{FieldName}");
            StringAssert.Contains(ex.Message, "Whole.None");
        }

        [TestMethod]
        public void ManageCustomControl_DuplicateBpfControlId_AmbiguousErrorMentionsScopingParams()
        {
            using var fake = CreateFakeClient(
                manyToOne: [CreateRelationship(RelationshipSchemaName, TargetEntity, BpfEntity)],
                targetAttributes: [CreateStringAttribute(FieldName, StringFormat.Text)]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            var bindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [2],
                  "parameters": {
                    "value": { "field": "{{FieldName}}" }
                  }
                }]
                """);

            var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
                runner.Run(MultiStageBpfMainFormXml, BpfEntity, bindOps));
            StringAssert.Contains(ex.Message, "tab");
            StringAssert.Contains(ex.Message, "section");
            StringAssert.Contains(ex.Message, "cell_id");
            StringAssert.Contains(ex.Message, Stage2CellId);
            StringAssert.Contains(ex.Message, Stage3CellId);
        }

        [TestMethod]
        public void ManageCustomControl_DuplicateBpfControlId_ScopedByTabAndSection_BindsIndependently()
        {
            using var fake = CreateFakeClient(
                manyToOne: [CreateRelationship(RelationshipSchemaName, TargetEntity, BpfEntity)],
                targetAttributes: [CreateStringAttribute(FieldName, StringFormat.Text)]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            // 1. Bind StageStep2 by tab name + section name
            var bindStage2Ops = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "tab": "StageStep2",
                  "section": "StageStep2_section1",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [0, 1, 2],
                  "parameters": {
                    "value": { "field": "{{FieldName}}" }
                  }
                }]
                """);

            var (stage2Xml, _, _) = runner.Run(MultiStageBpfMainFormXml, BpfEntity, bindStage2Ops);
            var stage2Doc = XDocument.Parse(stage2Xml);
            var stage2Control = FindControlByCellId(stage2Doc, Stage2CellId);
            var stage3Control = FindControlByCellId(stage2Doc, Stage3CellId);
            Assert.AreEqual(CustomHostClassId, stage2Control.Attribute("classid")!.Value);
            AssertPreservedBpfAttributes(stage2Control);
            Assert.AreEqual(OobTextClassId, stage3Control.Attribute("classid")!.Value);
            Assert.IsNull(stage3Control.Attribute("uniqueid"));

            // 2. Bind StageStep3 by tab label ("Posted")
            var bindStage3Ops = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "tab": "Posted",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [2],
                  "parameters": {
                    "value": { "field": "{{FieldName}}" }
                  }
                }]
                """);

            var (bothXml, _, _) = runner.Run(stage2Xml, BpfEntity, bindStage3Ops);
            var bothDoc = XDocument.Parse(bothXml);
            var bothStage2 = FindControlByCellId(bothDoc, Stage2CellId);
            var bothStage3 = FindControlByCellId(bothDoc, Stage3CellId);
            Assert.AreEqual(CustomHostClassId, bothStage2.Attribute("classid")!.Value);
            Assert.AreEqual(CustomHostClassId, bothStage3.Attribute("classid")!.Value);
            Assert.AreNotEqual(bothStage2.Attribute("uniqueid")!.Value, bothStage3.Attribute("uniqueid")!.Value);
            Assert.AreEqual(2, bothDoc.Root!.Element("controlDescriptions")!.Elements("controlDescription").Count());
        }

        [TestMethod]
        public void ManageCustomControl_DuplicateBpfControlId_ScopedByCellId_BindsAndUnbindsOnlyTargetCell()
        {
            using var fake = CreateFakeClient(
                manyToOne: [CreateRelationship(RelationshipSchemaName, TargetEntity, BpfEntity)],
                targetAttributes: [CreateStringAttribute(FieldName, StringFormat.Text)]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            // Bind using cell_id without braces
            var bareGuid = Guid.Parse(Stage2CellId).ToString("D");
            var bindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "bind",
                  "cell_id": "{{bareGuid}}",
                  "control_id": "{{ControlId}}",
                  "custom_control_name": "{{CustomControlName}}",
                  "form_factors": [2],
                  "parameters": {
                    "value": { "field": "{{FieldName}}" }
                  }
                }]
                """);

            var (boundXml, _, _) = runner.Run(MultiStageBpfMainFormXml, BpfEntity, bindOps);
            var boundDoc = XDocument.Parse(boundXml);
            Assert.AreEqual(CustomHostClassId, FindControlByCellId(boundDoc, Stage2CellId).Attribute("classid")!.Value);
            Assert.AreEqual(OobTextClassId, FindControlByCellId(boundDoc, Stage3CellId).Attribute("classid")!.Value);

            // Unbind using cell_id alone
            var unbindOps = ParseOps($$"""
                [{
                  "action": "manage_custom_control",
                  "manage_action": "unbind",
                  "cell_id": "{{Stage2CellId}}"
                }]
                """);

            var (unboundXml, _, _) = runner.Run(boundXml, BpfEntity, unbindOps);
            var unboundDoc = XDocument.Parse(unboundXml);
            var unboundStage2 = FindControlByCellId(unboundDoc, Stage2CellId);
            Assert.AreEqual(OobTextClassId, unboundStage2.Attribute("classid")!.Value);
            AssertPreservedBpfAttributes(unboundStage2);
            Assert.IsNull(unboundDoc.Root!.Element("controlDescriptions"));
        }

        [TestMethod]
        public void ManageFields_Update_BpfStageControl_SetsDisabledAndPreservesRelationshipAndControlId()
        {
            using var fake = CreateFakeClient(
                manyToOne: [CreateRelationship(RelationshipSchemaName, TargetEntity, BpfEntity)],
                targetAttributes: [CreateStringAttribute(FieldName, StringFormat.Text)]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            var updateOps = ParseOps($$"""
                [{
                  "action": "manage_fields",
                  "manage_action": "update",
                  "tab": "StageStep2",
                  "section": "StageStep2_section1",
                  "fields": [{
                    "field": "{{FieldName}}",
                    "disabled": true,
                    "label": "Debug Context (Locked)",
                    "showlabel": false,
                    "visible": false,
                    "locklevel": 1
                  }]
                }]
                """);

            var (updatedXml, summaries, _) = runner.Run(MultiStageBpfMainFormXml, BpfEntity, updateOps);
            Assert.HasCount(1, summaries);
            StringAssert.Contains(summaries[0], FieldName);

            var doc = XDocument.Parse(updatedXml);
            var stage2Control = FindControlByCellId(doc, Stage2CellId);
            var stage2Cell = stage2Control.Parent!;
            Assert.AreEqual(ControlId, stage2Control.Attribute("id")!.Value);
            Assert.AreEqual(RelationshipSchemaName, stage2Control.Attribute("relationship")!.Value);
            Assert.AreEqual(FieldName, stage2Control.Attribute("datafieldname")!.Value);
            Assert.AreEqual("false", stage2Control.Attribute("isrequired")!.Value);
            Assert.AreEqual("true", stage2Control.Attribute("disabled")!.Value);
            Assert.AreEqual("Debug Context (Locked)", stage2Cell.Element("labels")!.Element("label")!.Attribute("description")!.Value);
            Assert.AreEqual("false", stage2Cell.Attribute("showlabel")!.Value);
            Assert.AreEqual("false", stage2Cell.Attribute("visible")!.Value);
            Assert.AreEqual("1", stage2Cell.Attribute("locklevel")!.Value);

            // StageStep3 must remain untouched
            var stage3Control = FindControlByCellId(doc, Stage3CellId);
            Assert.AreEqual("false", stage3Control.Attribute("disabled")!.Value);
            Assert.AreEqual("Debug Context", stage3Control.Parent!.Element("labels")!.Element("label")!.Attribute("description")!.Value);
        }

        [TestMethod]
        public void ManageFields_Update_BpfStageControl_ByDisplayName_ResolvesViaRelationshipMetadata()
        {
            var debugAttr = CreateStringAttribute(FieldName, StringFormat.Text);
            debugAttr.DisplayName = new Label("Debug Context", 1033)
            {
                UserLocalizedLabel = new LocalizedLabel("Debug Context", 1033)
            };
            using var fake = CreateFakeClient(
                manyToOne: [CreateRelationship(RelationshipSchemaName, TargetEntity, BpfEntity)],
                targetAttributes: [debugAttr]);
            var runner = new FormXmlOperationsRunner(fake.Client);

            var updateOps = ParseOps("""
                [{
                  "action": "manage_fields",
                  "manage_action": "update",
                  "tab": "StageStep2",
                  "section": "StageStep2_section1",
                  "fields": [{ "field": "Debug Context", "disabled": true }]
                }]
                """);

            var (updatedXml, _, _) = runner.Run(MultiStageBpfMainFormXml, BpfEntity, updateOps);
            var doc = XDocument.Parse(updatedXml);
            var stage2Control = FindControlByCellId(doc, Stage2CellId);
            Assert.AreEqual(ControlId, stage2Control.Attribute("id")!.Value);
            Assert.AreEqual(RelationshipSchemaName, stage2Control.Attribute("relationship")!.Value);
            Assert.AreEqual("true", stage2Control.Attribute("disabled")!.Value);
        }

        private static XElement FindControlByCellId(XDocument doc, string cellId) =>
            doc.Descendants("cell")
                .Single(c => Guid.TryParse((string?)c.Attribute("id"), out var actual) && actual == Guid.Parse(cellId))
                .Element("control")!;

        private static void AssertPreservedBpfAttributes(XElement control)
        {
            Assert.AreEqual(RelationshipSchemaName, control.Attribute("relationship")?.Value);
            Assert.AreEqual(FieldName, control.Attribute("datafieldname")?.Value);
            Assert.AreEqual("false", control.Attribute("isrequired")?.Value);
            Assert.AreEqual("false", control.Attribute("disabled")?.Value);
        }

        private static List<JsonElement> ParseOps(string json) =>
            JsonDocument.Parse(json).RootElement.EnumerateArray().Select(e => e.Clone()).ToList();

        private static FakeSdkClient CreateFakeClient(
            OneToManyRelationshipMetadata[] manyToOne,
            AttributeMetadata[] targetAttributes,
            OneToManyRelationshipMetadata[]? oneToMany = null)
        {
            var fake = new FakeSdkClient
            {
                OnRetrieveMultiple = _ =>
                {
                    var row = new Entity("customcontrol", Guid.NewGuid())
                    {
                        ["name"] = CustomControlName,
                        ["version"] = "1.0.0",
                        ["compatibledatatypes"] = "SingleLine.Text,Multiple",
                        ["manifest"] = TypeGroupManifest
                    };
                    return new EntityCollection([row]);
                },
                OnExecute = request =>
                {
                    if (request is not RetrieveEntityRequest retrieve)
                        throw new InvalidOperationException($"Unexpected SDK request: {request.GetType().Name}");

                    var meta = new EntityMetadata { LogicalName = retrieve.LogicalName };
                    if (string.Equals(retrieve.LogicalName, BpfEntity, StringComparison.OrdinalIgnoreCase))
                    {
                        if (retrieve.EntityFilters.HasFlag(EntityFilters.Relationships))
                        {
                            SetMetadataProperty(meta, nameof(EntityMetadata.ManyToOneRelationships), manyToOne);
                            SetMetadataProperty(meta, nameof(EntityMetadata.OneToManyRelationships), oneToMany ?? []);
                        }
                        if (retrieve.EntityFilters.HasFlag(EntityFilters.Attributes))
                        {
                            SetMetadataProperty(meta, nameof(EntityMetadata.Attributes),
                                new AttributeMetadata[] { CreateStringAttribute("bpf_name", StringFormat.Text) });
                        }
                    }
                    else if (string.Equals(retrieve.LogicalName, TargetEntity, StringComparison.OrdinalIgnoreCase))
                    {
                        SetMetadataProperty(meta, nameof(EntityMetadata.Attributes), targetAttributes);
                    }
                    else
                    {
                        throw new InvalidOperationException($"Unexpected entity metadata request: '{retrieve.LogicalName}'.");
                    }

                    var response = new RetrieveEntityResponse();
                    response.Results["EntityMetadata"] = meta;
                    return response;
                }
            };
            return fake;
        }

        private static OneToManyRelationshipMetadata CreateRelationship(string schemaName, string referencedEntity, string referencingEntity) =>
            new()
            {
                SchemaName = schemaName,
                ReferencedEntity = referencedEntity,
                ReferencingEntity = referencingEntity
            };

        private static StringAttributeMetadata CreateStringAttribute(string logicalName, StringFormat format) =>
            new()
            {
                LogicalName = logicalName,
                Format = format
            };

        private static void SetMetadataProperty(EntityMetadata metadata, string propertyName, object value)
        {
            var property = typeof(EntityMetadata).GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"Property '{propertyName}' not found on EntityMetadata.");
            property.SetValue(metadata, value);
        }
    }
}
