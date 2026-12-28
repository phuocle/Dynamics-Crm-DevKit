using DynamicsCrm.DevKit.Cli.Mcp.Tools;
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Ui;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Metadata;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageCommand
{
    [TestClass]
    public class LiveMcpSuite2RegressionTests
    {
        [TestMethod]
        public void SanitizeLabelForUniqueName_StripsVietnameseDiacriticsAndPunctuation()
        {
            Assert.AreEqual("QuyDoiAmDuong", ManageCommandTool.SanitizeLabelForUniqueName("Quy Đổi Âm / Dương"));
            Assert.AreEqual("MyButton", ManageCommandTool.SanitizeLabelForUniqueName("My Button"));
            Assert.AreEqual("New_Action2", ManageCommandTool.SanitizeLabelForUniqueName("New_Action 2!"));
            Assert.AreEqual("Cmd", ManageCommandTool.SanitizeLabelForUniqueName(" / - "));
            Assert.AreEqual("Cmd", ManageCommandTool.SanitizeLabelForUniqueName("   "));
        }

        [TestMethod]
        public void MobileOfflineProfile_MatchesEntityTypeCode_HandlesStringAndIntWithoutInvalidCast()
        {
            var meta = new EntityMetadata { LogicalName = "pll_family_event" };
            typeof(EntityMetadata).GetProperty(nameof(EntityMetadata.ObjectTypeCode))!.SetValue(meta, 10786);

            var stringLogicalItem = new Entity("mobileofflineprofileitem") { ["selectedentitytypecode"] = "pll_family_event" };
            var intCodeItem = new Entity("mobileofflineprofileitem") { ["selectedentitytypecode"] = 10786 };
            var stringCodeItem = new Entity("mobileofflineprofileitem") { ["selectedentitytypecode"] = "10786" };
            var otherItem = new Entity("mobileofflineprofileitem") { ["selectedentitytypecode"] = "account" };

            Assert.IsTrue(MobileOfflineProfileOperations.MatchesEntityTypeCode(stringLogicalItem, meta));
            Assert.IsTrue(MobileOfflineProfileOperations.MatchesEntityTypeCode(intCodeItem, meta));
            Assert.IsTrue(MobileOfflineProfileOperations.MatchesEntityTypeCode(stringCodeItem, meta));
            Assert.IsFalse(MobileOfflineProfileOperations.MatchesEntityTypeCode(otherItem, meta));

            var (tc1, ln1) = MobileOfflineProfileOperations.ReadSelectedEntityTypeCode(stringLogicalItem);
            Assert.IsNull(tc1);
            Assert.AreEqual("pll_family_event", ln1);

            var (tc2, ln2) = MobileOfflineProfileOperations.ReadSelectedEntityTypeCode(intCodeItem);
            Assert.AreEqual(10786, tc2);
            Assert.IsNull(ln2);
        }
    }
}
