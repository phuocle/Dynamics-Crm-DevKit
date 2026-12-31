#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using System;
using System.Linq;
using System.Threading;
using System.Xml.Linq;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Dialog;

internal static class DialogCopy
{
    internal static CallToolResult Run(
        ConnectionBundle connection,
        Guid sourceId,
        string newName,
        string? description,
        string? solutionName,
        bool publish,
        CancellationToken ct)
    {
        var orgService = connection.OrgService;
        var records = new DialogRecords(connection, ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            var trimmedName = newName.Trim();
            if (string.IsNullOrWhiteSpace(trimmedName))
                return McpToolResults.Error("Destination dialog name must be non-empty.", DialogOperations.Guide);

            var sourceRows = records.FindByIdRaw(sourceId, draft: false);
            var source = !sourceRows.MoreRecords && sourceRows.Entities.Count == 1 ? sourceRows.Entities[0] : null;
            if (source == null || source.Id != sourceId)
                return McpToolResults.Error($"No dialog found with ID '{sourceId:D}'.", DialogOperations.Guide,
                    new { action = "copy", status = "not_found", formType = DialogRecords.Type, sourceFormId = sourceId });

            var actualType = source.GetAttributeValue<OptionSetValue>("type")?.Value ?? -1;
            if (!DialogRecords.IsDialog(source))
                return McpToolResults.Error(
                    $"Form '{sourceId:D}' (type {actualType}) is not a dialog (type 8). Dialog copy only supports type 8.",
                    DialogOperations.Guide,
                    new { action = "copy", status = "blocked_form_type", formType = actualType, sourceFormId = sourceId, executed = false });

            var sourceName = source.GetAttributeValue<string>("name") ?? sourceId.ToString("D");
            var sourceObjectTypeCode = source.GetAttributeValue<string>("objecttypecode") ?? "none";
            var sourceXmlText = source.GetAttributeValue<string>("formxml");
            if (string.IsNullOrWhiteSpace(sourceXmlText))
                return McpToolResults.Error($"Source dialog '{sourceId:D}' has no FormXML to copy.", DialogOperations.Guide,
                    new { action = "copy", status = "blocked_empty_xml", formType = DialogRecords.Type, sourceFormId = sourceId, executed = false });

            XElement sourceXml;
            try
            {
                sourceXml = DialogXmlReader.Parse(sourceXmlText);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error($"Source dialog '{sourceId:D}' FormXML could not be parsed: {ex.Message}", DialogOperations.Guide,
                    new { action = "copy", status = "blocked_invalid_xml", formType = DialogRecords.Type, sourceFormId = sourceId, executed = false });
            }

            Entity? targetSolution = null;
            if (!string.IsNullOrWhiteSpace(solutionName))
            {
                targetSolution = records.Solution(solutionName.Trim());
                if (targetSolution?.GetAttributeValue<bool?>("ismanaged") != false || targetSolution.Id == Guid.Empty ||
                    string.IsNullOrWhiteSpace(targetSolution.GetAttributeValue<string>("uniquename")))
                    return McpToolResults.Error($"Solution '{solutionName.Trim()}' was not found, is ambiguous, or is managed.", DialogOperations.Guide,
                        new { action = "copy", status = "blocked_solution", formType = DialogRecords.Type, sourceFormId = sourceId, executed = false });
            }

            if (connection.Options.DryRun || connection.Context.MutationsBlocked)
                return McpToolResults.DryRun(
                    $"Would copy dialog '{sourceName}' ({sourceId:D}) to '{trimmedName}' using CopySystemFormRequest.",
                    new
                    {
                        action = "copy",
                        status = "not_executed",
                        formType = DialogRecords.Type,
                        sourceFormId = sourceId,
                        sourceName,
                        newName = trimmedName,
                        objectTypeCode = sourceObjectTypeCode,
                        solutionName = targetSolution?.GetAttributeValue<string>("uniquename")
                    });

            if (RoleGateHelper.EnsureSystemAdministrator(orgService) != null)
                return McpToolResults.Blocked("Administrator role required.",
                    details: new { action = "copy", status = "blocked", formType = DialogRecords.Type, sourceFormId = sourceId });

            var targetEntity = new Entity("systemform")
            {
                ["name"] = trimmedName
            };
            if (description != null)
                targetEntity["description"] = description;

            var copyRequest = new CopySystemFormRequest
            {
                SourceId = sourceId,
                Target = targetEntity
            };

            // Only copy if Dataverse accepts CopySystemFormRequest; NEVER fall back to manual CreateRequest.
            OrganizationResponse copyResponse;
            try
            {
                ct.ThrowIfCancellationRequested();
                copyResponse = DataverseMutationExecutor.Execute(connection.Context, orgService, copyRequest);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return McpToolResults.Error(
                    $"CopySystemFormRequest was rejected or is unsupported for dialog '{sourceId:D}': {ex.Message}",
                    DialogOperations.Guide,
                    new
                    {
                        action = "copy",
                        status = "copy_unsupported",
                        formType = DialogRecords.Type,
                        sourceFormId = sourceId,
                        sourceName,
                        newName = trimmedName,
                        executed = false
                    });
            }

            var copiedId = copyResponse is CopySystemFormResponse typed
                ? typed.Id
                : copyResponse.Results.TryGetValue("Id", out var rawId) && rawId is Guid guid ? guid : Guid.Empty;
            if (copiedId == Guid.Empty || copiedId == sourceId)
                return McpToolResults.Error(
                    $"CopySystemFormRequest did not return a distinct new form ID for dialog '{sourceId:D}'.",
                    DialogOperations.Guide,
                    new
                    {
                        action = "copy",
                        status = "copy_failed",
                        formType = DialogRecords.Type,
                        sourceFormId = sourceId,
                        formId = copiedId,
                        executed = false
                    });

            var addedToSolution = false;
            string? solutionWarning = null;
            if (targetSolution != null)
            {
                var targetSolutionUnique = targetSolution.GetAttributeValue<string>("uniquename");
                var assoc = SolutionComponentCreateHelper.AddExistingComponent(
                    connection.Context, orgService, copiedId, DialogRecords.Component, targetSolutionUnique);
                addedToSolution = assoc.IsAddToSolution;
                solutionWarning = assoc.AddToSolutionWarning;
                if (!addedToSolution || !string.IsNullOrEmpty(solutionWarning))
                    return McpToolResults.Partial(
                        $"Copied dialog '{sourceName}' ({sourceId:D}) to '{trimmedName}' ({copiedId:D}), but adding to solution '{targetSolutionUnique}' failed.",
                        new
                        {
                            action = "copy",
                            status = "copied_solution_failed",
                            formType = DialogRecords.Type,
                            sourceFormId = sourceId,
                            sourceName,
                            formId = copiedId,
                            name = trimmedName,
                            published = false,
                            isAddToSolution = addedToSolution,
                            solutionWarning
                        });
            }

            // Read back target record (prefer unpublished draft, fallback to published).
            var copied = ReadSingle(records, copiedId, draft: true) ?? ReadSingle(records, copiedId, draft: false);
            if (copied == null || copied.Id != copiedId || copied.Id == sourceId || !DialogRecords.IsDialog(copied))
                return McpToolResults.Partial(
                    $"CopySystemFormRequest returned '{copiedId:D}', but the copied dialog could not be verified.",
                    new
                    {
                        action = "copy",
                        status = "copied_readback_failed",
                        formType = DialogRecords.Type,
                        sourceFormId = sourceId,
                        sourceName,
                        formId = copiedId,
                        name = trimmedName,
                        isAddToSolution = addedToSolution,
                        solutionWarning
                    });

            var copiedXmlText = copied.GetAttributeValue<string>("formxml") ?? "";
            XElement? copiedXml = null;
            (string Path, string Message)? diff = null;
            var xmlEquivalent = false;
            try
            {
                copiedXml = DialogXmlReader.Parse(copiedXmlText);
                diff = DialogCompiler.FindFirstDiff(copiedXml, sourceXml, ignoreIds: true);
                xmlEquivalent = diff == null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                diff = ("/form", $"Copied FormXML could not be parsed: {ex.Message}");
            }

            var preserved = copiedXml != null ? SummarizeXml(copiedXml) : null;
            var copiedName = copied.GetAttributeValue<string>("name") ?? trimmedName;
            var copiedUniqueName = copied.GetAttributeValue<string>("uniquename");
            var copiedBinding = copied.GetAttributeValue<string>("objecttypecode") ?? "none";
            var copiedActivationState = copied.GetAttributeValue<OptionSetValue>("formactivationstate")?.Value;
            var copiedIsManaged = copied.GetAttributeValue<bool?>("ismanaged");
            var copiedVersion = DialogRecords.Version(copied);
            var copiedDigest = DialogRecords.Digest(copied);

            if (!xmlEquivalent)
                return McpToolResults.Partial(
                    $"Copied dialog '{sourceName}' ({sourceId:D}) to '{copiedName}' ({copiedId:D}), but XML verification detected differences.",
                    new
                    {
                        action = "copy",
                        status = "copied_xml_mismatch",
                        formType = DialogRecords.Type,
                        sourceFormId = sourceId,
                        sourceName,
                        formId = copiedId,
                        name = copiedName,
                        uniqueName = copiedUniqueName,
                        objectTypeCode = copiedBinding,
                        activationState = copiedActivationState,
                        isManaged = copiedIsManaged,
                        version = copiedVersion,
                        digest = copiedDigest,
                        xmlEquivalent = false,
                        diff = diff == null ? null : new { path = diff.Value.Path, message = diff.Value.Message },
                        preserved,
                        published = false,
                        isAddToSolution = addedToSolution,
                        solutionWarning
                    });

            var published = false;
            var readback = "draft_match";
            if (publish && !PublishHelper.IsPublishSuppressed)
            {
                var xml = new XElement("importexportxml", new XElement("dialogs", new XElement("dialog", copiedId.ToString("D"))));
                try
                {
                    ct.ThrowIfCancellationRequested();
                    DataverseMutationExecutor.Execute(connection.Context, orgService, new PublishXmlRequest
                    {
                        ParameterXml = xml.ToString(SaveOptions.DisableFormatting)
                    });
                }
                catch (Exception)
                {
                    return McpToolResults.Partial(
                        $"Copied dialog '{sourceName}' ({sourceId:D}) to '{copiedName}' ({copiedId:D}), but publishing failed.",
                        new
                        {
                            action = "copy",
                            status = "copied_publish_failed",
                            formType = DialogRecords.Type,
                            sourceFormId = sourceId,
                            sourceName,
                            formId = copiedId,
                            name = copiedName,
                            uniqueName = copiedUniqueName,
                            objectTypeCode = copiedBinding,
                            activationState = copiedActivationState,
                            isManaged = copiedIsManaged,
                            version = copiedVersion,
                            digest = copiedDigest,
                            xmlEquivalent = true,
                            preserved,
                            published = false,
                            isAddToSolution = addedToSolution,
                            solutionWarning
                        });
                }

                Entity? publishedRow = null;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    if (attempt > 0 && ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(10 * attempt * MetadataOperationWaitHelper.WaitScalePercent)))
                        ct.ThrowIfCancellationRequested();
                    var candidate = ReadSingle(records, copiedId, draft: false);
                    if (candidate == null || candidate.Id != copiedId || !DialogRecords.IsDialog(candidate)) continue;
                    publishedRow = candidate;
                    break;
                }

                if (publishedRow == null)
                    return McpToolResults.Partial(
                        $"Copied dialog '{sourceName}' ({sourceId:D}) to '{copiedName}' ({copiedId:D}), but published readback did not match.",
                        new
                        {
                            action = "copy",
                            status = "copied_readback_mismatch",
                            formType = DialogRecords.Type,
                            sourceFormId = sourceId,
                            sourceName,
                            formId = copiedId,
                            name = copiedName,
                            uniqueName = copiedUniqueName,
                            objectTypeCode = copiedBinding,
                            activationState = copiedActivationState,
                            isManaged = copiedIsManaged,
                            version = copiedVersion,
                            digest = copiedDigest,
                            xmlEquivalent = true,
                            preserved,
                            published = false,
                            readback = "mismatch",
                            isAddToSolution = addedToSolution,
                            solutionWarning
                        });

                published = true;
                readback = "published_match";
                copiedVersion = DialogRecords.Version(publishedRow);
                copiedDigest = DialogRecords.Digest(publishedRow);
            }

