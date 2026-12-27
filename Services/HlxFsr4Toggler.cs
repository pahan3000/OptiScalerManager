using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OptiScalerInjector.Services
{
    /// <summary>
    /// "HLX FSR 4" / "HLX FSR 4 Full": HelixSR's own FSR 4.
    /// Standard (3.2.0+): HLX-FSR4\amd_fidelityfx_upscaler_dx12.dll.
    /// Full (3.2.1+ / improved in 3.3.0): Scaler custom\HLX FSR 4 Full\ffx\ (and HLX-FSR4-Full\ variants).
    /// 3.4.0: Full is one standalone file for every RDNA card (no AMD FSR DLL behind it) and comes with hlx_fsr4.ini.
    /// 3.3.0 also ships a Vulkan custom path (HLX FSR 4\ffx_vk) used by HelixSR Scaler itself — not this DLL swap.
    /// Install copies the chosen DX12 DLL over the game's amd_fidelityfx_upscaler_dx12.dll.
    /// </summary>
    public static class HlxFsr4Toggler
    {
        public const string Mode = "HLX FSR 4";
        public const string ModeFull = "HLX FSR 4 Full";

        private const string MarkerSection = "OptiScalerInjector";
        private const string MarkerKey = "HlxFsr4";
        private const string VariantKey = "HlxFsr4Variant";
        private const string UpscalerName = "amd_fidelityfx_upscaler_dx12.dll";
        private const string OriginalName = "amd_fidelityfx_upscaler_dx12.amd.dll";
        // HelixSR 3.4.0: HLX FSR 4 Full ships its settings (DeepReuse, Int8Passes, ...) as hlx_fsr4.ini next to its DLL;
        // the DLL reads it from its own folder when the game starts, so the file has to travel with the DLL.
        private const string SettingsName = "hlx_fsr4.ini";
        private static readonly string[] StandardFolders = { "HLX-FSR4", "HLX_FSR4", "HLXFSR4" };
        private static readonly string[] FullFolders = { "HLX-FSR4-Full", "HLX-FSR4_Full", "HLX_FSR4_Full", "HLXFSR4Full", "HLX-FSR4Full", "HLX FSR 4 Full" };

        public static bool IsMode(string mode)
        {
            return string.Equals(mode, Mode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, ModeFull, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsFullMode(string mode)
        {
            return string.Equals(mode, ModeFull, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>DLL for the standard or Full HLX FSR 4 build inside the managed HelixSR / Scaler folders, or null.</summary>
        public static string FindSource(string helixSrFolder, bool full = false)
        {
            foreach (var root in EnumerateSearchRoots(helixSrFolder))
            {
                var hit = FindSourceInRoot(root, full);
                if (hit != null) return hit;
            }
            return null;
        }

        /// <summary>
        /// HelixSR 3.2.1 ships Full under helixsr-scaler\OptiScaler\custom\HLX FSR 4 Full\ffx\.
        /// Managed install moves helixsr-scaler to &lt;OptiScalerFolder&gt;\Builds\helixsr-scaler, so
        /// search the HelixSR tree, a nested helixsr-scaler, and the Builds copy.
        /// </summary>
        private static IEnumerable<string> EnumerateSearchRoots(string helixSrFolder)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void add(string path)
            {
                if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) return;
                var full = Path.GetFullPath(path);
                if (seen.Add(full)) { /* ok */ }
            }

            add(helixSrFolder);
            if (!string.IsNullOrWhiteSpace(helixSrFolder))
            {
                add(Path.Combine(helixSrFolder, "helixsr-scaler"));
                try
                {
                    var parent = Path.GetDirectoryName(helixSrFolder.TrimEnd('\\', '/'));
                    if (!string.IsNullOrWhiteSpace(parent))
                        add(Path.Combine(parent, "Builds", "helixsr-scaler"));
                }
                catch { }
            }
            return seen;
        }

        private static string FindSourceInRoot(string root, bool full)
        {
            var names = full ? FullFolders : StandardFolders;

            if (full)
            {
                foreach (var candidate in new[]
                {
                    Path.Combine(root, "helixsr-scaler", "OptiScaler", "custom", "HLX FSR 4 Full", "ffx", UpscalerName),
                    Path.Combine(root, "OptiScaler", "custom", "HLX FSR 4 Full", "ffx", UpscalerName),
                    Path.Combine(root, "custom", "HLX FSR 4 Full", "ffx", UpscalerName),
                    Path.Combine(root, "HLX FSR 4 Full", "ffx", UpscalerName),
                    Path.Combine(root, "HLX FSR 4 Full", UpscalerName)
                })
                {
                    if (File.Exists(candidate)) return candidate;
                }
                try
                {
                    var hit = Directory.GetFiles(root, UpscalerName, SearchOption.AllDirectories)
                        .FirstOrDefault(f =>
                        {
                            var dir = Path.GetDirectoryName(f) ?? string.Empty;
                            return dir.IndexOf("HLX FSR 4 Full", StringComparison.OrdinalIgnoreCase) >= 0;
                        });
                    if (hit != null) return hit;
                }
                catch { }
            }

            foreach (var folder in names)
            {
                var direct = Path.Combine(root, folder, UpscalerName);
                if (File.Exists(direct)) return direct;
            }
            try
            {
                return Directory.GetFiles(root, UpscalerName, SearchOption.AllDirectories)
                    .FirstOrDefault(f =>
                    {
                        var parent = new DirectoryInfo(Path.GetDirectoryName(f)).Name;
                        return names.Any(n => string.Equals(parent, n, StringComparison.OrdinalIgnoreCase));
                    });
            }
            catch { return null; }
        }


        public static bool GetState(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return false;
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            return File.Exists(ini) &&
                   string.Equals(IniEditor.GetValue(ini, MarkerSection, MarkerKey), "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Which HLX FSR 4 variant the marker says is active (Mode / ModeFull), or null.</summary>
        public static string GetActiveMode(string targetFolder)
        {
            if (!GetState(targetFolder)) return null;
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            var variant = IniEditor.GetValue(ini, MarkerSection, VariantKey);
            return IsFullMode(variant) ? ModeFull : Mode;
        }

        public static void SetEnabled(string helixSrFolder, string targetFolder, bool enabled, bool full = false)
        {
            var ini = Path.Combine(targetFolder ?? string.Empty, "OptiScaler.ini");
            if (!File.Exists(ini))
                throw new FileNotFoundException("OptiScaler.ini was not found. Inject OptiScaler first.", ini);

            var dst = OptiScalerLayout.GetGamePayloadFile(targetFolder, UpscalerName);
            var original = Path.Combine(Path.GetDirectoryName(dst), OriginalName);
            var modeLabel = full ? ModeFull : Mode;

            if (enabled)
            {
                if (HelixSrToggler.UsesFfxForwarding(targetFolder))
                    throw new InvalidOperationException("This game uses HelixSR's FSR forwarding. " + modeLabel + " is already in the HelixSR Scaler's upscaler list there.");

                var src = FindSource(helixSrFolder, full);
                if (src == null)
                    throw new FileNotFoundException(
                        modeLabel + " was not found in the HelixSR folder. Install or update HelixSR to 3.2.0+ (Full needs 3.2.1+) in extension Settings > HelixSR.");

                Directory.CreateDirectory(Path.GetDirectoryName(dst));
                if (!GetState(targetFolder) && File.Exists(dst))
                {
                    // First time: keep the stock DLL as *.amd.dll, as HelixSR describes.
                    if (File.Exists(original)) File.Delete(original);
                    File.Move(dst, original);
                }
                File.Copy(src, dst, true);

                // Settings file shipped beside the DLL (HLX FSR 4 Full, HelixSR 3.4.0+). An existing file is the
                // user's own and is never replaced.
                var settingsSrc = Path.Combine(Path.GetDirectoryName(src) ?? string.Empty, SettingsName);
                var settingsDst = Path.Combine(Path.GetDirectoryName(dst), SettingsName);
                var settingsCopied = false;
                if (File.Exists(settingsSrc) && !File.Exists(settingsDst))
                {
                    File.Copy(settingsSrc, settingsDst, false);
                    settingsCopied = true;
                }

                var registered = new List<string>();
                if (File.Exists(original)) registered.Add(RelativeTo(targetFolder, original));
                if (settingsCopied) registered.Add(RelativeTo(targetFolder, settingsDst));
                if (registered.Count > 0) FileInjector.MergeIntoManifest(targetFolder, registered);

                // Same upscaler routing as every other FSR 4 INT8 DLL, with FSR 4.1 INT8 explicitly enabled for HLX FSR 4.
                Fsr4Int8Toggler.Apply(ini, true);
                IniEditor.SetValue(ini, "FSR", "Fsr4ForceEnableInt8", Fsr4Int8Toggler.Int8Value(ini, true));
                IniEditor.SetValue(ini, MarkerSection, MarkerKey, "true");
                IniEditor.SetValue(ini, MarkerSection, VariantKey, modeLabel);
            }
            else
            {
                if (!GetState(targetFolder)) return; // only undo what this mode did

                if (File.Exists(original))
                {
                    File.Copy(original, dst, true);
                    try { File.Delete(original); } catch { }
                    FileInjector.RemoveFromManifest(targetFolder, new List<string> { RelativeTo(targetFolder, original) });
                }
                else
                {
                    try { if (File.Exists(dst)) File.Delete(dst); } catch { }
                }
                RemoveUntouchedSettings(helixSrFolder, dst, targetFolder);

                IniEditor.SetValue(ini, MarkerSection, MarkerKey, "false");
                IniEditor.SetValue(ini, MarkerSection, VariantKey, "false");
            }
        }

        /// <summary>
        /// Removes hlx_fsr4.ini next to the game's upscaler DLL when it is still identical to the one HelixSR ships
        /// (so a copy this mode made goes away with it); a file the user has edited stays.
        /// </summary>
        private static void RemoveUntouchedSettings(string helixSrFolder, string dstDll, string targetFolder)
        {
            try
            {
                var settingsDst = Path.Combine(Path.GetDirectoryName(dstDll) ?? string.Empty, SettingsName);
                if (!File.Exists(settingsDst)) return;
                var shipped = FindSource(helixSrFolder, full: true);
                var settingsSrc = shipped == null ? null : Path.Combine(Path.GetDirectoryName(shipped) ?? string.Empty, SettingsName);
                if (settingsSrc == null || !File.Exists(settingsSrc)) return;
                if (!File.ReadAllBytes(settingsSrc).SequenceEqual(File.ReadAllBytes(settingsDst))) return;
                File.Delete(settingsDst);
                FileInjector.RemoveFromManifest(targetFolder, new List<string> { RelativeTo(targetFolder, settingsDst) });
            }
            catch { }
        }

        private static string RelativeTo(string root, string full)
        {
            var prefix = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(full);
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? path.Substring(prefix.Length)
                : Path.GetFileName(path);
        }
    }
}
