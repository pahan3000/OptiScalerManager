using System;
using System.IO;

namespace OptiScalerInjector.Services
{
    public static class Fsr4ShaderOverrideToggler
    {
        public const string ModeExact = "FSR 4.1.2 Cyboman Exact";
        public const string ModeLossy = "FSR 4.1.2 Cyboman Lossy";
        public const string ModeLiteExact = "FSR 4.1.2 Lite Exact";
        public const string ModeLiteLossy = "FSR 4.1.2 Lite Lossy";
        public const string ModeLossy2 = "FSR 4.1.1 Cyboman Lossy2"; // legacy installs remain readable

        /// <summary>
        /// GPU packages of the Cyboman release (one archive each). The id is also the folder name under FSR4ShaderOverrides.
        ///   rx7000      Radeon RX 7000 (desktop and laptop RX chips) and the Steam Machine
        ///   rx6000      Radeon RX 6000 (desktop and laptop RX chips)
        ///   igpu-rdna3  RDNA 3 / 3.5 built-in graphics (780M, 760M, 880M, 890M...) and every other card (GeForce, Arc, older Radeon)
        ///   igpu-rdna2  Steam Deck and older built-in graphics (680M, 660M, 610M, Ryzen 7000 / 9000 desktop graphics)
        /// Radeon RX 9000 runs a different FSR 4 and has no package.
        /// </summary>
        public static readonly string[] Packages = { "rx7000", "rx6000", "igpu-rdna3", "igpu-rdna2" };

        /// <summary>Package ids plus the folder names older versions used (dgpu / igpu), for cleanup.</summary>
        public static readonly string[] AllPackageFolders = { "rx7000", "rx6000", "igpu-rdna3", "igpu-rdna2", "dgpu", "igpu" };

        /// <summary>Maps a saved or legacy package id to one of <see cref="Packages"/> (dgpu -> rx7000, igpu -> igpu-rdna3).</summary>
        public static string NormalizePackage(string package)
        {
            var p = (package ?? string.Empty).Trim().ToLowerInvariant();
            foreach (var known in Packages) if (p == known) return known;
            if (p == "igpu") return "igpu-rdna3";
            return "rx7000"; // dgpu, empty or unknown
        }

        /// <summary>The package a release archive file name belongs to, or null when the name does not say.</summary>
        public static string PackageFromArchiveName(string fileName)
        {
            var n = (fileName ?? string.Empty).ToLowerInvariant();
            if (n.IndexOf("igpu", StringComparison.Ordinal) >= 0)
                return n.IndexOf("rdna2", StringComparison.Ordinal) >= 0 ? "igpu-rdna2" : "igpu-rdna3";
            if (n.IndexOf("rx6000", StringComparison.Ordinal) >= 0) return "rx6000";
            if (n.IndexOf("rx7000", StringComparison.Ordinal) >= 0) return "rx7000";
            return null;
        }

        /// <summary>Short explanation of which graphics cards a package is for.</summary>
        public static string PackageDescription(string package)
        {
            switch (NormalizePackage(package))
            {
                case "rx6000":
                    return "Radeon RX 6000: a name with \"RX 6\" and three more digits (RX 6700 XT, RX 6600), including laptops with their own RX 6000 chip (RX 6700M). Exact here gives the picture of AMD's FSR 4.1.2 for RX 6000.";
                case "igpu-rdna3":
                    return "Newer graphics built into the processor (Radeon 780M, 760M, 880M, 890M and other RDNA 3 / 3.5 chips), and any other card: Nvidia GeForce (GTX and RTX), Intel Arc, older Radeon. Should run on any card whose driver supports DirectX 12 Shader Model 6.6; it is untested by the author on GeForce and Arc, and testers report no gain from Exact on GeForce. On GeForce the author says Lite Lossy is usually faster than Lossy.";
                case "igpu-rdna2":
                    return "Steam Deck and older graphics built into the processor (Radeon 680M, 660M, 610M, the graphics of Ryzen 7000 and 9000 desktop processors).";
                default:
                    return "Radeon RX 7000: a name with \"RX 7\" and three more digits (RX 7800 XT, RX 7600), including laptops with their own RX 7000 chip (RX 7700S, RX 7600M), and the Steam Machine.";
            }
        }

        /// <summary>Variant folder name inside the release archive and managed folder.</summary>
        public static string NormalizeVariant(string variant)
        {
            if (string.Equals(variant, "4.1.2l-exact", StringComparison.OrdinalIgnoreCase) || string.Equals(variant, "lite-exact", StringComparison.OrdinalIgnoreCase)) return "4.1.2l-exact";
            if (string.Equals(variant, "4.1.2l-lossy", StringComparison.OrdinalIgnoreCase) || string.Equals(variant, "lite-lossy", StringComparison.OrdinalIgnoreCase)) return "4.1.2l-lossy";
            if (string.Equals(variant, "lossy2", StringComparison.OrdinalIgnoreCase)) return "lossy2";
            if (string.Equals(variant, "lossy", StringComparison.OrdinalIgnoreCase)) return "lossy";
            return "exact";
        }

