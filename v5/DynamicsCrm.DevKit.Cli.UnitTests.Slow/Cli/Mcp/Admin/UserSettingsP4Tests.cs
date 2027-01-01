#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Admin;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System.Collections.Generic;
using ModelContextProtocol.Protocol;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Admin;

public sealed partial class UserSettingsOperationsTests
{
    private static Entity Human(Guid id) => new("systemuser", id)
    {
        ["accessmode"] = new OptionSetValue(0), ["isdisabled"] = false,
        ["fullname"] = "Example", ["internalemailaddress"] = "example@test.invalid"
    };
    private static string PlanPayload(Probe p, bool proceed = false) => Json(new
    {
        operation = "bulk_set", targets = p.Rows.Keys, settings = new { paging_limit = 100 }, continue_on_error = proceed
    });
    private static string Apply(JsonElement plan) => Json(new { plan_path = plan.GetProperty("planPath") });
    private static string BatchId(JsonElement plan) => Json(new { batch_id = plan.GetProperty("batchId") });
    private static int Count(JsonElement data, string key) => Counts(data).GetProperty(key).GetInt32();

    [TestMethod]
    [DataRow(1)]
    [DataRow(20)]
    [DataRow(21)]
    [DataRow(100)]
    [DataRow(101)]
    public async Task PlanApplyResumeAndRestore(int size)
    {
        using var p = Batch(size);
        var plan = Ok(await p.Call("prepare_batch", PlanPayload(p)));
        Assert.AreEqual("prepared", Status(plan));
        Assert.AreEqual(size, Count(plan, "wouldUpdate"));
        Assert.AreEqual(0, p.Writes.Count);
        var id = BatchId(plan);
        Assert.AreEqual(size, Count(Ok(await p.Call("batch_status", id)), "pending"));
        p.TypedCount = size > 100 ? "100 sandbox" : size > 20 ? size.ToString() : null;
        var applied = Ok(await p.Call("apply_batch", Apply(plan)));
        Assert.AreEqual(Math.Min(100, size), Count(applied, "updated"), applied.ToString());
        Error(await p.Call("apply_batch", Apply(plan)));
        if (size > 100)
        {
            Assert.AreEqual("in_progress", Status(applied));
            p.TypedCount = "1 sandbox";
            applied = Ok(await p.Call("resume_batch", id));
        }
        Assert.AreEqual("completed", Status(applied));
        Assert.AreEqual(size, p.Writes.Count);
        Assert.AreEqual(size, Count(Ok(await p.Call("batch_detail", id)), "updated"));
        var path = Backup(applied);
        var preview = Ok(await p.Call("preview", Json(new { operation = "undo", backup_path = path })));
        Assert.AreEqual("preview", Status(preview));
        Assert.AreEqual(size, p.Writes.Count);
        var restored = Ok(await p.Undo(path));
        if (size > 100)
        {
            p.TypedCount = "100 sandbox";
            restored = Ok(await p.Undo(path));
        }
        Assert.AreEqual("restored", Status(restored));
        Assert.AreEqual(size, Count(restored, "restored"));
        Assert.IsTrue(p.Rows.Values.All(v => Equals(25, v["paginglimit"])));
        Error(await p.Call("resume_batch", id));
    }

    [TestMethod]
    [DataRow("cancel")]
    [DataRow("readback")]
    [DataRow("timeout")]
    [DataRow("mismatch")]
    public async Task InterruptedBatchReconcilesBeforeRetry(string reason)
    {
        using var p = Batch();
        var plan = Ok(await p.Call("prepare_batch", PlanPayload(p)));
        if (reason == "cancel") p.CancelAfterWrite = 1;
        if (reason == "timeout") p.FailAt = 1;
        p.FailReadback = reason == "readback";
        p.IgnoreUpdate = reason == "mismatch";
        var partial = await p.Call("apply_batch", Apply(plan));
        Assert.IsTrue(partial.IsError);
        Assert.AreEqual("partial_success", Status(partial.StructuredContent!.Value));
        Assert.AreEqual(1, Count(Ok(await p.Call("batch_status", BatchId(plan))), "uncertain"));
        p.FailReadback = p.IgnoreUpdate = false;
        Assert.AreEqual("completed", Status(Ok(await p.Call("resume_batch", BatchId(plan)))));
        Assert.AreEqual(3, p.Writes.Select(e => e.Id).Distinct().Count());
        Assert.AreEqual(reason == "mismatch" ? 4 : 3, p.UpdateAttempts - (reason == "timeout" ? 1 : 0));
    }

