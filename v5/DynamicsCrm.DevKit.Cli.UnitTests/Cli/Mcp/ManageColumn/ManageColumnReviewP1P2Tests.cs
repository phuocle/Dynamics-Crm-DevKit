using DynamicsCrm.DevKit.Cli.Mcp;
using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Routing;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;
using DynamicsCrm.DevKit.Shared.Services;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Metadata;
using Microsoft.Xrm.Sdk.Query;
using ModelContextProtocol.Protocol;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageColumn;

[TestClass]
public sealed class ManageColumnReviewP1P2Tests
{
    private sealed class StubWebApi : IWebApiExecutor
    {
        public HttpResponseMessage ExecuteWebRequest(HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null,
            CancellationToken cancellationToken = default)
            => new(HttpStatusCode.NoContent) { Content = new StringContent("{}") };

        public Task<HttpResponseMessage> ExecuteWebRequestAsync(HttpMethod method, string queryString, string body,
            Dictionary<string, List<string>> customHeaders, string? contentType = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(ExecuteWebRequest(method, queryString, body, customHeaders, contentType, cancellationToken));

        public string CurrentAccessToken => "stub-token";
    }

    private sealed class RecordingOrgService : IOrganizationService
    {
        public readonly List<EntityMetadata> Entities = new();
        public readonly List<OptionSetMetadataBase> GlobalOptionSets = new();
        public readonly List<OrganizationRequest> Requests = new();
        public readonly List<AttributeMetadata> Created = new();
        public readonly List<AttributeMetadata> Updated = new();
        public readonly List<string> ExecutionOrder = new();

        public bool ThrowOnRetrieveCreatedTimeout;
        public bool ReturnEmptyFormulaOnReadBack;
        public bool IgnorePrimaryImageOnCreate;
        public bool AutoPromoteFirstImageOnCreate;
        public bool ThrowOnPromotePrimaryImage;

        public Guid Create(Entity entity) => Guid.NewGuid();
        public void Update(Entity entity) { }
        public void Delete(string entityName, Guid id) { }
        public void Associate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }
        public void Disassociate(string entityName, Guid entityId, Relationship relationship, EntityReferenceCollection relatedEntities) { }

        public Entity Retrieve(string entityName, Guid id, ColumnSet columnSet)
        {
            if (entityName == "publisher")
                return new Entity("publisher", id)
                {
                    ["customizationprefix"] = "dev",
                    ["customizationoptionvalueprefix"] = 25000
                };
            return new Entity(entityName, id);
        }

        public EntityCollection RetrieveMultiple(QueryBase query)
        {
            if (query is QueryExpression qe)
            {
                if (qe.EntityName == "organization")
                    return new EntityCollection(new List<Entity> { new("organization", Guid.NewGuid()) { ["languagecode"] = 1033 } });
                if (qe.EntityName == "solution")
                    return new EntityCollection(new List<Entity>
                    {
                        new("solution", Guid.NewGuid())
                        {
                            ["uniquename"] = "DevKit",
                            ["friendlyname"] = "DevKit Solution",
                            ["ismanaged"] = false,
                            ["publisherid"] = new EntityReference("publisher", Guid.NewGuid())
                        }
                    });
            }
            return new EntityCollection();
        }

