using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace OptiScalerInjector.Services
{
    /// <summary>
    /// DittoSR (github.com/Vancete/DittoSR): a FidelityFX provider. Installed the way its own loader does it for
    /// OptiScaler: it takes the place of the FidelityFX DLL in the game's OptiScaler folder, and AMD's file stays
    /// next to it as name.orig.dll (DittoSR hands frame generation to it).
    /// </summary>
    public static class DittoSrToggler
    {
        public const string Mode = "DittoSR";
        public const string ReleaseApiUrl = "https://api.github.com/repos/Vancete/DittoSR/releases/latest";
        public const string HomeUrl = "https://github.com/Vancete/DittoSR";
        public const string DllName = "amd_fidelityfx_dx12.dll";
        public const string VkName = "amd_fidelityfx_vk.dll";
        public const string VersionFile = ".optiscaler_dittosr.version";
        private const string LoaderName = "amd_fidelityfx_loader_dx12.dll";
        private const string SettingsName = "dittosr.ini";
        private const string Section = "Injector";
        private const string Key = "DittoSr";

        public static bool IsInstalled(string folder) =>
            !string.IsNullOrWhiteSpace(folder) && File.Exists(Path.Combine(folder, DllName));

        public static bool GetState(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return false;
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            return File.Exists(ini) && string.Equals(IniEditor.GetValue(ini, Section, Key), "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Takes DittoSR out of the game's main OptiScaler folder, where older versions swapped it in for AMD's DLLs,
        /// and puts AMD's files back. A remove or reinject can leave those behind.
        /// </summary>
        public static void RemoveLeftovers(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder)) return;
            var payload = OptiScalerLayout.GetGamePayloadFolder(targetFolder);
            foreach (var name in new[] { LoaderName, DllName, VkName })
            {
                try { Restore(Path.Combine(payload, name), targetFolder); }
                catch { } // a running game keeps its DLLs locked; the next inject tries again
            }
        }

        public static void SetEnabled(string sourceFolder, string targetFolder, bool enabled)
        {
            var ini = Path.Combine(targetFolder ?? string.Empty, "OptiScaler.ini");
            if (!File.Exists(ini))
                throw new FileNotFoundException("OptiScaler.ini was not found. Inject OptiScaler first.", ini);
            if (enabled && !IsInstalled(sourceFolder))
                throw new FileNotFoundException("DittoSR is not downloaded. Get it in extension settings > Downloads > FSR DLLs.");
            if (!enabled && !GetState(targetFolder)) return;

            var payload = OptiScalerLayout.GetGamePayloadFolder(targetFolder);
            var dx12 = File.Exists(Path.Combine(payload, LoaderName)) ? LoaderName : DllName;

            if (enabled && CustomProvider.IsSupported(targetFolder))
            {
                // Undo the old file swap first, then install where the nightly looks.
                Restore(Path.Combine(payload, LoaderName), targetFolder);
                Restore(Path.Combine(payload, DllName), targetFolder);
                Restore(Path.Combine(payload, VkName), targetFolder);
                var name = CustomProvider.DittoName;
                var dll = Path.Combine(sourceFolder, DllName);
                var vkDll = Path.Combine(sourceFolder, VkName);
                var shipped = Path.Combine(sourceFolder, SettingsName);
                CustomProvider.Put(targetFolder, name, "ffx", dll, DllName);
                CustomProvider.Put(targetFolder, name, "ffx_vk", File.Exists(vkDll) ? vkDll : dll, VkName);
                // The same DLL under NGX's name serves DirectX 11 games.
                CustomProvider.Put(targetFolder, name, "dlss", dll, "nvngx.dll");
                if (File.Exists(shipped))
                    foreach (var kind in new[] { "ffx", "ffx_vk", "dlss" })
                        CustomProvider.Put(targetFolder, name, kind, shipped, SettingsName, overwrite: false);

                Fsr4Int8Toggler.Apply(ini, false);
                CustomProvider.Select(ini, name);
                IniEditor.SetValue(ini, Section, Key, "true");
            }
            else if (enabled)
            {
                var added = new List<string>();
                Put(Path.Combine(sourceFolder, DllName), Path.Combine(payload, dx12), targetFolder, added);
                // Vulkan only where OptiScaler ships that DLL.
                var vk = Path.Combine(payload, VkName);
                var vkSource = Path.Combine(sourceFolder, VkName);
                if (File.Exists(vk) && File.Exists(vkSource)) Put(vkSource, vk, targetFolder, added);

                var settings = Path.Combine(payload, SettingsName);
                var shipped = Path.Combine(sourceFolder, SettingsName);
                if (!File.Exists(settings) && File.Exists(shipped))
                {
                    File.Copy(shipped, settings);
                    added.Add(Relative(targetFolder, settings));
                }
                if (added.Count > 0) FileInjector.MergeIntoManifest(targetFolder, added);

                Fsr4Int8Toggler.Apply(ini, true);
                IniEditor.SetValue(ini, Section, Key, "true");
            }
            else
            {
                Restore(Path.Combine(payload, LoaderName), targetFolder);
                Restore(Path.Combine(payload, DllName), targetFolder);
                Restore(Path.Combine(payload, VkName), targetFolder);
                IniEditor.SetValue(ini, Section, Key, "false");
                Fsr4Int8Toggler.Apply(ini, false);
                CustomProvider.Remove(targetFolder, CustomProvider.DittoName, ini);
            }
        }

        private static void Put(string source, string target, string root, List<string> added)
        {
            var original = Original(target);
            if (!File.Exists(target)) added.Add(Relative(root, target));
            else if (!IsDitto(target))
            {
                // Stock DLL (first time, or put back by a reinject / update): keep the newest copy.
                File.Copy(target, original, true);
                added.Add(Relative(root, original));
            }
            File.Copy(source, target, true);
        }

        private static void Restore(string target, string root)
        {
            var original = Original(target);
            if (File.Exists(original))
            {
                if (!File.Exists(target) || IsDitto(target)) File.Copy(original, target, true);
                File.Delete(original);
                FileInjector.RemoveFromManifest(root, new List<string> { Relative(root, original) });
            }
            else if (File.Exists(target) && IsDitto(target))
            {
                File.Delete(target);
                FileInjector.RemoveFromManifest(root, new List<string> { Relative(root, target) });
            }
        }

        private static string Original(string target) =>
            Path.Combine(Path.GetDirectoryName(target), Path.GetFileNameWithoutExtension(target) + ".orig.dll");

        private static bool IsDitto(string path)
        {
            if (new FileInfo(path).Length > 16 * 1024 * 1024) return false;
            var bytes = File.ReadAllBytes(path);
            return Encoding.GetEncoding(28591).GetString(bytes).Contains("DittoSR ");
        }

        private static string Relative(string root, string full)
        {
            var prefix = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(full);
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? path.Substring(prefix.Length) : Path.GetFileName(path);
        }
    }
}