    [TestMethod]
    public async Task HistoryIncludesLocalEvidenceAndPreparedChanges()
    {
        using var p = Batch();
        Ok(await p.Call("set", Json(new { settings = new { paging_limit = 100 } })));
        Ok(await p.Call("bulk_set", Bulk(p)));
        var plan = Ok(await p.Call("prepare_batch", Json(new { operation = "bulk_set", targets = p.Rows.Keys, settings = new { paging_limit = 250 } })));
        Ok(await p.Call("apply_batch", Apply(plan)));
        var history = Ok(await p.Call("history"));
        Assert.AreEqual(3, history.GetProperty("total").GetInt32(), history.ToString());
        Assert.AreEqual(2, history.GetProperty("items").EnumerateArray().Count(r => Status(r) == "backup_only"));
        Assert.AreEqual(1, Ok(await p.Call("history", "{}", p.Caller.ToString())).GetProperty("total").GetInt32());
    }

    private const string Narrow = "<fetch><entity name='systemuser'><filter><condition attribute='fullname' operator='eq' value='Example'/></filter></entity></fetch>";

    public static IEnumerable<object[]> InvalidSelectors()
    {
        var valid = Guid.NewGuid();
        foreach (var selector in new object[]
        {
            new { role_id = "" }, new { role_id = "abc" }, new { role_id = Guid.Empty }, new { role_name = 1 },
            new { role_name = " " }, new { role_name = "Sales", role_id = valid }, new { role_name = "Sales", role_scope = "all" },
            new { role_id = valid, role_membership = "inherited" }, new { team_id = valid, role_scope = "exact" },
            new { business_unit_id = valid, role_membership = "direct" }, new { role_name = "Sales", team_id = valid },
            new { role_id = valid, targets = new[] { valid } }, new { all_users = false }, new { all_users = 1 },
            new { all_users = true, role_id = valid }, new { all_users = true, fetch_xml = Narrow },
            new { all_users = true, exclude_user_ids = new[] { Guid.Empty } }, new { exclude_self = true },
            new { all_users = true, exclude_user_ids = new[] { "email" } }, new { all_users = true, exclude_admins = "false" },
            new { fetch_xml = "" }, new { fetch_xml = 0 }, new { fetch_xml = Narrow, business_unit_id = valid },
            new { targets = new[] { valid }, exclude_self = "true" }, new { targets = new[] { valid }, exclude_user_ids = "abc" }
        })
            foreach (var action in new[] { "list_targets", "validate", "prepare_batch" })
            {
                var payload = JsonSerializer.SerializeToNode(selector)!.AsObject();
                if (action == "prepare_batch")
                {
                    payload["operation"] = "bulk_set";
                    payload["settings"] = new JsonObject { ["paging_limit"] = 100 };
                }
                yield return [action, payload.ToJsonString()];
            }
    }

