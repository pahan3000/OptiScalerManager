using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OptiScalerInjector.Services
{
    public class LatencyOption
    {
        public string Label { get; set; }
        public string Value { get; set; }
    }

    public class LatencyState
    {
        public bool Found { get; set; }
        public string FramerateLimit { get; set; } = "0";
        public string Input { get; set; } = "auto";
        public string Output { get; set; } = "auto";
        public string ForceState { get; set; } = "0";
        public bool OverrideVsync { get; set; }
        public string ForceVsync { get; set; } = "auto";
        public string SyncInterval { get; set; } = "auto";
    }

    /// <summary>
    /// Per-game access to the "Latency &amp; FPS" page of the OptiScaler nightly overlay, stored in
    /// the game's OptiScaler.ini: [Framerate] FramerateLimit, [fakenvapi] LowLatencyInput /
    /// LowLatencyOutput / ForceReflex, and the [V-Sync] keys. Each setting is written on its
    /// own, so anything the user doesn't touch stays at the INI's "auto" default.
    /// </summary>
    public static class LatencySettings
    {
        public const string FramerateSection = "Framerate";
        public const string FramerateLimitKey = "FramerateLimit";
        public const string LatencySection = "fakenvapi";
        public const string InputKey = "LowLatencyInput";
        public const string OutputKey = "LowLatencyOutput";
        public const string ForceStateKey = "ForceReflex";
        public const string VsyncSection = "V-Sync";
        public const string OverrideVsyncKey = "OverrideVsync";
        public const string ForceVsyncKey = "ForceVsync";
        public const string SyncIntervalKey = "SyncInterval";

        // Values follow the comments in OptiScaler.ini.
        public static readonly List<LatencyOption> InputOptions = new List<LatencyOption>
        {
            new LatencyOption { Label = "Auto", Value = "auto" },
            new LatencyOption { Label = "AntiLag 2", Value = "2" },
            new LatencyOption { Label = "Reflex", Value = "3" },
            new LatencyOption { Label = "XeLL", Value = "4" },
            new LatencyOption { Label = "UE low latency", Value = "5" },
        };

        public static readonly List<LatencyOption> OutputOptions = new List<LatencyOption>
        {
            new LatencyOption { Label = "Auto", Value = "auto" },
            new LatencyOption { Label = "LatencyFlex", Value = "2" },
            new LatencyOption { Label = "AntiLag 2", Value = "3" },
            new LatencyOption { Label = "XeLL", Value = "4" },
            new LatencyOption { Label = "Reflex (NVIDIA)", Value = "6" },
            new LatencyOption { Label = "FPS limiter only", Value = "7" },
        };

        public static readonly List<LatencyOption> ForceStateOptions = new List<LatencyOption>
        {
            new LatencyOption { Label = "Follow game", Value = "0" },
            new LatencyOption { Label = "Force disable", Value = "1" },
            new LatencyOption { Label = "Force enable", Value = "2" },
        };

        public static readonly List<LatencyOption> ForceVsyncOptions = new List<LatencyOption>
        {
            new LatencyOption { Label = "Don't force", Value = "auto" },
            new LatencyOption { Label = "Force V-Sync on", Value = "true" },
            new LatencyOption { Label = "Force V-Sync off", Value = "false" },
        };

        public static readonly List<LatencyOption> SyncIntervalOptions = new List<LatencyOption>
        {
            new LatencyOption { Label = "Auto", Value = "auto" },
            new LatencyOption { Label = "0", Value = "0" },
            new LatencyOption { Label = "1", Value = "1" },
            new LatencyOption { Label = "2", Value = "2" },
            new LatencyOption { Label = "3", Value = "3" },
        };

        public static LatencyState GetState(string targetFolder)
        {
            var state = new LatencyState();
            var ini = ResolveIniPath(targetFolder);
            if (ini == null) return state;

            state.Found = true;
            state.FramerateLimit = ReadFps(IniEditor.GetValue(ini, FramerateSection, FramerateLimitKey));
            state.Input = ReadOption(IniEditor.GetValue(ini, LatencySection, InputKey), InputOptions, "auto");
            state.Output = ReadOption(IniEditor.GetValue(ini, LatencySection, OutputKey), OutputOptions, "auto");
            state.ForceState = ReadOption(IniEditor.GetValue(ini, LatencySection, ForceStateKey), ForceStateOptions, "0");
            state.OverrideVsync = IsTrue(IniEditor.GetValue(ini, VsyncSection, OverrideVsyncKey));
            state.ForceVsync = ReadOption(IniEditor.GetValue(ini, VsyncSection, ForceVsyncKey), ForceVsyncOptions, "auto");
            state.SyncInterval = ReadOption(IniEditor.GetValue(ini, VsyncSection, SyncIntervalKey), SyncIntervalOptions, "auto");
            return state;
        }

        /// <summary>Writes one key into the game's OptiScaler.ini.</summary>
        public static bool Write(string targetFolder, string section, string key, string value, out string error)
        {
            error = null;
            var ini = ResolveIniPath(targetFolder);
            if (ini == null)
            {
                error = "OptiScaler.ini not found in the game folder. Inject OptiScaler first.";
                return false;
            }

            try
            {
                IniEditor.SetValue(ini, section, key, value);
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to write OptiScaler.ini: " + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// Writes the global latency defaults into a freshly injected game's OptiScaler.ini.
        /// Only values that differ from the INI's own defaults are written, so untouched
        /// options stay on "auto".
        /// </summary>
        public static void ApplyDefaults(string targetFolder, string fpsLimit, string input, string output,
            string forceState, bool overrideVsync, string forceVsync, string syncInterval,
            bool writeAutoValues = false)
        {
            var ini = ResolveIniPath(targetFolder);
            if (ini == null) return;

            try
            {
                if (TryNormalizeFpsLimit(fpsLimit, out var fps) && (writeAutoValues || fps != "0"))
                    IniEditor.SetValue(ini, FramerateSection, FramerateLimitKey, fps);
                if (writeAutoValues || !IsAuto(input))
                    IniEditor.SetValue(ini, LatencySection, InputKey, IsAuto(input) ? "auto" : input);
                if (writeAutoValues || !IsAuto(output))
                    IniEditor.SetValue(ini, LatencySection, OutputKey, IsAuto(output) ? "auto" : output);
                if (!string.IsNullOrWhiteSpace(forceState) && (writeAutoValues || forceState != "0"))
                    IniEditor.SetValue(ini, LatencySection, ForceStateKey, forceState);
                if (writeAutoValues || overrideVsync)
                    IniEditor.SetValue(ini, VsyncSection, OverrideVsyncKey, overrideVsync ? "true" : "false");
                if (writeAutoValues || !IsAuto(forceVsync))
                    IniEditor.SetValue(ini, VsyncSection, ForceVsyncKey, IsAuto(forceVsync) ? "auto" : forceVsync);
                if (writeAutoValues || !IsAuto(syncInterval))
                    IniEditor.SetValue(ini, VsyncSection, SyncIntervalKey, IsAuto(syncInterval) ? "auto" : syncInterval);
            }
            catch { }
        }

        private static bool IsAuto(string v)
        {
            return string.IsNullOrWhiteSpace(v) || string.Equals(v.Trim(), "auto", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>FPS limit: a number from 0 (off) to 1000, "," accepted as decimal separator.</summary>
        public static bool TryNormalizeFpsLimit(string text, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var cleaned = text.Trim().Replace(',', '.');
            if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return false;
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0 || v > 1000) return false;
            normalized = v.ToString("0.##", CultureInfo.InvariantCulture);
            return true;
        }

        private static string ReadFps(string raw)
        {
            return TryNormalizeFpsLimit(raw, out var n) ? n : "0";
        }

        private static string ReadOption(string raw, List<LatencyOption> options, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            var v = raw.Trim();
            foreach (var o in options)
                if (string.Equals(o.Value, v, StringComparison.OrdinalIgnoreCase)) return o.Value;
            return fallback;
        }

        private static bool IsTrue(string raw)
        {
            return string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase) || raw?.Trim() == "1";
        }

        private static string ResolveIniPath(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder)) return null;
            var path = Path.Combine(targetFolder, "OptiScaler.ini");
            return File.Exists(path) ? path : null;
        }
    }
}
