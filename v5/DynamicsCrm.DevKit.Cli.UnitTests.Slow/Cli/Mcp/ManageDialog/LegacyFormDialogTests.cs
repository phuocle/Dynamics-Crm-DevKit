using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Mcp.ManageForm;

public sealed partial class ManageFormFakeXrmEasyFullCoverageTests
{
    [TestMethod]
    public async Task LegacyFormDialogIsNotATableCreate()
    {
        var tool = NewTool();
        StringAssert.Contains(Text(await tool.manage_form(null!, "list", form_type: 8)), "entity_name is required");
        StringAssert.Contains(Text(await tool.manage_form(null!, "create", "account", form_name: "Test", form_type: 8, formxml: ValidFormXml)), "requires form_type=2");
    }
}