    [TestMethod]
    [DynamicData(nameof(InvalidSelectors))]
    public async Task RejectsSelectorBeforeConnection(string action, string json)
    {
        using var p = Batch();
        Error(await p.Call(action, json));
        Assert.AreEqual(0, p.Connections);
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("list_targets", "{\"all_users\":true,\"include_reason\":0}")]
    [DataRow("list_targets", "{\"all_users\":true,\"include_excluded\":0}")]
    [DataRow("list_targets", "{\"all_users\":true,\"page\":0}")]
    [DataRow("list_targets", "{\"all_users\":true,\"max_records\":101}")]
    [DataRow("validate", "{\"checks\":[]}")]
    [DataRow("validate", "{\"checks\":[\"bad\"]}")]
    [DataRow("validate", "{\"page\":0.1}")]
    [DataRow("validate", "{\"output_path\":false}")]
    [DataRow("history", "{\"days\":0}")]
    [DataRow("history", "{\"days\":10001}")]
    [DataRow("history", "{\"max_records\":-1}")]
    [DataRow("history", "{\"page\":\"1\"}")]
    [DataRow("bulk_compare", "{\"all_users\":true}")]
    [DataRow("bulk_compare", "{\"all_users\":true,\"source_user\":\"test\",\"preset\":\"en-US\"}")]
    [DataRow("bulk_compare", "{\"all_users\":true,\"settings\":{\"is_send_as_allowed\":true}}")]
    [DataRow("bulk_compare", "{\"all_users\":true,\"settings\":{\"paging_limit\":50},\"groups\":[\"display\"]}")]
    [DataRow("bulk_compare", "{\"all_users\":true,\"source_user\":\"test\",\"overrides\":{}}")]
    [DataRow("prepare_batch", "{\"operation\":\"undo\"}")]
    [DataRow("prepare_batch", "{\"operation\":\"copy\"}")]
    [DataRow("prepare_batch", "{\"operation\":\"apply_preset\",\"preset\":\"vi-VN\"}")]
    [DataRow("apply_batch", "{}")]
    [DataRow("apply_batch", "{\"plan_path\":2}")]
    [DataRow("resume_batch", "{\"batch_id\":\"../path\"}")]
    [DataRow("resume_batch", "{\"batch_id\":1}")]
    [DataRow("batch_status", "{\"batch_id\":\"123\"}")]
    [DataRow("batch_detail", "{\"batch_id\":\"123\"}")]
    [DataRow("bulk_set", "{\"all_users\":true,\"settings\":{\"paging_limit\":50}}")]
    [DataRow("bulk_copy", "{\"all_users\":true,\"source_user\":\"x\"}")]
    [DataRow("apply_preset", "{\"all_users\":true,\"preset\":\"vi-VN\"}")]
    [DataRow("import", "{\"all_users\":true,\"file_path\":\"f.json\"}")]
    public async Task InvalidAdvancedPayloadNeverConnects(string action, string json)
    {
        using var p = Batch();
        Error(await p.Call(action, json));
        Assert.AreEqual(0, p.Connections);
    }

    [TestMethod]
    [DataRow("<fetch>")]
    [DataRow("<!DOCTYPE fetch><fetch><entity name='systemuser'/></fetch>")]
    [DataRow("<fetch aggregate='true'><entity name='systemuser'/></fetch>")]
    [DataRow("<fetch count='20'><entity name='systemuser'/></fetch>")]
    [DataRow("<fetch page='2'><entity name='systemuser'/></fetch>")]
    [DataRow("<fetch top='20'><entity name='systemuser'/></fetch>")]
    [DataRow("<fetch><entity name='contact'/></fetch>")]
    [DataRow("<fetch><entity name='systemuser'/><entity name='systemuser'/></fetch>")]
    [DataRow("<all-attributes/>")]
    [DataRow("<attribute name='internalemailaddress'/>")]
    [DataRow("<attribute name='systemuserid' alias='name'/>")]
    [DataRow("<order attribute='fullname'/>")]
    [DataRow("<filter/>")]
    [DataRow("<filter type='nand'/>")]
    [DataRow("<filter><condition attribute='xxx' operator='null'/></filter>")]
    [DataRow("<filter><condition attribute='fullname' operator='eq'/></filter>")]
    [DataRow("<filter><condition attribute='fullname' operator='null' value='1'/></filter>")]
    [DataRow("<filter><condition attribute='fullname' operator='in'><value>X</value></condition></filter>")]
    [DataRow("<filter><condition attribute='fullname' operator='eq' valueof='firstname'/></filter>")]
    [DataRow("<link-entity name='account' from='ownerid' to='systemuserid'/>")]
    [DataRow("<link-entity name='businessunit' from='name' to='name'/>")]
    [DataRow("<link-entity name='businessunit' from='businessunitid' to='businessunitid' link-type='outer'/>")]
    [DataRow("manyConditions")]
    [DataRow("manyLinks")]
    [DataRow("deep")]
    [DataRow("large")]
    public async Task FetchXmlRejectsUnsafeShape(string fragment)
    {
        using var p = Batch();
        var xml = fragment switch
        {
            "manyConditions" => "<filter>" + string.Concat(Enumerable.Repeat("<condition attribute='fullname' operator='null'/>", 51)) + "</filter>",
            "manyLinks" => string.Concat(Enumerable.Repeat("<link-entity name='businessunit' from='businessunitid' to='businessunitid'/>", 6)),
            "deep" => string.Concat(Enumerable.Repeat("<filter>", 18)) + "<condition attribute='fullname' operator='null'/>" + string.Concat(Enumerable.Repeat("</filter>", 18)),
            "large" => new string('x', 65537),
            _ => fragment
        };
        if (!xml.StartsWith("<fetch") && !xml.StartsWith("<!")) xml = $"<fetch><entity name='systemuser'>{xml}</entity></fetch>";
        Error(await p.Call("list_targets", Json(new { fetch_xml = xml })));
        Assert.AreEqual(0, p.Connections);
    }

