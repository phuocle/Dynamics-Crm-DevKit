using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using DynamicsCrm.DevKit.Shared.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Slow.Cli.Boost.D;

/// <summary>
/// The PAC profile file lives in the real LocalApplicationData folder, so every assertion holds whether or not
/// PAC CLI is installed on the machine running the tests (file missing, no matching profile, or profile found).
/// </summary>
[TestClass]
public sealed class FromPacConnectionBuilderBoostTests
{
    private static async Task AssertValidateConsistentAsync(string? profile)
    {
        var builder = new FromPacConnectionBuilder();
        var (isValid, error) = await builder.ValidateAsync(new CrmConnection { PacProfile = profile });
        if (isValid)
            Assert.IsNull(error);
        else
            Assert.IsFalse(string.IsNullOrWhiteSpace(error));
    }

    [TestMethod]
    public Task ValidateAsync_ActiveProfile_IsConsistent() => AssertValidateConsistentAsync(null);

    [TestMethod]
    public Task ValidateAsync_UnknownName_IsConsistent() => AssertValidateConsistentAsync("no-such-profile-" + Guid.NewGuid().ToString("N"));

    [TestMethod]
    public async Task ValidateAsync_UnknownName_ReturnsInvalid()
    {
        var builder = new FromPacConnectionBuilder();
        var (isValid, error) = await builder.ValidateAsync(new CrmConnection { PacProfile = "no-such-profile-" + Guid.NewGuid().ToString("N") });
        Assert.IsFalse(isValid);
        Assert.IsFalse(string.IsNullOrWhiteSpace(error));
    }

    [TestMethod]
    public Task ValidateAsync_OutOfRangeIndex_IsConsistent() => AssertValidateConsistentAsync("99999");

    [TestMethod]
    public Task ValidateAsync_ZeroIndex_IsConsistent() => AssertValidateConsistentAsync("0");

    [TestMethod]
    public Task ValidateAsync_FirstIndex_IsConsistent() => AssertValidateConsistentAsync("1");

    [TestMethod]
    public async Task CreateServiceClientAsync_UnknownProfile_Throws()
    {
        var builder = new FromPacConnectionBuilder();
        var connection = new CrmConnection { PacProfile = "no-such-profile-" + Guid.NewGuid().ToString("N") };
        try
        {
            await builder.CreateServiceClientAsync(connection);
            Assert.Fail("An unknown PAC profile must not connect.");
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is FileNotFoundException)
        {
            Assert.IsFalse(string.IsNullOrWhiteSpace(ex.Message));
        }
    }
}