        /// <summary>Returns the installed folder for a current or legacy Cyboman mode.</summary>
        public static string VariantForMode(string mode)
        {
            if (string.Equals(mode, ModeExact, StringComparison.OrdinalIgnoreCase) || string.Equals(mode, "FSR 4.1.1 Cyboman Exact", StringComparison.OrdinalIgnoreCase)) return "exact";
            if (string.Equals(mode, ModeLossy, StringComparison.OrdinalIgnoreCase) || string.Equals(mode, "FSR 4.1.1 Cyboman Lossy", StringComparison.OrdinalIgnoreCase)) return "lossy";
            if (string.Equals(mode, ModeLiteExact, StringComparison.OrdinalIgnoreCase)) return "4.1.2l-exact";
            if (string.Equals(mode, ModeLiteLossy, StringComparison.OrdinalIgnoreCase)) return "4.1.2l-lossy";
            if (string.Equals(mode, ModeLossy2, StringComparison.OrdinalIgnoreCase)) return "lossy2";
            return null;
        }

        public static string ModeForVariant(string variant)
        {
            switch (NormalizeVariant(variant))
            {
                case "4.1.2l-exact": return ModeLiteExact;
                case "4.1.2l-lossy": return ModeLiteLossy;
                case "lossy2": return ModeLossy2;
                case "lossy": return ModeLossy;
                default: return ModeExact;
            }
        }

        private const string MarkerSection = "OptiScalerInjector";
        private const string MarkerKey = "Fsr4ShaderPerformanceOverride";
        private const string VariantKey = "Fsr4ShaderPerformanceOverrideVariant";
        private const string ForwardedName = "amd_fidelityfx_upscaler_dx12.amd.dll";

        public static bool GetState(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return false;
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            return File.Exists(ini) && string.Equals(IniEditor.GetValue(ini, MarkerSection, MarkerKey), "true", StringComparison.OrdinalIgnoreCase);
        }

        public static string GetVariant(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return string.Empty;
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            return File.Exists(ini) ? (IniEditor.GetValue(ini, MarkerSection, VariantKey) ?? string.Empty) : string.Empty;
        }

        public static void SetEnabled(string managedFolder, string package, string variant, string targetFolder, bool enabled)
        {
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            if (!File.Exists(ini)) throw new FileNotFoundException("OptiScaler.ini was not found. Inject OptiScaler first.", ini);

            var helixEnabled = HelixSrToggler.UsesFfxForwarding(targetFolder);
            if (enabled)
            {
                var src = ResolveSource(managedFolder, package, variant);
                if (helixEnabled)
                {
                    var helix = Path.Combine(targetFolder, "HelixSR");
                    Directory.CreateDirectory(helix);
                    var myFsr = Path.Combine(helix, "my-fsr");
                    if (HelixSrToggler.SupportsMyFsrFolder(targetFolder))
                    {
                        Directory.CreateDirectory(myFsr);
                        File.Copy(src, Path.Combine(myFsr, "amd_fidelityfx_upscaler_dx12.dll"), true);
                    }
                    else
                    {
                        File.Copy(src, Path.Combine(helix, ForwardedName), true);
                        var helixIni = Path.Combine(helix, "helixsr.ini");
                        if (!File.Exists(helixIni)) File.WriteAllText(helixIni, "; HelixSR per-game settings" + Environment.NewLine);
                        IniEditor.SetValue(helixIni, "Forwarding", "UpscalerDll", ForwardedName);
                    }
                }
                else
                {
                    var dst = OptiScalerLayout.GetGamePayloadFile(targetFolder, "amd_fidelityfx_upscaler_dx12.dll");
                    var backup = dst + ".orig";
                    if (File.Exists(dst) && !File.Exists(backup)) File.Copy(dst, backup, false);
                    File.Copy(src, dst, true);
                }
                // Same ini settings as every other FSR 4 INT8 DLL.
                Fsr4Int8Toggler.Apply(ini, true);
                IniEditor.SetValue(ini, MarkerSection, MarkerKey, "true");
                IniEditor.SetValue(ini, MarkerSection, VariantKey, NormalizeVariant(variant));
            }
            else
            {
                if (helixEnabled)
                {
                    var helix = Path.Combine(targetFolder, "HelixSR");
                    var modernForwarded = Path.Combine(helix, "my-fsr", "amd_fidelityfx_upscaler_dx12.dll");
                    try { if (File.Exists(modernForwarded)) File.Delete(modernForwarded); } catch { }
                    var forwarded = Path.Combine(helix, ForwardedName);
                    try { if (File.Exists(forwarded)) File.Delete(forwarded); } catch { }
                    var helixIni = Path.Combine(helix, "helixsr.ini");
                    if (File.Exists(helixIni)) IniEditor.SetValue(helixIni, "Forwarding", "UpscalerDll", "");
                }
                else
                {
                    var dst = OptiScalerLayout.GetGamePayloadFile(targetFolder, "amd_fidelityfx_upscaler_dx12.dll");
                    var backup = dst + ".orig";
                    if (File.Exists(backup))
                    {
                        File.Copy(backup, dst, true);
                        try { File.Delete(backup); } catch { }
                    }
                }
                IniEditor.SetValue(ini, MarkerSection, MarkerKey, "false");
                IniEditor.SetValue(ini, MarkerSection, VariantKey, "");
            }
        }

        private static string ResolveSource(string managedFolder, string package, string variant)
        {
            if (string.IsNullOrWhiteSpace(managedFolder) || !Directory.Exists(managedFolder))
                throw new DirectoryNotFoundException("FSR4 shader-performance overrides are not installed. Download them from extension Settings > Downloads first.");
            var pkg = NormalizePackage(package);
            var varName = NormalizeVariant(variant);
            var src = Path.Combine(managedFolder, pkg, varName, "amd_fidelityfx_upscaler_dx12.dll");
            if (!File.Exists(src)) throw new FileNotFoundException("The selected FSR4 override DLL is missing. Re-download the selected package.", src);
            return src;
        }
    }
}
