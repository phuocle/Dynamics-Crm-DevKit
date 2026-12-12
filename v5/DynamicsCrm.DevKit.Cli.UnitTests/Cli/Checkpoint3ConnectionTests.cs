using DynamicsCrm.DevKit.Shared;
using DynamicsCrm.DevKit.Shared.ConnectionBuilder;
using Microsoft.Identity.Client;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli;

[TestClass]
public sealed class Checkpoint3ConnectionTests
{
    private static readonly BindingFlags StaticPrivate = BindingFlags.NonPublic | BindingFlags.Static;

    // ── PacProfileHelper cross-platform directory resolution ───────────

    [TestMethod]
    public void PacProfileHelper_GetPacCacheDirectory_Windows_UsesLocalAppData()
    {
        var dir = PacProfileHelper.GetPacCacheDirectory(
            isWindows: true,
            localAppData: @"C:\Users\dev\AppData\Local",
            xdgDataHome: "/ignored/xdg",
            homeDirectory: "/ignored/home");

        Assert.AreEqual(Path.Combine(@"C:\Users\dev\AppData\Local", "Microsoft", "PowerAppsCLI"), dir);
    }

    [TestMethod]
    public void PacProfileHelper_GetPacCacheDirectory_Unix_RespectsXdgDataHome()
    {
        var dir = PacProfileHelper.GetPacCacheDirectory(
            isWindows: false,
            localAppData: "/ignored/local",
            xdgDataHome: "/custom/xdg-data",
            homeDirectory: "/home/dev");

        Assert.AreEqual(Path.Combine("/custom/xdg-data", "Microsoft", "PowerAppsCLI"), dir);
    }

    [TestMethod]
    public void PacProfileHelper_GetPacCacheDirectory_Unix_FallsBackToHomeLocalShare()
    {
        var dir = PacProfileHelper.GetPacCacheDirectory(
            isWindows: false,
            localAppData: "/ignored/local",
            xdgDataHome: "   ",
            homeDirectory: "/home/dev");

        Assert.AreEqual(Path.Combine("/home/dev", ".local", "share", "Microsoft", "PowerAppsCLI"), dir);
    }

    [TestMethod]
    public void PacProfileHelper_GetPacCacheDirectory_Unix_FallsBackToLocalAppDataWhenHomeMissing()
    {
        var dir = PacProfileHelper.GetPacCacheDirectory(
            isWindows: false,
            localAppData: "/fallback/local",
            xdgDataHome: null,
            homeDirectory: null);

        Assert.AreEqual(Path.Combine("/fallback/local", "Microsoft", "PowerAppsCLI"), dir);
    }

    [TestMethod]
    public void PacProfileHelper_ProfilesPath_UsesGetPacCacheDirectory()
    {
        var expected = Path.Combine(PacProfileHelper.GetPacCacheDirectory(), "authprofiles_v2.json");
        Assert.AreEqual(expected, PacProfileHelper.ProfilesPath);
    }

    // ── FromPacConnectionBuilder non-ClientSecret SPN diagnostics ──────

    [TestMethod]
    public void FromPacConnectionBuilder_DetectUnsupportedApplicationProfileReason_Certificate_RecommendsNativeAuth()
    {
        var (profileData, detectMethod) = CreatePacProfileData(
            name: "SPN-Cert",
            user: "11111111-1111-1111-1111-111111111111",
            resource: "https://org.crm.dynamics.com",
            certThumbprint: "ABCDEF1234567890");

        var reason = (string?)detectMethod.Invoke(null, new[] { profileData });
        Assert.IsNotNull(reason);
        StringAssert.Contains(reason, "--auth Certificate");
        StringAssert.Contains(reason, "pac.spn.cache.dat");
    }

    [TestMethod]
    public void FromPacConnectionBuilder_DetectUnsupportedApplicationProfileReason_ManagedIdentity_RecommendsNativeAuth()
    {
        var (profileData, detectMethod) = CreatePacProfileData(
            name: "SPN-MI",
            user: "11111111-1111-1111-1111-111111111111",
            resource: "https://org.crm.dynamics.com",
            useManagedIdentity: true);

        var reason = (string?)detectMethod.Invoke(null, new[] { profileData });
        Assert.IsNotNull(reason);
        StringAssert.Contains(reason, "--auth ManagedIdentity");
    }

