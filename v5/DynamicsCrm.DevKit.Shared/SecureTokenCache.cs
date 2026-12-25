using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensions.Msal;

namespace DynamicsCrm.DevKit.Shared
{
    /// <summary>
    /// Cross-platform secure token cache backed by <see cref="MsalCacheHelper"/>.
    /// Uses DPAPI on Windows, Keychain on macOS, and LibSecret/keyring on Linux
    /// (with a safe unprotected-file fallback for headless containers without a keyring).
    /// </summary>
    public class SecureTokenCache
    {
        private const string MacKeyChainServiceName = "DynamicsCrm.DevKit";
        private const string MacKeyChainAccountName = "MSALTokenCache";
        private const string LinuxKeyRingSchemaName = "com.dynamicscrm.devkit.tokencache";
        private const string LinuxKeyRingSecretLabel = "MSAL token cache for DynamicsCrm.DevKit";

        private readonly string _cacheLocation;

        public SecureTokenCache()
            : this(GetDefaultCacheDirectory())
        {
        }

        public SecureTokenCache(string cacheLocation)
        {
            _cacheLocation = string.IsNullOrWhiteSpace(cacheLocation)
                ? GetDefaultCacheDirectory()
                : cacheLocation;

            if (!Directory.Exists(_cacheLocation))
            {
                Directory.CreateDirectory(_cacheLocation);
            }
        }

