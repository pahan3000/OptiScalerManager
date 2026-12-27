using System;
using System.Collections.Generic;
using System.IO;
using Playnite.SDK.Data;

namespace OptiScalerInjector.Services
{
    /// <summary>
    /// Lets the ReShade toggle use the ReShade build from the ReShade Manager extension: its settings file
    /// (ExtensionsData\&lt;ReShade Manager id&gt;\config.json) names the folder that holds ReShade32.dll / ReShade64.dll.
    /// When the path is empty, falls back to the extension's default data folders (same layout ReShade Manager uses).
    /// </summary>
    internal static class ReshadeManagerLink
    {
        private const string ManagerPluginId = "a1b2c3d4-e5f6-7890-abcd-ef1234567890";
        private static string extensionsDataPath;

        /// <summary>When false the toggle keeps using the DLL that came with the OptiScaler build.</summary>
        public static bool Enabled { get; set; } = true;

        public static void Initialize(string extensionsDataFolder)
        {
            extensionsDataPath = extensionsDataFolder;
        }

        private static string ManagerDataRoot
        {
            get
            {
                if (string.IsNullOrWhiteSpace(extensionsDataPath)) return null;
                return Path.Combine(extensionsDataPath, ManagerPluginId);
            }
        }

        /// <summary>
        /// Resolves ReShade Manager's install folder: configured path, then addon path, then default
        /// extension-data folders (reshade / ReShade Addon).
        /// </summary>
        public static string GetFolder()
        {
            try
            {
                if (!Enabled || string.IsNullOrWhiteSpace(extensionsDataPath)) return null;

                var root = ManagerDataRoot;
                string configured = null;
                string addonConfigured = null;

                var config = root != null ? Path.Combine(root, "config.json") : null;
                if (config != null && File.Exists(config))
                {
                    var data = Serialization.FromJson<Dictionary<string, object>>(File.ReadAllText(config));
                    if (data != null)
                    {
                        object value;
                        if (data.TryGetValue("ReshadeFolderPath", out value))
                            configured = value as string;
                        if (data.TryGetValue("ReshadeAddonFolderPath", out value))
                            addonConfigured = value as string;
                        bool useAddon = false;
                        if (data.TryGetValue("UseAddonBuild", out value))
                        {
                            if (value is bool b) useAddon = b;
                            else if (value != null && bool.TryParse(value.ToString(), out var parsed)) useAddon = parsed;
                        }

                        if (useAddon)
                        {
                            var addon = FirstValidDllFolder(addonConfigured, configured, DefaultAddonFolder(root), DefaultStandardFolder(root));
                            if (addon != null) return addon;
                        }
                    }
                }

                return FirstValidDllFolder(
                    configured,
                    addonConfigured,
                    DefaultStandardFolder(root),
                    DefaultAddonFolder(root));
            }
            catch
            {
                return null;
            }
        }

        private static string DefaultStandardFolder(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            return Path.Combine(root, "reshade");
        }

        private static string DefaultAddonFolder(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            return Path.Combine(root, "reshade", "ReShade Addon");
        }

        private static string FirstValidDllFolder(params string[] candidates)
        {
            foreach (var folder in candidates)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    if (File.Exists(Path.Combine(folder, "ReShade64.dll")) ||
                        File.Exists(Path.Combine(folder, "ReShade32.dll")))
                        return folder;
                }
                catch { }
            }
            return null;
        }

        public static string GetDllPath(string fileName)
        {
            var folder = GetFolder();
            if (folder == null) return null;
            var path = Path.Combine(folder, fileName);
            return File.Exists(path) ? path : null;
        }

        public static bool IsAvailable
        {
            get
            {
                return GetDllPath("ReShade64.dll") != null || GetDllPath("ReShade32.dll") != null;
            }
        }
    }
}
