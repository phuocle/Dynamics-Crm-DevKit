using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace DynamicsCrm.DevKit.Shared.ConnectionBuilder
{
    /// <summary>
    /// Information about a PAC CLI authentication profile.
    /// </summary>
    public class PacProfileInfo
    {
        public int Index { get; set; }

        /// <summary>
        /// Profile name used for selection.
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// User-friendly display name.
        /// </summary>
        public string FriendlyName { get; set; }

        /// <summary>
        /// Environment URL (Resource).
        /// </summary>
        public string Resource { get; set; }

        public string Identifier => !string.IsNullOrWhiteSpace(Name) ? Name : Index.ToString();

        public string ConnectionName => !string.IsNullOrWhiteSpace(Name)
            ? Name
            : !string.IsNullOrWhiteSpace(FriendlyName)
                ? FriendlyName
                : !string.IsNullOrWhiteSpace(Resource)
                    ? new Uri(Resource).Host
                    : $"PAC Profile {Index}";

        /// <summary>
        /// Display text for ComboBox.
        /// </summary>
        public string DisplayText => $"[{Index}] {ConnectionName} ({Resource ?? "no env"})";

        public override string ToString() => DisplayText;
    }

    /// <summary>
    /// Helper class to load PAC CLI profiles from the local file system.
    /// </summary>
    public static class PacProfileHelper
    {
        /// <summary>
        /// Gets the cross-platform directory where PAC CLI stores its authentication profiles and token cache.
        /// Windows: %LOCALAPPDATA%\Microsoft\PowerAppsCLI
        /// Linux/macOS: $XDG_DATA_HOME/Microsoft/PowerAppsCLI or $HOME/.local/share/Microsoft/PowerAppsCLI
        /// </summary>
        public static string GetPacCacheDirectory()
        {
            return GetPacCacheDirectory(
                RuntimeInformation.IsOSPlatform(OSPlatform.Windows),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
                Environment.GetEnvironmentVariable("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        }

        /// <summary>
        /// Resolves the PAC CLI cache directory from explicit platform inputs.
        /// Exposed for deterministic cross-platform unit testing.
        /// </summary>
        public static string GetPacCacheDirectory(
            bool isWindows,
            string localAppData,
            string xdgDataHome,
            string homeDirectory)
        {
            if (isWindows)
            {
                return Path.Combine(
                    localAppData ?? string.Empty,
                    "Microsoft",
                    "PowerAppsCLI");
            }

            if (!string.IsNullOrWhiteSpace(xdgDataHome))
            {
                return Path.Combine(
                    xdgDataHome.Trim(),
                    "Microsoft",
                    "PowerAppsCLI");
            }

            if (!string.IsNullOrWhiteSpace(homeDirectory))
            {
                return Path.Combine(
                    homeDirectory.Trim(),
                    ".local",
                    "share",
                    "Microsoft",
                    "PowerAppsCLI");
            }

            return Path.Combine(
                localAppData ?? string.Empty,
                "Microsoft",
                "PowerAppsCLI");
        }

        /// <summary>
        /// Gets the path to the PAC CLI profiles file.
        /// </summary>
        public static string ProfilesPath => Path.Combine(
            GetPacCacheDirectory(),
            "authprofiles_v2.json");

        /// <summary>
        /// Get list of PAC CLI profile names for ComboBox display.
        /// </summary>
        /// <returns>List of profile info, or empty list if no profiles found.</returns>
        public static List<PacProfileInfo> GetPacProfiles()
            => GetPacProfiles(ProfilesPath);

        /// <summary>
        /// Loads PAC profiles from an explicit file path. Kept public so callers
        /// and tests can evaluate profile data without depending on machine state.
        /// </summary>
        public static List<PacProfileInfo> GetPacProfiles(string profilesPath)
        {
            var result = new List<PacProfileInfo>();

            if (!File.Exists(profilesPath))
            {
                return result;
            }

            try
            {
                var json = File.ReadAllText(profilesPath);
                var jsonOptions = new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                };

                var pacProfiles = JsonSerializer.Deserialize<PacProfilesData>(json, jsonOptions);

                if (pacProfiles?.Profiles == null)
                {
                    return result;
                }

                foreach (var profile in pacProfiles.Profiles.Select((value, index) => new { value, index }))
                {
                    if (!string.IsNullOrWhiteSpace(profile.value.Name) ||
                        !string.IsNullOrWhiteSpace(profile.value.Resource) ||
                        !string.IsNullOrWhiteSpace(profile.value.FriendlyName))
                    {
                        result.Add(new PacProfileInfo
                        {
                            Index = profile.index + 1,
                            Name = profile.value.Name,
                            FriendlyName = profile.value.FriendlyName,
                            Resource = profile.value.Resource
                        });
                    }
                }
            }
            catch
            {
                // Return empty list on any parse error
            }

            return result;
        }

        /// <summary>
        /// Check if PAC CLI profiles file exists.
        /// </summary>
        public static bool HasPacProfiles()
            => HasPacProfiles(ProfilesPath);

        /// <summary>Checks whether the specified PAC profiles file exists.</summary>
        public static bool HasPacProfiles(string profilesPath) => File.Exists(profilesPath);

        #region JSON Models

        private class PacProfileData
        {
            public string Name { get; set; }
            public string Resource { get; set; }
            public string FriendlyName { get; set; }
            public string OrganizationUniqueName { get; set; }
        }

        private class PacProfilesData
        {
            public List<PacProfileData> Profiles { get; set; }
            public Dictionary<string, PacProfileData> Current { get; set; }
        }

        #endregion
    }
}