        /// <summary>
        /// Gets the default cross-platform token cache directory.
        /// Windows: %LOCALAPPDATA%\DynamicsCrmDevKit\TokenCache
        /// Linux/macOS: $XDG_DATA_HOME/DynamicsCrmDevKit/TokenCache or $HOME/.local/share/DynamicsCrmDevKit/TokenCache
        /// </summary>
        public static string GetDefaultCacheDirectory()
        {
            return GetDefaultCacheDirectory(
                RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
                Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }

        /// <summary>
        /// Resolves the token cache directory from explicit platform inputs.
        /// Exposed for deterministic cross-platform unit testing.
        /// </summary>
        public static string GetDefaultCacheDirectory(
            bool isWindows,
            string localAppData,
            string xdgDataHome,
            string homeDirectory)
        {
            if (isWindows)
            {
                return Path.Combine(
                    localAppData ?? string.Empty,
                    "DynamicsCrmDevKit",
                    "TokenCache");
            }

            if (!string.IsNullOrWhiteSpace(xdgDataHome))
            {
                return Path.Combine(
                    xdgDataHome.Trim(),
                    "DynamicsCrmDevKit",
                    "TokenCache");
            }

            if (!string.IsNullOrWhiteSpace(homeDirectory))
            {
                return Path.Combine(
                    homeDirectory.Trim(),
                    ".local",
                    "share",
                    "DynamicsCrmDevKit",
                    "TokenCache");
            }

            return Path.Combine(
                localAppData ?? string.Empty,
                "DynamicsCrmDevKit",
                "TokenCache");
        }

        /// <summary>
        /// Builds <see cref="StorageCreationProperties"/> for cross-platform MSAL token caching.
        /// </summary>
        public static StorageCreationProperties BuildStorageProperties(
            string cacheFileName,
            string cacheDirectory,
            bool useLinuxUnprotectedFallback = false)
        {
            var builder = new StorageCreationPropertiesBuilder(cacheFileName, cacheDirectory)
                .WithMacKeyChain(MacKeyChainServiceName, MacKeyChainAccountName);

            if (useLinuxUnprotectedFallback)
            {
                builder = builder.WithLinuxUnprotectedFile();
            }
            else
            {
                builder = builder.WithLinuxKeyring(
                    schemaName: LinuxKeyRingSchemaName,
                    collection: MsalCacheHelper.LinuxKeyRingDefaultCollection,
                    secretLabel: LinuxKeyRingSecretLabel,
                    attribute1: new KeyValuePair<string, string>("Version", "1"),
                    attribute2: new KeyValuePair<string, string>("ProductGroup", "DynamicsCrm.DevKit"));
            }

            return builder.Build();
        }

        /// <summary>
        /// Gets whether the last cache helper initialization fell back to an unprotected file on headless Linux.
        /// </summary>
        public bool UsedUnprotectedFallback { get; private set; }

        /// <summary>
        /// Register this cache with MSAL PublicClientApplication synchronously.
        /// Enables token persistence and silent acquisition across platforms.
        /// </summary>
        public void RegisterCache(IPublicClientApplication app, string connectionName)
        {
#pragma warning disable VSTHRD002
            RegisterCacheAsync(app, connectionName).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        }

        /// <summary>
        /// Register this cache with MSAL PublicClientApplication asynchronously.
        /// Enables token persistence and silent acquisition across platforms.
        /// </summary>
        public async Task RegisterCacheAsync(IPublicClientApplication app, string connectionName)
        {
            if (app == null) throw new ArgumentNullException(nameof(app));

            try
            {
                var cacheHelper = await CreateCacheHelperAsync(connectionName).ConfigureAwait(false);
                cacheHelper.RegisterCache(app.UserTokenCache);
            }
            catch
            {
                // Fallback to manual callbacks if MsalCacheHelper cannot initialize in this environment
                app.UserTokenCache.SetBeforeAccess(notificationArgs =>
                {
                    var cacheData = LoadCacheData(connectionName);
                    if (cacheData != null)
                    {
                        notificationArgs.TokenCache.DeserializeMsalV3(cacheData);
                    }
                });

                app.UserTokenCache.SetAfterAccess(notificationArgs =>
                {
                    if (notificationArgs.HasStateChanged)
                    {
                        var cacheData = notificationArgs.TokenCache.SerializeMsalV3();
                        SaveCacheData(connectionName, cacheData);
                    }
                });
            }
        }

        private async Task<MsalCacheHelper> CreateCacheHelperAsync(string connectionName)
        {
            if (!Directory.Exists(_cacheLocation))
            {
                Directory.CreateDirectory(_cacheLocation);
            }

            var cacheFileName = GetCacheFileName(connectionName);
            UsedUnprotectedFallback = false;

            try
            {
                var storageProperties = BuildStorageProperties(cacheFileName, _cacheLocation, useLinuxUnprotectedFallback: false);
                var cacheHelper = await MsalCacheHelper.CreateAsync(storageProperties).ConfigureAwait(false);
                cacheHelper.VerifyPersistence();
                return cacheHelper;
            }
            catch (MsalCachePersistenceException)
            {
                // Headless Linux containers without libsecret/D-Bus keyring fall back to an unprotected file.
                var fallbackProperties = BuildStorageProperties(cacheFileName, _cacheLocation, useLinuxUnprotectedFallback: true);
                var fallbackHelper = await MsalCacheHelper.CreateAsync(fallbackProperties).ConfigureAwait(false);
                UsedUnprotectedFallback = true;
                try
                {
                    await Console.Error.WriteLineAsync(
                        "[DevKit Warning] OS keyring is unavailable; falling back to unprotected MSAL token cache file.").ConfigureAwait(false);
                }
                catch { /* best-effort warning */ }
                return fallbackHelper;
            }
        }

        private byte[] LoadCacheData(string connectionName)
        {
            var cacheFile = GetCacheFilePath(connectionName);
            if (!File.Exists(cacheFile)) return null;

            try
            {
#pragma warning disable VSTHRD002
                var cacheHelper = CreateCacheHelperAsync(connectionName).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
                var data = cacheHelper.LoadUnencryptedTokenCache();
                return data != null && data.Length > 0 ? data : null;
            }
            catch
            {
                // Cache corrupted or inaccessible, return null to force re-auth
                return null;
            }
        }

        private void SaveCacheData(string connectionName, byte[] data)
        {
            try
            {
#pragma warning disable VSTHRD002
                var cacheHelper = CreateCacheHelperAsync(connectionName).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
                cacheHelper.SaveUnencryptedTokenCache(data);
            }
            catch
            {
                // Log error but don't fail - token will just not be cached
            }
        }

        private static readonly char[] CrossPlatformInvalidFileNameChars =
            System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Distinct(
                System.Linq.Enumerable.Concat(Path.GetInvalidFileNameChars(), new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' })));

        private string GetCacheFileName(string connectionName)
        {
            var safeFileName = string.Join("_",
                (connectionName ?? "default").Split(CrossPlatformInvalidFileNameChars));
            return $"{safeFileName}.msalcache";
        }

        private string GetCacheFilePath(string connectionName)
        {
            return Path.Combine(_cacheLocation, GetCacheFileName(connectionName));
        }

        /// <summary>
        /// Clear all cached tokens. Use for logout or troubleshooting.
        /// </summary>
        public void ClearAll()
        {
            try
            {
                if (Directory.Exists(_cacheLocation))
                {
                    Directory.Delete(_cacheLocation, true);
                }
            }
            catch { /* best-effort cache directory cleanup — may be locked or already deleted */ }
        }

        /// <summary>
        /// Clear token for a specific connection.
        /// </summary>
        public void Clear(string connectionName)
        {
            try
            {
                var cacheFile = GetCacheFilePath(connectionName);
                if (File.Exists(cacheFile))
                {
                    File.Delete(cacheFile);
                }
            }
            catch { /* best-effort token cache file cleanup — may be locked or already deleted */ }
        }

        /// <summary>
        /// Check if a token cache exists for the connection.
        /// </summary>
        public bool HasCache(string connectionName)
        {
            var cacheFile = GetCacheFilePath(connectionName);
            return File.Exists(cacheFile);
        }

        /// <summary>
        /// Get the cache location for diagnostic purposes.
        /// </summary>
        public string GetCacheLocation() => _cacheLocation;
    }
}
