using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OptiScalerInjector.Services
{
    public enum Fsr4Int8State
    {
        NotFound,
        Enabled,
        Disabled
    }

    /// <summary>
    /// Distinguishes which FSR4 model path is currently selected in OptiScaler.ini.
    /// Used by the per-game UI so the two independent toggles (Force FSR 4.1 vs
    /// Force FSR 4.0.2 INT8) can show accurate on/off state.
    /// </summary>
    public enum Fsr4ModelState
    {
        NotFound,
        /// <summary>FSR 4.1 path: fsr31 upscalers + Fsr4ForceEnableInt8=true.</summary>
        Fsr41Forced,
        /// <summary>FSR 4.0.2 INT8 path: fsr31 upscalers, Fsr4ForceEnableInt8 left off.</summary>
        Fsr402Int8Forced,
        /// <summary>FSR 4.1 using the user-supplied lossy DLL build.</summary>
        Fsr41LossyForced,
        /// <summary>Neither force is active.</summary>
        None
    }

    public class Fsr4Int8ToggleResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public Fsr4Int8State NewState { get; set; }
    }

    public class Fsr4ModelToggleResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public Fsr4ModelState NewState { get; set; }
    }

    /// <summary>
    /// Flips OptiScaler.ini's [FSR] Fsr4ForceEnableInt8 key and the three per-API
    /// upscaler selections (fsr31 / fsr31_12). FSR 4.1 needs Fsr4ForceEnableInt8=true;
    /// FSR 4.0.2 INT8 does not. Also handles optional FSR 4.0.2 INT8 DLL overlay.
    /// </summary>
    public static class Fsr4Int8Toggler
    {
        private const string IniFileName = "OptiScaler.ini";
        private const string Fsr4Section = "FSR";
        private const string Fsr4Key = "Fsr4ForceEnableInt8";
        private const string InjectorSection = "OptiScalerInjector";
        private const string LossyFsr41Key = "LossyFsr41";

        private const string UpscalersSection = "Upscalers";
        private const string Dx11Key = "Dx11Upscaler";
        private const string Dx12Key = "Dx12Upscaler";
        private const string VulkanKey = "VulkanUpscaler";

        // FSR4-capable option for each API (OptiScaler.ini comments / existing behavior)
        private const string Dx11Fsr4Value = "fsr31_12";
        private const string Dx12Fsr4Value = "fsr31";
        private const string VulkanFsr4Value = "fsr31_12";

        private const string AutoValue = "auto";

        // The two DX12 FidelityFX DLLs that actually carry the FSR4 model weights.
        private static readonly string[] Fsr4DllFileNames =
        {
            "amd_fidelityfx_dx12.dll",
            "amd_fidelityfx_upscaler_dx12.dll"
        };

        public static Fsr4Int8State GetState(string targetFolder)
        {
            // "Force FSR 4.0.2 INT8" is on when fsr31 upscalers are set and Fsr4ForceEnableInt8 is NOT true.
            var model = GetModelState(targetFolder);
            if (model == Fsr4ModelState.NotFound)
                return Fsr4Int8State.NotFound;
            return model == Fsr4ModelState.Fsr402Int8Forced
                ? Fsr4Int8State.Enabled
                : Fsr4Int8State.Disabled;
        }

        public static Fsr4ModelState GetModelState(string targetFolder)
        {
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null)
            {
                return Fsr4ModelState.NotFound;
            }

            // FSR 4.1.2 INT8 (RDNA2 / Lite) routes through the same upscaler names as 4.0.2d, but is its own
            // mode (see Fsr412Toggler). Don't report it as 4.0.2d.
            if (Fsr412Toggler.GetModel(targetFolder) != null || HlxFsr4Toggler.GetState(targetFolder)
                || DittoSrToggler.GetState(targetFolder))
            {
                return Fsr4ModelState.None;
            }

            var dx12 = IniEditor.GetValue(iniPath, UpscalersSection, Dx12Key);
            var dx11 = IniEditor.GetValue(iniPath, UpscalersSection, Dx11Key);
            var vulkan = IniEditor.GetValue(iniPath, UpscalersSection, VulkanKey);

            // HelixSR also deliberately routes D3D12 through the fsr31 interface.
            // Do not mistake that interface selection for the separate "Force FSR 4.0.2 INT8"
            // option. HelixSR is identified by its explicit FidelityFX library paths.
            if (IsHelixSrBackend(iniPath))
            {
                return HelixSrToggler.GetForwardedFsrModelState(targetFolder);
            }

            var hasFsr4Upscaler = IsFsr4UpscalerValue(dx12)
                      || IsFsr4UpscalerValue(dx11)
                      || IsFsr4UpscalerValue(vulkan);

            // Lossy FSR 4.1 uses the same FSR 4.1 routing, but with a custom DLL build.
            if (IsInt8On(IniEditor.GetValue(iniPath, Fsr4Section, Fsr4Key)) &&
                IsTrue(IniEditor.GetValue(iniPath, InjectorSection, LossyFsr41Key)))
            {
                return Fsr4ModelState.Fsr41LossyForced;
            }

            // FSR 4.1 requires Fsr4ForceEnableInt8=true (per OptiScaler behavior on this setup)
            if (IsInt8On(IniEditor.GetValue(iniPath, Fsr4Section, Fsr4Key)))
            {
                return Fsr4ModelState.Fsr41Forced;
            }

            // FSR 4.0.2 INT8 path: fsr31 upscalers without the 4.1 INT8 force key
            if (hasFsr4Upscaler)
            {
                return Fsr4ModelState.Fsr402Int8Forced;
            }

            return Fsr4ModelState.None;
        }

        private static bool IsFsr4UpscalerValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            return string.Equals(value, Dx12Fsr4Value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, Dx11Fsr4Value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, VulkanFsr4Value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "ffx", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "ffx_12", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsHelixSrBackend(string iniPath)
        {
            var ffx = IniEditor.GetValue(iniPath, "Libraries", "FfxDx12Path");
            var ffxSr = IniEditor.GetValue(iniPath, "Libraries", "FfxDx12SRPath");
            return IsHelixSrPath(ffx) || IsHelixSrPath(ffxSr);
        }

        private static bool IsHelixSrPath(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            var normalized = value.Trim().Trim('\"').Replace('/', '\\');
            return normalized.IndexOf("\\HelixSR\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }


        public static Fsr4ModelToggleResult SetFsr402Int8(
            string targetFolder,
            bool enabled,
            string customDllFolder = null)
        {
            var result = new Fsr4ModelToggleResult();
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null)
            {
                result.Success = false;
                result.Message = "OptiScaler.ini not found in that folder. Inject OptiScaler first.";
                result.NewState = Fsr4ModelState.NotFound;
                return result;
            }

            try
            {
                SetLossyMarker(iniPath, false);
                Apply(iniPath, enabled);
                if (enabled && !string.IsNullOrWhiteSpace(customDllFolder))
                    ApplyCustomDll(customDllFolder, targetFolder);

                result.Success = true;
                result.NewState = enabled ? Fsr4ModelState.Fsr402Int8Forced : Fsr4ModelState.None;
                result.Message = enabled ? "FSR 4.0.2 INT8 forced on." : "FSR 4.0.2 INT8 force turned off.";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to set FSR 4.0.2 INT8: {ex.Message}";
                result.NewState = Fsr4ModelState.NotFound;
            }
            return result;
        }

        public static Fsr4ModelToggleResult SetFsr41(
            string targetFolder,
            bool enabled,
            string optiScalerFolder = null)
        {
            var result = new Fsr4ModelToggleResult();
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null)
            {
                result.Success = false;
                result.Message = "OptiScaler.ini not found in that folder. Inject OptiScaler first.";
                result.NewState = Fsr4ModelState.NotFound;
                return result;
            }

            try
            {
                if (enabled)
                {
                    SetLossyMarker(iniPath, false);
                    ApplyFsr41(iniPath);
                    RestoreStockFsrDlls(optiScalerFolder, targetFolder);
                    result.NewState = Fsr4ModelState.Fsr41Forced;
                    result.Message = "FSR 4.1 forced on.";
                }
                else
                {
                    SetLossyMarker(iniPath, false);
                    Apply(iniPath, enabled: false);
                    result.NewState = Fsr4ModelState.None;
                    result.Message = "FSR 4.1 force turned off.";
                }
                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to set FSR 4.1: {ex.Message}";
                result.NewState = Fsr4ModelState.NotFound;
            }
            return result;
        }

        public static Fsr4ModelToggleResult SetFsr41Lossy(
            string targetFolder,
            bool enabled,
            string lossyDllFolder = null)
        {
            var result = new Fsr4ModelToggleResult();
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null)
            {
                result.Success = false;
                result.Message = "OptiScaler.ini not found in that folder. Inject OptiScaler first.";
                result.NewState = Fsr4ModelState.NotFound;
                return result;
            }

            try
            {
                if (enabled)
                {
                    if (string.IsNullOrWhiteSpace(lossyDllFolder) || !Directory.Exists(lossyDllFolder))
                        throw new DirectoryNotFoundException("Lossy FSR 4.1 DLL folder is not set or does not exist.");

                    ApplyFsr41(iniPath);
                    var copied = ApplyCustomDll(lossyDllFolder, targetFolder);
                    if (copied == null || copied.Count == 0)
                        throw new FileNotFoundException("No amd_fidelityfx_dx12.dll or amd_fidelityfx_upscaler_dx12.dll was found in the Lossy FSR 4.1 DLL folder.");

                    SetLossyMarker(iniPath, true);
                    result.NewState = Fsr4ModelState.Fsr41LossyForced;
                    result.Message = "Lossy FSR 4.1 enabled.";
                }
                else
                {
                    SetLossyMarker(iniPath, false);
                    Apply(iniPath, enabled: false);
                    result.NewState = Fsr4ModelState.None;
                    result.Message = "Lossy FSR 4.1 disabled.";
                }
                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to set Lossy FSR 4.1: {ex.Message}";
                result.NewState = Fsr4ModelState.NotFound;
            }
            return result;
        }

        private static void SetLossyMarker(string iniPath, bool enabled)
        {
            IniEditor.SetValue(iniPath, InjectorSection, LossyFsr41Key, enabled ? "true" : "false");
        }

        public static Fsr4Int8ToggleResult Toggle(string targetFolder, string customDllFolder = null)
        {
            var result = new Fsr4Int8ToggleResult();
            var iniPath = ResolveIniPath(targetFolder);

            if (iniPath == null)
            {
                result.Success = false;
                result.Message = "OptiScaler.ini not found in that folder. Inject OptiScaler first.";
                result.NewState = Fsr4Int8State.NotFound;
                return result;
            }

            try
            {
                var currentlyEnabled = GetState(targetFolder) == Fsr4Int8State.Enabled;
                var newState = currentlyEnabled ? Fsr4Int8State.Disabled : Fsr4Int8State.Enabled;

                Apply(iniPath, newState == Fsr4Int8State.Enabled);

                result.Success = true;
                result.NewState = newState;
                result.Message = newState == Fsr4Int8State.Enabled
                    ? "FSR 4.0.2 INT8 forced on (fsr31 upscalers, Fsr4ForceEnableInt8 left false)."
                    : "FSR 4.0.2 INT8 force turned off (upscalers reverted to auto).";

                if (newState == Fsr4Int8State.Enabled && !string.IsNullOrWhiteSpace(customDllFolder))
                {
                    var dllWarnings = new List<string>();
                    var copied = ApplyCustomDll(customDllFolder, targetFolder, null, dllWarnings);

                    if (copied.Count > 0)
                    {
                        result.Message += $" Also copied {string.Join(", ", copied)} from the FSR 4.0.2 INT8 DLL folder.";
                    }
                    else if (dllWarnings.Count > 0)
                    {
                        result.Message += " " + string.Join(" ", dllWarnings);
                    }
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to toggle FSR 4.0.2 INT8: {ex.Message}";
                result.NewState = Fsr4Int8State.NotFound;
            }

            return result;
        }

        public static Fsr4ModelToggleResult ToggleFsr41(
            string targetFolder,
            string optiScalerFolder = null,
            string fsr402DllFolder = null)
        {
            var result = new Fsr4ModelToggleResult();
            var iniPath = ResolveIniPath(targetFolder);

            if (iniPath == null)
            {
                result.Success = false;
                result.Message = "OptiScaler.ini not found in that folder. Inject OptiScaler first.";
                result.NewState = Fsr4ModelState.NotFound;
                return result;
            }

            try
            {
                var current = GetModelState(targetFolder);
                var enable = current != Fsr4ModelState.Fsr41Forced;

                if (enable)
                {
                    ApplyFsr41(iniPath);
                    // Stock OptiScaler FSR DLLs carry 4.1; custom 4.0.2 DLLs would keep the game on 4.0.2
                    var restored = RestoreStockFsrDlls(optiScalerFolder, targetFolder);
                    result.NewState = Fsr4ModelState.Fsr41Forced;
                    result.Message = restored > 0
                        ? $"FSR 4.1 forced on (Fsr4ForceEnableInt8=true, restored {restored} stock FSR DLL(s))."
                        : "FSR 4.1 forced on (Fsr4ForceEnableInt8=true, fsr31 upscalers).";
                }
                else
                {
                    // Default path is FSR 4.0.2 — keep fsr31 upscalers, clear the 4.1 force key
                    Apply(iniPath, enabled: true);
                    var copied = 0;
                    if (!string.IsNullOrWhiteSpace(fsr402DllFolder))
                        copied = ApplyCustomDll(fsr402DllFolder, targetFolder)?.Count ?? 0;
                    result.NewState = Fsr4ModelState.Fsr402Int8Forced;
                    result.Message = copied > 0
                        ? $"FSR 4.1 off — back to 4.0.2 (Fsr4ForceEnableInt8=false, re-applied {copied} 4.0.2 DLL(s))."
                        : "FSR 4.1 off — back to 4.0.2 (Fsr4ForceEnableInt8=false, fsr31 upscalers).";
                }

                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to toggle FSR 4.1: {ex.Message}";
                result.NewState = Fsr4ModelState.NotFound;
            }

            return result;
        }

        /// <summary>
        /// Copies stock amd_fidelityfx_* DLLs from the OptiScaler release folder into the game folder,
        /// replacing any previously overlaid 4.0.2 INT8 builds so FSR 4.1 can load.
        /// </summary>
        public static int RestoreStockFsrDlls(string optiScalerFolder, string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(optiScalerFolder) || !Directory.Exists(optiScalerFolder))
                return 0;
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
                return 0;

            var count = 0;
            foreach (var fileName in Fsr4DllFileNames)
            {
                var src = OptiScalerLayout.FindSourceFile(optiScalerFolder, fileName);
                if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
                    continue;
                var dest = OptiScalerLayout.GetGamePayloadFile(targetFolder, fileName);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(src, dest, overwrite: true);
                count++;
            }
            return count;
        }

        private const string ForceModelKey = "Fsr4ForceModel";

        /// <summary>
        /// Force FSR 4.0.2 INT8 path. Does NOT set Fsr4ForceEnableInt8 — that key is for FSR 4.1.
        /// </summary>
        public static void Apply(string iniPath, bool enabled)
        {
            SetLossyMarker(iniPath, false);
            ApplyInt8Settings(iniPath, enabled);
        }

        /// <summary>
        /// The ONE place that decides which OptiScaler.ini settings an FSR 4 INT8 DLL runs with.
        /// Every INT8 mode (FSR 4.0.2d, FSR 4.1.1b, Cyboman exact/lossy, custom DLLs and
        /// "Force FSR 4 INT8 over HelixSR") goes through here, so they can never drift apart.
        /// Upscaler names follow the ini's own naming (ffx / ffx_12 on new OptiScaler builds,
        /// fsr31 / fsr31_12 on old ones), and any model-forcing key is returned to auto.
        /// </summary>
        public static void ApplyInt8Settings(string iniPath, bool enabled)
        {
            Fsr412Toggler.ResetIniOverrides(iniPath);
            var ffx = UpscalerSharpnessDefaults.IniUsesFfxNames(iniPath);
            var dx11 = ffx ? "ffx_12" : Dx11Fsr4Value;
            var dx12 = ffx ? "ffx" : Dx12Fsr4Value;
            var vulkan = ffx ? "ffx_12" : VulkanFsr4Value;

            IniEditor.SetValue(iniPath, Fsr4Section, Fsr4Key, Int8Value(iniPath, false));
            if (IniEditor.GetValue(iniPath, Fsr4Section, ForceModelKey) != null)
                IniEditor.SetValue(iniPath, Fsr4Section, ForceModelKey, "auto");
            if (enabled && HelixSrToggler.ShouldKeepHelixDlss(iniPath))
            {
                // HelixSR Scaler with "Force FSR 4 INT8 over HelixSR" off: keep HelixSR's DLSS path.
                dx11 = dx12 = vulkan = HelixSrToggler.HelixUpscalerValue(iniPath);
            }
            IniEditor.SetValue(iniPath, UpscalersSection, Dx11Key, enabled ? dx11 : AutoValue);
            IniEditor.SetValue(iniPath, UpscalersSection, Dx12Key, enabled ? dx12 : AutoValue);
            IniEditor.SetValue(iniPath, UpscalersSection, VulkanKey, enabled ? vulkan : AutoValue);
        }

        /// <summary>
        /// Force FSR 4.1: fsr31 upscalers + Fsr4ForceEnableInt8=true (required for 4.1 to actually run).
        /// </summary>
        public static void ApplyFsr41(string iniPath)
        {
            ApplyNative(iniPath, NativeModelInt8);
        }

        public const string NativeModelInt8 = "INT8";
        public const string NativeModelRdna2 = "RDNA 2";
        public const string NativeModelLite = "Lite";
        public static readonly string[] NativeModels = { NativeModelInt8, NativeModelRdna2, NativeModelLite };

        public static string NormalizeNativeModel(string model)
        {
            foreach (var m in NativeModels)
                if (string.Equals(m, (model ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)) return m;
            return NativeModelInt8;
        }

        // OptiScaler 0.9.5 ini: Fsr4ForceEnableInt8 0 = Disabled, 1 = Force INT8, 2 = Force INT8 RDNA2, 3 = Force INT8 Lite
        private static string NativeModelNumber(string model)
        {
            model = NormalizeNativeModel(model);
            return model == NativeModelRdna2 ? "2" : model == NativeModelLite ? "3" : "1";
        }

        /// <summary>The model the game's ini currently forces (INT8 when the key is on / not a model number).</summary>
        public static string GetNativeModel(string targetFolder)
        {
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null) return NativeModelInt8;
            var value = (IniEditor.GetValue(iniPath, Fsr4Section, Fsr4Key) ?? string.Empty).Trim();
            return value == "2" ? NativeModelRdna2 : value == "3" ? NativeModelLite : NativeModelInt8;
        }

        /// <summary>
        /// "FSR 4" mode: OptiScaler 0.9.5's own FSR 4 INT8 (model 1 / 2 RDNA2 / 3 Lite). FSR 3.1 / FSR 4 upscalers for every API;
        /// Vulkan uses the native FSR 3.1 path (fsr31), not Vulkan-on-DX12, which OptiScaler 0.9.5 drops back to FSR 2.2.1.
        /// On builds that still take true / false the model cannot be chosen, so "true" is written.
        /// </summary>
        public static void ApplyNative(string iniPath, string model)
        {
            Fsr412Toggler.ResetIniOverrides(iniPath);
            SetLossyMarker(iniPath, false);
            var ffx = UpscalerSharpnessDefaults.IniUsesFfxNames(iniPath);
            var keepDlss = HelixSrToggler.ShouldKeepHelixDlss(iniPath);
            IniEditor.SetValue(iniPath, Fsr4Section, Fsr4Key, Int8KeyIsNumeric(iniPath) ? NativeModelNumber(model) : "true");
            if (IniEditor.GetValue(iniPath, Fsr4Section, ForceModelKey) != null)
                IniEditor.SetValue(iniPath, Fsr4Section, ForceModelKey, AutoValue);
            IniEditor.SetValue(iniPath, UpscalersSection, Dx11Key, keepDlss ? HelixSrToggler.HelixUpscalerValue(iniPath) : (ffx ? "ffx_12" : Dx11Fsr4Value));
            IniEditor.SetValue(iniPath, UpscalersSection, Dx12Key, keepDlss ? HelixSrToggler.HelixUpscalerValue(iniPath) : (ffx ? "ffx" : Dx12Fsr4Value));
            IniEditor.SetValue(iniPath, UpscalersSection, VulkanKey, keepDlss ? HelixSrToggler.HelixUpscalerValue(iniPath) : (ffx ? "ffx" : Dx12Fsr4Value));
        }

        /// <summary>Applies / removes the "FSR 4" mode for a game folder, restoring the stock FidelityFX DLLs when enabling.</summary>
        public static Fsr4ModelToggleResult SetNative(string targetFolder, bool enabled, string optiScalerFolder, string model)
        {
            var result = new Fsr4ModelToggleResult();
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null)
            {
                result.Success = false;
                result.Message = "OptiScaler.ini not found in that folder. Inject OptiScaler first.";
                result.NewState = Fsr4ModelState.NotFound;
                return result;
            }
            try
            {
                if (enabled)
                {
                    ApplyNative(iniPath, model);
                    RestoreStockFsrDlls(optiScalerFolder, targetFolder);
                    result.NewState = Fsr4ModelState.Fsr41Forced;
                    result.Message = "FSR 4 (" + NormalizeNativeModel(model) + ") on.";
                }
                else
                {
                    SetLossyMarker(iniPath, false);
                    Apply(iniPath, enabled: false);
                    result.NewState = Fsr4ModelState.None;
                    result.Message = "FSR 4 turned off.";
                }
                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = "Failed to set FSR 4: " + ex.Message;
                result.NewState = Fsr4ModelState.NotFound;
            }
            return result;
        }

        public static List<string> ApplyCustomDllFile(string dllPath, string targetFolder)
        {
            var copied = new List<string>();
            if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath) || string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
                return copied;

            var sourceName = Path.GetFileName(dllPath);
            var destinationName = string.Equals(sourceName, "amd_fidelityfx_dx12.dll", StringComparison.OrdinalIgnoreCase)
                ? "amd_fidelityfx_dx12.dll"
                : "amd_fidelityfx_upscaler_dx12.dll";
            var dest = Path.Combine(targetFolder, destinationName);
            File.Copy(dllPath, dest, true);
            copied.Add(destinationName);
            return copied;
        }

        public static Fsr4ModelToggleResult SetCustomFsr4Dll(string targetFolder, bool enabled, string dllPath)
        {
            var result = new Fsr4ModelToggleResult();
            var iniPath = ResolveIniPath(targetFolder);
            if (iniPath == null)
            {
                result.Success = false;
                result.Message = "OptiScaler.ini not found in that folder. Inject OptiScaler first.";
                result.NewState = Fsr4ModelState.NotFound;
                return result;
            }

            try
            {
                SetLossyMarker(iniPath, false);
                Apply(iniPath, enabled);
                if (enabled)
                {
                    var copied = ApplyCustomDllFile(dllPath, targetFolder);
                    if (copied.Count == 0)
                        throw new FileNotFoundException("The custom FSR 4 DLL file does not exist.", dllPath);
                }
                result.Success = true;
                result.NewState = enabled ? Fsr4ModelState.Fsr402Int8Forced : Fsr4ModelState.None;
                result.Message = enabled ? "Custom FSR 4 DLL enabled." : "Custom FSR 4 DLL disabled.";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to set custom FSR 4 DLL: {ex.Message}";
                result.NewState = Fsr4ModelState.NotFound;
            }
            return result;
        }

        public static List<string> ApplyCustomDll(
            string dllSourceFolder,
            string targetFolder,
            List<string> copiedFiles = null,
            List<string> warnings = null)
        {
            var copied = new List<string>();

            if (string.IsNullOrWhiteSpace(dllSourceFolder) || !Directory.Exists(dllSourceFolder))
            {
                return copied;
            }

            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                return copied;
            }

            foreach (var fileName in Fsr4DllFileNames)
            {
                var src = Path.Combine(dllSourceFolder, fileName);
                if (!File.Exists(src))
                {
                    continue;
                }

                var dest = Path.Combine(targetFolder, fileName);
                File.Copy(src, dest, overwrite: true);
                copied.Add(fileName);

                if (copiedFiles != null && !copiedFiles.Contains(fileName, StringComparer.OrdinalIgnoreCase))
                {
                    copiedFiles.Add(fileName);
                }
            }

            if (copied.Count == 0)
            {
                warnings?.Add(
                    "FSR 4.0.2 INT8 DLL folder is set, but neither amd_fidelityfx_dx12.dll nor " +
                    "amd_fidelityfx_upscaler_dx12.dll was found there.");
            }

            return copied;
        }

        /// <summary>
        /// Replaces the game's existing amd_fidelityfx_upscaler_dx12.dll with the
        /// FSR 4.0.2 build from the configured source folder. Only that one DLL is
        /// touched — overwritten in place wherever the game already has it.
        /// </summary>
        public static Fsr4Int8ToggleResult InjectDllsOnly(
            string dllSourceFolder,
            string targetFolder,
            string searchRoot = null)
        {
            var result = new Fsr4Int8ToggleResult();
            const string dllName = "amd_fidelityfx_upscaler_dx12.dll";

            if (string.IsNullOrWhiteSpace(dllSourceFolder) || !Directory.Exists(dllSourceFolder))
            {
                result.Success = false;
                result.Message = "FSR 4.0.2 INT8 DLL folder is not set or does not exist.";
                result.NewState = Fsr4Int8State.NotFound;
                return result;
            }

            var src = Path.Combine(dllSourceFolder, dllName);
            if (!File.Exists(src))
            {
                var alt = Path.Combine(dllSourceFolder, "amd_fidelityfx_dx12.dll");
                if (File.Exists(alt))
                    src = alt;
                else
                {
                    result.Success = false;
                    result.Message =
                        $"Source folder must contain {dllName} (or amd_fidelityfx_dx12.dll):\n{dllSourceFolder}";
                    result.NewState = Fsr4Int8State.NotFound;
                    return result;
                }
            }

            var root = !string.IsNullOrWhiteSpace(searchRoot) && Directory.Exists(searchRoot)
                ? searchRoot
                : targetFolder;

            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                result.Success = false;
                result.Message = $"Game folder not found: {root}";
                result.NewState = Fsr4Int8State.NotFound;
                return result;
            }

            try
            {
                var gameDll = FindGameFile(root, dllName);
                if (gameDll == null)
                {
                    result.Success = false;
                    result.Message =
                        $"Could not find the game's {dllName} under:\n{root}\n\n" +
                        "Make sure this title ships that FidelityFX DLL.";
                    result.NewState = Fsr4Int8State.NotFound;
                    return result;
                }

                FileInjector.EnsureOriginalSnapshot(root);
                File.Copy(src, gameDll, overwrite: true);

                result.Success = true;
                result.NewState = Fsr4Int8State.Disabled;
                result.Message =
                    $"Replaced the game's {dllName} with FSR 4.0.2:\n{gameDll}";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Failed to replace {dllName}: {ex.Message}";
                result.NewState = Fsr4Int8State.NotFound;
            }

            return result;
        }

        private static string FindGameFile(string root, string fileName)
        {
            try
            {
                var direct = Path.Combine(root, fileName);
                if (File.Exists(direct)) return direct;
            }
            catch { }

            var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Content", "Engine", "Intermediate", "Saved", "DerivedDataCache",
                ".git", "Redist", "Redistributables", "DirectX", "_CommonRedist",
                "EasyAntiCheat", "BattlEye", "Symbol", "Symbols"
            };

            try
            {
                var queue = new Queue<Tuple<string, int>>();
                queue.Enqueue(Tuple.Create(root, 0));
                int dirs = 0;
                const int maxDepth = 6;
                const int maxDirs = 150;

                while (queue.Count > 0 && dirs < maxDirs)
                {
                    var item = queue.Dequeue();
                    var dir = item.Item1;
                    var depth = item.Item2;
                    dirs++;

                    try
                    {
                        var hit = Path.Combine(dir, fileName);
                        if (File.Exists(hit)) return hit;
                    }
                    catch { }

                    if (depth >= maxDepth) continue;
                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(dir))
                        {
                            var name = Path.GetFileName(sub);
                            if (skip.Contains(name)) continue;
                            queue.Enqueue(Tuple.Create(sub, depth + 1));
                        }
                    }
                    catch { }
                }
            }
            catch { }

            return null;
        }

        private static bool IsTrue(string value)
        {
            return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Per-game "FSR 4" mode: OptiScaler 0.9.5+ runs FSR 4 INT8 itself (Fsr4ForceEnableInt8 = 1, FSR 3.1 / FSR 4 upscalers,
        /// stock FidelityFX DLLs), so no DLL has to be swapped.
        /// </summary>
        public const string ModeNative = "FSR 4";

        /// <summary>
        /// OptiScaler 0.9.5 documents Fsr4ForceEnableInt8 as a number (0 = off, 1 = force INT8, 2 = RDNA2, 3 = Lite);
        /// older builds take true / false. The style is read from the ini itself: the key's current value,
        /// or the comment lines above it.
        /// </summary>
        internal static bool Int8KeyIsNumeric(string iniPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(iniPath) || !File.Exists(iniPath)) return false;
                var lines = File.ReadAllLines(iniPath);
                for (int i = 0; i < lines.Length; i++)
                {
                    var t = lines[i].Trim();
                    var eq = t.IndexOf('=');
                    if (eq <= 0 || t.StartsWith(";")) continue;
                    if (!string.Equals(t.Substring(0, eq).Trim(), Fsr4Key, StringComparison.OrdinalIgnoreCase)) continue;

                    var value = t.Substring(eq + 1).Trim();
                    int number;
                    if (int.TryParse(value, out number)) return true;
                    if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return false;

                    for (int j = i - 1; j >= 0; j--)
                    {
                        var c = lines[j].Trim();
                        if (!c.StartsWith(";")) break;
                        if (c.IndexOf("0 = Disabled", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            c.IndexOf("Force INT8", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
                    return false;
                }
            }
            catch { }
            return false;
        }

        /// <summary>The value to write to Fsr4ForceEnableInt8 for "on" / "off", in the style this ini's build expects.</summary>
        internal static string Int8Value(string iniPath, bool on)
        {
            if (Int8KeyIsNumeric(iniPath)) return on ? "1" : "0";
            return on ? "true" : "false";
        }

        /// <summary>True for "true" and for any forced INT8 number (1, 2, 3).</summary>
        internal static bool IsInt8On(string value)
        {
            if (IsTrue(value)) return true;
            int number;
            return int.TryParse((value ?? string.Empty).Trim(), out number) && number >= 1;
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
