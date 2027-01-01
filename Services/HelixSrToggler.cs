using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Playnite.SDK.Data;

namespace OptiScalerInjector.Services
{
    public enum HelixSrState
    {
        NotInstalled,
        Disabled,
        Enabled
    }

    public static class HelixSrToggler
    {
        private const string StateFileName = ".optiscaler_helixsr.state";
        private const string IniFileName = "OptiScaler.ini";
        private const string ManifestFileName = "optiscaler_injector.manifest.json";
        private const string ForwardedUpscalerFileName = "amd_fidelityfx_upscaler_dx12.amd.dll";
        private const string ForwardingSection = "Forwarding";
        private const string ForwardingKey = "UpscalerDll";
        private const string InjectorSection = "OptiScalerInjector";
        private const string ForwardedModeKey = "ForwardedFsr4Mode";
        private const string VersionMarkerFileName = ".optiscaler_helixsr.version";
        private const string ModernForwardModeFileName = ".optiscaler_forwarded_fsr4.mode";

        private static readonly byte[] EmbeddedNetworkMagic = Encoding.ASCII.GetBytes("HXSRNET1");

        /// <summary>
        /// HelixSR 1.8+ setups append the built network to the runtime DLL (a footer starting with
        /// "HXSRNET1" sits 32 bytes from the end) and delete helixsr_weights.bin / helixsr_kernels.pak.
        /// </summary>
        public static bool HasEmbeddedNetwork(string dllPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath)) return false;
                using (var fs = new FileStream(dllPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < 32) return false;
                    fs.Seek(-32, SeekOrigin.End);
                    var tag = new byte[EmbeddedNetworkMagic.Length];
                    if (fs.Read(tag, 0, tag.Length) != tag.Length) return false;
                    for (var i = 0; i < tag.Length; i++)
                        if (tag[i] != EmbeddedNetworkMagic[i]) return false;
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// Folders of a HelixSR install that can hold the runtime DLL. HelixSR up to 3.0 built the network into a
        /// DLL at the top of the folder (amd_fidelityfx_dx12.dll / amd_fidelityfx_upscaler_dx12.dll); HelixSR 3.1+
        /// builds it into HelixSR\helixsr.dll, one folder down.
        /// </summary>
        public static IEnumerable<string> RuntimeFolders(string helixSrFolder)
        {
            if (string.IsNullOrWhiteSpace(helixSrFolder)) yield break;
            yield return helixSrFolder;
            yield return Path.Combine(helixSrFolder, "HelixSR");
        }

        /// <summary>
        /// The newest DLL that carries the built network, whatever it is called and in whichever layout it was
        /// built (see <see cref="RuntimeFolders"/>), or null when no network has been built.
        /// </summary>
        public static string FindBuiltRuntimeDll(string helixSrFolder)
        {
            try
            {
                return RuntimeFolders(helixSrFolder)
                    .Where(Directory.Exists)
                    .SelectMany(d => Directory.GetFiles(d, "*.dll", SearchOption.TopDirectoryOnly))
                    .Where(f => HasEmbeddedNetwork(f))
                    .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                    .FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>True when the folder holds a built network: embedded in the DLL, or the two legacy files.</summary>
        public static bool HasBuiltNetwork(string helixSrFolder)
        {
            if (string.IsNullOrWhiteSpace(helixSrFolder)) return false;
            if (File.Exists(Path.Combine(helixSrFolder, "helixsr_weights.bin")) &&
                File.Exists(Path.Combine(helixSrFolder, "helixsr_kernels.pak")))
                return true;
            return FindBuiltRuntimeDll(helixSrFolder) != null;
        }

        /// <summary>True when Preset K (Model K) files are present under HelixSR\k or k\.</summary>
        public static bool HasPresetK(string helixSrFolder)
        {
            if (string.IsNullOrWhiteSpace(helixSrFolder) || !Directory.Exists(helixSrFolder)) return false;
            foreach (var dir in new[]
            {
                Path.Combine(helixSrFolder, "HelixSR", "k"),
                Path.Combine(helixSrFolder, "k")
            })
            {
                if (File.Exists(Path.Combine(dir, "helixsr.dll"))) return true;
            }
            try
            {
                return Directory.GetFiles(helixSrFolder, "helixsr.dll", SearchOption.AllDirectories)
                    .Any(f =>
                    {
                        var parent = Path.GetFileName(Path.GetDirectoryName(f) ?? "");
                        return string.Equals(parent, "k", StringComparison.OrdinalIgnoreCase);
                    });
            }
            catch { return false; }
        }

        /// <summary>True when standard HLX FSR 4 or Full is available in the managed tree / Scaler custom.</summary>
        public static bool HasHlxFsr4(string helixSrFolder)
        {
            return HlxFsr4Toggler.FindSource(helixSrFolder, full: false) != null
                || HlxFsr4Toggler.FindSource(helixSrFolder, full: true) != null;
        }

        public static bool IsNgxLayout(string helixSrFolder)
        {
            if (string.IsNullOrWhiteSpace(helixSrFolder) || !Directory.Exists(helixSrFolder)) return false;

            // Prefer the managed release marker over file heuristics. HelixSR 1.6.x briefly
            // used the NGX/nvngx.dll layout, while 1.7+ returned to the FSR 3.1-facing
            // runtime but can still contain manual-install/dxgi.dll. Treating the presence
            // of manual-install/dxgi.dll as NGX made the per-game toggle a no-op/failure
            // for 1.7 installs.
            try
            {
                var marker = Path.Combine(helixSrFolder, VersionMarkerFileName);
                if (File.Exists(marker))
                {
                    var tag = (File.ReadAllText(marker) ?? string.Empty).Trim();
                    if (TryParseMajorMinor(tag, out var major, out var minor))
                    {
                        if (major > 1 || (major == 1 && minor >= 7)) return false;
                        if (major == 1 && minor == 6) return true;
                    }
                }
            }
            catch { }

            // FSR runtime files take precedence for unmarked/manual installs.
            if (File.Exists(Path.Combine(helixSrFolder, "amd_fidelityfx_dx12.dll")) ||
                File.Exists(Path.Combine(helixSrFolder, "amd_fidelityfx_upscaler_dx12.dll")))
                return false;

            return File.Exists(Path.Combine(helixSrFolder, "nvngx.dll"));
        }

        public static HelixSrState GetState(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return HelixSrState.NotInstalled;
            var iniPath = Path.Combine(targetFolder, IniFileName);
            if (!File.Exists(iniPath)) return HelixSrState.NotInstalled;

            var helixFolder = Path.Combine(targetFolder, "HelixSR");
            if (File.Exists(Path.Combine(helixFolder, ScalerDllName))) return HelixSrState.Enabled;
            var nvngx = Path.Combine(helixFolder, "nvngx.dll");
            if (File.Exists(nvngx))
            {
                var dx12Ngx = IniEditor.GetValue(iniPath, "Upscalers", "Dx12Upscaler");
                var nvngxPath = IniEditor.GetValue(iniPath, "Libraries", "NvngxPath");
                if (string.Equals(dx12Ngx, "dlss", StringComparison.OrdinalIgnoreCase) && PointsAtFolder(nvngxPath, helixFolder))
                    return HelixSrState.Enabled;
            }

            // Legacy HelixSR <=1.4 FSR 3.1 layout.
            var dx12 = IniEditor.GetValue(iniPath, "Upscalers", "Dx12Upscaler");
            var ffx = IniEditor.GetValue(iniPath, "Libraries", "FfxDx12Path");
            var ffxSr = IniEditor.GetValue(iniPath, "Libraries", "FfxDx12SRPath");
            var pointsAtHelix = PointsAtFolder(ffx, helixFolder) || PointsAtFolder(ffxSr, helixFolder);
            var dllPresent = File.Exists(Path.Combine(helixFolder, "amd_fidelityfx_dx12.dll")) ||
                             File.Exists(Path.Combine(helixFolder, "amd_fidelityfx_upscaler_dx12.dll"));
            // "ffx" is the same FSR 3.1 / FSR 4 entry under the newer OptiScaler naming, and the
            // FSR 4 toggles write it; both must still count as HelixSR being on.
            var ffxEntry = string.Equals(dx12, "fsr31", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(dx12, "ffx", StringComparison.OrdinalIgnoreCase);
            return ffxEntry && pointsAtHelix && dllPresent
                ? HelixSrState.Enabled
                : HelixSrState.Disabled;
        }

        public static Fsr4ModelState GetForwardedFsrModelState(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return Fsr4ModelState.None;
            var helixFolder = Path.Combine(targetFolder, "HelixSR");

            // HelixSR 1.7+ exposes custom FSR DLLs from HelixSR\my-fsr. Check that
            // before looking for stale 1.6 nvngx.dll leftovers.
            var modernDll = Path.Combine(helixFolder, "my-fsr", "amd_fidelityfx_upscaler_dx12.dll");
            var modernAltDll = Path.Combine(helixFolder, "my-fsr", "amd_fidelityfx_dx12.dll");
            var modernMode = Path.Combine(helixFolder, ModernForwardModeFileName);
            if ((File.Exists(modernDll) || File.Exists(modernAltDll)) && File.Exists(modernMode))
            {
                var modeText = File.ReadAllText(modernMode).Trim();
                if (string.Equals(modeText, "lossy", StringComparison.OrdinalIgnoreCase)) return Fsr4ModelState.Fsr41LossyForced;
                if (string.Equals(modeText, "int8", StringComparison.OrdinalIgnoreCase)) return Fsr4ModelState.Fsr402Int8Forced;
                return Fsr4ModelState.Fsr41Forced;
            }

            var helixIni = Path.Combine(helixFolder, "helixsr.ini");
            if (!File.Exists(helixIni)) return Fsr4ModelState.None;
            var upscaler = IniEditor.GetValue(helixIni, ForwardingSection, ForwardingKey);
            var forwardedDll = Path.Combine(helixFolder, ForwardedUpscalerFileName);
            if (!string.Equals(upscaler, ForwardedUpscalerFileName, StringComparison.OrdinalIgnoreCase) || !File.Exists(forwardedDll))
                return Fsr4ModelState.None;
            var mode = IniEditor.GetValue(helixIni, InjectorSection, ForwardedModeKey);
            if (string.Equals(mode, "lossy", StringComparison.OrdinalIgnoreCase)) return Fsr4ModelState.Fsr41LossyForced;
            if (string.Equals(mode, "int8", StringComparison.OrdinalIgnoreCase)) return Fsr4ModelState.Fsr402Int8Forced;
            return Fsr4ModelState.Fsr41Forced;
        }


        public static InjectionResult SetFsr4ForwardingFile(string dllPath, string targetFolder, bool enabled, string mode = "custom")
        {
            var result = new InjectionResult();
            try
            {
                if (GetState(targetFolder) != HelixSrState.Enabled)
                    throw new InvalidOperationException("HelixSR must be enabled for this game first.");

                var helixFolder = Path.Combine(targetFolder, "HelixSR");
                if (IsModernFsrLayout(helixFolder))
                {
                    var myFsr = Path.Combine(helixFolder, "my-fsr");
                    Directory.CreateDirectory(myFsr);
                    var modeMarker = Path.Combine(helixFolder, ModernForwardModeFileName);
                    TryDelete(Path.Combine(myFsr, "amd_fidelityfx_upscaler_dx12.dll"));
                    TryDelete(Path.Combine(myFsr, "amd_fidelityfx_dx12.dll"));
                    TryDelete(Path.Combine(myFsr, "amd_fidelityfx_loader_dx12.dll"));
                    if (enabled)
                    {
                        if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
                            throw new FileNotFoundException("The custom FSR 4 DLL file does not exist.", dllPath);
                        var destinationName = string.Equals(Path.GetFileName(dllPath), "amd_fidelityfx_dx12.dll", StringComparison.OrdinalIgnoreCase)
                            ? "amd_fidelityfx_dx12.dll"
                            : "amd_fidelityfx_upscaler_dx12.dll";
                        File.Copy(dllPath, Path.Combine(myFsr, destinationName), true);
                        File.WriteAllText(modeMarker, string.IsNullOrWhiteSpace(mode) ? "custom" : mode);
                        result.Message = @"Custom FSR 4 DLL copied to HelixSR\my-fsr.";
                    }
                    else
                    {
                        if (File.Exists(modeMarker)) File.Delete(modeMarker);
                        result.Message = "Custom FSR 4 forwarding disabled; HelixSR remains enabled.";
                    }
                    result.Success = true;
                    return result;
                }

                if (File.Exists(Path.Combine(helixFolder, "nvngx.dll")))
                {
                    result.Success = true;
                    result.Message = "HelixSR 1.6.x uses the DLSS/NGX backend; FSR 4 forwarding is not used.";
                    return result;
                }

                var helixIni = Path.Combine(helixFolder, "helixsr.ini");
                if (!File.Exists(helixIni)) File.WriteAllText(helixIni, "; HelixSR per-game settings" + Environment.NewLine);
                var forwardedDll = Path.Combine(helixFolder, ForwardedUpscalerFileName);
                if (enabled)
                {
                    if (string.IsNullOrWhiteSpace(dllPath) || !File.Exists(dllPath))
                        throw new FileNotFoundException("The custom FSR 4 DLL file does not exist.", dllPath);
                    File.Copy(dllPath, forwardedDll, true);
                    IniEditor.SetValue(helixIni, ForwardingSection, ForwardingKey, ForwardedUpscalerFileName);
                    IniEditor.SetValue(helixIni, InjectorSection, ForwardedModeKey, string.IsNullOrWhiteSpace(mode) ? "custom" : mode);
                    result.Message = "Custom FSR 4 DLL forwarded through legacy HelixSR.";
                }
                else
                {
                    TryDelete(forwardedDll);
                    IniEditor.RemoveValue(helixIni, ForwardingSection, ForwardingKey);
                    IniEditor.RemoveValue(helixIni, InjectorSection, ForwardedModeKey);
                    result.Message = "Custom FSR 4 forwarding disabled; HelixSR remains enabled.";
                }
                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = "Failed to configure custom FSR 4 with HelixSR: " + ex.Message;
            }
            return result;
        }

        public static InjectionResult SetFsr4Forwarding(string sourceFolder, string targetFolder, bool enabled, string mode = "fsr41")
        {
            var result = new InjectionResult();
            try
            {
                if (GetState(targetFolder) != HelixSrState.Enabled)
                    throw new InvalidOperationException("HelixSR must be enabled for this game first.");

                var helixFolder = Path.Combine(targetFolder, "HelixSR");

                // HelixSR 1.7+ returned to the FSR runtime and may still have a stale nvngx.dll
                // left behind by a previous 1.6 installation. Always trust the saved release
                // marker / modern FSR layout before using nvngx.dll as a 1.6 detector.
                if (IsModernFsrLayout(helixFolder))
                {
                    var myFsr = Path.Combine(helixFolder, "my-fsr");
                    Directory.CreateDirectory(myFsr);
                    var modeMarker = Path.Combine(helixFolder, ModernForwardModeFileName);
                    if (enabled)
                    {
                        if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
                            throw new DirectoryNotFoundException("The FSR 4 DLL folder is not set or does not exist.");

                        // HelixSR 1.7 accepts a custom FSR payload from my-fsr. Some managed
                        // sources use amd_fidelityfx_upscaler_dx12.dll, while older/lossy builds
                        // use amd_fidelityfx_dx12.dll. Copy whichever payload exists (and the
                        // loader when present) instead of assuming only the upscaler filename.
                        var copied = CopyFsrPayloadToMyFsr(sourceFolder, myFsr);
                        if (copied == 0)
                            throw new FileNotFoundException("No supported FidelityFX FSR DLL was found in the selected FSR 4 folder or its subfolders.");

                        File.WriteAllText(modeMarker, string.IsNullOrWhiteSpace(mode) ? "fsr41" : mode);
                        result.Message = "FSR 4 is now available next to HelixSR through its my-fsr folder.";
                    }
                    else
                    {
                        TryDelete(Path.Combine(myFsr, "amd_fidelityfx_upscaler_dx12.dll"));
                        TryDelete(Path.Combine(myFsr, "amd_fidelityfx_dx12.dll"));
                        TryDelete(Path.Combine(myFsr, "amd_fidelityfx_loader_dx12.dll"));
                        if (File.Exists(modeMarker)) File.Delete(modeMarker);
                        result.Message = "FSR 4 forwarding disabled; HelixSR remains enabled.";
                    }
                    result.Success = true;
                    return result;
                }

                // Only treat nvngx.dll as the 1.6 NGX generation when the folder is not marked
                // as a 1.7+ FSR layout. This prevents stale 1.6 files from blocking my-fsr.
                if (File.Exists(Path.Combine(helixFolder, "nvngx.dll")))
                {
                    result.Success = true;
                    result.Message = "HelixSR 1.6.x uses the DLSS/NGX backend; FSR 4 forwarding is not used.";
                    return result;
                }

                var helixIni = Path.Combine(helixFolder, "helixsr.ini");
                if (!File.Exists(helixIni)) File.WriteAllText(helixIni, "; HelixSR per-game settings" + Environment.NewLine);
                var forwardedDll = Path.Combine(helixFolder, ForwardedUpscalerFileName);
                if (enabled)
                {
                    if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
                        throw new DirectoryNotFoundException("The FSR 4 DLL folder is not set or does not exist.");
                    var source = FindFsr4UpscalerDll(sourceFolder);
                    if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                        throw new FileNotFoundException("amd_fidelityfx_upscaler_dx12.dll was not found in the selected FSR 4 DLL folder or its subfolders.", source);
                    File.Copy(source, forwardedDll, true);
                    IniEditor.SetValue(helixIni, ForwardingSection, ForwardingKey, ForwardedUpscalerFileName);
                    IniEditor.SetValue(helixIni, InjectorSection, ForwardedModeKey, string.IsNullOrWhiteSpace(mode) ? "fsr41" : mode);
                    result.Message = "FSR 4 is now available next to legacy HelixSR in OptiScaler's FFX Upscaler menu.";
                }
                else
                {
                    var configured = IniEditor.GetValue(helixIni, ForwardingSection, ForwardingKey);
                    if (string.Equals(configured, ForwardedUpscalerFileName, StringComparison.OrdinalIgnoreCase))
                        IniEditor.RemoveValue(helixIni, ForwardingSection, ForwardingKey);
                    IniEditor.RemoveValue(helixIni, InjectorSection, ForwardedModeKey);
                    if (File.Exists(forwardedDll)) File.Delete(forwardedDll);
                    result.Message = "FSR 4 forwarding disabled; HelixSR remains enabled.";
                }
                result.Success = true;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = "HelixSR FSR 4 forwarding failed: " + ex.Message;
            }
            return result;
        }

        public static InjectionResult SetEnabled(string helixSrFolder, string targetFolder, bool enabled)
        {
            var result = new InjectionResult();
            try
            {
                var iniPath = Path.Combine(targetFolder ?? string.Empty, IniFileName);
                if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder) || !File.Exists(iniPath))
                {
                    result.Success = false;
                    result.Message = "OptiScaler.ini was not found for this game. Inject OptiScaler first.";
                    return result;
                }
                if (enabled) Enable(helixSrFolder, targetFolder, iniPath); else Disable(targetFolder, iniPath);
                result.Success = true;
                result.Message = enabled ? "HelixSR enabled for this game." : "HelixSR disabled for this game.";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = "HelixSR toggle failed: " + ex.Message;
            }
            return result;
        }

        public static void Enable(string helixSrFolder, string targetFolder, string iniPath)
        {
            if (string.IsNullOrWhiteSpace(helixSrFolder) || !Directory.Exists(helixSrFolder))
                throw new DirectoryNotFoundException("The installed HelixSR folder was not found. Use Download latest & install in extension settings first.");

            // HelixSR replaces DittoSR, so no swapped DittoSR DLL may stay in the FSR path.
            DittoSrToggler.RemoveLeftovers(targetFolder);
            CustomProvider.Remove(targetFolder, CustomProvider.DittoName, iniPath);
            if (DittoSrToggler.GetState(targetFolder)) IniEditor.SetValue(iniPath, "OptiScalerInjector", "DittoSr", "false");

            if (IsNgxLayout(helixSrFolder))
            {
                EnableNgx(helixSrFolder, targetFolder, iniPath);
                return;
            }

            EnableScaler(helixSrFolder, targetFolder, iniPath);
        }

        private static void EnableNgx(string helixSrFolder, string targetFolder, string iniPath)
        {
            var sourceNvngx = Path.Combine(helixSrFolder, "nvngx.dll");
            var sourceProxy = Path.Combine(helixSrFolder, "manual-install", "dxgi.dll");
            if (!File.Exists(sourceNvngx)) throw new FileNotFoundException("HelixSR setup has not produced nvngx.dll yet. Run/update HelixSR setup first.", sourceNvngx);
            if (!File.Exists(sourceProxy)) throw new FileNotFoundException("HelixSR setup has not produced manual-install\\dxgi.dll yet.", sourceProxy);

            SavePreviousStateIfNeeded(targetFolder, iniPath);
            var destFolder = Path.Combine(targetFolder, "HelixSR");
            Directory.CreateDirectory(destFolder);
            Directory.CreateDirectory(Path.Combine(destFolder, "backup"));
            File.Copy(sourceNvngx, Path.Combine(destFolder, "nvngx.dll"), true);

            var proxyName = FindInstalledProxy(targetFolder) ?? "dxgi.dll";
            var proxyPath = Path.Combine(targetFolder, proxyName);
            var backupProxy = Path.Combine(destFolder, "backup", proxyName);
            if (File.Exists(proxyPath) && !File.Exists(backupProxy)) File.Copy(proxyPath, backupProxy, true);
            File.Copy(sourceProxy, proxyPath, true);
            WriteProxyName(targetFolder, proxyName);

            IniEditor.SetValue(iniPath, "Upscalers", "Dx12Upscaler", "dlss");
            IniEditor.SetValue(iniPath, "Libraries", "NvngxPath", Path.Combine(destFolder, "nvngx.dll"));
            IniEditor.SetValue(iniPath, "DLSS", "ForceEnabled", "true");
        }

        private const string ScalerDllName = "helixsr.dll";

        /// <summary>True when the game runs HelixSR through the HelixSR Scaler (HelixSR\\helixsr.dll is present).</summary>
        public static bool IsScalerMode(string targetFolder)
        {
            return !string.IsNullOrWhiteSpace(targetFolder) &&
                   File.Exists(Path.Combine(targetFolder, "HelixSR", ScalerDllName));
        }

        /// <summary>
        /// True only for installs made by older versions of the extension, where HelixSR's DLL was
        /// wired into a regular OptiScaler as its FSR 3.1 library. Scaler games behave like any other
        /// OptiScaler game for the FSR 4 options.
        /// </summary>
        public static bool UsesFfxForwarding(string targetFolder)
        {
            return GetState(targetFolder) == HelixSrState.Enabled && !IsScalerMode(targetFolder);
        }

        private static string FindBuiltHelixDll(string helixSrFolder)
        {
            if (string.IsNullOrWhiteSpace(helixSrFolder) || !Directory.Exists(helixSrFolder)) return null;
            // The newest DLL that carries the built network wins, whatever it is called and whether it sits in the
            // install folder (HelixSR <= 3.0) or in its HelixSR subfolder (3.1+: HelixSR\helixsr.dll). A leftover
            // built DLL from an older release must never shadow the fresh one, otherwise games keep getting the
            // old upscaler.
            return FindBuiltRuntimeDll(helixSrFolder);
        }

        /// <summary>
        /// The HelixSR Scaler does the hosting itself, so the only thing HelixSR contributes to a game is its
        /// upscaler: the DLL with the network built in, as HelixSR\\helixsr.dll. With that file present the
        /// Scaler's "auto" upscaler is HelixSR, so nothing else has to be wired into OptiScaler.ini.
        /// </summary>
        private static void EnableScaler(string helixSrFolder, string targetFolder, string iniPath)
        {
            var built = FindBuiltHelixDll(helixSrFolder);
            if (built == null)
                throw new InvalidOperationException(
                    "HelixSR's network is not built yet. Use Download latest & install in the HelixSR section (its setup builds the network) and try again.");

            SavePreviousStateIfNeeded(targetFolder, iniPath);
            var destFolder = Path.Combine(targetFolder, "HelixSR");
            Directory.CreateDirectory(destFolder);

            // Leftovers of the old FSR 3.1 wiring would only confuse the Scaler.
            foreach (var stale in new[]
            {
                "amd_fidelityfx_dx12.dll", "amd_fidelityfx_upscaler_dx12.dll", "helixsr_weights.bin", "helixsr_kernels.pak",
                "nvngx.dll", "_nvngx.dll", ForwardedUpscalerFileName, ModernForwardModeFileName
            })
                TryDelete(Path.Combine(destFolder, stale));
            try
            {
                var myFsr = Path.Combine(destFolder, "my-fsr");
                if (Directory.Exists(myFsr)) Directory.Delete(myFsr, true);
            }
            catch { }

            File.Copy(built, Path.Combine(destFolder, ScalerDllName), true);
            var builtIni = Path.Combine(Path.GetDirectoryName(built), "helixsr.ini");
            var gameIni = Path.Combine(destFolder, "helixsr.ini");
            if (File.Exists(builtIni) && !File.Exists(gameIni)) File.Copy(builtIni, gameIni);
            var sourceVersionMarker = Path.Combine(helixSrFolder, VersionMarkerFileName);
            if (File.Exists(sourceVersionMarker)) File.Copy(sourceVersionMarker, Path.Combine(destFolder, VersionMarkerFileName), true);

            // Preset K files (built by setup -PresetK) live under HelixSR\k\.
            CopyPresetKFiles(helixSrFolder, destFolder);
            // A game folder from the old swap-based Model E / K code: drop the parked e\ copy, K's loose weights
            // and K's ini sitting where the Scaler's own helixsr.ini belongs. (The fresh Model E was copied above.)
            RepairPresetSwap(destFolder, helixSrFolder);

            // HelixSR Scaler up to 2.2 had a [HelixSR] FrameGeneration switch, and its manual set shipped it "off".
            // Scaler 2.3.0 (HelixSR 3.4.0) dropped the key: HelixSR's own frame generation is picked like any other
            // provider ([FrameGen] FGInput = nvngxfg with FGNvngxReplacement = HelixSR-FG) and is off until then.
            // So only keep an old ini's switch off; never add the obsolete key to a newer ini.
            if (IniEditor.GetValue(iniPath, "HelixSR", "FrameGeneration") != null)
                IniEditor.SetValue(iniPath, "HelixSR", "FrameGeneration", "off");

            // HelixSR's DLSS path (not FSR 4 INT8). "Force FSR 4 INT8 over HelixSR" may override this next.
            IniEditor.SetValue(iniPath, "Upscalers", "Dx12Upscaler", "dlss");
            IniEditor.SetValue(iniPath, "Upscalers", "Dx11Upscaler", "dlss");
            IniEditor.SetValue(iniPath, "Upscalers", "VulkanUpscaler", "dlss");
            if (IniEditor.GetValue(iniPath, "FSR", "Fsr4ForceEnableInt8") != null)
                IniEditor.SetValue(iniPath, "FSR", "Fsr4ForceEnableInt8", Fsr4Int8Toggler.Int8Value(iniPath, false));
            IniEditor.SetValue(iniPath, InjectorSection, Fsr4PriorityKey, "false");

            foreach (var key in new[] { "FfxDx12Path", "FfxDx12SRPath" })
            {
                if (PointsAtFolder(IniEditor.GetValue(iniPath, "Libraries", key), destFolder))
                    IniEditor.SetValue(iniPath, "Libraries", key, "auto");
            }

            // Stable / Nightly / Discord do not look for HelixSR\helixsr.dll themselves: hand it over as the DLSS library.
            // The HelixSR Scaler build is recognised by its [HelixSR] section and left alone. Every path that enables HelixSR
            // (toggle, injection, update) goes through here, so Stable works from all of them.
            if (!IsHelixSrScalerBuild(targetFolder, iniPath))
                ApplyStockOptiScalerHosting(targetFolder, iniPath);
        }

        /// <summary>The HelixSR Scaler build's OptiScaler.ini has a [HelixSR] section (Int8 / WaveSize); stock builds do not.</summary>
        private static bool IsHelixSrScalerBuildIni(string iniPath)
        {
            return IniEditor.GetValue(iniPath, "HelixSR", "Int8") != null || IniEditor.GetValue(iniPath, "HelixSR", "WaveSize") != null;
        }

        /// <summary>
        /// HelixSR's DLL exports NVIDIA's NGX API, so a regular OptiScaler (Stable, Nightly, Discord) can use it as its DLSS library:
        /// [Libraries] NvngxDlssPath points at HelixSR\\helixsr.dll and the DLSS upscaler stays selected. The HelixSR Scaler build
        /// does this by itself and must not be touched.
        /// </summary>
        private static bool IsHelixSrScalerBuild(string targetFolder, string iniPath)
        {
            if (CustomProvider.IsHelixScalerBinary(targetFolder)) return true;
            // A nightly can inherit [HelixSR] keys from an older Scaler ini, so its DLL decides first.
            return !CustomProvider.IsSupported(targetFolder) && IsHelixSrScalerBuildIni(iniPath);
        }

        /// <summary>The value that selects HelixSR: its custom folder name on builds that use one, else dlss.</summary>
        public static string HelixUpscalerValue(string iniPath)
        {
            var dir = Path.GetDirectoryName(iniPath);
            return CustomProvider.Exists(dir, CustomProvider.HelixName) ? CustomProvider.HelixName : "dlss";
        }

        public static void ApplyStockOptiScalerHosting(string targetFolder, string iniPath)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !File.Exists(iniPath)) return;
            var dll = Path.Combine(targetFolder, "HelixSR", ScalerDllName);
            if (!File.Exists(dll)) throw new FileNotFoundException("HelixSR\\helixsr.dll is not in the game folder.", dll);
            // Stock builds do not read [HelixSR] DlssModel: Preset K means pointing them at K's own DLL.
            var kDll = Path.Combine(targetFolder, "HelixSR", "k", ScalerDllName);
            var wantsK = string.Equals(IniEditor.GetValue(iniPath, InjectorSection, DlssModelKey), "K", StringComparison.OrdinalIgnoreCase);
            var chosen = wantsK && File.Exists(kDll) ? kDll : dll;
            if (CustomProvider.IsSupported(targetFolder))
            {
                // Nightly: HelixSR is a complete NGX runtime, so it goes in as a custom DLSS upscaler.
                CustomProvider.Put(targetFolder, CustomProvider.HelixName, "dlss", chosen, ScalerDllName);
                var settings = Path.Combine(Path.GetDirectoryName(chosen), "helixsr.ini");
                if (File.Exists(settings))
                    CustomProvider.Put(targetFolder, CustomProvider.HelixName, "dlss", settings, "helixsr.ini");
                if (PointsAtFolder(IniEditor.GetValue(iniPath, "Libraries", "NvngxDlssPath"), Path.Combine(targetFolder, "HelixSR")))
                    IniEditor.SetValue(iniPath, "Libraries", "NvngxDlssPath", "auto");
                CustomProvider.Select(iniPath, CustomProvider.HelixName);
                return;
            }
            CustomProvider.Remove(targetFolder, CustomProvider.HelixName, iniPath);
            IniEditor.SetValue(iniPath, "Libraries", "NvngxDlssPath", chosen);
            IniEditor.SetValue(iniPath, "DLSS", "Enabled", "true");
        }

