#nullable enable
using DynamicsCrm.DevKit.Cli.Commands;
using DynamicsCrm.DevKit.Cli.Models;
using DynamicsCrm.DevKit.Cli.Tasks.Tool;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.ToolCommands;

[TestClass]
public sealed class ToolDocCommandTests
{
    [TestMethod]
    public void ToolDocCommand_ValidateArgs_ChecksRequiredFields()
    {
        Assert.AreEqual("Settings are required.", ToolDocCommand.ValidateArgs(null));
        Assert.AreEqual("--solutions is required.", ToolDocCommand.ValidateArgs(new ToolDocCommandArgs()));
        Assert.AreEqual("--solutions is required.", ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = " , ; " }));
        Assert.AreEqual("--out is required.", ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "MySol" }));
        Assert.AreEqual("--wiki-format must be 'github' or 'azdo'.", ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "MySol", Output = "./docs", WikiFormat = "invalid" }));
        Assert.AreEqual("--org is required when --devops is specified.", ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "MySol", Output = "./docs", DevOps = "AzureDevOps" }));
        Assert.IsNull(ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "MySol", Output = "./docs", TimeZone = "+7", WikiFormat = "github" }));
        Assert.IsNull(ToolDocCommand.ValidateArgs(new ToolDocCommandArgs { Solutions = "Core,WebResources;Plugins", Output = "./docs", WikiFormat = "azdo", CodeFolders = "a;b", DevOps = "GitHub", Org = "phuocle", Project = "repo" }));

        CollectionAssert.AreEqual(new[] { "Core", "WebResources", "Plugins" },
            ToolDocCommand.ParseSolutions(" Core , WebResources ; Plugins , core "));
        Assert.AreEqual("<condition attribute=\"uniquename\" operator=\"eq\" value=\"Core\" />",
            TaskDocumentGenerator.BuildSolutionFilterXml(new[] { "Core" }));
        Assert.AreEqual("<condition attribute=\"uniquename\" operator=\"in\"><value>Core</value><value>WebResources</value></condition>",
            TaskDocumentGenerator.BuildSolutionFilterXml(new[] { "Core", "WebResources" }));
    }

    [TestMethod]
    public void TaskDocumentGenerator_CleanOrphanDocs_RemovesOnlyDevKitOrphansAndStaleIcons()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit-cli-orphans-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var iconsDir = Path.Combine(tempDir, "icons");
        Directory.CreateDirectory(iconsDir);
        try
        {
            var expectedPath = Path.Combine(tempDir, "account.md");
            var orphanPath = Path.Combine(tempDir, "deleted_entity.md");
            var manualPath = Path.Combine(tempDir, "MANUAL_NOTES.md");
            var keptIconPath = Path.Combine(iconsDir, "account.svg");
            var staleIconPath = Path.Combine(iconsDir, "deleted_entity.svg");

            File.WriteAllText(expectedPath, "# Account\r\n>***This file modified on:*** ```2026-Dec-23 12:00:00```");
            File.WriteAllText(orphanPath, "# Deleted\r\n>***This file modified on:*** ```2026-Dec-23 12:00:00```");
            File.WriteAllText(manualPath, "# Hand-written architecture notes\r\nDo not delete.\r\n");
            File.WriteAllText(keptIconPath, "<svg/>");
            File.WriteAllText(staleIconPath, "<svg/>");

            var expected = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase) { "account.md" };
            var cleaned = TaskDocumentGenerator.CleanOrphanDocs(tempDir, expected, new[] { "icons/account.svg" });

            CollectionAssert.AreEqual(new[] { "deleted_entity.md", "icons/deleted_entity.svg" }, cleaned);
            Assert.IsFalse(File.Exists(orphanPath), "DevKit-generated orphan .md should be deleted automatically.");
            Assert.IsFalse(File.Exists(staleIconPath), "Stale entity icon should be deleted automatically.");
            Assert.IsTrue(File.Exists(expectedPath));
            Assert.IsTrue(File.Exists(keptIconPath));
            Assert.IsTrue(File.Exists(manualPath), "User-authored file must never be deleted.");
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void ToolDocCodeCommand_Validate_ChecksRequiredAndDevOpsOrg()
    {
        Assert.AreEqual("Settings are required.", ToolDocCodeCommand.Validate(null));
        Assert.AreEqual("--folders is required.", ToolDocCodeCommand.Validate(new ToolDocCodeCommandArgs()));
        Assert.AreEqual("--folders is required.", ToolDocCodeCommand.Validate(new ToolDocCodeCommandArgs { Folders = " ; " }));
        Assert.AreEqual("--out is required.", ToolDocCodeCommand.Validate(new ToolDocCodeCommandArgs { Folders = "./bin" }));
        Assert.AreEqual("--org is required when --devops is specified.",
            ToolDocCodeCommand.Validate(new ToolDocCodeCommandArgs { Folders = "./bin", Output = "./docs", DevOps = "AzureDevOps" }));
        Assert.IsNull(ToolDocCodeCommand.Validate(new ToolDocCodeCommandArgs { Folders = "./bin", Output = "./docs" }));
        Assert.IsNull(ToolDocCodeCommand.Validate(new ToolDocCodeCommandArgs { Folders = "./bin1;./bin2", Output = "./docs", DevOps = "GitHub", Org = "phuocle", Project = "repo" }));

        CollectionAssert.AreEqual(new[] { "a", "b" }, ToolDocCodeCommand.ParseFolders(" a ; b ; A "));
    }

    [TestMethod]
    public async Task ToolDocCodeCommand_ExecuteAsync_ValidatesAndRunsOffline()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "devkit-cli-tooldoccode-" + Guid.NewGuid().ToString("N"));
        var dir1 = Path.Combine(tempDir, "f1");
        var dir2 = Path.Combine(tempDir, "f2");
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);
        try
        {
            var cmd = new ToolDocCodeCommand();
            var invalid = await cmd.ExecuteAsync(null!, new ToolDocCodeCommandArgs(), default);
            Assert.AreEqual(ExitCodes.ValidationError, invalid);

            var missing = await cmd.ExecuteAsync(null!, new ToolDocCodeCommandArgs
            {
                Folders = Path.Combine(tempDir, "missing"),
                Output = Path.Combine(tempDir, "out")
            }, default);
            Assert.AreEqual(ExitCodes.RuntimeError, missing);

            var ok = await cmd.ExecuteAsync(null!, new ToolDocCodeCommandArgs
            {
                Folders = $"{dir1};{dir2}",
                Output = Path.Combine(tempDir, "out")
            }, default);
            Assert.AreEqual(ExitCodes.Success, ok);
            Assert.IsTrue(Directory.Exists(Path.Combine(tempDir, "out")));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void DevOpsLinkBuilder_AllPlatforms()
    {
        Assert.IsNull(DevOpsLinkBuilder.BuildWorkItemUrl(null, "o", "p", "1"));
        Assert.IsNull(DevOpsLinkBuilder.BuildWorkItemUrl("  ", "o", "p", "1"));
        Assert.AreEqual("https://dev.azure.com/org/my%20project/_workitems/edit/42",
            DevOpsLinkBuilder.BuildWorkItemUrl("AzureDevOps", "org", "my project", "42"));
        Assert.AreEqual("https://github.com/org/repo/issues/7",
            DevOpsLinkBuilder.BuildWorkItemUrl("github", "org", "repo", "7"));
        Assert.AreEqual("https://myorg.atlassian.net/browse/KEY-3",
            DevOpsLinkBuilder.BuildWorkItemUrl("Jira", "myorg", "p", "KEY-3"));
        Assert.IsNull(DevOpsLinkBuilder.BuildWorkItemUrl("custom", "  ", "p", "9"));
        Assert.AreEqual("https://track/x/9", DevOpsLinkBuilder.BuildWorkItemUrl("custom", "https://track/x/{id}", "p", "9"));
        Assert.AreEqual("https://track/9", DevOpsLinkBuilder.BuildWorkItemUrl("custom", "https://track", "p", "9"));
        Assert.IsNull(DevOpsLinkBuilder.BuildWorkItemUrl("unknown", "o", "p", "1"));
    }

    [TestMethod]
    public void DocumentMetadataExtensions_FormattingAndFiltering()
    {
        Label? nullLabel = null;
        Assert.IsNull(nullLabel.ToWikiString());
        Assert.IsNull(new Label().ToWikiString());

        var lbl = new Label("  hello\r\nworld\nagain  ", 1033)
        {
            UserLocalizedLabel = new LocalizedLabel("  hello\r\nworld\nagain  ", 1033)
        };
        Assert.AreEqual("hello. world. again", lbl.ToWikiString());
        Assert.AreEqual("2026-Jan-02 03:04:05", new DateTime(2026, 1, 2, 3, 4, 5).ToWikiString());
        Assert.AreEqual("✅", ((bool?)true).ToWikiBooleanString());
        Assert.AreEqual("⬜", ((bool?)null).ToWikiBooleanString());
        Assert.AreEqual("✅", new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.ApplicationRequired).ToWikiBooleanString());
        Assert.AreEqual("🔳", new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.Recommended).ToWikiBooleanString());
        Assert.AreEqual("⬜", new AttributeRequiredLevelManagedProperty(AttributeRequiredLevel.None).ToWikiBooleanString());
        Assert.AreEqual(string.Empty, ((AttributeTypeCode?)null).ToWikiOptionSetString());
        Assert.AreEqual("String", ((AttributeTypeCode?)AttributeTypeCode.String).ToWikiOptionSetString());

        var standard = new EntityMetadata { TableType = "Standard" };
        Assert.AreEqual("Standard", standard.GetEntityTypeName());
        Assert.AreEqual("None", standard.GetOwnershipTypeName());
        Assert.AreEqual("None", standard.GetShortOwnershipName());
        Assert.AreEqual("System", standard.GetEntitySummaryType());

        var elastic = new EntityMetadata { TableType = "Elastic", OwnershipType = OwnershipTypes.OrganizationOwned };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsCustomEntity))!.SetValue(elastic, (bool?)true);
        Assert.AreEqual("Elastic", elastic.GetEntityTypeName());
        Assert.AreEqual("Org", elastic.GetShortOwnershipName());
        Assert.AreEqual("Custom · Elastic", elastic.GetEntitySummaryType());

        var virt = new EntityMetadata { TableType = "Standard", OwnershipType = OwnershipTypes.UserOwned };
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.IsCustomEntity))!.SetValue(virt, (bool?)true);
        typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.DataProviderId))!.SetValue(virt, Guid.NewGuid());
        Assert.AreEqual("Virtual", virt.GetEntityTypeName());
        Assert.AreEqual("User", virt.GetShortOwnershipName());
        Assert.AreEqual("Custom · Virtual", virt.GetEntitySummaryType());

        var attrs = new AttributeMetadata[]
        {
            new StringAttributeMetadata { LogicalName = "zeta", SchemaName = "Zeta" },
            new StringAttributeMetadata { LogicalName = "createdby", SchemaName = "CreatedBy" },
            new StringAttributeMetadata { LogicalName = "foo_rollup_date", SchemaName = "FooRollupDate" },
            new StringAttributeMetadata { LogicalName = "alpha", SchemaName = "Alpha" }
        };
        Assert.AreEqual("alpha|zeta", string.Join("|", attrs.ToWikiAttributes().Select(a => a.LogicalName)));
        Assert.AreEqual(new DateTime(2026, 1, 2, 7, 0, 0), new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc).UtcToUserLocal(TimeSpan.FromHours(7)));
    }
}