        public OrganizationResponse Execute(OrganizationRequest request)
        {
            Requests.Add(request);

            if (request is RetrieveAllEntitiesRequest)
            {
                var resp = new RetrieveAllEntitiesResponse();
                resp.Results["EntityMetadata"] = Entities.ToArray();
                return resp;
            }

            if (request is RetrieveEntityRequest reReq)
            {
                var em = Entities.First(e => string.Equals(e.LogicalName, reReq.LogicalName, StringComparison.OrdinalIgnoreCase));
                var resp = new RetrieveEntityResponse();
                resp.Results["EntityMetadata"] = em;
                return resp;
            }

            if (request is RetrieveAllOptionSetsRequest)
            {
                var resp = new RetrieveAllOptionSetsResponse();
                resp.Results["OptionSetMetadata"] = GlobalOptionSets.ToArray();
                return resp;
            }

            if (request is CreateAttributeRequest caReq)
            {
                ExecutionOrder.Add("CreateAttribute");
                var id = Guid.NewGuid();
                caReq.Attribute.MetadataId = id;
                Created.Add(caReq.Attribute);
                var resp = new CreateAttributeResponse();
                resp.Results["AttributeId"] = id;
                return resp;
            }

            if (request is RetrieveAttributeRequest raReq)
            {
                if (raReq.MetadataId != Guid.Empty)
                {
                    if (ThrowOnRetrieveCreatedTimeout)
                        throw new TimeoutException("Dataverse retrieve timed out.");
                    var created = Created.FirstOrDefault(a => a.MetadataId == raReq.MetadataId);
                    if (created != null)
                    {
                        if (ReturnEmptyFormulaOnReadBack)
                        {
                            var copy = new DecimalAttributeMetadata
                            {
                                LogicalName = created.LogicalName,
                                MetadataId = created.MetadataId,
                                SourceType = created.SourceType,
                                FormulaDefinition = ""
                            };
                            var rEmpty = new RetrieveAttributeResponse();
                            rEmpty.Results["AttributeMetadata"] = copy;
                            return rEmpty;
                        }
                        if (IgnorePrimaryImageOnCreate && created is ImageAttributeMetadata img)
                        {
                            var copy = new ImageAttributeMetadata
                            {
                                LogicalName = img.LogicalName,
                                SchemaName = img.SchemaName,
                                MetadataId = img.MetadataId,
                                IsPrimaryImage = false,
                                MaxSizeInKB = img.MaxSizeInKB,
                                CanStoreFullImage = img.CanStoreFullImage
                            };
                            var rImg = new RetrieveAttributeResponse();
                            rImg.Results["AttributeMetadata"] = copy;
                            return rImg;
                        }
                        if (AutoPromoteFirstImageOnCreate && created is ImageAttributeMetadata firstImg)
                        {
                            var copy = new ImageAttributeMetadata
                            {
                                LogicalName = firstImg.LogicalName,
                                SchemaName = firstImg.SchemaName,
                                MetadataId = firstImg.MetadataId,
                                IsPrimaryImage = true,
                                MaxSizeInKB = firstImg.MaxSizeInKB,
                                CanStoreFullImage = firstImg.CanStoreFullImage
                            };
                            var rImg = new RetrieveAttributeResponse();
                            rImg.Results["AttributeMetadata"] = copy;
                            return rImg;
                        }
                        var rFound = new RetrieveAttributeResponse();
                        rFound.Results["AttributeMetadata"] = created;
                        return rFound;
                    }
                }
                var em = Entities.FirstOrDefault(e => string.Equals(e.LogicalName, raReq.EntityLogicalName, StringComparison.OrdinalIgnoreCase));
                var existing = em?.Attributes?.FirstOrDefault(a => string.Equals(a.LogicalName, raReq.LogicalName, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    var resp = new RetrieveAttributeResponse();
                    resp.Results["AttributeMetadata"] = existing;
                    return resp;
                }
                throw new InvalidOperationException($"Attribute '{raReq.LogicalName}' not found.");
            }

            if (request is UpdateAttributeRequest uaReq)
            {
                ExecutionOrder.Add("UpdateAttribute");
                if (ThrowOnPromotePrimaryImage && uaReq.Attribute is ImageAttributeMetadata { IsPrimaryImage: true })
                    throw new InvalidOperationException("Primary image promotion failed.");
                Updated.Add(uaReq.Attribute);
                return new UpdateAttributeResponse();
            }

            if (request is InsertOptionValueRequest iovReq)
            {
                ExecutionOrder.Add("InsertOptionValue");
                var resp = new InsertOptionValueResponse();
                resp.Results["NewOptionValue"] = iovReq.Value ?? 250000000;
                return resp;
            }

            if (request is UpdateOptionValueRequest)
            {
                ExecutionOrder.Add("UpdateOptionValue");
                return new UpdateOptionValueResponse();
            }

            if (request is PublishXmlRequest)
                throw new InvalidOperationException("skip publish wait in unit tests");

            return new OrganizationResponse();
        }
    }

