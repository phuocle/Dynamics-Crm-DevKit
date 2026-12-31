using Microsoft.Xrm.Sdk.Messages;
using System.IO;
using System.Xml;
#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;


internal sealed partial class DialogWriter
{
    internal CallToolResult Update(Guid id, string version, JsonObject input, string name, string solution, bool publish, string root)
    {
        var spec = DialogCompiler.Parse(input);
        lock (Gate(spec.UniqueName))
        {
            if (Policy("update") is { } denied) return denied;
            try
            {
                var plan = new DialogPlan(connection, ct);
                DialogCompiler.Validate(spec);
                plan.Check(spec, name, solution, id, version);
                if (plan.Issues.Count > 0 || !Eligible(plan.Existing, id) || !Member(id, plan.Solution!.Id))
                    return Block("update", "Dialog preflight failed.", plan.Issues);
                var current = plan.Existing!;
                var draft = Single(id, true);
                if (!Eligible(draft, id) || string.IsNullOrWhiteSpace(version) || draft!.RowVersion != version ||
                   DialogRecords.Digest(draft) != DialogRecords.Digest(current))
                    return Block("update", "Draft protection, version or content mismatch.");
                var next = DialogCompiler.Replacement(current, spec, records);
                var target = Content(id, spec.UniqueName, name, spec.Description ?? current.GetAttributeValue<string>("description"),
                    next.ToString(SaveOptions.DisableFormatting));
                return WriteChange("update", current, target, plan.Solution, publish, root);
            }
            catch (OperationCanceledException) { throw; }
            catch (DialogException ex) { return Block("update", ex.Message, new[] { ex.Issue }); }
            catch (Exception) { return Block("update", "Could not verify lossless replacement, dependencies or backup."); }
        }
    }