        private const string DlssModelKey = "HelixSrDlssModel";

        /// <summary>Copy HelixSR\k (Preset K) from the managed install into the game HelixSR folder when present.</summary>
        public static void CopyPresetKFiles(string helixSrFolder, string destHelixFolder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(helixSrFolder) || string.IsNullOrWhiteSpace(destHelixFolder)) return;
                string srcK = null;
                foreach (var candidate in new[]
                {
                    Path.Combine(helixSrFolder, "HelixSR", "k"),
                    Path.Combine(helixSrFolder, "k")
                })
                {
                    if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "helixsr.dll")))
                    {
                        srcK = candidate;
                        break;
                    }
                }
                if (srcK == null) return;
                var dstK = Path.Combine(destHelixFolder, "k");
                Directory.CreateDirectory(dstK);
                foreach (var file in Directory.GetFiles(srcK))
                {
                    var name = Path.GetFileName(file);
                    File.Copy(file, Path.Combine(dstK, name), true);
                }
            }
            catch { }
        }

        /// <summary>
        /// Model E / Preset K for a game: makes the chosen network the one the HelixSR Scaler runs.
        ///
        /// The Scaler's default runtime is HelixSR\\helixsr.dll. For Model E that is the built default DLL; for Preset K it
        /// is a copy of HelixSR\\k\\helixsr.dll with K's kernels / weights next to it and Model = K in HelixSR\\helixsr.ini.
        /// HelixSR\\k\\ itself is never changed. Unlike the first version of this swap:
        ///   - the Scaler's helixsr.ini is edited (keys added / removed), never replaced by K's ini,
        ///   - Model E is restored from the managed HelixSR install, so no HelixSR\\e\\ copy is needed (an old one is
        ///     used once if present, then removed), and
        ///   - nothing is copied again when the game folder already has the chosen network.
        /// OptiScaler.ini only gets the injector's own marker; the ini keys older versions wrote are removed.
        /// </summary>
        public static void ApplyDlssModel(string targetFolder, string model, string helixSrFolder = null)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return;
            model = string.Equals(model, "K", StringComparison.OrdinalIgnoreCase) ? "K" : "E";

            var helixFolder = Path.Combine(targetFolder, "HelixSR");
            if (!Directory.Exists(helixFolder)) return;

            // The HelixSR Scaler picks the network from OptiScaler.ini [HelixSR] DlssModel = e | k, so no DLL is
            // swapped any more. A game folder an older version already swapped is put back to a plain install first.
            RepairPresetSwap(helixFolder, helixSrFolder);

            if (model == "K")
            {
                var kDll = Path.Combine(helixFolder, "k", "helixsr.dll");
                if (!File.Exists(kDll))
                {
                    CopyPresetKFiles(helixSrFolder, helixFolder);
                    if (!File.Exists(kDll))
                        throw new InvalidOperationException(
                            "Preset K is not built yet (HelixSR\\k\\helixsr.dll missing). Run HelixSR Verify / setup so Preset K is compiled, then try again.");
                }
            }

            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            if (!File.Exists(ini)) return;

            IniEditor.SetValue(ini, "HelixSR", "DlssModel", model.ToLowerInvariant());
            IniEditor.SetValue(ini, InjectorSection, DlssModelKey, model);
            RemoveLegacyModelKeys(ini);
            if (!IsHelixSrScalerBuild(targetFolder, ini) && File.Exists(Path.Combine(helixFolder, ScalerDllName)) &&
                (CustomProvider.Exists(targetFolder, CustomProvider.HelixName) ||
                 PointsAtFolder(IniEditor.GetValue(ini, "Libraries", "NvngxDlssPath"), helixFolder)))
                ApplyStockOptiScalerHosting(targetFolder, ini);
        }

        private static readonly string[] PresetKSideFiles = { "helixsr_modelk_kernels.pak", "helixsr_modelk_weights.bin" };

        private static void ActivatePresetK(string helixFolder, string helixSrFolder)
        {
            var primary = Path.Combine(helixFolder, ScalerDllName);
            var kDir = Path.Combine(helixFolder, "k");
            var kDll = Path.Combine(kDir, "helixsr.dll");
            if (!File.Exists(kDll))
            {
                // Bring Preset K over from the managed install first; only complain when it is not there either.
                CopyPresetKFiles(helixSrFolder, helixFolder);
                if (!File.Exists(kDll))
                    throw new InvalidOperationException(
                        "Preset K is not built yet (HelixSR\\k\\helixsr.dll missing). Run HelixSR Verify / setup so Preset K is compiled, then try again.");
            }

            if (!SameFile(primary, kDll))
            {
                // Keep Model E recoverable even when the managed install has no built DLL to restore it from.
                var eDll = Path.Combine(helixFolder, "e", "helixsr.dll");
                if (File.Exists(primary) && !File.Exists(eDll) && FindBuiltHelixDll(helixSrFolder) == null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(eDll));
                    File.Copy(primary, eDll, true);
                }
                File.Copy(kDll, primary, true);
            }

            // K's kernels and weights are read from the folder of the running DLL.
            foreach (var name in PresetKSideFiles)
            {
                var src = Path.Combine(kDir, name);
                var dst = Path.Combine(helixFolder, name);
                if (!File.Exists(src)) continue;
                if (!File.Exists(dst) || new FileInfo(dst).Length != new FileInfo(src).Length)
                    File.Copy(src, dst, true);
            }

            // The Scaler's own helixsr.ini stays; K's keys are added where they are missing and Model = K is set.
            var topIni = Path.Combine(helixFolder, "helixsr.ini");
            var kIni = Path.Combine(kDir, "helixsr.ini");
            if (!File.Exists(topIni))
            {
                if (File.Exists(kIni)) File.Copy(kIni, topIni, true);
                else File.WriteAllText(topIni, "[Network]" + Environment.NewLine + "Model = K" + Environment.NewLine);
            }
            else
            {
                MergeMissingIniKeys(kIni, topIni);
                IniEditor.SetValue(topIni, "Network", "Model", "K");
            }
        }

        private static void ActivateModelE(string helixFolder, string helixSrFolder)
        {
            var primary = Path.Combine(helixFolder, ScalerDllName);
            var kDll = Path.Combine(helixFolder, "k", "helixsr.dll");
            var primaryIsK = SameFile(primary, kDll);

            // Legacy: Model E parked in e\\ by the first swap. Back it in only when K is what sits at the top.
            RepairPresetSwap(helixFolder, helixSrFolder);

            if (primaryIsK && SameFile(primary, kDll))
                throw new InvalidOperationException(
                    "Model E's runtime is not available (the managed HelixSR install has no built DLL). Use Download latest & install in the HelixSR section, then try again.");

            // Model E reads no K files; drop K's marker from the Scaler's ini.
            var topIni = Path.Combine(helixFolder, "helixsr.ini");
            if (File.Exists(topIni) &&
                string.Equals(IniEditor.GetValue(topIni, "Network", "Model"), "K", StringComparison.OrdinalIgnoreCase))
                IniEditor.RemoveValue(topIni, "Network", "Model");
        }

        /// <summary>Adds the key=value pairs of <paramref name="sourceIni"/> that <paramref name="targetIni"/> does not have yet.</summary>
        private static void MergeMissingIniKeys(string sourceIni, string targetIni)
        {
            try
            {
                if (!File.Exists(sourceIni) || !File.Exists(targetIni)) return;
                var section = string.Empty;
                foreach (var raw in File.ReadAllLines(sourceIni))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }
                    var eq = line.IndexOf('=');
                    if (eq <= 0 || section.Length == 0) continue;
                    var key = line.Substring(0, eq).Trim();
                    var value = line.Substring(eq + 1).Trim();
                    if (IniEditor.GetValue(targetIni, section, key) == null)
                        IniEditor.SetValue(targetIni, section, key, value);
                }
            }
            catch { }
        }

        /// <summary>
        /// Undo what the old swap-based ApplyDlssModel did to a game's HelixSR folder, so it matches a plain
        /// HelixSR Scaler install again: Model E as HelixSR\helixsr.dll, Preset K only under HelixSR\k\, and the
        /// Scaler's own HelixSR\helixsr.ini. Safe to run on every apply; does nothing on a clean folder.
        /// </summary>
        public static bool RepairPresetSwap(string helixFolder, string helixSrFolder = null)
        {
            var changed = false;
            try
            {
                if (string.IsNullOrWhiteSpace(helixFolder) || !Directory.Exists(helixFolder)) return false;

                var primary = Path.Combine(helixFolder, ScalerDllName);
                var kDir = Path.Combine(helixFolder, "k");
                var kDll = Path.Combine(kDir, "helixsr.dll");
                var eDir = Path.Combine(helixFolder, "e");
                var eDll = Path.Combine(eDir, "helixsr.dll");

                var primaryIsK = SameFile(primary, kDll);
                if (File.Exists(eDll))
                {
                    // e\ is the Model E runtime the old swap parked. Put it back only when the top-level DLL is
                    // still the K copy (or gone); a different top-level DLL is a fresh Model E from an update.
                    if (primaryIsK || !File.Exists(primary)) File.Copy(eDll, primary, true);
                    TryDelete(eDll);
                    try { if (Directory.GetFileSystemEntries(eDir).Length == 0) Directory.Delete(eDir, false); } catch { }
                    changed = true;
                }
                else if (primaryIsK)
                {
                    // K sits where Model E belongs and there is no backup: take Model E from the managed install.
                    var built = FindBuiltHelixDll(helixSrFolder);
                    if (built != null && !SameFile(built, kDll))
                    {
                        File.Copy(built, primary, true);
                        changed = true;
                    }
                }

                // K's weights / kernels copied next to the top-level DLL (Preset K reads them from k\).
                foreach (var name in new[] { "helixsr_modelk_kernels.pak", "helixsr_modelk_weights.bin" })
                {
                    var top = Path.Combine(helixFolder, name);
                    if (File.Exists(top) && File.Exists(Path.Combine(kDir, name)))
                    {
                        TryDelete(top);
                        changed = true;
                    }
                }

                // K's ini copied over the Scaler's helixsr.ini. The Scaler rewrites its own file from
                // OptiScaler.ini every time the game starts, so removing the copy is enough.
                var topIni = Path.Combine(helixFolder, "helixsr.ini");
                if (File.Exists(topIni) && SameFile(topIni, Path.Combine(kDir, "helixsr.ini")))
                {
                    TryDelete(topIni);
                    changed = true;
                }
            }
            catch { }
            return changed;
        }

        /// <summary>
        /// Old versions wrote DlssModel / Preset / Model / DlssPath / NvngxPath into OptiScaler.ini. The Scaler uses
        /// [HelixSR] Preset for its frame generation preset (full, ...), and the library keys must stay on
        /// the Scaler's own handling, so remove only what the old code could have written.
        /// </summary>
        private static void RemoveLegacyModelKeys(string ini)
        {
            try
            {
                if (IsModelLetter(IniEditor.GetValue(ini, "HelixSR", "Preset")))
                    IniEditor.RemoveValue(ini, "HelixSR", "Preset");
                if (IsModelLetter(IniEditor.GetValue(ini, "DLSS", "Model")))
                    IniEditor.RemoveValue(ini, "DLSS", "Model");

                var relPrimary = Path.Combine("HelixSR", "helixsr.dll");
                foreach (var key in new[] { "DlssPath", "NvngxPath" })
                {
                    var v = IniEditor.GetValue(ini, "Libraries", key);
                    if (!string.IsNullOrWhiteSpace(v) &&
                        string.Equals(v.Trim().Trim('"').Replace('/', '\\'), relPrimary, StringComparison.OrdinalIgnoreCase))
                        IniEditor.RemoveValue(ini, "Libraries", key);
                }
            }
            catch { }
        }

        private static bool IsModelLetter(string v)
        {
            return string.Equals(v, "E", StringComparison.OrdinalIgnoreCase) || string.Equals(v, "K", StringComparison.OrdinalIgnoreCase);
        }

        private static bool SameFile(string a, string b)
        {
            try
            {
                if (!File.Exists(a) || !File.Exists(b)) return false;
                if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var fa = File.OpenRead(a))
                using (var fb = File.OpenRead(b))
                    return sha.ComputeHash(fa).SequenceEqual(sha.ComputeHash(fb));
            }
            catch { return false; }
        }

        public static string GetDlssModel(string targetFolder)
        {
            return TryGetDlssModel(targetFolder, out var model) ? model : "E";
        }

        /// <summary>
        /// Reads the model already selected for this game. Prefer the injector-owned marker;
        /// fall back to the older [HelixSR] key used by earlier OptiScaler.ini files.
        /// </summary>
        public static bool TryGetDlssModel(string targetFolder, out string model)
        {
            model = null;
            if (string.IsNullOrWhiteSpace(targetFolder)) return false;

            try
            {
                var ini = Path.Combine(targetFolder, IniFileName);
                if (!File.Exists(ini)) return false;

                var value = IniEditor.GetValue(ini, InjectorSection, DlssModelKey);
                if (!TryNormalizeDlssModel(value, out model))
                {
                    value = IniEditor.GetValue(ini, "HelixSR", "DlssModel");
                    if (!TryNormalizeDlssModel(value, out model)) return false;
                }

                return true;
            }
            catch
            {
                model = null;
                return false;
            }
        }

        private static bool TryNormalizeDlssModel(string value, out string model)
        {
            if (string.Equals(value?.Trim(), "K", StringComparison.OrdinalIgnoreCase))
            {
                model = "K";
                return true;
            }
            if (string.Equals(value?.Trim(), "E", StringComparison.OrdinalIgnoreCase))
            {
                model = "E";
                return true;
            }
            model = null;
            return false;
        }

        private const string Fsr4PriorityKey = "HelixSrFsr4Int8Priority";


        private static bool IsMarked(string iniPath, string section, string key)
        {
            return string.Equals(IniEditor.GetValue(iniPath, section, key), "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// <summary>
        /// True when "Force FSR 4 INT8 over HelixSR" was explicitly enabled by the extension toggle.
        /// Only the injector marker counts — FSR 4 mode selection (HLX FSR 4, 4.0.2d, etc.) also sets
        /// ffx/fsr31 upscaler keys and must not be treated as this toggle.
        /// </summary>
        public static bool GetFsr4Int8Priority(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !IsScalerMode(targetFolder)) return false;
            var iniPath = Path.Combine(targetFolder, IniFileName);
            if (!File.Exists(iniPath)) return false;
            return IsMarked(iniPath, InjectorSection, Fsr4PriorityKey);
        }

        /// <summary>
        /// True for a HelixSR Scaler game whose "Force FSR 4 INT8 over HelixSR" option is off. Any FSR 4 mode
        /// (Cyboman, 4.1, 4.0.2d, ...) may still copy its DLL, but must leave the upscaler keys on dlss.
        /// </summary>
        public static bool ShouldKeepHelixDlss(string iniPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(iniPath) || !File.Exists(iniPath)) return false;
                var dir = Path.GetDirectoryName(iniPath);
                return IsScalerMode(dir) && !IsMarked(iniPath, InjectorSection, Fsr4PriorityKey);
            }
            catch { return false; }
        }

        private static bool IsInt8UpscalerValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            return string.Equals(value, "ffx", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "ffx_12", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "fsr31", StringComparison.OrdinalIgnoreCase)
                || string.Equals(value, "fsr31_12", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// "Force FSR 4 INT8 over HelixSR" for games on the HelixSR Scaler build. With helixsr.dll present the
        /// Scaler's "auto" upscaler is HelixSR, so an explicit FSR 4 INT8 selection takes priority over it.
        /// It writes the same shared INT8 settings every other INT8 mode uses. A game whose FSR 4 mode owns its
        /// own DLL (FSR 4.1 / lossy 4.1, FSR 4.1.1b, Cyboman, custom DLLs) is left completely alone: neither its
        /// ini values nor its DLL are touched. Turning the option off only reverts what this option itself wrote.
        /// </summary>
        /// <param name="otherFsr4ModeOwnsDll">True when the game's saved FSR 4 mode is anything other than Off / FSR 4.0.2d.</param>
        public static void ApplyFsr4Int8Priority(string targetFolder, string iniPath, bool enabled, string int8DllFolder, List<string> warnings, bool otherFsr4ModeOwnsDll = false)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || string.IsNullOrWhiteSpace(iniPath) || !File.Exists(iniPath)) return;

            // Only the HelixSR Scaler build (helixsr.dll) uses this toggle. Other OptiScaler
            // builds and older HelixSR layouts (NGX / FFX) must not have their upscalers rewritten.
            if (!IsScalerMode(targetFolder)) return;

            var ownedByOther = otherFsr4ModeOwnsDll
                || IsMarked(iniPath, InjectorSection, "Fsr4Xyz")
                || IsMarked(iniPath, InjectorSection, "Fsr4ShaderPerformanceOverride");

            var state = Fsr4Int8Toggler.GetModelState(targetFolder);
            if (state == Fsr4ModelState.Fsr41Forced || state == Fsr4ModelState.Fsr41LossyForced)
                ownedByOther = true;

            if (enabled)
            {
                // Always set the three upscaler keys to the FSR 4 INT8 path so this toggle
                // prioritizes INT8 over HelixSR. Only skip the optional custom DLL copy when
                // another mode already owns the DLL.
                // Marker first: Apply() consults it (ShouldKeepHelixDlss) before writing the upscaler keys.
                IniEditor.SetValue(iniPath, InjectorSection, Fsr4PriorityKey, "true");
                Fsr4Int8Toggler.Apply(iniPath, true);
                if (!ownedByOther && !string.IsNullOrWhiteSpace(int8DllFolder))
                    Fsr4Int8Toggler.ApplyCustomDll(int8DllFolder, targetFolder, null, warnings ?? new List<string>());
            }
            else
            {
                // Toggle OFF = always put HelixSR Scaler back on its DLSS path
                // (Dx11/Dx12/Vulkan → dlss). Only these keys; no full FSR 4 disable.
                RestoreHelixSrUpscalers(iniPath);
                IniEditor.SetValue(iniPath, InjectorSection, Fsr4PriorityKey, "false");
            }
        }

        /// <summary>
        /// HelixSR Scaler path when "Force FSR 4 INT8 over HelixSR" is off: set the three
        /// upscaler keys to dlss so HelixSR's DLSS backend is selected (matches a working
        /// HelixSR-only OptiScaler.ini). Does not run a full FSR 4 disable — only these keys.
        /// </summary>
        private static void RestoreHelixSrUpscalers(string iniPath)
        {
            // Explicit dlss (not only "auto") so HelixSR's DLSS path is selected on both old and new OptiScaler builds.
            IniEditor.SetValue(iniPath, "Upscalers", "Dx11Upscaler", HelixUpscalerValue(iniPath));
            IniEditor.SetValue(iniPath, "Upscalers", "Dx12Upscaler", HelixUpscalerValue(iniPath));
            IniEditor.SetValue(iniPath, "Upscalers", "VulkanUpscaler", HelixUpscalerValue(iniPath));
            if (IniEditor.GetValue(iniPath, "FSR", "Fsr4ForceEnableInt8") != null)
                IniEditor.SetValue(iniPath, "FSR", "Fsr4ForceEnableInt8", Fsr4Int8Toggler.Int8Value(iniPath, false));
        }

        /// <param name="restoreProxy">
        /// When true (channel switch / toggle off HelixSR while keeping OptiScaler), restore the pre-HelixSR
        /// proxy from HelixSR\backup. When false (full Remove OptiScaler), do not put that proxy back — it is
        /// usually a previous OptiScaler build, not the game's original file.
        /// </param>
        public static void Disable(string targetFolder, string iniPath, bool restoreProxy = true)
        {
            var statePath = Path.Combine(targetFolder, StateFileName);
            PreviousState state = null;
            if (File.Exists(statePath))
            {
                state = ReadState(statePath);
                Restore(iniPath, "Upscalers", "Dx12Upscaler", state.Dx12Upscaler);
                Restore(iniPath, "Libraries", "FfxDx12Path", state.FfxDx12Path);
                Restore(iniPath, "Libraries", "FfxDx12SRPath", state.FfxDx12SRPath);
                Restore(iniPath, "Libraries", "NvngxPath", state.NvngxPath);
                Restore(iniPath, "DLSS", "ForceEnabled", state.DlssForceEnabled);
                File.Delete(statePath);
            }

            var folder = Path.Combine(targetFolder, "HelixSR");
            // Undo the Stable / Nightly DLSS library hook (ApplyStockOptiScalerHosting).
            if (File.Exists(iniPath) && PointsAtFolder(IniEditor.GetValue(iniPath, "Libraries", "NvngxDlssPath"), folder))
                IniEditor.SetValue(iniPath, "Libraries", "NvngxDlssPath", "auto");
            CustomProvider.Remove(targetFolder, CustomProvider.HelixName, iniPath);
            var proxyName = ReadProxyName(targetFolder);
            if (restoreProxy && !string.IsNullOrWhiteSpace(proxyName))
            {
                var backup = Path.Combine(folder, "backup", proxyName);
                var proxy = Path.Combine(targetFolder, proxyName);
                // Only restore a non-OptiScaler backup (game original / DXVK). Never put an old OptiScaler build back.
                if (File.Exists(backup) && !DllIdentity.IsOptiScaler(backup))
                    File.Copy(backup, proxy, true);
            }
            DeleteProxyName(targetFolder);
            if (Directory.Exists(folder))
            {
                try { Directory.Delete(folder, true); } catch { }
            }
        }

        private static void SavePreviousStateIfNeeded(string targetFolder, string iniPath)
        {
            var path = Path.Combine(targetFolder, StateFileName);
            if (File.Exists(path)) return;
            var state = new PreviousState
            {
                Dx12Upscaler = IniEditor.GetValue(iniPath, "Upscalers", "Dx12Upscaler"),
                FfxDx12Path = IniEditor.GetValue(iniPath, "Libraries", "FfxDx12Path"),
                FfxDx12SRPath = IniEditor.GetValue(iniPath, "Libraries", "FfxDx12SRPath"),
                NvngxPath = IniEditor.GetValue(iniPath, "Libraries", "NvngxPath"),
                DlssForceEnabled = IniEditor.GetValue(iniPath, "DLSS", "ForceEnabled")
            };
            File.WriteAllLines(path, new[] { Encode(state.Dx12Upscaler), Encode(state.FfxDx12Path), Encode(state.FfxDx12SRPath), Encode(state.NvngxPath), Encode(state.DlssForceEnabled) });
        }

        private static PreviousState ReadState(string path)
        {
            var lines = File.ReadAllLines(path);
            return new PreviousState
            {
                Dx12Upscaler = lines.Length > 0 ? Decode(lines[0]) : null,
                FfxDx12Path = lines.Length > 1 ? Decode(lines[1]) : null,
                FfxDx12SRPath = lines.Length > 2 ? Decode(lines[2]) : null,
                NvngxPath = lines.Length > 3 ? Decode(lines[3]) : null,
                DlssForceEnabled = lines.Length > 4 ? Decode(lines[4]) : null
            };
        }

        private static string FindModernHelixProxy(string helixSrFolder)
        {
            try
            {
                var preferred = new[]
                {
                    Path.Combine(helixSrFolder, "manual-install", "dxgi.dll"),
                    Path.Combine(helixSrFolder, "optiscaler", "dxgi.dll"),
                    Path.Combine(helixSrFolder, "optiscaler", "OptiScaler.dll")
                };
                var direct = preferred.FirstOrDefault(File.Exists);
                if (!string.IsNullOrWhiteSpace(direct)) return direct;

                var optiDir = Path.Combine(helixSrFolder, "optiscaler");
                if (Directory.Exists(optiDir))
                {
                    return Directory.EnumerateFiles(optiDir, "*.dll", SearchOption.AllDirectories)
                        .FirstOrDefault(f =>
                            string.Equals(Path.GetFileName(f), "OptiScaler.dll", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(Path.GetFileName(f), "dxgi.dll", StringComparison.OrdinalIgnoreCase));
                }
            }
            catch { }
            return null;
        }

        private static string FindInstalledProxy(string targetFolder)
        {
            try
            {
                var manifest = Path.Combine(targetFolder, ManifestFileName);
                if (File.Exists(manifest))
                {
                    var files = Serialization.FromJson<List<string>>(File.ReadAllText(manifest)) ?? new List<string>();
                    var proxy = files.FirstOrDefault(f => IsProxyName(f) && File.Exists(Path.Combine(targetFolder, f)));
                    if (!string.IsNullOrWhiteSpace(proxy)) return proxy;
                }
            }
            catch { }
            string[] names = { "dxgi.dll", "winmm.dll", "version.dll", "dbghelp.dll", "dinput8.dll", "wininet.dll", "d3d12.dll" };
            return names.FirstOrDefault(n => File.Exists(Path.Combine(targetFolder, n)));
        }

        private static bool IsProxyName(string file)
        {
            var n = Path.GetFileName(file ?? string.Empty);
            return string.Equals(n, "dxgi.dll", StringComparison.OrdinalIgnoreCase) || string.Equals(n, "winmm.dll", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(n, "version.dll", StringComparison.OrdinalIgnoreCase) || string.Equals(n, "dbghelp.dll", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(n, "dinput8.dll", StringComparison.OrdinalIgnoreCase) || string.Equals(n, "wininet.dll", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(n, "d3d12.dll", StringComparison.OrdinalIgnoreCase);
        }

        private static string ProxyMarker(string targetFolder) => Path.Combine(targetFolder, ".optiscaler_helixsr.proxy");
        private static void WriteProxyName(string targetFolder, string name) { File.WriteAllText(ProxyMarker(targetFolder), name ?? string.Empty); }
        private static string ReadProxyName(string targetFolder) { try { var p = ProxyMarker(targetFolder); return File.Exists(p) ? File.ReadAllText(p).Trim() : null; } catch { return null; } }
        private static void DeleteProxyName(string targetFolder) { try { var p = ProxyMarker(targetFolder); if (File.Exists(p)) File.Delete(p); } catch { } }
        private static void Restore(string iniPath, string section, string key, string value) { if (value == null) IniEditor.RemoveValue(iniPath, section, key); else IniEditor.SetValue(iniPath, section, key, value); }
        private static void CopyBest(string preferred, string fallback, string destination) { var source = File.Exists(preferred) ? preferred : fallback; File.Copy(source, destination, true); }
        private static void CopyRequired(string sourceFolder, string destinationFolder, string fileName) { var source = Path.Combine(sourceFolder, fileName); if (!File.Exists(source)) throw new FileNotFoundException(fileName + " is missing. Run helixsr-setup.bat first.", source); File.Copy(source, Path.Combine(destinationFolder, fileName), true); }
        private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

        private static int CopyFsrPayloadToMyFsr(string sourceFolder, string myFsrFolder)
        {
            var names = new[]
            {
                "amd_fidelityfx_upscaler_dx12.dll",
                "amd_fidelityfx_dx12.dll",
                "amd_fidelityfx_loader_dx12.dll"
            };

            foreach (var name in names)
                TryDelete(Path.Combine(myFsrFolder, name));

            var copied = 0;
            foreach (var name in names)
            {
                string source = null;
                try
                {
                    source = OptiScalerLayout.FindSourceFile(sourceFolder, name);
                    if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
                        source = Directory.EnumerateFiles(sourceFolder, name, SearchOption.AllDirectories).FirstOrDefault();
                }
                catch { source = null; }

                if (!string.IsNullOrWhiteSpace(source) && File.Exists(source))
                {
                    File.Copy(source, Path.Combine(myFsrFolder, name), true);
                    copied++;
                }
            }
            return copied;
        }

        private static string FindFsr4UpscalerDll(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return null;
            var direct = OptiScalerLayout.FindSourceFile(root, "amd_fidelityfx_upscaler_dx12.dll");
            if (!string.IsNullOrWhiteSpace(direct) && File.Exists(direct)) return direct;
            try
            {
                return Directory.EnumerateFiles(root, "amd_fidelityfx_upscaler_dx12.dll", SearchOption.AllDirectories).FirstOrDefault();
            }
            catch { return null; }
        }
        private static bool TryParseMajorMinor(string tag, out int major, out int minor)
        {
            major = 0;
            minor = 0;
            if (string.IsNullOrWhiteSpace(tag)) return false;
            var value = tag.Trim();
            if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = value.Substring(1);
            var parts = value.Split('.');
            return parts.Length >= 2 && int.TryParse(parts[0], out major) && int.TryParse(parts[1], out minor);
        }

        public static bool SupportsMyFsrFolder(string targetFolder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(targetFolder)) return false;
                var helixFolder = Path.Combine(targetFolder, "HelixSR");
                return IsModernFsrLayout(helixFolder);
            }
            catch { return false; }
        }

        private static bool IsModernFsrLayout(string helixFolder)
        {
            try
            {
                if (Directory.Exists(Path.Combine(helixFolder, "my-fsr"))) return true;
                var marker = Path.Combine(helixFolder, VersionMarkerFileName);
                if (!File.Exists(marker)) return false;
                var text = File.ReadAllText(marker).Trim();
                if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase)) text = text.Substring(1);
                Version v;
                return Version.TryParse(text, out v) && (v.Major > 1 || (v.Major == 1 && v.Minor >= 7));
            }
            catch { return false; }
        }

        private static bool PointsAtFolder(string value, string folder)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            try { var path = Path.GetFullPath(value.Trim().Trim('"')); var baseFolder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar; return path.StartsWith(baseFolder, StringComparison.OrdinalIgnoreCase); }
            catch { return value.IndexOf("\\HelixSR\\", StringComparison.OrdinalIgnoreCase) >= 0 || value.IndexOf("/HelixSR/", StringComparison.OrdinalIgnoreCase) >= 0; }
        }
        private static string Encode(string value) { return value == null ? "-" : Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }
        private static string Decode(string value) { if (value == "-") return null; return Encoding.UTF8.GetString(Convert.FromBase64String(value ?? string.Empty)); }
        private sealed class PreviousState
        {
            public string Dx12Upscaler { get; set; }
            public string FfxDx12Path { get; set; }
            public string FfxDx12SRPath { get; set; }
            public string NvngxPath { get; set; }
            public string DlssForceEnabled { get; set; }
        }
    }
}