    private sealed class StubConnectionInfo : IMcpConnectionInfo
    {
        public Uri ConnectedOrgUri => new("https://review-p1p2.example.invalid");
        public string ConnectedOrgFriendlyName => "ReviewP1P2";
        public string ConnectedOrgUniqueName => "reviewp1p2";
        public Version ConnectedOrgVersion => new(9, 2);
        public Guid TenantId => Guid.Empty;
        public string EnvironmentId => "review-p1p2-env";
    }

    private sealed class FakeResolver(IOrganizationService svc, bool dryRun = false) : IMcpConnectionResolver
    {
        private readonly ConnectionBundle _bundle = new(
            "1", null!, dryRun, null!, svc, null!, new StubConnectionInfo(), new StubWebApi(), new MetadataService(null!), null);
        public string StartupEnvId => "1";
        public Task<ConnectionBundle> ResolveAsync(string? env, CancellationToken ct) => Task.FromResult(_bundle);
        public IReadOnlyList<ConnectionGroupInfo> ListGroups() =>
            [new ConnectionGroupInfo { Env = "1", Alias = "dev", IsStartupDefault = true, DryRun = dryRun }];
        public IDisposable BeginInvocation() => new NoopLease();
        private sealed class NoopLease : IDisposable { public void Dispose() { } }
    }

    private static RecordingOrgService CreateService(params AttributeMetadata[] extraAttributes)
    {
        var svc = new RecordingOrgService();
        var account = new EntityMetadata
        {
            LogicalName = "account",
            SchemaName = "Account",
            DisplayName = new Label("Account", 1033) { UserLocalizedLabel = new LocalizedLabel("Account", 1033) }
        };
        var attrs = new List<AttributeMetadata>
        {
            new DateTimeAttributeMetadata
            {
                LogicalName = "dev_dateonly",
                SchemaName = "dev_DateOnly",
                DateTimeBehavior = DateTimeBehavior.DateOnly,
                Format = DateTimeFormat.DateOnly
            },
            new MemoAttributeMetadata
            {
                LogicalName = "dev_notes",
                SchemaName = "dev_Notes",
                MaxLength = 2000,
                FormatName = MemoFormatName.Text
            },
            new IntegerAttributeMetadata
            {
                LogicalName = "dev_duration",
                SchemaName = "dev_Duration",
                Format = IntegerFormat.None
            },
            new DoubleAttributeMetadata
            {
                LogicalName = "dev_score",
                SchemaName = "dev_Score",
                Precision = 3
            },
            new ImageAttributeMetadata
            {
                LogicalName = "dev_photo",
                SchemaName = "dev_Photo",
                MaxSizeInKB = 10240,
                CanStoreFullImage = false,
                IsPrimaryImage = false
            },
            new FileAttributeMetadata
            {
                LogicalName = "dev_doc",
                SchemaName = "dev_Doc",
                MaxSizeInKB = 32768
            },
            new PicklistAttributeMetadata
            {
                LogicalName = "dev_status",
                SchemaName = "dev_Status",
                OptionSet = new OptionSetMetadata
                {
                    IsGlobal = false,
                    Options = { new OptionMetadata(new Label("Open", 1033), 250000000) }
                }
            }
        };
        attrs.AddRange(extraAttributes);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.Attributes))!.SetValue(account, attrs.ToArray());
        svc.Entities.Add(account);

        svc.GlobalOptionSets.Add(new OptionSetMetadata
        {
            Name = "dev_globalpriority",
            DisplayName = new Label("Global Priority", 1033) { UserLocalizedLabel = new LocalizedLabel("Global Priority", 1033) },
            IsGlobal = true
        });

