#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.DocumentTemplate;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Text.Json.Nodes;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageDocumentTemplate;

[TestClass]
public sealed class DocumentTemplateRequestCoverageTests
{
    private static bool TryParse(string? action, string? id = null, string? name = null, string? payload = null, string? solutionName = null)
    {
        JsonObject? payloadObj = null;
        if (payload != null)
        {
            try
            {
                if (JsonNode.Parse(payload) is JsonObject obj)
                    payloadObj = obj;
                else
                    return false;
            }
            catch
            {
                return false;
            }
        }
        var (req, err) = DocumentTemplateRequest.Parse(action, id, name, solutionName, payloadObj);
        return req != null && err == null;
    }

    [TestMethod]
    public void TryParse_TopLevelValidation_AndUnknownAction()
    {
        Assert.IsFalse(TryParse(null));
        Assert.IsFalse(TryParse(""));
        Assert.IsFalse(TryParse("bogus_action"));
        Assert.IsFalse(TryParse("list", id: "not-a-guid"));
        Assert.IsFalse(TryParse("detail", id: null));
        Assert.IsFalse(TryParse("list", payload: "{bad json"));
        Assert.IsFalse(TryParse("list", payload: "[]"));
        Assert.IsFalse(TryParse("list", payload: """{"unknown_key": 1}"""));
        Assert.IsFalse(TryParse("list", payload: """{"scope": "bogus"}"""));
        Assert.IsFalse(TryParse("list", payload: """{"max_records": 999}"""));
        Assert.IsFalse(TryParse("list", payload: """{"document_type": "pdf"}"""));
        Assert.IsTrue(TryParse("list", payload: """{"scope": "personal", "document_type": "word", "max_records": 10}"""));
    }

    [TestMethod]
    public void TryParse_Generate_MappingsAndStrictStringArrays()
    {
        var viewId = Guid.NewGuid().ToString("D");
        var sha = new string('a', 64);

        // Valid compose with mappings and columns
        Assert.IsTrue(TryParse("generate", name: null, payload: $$"""
            {
                "scope": "organization",
                "mode": "compose",
                "document_type": "excel",
                "entity_name": "account",
                "language_code": 1033,
                "view_id": "{{viewId}}",
                "columns": ["name", "revenue"],
                "file_path": "tpl.xlsx",
                "input_sha256": "{{sha}}",
                "mappings": [
                    { "anchor": "A1", "field": "name", "relationship": "", "repeat_group": "" }
                ]
            }
            """));

        // Invalid columns array cases
        Assert.IsFalse(TryParse("generate", name: null, payload: $$"""{"scope":"organization","mode":"blank","document_type":"excel","entity_name":"account","language_code":1033,"view_id":"{{viewId}}","columns":"not-array"}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: $$"""{"scope":"organization","mode":"blank","document_type":"excel","entity_name":"account","language_code":1033,"view_id":"{{viewId}}","columns":[123]}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: $$"""{"scope":"organization","mode":"blank","document_type":"excel","entity_name":"account","language_code":1033,"view_id":"{{viewId}}","columns":["   "]}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: $$"""{"scope":"organization","mode":"blank","document_type":"excel","entity_name":"account","language_code":1033,"view_id":"{{viewId}}","columns":["Bad Name!"]}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: $$"""{"scope":"organization","mode":"blank","document_type":"excel","entity_name":"account","language_code":1033,"view_id":"{{viewId}}","columns":["name","name"]}"""));

        // Invalid mappings cases
        Assert.IsFalse(TryParse("generate", name: null, payload: """{"scope":"organization","mode":"compose","document_type":"word","entity_name":"account","language_code":1033,"mappings":"bad"}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: """{"scope":"organization","mode":"compose","document_type":"word","entity_name":"account","language_code":1033,"mappings":["bad"]}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: """{"scope":"organization","mode":"compose","document_type":"word","entity_name":"account","language_code":1033,"mappings":[{"anchor":"W1","field":"name","extra":"x"}]}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: """{"scope":"organization","mode":"compose","document_type":"word","entity_name":"account","language_code":1033,"mappings":[{"anchor":123,"field":"name"}]}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: """{"scope":"organization","mode":"compose","document_type":"word","entity_name":"account","language_code":1033,"mappings":[{"anchor":" ","field":"name"}]}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: """{"scope":"organization","mode":"compose","document_type":"word","entity_name":"account","language_code":1033,"mappings":[{"anchor":"W1","field":"name"},{"anchor":"W1","field":"telephone1"}]}"""));
        Assert.IsFalse(TryParse("generate", name: null, payload: """{"scope":"organization","mode":"compose","document_type":"word","entity_name":"account","language_code":1033,"mappings":[{"anchor":"W1","field":"Bad Field"}]}"""));

        // Invalid source_host (URL instead of bare host)
        Assert.IsFalse(TryParse("validate", payload: """{"scope":"organization","document_type":"word","file_path":"a.docx","source_host":"https://org.crm.dynamics.com"}"""));
        Assert.IsTrue(TryParse("validate", payload: """{"scope":"organization","document_type":"word","file_path":"a.docx","source_host":"org.crm.dynamics.com"}"""));
    }

    [TestMethod]
    public void TryParse_RelationshipsDedup_AndActionContracts()
    {
        // Word blank with duplicate relationships (dedup branch)
        Assert.IsTrue(TryParse("generate", name: null, payload: """
            {
                "scope": "organization",
                "mode": "blank",
                "document_type": "word",
                "entity_name": "account",
                "language_code": 1033,
                "relationships": ["contact_customer_accounts", "contact_customer_accounts"]
            }
            """));

        // Create missing name / entity_name / file_path
        Assert.IsFalse(TryParse("create", name: null, payload: """{"scope":"organization","document_type":"word","entity_name":"account","language_code":1033,"file_path":"a.docx"}"""));
        Assert.IsFalse(TryParse("create", name: "T", payload: """{"scope":"organization","document_type":"word","entity_name":"account","language_code":1033}"""));
        Assert.IsTrue(TryParse("create", name: "T", payload: """{"scope":"organization","document_type":"word","entity_name":"account","language_code":1033,"file_path":"a.docx","description":"desc"}"""));

        var id = Guid.NewGuid().ToString("D");
        Assert.IsTrue(TryParse("update", id: id, payload: """{"scope":"organization","file_path":"a.docx","description":"updated"}"""));
        Assert.IsFalse(TryParse("update", id: id, payload: """{"scope":"organization"}"""));
        Assert.IsTrue(TryParse("undo", id: null, payload: """{"scope":"organization","backup_path":"backup.json"}"""));
        Assert.IsFalse(TryParse("undo", id: null, payload: """{"scope":"organization"}"""));
        Assert.IsTrue(TryParse("share", id: id, payload: $$"""{"scope":"personal","user_id":"{{id}}","access_rights":["Read","Write"]}"""));
        Assert.IsFalse(TryParse("share", id: id, payload: $$"""{"scope":"organization","user_id":"{{id}}","access_rights":["Read"]}"""));
        Assert.IsTrue(TryParse("unshare", id: id, payload: $$"""{"scope":"personal","team_id":"{{id}}"}"""));
        Assert.IsFalse(TryParse("unshare", id: id, payload: """{"scope":"personal"}"""));
    }
}
