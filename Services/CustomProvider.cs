using System;
using System.Collections.Generic;
using System.IO;

namespace OptiScalerInjector.Services
{
    /// <summary>
    /// Newer OptiScaler builds (nightly v10) load extra upscalers only from OptiScaler\custom\&lt;name&gt;\&lt;kind&gt;\
    /// and select them by that folder name in OptiScaler.ini [Upscalers].
    /// </summary>
    public static class CustomProvider
    {
        public const string HelixName = "HelixSR";
        public const string DittoName = "DittoSR";
        private static readonly string[] ProxyNames =
        {
            "OptiScaler.dll", "dxgi.dll", "winmm.dll", "version.dll", "dbghelp.dll", "dinput8.dll", "wininet.dll", "d3d12.dll", "OptiScaler.asi"
        };
        private static readonly string[] Keys = { "Dx11Upscaler", "Dx12Upscaler", "VulkanUpscaler" };

        /// <summary>True when the injected OptiScaler can load custom upscalers.</summary>
        public static bool IsSupported(string targetFolder) => ProxyContains(targetFolder, "ffx_fg_vk");

        /// <summary>True for the HelixSR Scaler build, which loads HelixSR\helixsr.dll by itself.</summary>
        public static bool IsHelixScalerBinary(string targetFolder) => ProxyContains(targetFolder, "helixsr");

        private static bool ProxyContains(string targetFolder, string text)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return false;
            foreach (var name in ProxyNames)
            {
                var path = Path.Combine(targetFolder, name);
                if (!File.Exists(path) || !DllIdentity.IsOptiScaler(path)) continue;
                return DllIdentity.ContainsText(path, text);
            }
            return false;
        }

        public static string Folder(string targetFolder, string name) =>
            Path.Combine(OptiScalerLayout.GetGamePayloadFolder(targetFolder), "custom", name);

        public static bool Exists(string targetFolder, string name) =>
            !string.IsNullOrWhiteSpace(targetFolder) && Directory.Exists(Folder(targetFolder, name));

        /// <summary>Copies a file into custom\name\kind and records it so removing OptiScaler deletes it.</summary>
        public static void Put(string targetFolder, string name, string kind, string source, string fileName, bool overwrite = true)
        {
            var folder = Path.Combine(Folder(targetFolder, name), kind);
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, fileName);
            if (overwrite || !File.Exists(target)) File.Copy(source, target, true);
            var prefix = Path.GetFullPath(targetFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(target);
            if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                FileInjector.MergeIntoManifest(targetFolder, new List<string> { full.Substring(prefix.Length) });
        }

        public static void Select(string iniPath, string name)
        {
            foreach (var key in Keys) IniEditor.SetValue(iniPath, "Upscalers", key, name);
        }

        /// <summary>Deletes custom\name and puts any upscaler key that named it back to auto.</summary>
        public static void Remove(string targetFolder, string name, string iniPath)
        {
            if (File.Exists(iniPath))
                foreach (var key in Keys)
                    if (string.Equals(IniEditor.GetValue(iniPath, "Upscalers", key), name, StringComparison.OrdinalIgnoreCase))
                        IniEditor.SetValue(iniPath, "Upscalers", key, "auto");
            try { if (Exists(targetFolder, name)) Directory.Delete(Folder(targetFolder, name), true); } catch { }
        }
    }
}