    internal CallToolResult Undo(Guid id, string? version, string path, string? solution, bool publish, string root)
    {
        if (Policy("undo") is { } denied) return denied;
        try
        {
            if (LoadDeleteBackup(root, id, path) is { } deleted)
                return RestoreDeleted(id, deleted, path, publish);
            if (string.IsNullOrWhiteSpace(version)) return Block("undo", "Backup scope or postimage mismatch.");
            var data = Load(root, id, path);
            if (data == null || data.PostVersion != version || solution != null && solution != data.Solution) return Block("undo", "Backup scope or postimage mismatch.");
            lock (Gate(data.UniqueName))
            {
                var current = Single(id, true);
                var live = Single(id, false);
                if (!Eligible(current, id) || !Eligible(live, id) || current!.RowVersion != version ||
                    current.GetAttributeValue<string>("uniquename") != data.UniqueName || DialogRecords.Digest(current) != data.PostDigest ||
                    DialogRecords.Digest(live!) != (data.Published ? data.PostDigest : data.Digest) ||
                    (data.Published && live!.RowVersion != version) || !Member(id, data.SolutionId))
                    return Block("undo", "Dialog has changed or no longer belongs to this solution.");
                var prior = Content(id, data.UniqueName, data.Name, data.Description, data.FormXml);
                if (DialogRecords.Digest(prior) != data.Digest) return Block("undo", "Invalid preimage.");
                var spec = DialogCompiler.Lossless(prior, DialogXmlReader.Parse(data.FormXml), records);
                var plan = new DialogPlan(connection, ct);
                plan.Check(spec, data.Name, data.Solution, id, version, permittedDraft: data.Published ? null : data.PostDigest);
                if (plan.Issues.Count != 0 || plan.Solution?.Id != data.SolutionId)
                    return Block("undo", "Dependencies, solution or owner changed.", plan.Issues);
                var result = WriteChange("undo", current, prior, plan.Solution, publish, root);
                lock (VerifiedFiles) VerifiedFiles.Remove(path);
                return result;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (DialogException ex) { return Block("undo", ex.Message, new[] { ex.Issue }); }
        catch (Exception) { return Block("undo", "Backup or restore preconditions unavailable."); }
    }

    private CallToolResult RestoreDeleted(Guid id, DeleteSnapshot deleted, string path, bool publish)
    {
        var lockKey = string.IsNullOrWhiteSpace(deleted.UniqueName) ? id.ToString("D") : deleted.UniqueName;
        lock (Gate(lockKey))
        {
            if (Single(id, false) != null || Single(id, true) != null)
                return Block("undo", "Dialog already exists; cannot restore delete backup over an existing record.");
            var objectTypeCode = string.IsNullOrWhiteSpace(deleted.ObjectTypeCode) ? "none" : deleted.ObjectTypeCode;
            var restored = new Entity("systemform")
            {
                ["type"] = new OptionSetValue(DialogRecords.Type),
                ["name"] = deleted.Name,
                ["formxml"] = deleted.FormXml,
                ["objecttypecode"] = objectTypeCode,
                ["introducedversion"] = "1.0.0.0"
            };
            if (!string.IsNullOrWhiteSpace(deleted.UniqueName)) restored["uniquename"] = deleted.UniqueName;
            if (deleted.Description != null) restored["description"] = deleted.Description;
            ct.ThrowIfCancellationRequested();
            var newId = DataverseMutationExecutor.Create(connection.Context, orgService, restored);
            if (newId == Guid.Empty) return Block("undo", "Dataverse did not return an ID when restoring the deleted dialog.");

            var recordedSolutions = deleted.SolutionUniqueNames ?? [];
            var linkedSolutions = new List<string>();
            var solutionWarnings = new List<string>();
            foreach (var solUnique in recordedSolutions)
            {
                if (string.IsNullOrWhiteSpace(solUnique)) continue;
                ct.ThrowIfCancellationRequested();
                try
                {
                    var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                        connection.Context, orgService, newId, DialogRecords.Component, solUnique);
                    if (assoc.IsAddToSolution && string.IsNullOrEmpty(assoc.AddToSolutionWarning))
                        linkedSolutions.Add(solUnique);
                    else
                        solutionWarnings.Add($"{solUnique}: {assoc.AddToSolutionWarning ?? "failed to add component 60."}");
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    solutionWarnings.Add($"{solUnique}: {ex.Message}");
                }
            }

            bool isAddToSolution = recordedSolutions.Length > 0 && linkedSolutions.Count == recordedSolutions.Length && solutionWarnings.Count == 0;
            if (solutionWarnings.Count > 0)
            {
                lock (VerifiedFiles) VerifiedFiles.Remove(path);
                return McpToolResults.Partial("Restored deleted dialog, but re-adding to solution failed.", new
                {
                    action = "undo",
                    status = "restored_solution_failed",
                    formType = DialogRecords.Type,
                    originalFormId = id,
                    formId = newId,
                    name = deleted.Name,
                    uniqueName = deleted.UniqueName,
                    objectTypeCode,
                    backupPath = path,
                    published = false,
                    isAddToSolution,
                    linkedSolutions = linkedSolutions.ToArray(),
                    solutionWarnings = solutionWarnings.ToArray()
                });
            }

            bool published = false;
            string readback = "not_requested";
            Entity? verified = null;
            if (publish && !PublishHelper.IsPublishSuppressed)
            {
                var xml = new XElement("importexportxml", new XElement("dialogs", new XElement("dialog", newId.ToString("D"))));
                try
                {
                    DataverseMutationExecutor.Execute(connection.Context, orgService, new Microsoft.Crm.Sdk.Messages.PublishXmlRequest
                    {
                        ParameterXml = xml.ToString(SaveOptions.DisableFormatting)
                    });
                }
                catch (Exception)
                {
                    lock (VerifiedFiles) VerifiedFiles.Remove(path);
                    return McpToolResults.Partial("Restored deleted dialog, but publishing failed.", new
                    {
                        action = "undo",
                        status = "restored_publish_failed",
                        formType = DialogRecords.Type,
                        originalFormId = id,
                        formId = newId,
                        name = deleted.Name,
                        uniqueName = deleted.UniqueName,
                        objectTypeCode,
                        backupPath = path,
                        published = false,
                        isAddToSolution,
                        linkedSolutions = linkedSolutions.ToArray(),
                        solutionWarnings = solutionWarnings.ToArray()
                    });
                }

                readback = "mismatch";
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0 && ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(10 * attempt * MetadataOperationWaitHelper.WaitScalePercent)))
                        ct.ThrowIfCancellationRequested();
                    var candidate = Single(newId, false);
                    if (candidate == null || candidate.Id != newId || !DialogRecords.IsDialog(candidate)) continue;
                    verified = candidate;
                    readback = "published_match";
                    published = true;
                    break;
                }

                if (!published)
                {
                    lock (VerifiedFiles) VerifiedFiles.Remove(path);
                    return McpToolResults.Partial("Restored deleted dialog, but published readback did not match.", new
                    {
                        action = "undo",
                        status = "restored_readback_mismatch",
                        formType = DialogRecords.Type,
                        originalFormId = id,
                        formId = newId,
                        name = deleted.Name,
                        uniqueName = deleted.UniqueName,
                        objectTypeCode,
                        backupPath = path,
                        published = false,
                        readback,
                        isAddToSolution,
                        linkedSolutions = linkedSolutions.ToArray(),
                        solutionWarnings = solutionWarnings.ToArray()
                    });
                }
            }
            lock (VerifiedFiles) VerifiedFiles.Remove(path);
            return McpToolResults.Success("Restored deleted dialog from Envelope v2 backup.", new
            {
                action = "undo",
                status = published ? "restored" : "restored_unpublished",
                formType = DialogRecords.Type,
                originalFormId = id,
                formId = newId,
                name = deleted.Name,
                uniqueName = deleted.UniqueName,
                objectTypeCode,
                backupPath = path,
                published,
                readback,
                version = verified == null ? null : DialogRecords.Version(verified),
                digest = verified == null ? null : DialogRecords.Digest(verified),
                isAddToSolution,
                linkedSolutions = linkedSolutions.ToArray(),
                solutionWarnings = solutionWarnings.ToArray()
            });
        }
    }

    private static Entity Content(Guid id, string unique, string name, string? description, string xml) => new("systemform", id)
    {
        ["name"] = name,
        ["uniquename"] = unique,
        ["description"] = description!,
        ["formxml"] = xml
    };

    private CallToolResult WriteChange(string action, Entity current, Entity desired, Entity solution, bool publish, string root)
    {
        if (string.IsNullOrWhiteSpace(current.RowVersion)) return Block(action, "Missing row version.");
        var change = new Entity("systemform", current.Id) { RowVersion = current.RowVersion };
        foreach (var field in new[] { "name", "description", "formxml" })
        {
            var before = current.GetAttributeValue<string>(field);
            var after = desired.GetAttributeValue<string>(field);
            if (before == after) continue;
            if (field == "formxml" && DialogCompiler.Equivalent(DialogXmlReader.Parse(before), DialogXmlReader.Parse(after), false))
                desired[field] = before;
            else change[field] = after;
        }
        if (change.Attributes.Count == 0) return McpToolResults.Success("No changes.", new { action, status = "unchanged", formId = current.Id });
        var data = new Snapshot(connection.ConnectionInfo.ConnectedOrgUniqueName, connection.ConnectionInfo.EnvironmentId,
            solution.Id, solution.GetAttributeValue<string>("uniquename"), current.GetAttributeValue<string>("uniquename"),
            current.GetAttributeValue<string>("name"), current.GetAttributeValue<string>("description"),
            current.GetAttributeValue<string>("formxml"), current.RowVersion, DialogRecords.Digest(current), DialogRecords.Digest(desired));
        ct.ThrowIfCancellationRequested();
        var backup = Store(root, current.Id, data, action == "update" ? "pre_update" : "pre_undo");
        var receipt = new Receipt(action, desired, publish) { Id = current.Id, SolutionId = solution.Id, Linked = true, Method = "existing", BackupPath = backup };
        ct.ThrowIfCancellationRequested();
        try
        {
            DataverseMutationExecutor.Execute(connection.Context, orgService, new UpdateRequest
            {
                Target = change,
                ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches
            });
        }
        catch (Exception) { return receipt.Result(action + "_unknown", "Check row version and content before retrying.", true); }
        var state = action == "update" ? "updated" : "restored";
        var result = Finish(receipt, state);
        if (action != "update" || receipt.Readback is not ("published_match" or "draft_match") || receipt.Verified == null ||
            (publish && !PublishHelper.IsPublishSuppressed && receipt.Readback != "published_match")) return result;
        try
        {
            var verified = Single(current.Id, true);
            if (!Eligible(verified, current.Id) || string.IsNullOrWhiteSpace(verified!.RowVersion) || verified.RowVersion == current.RowVersion ||
                verified.RowVersion != receipt.Verified.RowVersion || DialogRecords.Digest(verified) != DialogRecords.Digest(receipt.Verified) ||
                !Member(current.Id, solution.Id)) return receipt.Result("updated_unverified", "No matching postimage for undo.", true);
            bool published = receipt.Readback == "published_match";
            receipt.BackupPath = Store(root, current.Id, data with
            {
                PostDigest = DialogRecords.Digest(verified),
                PostVersion = verified.RowVersion,
                Published = published
            }, "update");
            return receipt.Result(published ? state : state + "_unpublished", "Verified replacement. Undo is session-scoped.");
        }
        catch (Exception) { return receipt.Result("updated_unverified", "Cannot seal the undo receipt.", true); }
    }
}
