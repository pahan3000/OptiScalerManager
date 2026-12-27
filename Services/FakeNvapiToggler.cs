using System;
using System.IO;

namespace OptiScalerInjector.Services
{
    public enum FakeNvapiState
    {
        NotFound,
        Enabled,
        Disabled
    }

    public class FakeNvapiToggleResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public FakeNvapiState NewState { get; set; }
    }

    /// <summary>
    /// Flips OptiScaler.ini's [NvApi] OverrideNvapiDll key for a single game, without
    /// touching whatever fakenvapi.ini / Reflex settings were configured at injection
    /// time. Requires nvapi64.dll to already be sitting in the target folder — that
    /// only happens when FakeNvapi was enabled (globally or via re-inject), since
    /// OverrideNvapiDll=true with no nvapi64.dll present would just break the game's
    /// real nvapi loading. Mirrors Fsr4Int8Toggler's on-disk-state approach so the
    /// per-game settings window can read/flip it the same way.
    /// </summary>
    public static class FakeNvapiToggler
    {
        private const string IniFileName = "OptiScaler.ini";
        private const string NvApiDllFileName = "nvapi64.dll";
        private const string NvApiSection = "NvApi";
        private const string NvApiKey = "OverrideNvapiDll";

        /// <summary>
        /// Inspects a target folder without changing anything. Treats a missing
        /// nvapi64.dll as NotFound — flipping the ini key alone wouldn't do anything
        /// useful without the DLL there to actually load.
        /// </summary>
        public static FakeNvapiState GetState(string targetFolder)
        {
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null || !File.Exists(Path.Combine(targetFolder, NvApiDllFileName)))
            {
                return FakeNvapiState.NotFound;
            }

            var value = IniEditor.GetValue(iniPath, NvApiSection, NvApiKey);
            return IsTrue(value) ? FakeNvapiState.Enabled : FakeNvapiState.Disabled;
        }

        /// <summary>
        /// Flips whatever state is currently set: enabled -> disabled, disabled -> enabled.
        /// </summary>
        public static FakeNvapiToggleResult Toggle(string targetFolder)
        {
            var result = new FakeNvapiToggleResult();
            var iniPath = ResolveIniPath(targetFolder);

            if (iniPath == null || !File.Exists(Path.Combine(targetFolder, NvApiDllFileName)))
            {
                result.Success = false;
                result.Message = "nvapi64.dll not found in that folder. Enable FakeNvapi in the global " +
                                  "settings and re-inject OptiScaler first.";
                result.NewState = FakeNvapiState.NotFound;
                return result;
            }

            try
            {
                var currentlyEnabled = IsTrue(IniEditor.GetValue(iniPath, NvApiSection, NvApiKey));
                var newState = currentlyEnabled ? FakeNvapiState.Disabled : FakeNvapiState.Enabled;

                IniEditor.SetValue(iniPath, NvApiSection, NvApiKey, newState == FakeNvapiState.Enabled ? "true" : "false");

                result.Success = true;
                result.NewState = newState;
                result.Message = newState == FakeNvapiState.Enabled
                    ? "FakeNvapi enabled (OverrideNvapiDll=true)."
                    : "FakeNvapi disabled (OverrideNvapiDll=false).";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to toggle FakeNvapi: {ex.Message}";
                result.NewState = FakeNvapiState.NotFound;
            }

            return result;
        }

        private static bool IsTrue(string value)
        {
            return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveIniPath(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                return null;
            }

            var iniPath = Path.Combine(targetFolder, IniFileName);
            return File.Exists(iniPath) ? iniPath : null;
        }
    }
}
