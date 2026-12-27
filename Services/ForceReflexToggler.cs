using System;
using System.IO;

namespace OptiScalerInjector.Services
{
    public enum ForceReflexState
    {
        NotFound,
        Enabled,
        Disabled
    }

    public class ForceReflexToggleResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public ForceReflexState NewState { get; set; }
    }

    /// <summary>
    /// Flips fakenvapi.ini's [fakenvapi] force_reflex key for a single game: 1 forces
    /// NVIDIA Reflex off regardless of the in-game setting, 0 follows whatever the game
    /// itself has Reflex set to. Requires fakenvapi.ini to already be in the target
    /// folder — that only happens once FakeNvapi has been applied (globally enabled,
    /// or with "force-disable Reflex" on at injection time), same precondition as
    /// FakeNvapiToggler. Mirrors its on-disk-state approach so the per-game settings
    /// window can read/flip it the same way.
    /// </summary>
    public static class ForceReflexToggler
    {
        private const string FakenvapiIniFileName = "fakenvapi.ini";
        private const string FakenvapiSection = "fakenvapi";
        private const string ForceReflexKey = "force_reflex";

        /// <summary>
        /// Inspects a target folder without changing anything. Treats a missing
        /// fakenvapi.ini as NotFound.
        /// </summary>
        public static ForceReflexState GetState(string targetFolder)
        {
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null)
            {
                return ForceReflexState.NotFound;
            }

            var value = IniEditor.GetValue(iniPath, FakenvapiSection, ForceReflexKey);
            return IsForced(value) ? ForceReflexState.Enabled : ForceReflexState.Disabled;
        }

        /// <summary>
        /// Flips whatever state is currently set: enabled -> disabled, disabled -> enabled.
        /// </summary>
        public static ForceReflexToggleResult Toggle(string targetFolder)
        {
            var result = new ForceReflexToggleResult();
            var iniPath = ResolveIniPath(targetFolder);

            if (iniPath == null)
            {
                result.Success = false;
                result.Message = "fakenvapi.ini not found in that folder. Enable FakeNvapi in the global " +
                                  "settings and re-inject OptiScaler first.";
                result.NewState = ForceReflexState.NotFound;
                return result;
            }

            try
            {
                var currentlyForced = IsForced(IniEditor.GetValue(iniPath, FakenvapiSection, ForceReflexKey));
                var newState = currentlyForced ? ForceReflexState.Disabled : ForceReflexState.Enabled;

                IniEditor.SetValue(iniPath, FakenvapiSection, ForceReflexKey, newState == ForceReflexState.Enabled ? "1" : "0");

                result.Success = true;
                result.NewState = newState;
                result.Message = newState == ForceReflexState.Enabled
                    ? "NVIDIA Reflex force-disabled (force_reflex=1)."
                    : "NVIDIA Reflex force-disable turned off (force_reflex=0, follows in-game setting)."
                    ;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to toggle Reflex force-disable: {ex.Message}";
                result.NewState = ForceReflexState.NotFound;
            }

            return result;
        }

        // force_reflex is a tri-state upstream (0 = follow in-game, 1 = force disable,
        // 2 = force enable) but this toggle only ever needs to move between "off" and
        // "force disable" — anything other than exactly "1" reads as not-forced.
        private static bool IsForced(string value)
        {
            return string.Equals(value, "1", StringComparison.OrdinalIgnoreCase);
        }

        private static string ResolveIniPath(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                return null;
            }

            var iniPath = Path.Combine(targetFolder, FakenvapiIniFileName);
            return File.Exists(iniPath) ? iniPath : null;
        }
    }
}
