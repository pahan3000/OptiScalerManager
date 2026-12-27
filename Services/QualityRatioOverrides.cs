using System;
using System.Globalization;
using System.IO;

namespace OptiScalerInjector.Services
{
    public class QualityRatioState
    {
        public bool Found { get; set; }
        public bool Enabled { get; set; }
        public string Quality { get; set; } = QualityRatioOverrides.DefaultQuality;
        public string Balanced { get; set; } = QualityRatioOverrides.DefaultBalanced;
        public string Performance { get; set; } = QualityRatioOverrides.DefaultPerformance;
        public string UltraPerformance { get; set; } = QualityRatioOverrides.DefaultUltraPerformance;
    }

    /// <summary>
    /// Reads/writes OptiScaler.ini's per-preset upscale ratio overrides for a single game:
    /// QualityRatioOverrideEnabled plus QualityRatioQuality / Balanced / Performance /
    /// UltraPerformance. Same on-disk approach as the other per-game togglers: the INI in
    /// the game folder is the source of truth, and nothing else in the file is touched.
    /// The keys are looked up wherever they already live in the file; if they are missing
    /// they are created under [QualityOverrides].
    /// </summary>
    public static class QualityRatioOverrides
    {
        public const string DefaultQuality = "1.5";
        public const string DefaultBalanced = "1.7";
        public const string DefaultPerformance = "2.0";
        public const string DefaultUltraPerformance = "3.0";

        private const string FallbackSection = "QualityOverrides";
        private const string EnabledKey = "QualityRatioOverrideEnabled";
        private const string QualityKey = "QualityRatioQuality";
        private const string BalancedKey = "QualityRatioBalanced";
        private const string PerformanceKey = "QualityRatioPerformance";
        private const string UltraPerformanceKey = "QualityRatioUltraPerformance";

        public static QualityRatioState GetState(string targetFolder)
        {
            var state = new QualityRatioState();
            var ini = ResolveIniPath(targetFolder);
            if (ini == null) return state;

            state.Found = true;
            var enabled = IniEditor.GetValue(ini, ResolveSection(ini, EnabledKey), EnabledKey);
            state.Enabled = string.Equals(enabled, "true", StringComparison.OrdinalIgnoreCase) || enabled == "1";
            state.Quality = ReadRatio(ini, QualityKey, DefaultQuality);
            state.Balanced = ReadRatio(ini, BalancedKey, DefaultBalanced);
            state.Performance = ReadRatio(ini, PerformanceKey, DefaultPerformance);
            state.UltraPerformance = ReadRatio(ini, UltraPerformanceKey, DefaultUltraPerformance);
            return state;
        }

        /// <summary>
        /// Writes the enabled flag together with all four ratios so the file is explicit
        /// about what the override does. Returns false if the INI is missing or a ratio is invalid.
        /// </summary>
        public static bool Apply(string targetFolder, bool enabled, string quality, string balanced,
            string performance, string ultraPerformance, out string error)
        {
            error = null;
            var ini = ResolveIniPath(targetFolder);
            if (ini == null)
            {
                error = "OptiScaler.ini not found in the game folder. Inject OptiScaler first.";
                return false;
            }

            if (!TryNormalizeRatio(quality, out var q) || !TryNormalizeRatio(balanced, out var b) ||
                !TryNormalizeRatio(performance, out var p) || !TryNormalizeRatio(ultraPerformance, out var u))
            {
                error = "Ratios must be numbers of 1.0 or higher (e.g. 1.5).";
                return false;
            }

            try
            {
                Write(ini, EnabledKey, enabled ? "true" : "false");
                Write(ini, QualityKey, q);
                Write(ini, BalancedKey, b);
                Write(ini, PerformanceKey, p);
                Write(ini, UltraPerformanceKey, u);
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to write OptiScaler.ini: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Accepts "1.5" or "1,5", requires a finite value of at least 1.0 (an internal
        /// resolution above the output makes no sense), and returns an invariant-culture string.
        /// </summary>
        public static bool TryNormalizeRatio(string text, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(text)) return false;

            var cleaned = text.Trim().Replace(',', '.');
            if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return false;
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 1.0 || value > 10.0) return false;

            normalized = value.ToString("0.0###", CultureInfo.InvariantCulture);
            return true;
        }

        private static string ReadRatio(string ini, string key, string fallback)
        {
            var raw = IniEditor.GetValue(ini, ResolveSection(ini, key), key);
            return TryNormalizeRatio(raw, out var normalized) ? normalized : fallback;
        }

        private static void Write(string ini, string key, string value)
        {
            IniEditor.SetValue(ini, ResolveSection(ini, key), key, value);
        }

        // Use whichever section already holds the key; otherwise the documented one.
        private static string ResolveSection(string iniPath, string key)
        {
            try
            {
                var section = (string)null;
                foreach (var raw in File.ReadAllLines(iniPath))
                {
                    var line = raw.Trim();
                    if (line.StartsWith("[") && line.EndsWith("]"))
                    {
                        section = line.Substring(1, line.Length - 2);
                        continue;
                    }

                    if (section == null || line.StartsWith(";") || line.StartsWith("#")) continue;
                    var eq = line.IndexOf('=');
                    if (eq > 0 && line.Substring(0, eq).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
                        return section;
                }
            }
            catch { }

            return FallbackSection;
        }

        private static string ResolveIniPath(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder)) return null;
            var path = Path.Combine(targetFolder, "OptiScaler.ini");
            return File.Exists(path) ? path : null;
        }
    }
}