    [TestMethod]
    [DataRow("direct", 2)]
    [DataRow("team", 2)]
    [DataRow("effective", 3)]
    public async Task RoleFamilyResolvesMembershipAndDeduplicates(string membership, int expected)
    {
        using var p = Batch();
        var root = Guid.NewGuid();
        var users = p.Rows.Keys.Select(Human).ToArray();
        p.ExtraQuery = q => q switch
        {
            QueryExpression { EntityName: "role" } => new EntityCollection([new Entity("role", root),
                new Entity("role", Guid.NewGuid()) { ["parentrootroleid"] = new EntityReference("role", root) }]),
            QueryExpression { EntityName: "systemuser", Distinct: true } query =>
                query.LinkEntities.Single().LinkToEntityName == "systemuserroles"
                    ? new EntityCollection([users[0], users[1]]) : new EntityCollection([users[1], users[2]]),
            _ => null
        };
        var result = Ok(await p.Call("list_targets", Json(new { role_name = "Sales", role_membership = membership })));
        Assert.AreEqual(expected, Count(result, "eligible"));
        Assert.AreEqual("role_family", result.GetProperty("roleScope").GetString());
        Assert.AreEqual(root, result.GetProperty("roleRoot").GetGuid());
        if (membership == "effective") Assert.IsTrue(result.GetProperty("items").EnumerateArray().Any(r => r.GetProperty("membership").GetString() == "direct+team"));
        Assert.IsFalse(result.ToString().Contains("example@test.invalid"));
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public async Task ExactRoleResolution(int count)
    {
        using var p = Batch();
        var root = Guid.NewGuid();
        p.ExtraQuery = q => q is QueryExpression { EntityName: "role" } ?
            new EntityCollection(Enumerable.Range(0, count).Select(i => new Entity("role", i == 0 ? root : Guid.NewGuid())).ToList()) : null;
        var result = await p.Call("list_targets", count == 1 ? Json(new { role_id = root }) : Json(new { role_name = "Sales" }));
        if (count == 1) Assert.AreEqual("exact", Ok(result).GetProperty("roleScope").GetString());
        else StringAssert.Contains(Error(result), count == 0 ? "role_not_found" : "ambiguous_role");
    }

    [TestMethod]
    public async Task AllUsersExclusionsIncludeDirectAndTeamAdmins()
    {
        using var p = Batch(11);
        var users = p.Rows.Keys.Append(p.Caller).Select(Human).ToArray();
        users[0]["isdisabled"] = true;
        users[1]["accessmode"] = new OptionSetValue(4);
        users[2]["applicationid"] = Guid.NewGuid();
        users[3]["isintegrationuser"] = true;
        users[4].Attributes.Remove("accessmode");
        users[5]["accessmode"] = new OptionSetValue(5);
        p.ExtraQuery = q => q switch
        {
            QueryExpression { Distinct: true } query when query.LinkEntities.Count > 0 =>
                new EntityCollection([users[query.LinkEntities.Single().LinkToEntityName == "teammembership" ? 6 : 7]]),
            QueryExpression { Distinct: true } => new EntityCollection(users.ToList()),
            _ => null
        };
        var result = Ok(await p.Call("list_targets", Json(new { all_users = true, exclude_self = true,
            exclude_user_ids = new[] { users[8].Id }, include_reason = true, include_excluded = true, include_identity = true })));
        Assert.AreEqual(2, Count(result, "eligible"));
        var reasons = Counts(result).GetProperty("reasons");
        Assert.AreEqual(2, reasons.GetProperty("administrator").GetInt32());
        Assert.AreEqual(2, reasons.GetProperty("unknown_account").GetInt32());
        StringAssert.Contains(result.ToString(), "example@test.invalid");
        Assert.AreEqual(6, Count(Ok(await p.Call("list_targets", Json(new { all_users = true, exclude_admins = false }))), "eligible"));
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(3)]
    public async Task FetchXmlProjectsUsersAndDetectsOrganizationScope(int selected)
    {
        using var p = Batch();
        p.ExtraQuery = q =>
        {
            if (q is not FetchExpression fetch || !fetch.Query.Contains("systemuser") || fetch.Query.Contains("systemuserroles")) return null;
            StringAssert.Contains(fetch.Query, "accessmode");
            StringAssert.Contains(fetch.Query, "systemuserid");
            return new EntityCollection(p.Rows.Keys.Take(selected).Select(Human).ToList());
        };
        var payload = Json(new { fetch_xml = Narrow, settings = new { paging_limit = 100 } });
        var result = await p.Call("bulk_set", payload);
        if (selected == 3) StringAssert.Contains(Error(result), "prepare_batch");
        else Assert.AreEqual(1, Count(Ok(result), "updated"));
        Assert.AreEqual(selected == 3 ? 0 : 1, p.Writes.Count);
    }

    [TestMethod]
    [DataRow("validate")]
    [DataRow("list_targets")]
    [DataRow("history")]
    [DataRow("bulk_compare")]
    [DataRow("prepare_batch")]
    [DataRow("apply_batch")]
    [DataRow("resume_batch")]
    [DataRow("batch_status")]
    [DataRow("batch_detail")]
    public async Task P4BulkRequiresDirectAdministrator(string action)
    {
        using var p = Batch();
        p.Admin = false;
        p.TeamOnlyAdmin = true;
        var json = action switch
        {
            "history" => "{}",
            "prepare_batch" => PlanPayload(p),
            "apply_batch" => Json(new { plan_path = "plan.json" }),
            "bulk_compare" => Json(new { targets = p.Rows.Keys, preset = "vi-VN" }),
            "list_targets" or "validate" => Json(new { all_users = true }),
            _ => Json(new { batch_id = new string('a', 64) })
        };
        Error(await p.Call(action, json));
        Assert.IsTrue(p.RoleChecks > 0);
        Assert.AreEqual(0, p.SettingsQueries);
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("self")]
    [DataRow("other")]
    public async Task ValidateSingleRespectsReportPermissions(string which)
    {
        using var p = new Probe();
        string? target = which == "self" ? null : p.Other.ToString();
        Ok(await p.Call("validate", "{}", target));
        var result = await p.Call("validate", Json(new { output_path = "audit.json" }), target);
        if (which == "other")
        {
            Error(result);
            Error(await p.Call("history", "{}", target));
            p.AssertUntouched();
        }
        else Assert.IsTrue(File.Exists(Ok(result).GetProperty("reportPath").GetString()));
    }

    [TestMethod]
    [DataRow("US001", "display")]
    [DataRow("US002", "timezone")]
    [DataRow("US003", "timezone")]
    [DataRow("US004", "regional")]
    [DataRow("US005", "language")]
    [DataRow("US006", "language")]
    [DataRow("US007", "regional")]
    [DataRow("US008", "regional")]
    [DataRow("US009", "number")]
    [DataRow("US010", "currency")]
    [DataRow("US011", "currency")]
    [DataRow("US012", "display")]
    [DataRow("US013", "calendar")]
    [DataRow("US014", "identity")]
    [DataRow("US015", "email")]
    [DataRow("US016", "effective")]
    [DataRow("US017", "regional")]
    [DataRow("US018", "regional")]
    public async Task ValidateRule(string id, string check)
    {
        using var p = new Probe();
        p.Missing = id == "US001";
        p.Values["timezonecode"] = id == "US002" ? 999 : 205;
        p.Values["localeid"] = id is "US017" or "US018" ? 1033 : -1;
        if (id == "US018")
        {
            p.Values["dateformatstring"] = "dd/MM/yyyy";
            p.Values["dateformatcode"] = 1;
        }
        p.Values["uilanguageid"] = 12345;
        p.Values["helplanguageid"] = 12345;
        p.Values["timeseparator"] = "-";
        p.Values["numberseparator"] = ".";
        p.Values["transactioncurrencyid"] = new EntityReference("transactioncurrency", Guid.NewGuid());
        p.Values["currencydecimalprecision"] = 5;
        p.Values["paginglimit"] = 999;
        p.Values["workdaystarttime"] = "19:00";
        p.Values["issendasallowed"] = true;
        p.Values.Remove("showweeknumber");
        var data = Ok(await p.Call("validate", Json(new { checks = new[] { check } })));
        Assert.IsTrue(data.GetProperty("findings").EnumerateArray().Any(f => f.GetProperty("rule").GetString() == id), data.ToString());
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("preset")]
    [DataRow("source")]
    [DataRow("settings")]
    public async Task ComparePagedWithUnknownAndOutput(string kind)
    {
        using var p = Batch();
        p.Source = new() { ["paginglimit"] = 100 };
        p.Rows.Values.First()["paginglimit"] = 100;
        p.Rows.Values.Last().Remove("paginglimit");
        var options = new JsonObject { ["all_users"] = true, ["output_path"] = "review.json", ["max_records"] = 1 };
        if (kind == "settings") options["settings"] = new JsonObject { ["paging_limit"] = 100 };
        else
        {
            options["setting_names"] = new JsonArray("paging_limit");
            if (kind == "preset")
            {
                Ok(await p.Call("save_preset", Json(new { preset = "sales", settings = new { paging_limit = 100 } })));
                options["preset"] = "sales";
            }
            else options["source_user"] = "abc@gmail.com";
        }
        var data = Ok(await p.Call("bulk_compare", options.ToJsonString()));
        foreach (var status in new[] { "compliant", "nonCompliant", "unknown" }) Assert.AreEqual(1, Count(data, status));
        Assert.AreEqual(50, Counts(data).GetProperty("compliancePercent").GetInt32());
        Assert.IsTrue(data.GetProperty("hasMore").GetBoolean());
        Assert.AreEqual(1, data.GetProperty("items").GetArrayLength());
        var file = JsonNode.Parse(File.ReadAllText(data.GetProperty("reportPath").GetString()!));
        Assert.AreEqual(2, file!["items"]!.AsArray().Count);
        Error(await p.Call("bulk_compare", options.ToJsonString()));
        options.Remove("output_path");
        options["only_differences"] = false;
        options["page"] = 3;
        Assert.AreEqual(1, Ok(await p.Call("bulk_compare", options.ToJsonString())).GetProperty("items").GetArrayLength());
        Assert.AreEqual(0, p.Writes.Count);
    }

    [TestMethod]
    [DataRow("prepare_batch")]
    [DataRow("validate")]
    [DataRow("bulk_compare")]
    public async Task DryRunSkipsReportsAndPlanFiles(string action)
    {
        using var p = Batch();
        p.DryRun = true;
        var json = action == "prepare_batch" ? PlanPayload(p) : action == "validate" ?
            Json(new { all_users = true, output_path = "report.json" }) :
            Json(new { all_users = true, settings = new { paging_limit = 100 }, output_path = "report.json" });
        Ok(await p.Call(action, json));
        p.AssertUntouched();
    }

    [TestMethod]
    [DataRow("decline")]
    [DataRow("revoke")]
    [DataRow("changed")]
    [DataRow("already_set")]
    [DataRow("readonly")]
    [DataRow("wrong_caller")]
    [DataRow("plan")]
    [DataRow("shard")]
    [DataRow("locked")]
    [DataRow("dry")]
    [DataRow("not_started")]
    [DataRow("wrong_path")]
    public async Task PlanSafety(string scenario)
    {
        using var p = Batch();
        var plan = Ok(await p.Call("prepare_batch", PlanPayload(p)));
        var path = plan.GetProperty("planPath").GetString()!;
        var shard = Path.Combine(Path.GetDirectoryName(path)!, "changes-0000.json");
        using var handle = scenario == "locked" ? File.OpenRead(path) : null;
        switch (scenario)
        {
            case "plan": File.WriteAllText(path, File.ReadAllText(path).Replace("bulk_set", "bulk_copy")); break;
            case "shard": File.WriteAllText(shard, File.ReadAllText(shard).Replace("100", "250")); break;
            case "wrong_caller": p.Impersonating = p.Other.ToString(); break;
            case "changed": p.DuringConfirmation = () => p.Rows.Values.First()["paginglimit"] = 250; break;
            case "already_set": foreach (var values in p.Rows.Values) values["paginglimit"] = 100; break;
            case "revoke": p.Revoke = true; break;
            case "decline": p.Decline = true; break;
            case "readonly": p.ReadOnly = true; break;
            case "dry": p.DryRun = true; break;
        }
        var result = scenario switch
        {
            "not_started" => await p.Call("resume_batch", BatchId(plan)),
            "wrong_path" => await p.Call("apply_batch", Json(new { plan_path = shard })),
            _ => await p.Call("apply_batch", Apply(plan))
        };
        if (scenario == "already_set") Assert.AreEqual(3, Count(Ok(result), "unchanged"));
        else if (scenario is "dry" or "decline") Ok(result);
        else Error(result);
        Assert.AreEqual(0, p.Writes.Count);
        if (scenario != "already_set") Assert.AreEqual(2, p.Backups.Length);
    }

    [TestMethod]
    [DataRow(5000)]
    [DataRow(5001)]
    public async Task LimitsAndBatchedReads(int n)
    {
        using var p = Batch(n);
        var json = Json(new { operation = "bulk_set", all_users = true, settings = new { paging_limit = 100 } });
        var result = await p.Call("prepare_batch", json);
        if (n == 5001)
        {
            StringAssert.Contains(Error(result), "5000");
            p.AssertUntouched();
            return;
        }
        var plan = Ok(result);
        Assert.AreEqual(50, p.SettingsQueries);
        Assert.AreEqual(50, plan.GetProperty("totalSegments").GetInt32());
        p.TypedCount = "100 sandbox";
        var rejected = await p.Call("apply_batch", Apply(plan));
        Assert.AreEqual(0, p.Writes.Count);
        Assert.AreEqual(5000, Count(Ok(await p.Call("batch_status", BatchId(plan))), "pending"));
        p.TypedCount += " " + plan.GetProperty("batchId").GetString();
        Assert.AreEqual(100, Count(Ok(await p.Call("apply_batch", Apply(plan))), "updated"));
        Assert.AreEqual(100, p.Writes.Count);
    }

    [TestMethod]
    [DataRow("team_id")]
    [DataRow("business_unit_id")]
    [DataRow("all_users")]
    public async Task MembershipRecheckedWithoutAddingNewTargets(string selector)
    {
        using var p = Batch();
        var json = new JsonObject { ["operation"] = "bulk_set", ["settings"] = new JsonObject { ["paging_limit"] = 100 } };
        if (selector == "all_users")
        {
            json[selector] = true;
            p.TypedCount = "3 sandbox";
        }
        else json[selector] = Guid.NewGuid().ToString();
        var plan = Ok(await p.Call("prepare_batch", json.ToJsonString()));
        p.AddUsers(1);
        var newUser = p.Rows.Keys.Last();
        var oldUser = p.Rows.Keys.First();
        p.DuringConfirmation = () => p.ExtraQuery = q => q is QueryExpression { Distinct: true } query && query.ColumnSet.Columns.Count > 1
            ? new EntityCollection(p.Rows.Keys.Skip(1).Select(Human).ToList()) : null;
        Error(await p.Call("apply_batch", Apply(plan)));
        Assert.AreEqual(0, p.Writes.Count);
        p.DuringConfirmation = null;
        p.ExtraQuery = null;
        Ok(await p.Call("apply_batch", Apply(plan)));
        Assert.AreEqual(3, p.Writes.Count);
        Assert.IsTrue(p.Writes.Any(w => w.Id == oldUser));
        Assert.IsFalse(p.Writes.Any(w => w.Id == newUser));
    }

    [TestMethod]
    [DataRow("apply_preset")]
    [DataRow("bulk_copy")]
    [DataRow("import")]
    public async Task PreparedValuesRemainFrozen(string operation)
    {
        using var p = Batch();
        p.Versioned = true;
        p.Source = new(p.Values) { ["transactioncurrencyid"] = new EntityReference("transactioncurrency", p.Vnd) };
        var payload = new JsonObject
        {
            ["operation"] = operation, ["targets"] = JsonSerializer.SerializeToNode(p.Rows.Keys),
            ["setting_names"] = new JsonArray("transaction_currency_id")
        };
        if (operation == "apply_preset") payload["preset"] = "vi-VN";
        if (operation == "bulk_copy") payload["source_user"] = "abc@gmail.com";
        if (operation == "import")
        {
            var export = Ok(await p.Call("export", Json(new { groups = new[] { "currency" } }), "abc@gmail.com"));
            payload["file_path"] = PathOf(export);
        }
        var plan = Ok(await p.Call("prepare_batch", payload.ToJsonString()));
        p.DenySource = true;
        if (operation == "import") File.WriteAllText(payload["file_path"]!.GetValue<string>(), "{}");
        var applied = Ok(await p.Call("apply_batch", Apply(plan)));
        Assert.AreEqual(3, Count(applied, "updated"));
        Assert.IsTrue(p.Rows.Values.All(v => ((EntityReference)v["transactioncurrencyid"]).Id == p.Vnd));
        Assert.AreEqual(3, Count(Ok(await p.Undo(Backup(applied))), "restored"));
        Assert.IsTrue(p.Rows.Values.All(v => ((EntityReference)v["transactioncurrencyid"]).Id == p.Usd));
    }

    [TestMethod]
    [DataRow("checksum")]
    [DataRow("journal")]
    [DataRow("conflict")]
    [DataRow("subset")]
    [DataRow("interruption")]
    public async Task PreparedUndoSafety(string scenario)
    {
        using var p = Batch();
        var plan = Ok(await p.Call("prepare_batch", PlanPayload(p)));
        var applied = Ok(await p.Call("apply_batch", Apply(plan)));
        var path = Backup(applied);
        if (scenario == "subset")
        {
            var undo = Ok(await p.Call("undo", Json(new { backup_path = path, targets = p.Rows.Keys.Take(1) })));
            Assert.AreEqual(1, Count(undo, "restored"));
            Assert.AreEqual("undo_pending", Status(undo));
            var detail = Ok(await p.Call("batch_detail", Json(new { batch_id = plan.GetProperty("batchId"), status_filter = "restored" })));
            Assert.AreEqual(1, detail.GetProperty("items").GetArrayLength());
            Assert.AreEqual(p.Rows.Keys.First(), detail.GetProperty("items")[0].GetProperty("userId").GetGuid());
        }
        else if (scenario == "interruption")
        {
            p.CancelAfterWrite = 4;
            Assert.IsTrue((await p.Undo(path)).IsError);
        }
        else
        {
            if (scenario == "conflict") p.Rows.Values.First()["paginglimit"] = 250;
            else File.AppendAllText(scenario == "journal" ? path : p.Backups.First(f => f.EndsWith("bulk_set.json")), "x");
            Error(await p.Undo(path));
            Assert.AreEqual(3, p.Writes.Count);
            return;
        }
        Assert.AreEqual(3, Count(Ok(await p.Undo(path)), "restored"));
        Assert.AreEqual(6, p.Writes.Count);
    }

    [TestMethod]
    public async Task ExpiredPlanRequiresPreparationAgain()
    {
        using var p = Batch();
        var plan = Ok(await p.Call("prepare_batch", PlanPayload(p)));
        var path = plan.GetProperty("planPath").GetString()!;
        var header = JsonNode.Parse(File.ReadAllText(path))!;
        header["created"] = DateTimeOffset.UtcNow.AddHours(-2);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(header, UserSettingsFiles.Json);
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
        var expired = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path))!, id);
        Directory.CreateDirectory(expired);
        var expiredPath = Path.Combine(expired, "plan.json");
        File.WriteAllBytes(expiredPath, bytes);
        File.Copy(Path.Combine(Path.GetDirectoryName(path)!, "changes-0000.json"), Path.Combine(expired, "changes-0000.json"));
        StringAssert.Contains(Error(await p.Call("apply_batch", Json(new { plan_path = expiredPath }))), "Expired");
        Assert.AreEqual("expired", Status(Ok(await p.Call("batch_status", Json(new { batch_id = id })))));
        Assert.AreEqual(0, p.Writes.Count);
    }
}
