using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;

namespace OptiScalerInjector.Services
{
    /// <summary>
    /// Applies the global "default upscaler" and "sharpness override" settings to a
    /// freshly-injected OptiScaler.ini. Kept separate from FileInjector so the two
    /// concerns (copying files vs. tweaking ini defaults) stay easy to follow, and
    /// separate from Fsr4Int8Toggler since that one flips a genuine on/off feature
    /// with its own right-click menu item, while these two are plain "set it and
    /// forget it" injection-time defaults.
    /// </summary>
    public static class UpscalerSharpnessDefaults
    {
        private const string UpscalersSection = "Upscalers";
        private const string Dx11Key = "Dx11Upscaler";
        private const string Dx12Key = "Dx12Upscaler";
        private const string VulkanKey = "VulkanUpscaler";

        private const string SharpnessSection = "Sharpness";
        private const string OverrideSharpnessKey = "OverrideSharpness";
        private const string SharpnessKey = "Sharpness";

        /// <summary>
        /// Per-API values for one cross-API "family" choice. A plain class rather
        /// than a C# tuple — this project targets net462 without a System.ValueTuple
        /// package reference, so the (string, string, string) tuple syntax doesn't
        /// compile here (CS8179/CS8137).
        /// </summary>
        private class PerApiUpscaler
        {
            public string Dx11;
            public string Dx12;
            public string Vulkan;

            public PerApiUpscaler(string dx11, string dx12, string vulkan)
            {
                Dx11 = dx11;
                Dx12 = dx12;
                Vulkan = vulkan;
            }
        }

        /// <summary>
        /// Dx11Upscaler in particular does NOT accept the same value set as Dx12/
        /// Vulkan on current OptiScaler builds (e.g. plain "fsr21" is Dx12/Vulkan-only
        /// — Dx11 needs the "fsr21_12" dx11on12 bridge instead), which is what broke
        /// picking "fsr21" as a single default before. "fsr22", "fsr31", "xess", and
        /// "dlss" happen to be spelled the same across all three keys on current
        /// builds, but Dx11 gets its own explicit entry here (rather than falling
        /// through to a generic apply-the-same-string path) so a future value that
        /// ISN'T cross-API-safe only needs a new entry instead of another silent
        /// breakage.
        /// </summary>
        private static readonly Dictionary<string, PerApiUpscaler> FamilyMap =
            new Dictionary<string, PerApiUpscaler>(StringComparer.OrdinalIgnoreCase)
        {
            ["dlss"] = new PerApiUpscaler("dlss", "dlss", "dlss"),
            ["xess"] = new PerApiUpscaler("xess", "xess", "xess"),
            ["fsr21"] = new PerApiUpscaler("fsr21_12", "fsr21", "fsr21"), // Dx11 has no native fsr21 path; bridge via dx11on12
            ["fsr22"] = new PerApiUpscaler("fsr22", "fsr22", "fsr22"),
            ["fsr31"] = new PerApiUpscaler("fsr31", "fsr31", "fsr31"),
            ["fsr4"] = new PerApiUpscaler("ffx_12", "ffx", "ffx_12"), // native/current FFX path; picks bundled FSR4 when supported
        };

        /// <summary>
        /// Sets Dx11Upscaler / Dx12Upscaler / VulkanUpscaler. "auto" (or empty/
        /// whitespace) is treated as "leave OptiScaler's own default alone" and is
        /// skipped entirely, so a value the user (or OptiPatcher/another tool)
        /// already set isn't clobbered back to auto on every injection. Recognized
        /// family names go through the per-API mapping above; anything else (a value
        /// typed directly into the editable combo box) is applied to all three keys
        /// as-is, since at that point we can't know which API it's actually valid for
        /// on the user's OptiScaler build.
        /// </summary>
        /// <summary>
        /// Newer OptiScaler builds renamed the combined FSR 3.1 / FSR 4 entry from "fsr31" to "ffx"
        /// ("fsr31_12" to "ffx_12" for the dx11on12 / VKon12 bridges). Each OptiScaler.ini documents the
        /// names it accepts in the comment above Dx12Upscaler, so read them from there: new-style files
        /// mention "ffx (", old-style ones do not. Guessing wrong writes values the build ignores.
        /// </summary>
        public static bool IniUsesFfxNames(string iniPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(iniPath) || !File.Exists(iniPath)) return false;
                foreach (var line in File.ReadLines(iniPath))
                {
                    var t = line.TrimStart();
                    if (t.StartsWith(";") && t.IndexOf("ffx (", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>The Dx12Upscaler value that selects the FSR 3.1 / FSR 4 path for this ini's OptiScaler build.</summary>
        public static string Dx12FfxValue(string iniPath)
        {
            return IniUsesFfxNames(iniPath) ? "ffx" : "fsr31";
        }

        public static void ApplyDefaultUpscaler(string iniPath, string defaultUpscaler)
        {
            if (string.IsNullOrWhiteSpace(defaultUpscaler) ||
                string.Equals(defaultUpscaler, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (string.Equals(defaultUpscaler.Trim(), "fsr4", StringComparison.OrdinalIgnoreCase))
            {
                var ffxNames = IniUsesFfxNames(iniPath);
                IniEditor.SetValue(iniPath, UpscalersSection, Dx11Key, ffxNames ? "ffx_12" : "fsr31_12");
                IniEditor.SetValue(iniPath, UpscalersSection, Dx12Key, ffxNames ? "ffx" : "fsr31");
                IniEditor.SetValue(iniPath, UpscalersSection, VulkanKey, ffxNames ? "ffx_12" : "fsr31_12");
                return;
            }

            if (FamilyMap.TryGetValue(defaultUpscaler.Trim(), out var perApi))
            {
                IniEditor.SetValue(iniPath, UpscalersSection, Dx11Key, perApi.Dx11);
                IniEditor.SetValue(iniPath, UpscalersSection, Dx12Key, perApi.Dx12);
                IniEditor.SetValue(iniPath, UpscalersSection, VulkanKey, perApi.Vulkan);
                return;
            }

            IniEditor.SetValue(iniPath, UpscalersSection, Dx11Key, defaultUpscaler);
            IniEditor.SetValue(iniPath, UpscalersSection, Dx12Key, defaultUpscaler);
            IniEditor.SetValue(iniPath, UpscalersSection, VulkanKey, defaultUpscaler);
        }

        /// <summary>
        /// Sets [Sharpness] OverrideSharpness and, when enabling, Sharpness itself.
        /// When disabling, OverrideSharpness=false is written but the Sharpness value
        /// already on disk is left as-is (nothing to gain from stomping it back to a
        /// default the user may have tuned before turning the toggle off).
        /// </summary>
        public static void ApplySharpnessOverride(string iniPath, bool overrideEnabled, double sharpnessValue)
        {
            IniEditor.SetValue(iniPath, SharpnessSection, OverrideSharpnessKey, overrideEnabled ? "true" : "false");

            if (overrideEnabled)
            {
                var clamped = Math.Max(0.0, Math.Min(1.0, sharpnessValue));
                IniEditor.SetValue(iniPath, SharpnessSection, SharpnessKey, clamped.ToString("0.0##", CultureInfo.InvariantCulture));
            }
        }
    }
}
