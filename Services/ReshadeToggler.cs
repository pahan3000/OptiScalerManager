using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OptiScalerInjector.Services
{
    public enum ReshadeState
    {
        NotFound,
        Enabled,
        Disabled
    }

    public class ReshadeToggleResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public ReshadeState NewState { get; set; }
    }

    /// <summary>
    /// Turns ReShade on/off for a given game folder without touching OptiScaler.ini
    /// or deleting any files. Disabling just renames every "ReShade*.dll" to
    /// "ReShade*.dll.disabled" so OptiScaler can't find it and load it as an addon;
    /// enabling strips the suffix back off. Safe to call repeatedly / on either state.
    /// </summary>
    public static class ReshadeToggler
    {
        private const string DisabledSuffix = ".disabled";

        /// <summary>
        /// Inspects a target folder without changing anything. ReShade only counts as Enabled when its DLL is in
        /// place AND OptiScaler.ini tells OptiScaler to load it (LoadReshade=true). A DLL with LoadReshade left at
        /// auto/false used to show as "on" while doing nothing.
        /// </summary>
        public static ReshadeState GetState(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                return ReshadeState.NotFound;
            }

            var enabled = GetReshadeFiles(targetFolder, disabled: false);
            var hosted = HasHostedDll(targetFolder);
            if (hosted && IsLoadFlagOn(targetFolder)) return ReshadeState.Enabled;

            // Switched off with this extension: the DLLs carry the ".disabled" suffix.
            if (GetReshadeFiles(targetFolder, disabled: true).Any()) return ReshadeState.Disabled;

            // DLL in place but the ini flag is off: EnsureLoaded repairs that.
            if (hosted) return ReshadeState.Enabled;

            if (enabled.Any()) return IsLoadFlagOn(targetFolder) ? ReshadeState.Enabled : ReshadeState.Disabled;

            return ReshadeState.NotFound;
        }

        /// <summary>
        /// OptiScaler only loads ReShade64.dll (or d3d12-ReShade64.dll) from the game's exe folder, with
        /// LoadReshade=true. Makes both true unless ReShade was switched off. Returns the DLL it had to add, or null.
        /// </summary>
        public static string EnsureLoaded(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !File.Exists(IniPath(targetFolder))) return null;
            if (GetState(targetFolder) != ReshadeState.Enabled) return null;

            string added = null;
            if (!HasHostedDll(targetFolder))
            {
                var source = ReshadeManagerLink.GetDllPath("ReShade64.dll") ??
                    GetReshadeFiles(targetFolder, disabled: false).FirstOrDefault(f =>
                        Path.GetFileName(f).Equals("ReShade64.dll", StringComparison.OrdinalIgnoreCase));
                if (source == null) return null;
                File.Copy(source, Path.Combine(targetFolder, "ReShade64.dll"), overwrite: false);
                added = "ReShade64.dll";
            }
            if (!string.Equals(IniEditor.GetValue(IniPath(targetFolder), "Plugins", "LoadReshade"), "true", StringComparison.OrdinalIgnoreCase))
                SetLoadFlag(targetFolder, true);
            return added;
        }

        private static bool HasHostedDll(string targetFolder) =>
            File.Exists(Path.Combine(targetFolder, "ReShade64.dll")) ||
            File.Exists(Path.Combine(targetFolder, "d3d12-ReShade64.dll"));

        /// <summary>
        /// Brings ReShade to the wanted state. Does nothing when it is already there, so it is safe to call after
        /// any re-injection to restore the user's choice.
        /// </summary>
        public static ReshadeToggleResult SetEnabled(string targetFolder, bool enable)
        {
            var state = GetState(targetFolder);
            if (state == ReshadeState.NotFound || (state == ReshadeState.Enabled) == enable)
            {
                return new ReshadeToggleResult
                {
                    Success = state != ReshadeState.NotFound,
                    NewState = state,
                    Message = state == ReshadeState.NotFound ? "No ReShade files found in that folder." : "ReShade is already in the wanted state."
                };
            }
            return Toggle(targetFolder);
        }

        /// <summary>
        /// Flips whatever state is currently in effect: enabled -> disabled, disabled -> enabled.
        /// </summary>
        public static ReshadeToggleResult Toggle(string targetFolder)
        {
            var result = new ReshadeToggleResult();

            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                result.Success = false;
                result.Message = $"Target folder not found: {targetFolder}";
                result.NewState = ReshadeState.NotFound;
                return result;
            }

            // Whatever state this ends up in, the DLL is the one from ReShade Manager's folder (when it has one).
            SyncFromReshadeManager(targetFolder);

            var enabledFiles = GetReshadeFiles(targetFolder, disabled: false);
            if (GetState(targetFolder) == ReshadeState.Enabled)
            {
                return RenameAll(enabledFiles, addSuffix: true, ReshadeState.Disabled, targetFolder);
            }

            var disabledFiles = GetReshadeFiles(targetFolder, disabled: true);
            if (disabledFiles.Any())
            {
                var renamed = RenameAll(disabledFiles, addSuffix: false, ReshadeState.Enabled, targetFolder);
                if (renamed.Success) EnsureLoaded(targetFolder);
                return renamed;
            }

            if (enabledFiles.Any())
            {
                SetLoadFlag(targetFolder, true);
                EnsureLoaded(targetFolder);
                result.Success = true;
                result.NewState = ReshadeState.Enabled;
                result.Message = "ReShade enabled (OptiScaler.ini LoadReshade=true).";
                return result;
            }

            // Nothing to flip: install ReShade from the ReShade Manager folder and switch it on.
            var managerDll = ReshadeManagerLink.GetDllPath("ReShade64.dll");
            if (managerDll != null && File.Exists(IniPath(targetFolder)))
            {
                File.Copy(managerDll, Path.Combine(targetFolder, "ReShade64.dll"), overwrite: true);
                SetLoadFlag(targetFolder, true);
                result.Success = true;
                result.NewState = ReshadeState.Enabled;
                result.Message = "ReShade installed from the ReShade Manager folder and enabled.";
                return result;
            }

            result.Success = false;
            result.Message = "No ReShade files found in that folder. Inject OptiScaler first — " +
                              "ReShade ships as part of the core file set.";
            result.NewState = ReshadeState.NotFound;
            return result;
        }

        private static ReshadeToggleResult RenameAll(List<string> files, bool addSuffix, ReshadeState newState, string gameRoot)
        {
            var result = new ReshadeToggleResult { NewState = newState };
            var renamed = new List<string>();

            try
            {
                string targetFolder = null;
                foreach (var path in files)
                {
                    targetFolder = Path.GetDirectoryName(path);
                    var dest = addSuffix ? path + DisabledSuffix : path.Substring(0, path.Length - DisabledSuffix.Length);

                    if (File.Exists(dest))
                    {
                        File.Delete(dest); // stale leftover from a previous toggle; safe to overwrite
                    }

                    File.Move(path, dest);
                    renamed.Add(Path.GetFileName(dest));
                }

                // Renaming the DLL alone isn't enough — OptiScaler only loads ReShade64.dll
                // when LoadReshade=true is set in its own ini, so keep that flag in sync.
                if (targetFolder != null)
                {
                    var iniPath = Path.Combine(gameRoot, "OptiScaler.ini");
                    if (File.Exists(iniPath))
                    {
                        IniEditor.SetValue(iniPath, "Plugins", "LoadReshade", newState == ReshadeState.Enabled ? "true" : "false");
                    }
                }

                result.Success = true;
                result.Message = newState == ReshadeState.Disabled
                    ? $"ReShade disabled ({string.Join(", ", renamed)})."
                    : $"ReShade enabled ({string.Join(", ", renamed)}).";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to toggle ReShade: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// Replaces every 64-bit ReShade DLL in the game (switched on or off) with the build from ReShade Manager's
        /// folder. Does nothing when that extension has no folder. Returns how many files changed.
        /// </summary>
        public static int SyncFromReshadeManager(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder)) return 0;
            var source = ReshadeManagerLink.GetDllPath("ReShade64.dll");
            if (source == null) return 0;

            var updated = 0;
            var sourceInfo = new FileInfo(source);
            foreach (var file in GetReshadeFiles(targetFolder, disabled: false).Concat(GetReshadeFiles(targetFolder, disabled: true)))
            {
                if (!Path.GetFileName(file).StartsWith("ReShade64", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var target = new FileInfo(file);
                    if (target.Length == sourceInfo.Length && target.LastWriteTimeUtc == sourceInfo.LastWriteTimeUtc) continue;
                    File.Copy(source, file, overwrite: true);
                    updated++;
                }
                catch
                {
                    // In use (game running): keep the old DLL, it is replaced on the next update.
                }
            }
            return updated;
        }

        /// <summary>True when the file is a ReShade build (checked through its version resource, not its name).</summary>
        public static bool IsReshadeBinary(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                Func<string, bool> has = text => !string.IsNullOrEmpty(text) &&
                    (text.IndexOf("reshade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     text.IndexOf("crosire", StringComparison.OrdinalIgnoreCase) >= 0);
                return has(v.ProductName) || has(v.FileDescription) || has(v.InternalName) || has(v.OriginalFilename) || has(v.CompanyName);
            }
            catch { return false; }
        }

        private static string IniPath(string targetFolder) => Path.Combine(targetFolder, "OptiScaler.ini");

        // No ini (nothing to tell OptiScaler) counts as "on" so behaviour without an ini is unchanged.
        private static bool IsLoadFlagOn(string targetFolder)
        {
            var ini = IniPath(targetFolder);
            if (!File.Exists(ini)) return true;
            return string.Equals(IniEditor.GetValue(ini, "Plugins", "LoadReshade"), "true", StringComparison.OrdinalIgnoreCase);
        }

        private static void SetLoadFlag(string targetFolder, bool on)
        {
            var ini = IniPath(targetFolder);
            if (File.Exists(ini)) IniEditor.SetValue(ini, "Plugins", "LoadReshade", on ? "true" : "false");
        }

        private static List<string> GetReshadeFiles(string targetFolder, bool disabled)
        {
            return Directory.GetFiles(targetFolder, "*", SearchOption.AllDirectories)
                .Where(f =>
                {
                    var name = Path.GetFileName(f);
                    if (!name.StartsWith("ReShade", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    var isDisabled = name.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase);
                    return disabled ? isDisabled : !isDisabled && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
        }
    }
}