            var status = published ? "copied" : "copied_unpublished";
            return McpToolResults.Success(
                $"Copied dialog '{sourceName}' ({sourceId:D}) to '{copiedName}' ({copiedId:D}){(published ? " and published" : " (publish skipped)")}.",
                new
                {
                    action = "copy",
                    status,
                    formType = DialogRecords.Type,
                    sourceFormId = sourceId,
                    sourceName,
                    formId = copiedId,
                    name = copiedName,
                    uniqueName = copiedUniqueName,
                    objectTypeCode = copiedBinding,
                    activationState = copiedActivationState,
                    isManaged = copiedIsManaged,
                    version = copiedVersion,
                    digest = copiedDigest,
                    xmlEquivalent = true,
                    preserved,
                    published,
                    readback,
                    isAddToSolution = addedToSolution,
                    solutionWarning
                });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return McpToolResults.ThrowExceptionFriendly(ex);
        }
    }

    private static Entity? ReadSingle(DialogRecords records, Guid id, bool draft)
    {
        try
        {
            var found = records.FindByIdRaw(id, draft);
            return !found.MoreRecords && found.Entities.Count == 1 ? found.Entities[0] : null;
        }
        catch (Exception) when (draft)
        {
            return null;
        }
    }

    private static object SummarizeXml(XElement form)
    {
        var footerButtons = form.Descendants()
            .Where(e => e.Name.LocalName is "footer" or "tabfooter")
            .SelectMany(f => f.Descendants("control"))
            .Count();
        var parameters = form.Descendants("querystringparameter").Count();
        var events = form.Descendants("Handler").Count();
        var tabs = form.Descendants("tab").Count();
        var pcfControls = form.Descendants("customControl").Count();
        return new { footerButtons, parameters, events, tabs, pcfControls };
    }
}
