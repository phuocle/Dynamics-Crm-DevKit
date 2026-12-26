#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Schema;
using Microsoft.Xrm.Sdk;
using System.Linq;
using Microsoft.Xrm.Sdk.Messages;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper
{
    /// <summary>
    /// Fail-closed wrapper around <see cref="IOrganizationService"/> mutation calls.
    /// Every Create/Update/Delete/Associate/Disassociate and mutating
    /// <see cref="OrganizationRequest"/> must go through this executor so the
    /// mutation gateway cannot be bypassed by a caller that forgets the
    /// action-level <c>if (_options.DryRun)</c> preview.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The executor delegates to <see cref="McpExecutionContext.AssertMutationAllowed"/>
    /// before every SDK write. When the server is in dry-run mode the assertion
    /// throws <see cref="InvalidOperationException"/> and no Dataverse call is made.
    /// </para>
    /// <para>
    /// Read-only requests (Retrieve, RetrieveMultiple, RetrieveEntityRequest, etc.)
    /// must NOT go through this executor — they are allowed in dry-run mode.
    /// </para>
    /// </remarks>
    internal static class DataverseMutationExecutor
    {
        /// <summary>
        /// Create a record, asserting mutation is allowed first.
        /// </summary>
        internal static Guid Create(McpExecutionContext context, IOrganizationService service, Entity entity)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.AssertMutationAllowed($"Create {entity?.LogicalName ?? "(unknown)"}");
            return service.Create(entity);
        }

        /// <summary>
        /// Create a record asynchronously, asserting mutation is allowed first.
        /// </summary>
        internal static Task<Guid> CreateAsync(
            McpExecutionContext context,
            Microsoft.PowerPlatform.Dataverse.Client.IOrganizationServiceAsync2 service,
            Entity entity,
            CancellationToken cancellationToken)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.AssertMutationAllowed($"CreateAsync {entity?.LogicalName ?? "(unknown)"}");
            return service.CreateAsync(entity, cancellationToken);
        }

        /// <summary>
        /// Update a record, asserting mutation is allowed first.
        /// </summary>
        internal static void Update(McpExecutionContext context, IOrganizationService service, Entity entity)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.AssertMutationAllowed($"Update {entity?.LogicalName ?? "(unknown)"}");
            service.Update(entity);
        }

        /// <summary>
        /// Delete a record, asserting mutation is allowed first.
        /// </summary>
        internal static void Delete(McpExecutionContext context, IOrganizationService service, string entityName, Guid id)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.AssertMutationAllowed($"Delete {entityName} {id}");
            service.Delete(entityName, id);
        }

        /// <summary>
        /// Associate records, asserting mutation is allowed first.
        /// </summary>
        internal static void Associate(
            McpExecutionContext context,
            IOrganizationService service,
            string entityName,
            Guid entityId,
            Relationship relationship,
            EntityReferenceCollection relatedEntities)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.AssertMutationAllowed($"Associate {entityName} {entityId}");
            service.Associate(entityName, entityId, relationship, relatedEntities);
        }

        /// <summary>
        /// Disassociate records, asserting mutation is allowed first.
        /// </summary>
        internal static void Disassociate(
            McpExecutionContext context,
            IOrganizationService service,
            string entityName,
            Guid entityId,
            Relationship relationship,
            EntityReferenceCollection relatedEntities)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.AssertMutationAllowed($"Disassociate {entityName} {entityId}");
            service.Disassociate(entityName, entityId, relationship, relatedEntities);
        }

        /// <summary>
        /// Execute a mutating <see cref="OrganizationRequest"/>, asserting mutation
        /// is allowed first. Use <see cref="ExecuteReadOnly"/> for read requests.
        /// </summary>
        internal static OrganizationResponse Execute(
            McpExecutionContext context,
            IOrganizationService service,
            OrganizationRequest request)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.AssertMutationAllowed($"Execute {request?.RequestName ?? "(unknown)"}");
            ArgumentNullException.ThrowIfNull(request);
            GuardTableRequests(service, request);
            return service.Execute(request);
        }

        /// <summary>
        /// Execute a mutating <see cref="OrganizationRequest"/> asynchronously,
        /// asserting mutation is allowed first. Use for requests that carry
        /// optional parameters (e.g. <c>BypassBusinessLogicExecution</c>) which
        /// only work via <c>Execute(CreateRequest/UpdateRequest)</c>, not the
        /// convenience <c>Create</c>/<c>Update</c> overloads.
        /// </summary>
        internal static async Task<OrganizationResponse> ExecuteAsync(
            McpExecutionContext context,
            Microsoft.PowerPlatform.Dataverse.Client.IOrganizationServiceAsync2 service,
            OrganizationRequest request,
            CancellationToken cancellationToken)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            context.AssertMutationAllowed($"ExecuteAsync {request?.RequestName ?? "(unknown)"}");
            ArgumentNullException.ThrowIfNull(request);
            GuardTableRequests(service, request);
            return await service.ExecuteAsync(request, cancellationToken).ConfigureAwait(false);
        }

        private static void GuardTableRequests(IOrganizationService orgService, OrganizationRequest request)
        {
            // Never let a late-bound or batched SDK message avoid the typed checks.
            if (request.Parameters.TryGetValue("Requests", out var children) && children is OrganizationRequestCollection batch)
                foreach (var child in batch) GuardTableRequests(orgService, child);

            var untyped = request.RequestName?.ToUpperInvariant() switch
            {
                "CREATEENTITY" => request is not CreateEntityRequest,
                "UPDATEENTITY" => request is not UpdateEntityRequest,
                "PUBLISHXML" => request is not Microsoft.Crm.Sdk.Messages.PublishXmlRequest,
                "PUBLISHALLXML" => request is not Microsoft.Crm.Sdk.Messages.PublishAllXmlRequest,
                "PUBLISHALLXMLASYNC" => request is not Microsoft.Crm.Sdk.Messages.PublishAllXmlAsyncRequest,
                "IMPORTSOLUTION" or "IMPORTSOLUTIONASYNC" => true,
                _ => false
            };
            if (untyped)
                throw new InvalidOperationException("Use the dedicated table, publish or solution import operation.");
            TablePublishGuard.Validate(orgService, request);
            if (request is UpdateEntityRequest or CreateEntityRequest && TableFlags(request).Length > 0)
                throw new InvalidOperationException("Irreversible table settings require explicit MCP Elicitation.");
        }

        private static string[] TableFlags(OrganizationRequest request)
        {
            var entity = request switch
            {
                CreateEntityRequest create => create.Entity,
                UpdateEntityRequest update => update.Entity,
                _ => throw new InvalidOperationException("Expected a table change.")
            };
            var keys = TableCapabilitiesOperation.Enabled(entity).ToHashSet();
            if (entity.IsActivity == true) keys.UnionWith(TableCapabilitiesOperation.ActivityKeys);
            if (request.Parameters.TryGetValue("HasNotes", out var notes) && notes is true) keys.Add("has_notes");
            if (request.Parameters.TryGetValue("HasActivities", out var activities) && activities is true) keys.Add("has_activities");
            if (request.Parameters.TryGetValue("HasFeedback", out var feedback) && feedback is true) keys.Add("has_feedback");
            return keys.ToArray();
        }

        internal static OrganizationResponse ExecuteApprovedTableChange(McpExecutionContext context, IOrganizationService orgService,
            OrganizationRequest request, TableCapabilitiesOperation.Approval approval)
        {
            approval.Verify(orgService, request, TableFlags(request));
            context.AssertMutationAllowed($"Execute {request.RequestName}");
            return orgService.Execute(request);
        }

        /// <summary>
        /// Dedicated gateway for importing a minimal Unmanaged Solution ZIP (CanvasApp, PCF, CustomConnector)
        /// generated by <c>MiniSolutionZipBuilder</c>. Enforces unmanaged-only import settings and respects
        /// dry-run / mutation protection.
        /// </summary>
        internal static OrganizationResponse ExecuteApprovedMiniSolutionImport(
            McpExecutionContext context,
            IOrganizationService orgService,
            Microsoft.Crm.Sdk.Messages.ImportSolutionRequest request,
            SolutionPackaging.MiniSolutionImportApproval approval,
            string? expectedTargetSolutionUniqueName = null)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            ArgumentNullException.ThrowIfNull(orgService);
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(approval);
            if (request.ConvertToManaged || request.HoldingSolution)
                throw new InvalidOperationException("Mini solution import only supports unmanaged non-holding solutions.");
            approval.VerifyMatches(request.CustomizationFile, expectedTargetSolutionUniqueName);
            context.AssertMutationAllowed("Execute ImportSolution");
            return orgService.Execute(request);
        }

        /// <summary>
        /// Execute a read-only <see cref="OrganizationRequest"/>. This is allowed in
        /// dry-run mode because it does not change Dataverse state. Only use this for
        /// requests that are genuinely read-only (Retrieve, RetrieveMultiple,
        /// RetrieveEntityRequest, RetrieveRelationshipRequest, WhoAmIRequest, etc.).
        /// </summary>
        internal static OrganizationResponse ExecuteReadOnly(
            IOrganizationService service,
            OrganizationRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            // Do not trust the helper name or RequestName. Keep an explicit
            // type allow-list so a new caller cannot accidentally route a
            // mutating request around the gateway.
            if (request is not RetrieveRequest &&
                request is not RetrieveMultipleRequest &&
                request is not RetrieveEntityRequest &&
                request is not RetrieveAttributeRequest &&
                request is not RetrieveRelationshipRequest &&
                request is not RetrieveAllEntitiesRequest &&
                request is not RetrieveAllOptionSetsRequest &&
                request is not RetrieveOptionSetRequest &&
                request is not Microsoft.Crm.Sdk.Messages.FetchXmlToQueryExpressionRequest &&
                request is not Microsoft.Crm.Sdk.Messages.RetrieveTotalRecordCountRequest &&
                request is not Microsoft.Crm.Sdk.Messages.WhoAmIRequest &&
                request is not Microsoft.Crm.Sdk.Messages.InitializeFileBlocksDownloadRequest &&
                request is not Microsoft.Crm.Sdk.Messages.DownloadBlockRequest &&
                !(request.GetType() == typeof(OrganizationRequest) &&
                  string.Equals(request.RequestName, "ValidateRetentionConfig", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"Request type '{request.GetType().Name}' is not allow-listed as read-only.");
            }

            if (service == null) throw new ArgumentNullException(nameof(service));

            return service.Execute(request);
        }
    }
}