    [TestMethod]
    public void FromPacConnectionBuilder_DetectUnsupportedApplicationProfileReason_Federated_RecommendsNativeAuth()
    {
        var (profileData, detectMethod) = CreatePacProfileData(
            name: "SPN-OIDC",
            user: "11111111-1111-1111-1111-111111111111",
            resource: "https://org.crm.dynamics.com",
            useFederated: true);

        var reason = (string?)detectMethod.Invoke(null, new[] { profileData });
        Assert.IsNotNull(reason);
        StringAssert.Contains(reason, "--auth WorkloadIdentity");
    }

    [TestMethod]
    public void FromPacConnectionBuilder_BuildUnsupportedApplicationProfileError_ExplainsAlternatives()
    {
        var (profileData, _) = CreatePacProfileData(
            name: "SPN-Unknown",
            user: "11111111-1111-1111-1111-111111111111",
            resource: "https://org.crm.dynamics.com");

        var method = typeof(FromPacConnectionBuilder).GetMethod("BuildUnsupportedApplicationProfileError", StaticPrivate);
        Assert.IsNotNull(method);

        var missingCacheMsg = (string)method.Invoke(null, new object[] { profileData, true })!;
        StringAssert.Contains(missingCacheMsg, "pac.spn.cache.dat");
        StringAssert.Contains(missingCacheMsg, "--auth Certificate");
        StringAssert.Contains(missingCacheMsg, "--auth ManagedIdentity");
        StringAssert.Contains(missingCacheMsg, "--auth WorkloadIdentity");

        var missingEntryMsg = (string)method.Invoke(null, new object[] { profileData, false })!;
        StringAssert.Contains(missingEntryMsg, "does not contain a client secret");
        StringAssert.Contains(missingEntryMsg, "SPN-Unknown");
    }

    // ── SecureTokenCache cross-platform MsalCacheHelper ────────────────

    [TestMethod]
    public void SecureTokenCache_GetDefaultCacheDirectory_MapsAllPlatforms()
    {
        var win = SecureTokenCache.GetDefaultCacheDirectory(
            isWindows: true,
            localAppData: @"C:\Users\dev\AppData\Local",
            xdgDataHome: "/ignored",
            homeDirectory: "/ignored");
        Assert.AreEqual(Path.Combine(@"C:\Users\dev\AppData\Local", "DynamicsCrmDevKit", "TokenCache"), win);

        var xdg = SecureTokenCache.GetDefaultCacheDirectory(
            isWindows: false,
            localAppData: "/ignored",
            xdgDataHome: "/xdg/data",
            homeDirectory: "/home/dev");
        Assert.AreEqual(Path.Combine("/xdg/data", "DynamicsCrmDevKit", "TokenCache"), xdg);

        var home = SecureTokenCache.GetDefaultCacheDirectory(
            isWindows: false,
            localAppData: "/ignored",
            xdgDataHome: null,
            homeDirectory: "/home/dev");
        Assert.AreEqual(Path.Combine("/home/dev", ".local", "share", "DynamicsCrmDevKit", "TokenCache"), home);
    }

    [TestMethod]
    public void SecureTokenCache_BuildStorageProperties_ConfiguresKeyringAndUnprotectedFallback()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DevKitCp3CacheProps", Guid.NewGuid().ToString("N"));

        var keyringProps = SecureTokenCache.BuildStorageProperties("conn1.msalcache", tempDir, useLinuxUnprotectedFallback: false);
        Assert.AreEqual("conn1.msalcache", keyringProps.CacheFileName);
        Assert.AreEqual(tempDir, keyringProps.CacheDirectory);
        Assert.AreEqual("DynamicsCrm.DevKit", keyringProps.MacKeyChainServiceName);
        Assert.AreEqual("MSALTokenCache", keyringProps.MacKeyChainAccountName);
        Assert.AreEqual("com.dynamicscrm.devkit.tokencache", keyringProps.KeyringSchemaName);