        return svc;
    }

    private static ManageColumnTool NewTool(RecordingOrgService svc, bool dryRun = false) =>
        new(svc, new McpDryRunOptions { DryRun = dryRun }, new McpExecutionContext(dryRun, bypassElicitation: true), new StubWebApi());

    // ── P1: DateTime ─────────────────────────────────────────────────────────

    [TestMethod]
    public void P1_DateTime_InvalidFormatRejectedOnCreateDryRunAndUpdate()
    {
        var svc = CreateService();
        var createErr = NewTool(svc).manage_column(entity_name: "account", attribute_type: "datetime",
            display_name: "Due", format: "DateTimeOnly", solution_name: "DevKit");
        Assert.IsTrue(createErr.IsError == true);
        StringAssert.Contains(createErr.GetText(), "Invalid format for datetime");

        var dryErr = NewTool(svc, dryRun: true).manage_column(entity_name: "account", attribute_type: "datetime",
            display_name: "Due", format: "DateTimeOnly", solution_name: "DevKit");
        Assert.IsTrue(dryErr.IsError == true);

        var updErr = NewTool(svc).manage_column(entity_name: "account", logical_name: "dev_dateonly", format: "DateTimeOnly");
        Assert.IsTrue(updErr.IsError == true);
        Assert.AreEqual(0, svc.Created.Count);
        Assert.AreEqual(0, svc.Updated.Count);
    }

    [TestMethod]
    public void P1_DateTime_DateOnlyUpdateWithDateAndTime_PreservesDateOnlyWithWarningAndNoMutation()
    {
        var svc = CreateService();
        var result = NewTool(svc).manage_column(entity_name: "account", logical_name: "dev_dateonly", format: "DateAndTime");
        Assert.IsFalse(result.IsError == true, result.GetText());
        StringAssert.Contains(result.GetText(), "1 warning(s)");
        Assert.AreEqual(0, svc.Updated.Count, "must not send UpdateAttributeRequest to overwrite DateOnly with DateAndTime");

        var createWarn = NewTool(svc).manage_column(entity_name: "account", attribute_type: "datetime",
            display_name: "Birth Date", format: "DateAndTime", behavior: "DateOnly", solution_name: "DevKit");
        Assert.IsFalse(createWarn.IsError == true, createWarn.GetText());
        StringAssert.Contains(createWarn.GetText(), "1 warning(s)");
        var created = svc.Created.OfType<DateTimeAttributeMetadata>().Single();
        Assert.AreEqual(DateTimeFormat.DateOnly, created.Format);
    }

    // ── P1: Float / Numeric / McpPayload ─────────────────────────────────────

    [TestMethod]
    public async Task P1_FloatAndNumeric_PrecisionAndBoundsValidation()
    {
        var svc = CreateService();
        var router = new ManageSchemaTool(new FakeResolver(svc));

        var okDouble = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"double","display_name":"Rate","precision":5}""")!.AsObject());
        Assert.IsFalse(okDouble.IsError == true, okDouble.GetText());
        Assert.AreEqual(5, svc.Created.OfType<DoubleAttributeMetadata>().Single().Precision);

        var badFloat6 = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"float","display_name":"Bad Rate","precision":6}""")!.AsObject());
        Assert.IsTrue(badFloat6.IsError == true);
        StringAssert.Contains(badFloat6.GetText(), "0-5");

        var badFloatDecimal = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"float","display_name":"Dec Prec","precision":1.5}""")!.AsObject());
        Assert.IsTrue(badFloatDecimal.IsError == true);

        var badOverflow = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"string","display_name":"Overflow","max_length":3000000000}""")!.AsObject());
        Assert.IsTrue(badOverflow.IsError == true);
        StringAssert.Contains(badOverflow.GetText(), "32-bit integer");

        var badUpdate = await router.InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_score",
            payload: JsonNode.Parse("""{"precision":6}""")!.AsObject());
        Assert.IsTrue(badUpdate.IsError == true);
        Assert.AreEqual(0, svc.Updated.Count);

        var badBounds = NewTool(svc).manage_column(entity_name: "account", attribute_type: "integer",
            display_name: "Bad Bounds", min_value: 100, max_value: 10, solution_name: "DevKit");
        Assert.IsTrue(badBounds.IsError == true);
        StringAssert.Contains(badBounds.GetText(), "cannot be greater than max_value");
    }

    // ── P1: Formula ──────────────────────────────────────────────────────────

    [TestMethod]
    public void P1_Formula_DirectPowerFxCreate_PerKindMatrix_AndReadBackVerification()
    {
        var svc = CreateService();
        var tool = NewTool(svc);

        // Direct Power Fx via formula_expression on CREATE (strips leading '=')
        var ok = tool.manage_column(entity_name: "account", attribute_type: "decimal",
            display_name: "Total Fx", formula_expression: "=1+2", precision: 2, solution_name: "DevKit");
        Assert.IsFalse(ok.IsError == true, ok.GetText());
        var dec = svc.Created.OfType<DecimalAttributeMetadata>().Single();
        Assert.AreEqual(3, dec.SourceType);
        Assert.AreEqual("1+2", dec.FormulaDefinition);

        // Choice Fx with global option set
        var okChoiceFx = tool.manage_column(entity_name: "account", attribute_type: "picklist",
            display_name: "Priority Fx", global_optionset_name: "Global Priority",
            formula_expression: "=If(true, 'Global Priority'.High)", solution_name: "DevKit");
        Assert.IsFalse(okChoiceFx.IsError == true, okChoiceFx.GetText());
        var pickFx = svc.Created.OfType<PicklistAttributeMetadata>().Single();
        Assert.AreEqual(3, pickFx.SourceType);
        Assert.AreEqual("If(true, 'Global Priority'.High)", pickFx.FormulaDefinition);

        // Reject Power Fx money, memo, and min/max
        Assert.IsTrue(tool.manage_column(entity_name: "account", attribute_type: "money",
            display_name: "Bad Money Fx", formula_expression: "=1+2", solution_name: "DevKit").IsError == true);
        Assert.IsTrue(tool.manage_column(entity_name: "account", attribute_type: "memo",
            display_name: "Bad Memo Fx", formula_expression: "=\"a\"", solution_name: "DevKit").IsError == true);
        Assert.IsTrue(tool.manage_column(entity_name: "account", attribute_type: "decimal",
            display_name: "Bad Bounds Fx", formula_expression: "=1+2", min_value: 0, solution_name: "DevKit").IsError == true);

        // Reject Calculated float and Rollup string
        var calcFloatTool = NewTool(svc);
        calcFloatTool.CalculatedDefinitionNode = JsonNode.Parse("""{ "value": { "literal": 1 } }""");
        Assert.IsTrue(calcFloatTool.manage_column(entity_name: "account", attribute_type: "float",
            display_name: "Bad Calc Float", solution_name: "DevKit").IsError == true);
        var rollupStrTool = NewTool(svc);
        rollupStrTool.RollupDefinitionNode = JsonNode.Parse("""{ "related_entity": "contact", "aggregate": { "function": "count" } }""");
        Assert.IsTrue(rollupStrTool.manage_column(entity_name: "account", attribute_type: "string",
            display_name: "Bad Rollup Str", solution_name: "DevKit").IsError == true);

        // Read-back empty formula definition returns error with metadataId
        var svcEmpty = CreateService();
        svcEmpty.ReturnEmptyFormulaOnReadBack = true;
        var emptyErr = NewTool(svcEmpty).manage_column(entity_name: "account", attribute_type: "decimal",
            display_name: "Empty ReadBack", formula_expression: "=1+2", solution_name: "DevKit");
        Assert.IsTrue(emptyErr.IsError == true);
        StringAssert.Contains(emptyErr.GetText(), "did not persist");
        Assert.AreEqual(1, svcEmpty.Created.Count, "must not issue a second empty create");

        // Read-back timeout returns error with metadataId
        var svcTimeout = CreateService();
        svcTimeout.ThrowOnRetrieveCreatedTimeout = true;
        var timeoutErr = NewTool(svcTimeout).manage_column(entity_name: "account", attribute_type: "decimal",
            display_name: "Timeout ReadBack", formula_expression: "=1+2", solution_name: "DevKit");
        Assert.IsTrue(timeoutErr.IsError == true);
        StringAssert.Contains(timeoutErr.GetText(), "timed out");
    }

    // ── P2: Image & File ─────────────────────────────────────────────────────

    [TestMethod]
    public async Task P2_ImageAndFile_MaxLength_IsPrimaryImage_AndGetTablesProjection()
    {
        var svc = CreateService();
        var router = new ManageSchemaTool(new FakeResolver(svc));

        // Default create omits MaxSizeInKB and leaves IsPrimaryImage null
        var defImg = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"image","display_name":"Avatar"}""")!.AsObject());
        Assert.IsFalse(defImg.IsError == true, defImg.GetText());
        var img1 = svc.Created.OfType<ImageAttributeMetadata>().Single();
        Assert.IsNull(img1.MaxSizeInKB);
        Assert.IsNull(img1.IsPrimaryImage);

        // Invalid max_length > 30720 and is_primary_image on non-image rejected
        var badSize = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"image","display_name":"Huge","max_length":30721}""")!.AsObject());
        Assert.IsTrue(badSize.IsError == true);

        var badNonImage = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"string","display_name":"NotImg","is_primary_image":true}""")!.AsObject());
        Assert.IsTrue(badNonImage.IsError == true);

        // Create with is_primary_image=true when server ignores on create -> auto-promotes via UpdateAttributeRequest
        svc.IgnorePrimaryImageOnCreate = true;
        var promImg = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"image","display_name":"Logo","max_length":5120,"can_store_full_image":true,"is_primary_image":true}""")!.AsObject());
        Assert.IsFalse(promImg.IsError == true, promImg.GetText());
        Assert.AreEqual(1, svc.Updated.OfType<ImageAttributeMetadata>().Count(i => i.IsPrimaryImage == true));

        // Update image max_length & file max_length; reject is_primary_image=false on update
        var updImg = await router.InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_photo",
            payload: JsonNode.Parse("""{"max_length":20480,"is_primary_image":true}""")!.AsObject());
        Assert.IsFalse(updImg.IsError == true, updImg.GetText());

        var badImageUpdate = await router.InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_photo",
            payload: JsonNode.Parse("""{"max_length":30721}""")!.AsObject());
        Assert.IsTrue(badImageUpdate.IsError == true, badImageUpdate.GetText());

        var badUnsetPrimary = await router.InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_photo",
            payload: JsonNode.Parse("""{"is_primary_image":false}""")!.AsObject());
        Assert.IsTrue(badUnsetPrimary.IsError == true);

        var updFile = await router.InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_doc",
            payload: JsonNode.Parse("""{"max_length":65536}""")!.AsObject());
        Assert.IsFalse(updFile.IsError == true, updFile.GetText());
        Assert.AreEqual(65536, svc.Updated.OfType<FileAttributeMetadata>().Single().MaxSizeInKB);

        var badFileUpdate = await router.InvokeAsync(resource: "column", action: "update", entity_name: "account", name: "dev_doc",
            payload: JsonNode.Parse("""{"max_length":10485761}""")!.AsObject());
        Assert.IsTrue(badFileUpdate.IsError == true, badFileUpdate.GetText());

        // Promotion failure after create warns with metadataId
        svc.ThrowOnPromotePrimaryImage = true;
        var warnProm = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"image","display_name":"Banner","is_primary_image":true}""")!.AsObject());
        Assert.IsFalse(warnProm.IsError == true, warnProm.GetText());
        StringAssert.Contains(warnProm.GetText(), "1 warning(s)");
        svc.ThrowOnPromotePrimaryImage = false;

        // GetTablesTool projects maxLength, canStoreFullImage, isPrimaryImage in full mode
        var buildAttr = typeof(GetTablesTool).GetMethod("BuildAttribute", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var projectedImg = buildAttr.Invoke(null, new object?[]
        {
            "account",
            new ImageAttributeMetadata
            {
                LogicalName = "dev_photo",
                SchemaName = "dev_Photo",
                MaxSizeInKB = 20480,
                CanStoreFullImage = true,
                IsPrimaryImage = true
            },
            "full"
        })!;
        var json = System.Text.Json.JsonSerializer.Serialize(projectedImg);
        StringAssert.Contains(json, "\"maxLength\":20480");
        StringAssert.Contains(json, "\"canStoreFullImage\":true");
        StringAssert.Contains(json, "\"isPrimaryImage\":true");
    }

    [TestMethod]
    public async Task MCP002_ImageCreate_ReflectsActualDataverseIsPrimaryImageAndWarnsOnFirstImageOverride()
    {
        var svc = CreateService();
        var router = new ManageSchemaTool(new FakeResolver(svc));

        // 1. Table has no existing image: Dataverse auto-designates first image as primary even when is_primary_image=false
        svc.AutoPromoteFirstImageOnCreate = true;
        var firstFalse = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"image","display_name":"Delete Image","max_length":1024,"can_store_full_image":true,"is_primary_image":false}""")!.AsObject());
        Assert.IsFalse(firstFalse.IsError == true, firstFalse.GetText());
        var firstFalseJson = firstFalse.StructuredContent!.Value;
        Assert.AreEqual("true", firstFalseJson.GetProperty("extra").GetProperty("isPrimaryImage").GetString());
        Assert.IsTrue(firstFalseJson.TryGetProperty("warnings", out var warningsProp));
        StringAssert.Contains(warningsProp[0].GetString()!, "is_primary_image=false");
        StringAssert.Contains(warningsProp[0].GetString()!, "isPrimaryImage=true");

        // 2. Table has no existing image and is_primary_image omitted -> reports actual true without warning
        var firstNull = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"image","display_name":"Default First Image"}""")!.AsObject());
        Assert.IsFalse(firstNull.IsError == true, firstNull.GetText());
        var firstNullJson = firstNull.StructuredContent!.Value;
        Assert.AreEqual("true", firstNullJson.GetProperty("extra").GetProperty("isPrimaryImage").GetString());
        Assert.IsFalse(firstNullJson.TryGetProperty("warnings", out _));

        // 3. Table already has a primary image: is_primary_image=false and omitted both report actual false without warning
        svc.AutoPromoteFirstImageOnCreate = false;
        svc.IgnorePrimaryImageOnCreate = true;
        var secondFalse = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"image","display_name":"Secondary False","is_primary_image":false}""")!.AsObject());
        Assert.IsFalse(secondFalse.IsError == true, secondFalse.GetText());
        var secondFalseJson = secondFalse.StructuredContent!.Value;
        Assert.AreEqual("false", secondFalseJson.GetProperty("extra").GetProperty("isPrimaryImage").GetString());
        Assert.IsFalse(secondFalseJson.TryGetProperty("warnings", out _));

        var secondNull = await router.InvokeAsync(resource: "column", action: "create", entity_name: "account", solution_name: "DevKit",
            payload: JsonNode.Parse("""{"attribute_type":"image","display_name":"Secondary Default"}""")!.AsObject());
        Assert.IsFalse(secondNull.IsError == true, secondNull.GetText());
        var secondNullJson = secondNull.StructuredContent!.Value;
        Assert.AreEqual("false", secondNullJson.GetProperty("extra").GetProperty("isPrimaryImage").GetString());
        Assert.IsFalse(secondNullJson.TryGetProperty("warnings", out _));
    }

    // ── P2: Choice ───────────────────────────────────────────────────────────

    [TestMethod]
    public void P2_Choice_Validation_AutoValue_Description_AndUpdateOrder()
    {
        var svc = CreateService();
        var tool = NewTool(svc);

        // Mutual exclusion: options + global_optionset_name
        var bothErr = tool.manage_column(entity_name: "account", attribute_type: "picklist",
            display_name: "Both", options: """[{"label":"A","value":1}]""",
            global_optionset_name: "Global Priority", solution_name: "DevKit");
        Assert.IsTrue(bothErr.IsError == true);
        StringAssert.Contains(bothErr.GetText(), "mutually exclusive");

        // Empty label & duplicate value rejected
        Assert.IsTrue(tool.manage_column(entity_name: "account", attribute_type: "picklist",
            display_name: "BadLbl", options: """[{"label":" ","value":1}]""", solution_name: "DevKit").IsError == true);
        Assert.IsTrue(tool.manage_column(entity_name: "account", attribute_type: "picklist",
            display_name: "DupVal", options: """[{"label":"A","value":1},{"label":"B","value":1}]""", solution_name: "DevKit").IsError == true);

        // Auto-assign value from OptionValuePrefix * 10000 + description support
        var autoRes = tool.manage_column(entity_name: "account", attribute_type: "picklist",
            display_name: "Auto Choice",
            options: """[{"label":"Queued","color":"336699","description":"Awaiting review"},{"label":"Done"}]""",
            solution_name: "DevKit");
        Assert.IsFalse(autoRes.IsError == true, autoRes.GetText());
        var pk = svc.Created.OfType<PicklistAttributeMetadata>().Single();
        Assert.AreEqual(250000000, pk.OptionSet.Options[0].Value);
        Assert.AreEqual(250000001, pk.OptionSet.Options[1].Value);
        Assert.AreEqual("#336699", pk.OptionSet.Options[0].Color);
        Assert.AreEqual("Awaiting review", pk.OptionSet.Options[0].Description?.LocalizedLabels?[0]?.Label);

        // UPDATE with add_options + default_value executes InsertOptionValue BEFORE UpdateAttribute
        svc.ExecutionOrder.Clear();
        var updRes = tool.manage_column(entity_name: "account", logical_name: "dev_status",
            add_options: """[{"label":"In Progress","value":250000002,"description":"Working"}]""",
            default_value: "250000002");
        Assert.IsFalse(updRes.IsError == true, updRes.GetText());
        var insertIdx = svc.ExecutionOrder.IndexOf("InsertOptionValue");
        var updateIdx = svc.ExecutionOrder.IndexOf("UpdateAttribute");
        Assert.IsTrue(insertIdx >= 0 && updateIdx > insertIdx, "InsertOptionValue must run before UpdateAttribute when default_value is set");
    }

    // ── P2: Memo TextArea & UPDATE format ────────────────────────────────────

    [TestMethod]
    public void P2_MemoTextArea_CreateAndUpdateFormat_AndIntegerUpdateFormat()
    {
        var svc = CreateService();
        var tool = NewTool(svc);

        var createMemo = tool.manage_column(entity_name: "account", attribute_type: "memo",
            display_name: "Summary", format: "TextArea", max_length: 4000, solution_name: "DevKit");
        Assert.IsFalse(createMemo.IsError == true, createMemo.GetText());
        Assert.AreEqual(MemoFormatName.TextArea.Value, svc.Created.OfType<MemoAttributeMetadata>().Single().FormatName.Value);

        var updateMemo = tool.manage_column(entity_name: "account", logical_name: "dev_notes", format: "RichText");
        Assert.IsFalse(updateMemo.IsError == true, updateMemo.GetText());
        Assert.AreEqual(MemoFormatName.RichText.Value, svc.Updated.OfType<MemoAttributeMetadata>().Single().FormatName.Value);

        var badMemoUpdate = tool.manage_column(entity_name: "account", logical_name: "dev_notes", format: "Url");
        Assert.IsTrue(badMemoUpdate.IsError == true);

        var updateInt = tool.manage_column(entity_name: "account", logical_name: "dev_duration", format: "Duration");
        Assert.IsFalse(updateInt.IsError == true, updateInt.GetText());
        Assert.AreEqual(IntegerFormat.Duration, svc.Updated.OfType<IntegerAttributeMetadata>().Single().Format);
    }
}
