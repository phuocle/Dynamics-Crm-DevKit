#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Plugin;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Infrastructure;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.Plugin;

[TestClass]
public sealed class PluginReversePipelineTests
{
    private static byte[] BuildSampleNupkg(string assemblyName, byte[] dllBytes)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var nuspec = $"""
                <?xml version="1.0" encoding="utf-8"?>
                <package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
                  <metadata>
                    <id>{assemblyName}</id>
                    <version>1.0.0</version>
                    <dependencies>
                      <group targetFramework="net462">
                        <dependency id="Newtonsoft.Json" version="13.0.3" />
                        <dependency id="Azure.Core" version="1.44.1" />
                      </group>
                    </dependencies>
                  </metadata>
                </package>
                """;
            var nuspecEntry = archive.CreateEntry($"{assemblyName}.nuspec");
            using (var s = nuspecEntry.Open())
            {
                var bytes = Encoding.UTF8.GetBytes(nuspec);
                s.Write(bytes, 0, bytes.Length);
            }

            var dllEntry = archive.CreateEntry($"lib/net462/{assemblyName}.dll");
            using (var s = dllEntry.Open())
                s.Write(dllBytes, 0, dllBytes.Length);
        }
        return ms.ToArray();
    }

    [TestMethod]
    public void UnpackNupkg_ExtractsPrimaryDllAndParsesNuspecDependencies()
    {
        var fakeDll = new byte[] { 0x4D, 0x5A, 0x90, 0x00 };
        var nupkg = BuildSampleNupkg("Contoso.Plugins", fakeDll);

        var (dllBytes, fileName, deps) = PluginReversePipeline.UnpackNupkg(nupkg, "Contoso.Plugins");

        Assert.AreEqual("Contoso.Plugins.dll", fileName);
        CollectionAssert.AreEqual(fakeDll, dllBytes);
        Assert.HasCount(2, deps);
        Assert.AreEqual("Newtonsoft.Json", deps[0].Id);
        Assert.AreEqual("13.0.3", deps[0].Version);
        Assert.AreEqual("Azure.Core", deps[1].Id);
    }

    [TestMethod]
    public void ExtractAssembly_PluginPackage_MatchesStepsImagesAndGeneratesDevKitCliCommands()
    {
        var assemblyId = Guid.NewGuid();
        var packageId = Guid.NewGuid();
        var pluginTypeId = Guid.NewGuid();
        var wfTypeId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var imageId = Guid.NewGuid();

        var fakeDll = new byte[] { 0x4D, 0x5A, 0x01, 0x02 };
        var nupkg = BuildSampleNupkg("Contoso.Plugins", fakeDll);

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "pluginassembly")
            {
                return new Entity("pluginassembly", assemblyId)
                {
                    ["name"] = "Contoso.Plugins",
                    ["version"] = "2.1.0.0",
                    ["sourcetype"] = new OptionSetValue(PluginReversePipeline.SourceTypeFileStore),
                    ["isolationmode"] = new OptionSetValue(2),
                    ["packageid"] = new EntityReference("pluginpackage", packageId)
                };
            }
            if (entityName == "pluginpackage")
            {
                return new Entity("pluginpackage", packageId)
                {
                    ["name"] = "con_Contoso.Plugins",
                    ["content"] = Convert.ToBase64String(nupkg)
                };
            }
            throw new InvalidOperationException($"Unexpected retrieve: {entityName}");
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "plugintype")
            {
                return new EntityCollection(
                [
                    new Entity("plugintype", pluginTypeId)
                    {
                        ["typename"] = "Contoso.Plugins.PostAccountUpdate",
                        ["isworkflowactivity"] = false
                    },
                    new Entity("plugintype", wfTypeId)
                    {
                        ["typename"] = "Contoso.Plugins.CalculateTaxActivity",
                        ["isworkflowactivity"] = true,
                        ["workflowactivitygroupname"] = "Contoso Finance"
                    }
                ]);
            }
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                return new EntityCollection(
                [
                    new Entity("sdkmessageprocessingstep", stepId)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", pluginTypeId),
                        ["name"] = "PostAccountUpdate_Sync",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 2,
                        ["filteringattributes"] = "name,revenue",
                        ["configuration"] = "{\"mode\":\"strict\"}",
                        ["statecode"] = new OptionSetValue(0),
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Update"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                    }
                ]);
            }
            if (qe.EntityName == "sdkmessageprocessingstepimage")
            {
                return new EntityCollection(
                [
                    new Entity("sdkmessageprocessingstepimage", imageId)
                    {
                        ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", stepId),
                        ["name"] = "PreImage",
                        ["entityalias"] = "PreImage",
                        ["imagetype"] = new OptionSetValue(0),
                        ["attributes"] = "name,revenue",
                        ["messagepropertyname"] = "Target"
                    }
                ]);
            }
            return new EntityCollection();
        };

        var extracted = PluginReversePipeline.ExtractAssembly(fake.Client, assemblyId);
        Assert.IsTrue(extracted.IsPackage);
        Assert.AreEqual("Contoso.Plugins.dll", extracted.PrimaryDllFileName);
        Assert.HasCount(2, extracted.NugetDependencies);
        Assert.HasCount(2, extracted.Types);
        Assert.AreEqual("Target", extracted.Types[1].Steps[0].Images[0].MessagePropertyName);

        var plan = PluginReversePipeline.GenerateScaffoldPlan(extracted, "Contoso.sln", "./src");
        StringAssert.Contains(plan.ProjectCommand, "devkit new-project --type Package --name \"Contoso.Plugins\"");
        Assert.IsTrue(plan.ItemCommands.Any(c => c.Contains("devkit new-item --type Plugin --name \"PostAccountUpdate\" --project \"Contoso.Plugins\" --entity \"account\" --message \"Update\" --stage PostOperation --execution Synchronous --order 2")));
        Assert.IsTrue(plan.ItemCommands.Any(c => c.Contains("devkit new-item --type Workflow --name \"CalculateTaxActivity\" --project \"Contoso.Plugins\"")));

        var pluginAttr = plan.RegistrationAttributesByType["Contoso.Plugins.PostAccountUpdate"][0];
        StringAssert.Contains(pluginAttr, "StageEnum.PostOperation");
        StringAssert.Contains(pluginAttr, "ExecutionModeEnum.Synchronous");
        StringAssert.Contains(pluginAttr, "\"name,revenue\"");
        StringAssert.Contains(pluginAttr, "Image1Name = \"PreImage\"");
        StringAssert.Contains(pluginAttr, "Image1Type = ImageTypeEnum.PreImage");
        StringAssert.Contains(pluginAttr, "UnSecureConfiguration = ");

        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_plugin_rev_" + Guid.NewGuid().ToString("N"));
        try
        {
            var mdPath = PluginReversePipeline.SaveReverseWorkspace(extracted, tempDir, "Contoso.sln");
            Assert.IsTrue(File.Exists(mdPath));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "Contoso.Plugins.dll")));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "Contoso.Plugins.nupkg")));
            Assert.IsTrue(File.Exists(Path.Combine(tempDir, "registration-plan.json")));
            StringAssert.Contains(File.ReadAllText(mdPath), "ilspycmd -p -o decompiled");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void SmartGuidScanner_ScanAndRewriteDirectory_DetectsAndReplacesMappedGuidsOnly()
    {
        var oldRoleId = Guid.NewGuid();
        var newRoleId = Guid.NewGuid();
        var unmappedId = Guid.NewGuid();

        var idMap = new IdMapStore();
        idMap.Record(oldRoleId, newRoleId, "role", "Sales Manager");

        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_guid_scan_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var csPath = Path.Combine(tempDir, "Plugin.cs");
            var jsPath = Path.Combine(tempDir, "AccountForm.js");
            var untouchedPath = Path.Combine(tempDir, "Clean.cs");

            File.WriteAllText(csPath, $"var roleId = new Guid(\"{oldRoleId.ToString("D").ToUpperInvariant()}\");\nvar other = \"{unmappedId:D}\";");
            File.WriteAllText(jsPath, $"const targetRole = '{oldRoleId:D}';");
            File.WriteAllText(untouchedPath, $"var keep = \"{unmappedId:D}\";");

            // Scan-only does not modify files
            var scanReport = SmartGuidScanner.ScanDirectory(tempDir, idMap);
            Assert.AreEqual(3, scanReport.FilesScanned);
            Assert.AreEqual(2, scanReport.FilesWithHits);
            Assert.AreEqual(2, scanReport.TotalHits);
            Assert.AreEqual(0, scanReport.FilesModified);

            // Rewrite modifies only files containing mapped GUIDs and preserves unmapped GUIDs
            var rewriteReport = SmartGuidScanner.RewriteDirectory(tempDir, idMap);
            Assert.AreEqual(2, rewriteReport.FilesModified);
            StringAssert.Contains(File.ReadAllText(csPath), newRoleId.ToString("D").ToLowerInvariant());
            StringAssert.Contains(File.ReadAllText(csPath), unmappedId.ToString("D"));
            StringAssert.Contains(File.ReadAllText(jsPath), newRoleId.ToString("D").ToLowerInvariant());
            StringAssert.Contains(File.ReadAllText(untouchedPath), unmappedId.ToString("D"));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void ExtractAssembly_WithAllowedStepIds_FiltersOutStepsNotInSolutionComponents()
    {
        var assemblyId = Guid.NewGuid();
        var pluginTypeId = Guid.NewGuid();
        var inSolutionStepId = Guid.NewGuid();
        var outsideSolutionStepId = Guid.NewGuid();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "pluginassembly")
            {
                return new Entity("pluginassembly", assemblyId)
                {
                    ["name"] = "Contoso.Filtered",
                    ["version"] = "1.0.0.0",
                    ["sourcetype"] = new OptionSetValue(0),
                    ["isolationmode"] = new OptionSetValue(2),
                    ["content"] = Convert.ToBase64String(new byte[] { 0x4D, 0x5A })
                };
            }
            throw new InvalidOperationException($"Unexpected retrieve: {entityName}");
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "plugintype")
            {
                return new EntityCollection(
                [
                    new Entity("plugintype", pluginTypeId)
                    {
                        ["typename"] = "Contoso.Filtered.AccountPlugin",
                        ["isworkflowactivity"] = false
                    }
                ]);
            }
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                return new EntityCollection(
                [
                    new Entity("sdkmessageprocessingstep", inSolutionStepId)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", pluginTypeId),
                        ["name"] = "InSolutionStep",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["statecode"] = new OptionSetValue(0),
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Create"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                    },
                    new Entity("sdkmessageprocessingstep", outsideSolutionStepId)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", pluginTypeId),
                        ["name"] = "OutsideSolutionStep",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["statecode"] = new OptionSetValue(0),
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Delete"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                    }
                ]);
            }
            return new EntityCollection();
        };

        var allowedSteps = new System.Collections.Generic.HashSet<Guid> { inSolutionStepId };
        var extracted = PluginReversePipeline.ExtractAssembly(fake.Client, assemblyId, allowedSteps);

        Assert.HasCount(1, extracted.Types);
        Assert.HasCount(1, extracted.Types[0].Steps);
        Assert.AreEqual(inSolutionStepId, extracted.Types[0].Steps[0].StepId);
        Assert.AreEqual("Create", extracted.Types[0].Steps[0].MessageName);

        // P1-05: Empty allowedStepIds set returns 0 steps (distinct from null = unfiltered)
        var emptyExtracted = PluginReversePipeline.ExtractAssembly(fake.Client, assemblyId, new System.Collections.Generic.HashSet<Guid>());
        Assert.HasCount(0, emptyExtracted.Types[0].Steps);
    }

    [TestMethod]
    public void Phase7Audit_MultiDllAmbiguity_MissingPackageRef_SecureConfig_Impersonation_UnknownStage_And_PathSafety()
    {
        // P1-03: Ambiguous multi-DLL nupkg throws when no DLL matches expected name
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var s = archive.CreateEntry("lib/net462/Alpha.dll").Open()) s.Write([1, 2]);
            using (var s = archive.CreateEntry("lib/net462/Beta.dll").Open()) s.Write([3, 4]);
        }
        Assert.Throws<InvalidOperationException>(() => PluginReversePipeline.UnpackNupkg(ms.ToArray(), "UnmatchedAssembly"));

        // P1-03: SourceType=4 without packageid throws
        var asmId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        var stepId = Guid.NewGuid();
        var secCfgId = Guid.NewGuid();
        var impUserId = Guid.NewGuid();
        using var fakeMissingPkg = new FakeSdkClient();
        fakeMissingPkg.OnRetrieve = (_, id, _) => new Entity("pluginassembly", id)
        {
            ["name"] = "BrokenPkg",
            ["sourcetype"] = new OptionSetValue(PluginReversePipeline.SourceTypeFileStore)
        };
        Assert.Throws<InvalidOperationException>(() => PluginReversePipeline.ExtractAssembly(fakeMissingPkg.Client, asmId));

        // P1-06: Secure config, impersonating user, unknown stage (30) flagged in ManualReviewNotes without leaking secret
        using var fakeStep = new FakeSdkClient();
        fakeStep.OnRetrieve = (_, id, _) => new Entity("pluginassembly", id)
        {
            ["name"] = "Contoso.Normal",
            ["sourcetype"] = new OptionSetValue(PluginReversePipeline.SourceTypeNormal), // 2=Normal (not package when packageid is null!)
            ["content"] = Convert.ToBase64String(new byte[] { 0x4D, 0x5A })
        };
        fakeStep.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "plugintype")
                return new EntityCollection([new Entity("plugintype", typeId) { ["typename"] = "Contoso.Normal.Handler" }]);
            if (qe.EntityName == "sdkmessageprocessingstep")
                return new EntityCollection([new Entity("sdkmessageprocessingstep", stepId)
                {
                    ["plugintypeid"] = new EntityReference("plugintype", typeId),
                    ["name"] = "SensitiveStep",
                    ["stage"] = new OptionSetValue(30), // unrecognized stage
                    ["mode"] = new OptionSetValue(0),
                    ["rank"] = 1,
                    ["sdkmessageprocessingstepsecureconfigid"] = new EntityReference("sdkmessageprocessingstepsecureconfig", secCfgId),
                    ["impersonatinguserid"] = new EntityReference("systemuser", impUserId) { Name = "Service Admin" },
                    ["msg.name"] = new AliasedValue("sdkmessage", "name", "Update"),
                    ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                }]);
            if (qe.EntityName == "solutioncomponent")
                return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = stepId }]);
            return new EntityCollection();
        };

        var solSteps = PluginReversePipeline.LoadSolutionStepIds(fakeStep.Client, Guid.NewGuid());
        Assert.IsTrue(solSteps.Contains(stepId));

        var extracted = PluginReversePipeline.ExtractAssembly(fakeStep.Client, asmId, solSteps);
        Assert.IsFalse(extracted.IsPackage, "SourceType=2 (Normal) without packageid must NOT be treated as a Package.");
        var step = extracted.Types[0].Steps[0];
        Assert.IsTrue(step.HasSecureConfiguration);
        Assert.AreEqual(secCfgId, step.SecureConfigurationId);
        Assert.AreEqual(impUserId, step.ImpersonatingUserId);
        Assert.AreEqual("UnknownStage_30", step.StageName);
        Assert.IsNotNull(step.ManualReviewNotes);
        Assert.IsGreaterThanOrEqualTo(3, step.ManualReviewNotes!.Count);

        // R2-09: UnknownStage_30 must be omitted from CLI ItemCommands and [CrmPluginRegistration] attributes
        var unknownPlan = PluginReversePipeline.GenerateScaffoldPlan(extracted, "Contoso.sln", ".");
        Assert.AreEqual(0, unknownPlan.ItemCommands.Count, "UnknownStage_30 must NOT emit devkit new-item command.");
        Assert.AreEqual(0, unknownPlan.RegistrationAttributesByType.Count, "UnknownStage_30 must NOT emit StageEnum.UnknownStage_30.");

        // P2-07: Reject path traversal artifact names
        Assert.Throws<InvalidOperationException>(() => PluginReversePipeline.SanitizeArtifactFileName("../evil.dll"));
        Assert.Throws<InvalidOperationException>(() => PluginReversePipeline.SanitizeArtifactFileName("/etc/passwd"));

        // R2-09: 0-DLL .nupkg throws instead of returning empty DLL
        using (var emptyPkgMs = new MemoryStream())
        {
            using (var arc = new ZipArchive(emptyPkgMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                using var s = arc.CreateEntry("Contoso.nuspec").Open();
                s.Write(Encoding.UTF8.GetBytes("<package><metadata><id>Contoso</id></metadata></package>"));
            }
            Assert.Throws<InvalidOperationException>(() => PluginReversePipeline.UnpackNupkg(emptyPkgMs.ToArray(), "Contoso"));
        }

        // R2-09: Multi-TFM .nupkg deterministically selects net462 over net48
        using (var multiTfmMs = new MemoryStream())
        {
            using (var arc = new ZipArchive(multiTfmMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var s = arc.CreateEntry("lib/net48/Contoso.Plugins.dll").Open()) s.Write(Encoding.UTF8.GetBytes("NET48"));
                using (var s = arc.CreateEntry("lib/net462/Contoso.Plugins.dll").Open()) s.Write(Encoding.UTF8.GetBytes("NET462"));
            }
            var unpacked = PluginReversePipeline.UnpackNupkg(multiTfmMs.ToArray(), "Contoso.Plugins");
            Assert.AreEqual("NET462", Encoding.UTF8.GetString(unpacked.PrimaryDllBytes));
        }

        // R2-09: LoadSolutionStepIds pages across MoreRecords=true
        var page1Step = Guid.NewGuid();
        var page2Step = Guid.NewGuid();
        using (var fakePaged = new FakeSdkClient())
        {
            fakePaged.OnRetrieveMultiple = q =>
            {
                var qe = (QueryExpression)q;
                if (qe.PageInfo.PageNumber == 1)
                    return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = page1Step }])
                    { MoreRecords = true, PagingCookie = "cookie1" };
                return new EntityCollection([new Entity("solutioncomponent", Guid.NewGuid()) { ["objectid"] = page2Step }])
                { MoreRecords = false };
            };
            var pagedIds = PluginReversePipeline.LoadSolutionStepIds(fakePaged.Client, Guid.NewGuid());
            Assert.IsTrue(pagedIds.Contains(page1Step));
            Assert.IsTrue(pagedIds.Contains(page2Step));
            Assert.HasCount(2, pagedIds);
        }
    }

    [TestMethod]
    public void Phase7Round3_R3_09_MissingStandaloneBinaryThrows_And_MultiPageTypesStepsImagesDoNotDropOrDuplicate()
    {
        var asmId = Guid.NewGuid();

        // 1. Standalone assembly with empty binary content throws InvalidOperationException
        using (var fakeEmpty = new FakeSdkClient())
        {
            fakeEmpty.OnRetrieve = (_, id, _) => new Entity("pluginassembly", id)
            {
                ["name"] = "Contoso.EmptyBinary",
                ["sourcetype"] = new OptionSetValue(0),
                ["content"] = ""
            };
            var ex = Assert.Throws<InvalidOperationException>(() => PluginReversePipeline.ExtractAssembly(fakeEmpty.Client, asmId));
            StringAssert.Contains(ex.Message, "empty binary content");
        }

        // 2. Multi-page plugintype, sdkmessageprocessingstep, and sdkmessageprocessingstepimage (with duplicate row on page 2)
        var type1 = Guid.NewGuid();
        var type2 = Guid.NewGuid();
        var step1 = Guid.NewGuid();
        var step2 = Guid.NewGuid();
        var img1 = Guid.NewGuid();
        var img2 = Guid.NewGuid();

        using var fakePaged = new FakeSdkClient();
        fakePaged.OnRetrieve = (_, id, _) => new Entity("pluginassembly", id)
        {
            ["name"] = "Contoso.PagedPlugin",
            ["sourcetype"] = new OptionSetValue(0),
            ["content"] = Convert.ToBase64String(new byte[] { 0x4D, 0x5A })
        };
        fakePaged.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "plugintype")
            {
                if (qe.PageInfo.PageNumber == 1)
                    return new EntityCollection([new Entity("plugintype", type1) { ["typename"] = "Contoso.Paged.TypeA" }])
                    { MoreRecords = true, PagingCookie = "pt-p1" };
                return new EntityCollection(
                [
                    new Entity("plugintype", type1) { ["typename"] = "Contoso.Paged.TypeA" }, // overlapping duplicate
                    new Entity("plugintype", type2) { ["typename"] = "Contoso.Paged.TypeB" }
                ])
                { MoreRecords = false };
            }
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                if (qe.PageInfo.PageNumber == 1)
                    return new EntityCollection([new Entity("sdkmessageprocessingstep", step1)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", type1),
                        ["name"] = "Step1",
                        ["stage"] = new OptionSetValue(40),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Create"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                    }])
                    { MoreRecords = true, PagingCookie = "st-p1" };
                return new EntityCollection([new Entity("sdkmessageprocessingstep", step2)
                {
                    ["plugintypeid"] = new EntityReference("plugintype", type2),
                    ["name"] = "Step2",
                    ["stage"] = new OptionSetValue(40),
                    ["mode"] = new OptionSetValue(0),
                    ["rank"] = 1,
                    ["msg.name"] = new AliasedValue("sdkmessage", "name", "Update"),
                    ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "account")
                }])
                { MoreRecords = false };
            }
            if (qe.EntityName == "sdkmessageprocessingstepimage")
            {
                if (qe.PageInfo.PageNumber == 1)
                    return new EntityCollection([new Entity("sdkmessageprocessingstepimage", img1)
                    {
                        ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", step1),
                        ["name"] = "PreImg1",
                        ["entityalias"] = "PreImage",
                        ["imagetype"] = new OptionSetValue(0)
                    }])
                    { MoreRecords = true, PagingCookie = "im-p1" };
                return new EntityCollection([new Entity("sdkmessageprocessingstepimage", img2)
                {
                    ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", step2),
                    ["name"] = "PostImg2",
                    ["entityalias"] = "PostImage",
                    ["imagetype"] = new OptionSetValue(1)
                }])
                { MoreRecords = false };
            }
            return new EntityCollection();
        };

        var extracted = PluginReversePipeline.ExtractAssembly(fakePaged.Client, asmId, new HashSet<Guid> { step1, step2 });
        Assert.HasCount(2, extracted.Types, "Both paged plugin types must be returned without duplicates.");
        Assert.HasCount(1, extracted.Types[0].Steps);
        Assert.HasCount(1, extracted.Types[1].Steps);
        Assert.AreEqual(img1, extracted.Types[0].Steps[0].Images[0].ImageId);
        Assert.AreEqual(img2, extracted.Types[1].Steps[0].Images[0].ImageId);
    }

    [TestMethod]
    public void ExtractAssembly_PluginPackage_EmptyContent_FallsBackToPackageFileStreamDownload_And_ReportsExactErrorWhenBothFail()
    {
        var assemblyId = Guid.NewGuid();
        var packageId = Guid.NewGuid();
        var fakeDll = new byte[] { 0x4D, 0x5A, 0x90, 0x00, 0x03 };
        var nupkg = BuildSampleNupkg("Abiz.Union.Package", fakeDll);

        // 1. content is null/empty, package File attribute returns .nupkg bytes via InitializeFileBlocksDownloadRequest / DownloadBlockRequest
        using (var fake = new FakeSdkClient())
        {
            var downloadedAttr = "";
            fake.OnRetrieve = (entityName, id, _) => entityName switch
            {
                "pluginassembly" => new Entity("pluginassembly", assemblyId)
                {
                    ["name"] = "Abiz.Union.Package",
                    ["version"] = "1.0.0.0",
                    ["sourcetype"] = new OptionSetValue(PluginReversePipeline.SourceTypeFileStore),
                    ["isolationmode"] = new OptionSetValue(2),
                    ["packageid"] = new EntityReference("pluginpackage", packageId)
                },
                "pluginpackage" => new Entity("pluginpackage", packageId)
                {
                    ["name"] = "abiz_UnionPackage",
                    ["content"] = null, // empty content forces File attribute fallback
                    ["package"] = Guid.NewGuid()
                },
                _ => throw new InvalidOperationException($"Unexpected retrieve: {entityName}")
            };
            fake.OnExecute = req =>
            {
                if (req is InitializeFileBlocksDownloadRequest initReq)
                {
                    downloadedAttr = initReq.FileAttributeName;
                    return new InitializeFileBlocksDownloadResponse
                    {
                        Results =
                        {
                            ["FileContinuationToken"] = "pkg_tok_1",
                            ["FileSizeInBytes"] = (long)nupkg.Length,
                            ["FileName"] = "Abiz.Union.Package.nupkg"
                        }
                    };
                }
                if (req is DownloadBlockRequest)
                {
                    return new DownloadBlockResponse
                    {
                        Results = { ["Data"] = nupkg }
                    };
                }
                throw new InvalidOperationException($"Unexpected Execute: {req.GetType().Name}");
            };
            fake.OnRetrieveMultiple = _ => new EntityCollection();

            var extracted = PluginReversePipeline.ExtractAssembly(fake.Client, assemblyId);
            Assert.IsTrue(extracted.IsPackage);
            Assert.AreEqual("package", downloadedAttr);
            Assert.AreEqual("Abiz.Union.Package.dll", extracted.PrimaryDllFileName);
            CollectionAssert.AreEqual(fakeDll, extracted.PrimaryDllBytes);
            CollectionAssert.AreEqual(nupkg, extracted.NupkgBytes);

            var tempDir = Path.Combine(Path.GetTempPath(), "devkit_pkg_fallback_" + Guid.NewGuid().ToString("N"));
            try
            {
                var mdPath = PluginReversePipeline.SaveReverseWorkspace(extracted, tempDir, "Abiz.sln");
                Assert.IsTrue(File.Exists(mdPath));
                Assert.IsTrue(File.Exists(Path.Combine(tempDir, "Abiz.Union.Package.nupkg")));
                Assert.IsTrue(File.Exists(Path.Combine(tempDir, "Abiz.Union.Package.dll")));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        // 2. Both content empty AND package file download blocked -> throws with exact diagnostic reason
        using (var fakeBlocked = new FakeSdkClient())
        {
            fakeBlocked.OnRetrieve = (entityName, id, _) => entityName switch
            {
                "pluginassembly" => new Entity("pluginassembly", assemblyId)
                {
                    ["name"] = "Abiz.Union.Blocked",
                    ["sourcetype"] = new OptionSetValue(PluginReversePipeline.SourceTypeFileStore),
                    ["packageid"] = new EntityReference("pluginpackage", packageId)
                },
                "pluginpackage" => new Entity("pluginpackage", packageId)
                {
                    ["name"] = "abiz_BlockedPkg",
                    ["content"] = ""
                },
                _ => throw new InvalidOperationException($"Unexpected retrieve: {entityName}")
            };
            fakeBlocked.OnExecute = _ => throw new InvalidOperationException("File download blocked: missing prvReadPluginPackage");

            var ex = Assert.Throws<InvalidOperationException>(() => PluginReversePipeline.ExtractAssembly(fakeBlocked.Client, assemblyId));
            StringAssert.Contains(ex.Message, "pluginpackage.content is null/empty");
            StringAssert.Contains(ex.Message, "File attribute 'package' download failed");
            StringAssert.Contains(ex.Message, "missing prvReadPluginPackage");
        }
    }

    [TestMethod]
    public void SaveReverseWorkspace_DuplicateClassNamesAcrossEntities_CustomApi_Workflow_And_DataProvider_EmitsCollisionFreePlan()
    {
        var assemblyId = Guid.NewGuid();
        var memberPluginTypeId = Guid.NewGuid();
        var unionPluginTypeId = Guid.NewGuid();
        var customApiTypeId = Guid.NewGuid();
        var workflowTypeId = Guid.NewGuid();
        var dpRetrieveTypeId = Guid.NewGuid();
        var dpRetrieveMultipleTypeId = Guid.NewGuid();
        var memberStepId = Guid.NewGuid();
        var unionStepId = Guid.NewGuid();
        var preImageId = Guid.NewGuid();
        var postImageId = Guid.NewGuid();
        var customApiId = Guid.NewGuid();
        var dataProviderId = Guid.NewGuid();

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "pluginassembly")
            {
                return new Entity("pluginassembly", assemblyId)
                {
                    ["name"] = "Abiz.UnionHub.Plugins",
                    ["version"] = "1.0.0.0",
                    ["sourcetype"] = new OptionSetValue(PluginReversePipeline.SourceTypeDatabase),
                    ["isolationmode"] = new OptionSetValue(2),
                    ["content"] = Convert.ToBase64String(new byte[] { 0x4D, 0x5A, 0x01, 0x02 })
                };
            }
            throw new InvalidOperationException($"Unexpected retrieve: {entityName}");
        };

        fake.OnRetrieveMultiple = query =>
        {
            var qe = (QueryExpression)query;
            if (qe.EntityName == "plugintype")
            {
                return new EntityCollection(
                [
                    new Entity("plugintype", memberPluginTypeId)
                    {
                        ["typename"] = "Abiz.UnionHub.Plugins.Member.PreCreateSynchronous",
                        ["isworkflowactivity"] = false
                    },
                    new Entity("plugintype", unionPluginTypeId)
                    {
                        ["typename"] = "Abiz.UnionHub.Plugins.Union.PreCreateSynchronous",
                        ["isworkflowactivity"] = false
                    },
                    new Entity("plugintype", customApiTypeId)
                    {
                        ["typename"] = "Abiz.UnionHub.Plugins.GetUnionSummaryApi",
                        ["isworkflowactivity"] = false
                    },
                    new Entity("plugintype", workflowTypeId)
                    {
                        ["typename"] = "Abiz.UnionHub.Plugins.SyncMemberActivity",
                        ["isworkflowactivity"] = true,
                        ["workflowactivitygroupname"] = "Union Hub"
                    },
                    new Entity("plugintype", dpRetrieveTypeId)
                    {
                        ["typename"] = "Abiz.UnionHub.Plugins.DataProvider.Retrieve",
                        ["isworkflowactivity"] = false
                    },
                    new Entity("plugintype", dpRetrieveMultipleTypeId)
                    {
                        ["typename"] = "Abiz.UnionHub.Plugins.DataProvider.RetrieveMultiple",
                        ["isworkflowactivity"] = false
                    }
                ]);
            }
            if (qe.EntityName == "sdkmessageprocessingstep")
            {
                return new EntityCollection(
                [
                    new Entity("sdkmessageprocessingstep", memberStepId)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", memberPluginTypeId),
                        ["name"] = "Member PreCreate",
                        ["stage"] = new OptionSetValue(20),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["filteringattributes"] = "abiz_fullname,abiz_email",
                        ["statecode"] = new OptionSetValue(0),
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Create"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "abiz_member")
                    },
                    new Entity("sdkmessageprocessingstep", unionStepId)
                    {
                        ["plugintypeid"] = new EntityReference("plugintype", unionPluginTypeId),
                        ["name"] = "Union PreCreate",
                        ["stage"] = new OptionSetValue(20),
                        ["mode"] = new OptionSetValue(0),
                        ["rank"] = 1,
                        ["filteringattributes"] = "abiz_code",
                        ["statecode"] = new OptionSetValue(0),
                        ["msg.name"] = new AliasedValue("sdkmessage", "name", "Create"),
                        ["flt.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "abiz_union")
                    }
                ]);
            }
            if (qe.EntityName == "sdkmessageprocessingstepimage")
            {
                return new EntityCollection(
                [
                    new Entity("sdkmessageprocessingstepimage", preImageId)
                    {
                        ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", memberStepId),
                        ["name"] = "PreImage",
                        ["entityalias"] = "PreImage",
                        ["imagetype"] = new OptionSetValue(0),
                        ["attributes"] = "abiz_fullname",
                        ["messagepropertyname"] = "Target"
                    },
                    new Entity("sdkmessageprocessingstepimage", postImageId)
                    {
                        ["sdkmessageprocessingstepid"] = new EntityReference("sdkmessageprocessingstep", unionStepId),
                        ["name"] = "PostImage",
                        ["entityalias"] = "PostImage",
                        ["imagetype"] = new OptionSetValue(1),
                        ["attributes"] = "abiz_code",
                        ["messagepropertyname"] = "id"
                    }
                ]);
            }
            if (qe.EntityName == "customapi")
            {
                return new EntityCollection(
                [
                    new Entity("customapi", customApiId)
                    {
                        ["uniquename"] = "abiz_GetUnionSummary",
                        ["boundentitylogicalname"] = "abiz_union",
                        ["plugintypeid"] = new EntityReference("plugintype", customApiTypeId)
                    }
                ]);
            }
            if (qe.EntityName == "entitydataprovider")
            {
                return new EntityCollection(
                [
                    new Entity("entitydataprovider", dataProviderId)
                    {
                        ["name"] = "Abiz Union Provider",
                        ["datasourcelogicalname"] = "abiz_uniondatasource",
                        ["retrieveplugin"] = dpRetrieveTypeId,
                        ["retrievemultipleplugin"] = dpRetrieveMultipleTypeId
                    }
                ]);
            }
            return new EntityCollection();
        };

        var extracted = PluginReversePipeline.ExtractAssembly(fake.Client, assemblyId);
        var plan = PluginReversePipeline.GenerateScaffoldPlan(extracted, "Abiz.sln", "./src");

        // 1. Duplicate PreCreateSynchronous classes across abiz_member and abiz_union get distinct entity --out folders
        Assert.IsTrue(plan.ItemCommands.Any(c =>
            c.Contains("devkit new-item --type Plugin --name \"PreCreateSynchronous\" --project \"Abiz.UnionHub.Plugins\" --entity \"abiz_member\"") &&
            c.Contains("--out \"Abiz.UnionHub.Plugins/abiz_member\"")));
        Assert.IsTrue(plan.ItemCommands.Any(c =>
            c.Contains("devkit new-item --type Plugin --name \"PreCreateSynchronous\" --project \"Abiz.UnionHub.Plugins\" --entity \"abiz_union\"") &&
            c.Contains("--out \"Abiz.UnionHub.Plugins/abiz_union\"")));

        // 2. Custom API, Workflow, and Virtual Entity Data Provider emit distinct devkit new-item commands
        Assert.IsTrue(plan.ItemCommands.Any(c =>
            c.Contains("devkit new-item --type CustomApi --name \"GetUnionSummaryApi\" --project \"Abiz.UnionHub.Plugins\" --entity \"abiz_union\" --message \"abiz_GetUnionSummary\"")));
        Assert.IsTrue(plan.ItemCommands.Any(c =>
            c.Contains("devkit new-item --type Workflow --name \"SyncMemberActivity\" --project \"Abiz.UnionHub.Plugins\"")));
        Assert.IsTrue(plan.ItemCommands.Any(c =>
            c.Contains("devkit new-item --type DataProvider --project \"Abiz.UnionHub.Plugins\" --datasource \"abiz_uniondatasource\"")));

        // 3. REA-PLUGIN-PLAN.md includes exact filteringAttributes, PreImage/PostImage, .snk confirmation, dotnet build, devkit server, and CustomAPI.PluginTypeId
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_plugin_plan_" + Guid.NewGuid().ToString("N"));
        try
        {
            var mdPath = PluginReversePipeline.SaveReverseWorkspace(extracted, tempDir, "Abiz.sln", targetEnv: "DEV2", targetSolutionName: "abiz_union_hub_unmanaged");
            var md = File.ReadAllText(mdPath);

            StringAssert.Contains(md, "### Standard Plugins (grouped per entity folder)");
            StringAssert.Contains(md, "### Custom APIs");
            StringAssert.Contains(md, "### Custom Workflow Activities");
            StringAssert.Contains(md, "### Virtual Entity Data Providers");
            StringAssert.Contains(md, "--out \"Abiz.UnionHub.Plugins/abiz_member\"");
            StringAssert.Contains(md, "--out \"Abiz.UnionHub.Plugins/abiz_union\"");
            StringAssert.Contains(md, "`filteringAttributes`: `abiz_fullname,abiz_email`");
            StringAssert.Contains(md, "`PreImage` (`PreImage` / `PreImage`): attributes=`abiz_fullname`");
            StringAssert.Contains(md, "`PostImage` (`PostImage` / `PostImage`): attributes=`abiz_code`");
            StringAssert.Contains(md, "automatically generates a fresh `<ProjectName>.snk` strong-name key");
            var sharedIdx = md.IndexOf("devkit new-project --type Shared --name \"Abiz.Shared\" --solution \"Abiz.sln\"", StringComparison.Ordinal);
            var serverIdx = md.IndexOf("devkit new-project --type Server --name \"Abiz.UnionHub.Plugins\" --solution \"Abiz.sln\"", StringComparison.Ordinal);
            Assert.IsTrue(sharedIdx >= 0, "Expected devkit new-project --type Shared in REA-PLUGIN-PLAN.md.");
            Assert.IsTrue(serverIdx > sharedIdx, "Expected devkit new-project --type Shared before --type Server in REA-PLUGIN-PLAN.md.");
            StringAssert.Contains(md, "dotnet build \"Abiz.UnionHub.Plugins/Abiz.UnionHub.Plugins.csproj\" -c Release");
            StringAssert.Contains(md, "devkit server --type servers --json \"DynamicsCrm.DevKit.Cli.json\" --profile \"DEBUG\" --env \"DEV2\"");
            StringAssert.Contains(md, "DEV2");
            StringAssert.Contains(md, "abiz_union_hub_unmanaged");
            StringAssert.Contains(md, "CustomAPI.PluginTypeId");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void ExtractAssembly_WithManagedIdentityBinding_EmitsManagedIdentityInPlanJsonAndMarkdown()
    {
        var assemblyId = Guid.NewGuid();
        var packageId = Guid.NewGuid();
        var miId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        var fakeDll = new byte[] { 0x4D, 0x5A, 0x01, 0x02 };
        var nupkg = BuildSampleNupkg("Abiz.UnionHub.Server2", fakeDll);

        using var fake = new FakeSdkClient();
        fake.OnRetrieve = (entityName, id, _) =>
        {
            if (entityName == "pluginassembly")
            {
                return new Entity("pluginassembly", assemblyId)
                {
                    ["name"] = "Abiz.UnionHub.Server2",
                    ["version"] = "1.0.0.0",
                    ["sourcetype"] = new OptionSetValue(PluginReversePipeline.SourceTypeFileStore),
                    ["isolationmode"] = new OptionSetValue(2),
                    ["packageid"] = new EntityReference("pluginpackage", packageId)
                };
            }
            if (entityName == "pluginpackage")
            {
                return new Entity("pluginpackage", packageId)
                {
                    ["name"] = "abiz_Abiz.UnionHub.Server2",
                    ["content"] = Convert.ToBase64String(nupkg),
                    ["managedidentityid"] = new EntityReference("managedidentity", miId) { Name = "Abiz UnionHub MI" }
                };
            }
            if (entityName == "managedidentity")
            {
                return new Entity("managedidentity", miId)
                {
                    ["name"] = "Abiz UnionHub MI",
                    ["tenantid"] = tenantId,
                    ["applicationid"] = appId
                };
            }
            throw new InvalidOperationException($"Unexpected retrieve: {entityName}");
        };
        fake.OnRetrieveMultiple = _ => new EntityCollection();

        var extracted = PluginReversePipeline.ExtractAssembly(fake.Client, assemblyId);
        Assert.IsNotNull(extracted.ManagedIdentity);
        Assert.AreEqual(miId, extracted.ManagedIdentity.Id);
        Assert.AreEqual("Abiz UnionHub MI", extracted.ManagedIdentity.Name);
        Assert.AreEqual(tenantId, extracted.ManagedIdentity.TenantId);
        Assert.AreEqual(appId, extracted.ManagedIdentity.ApplicationId);
        Assert.AreEqual("package", extracted.ManagedIdentity.TargetType);

        var tempDir = Path.Combine(Path.GetTempPath(), "devkit_plugin_mi_" + Guid.NewGuid().ToString("N"));
        try
        {
            var mdPath = PluginReversePipeline.SaveReverseWorkspace(extracted, tempDir, "Abiz.slnx", targetEnv: "DEV2", targetSolutionName: "abiz_union_hub_unmanaged");
            var planJson = File.ReadAllText(Path.Combine(tempDir, "registration-plan.json"));
            var md = File.ReadAllText(mdPath);

            StringAssert.Contains(planJson, "\"managedIdentity\":");
            StringAssert.Contains(planJson, $"\"id\": \"{miId:D}\"");
            StringAssert.Contains(planJson, "\"name\": \"Abiz UnionHub MI\"");
            StringAssert.Contains(planJson, $"\"tenantId\": \"{tenantId:D}\"");
            StringAssert.Contains(planJson, $"\"applicationId\": \"{appId:D}\"");
            StringAssert.Contains(planJson, "\"targetType\": \"package\"");

            StringAssert.Contains(md, "## 2b. Scaffold Plugin Managed Identity Setup");
            StringAssert.Contains(md, "devkit new-item --type BatFile --name Plugin-Managed-Identity.ps1 --project \"Abiz.UnionHub.Server2\" --env \"DEV2\" --plain");
            StringAssert.Contains(md, "Plugin-Managed-Identity-Config.json");
            StringAssert.Contains(md, "CertificatePassword");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }
}