        var fallbackProps = SecureTokenCache.BuildStorageProperties("conn1.msalcache", tempDir, useLinuxUnprotectedFallback: true);
        Assert.AreEqual("conn1.msalcache", fallbackProps.CacheFileName);
        Assert.AreEqual(tempDir, fallbackProps.CacheDirectory);
        Assert.IsTrue(string.IsNullOrEmpty(fallbackProps.KeyringSchemaName));
    }

    [TestMethod]
    public async Task SecureTokenCache_RegisterCacheAsync_WorksWithCustomDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "DevKitCp3CacheAsync", Guid.NewGuid().ToString("N"));
        try
        {
            var cache = new SecureTokenCache(tempDir);
            Assert.AreEqual(tempDir, cache.GetCacheLocation());
            Assert.IsTrue(Directory.Exists(tempDir));

            var app = PublicClientApplicationBuilder.Create(Guid.NewGuid().ToString()).Build();
            await cache.RegisterCacheAsync(app, "cp3-test-conn");

            Assert.IsNotNull(app.UserTokenCache);
            cache.ClearAll();
            Assert.IsFalse(Directory.Exists(tempDir));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    // ── VSIX Parity & ProjectEnvironment Contract ──────────────────────

    [TestMethod]
    public void VsixParity_RegistryExposesExactly8SupportedTypesIncludingCertificateAndDefaultAzure()
    {
        var vsixTypes = ConnectionTypeRegistry.GetSupportedTypes(vsixOnly: true)
            .Select(t => t.Type)
            .ToList();

        Assert.AreEqual(8, vsixTypes.Count);
        CollectionAssert.Contains(vsixTypes, ConnectionType.FromPac);
        CollectionAssert.Contains(vsixTypes, ConnectionType.ClientSecret);
        CollectionAssert.Contains(vsixTypes, ConnectionType.Certificate);
        CollectionAssert.Contains(vsixTypes, ConnectionType.DefaultAzure);
        CollectionAssert.Contains(vsixTypes, ConnectionType.Interactive);
        CollectionAssert.Contains(vsixTypes, ConnectionType.DeviceCode);
        CollectionAssert.Contains(vsixTypes, ConnectionType.OAuth);
        CollectionAssert.Contains(vsixTypes, ConnectionType.AD);
        CollectionAssert.DoesNotContain(vsixTypes, ConnectionType.ManagedIdentity);
        CollectionAssert.DoesNotContain(vsixTypes, ConnectionType.WorkloadIdentity);
    }

    [TestMethod]
    public void ProjectEnvironment_ConnectionKeys_IncludeAllCertificateAndTenantKeys()
    {
        CollectionAssert.Contains(ProjectEnvironment.ConnectionKeys, ProjectEnvironment.TenantId);
        CollectionAssert.Contains(ProjectEnvironment.ConnectionKeys, ProjectEnvironment.CertThumbprint);
        CollectionAssert.Contains(ProjectEnvironment.ConnectionKeys, ProjectEnvironment.CertPath);
        CollectionAssert.Contains(ProjectEnvironment.ConnectionKeys, ProjectEnvironment.CertPassword);
        CollectionAssert.Contains(ProjectEnvironment.ConnectionKeys, ProjectEnvironment.CertStore);
    }

    // ── Helpers ────────────────────────────────────────────────────────

    private static (object ProfileData, MethodInfo DetectMethod) CreatePacProfileData(
        string name,
        string user,
        string resource,
        string? certThumbprint = null,
        string? certDiskPath = null,
        bool? useManagedIdentity = null,
        bool? useFederated = null)
    {
        var pacProfileDataType = typeof(FromPacConnectionBuilder).GetNestedType("PacProfileData", BindingFlags.NonPublic);
        Assert.IsNotNull(pacProfileDataType);

        var profileData = Activator.CreateInstance(pacProfileDataType)!;
        pacProfileDataType.GetProperty("Name")!.SetValue(profileData, name);
        pacProfileDataType.GetProperty("User")!.SetValue(profileData, user);
        pacProfileDataType.GetProperty("Resource")!.SetValue(profileData, resource);
        pacProfileDataType.GetProperty("ProfileType")!.SetValue(profileData, 1);
        pacProfileDataType.GetProperty("CertificateThumbprint")!.SetValue(profileData, certThumbprint);
        pacProfileDataType.GetProperty("CertificateDiskPath")!.SetValue(profileData, certDiskPath);
        pacProfileDataType.GetProperty("UseManagedIdentity")!.SetValue(profileData, useManagedIdentity);
        pacProfileDataType.GetProperty("UseFederated")!.SetValue(profileData, useFederated);

        var detectMethod = typeof(FromPacConnectionBuilder).GetMethod("DetectUnsupportedApplicationProfileReason", StaticPrivate);
        Assert.IsNotNull(detectMethod);

        return (profileData, detectMethod);
    }
}
