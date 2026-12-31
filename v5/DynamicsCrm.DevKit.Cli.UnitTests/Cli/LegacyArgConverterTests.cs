using DynamicsCrm.DevKit.Cli;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli;

[TestClass]
public class LegacyArgConverterTests
{
    #region IsLegacyFormat Tests

    [TestMethod]
    public void IsLegacyFormat_SlashColonArgs_ReturnsTrue()
    {
        var args = new[] { "/type:generators", "/json:cli.json" };

        Assert.IsTrue(LegacyArgConverter.IsLegacyFormat(args));
    }

    [TestMethod]
    public void IsLegacyFormat_DoubleDashArgs_ReturnsFalse()
    {
        var args = new[] { "generator", "--json", "cli.json", "--profile", "PROD" };

        Assert.IsFalse(LegacyArgConverter.IsLegacyFormat(args));
    }

    [TestMethod]
    public void IsLegacyFormat_EmptyArgs_ReturnsFalse()
    {
        var args = new string[] { };

        Assert.IsFalse(LegacyArgConverter.IsLegacyFormat(args));
    }

    #endregion

    #region Removed --sdk-login Tests

    [TestMethod]
    public void SdkLogin_Removed_DoesNotEmitSdkLoginFlag()
    {
        var args = new[] { "/type:generators", "/json:cli.json", "/sdklogin:yes" };

        var result = LegacyArgConverter.Convert(args);

        CollectionAssert.DoesNotContain(result, "--sdk-login");
    }

    #endregion

    #region Full Conversion Tests

    [TestMethod]
    public void Convert_LegacyGeneratorArgs_ProducesValidCommandLine()
    {
        var args = new[]
        {
            "/type:generators",
            "/json:DynamicsCrm.DevKit.Cli.json",
            "/profile:JsForm"
        };

        var result = LegacyArgConverter.Convert(args);

        Assert.AreEqual("generator", result[0]);
        CollectionAssert.Contains(result, "--json");
        CollectionAssert.Contains(result, "DynamicsCrm.DevKit.Cli.json");
        CollectionAssert.Contains(result, "--profile");
        CollectionAssert.Contains(result, "JsForm");
    }

    [TestMethod]
    public void Convert_ModernArgs_ReturnedAsIs()
    {
        var args = new[] { "server", "--conn", "AuthType=Office365;Url=https://org.crm.dynamics.com", "--json", "cli.json" };

        var result = LegacyArgConverter.Convert(args);

        CollectionAssert.AreEqual(args, result);
    }

    #endregion
}
