using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace OptiScalerInjector.Services
{
    public class InjectionResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public List<string> CopiedFiles { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
        public List<string> PendingFiles { get; set; } = new List<string>();
    }

    /// <summary>
    /// Copies OptiScaler's release files into a game's executable folder, and can
    /// cleanly remove them again using a small manifest dropped alongside the game.
    /// </summary>
    public static class FileInjector
    {
        // Supporting files copied verbatim from the OptiScaler release folder.
        // Matches the file set from a typical OptiScaler_x.x.x-preN 7z release.
        private static readonly string[] CoreFiles =
        {
            "amd_fidelityfx_dx12.dll",
            "amd_fidelityfx_framegeneration_dx12.dll",
            "amd_fidelityfx_upscaler_dx12.dll",
            "amd_fidelityfx_vk.dll",
            "dlssg_to_fsr3_amd_is_better.dll",
            "libxell.dll",
            "libxess.dll",
            "libxess_dx11.dll",
            "libxess_fg.dll",
            "OptiScaler.ini",
            "ReShade.ini",
            "ReShade64.dll",
            "ReShadePreset.ini"
        };

        private const string ManifestFileName = "optiscaler_injector.manifest.json";
        private const string OptiScalerIniFileName = "OptiScaler.ini";
        private const string FakenvapiIniFileName = "fakenvapi.ini";

        // fakenvapi's release ships the DLL as "fakenvapi.dll". It has to be renamed to
        // "nvapi64.dll" in the target folder so the game's real nvapi64.dll lookup picks
        // it up instead — the same proxy-DLL rename pattern OptiScaler itself uses when
        // OptiScaler.dll gets copied in as dxgi.dll/winmm.dll/etc.
        private const string FakenvapiDllFileName = "fakenvapi.dll";
        private const string NvApiDllFileName = "nvapi64.dll";

        // Default fakenvapi.ini content (mirrors the upstream default) used when
        // force-disabling Reflex but no fakenvapi.ini was shipped in the source folder.
        private const string DefaultFakenvapiIni =
            "[fakenvapi]\r\n" +
            "enable_logs = 0\r\n" +
            "enable_trace_logs = 0\r\n" +
            "\r\n" +
            "; useful in native fsg fg games\r\n" +
            "force_latencyflex = 0\r\n" +
            "\r\n" +
            "; controls how latencyflex works\r\n" +
            "; 0 = conservative\r\n" +
            "; 1 = aggressive, will improve latency but in some cases will lower fps more than expected\r\n" +
            "; 2 = use reflex frame ids, some games are not compatible (i.e. cyberpunk) and will fallback to aggressive\r\n" +
            "latencyflex_mode = 0\r\n" +
            "\r\n" +
            "; 0 - follow in-game setting, 1 - force disable, 2 - force enable\r\n" +
            "force_reflex = 1\r\n";

        /// <summary>
        /// Copies all supporting files, plus renames OptiScaler.dll to the chosen
        /// proxy DLL name (dxgi.dll, winmm.dll, etc.) so the game loads it.
        /// </summary>
        // Matches ReshadeToggler's convention for a disabled ReShade DLL.
        private const string ReshadeDisabledSuffix = ".disabled";
        private static readonly string[] ProxyNames =
        {
            "dxgi.dll", "winmm.dll", "version.dll", "dbghelp.dll", "wininet.dll", "winhttp.dll", "d3d12.dll"
        };

        // Only trust the manifest together with file identity (or the HelixSR proxy
        // marker and its Opti backup). A stale manifest alone does not own a DLL.
        internal static string FindTrackedProxy(string folder)
        {
            try
            {
                var manifest = Path.Combine(folder, ManifestFileName);
                if (!File.Exists(manifest)) return null;
                var files = Playnite.SDK.Data.Serialization.FromJson<List<string>>(File.ReadAllText(manifest)) ?? new List<string>();
                foreach (var name in ProxyNames)
                {
                    if (!files.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase))) continue;
                    var path = Path.Combine(folder, name);
                    if (!File.Exists(path) || DllIdentity.IsDxvkModule(path)) continue;
                    if (DllIdentity.IsOptiScaler(path)) return name;
                    var marker = Path.Combine(folder, ".optiscaler_helixsr.proxy");
                    var backup = Path.Combine(folder, "HelixSR", "backup", name);
                    if (File.Exists(marker) && string.Equals(File.ReadAllText(marker).Trim(), name, StringComparison.OrdinalIgnoreCase)
                        && File.Exists(backup) && DllIdentity.IsOptiScaler(backup)) return name;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Changes the loader DLL name in-place for an installed game. The active proxy is copied
        /// to the new name, the previous game's original file is restored, and the manifest and
        /// HelixSR marker are updated so a later removal still restores the right files.
        /// </summary>
        public static InjectionResult ChangeProxy(string targetFolder, string newProxyDllName)
        {
            var result = new InjectionResult();
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
                return new InjectionResult { Success = false, Message = "The game's injection folder could not be found." };

            var requested = ProxyNames.FirstOrDefault(n =>
                string.Equals(n, newProxyDllName, StringComparison.OrdinalIgnoreCase));
            if (requested == null)
                return new InjectionResult { Success = false, Message = "That proxy DLL name is not supported." };

            var oldProxy = FindTrackedProxy(targetFolder);
            if (string.IsNullOrWhiteSpace(oldProxy))
                return new InjectionResult
                {
                    Success = false,
                    Message = "The installed proxy could not be verified. Remove OptiScaler and inject it again before changing the proxy DLL."
                };

            if (string.Equals(oldProxy, requested, StringComparison.OrdinalIgnoreCase))
                return new InjectionResult { Success = true, Message = "That proxy DLL is already in use." };

            var proxyProblem = ValidateWinmmTarget(targetFolder, requested);
            if (proxyProblem != null)
                return new InjectionResult { Success = false, Message = proxyProblem };

            var oldPath = Path.Combine(targetFolder, oldProxy);
            var newPath = Path.Combine(targetFolder, requested);
            if (!File.Exists(oldPath))
                return new InjectionResult { Success = false, Message = $"The current proxy '{oldProxy}' is missing." };

            var helixMarker = Path.Combine(targetFolder, ".optiscaler_helixsr.proxy");
            var helixBackupDir = Path.Combine(targetFolder, "HelixSR", "backup");
            var oldHelixBackup = Path.Combine(helixBackupDir, oldProxy);
            var markerProxy = string.Empty;
            try { if (File.Exists(helixMarker)) markerProxy = File.ReadAllText(helixMarker).Trim(); } catch { }
            var helixProxy = string.Equals(markerProxy, oldProxy, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(oldHelixBackup) && DllIdentity.IsOptiScaler(oldHelixBackup);
            if (!DllIdentity.IsOptiScaler(oldPath) && !helixProxy)
                return new InjectionResult { Success = false, Message = $"'{oldProxy}' is not a verified OptiScaler proxy. No files were changed." };

            if (File.Exists(newPath))
            {
                if (DllIdentity.IsDxvkModule(newPath))
                    return new InjectionResult { Success = false, Message = $"'{requested}' is a DXVK DLL and will not be overwritten. Choose another proxy name." };
                if (ReshadeToggler.IsReshadeBinary(newPath))
                    return new InjectionResult { Success = false, Message = $"'{requested}' is a ReShade DLL and will not be overwritten. Choose another proxy name." };
                if (DllIdentity.IsOptiScaler(newPath))
                    return new InjectionResult { Success = false, Message = $"An untracked OptiScaler DLL already exists as '{requested}'. Remove the duplicate before changing the proxy." };
            }

            var manifestPath = Path.Combine(targetFolder, ManifestFileName);
            List<string> manifest;
            string originalManifest;
            try
            {
                originalManifest = File.ReadAllText(manifestPath);
                manifest = Playnite.SDK.Data.Serialization.FromJson<List<string>>(originalManifest) ?? new List<string>();
            }
            catch (Exception ex)
            {
                return new InjectionResult { Success = false, Message = "Could not read the injection manifest: " + ex.Message };
            }

            var backupDir = Path.Combine(targetFolder, BackupFolderName);
            var backupIndexPath = Path.Combine(backupDir, BackupIndexFileName);
            var newOriginalBackup = Path.Combine(backupDir, requested);
            var newHadBackup = File.Exists(newOriginalBackup);
            var newHadDestination = File.Exists(newPath);
            var tempPath = Path.Combine(targetFolder, ".optiscaler_proxy_switch_" + Guid.NewGuid().ToString("N") + ".tmp");
            var newHelixBackup = Path.Combine(helixBackupDir, requested);
            var newHelixBackupExisted = File.Exists(newHelixBackup);
            var helixBackupTempPath = Path.Combine(helixBackupDir, ".proxy_switch_" + Guid.NewGuid().ToString("N") + ".tmp");

            try
            {
                // Keep a destination game's original DLL for full removal later.
                if (newHadDestination)
                    SnapshotOriginalProxy(targetFolder, requested, newPath);

                // Stage the active loader before restoring/removing the old proxy.
                File.Copy(oldPath, tempPath, true);
                if (helixProxy)
                {
                    Directory.CreateDirectory(helixBackupDir);
                    if (newHelixBackupExisted)
                        File.Copy(newHelixBackup, helixBackupTempPath, true);
                    File.Copy(oldHelixBackup, newHelixBackup, true);
                }
                File.Copy(tempPath, newPath, true);

                var oldOriginal = Path.Combine(backupDir, oldProxy);
                if (File.Exists(oldOriginal))
                    File.Copy(oldOriginal, oldPath, true);
                else
                    File.Delete(oldPath);

                if (helixProxy)
                    File.WriteAllText(helixMarker, requested);

                manifest.RemoveAll(x => string.Equals(x, oldProxy, StringComparison.OrdinalIgnoreCase));
                if (!manifest.Any(x => string.Equals(x, requested, StringComparison.OrdinalIgnoreCase)))
                    manifest.Add(requested);
                WriteManifest(targetFolder, manifest);

                result.Success = true;
                result.Message = $"Proxy changed from {oldProxy} to {requested}. The game folder has been updated without reinjecting.";
            }
            catch (Exception ex)
            {
                // Roll back both names if any step failed; retain the new original snapshot for safety.
                try
                {
                    if (File.Exists(tempPath)) File.Copy(tempPath, oldPath, true);
                    if (newHadDestination && File.Exists(newOriginalBackup)) File.Copy(newOriginalBackup, newPath, true);
                    else if (!newHadDestination && File.Exists(newPath)) File.Delete(newPath);
                    if (helixProxy) File.WriteAllText(helixMarker, oldProxy);
                    if (newHelixBackupExisted && File.Exists(helixBackupTempPath))
                        File.Copy(helixBackupTempPath, newHelixBackup, true);
                    else if (!newHelixBackupExisted && File.Exists(newHelixBackup))
                        File.Delete(newHelixBackup);
                    File.WriteAllText(manifestPath, originalManifest);
                }
                catch { }
                result.Success = false;
                result.Message = "Could not change the proxy DLL. The previous proxy was restored where possible: " + ex.Message;
            }
            finally
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                try { if (File.Exists(helixBackupTempPath)) File.Delete(helixBackupTempPath); } catch { }
            }

            return result;
        }

        /// <summary>Loads ReShade through OptiScaler and lists an added DLL in the manifest, so Remove deletes it.</summary>
        public static void EnsureReshadeLoaded(string targetFolder)
        {
            var added = ReshadeToggler.EnsureLoaded(targetFolder);
            var manifestPath = Path.Combine(targetFolder, ManifestFileName);
            if (added == null || !File.Exists(manifestPath)) return;
            var manifest = Playnite.SDK.Data.Serialization.FromJson<List<string>>(File.ReadAllText(manifestPath)) ?? new List<string>();
            if (manifest.Contains(added)) return;
            manifest.Add(added);
            WriteManifest(targetFolder, manifest);
        }

        private static void SnapshotOriginalProxy(string targetFolder, string proxyName, string proxyPath)
        {
            var backupDir = Path.Combine(targetFolder, BackupFolderName);
            Directory.CreateDirectory(backupDir);
            var indexPath = Path.Combine(backupDir, BackupIndexFileName);
            var backedUp = new List<string>();
            if (File.Exists(indexPath))
                backedUp = Playnite.SDK.Data.Serialization.FromJson<List<string>>(File.ReadAllText(indexPath)) ?? new List<string>();

            var backupPath = Path.Combine(backupDir, proxyName);
            if (!File.Exists(backupPath))
                File.Copy(proxyPath, backupPath, false);
            if (!backedUp.Any(x => string.Equals(x, proxyName, StringComparison.OrdinalIgnoreCase)))
                backedUp.Add(proxyName);
            File.WriteAllText(indexPath, Playnite.SDK.Data.Serialization.ToJson(backedUp));
        }

        internal static string ValidateWinmmTarget(string folder, string proxy)
        {
            if (!string.Equals(proxy, "winmm.dll", StringComparison.OrdinalIgnoreCase)) return null;
            var path = Path.Combine(folder, "winmm.dll");
            if (!File.Exists(path) || DllIdentity.IsOptiScaler(path) ||
                string.Equals(FindTrackedProxy(folder), "winmm.dll", StringComparison.OrdinalIgnoreCase)) return null;
            return "winmm.dll already exists and is not a verified OptiScaler proxy. It was not overwritten. Choose another proxy DLL for this game.";
        }

        public static InjectionResult Inject(
            string sourceFolder,
            string targetFolder,
            string proxyDllName,
            bool enableFakeNvapi = false,
            bool forceDisableReflex = false,
            bool enableReshadeByDefault = true,
            bool forceFsr41ByDefault = false,
            bool forceFsr4Int8ByDefault = false,
            string defaultUpscaler = "auto",
            bool overrideSharpnessByDefault = false,
            double sharpnessValue = 0.3,
            string fsr4Int8DllFolder = null,
            bool disableSplashByDefault = false,
            string menuShortcutKey = "auto",
            string fpsShortcutKey = "auto",
            string fgShortcutKey = "auto",
            bool enableFrameGenByDefault = false,
            string fgInput = "auto",
            string fgOutput = "auto",
            string fgNvngxReplacement = "auto",
            bool enableHelixSr = false,
            string helixSrFolder = null,
            bool forceFsr4Int8OverHelixSr = false)
        {
            var result = new InjectionResult();

            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
            {
                result.Success = false;
                result.Message = $"Source folder not found: {sourceFolder}";
                return result;
            }

            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                result.Success = false;
                result.Message = $"Target folder not found: {targetFolder}";
                return result;
            }

            // Never inject into .optiscaler_backup (or nested backup) — that is snapshot storage only.
            if (UpscalerDetector.IsInjectorInternalPath(targetFolder))
            {
                result.Success = false;
                result.Message =
                    "Refusing to inject into an OptiScaler backup/internal folder:\n" + targetFolder +
                    "\n\nRemove nested optiscaler_backup folders under the game and inject again.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(proxyDllName))
            {
                proxyDllName = "dxgi.dll";
            }

            var winmmProblem = ValidateWinmmTarget(targetFolder, proxyDllName);
            if (winmmProblem != null)
            {
                result.Success = false;
                result.Message = winmmProblem;
                return result;
            }

            // A reinjection/update refreshes binaries only. Existing per-game configuration
            // belongs to the user and must never be reset to extension defaults.
            var targetIniExisted = File.Exists(Path.Combine(targetFolder, OptiScalerIniFileName));
            var copiedFiles = new List<string>();

            try
            {
                // Remember what was in the game folder before the first injection so Remove can restore it.
                EnsureOriginalSnapshot(targetFolder);

                var v10Layout = OptiScalerLayout.UsesV10PayloadFolder(sourceFolder);
                if (v10Layout)
                {
                    var srcPayload = Path.Combine(sourceFolder, "OptiScaler");
                    var dstPayload = Path.Combine(targetFolder, "OptiScaler");
                    CopyPayloadDirectory(srcPayload, dstPayload, targetFolder, copiedFiles);
                }

                foreach (var fileName in CoreFiles)
                {
                    if (v10Layout && !fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var src = OptiScalerLayout.FindSourceFile(sourceFolder, fileName);
                    if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
                    {
                        continue; // some releases omit a couple of these; skip gracefully
                    }

                    var dest = OptiScalerLayout.UsesV10PayloadFolder(sourceFolder) && !fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                        ? Path.Combine(targetFolder, "OptiScaler", fileName)
                        : Path.Combine(targetFolder, fileName);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    // Preserve user configuration on reinjection/update. New installs still
                    // receive the shipped defaults, but existing INI files are never replaced.
                    if (fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && File.Exists(dest))
                    {
                        continue;
                    }
                    File.Copy(src, dest, overwrite: true);
                    copiedFiles.Add(OptiScalerLayout.UsesV10PayloadFolder(sourceFolder) && !fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ? Path.Combine("OptiScaler", fileName) : fileName);
                }

                // OptiScaler's core DLL gets copied under whatever name the game will
                // actually try to load at startup (dxgi.dll is the common default).
                var optiScalerCore = OptiScalerLayout.FindSourceFile(sourceFolder, "OptiScaler.dll");
                var migratedReshade = false;
                if (File.Exists(optiScalerCore))
                {
                    var proxyDest = Path.Combine(targetFolder, proxyDllName);

                    // DXVK needs dxgi.dll / d3d11.dll / d3d9.dll under exactly those names. If DXVK already sits on the
                    // proxy name, installing OptiScaler there would silently switch DXVK off, so OptiScaler goes under
                    // a name nothing else uses (the snapshot above and the manifest still track it for removal).
                    // Skip when the existing file is already OptiScaler (reinject / update) — OptiScaler
                    // binaries can embed the string "DXVK" and must not be treated as DXVK.
                    if (File.Exists(proxyDest) && DllIdentity.IsDxvkModule(proxyDest) && !DllIdentity.IsOptiScaler(proxyDest))
                    {
                        var fallback = new[] { "winmm.dll", "version.dll", "wininet.dll", "winhttp.dll", "dbghelp.dll" }
                            .FirstOrDefault(n =>
                            {
                                var p = Path.Combine(targetFolder, n);
                                return !File.Exists(p) || DllIdentity.IsOptiScaler(p);
                            });
                        if (fallback == null)
                            throw new InvalidOperationException(
                                proxyDllName + " is DXVK in this game and every alternative proxy name is taken. Pick a free proxy DLL for this game.");

                        result.Warnings.Add($"{proxyDllName} is DXVK in this game, so OptiScaler was installed as {fallback} instead.");
                        proxyDllName = fallback;
                        proxyDest = Path.Combine(targetFolder, proxyDllName);
                    }

                    // The game already uses this proxy name for ReShade (e.g. installed with ReShade Manager).
                    // Overwriting it would silently switch ReShade off, so keep a copy as ReShade64.dll: OptiScaler
                    // loads it from there (LoadReshade=true is set below). The snapshot taken above restores the
                    // original proxy, and the manifest removes this copy, when OptiScaler is removed again.
                    var hostedReshade = Path.Combine(targetFolder, "ReShade64.dll");
                    if (File.Exists(proxyDest) && !File.Exists(hostedReshade) && ReshadeToggler.IsReshadeBinary(proxyDest))
                    {
                        File.Copy(proxyDest, hostedReshade, overwrite: false);
                        copiedFiles.Add("ReShade64.dll");
                        migratedReshade = true;
                        result.Warnings.Add($"ReShade was installed as {proxyDllName}. It now loads through OptiScaler (ReShade64.dll, LoadReshade=true).");
                    }

                    File.Copy(optiScalerCore, proxyDest, overwrite: true);
                    copiedFiles.Add(proxyDllName);
                }
                else
                {
                    result.Warnings.Add(
                        "OptiScaler.dll was not found in the source folder — only supporting " +
                        "files were copied. Double check the OptiScaler folder path in settings.");
                }

                var targetIniPath = Path.Combine(targetFolder, OptiScalerIniFileName);

                // OptiScaler will only actually load ReShade64.dll if LoadReshade=true
                // is set in its own ini — copying the DLL alone isn't enough. Whether
                // that happens by default is controlled by the settings-level toggle;
                // either way it can be flipped afterward per-game from the right-click menu.
                // On the v10 layout the entry is "OptiScaler\ReShade64.dll", so match on the file name, not the start of the path.
                var reshadeDllIndex = copiedFiles.FindIndex(f =>
                {
                    var name = Path.GetFileName(f) ?? string.Empty;
                    return name.StartsWith("ReShade", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
                });

                if (reshadeDllIndex >= 0 && !targetIniExisted)
                {
                    if (!enableReshadeByDefault)
                    {
                        var dllName = copiedFiles[reshadeDllIndex];
                        var dllPath = Path.Combine(targetFolder, dllName);
                        var disabledPath = dllPath + ReshadeDisabledSuffix;

                        if (File.Exists(dllPath))
                        {
                            if (File.Exists(disabledPath))
                            {
                                File.Delete(disabledPath); // stale leftover from a previous injection
                            }

                            File.Move(dllPath, disabledPath);
                            copiedFiles[reshadeDllIndex] = dllName + ReshadeDisabledSuffix;
                        }
                    }

                    if (File.Exists(targetIniPath))
                    {
                        IniEditor.SetValue(targetIniPath, "Plugins", "LoadReshade", enableReshadeByDefault ? "true" : "false");
                    }
                }

                if (migratedReshade && File.Exists(targetIniPath))
                {
                    // The game had ReShade running: keep it on, whatever the "ReShade by default" setting says.
                    ReshadeToggler.SetEnabled(targetFolder, true);
                    // The seeding above may have recorded the ".disabled" name; make sure removal finds the live file too.
                    if (!copiedFiles.Contains("ReShade64.dll")) copiedFiles.Add("ReShade64.dll");
                }

                // One ReShade build for every game: the one ReShade Manager maintains, not the one in the release.
                ReshadeToggler.SyncFromReshadeManager(targetFolder);
                var hostedDll = ReshadeToggler.EnsureLoaded(targetFolder);
                if (hostedDll != null && !copiedFiles.Contains(hostedDll)) copiedFiles.Add(hostedDll);

                if (enableFakeNvapi && !targetIniExisted)
                {
                    ApplyFakeNvapi(sourceFolder, targetFolder, targetIniPath, forceDisableReflex, copiedFiles, result.Warnings);
                }

                if (File.Exists(targetIniPath))
                {
                    if (!targetIniExisted)
                    {
                        // Defaults are seed values for a fresh game only. Updating/reinjecting
                        // OptiScaler must not rewrite choices the user already made in-game.
                        UpscalerSharpnessDefaults.ApplyDefaultUpscaler(targetIniPath, defaultUpscaler);
                        UpscalerSharpnessDefaults.ApplySharpnessOverride(targetIniPath, overrideSharpnessByDefault, sharpnessValue);

                        if (forceFsr4Int8ByDefault)
                        {
                            Fsr4Int8Toggler.Apply(targetIniPath, enabled: true);
                            Fsr4Int8Toggler.ApplyCustomDll(fsr4Int8DllFolder, targetFolder, copiedFiles, result.Warnings);
                        }
                        else if (forceFsr41ByDefault)
                        {
                            Fsr4Int8Toggler.ApplyFsr41(targetIniPath);
                            Fsr4Int8Toggler.RestoreStockFsrDlls(sourceFolder, targetFolder);
                        }

                        if (disableSplashByDefault)
                            IniEditor.SetValue(targetIniPath, "Menu", "DisableSplash", "true");

                        ApplyShortcutKey(targetIniPath, "ShortcutKey", menuShortcutKey);
                        ApplyShortcutKey(targetIniPath, "FpsShortcutKey", fpsShortcutKey);
                        ApplyShortcutKey(targetIniPath, "FpsOverlayShortcutKey", fpsShortcutKey);
                        ApplyShortcutKey(targetIniPath, "FGShortcutKey", fgShortcutKey);

                        if (enableFrameGenByDefault)
                            IniEditor.SetValue(targetIniPath, "FrameGen", "Enabled", "true");
                        ApplyIfNotAuto(targetIniPath, "FrameGen", "FGInput", fgInput);
                        ApplyIfNotAuto(targetIniPath, "FrameGen", "FGOutput", fgOutput);
                        ApplyIfNotAuto(targetIniPath, "FrameGen", "FGNvngxReplacement", fgNvngxReplacement);
                    }

                    // HelixSR is a saved per-game backend choice, not a disposable default,
                    // so keep it active across binary refreshes without touching unrelated INI keys.
                    if (enableHelixSr)
                    {
                        ApplyHelixSr(helixSrFolder, targetFolder, targetIniPath, copiedFiles, result.Warnings);
                        // "Force FSR 4 INT8 over HelixSR" only applies to the HelixSR Scaler build
                        // (helixsr.dll present). NGX / other HelixSR layouts and non-HelixSR Opti
                        // builds must keep their own upscaler wiring untouched.
                        if (HelixSrToggler.IsScalerMode(targetFolder))
                        {
                            try
                            {
                                HelixSrToggler.ApplyFsr4Int8Priority(targetFolder, targetIniPath, forceFsr4Int8OverHelixSr, fsr4Int8DllFolder, result.Warnings);
                            }
                            catch (Exception ex)
                            {
                                result.Warnings.Add("Force FSR 4 INT8 over HelixSR could not be applied: " + ex.Message);
                            }
                        }
                    }
                }

                WriteManifest(targetFolder, copiedFiles);

                result.Success = true;
                result.CopiedFiles = copiedFiles;
                result.Message = $"Copied {copiedFiles.Count} file(s) to:\n{targetFolder}";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Injection failed: {ex.Message}";
            }

            return result;
        }

        private static void ApplyHelixSr(
            string helixSrFolder,
            string targetFolder,
            string targetIniPath,
            List<string> copiedFiles,
            List<string> warnings)
        {
            try
            {
                HelixSrToggler.Enable(helixSrFolder, targetFolder, targetIniPath);
                copiedFiles.Add(Path.Combine("HelixSR", "helixsr.dll"));
                // HelixSR 3.2.1+ optional Preset K (Model K) lives in HelixSR\k\.
                // Track the files so Remove OptiScaler / Disable HelixSR cleans them up.
                var kDir = Path.Combine(targetFolder, "HelixSR", "k");
                if (Directory.Exists(kDir))
                {
                    foreach (var name in new[]
                    {
                        "helixsr.dll",
                        "helixsr.ini",
                        "helixsr_modelk_kernels.pak",
                        "helixsr_modelk_weights.bin"
                    })
                    {
                        if (File.Exists(Path.Combine(kDir, name)))
                            copiedFiles.Add(Path.Combine("HelixSR", "k", name));
                    }
                }
            }
            catch (Exception ex)
            {
                warnings.Add("HelixSR could not be enabled: " + ex.Message);
            }
        }

        /// <summary>
        /// Injects FakeNvapi on its own, independent of the global "Enable FakeNvapi"
        /// setting and without re-running the full OptiScaler injection. Meant for a
        /// game that needs FakeNvapi but where you don't want to flip (and remember to
        /// flip back) the global toggle just for one title. Requires OptiScaler to
        /// already be injected into the target folder (OptiScaler.ini must exist),
        /// since FakeNvapi only does anything once OptiScaler is loading it.
        /// </summary>
        public static InjectionResult InjectFakeNvapiOnly(string sourceFolder, string targetFolder, bool forceDisableReflex)
        {
            var result = new InjectionResult();

            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
            {
                result.Success = false;
                result.Message = $"Source folder not found: {sourceFolder}";
                return result;
            }

            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                result.Success = false;
                result.Message = $"Target folder not found: {targetFolder}";
                return result;
            }

            // Never inject into .optiscaler_backup (or nested backup) — that is snapshot storage only.
            if (UpscalerDetector.IsInjectorInternalPath(targetFolder))
            {
                result.Success = false;
                result.Message =
                    "Refusing to inject into an OptiScaler backup/internal folder:\n" + targetFolder +
                    "\n\nRemove nested optiscaler_backup folders under the game and inject again.";
                return result;
            }

            var targetIniPath = Path.Combine(targetFolder, OptiScalerIniFileName);
            if (!File.Exists(targetIniPath))
            {
                result.Success = false;
                result.Message = "OptiScaler.ini wasn't found in that folder — inject OptiScaler for " +
                                  "this game first, then inject FakeNvapi.";
                return result;
            }

            var copiedFiles = new List<string>();

            try
            {
                ApplyFakeNvapi(sourceFolder, targetFolder, targetIniPath, forceDisableReflex, copiedFiles, result.Warnings);

                if (copiedFiles.Count == 0)
                {
                    result.Success = false;
                    result.Message = result.Warnings.Any()
                        ? string.Join("\n", result.Warnings)
                        : "FakeNvapi injection did not copy any files.";
                    return result;
                }

                MergeIntoManifest(targetFolder, copiedFiles);

                result.Success = true;
                result.CopiedFiles = copiedFiles;
                result.Message = $"Copied {copiedFiles.Count} file(s) to:\n{targetFolder}";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"FakeNvapi injection failed: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// Copies fakenvapi's DLL (fakenvapi.dll -> renamed to nvapi64.dll, + fakenvapi.ini
        /// if shipped) into the target folder, flips OverrideNvapiDll=true in OptiScaler.ini
        /// so OptiScaler actually loads it, and optionally forces Reflex off via
        /// force_reflex=1 in fakenvapi.ini.
        /// </summary>
        private static void ApplyFakeNvapi(
            string sourceFolder,
            string targetFolder,
            string targetIniPath,
            bool forceDisableReflex,
            List<string> copiedFiles,
            List<string> warnings)
        {
            var copiedAny = false;

            var dllSrc = Path.Combine(sourceFolder, FakenvapiDllFileName);
            if (File.Exists(dllSrc))
            {
                var dllDest = Path.Combine(targetFolder, NvApiDllFileName);
                File.Copy(dllSrc, dllDest, overwrite: true);
                copiedFiles.Add(NvApiDllFileName);
                copiedAny = true;
            }

            var iniSrc = Path.Combine(sourceFolder, FakenvapiIniFileName);
            if (File.Exists(iniSrc))
            {
                var iniDest = Path.Combine(targetFolder, FakenvapiIniFileName);
                if (!File.Exists(iniDest))
                {
                    File.Copy(iniSrc, iniDest, overwrite: true);
                    copiedFiles.Add(FakenvapiIniFileName);
                }
            }

            if (!copiedAny)
            {
                warnings.Add(
                    "FakeNvapi is enabled, but fakenvapi.dll wasn't found in the OptiScaler folder. " +
                    "Download fakenvapi and place fakenvapi.dll (and optionally fakenvapi.ini) there.");
                return;
            }

            if (File.Exists(targetIniPath))
            {
                IniEditor.SetValue(targetIniPath, "NvApi", "OverrideNvapiDll", "true");
            }
            else
            {
                warnings.Add("OptiScaler.ini wasn't found in the target folder — " +
                              "OverrideNvapiDll could not be set automatically.");
            }

            if (!forceDisableReflex)
            {
                return;
            }

            var targetFakenvapiIni = Path.Combine(targetFolder, FakenvapiIniFileName);
            if (!File.Exists(targetFakenvapiIni))
            {
                File.WriteAllText(targetFakenvapiIni, DefaultFakenvapiIni);
                copiedFiles.Add(FakenvapiIniFileName);
            }

            // Keep the Reflex-disabled profile aligned with the known-good fakenvapi.ini:
            // logging off, LatencyFlex off/conservative, and Reflex forced disabled.
            IniEditor.SetValue(targetFakenvapiIni, "fakenvapi", "enable_logs", "0");
            IniEditor.SetValue(targetFakenvapiIni, "fakenvapi", "enable_trace_logs", "0");
            IniEditor.SetValue(targetFakenvapiIni, "fakenvapi", "force_latencyflex", "0");
            IniEditor.SetValue(targetFakenvapiIni, "fakenvapi", "latencyflex_mode", "0");
            IniEditor.SetValue(targetFakenvapiIni, "fakenvapi", "force_reflex", "1");
        }

        /// <summary>
        /// Removes just FakeNvapi's own files (nvapi64.dll, fakenvapi.ini) from a
        /// folder, flips OverrideNvapiDll back to false in OptiScaler.ini, and prunes
        /// those two entries out of the manifest — without touching the rest of the
        /// OptiScaler injection. Mirrors InjectFakeNvapiOnly for symmetry.
        /// </summary>
        public static InjectionResult RemoveFakeNvapiOnly(string targetFolder)
        {
            var result = new InjectionResult();

            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                result.Success = false;
                result.Message = $"Target folder not found: {targetFolder}";
                return result;
            }

            // Never inject into .optiscaler_backup (or nested backup) — that is snapshot storage only.
            if (UpscalerDetector.IsInjectorInternalPath(targetFolder))
            {
                result.Success = false;
                result.Message =
                    "Refusing to inject into an OptiScaler backup/internal folder:\n" + targetFolder +
                    "\n\nRemove nested optiscaler_backup folders under the game and inject again.";
                return result;
            }

            var removed = new List<string>();

            try
            {
                var nvapiPath = Path.Combine(targetFolder, NvApiDllFileName);
                if (File.Exists(nvapiPath))
                {
                    File.Delete(nvapiPath);
                    removed.Add(NvApiDllFileName);
                }

                var fakenvapiIniPath = Path.Combine(targetFolder, FakenvapiIniFileName);
                if (File.Exists(fakenvapiIniPath))
                {
                    File.Delete(fakenvapiIniPath);
                    removed.Add(FakenvapiIniFileName);
                }

                if (removed.Count == 0)
                {
                    result.Success = false;
                    result.Message = "No FakeNvapi files (nvapi64.dll / fakenvapi.ini) were found in that folder.";
                    return result;
                }

                var targetIniPath = Path.Combine(targetFolder, OptiScalerIniFileName);
                if (File.Exists(targetIniPath))
                {
                    IniEditor.SetValue(targetIniPath, "NvApi", "OverrideNvapiDll", "false");
                }

                RemoveFromManifest(targetFolder, removed);

                result.Success = true;
                result.CopiedFiles = removed;
                result.Message = $"Removed {removed.Count} file(s) from:\n{targetFolder}";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"FakeNvapi removal failed: {ex.Message}";
            }

            return result;
        }

        /// <summary>
        /// Removes OptiScaler from a game and puts the folder back the way it was before the first
        /// injection: everything the injector copied (proxy, payload, INI, HelixSR files) is deleted and any
        /// original game files it overwrote (for example the game's own dxgi.dll or FSR DLLs) are restored
        /// from the snapshot taken at the first injection.
        /// </summary>
        /// <summary>
        /// True when this folder has clear signs of an injector-managed OptiScaler install
        /// (manifest, OptiScaler.ini, backup, OptiScaler\ payload folder, or a known proxy DLL
        /// that is actually OptiScaler).
        /// </summary>
        public static bool FolderLooksInjected(string folder)
        {
            return InjectionEvidence(folder) != null;
        }

        /// <summary>The file that makes a folder count as injected, or null when there is none.</summary>
        public static string InjectionEvidence(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return null;
            try
            {
                if (File.Exists(Path.Combine(folder, ManifestFileName))) return ManifestFileName;
                if (File.Exists(Path.Combine(folder, OptiScalerIniFileName))) return OptiScalerIniFileName;
                if (File.Exists(Path.Combine(folder, BackupFolderName, BackupIndexFileName)))
                    return Path.Combine(BackupFolderName, BackupIndexFileName);
                // v10 payload layout: supporting DLLs live under OptiScaler\\ (proxy is renamed at root).
                var payload = Path.Combine(folder, "OptiScaler");
                foreach (var name in new[] { "amd_fidelityfx_upscaler_dx12.dll", "amd_fidelityfx_loader_dx12.dll", "libxess.dll" })
                {
                    if (File.Exists(Path.Combine(payload, name))) return Path.Combine("OptiScaler", name);
                }
                foreach (var proxy in ProxyNames.Concat(new[] { "d3d11.dll" }))
                {
                    var p = Path.Combine(folder, proxy);
                    if (File.Exists(p) && DllIdentity.IsOptiScaler(p)) return proxy;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// If <paramref name="preferred"/> already looks injected, return it. Otherwise search
        /// the install tree for a folder that has the injector manifest / OptiScaler.ini /
        /// payload — covers stale target-folder caches (e.g. old bin\dlss vs bin).
        /// </summary>
        public static string FindInjectedFolder(string preferred, string installDirectory)
        {
            if (FolderLooksInjected(preferred))
                return preferred;

            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(preferred) && Directory.Exists(preferred))
            {
                roots.Add(preferred);
                try
                {
                    var parent = Path.GetDirectoryName(Path.GetFullPath(preferred));
                    if (!string.IsNullOrWhiteSpace(parent)) roots.Add(parent);
                    var grand = !string.IsNullOrWhiteSpace(parent) ? Path.GetDirectoryName(parent) : null;
                    if (!string.IsNullOrWhiteSpace(grand)) roots.Add(grand);
                }
                catch { }
            }
            if (!string.IsNullOrWhiteSpace(installDirectory) && Directory.Exists(installDirectory))
                roots.Add(installDirectory);

            string[] relative =
            {
                "bin",
                Path.Combine("bin", "dlss"),
                Path.Combine("bin", "xess"),
                Path.Combine("bin", "x64"),
                Path.Combine("bin", "win64"),
                Path.Combine("Binaries", "Win64"),
                Path.Combine("Binaries", "Win32"),
                "",
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                string fullRoot;
                try { fullRoot = Path.GetFullPath(root); }
                catch { continue; }
                if (!seen.Add(fullRoot)) continue;

                foreach (var rel in relative)
                {
                    var dir = string.IsNullOrEmpty(rel) ? fullRoot : Path.Combine(fullRoot, rel);
                    try
                    {
                        if (!Directory.Exists(dir)) continue;
                        var full = Path.GetFullPath(dir);
                        if (!seen.Add(full)) continue;
                        if (FolderLooksInjected(full))
                            return full;
                    }
                    catch { }
                }

                try
                {
                    foreach (var sub in Directory.EnumerateDirectories(fullRoot))
                    {
                        string subFull;
                        try { subFull = Path.GetFullPath(sub); }
                        catch { continue; }
                        if (!seen.Add(subFull)) continue;
                        if (FolderLooksInjected(subFull)) return subFull;
                        foreach (var rel in relative)
                        {
                            if (string.IsNullOrEmpty(rel)) continue;
                            var dir = Path.Combine(subFull, rel);
                            if (!Directory.Exists(dir)) continue;
                            var full = Path.GetFullPath(dir);
                            if (!seen.Add(full)) continue;
                            if (FolderLooksInjected(full)) return full;
                        }
                    }
                }
                catch { }
            }

            // Last resort: shallow walk for the manifest (depth-limited — AllDirectories on large
            // installs is what made Remove feel stuck).
            foreach (var root in roots)
            {
                try
                {
                    foreach (var manifest in EnumerateFilesDepthLimited(root, ManifestFileName, maxDepth: 4, maxFiles: 40))
                    {
                        var dir = Path.GetDirectoryName(manifest);
                        if (!string.IsNullOrEmpty(dir) && FolderLooksInjected(dir))
                            return dir;
                    }
                }
                catch { }
            }

            return preferred;
        }

        private static IEnumerable<string> EnumerateFilesDepthLimited(string root, string fileName, int maxDepth, int maxFiles)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                yield break;

            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(root, 0));
            var found = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            while (queue.Count > 0 && found < maxFiles)
            {
                var item = queue.Dequeue();
                string full;
                try { full = Path.GetFullPath(item.Key); }
                catch { continue; }
                if (!seen.Add(full)) continue;

                var candidate = Path.Combine(full, fileName);
                if (File.Exists(candidate))
                {
                    found++;
                    yield return candidate;
                }

                if (item.Value >= maxDepth) continue;
                IEnumerable<string> subs = null;
                try { subs = Directory.EnumerateDirectories(full); }
                catch { continue; }
                foreach (var sub in subs)
                    queue.Enqueue(new KeyValuePair<string, int>(sub, item.Value + 1));
            }
        }

        public static InjectionResult Remove(string targetFolder, string proxyDllName)
        {
            var result = new InjectionResult();

            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder))
            {
                result.Success = false;
                result.Message = $"Target folder not found: {targetFolder}";
                return result;
            }

            // Never inject into .optiscaler_backup (or nested backup) — that is snapshot storage only.
            if (UpscalerDetector.IsInjectorInternalPath(targetFolder))
            {
                result.Success = false;
                result.Message =
                    "Refusing to inject into an OptiScaler backup/internal folder:\n" + targetFolder +
                    "\n\nRemove nested optiscaler_backup folders under the game and inject again.";
                return result;
            }

            if (string.IsNullOrWhiteSpace(proxyDllName))
            {
                proxyDllName = "dxgi.dll";
            }

            try
            {
                // Recover from a wrong resolved path (stale bin\dlss cache, install root, etc.).
                if (!FolderLooksInjected(targetFolder))
                {
                    string parent = null;
                    try { parent = Path.GetDirectoryName(Path.GetFullPath(targetFolder)); } catch { }
                    var recovered = FindInjectedFolder(targetFolder, parent);
                    if (!string.IsNullOrWhiteSpace(recovered) &&
                        !string.Equals(recovered, targetFolder, StringComparison.OrdinalIgnoreCase) &&
                        FolderLooksInjected(recovered))
                    {
                        targetFolder = recovered;
                    }
                }

                var manifestPath = Path.Combine(targetFolder, ManifestFileName);
                var files = new List<string>();
                if (File.Exists(manifestPath))
                {
                    try { files = Playnite.SDK.Data.Serialization.FromJson<List<string>>(File.ReadAllText(manifestPath)) ?? new List<string>(); }
                    catch { files = new List<string>(); }
                }

                var backupDir = Path.Combine(targetFolder, BackupFolderName);
                var backupIndexPath = Path.Combine(backupDir, BackupIndexFileName);
                var hasInjection = FolderLooksInjected(targetFolder) ||
                                   files.Count > 0 ||
                                   File.Exists(Path.Combine(targetFolder, proxyDllName));
                if (!hasInjection)
                {
                    result.Success = false;
                    result.Message =
                        "OptiScaler does not appear to be injected in this folder, so there is nothing to remove.\n\n" +
                        "Checked:\n" + targetFolder + "\n\n" +
                        "If files are elsewhere (e.g. bin\\), delete OptiScaler.ini, winmm.dll/dxgi.dll, " +
                        "the OptiScaler folder, optiscaler_injector.manifest.json and .optiscaler_backup manually.";
                    return result;
                }

                // Games injected before manifests existed: fall back to the proxy and the INI.
                // Also pick up whatever proxy is actually present (winmm vs dxgi mismatch).
                if (files.Count == 0)
                {
                    files.Add(proxyDllName);
                    files.Add(OptiScalerIniFileName);
                    foreach (var proxy in ProxyNames.Concat(new[] { "d3d11.dll" }))
                    {
                        var p = Path.Combine(targetFolder, proxy);
                        if (File.Exists(p) && DllIdentity.IsOptiScaler(p) && !files.Contains(proxy))
                            files.Add(proxy);
                    }
                    if (Directory.Exists(Path.Combine(targetFolder, "OptiScaler")))
                        files.Add("OptiScaler");
                }

                // Undo HelixSR wiring without restoring a previous OptiScaler proxy — Remove must leave
                // only the game's original files (from .optiscaler_backup), not an older Opti build.
                try
                {
                    var ini = Path.Combine(targetFolder, OptiScalerIniFileName);
                    if (File.Exists(ini) && Directory.Exists(Path.Combine(targetFolder, "HelixSR")))
                        HelixSrToggler.Disable(targetFolder, ini, restoreProxy: false);
                }
                catch { }

                var pending = new List<string>();
                var removed = 0;

                foreach (var rel in files.OrderByDescending(x => x?.Length ?? 0))
                {
                    if (string.IsNullOrWhiteSpace(rel)) continue;
                    if (DeleteInstalledFile(Path.Combine(targetFolder, rel), rel, pending)) removed++;
                }

                // Remaining files the injector or its toggles create.
                foreach (var extra in new[] { OptiScalerIniFileName, "OptiScaler.log", ManifestFileName })
                    if (DeleteInstalledFile(Path.Combine(targetFolder, extra), extra, pending)) removed++;
                try
                {
                    foreach (var marker in Directory.GetFiles(targetFolder, ".optiscaler_*", SearchOption.TopDirectoryOnly))
                    {
                        var rel = Path.GetFileName(marker);
                        if (DeleteInstalledFile(marker, rel, pending)) removed++;
                    }
                }
                catch (Exception ex) { result.Warnings.Add("Could not inspect injector marker files: " + ex.Message); }

                // FSR override toggles keep temporary *.orig files beside the DLL. These are
                // copies of the OptiScaler payload, not the game's stock files; the original
                // game files are restored from .optiscaler_backup below.
                RemoveGeneratedBackups(targetFolder, pending, ref removed, result.Warnings);

                foreach (var folderName in new[] { "HelixSR", "OptiScaler" })
                {
                    try
                    {
                        var dir = Path.Combine(targetFolder, folderName);
                        if (Directory.Exists(dir)) Directory.Delete(dir, true);
                        if (Directory.Exists(dir))
                            throw new IOException("The folder still exists after the delete attempt.");
                    }
                    catch (Exception ex)
                    {
                        pending.Add(folderName);
                        result.Warnings.Add($"Could not delete the '{folderName}' folder: {ex.Message}");
                    }
                }

                if (pending.Count > 0)
                {
                    result.PendingFiles = pending.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    result.Success = false;
                    result.Message =
                        $"OptiScaler removal is incomplete in:\n{targetFolder}\n\n" +
                        "Some managed files or folders could not be removed. Original game files were not restored, and a new build must not be installed yet. Close the game, then run Remove OptiScaler again.\n\n" +
                        string.Join("\n", result.PendingFiles);
                    if (result.Warnings.Count > 0) result.Message += "\n\n" + string.Join("\n", result.Warnings);
                    return result;
                }

                // Put back the game's own files from the snapshot.
                var restored = 0;
                var restoreFailed = false;
                var keptForDxvk = false;
                if (File.Exists(backupIndexPath))
                {
                    List<string> backedUp;
                    try { backedUp = Playnite.SDK.Data.Serialization.FromJson<List<string>>(File.ReadAllText(backupIndexPath)) ?? new List<string>(); }
                    catch { backedUp = new List<string>(); }

                    foreach (var rel in backedUp)
                    {
                        if (string.IsNullOrWhiteSpace(rel)) continue;
                        var src = Path.Combine(backupDir, rel);
                        if (!File.Exists(src)) continue;
                        // Never restore OptiScaler / injector leftovers that were wrongly snapshotted.
                        if (IsInjectorOwnedBackup(rel, src)) continue;
                        try
                        {
                            var dest = Path.Combine(targetFolder, rel);
                            if (File.Exists(dest) && DllIdentity.IsDxvkModule(dest))
                            {
                                keptForDxvk = true;
                                result.Warnings.Add($"Kept DXVK's '{rel}'; the original backup was retained instead of overwriting DXVK.");
                                continue;
                            }
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));
                            File.Copy(src, dest, true);
                            restored++;
                        }
                        catch (Exception ex)
                        {
                            restoreFailed = true;
                            result.Warnings.Add($"Could not restore '{rel}': {ex.Message} Close the game and run Remove OptiScaler again.");
                        }
                    }
                }
                if (!restoreFailed && keptForDxvk)
                {
                    // Keep the originals, but drop the index so the game no longer counts as injected.
                    try
                    {
                        var kept = Path.Combine(backupDir, "index.kept.json");
                        File.Delete(kept);
                        File.Move(backupIndexPath, kept);
                    }
                    catch (Exception ex)
                    {
                        pending.Add(BackupFolderName);
                        result.Warnings.Add("The original-file backup index could not be renamed: " + ex.Message);
                    }
                }
                else if (!restoreFailed)
                {
                    try
                    {
                        if (Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
                        if (Directory.Exists(backupDir))
                        {
                            pending.Add(BackupFolderName);
                            result.Warnings.Add("The original-file backup folder could not be removed.");
                        }
                    }
                    catch (Exception ex)
                    {
                        pending.Add(BackupFolderName);
                        result.Warnings.Add("The original-file backup folder could not be removed: " + ex.Message);
                    }
                }

                result.PendingFiles = pending.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                result.Success = !restoreFailed && result.PendingFiles.Count == 0;
                result.CopiedFiles = new List<string>();
                result.Message = result.Success
                    ? $"Removed OptiScaler from:\n{targetFolder}\n\nDeleted {removed} injected file(s)" +
                      (restored > 0 ? $" and restored {restored} original game file(s)." : ".")
                    : $"OptiScaler removal from '{targetFolder}' is incomplete. Close the game and run Remove OptiScaler again.";
                if (result.PendingFiles.Count > 0)
                    result.Message += "\n\nStill present:\n" + string.Join("\n", result.PendingFiles);
                if (result.Warnings.Count > 0)
                    result.Message += "\n\n" + string.Join("\n", result.Warnings);
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = $"Removing OptiScaler failed: {ex.Message}";
            }

            return result;
        }

        private static bool DeleteInstalledFile(string path, string rel, List<string> pending)
        {
            if (!File.Exists(path)) return false;
            // DXVK may have taken a name OptiScaler used to have (dxgi.dll ...): that file is not ours to delete.
            if (DllIdentity.IsDxvkModule(path)) return false;
            // A game can keep a proxy DLL mapped briefly even after it exits.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try { File.Delete(path); return true; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                Thread.Sleep(250);
            }
            if (File.Exists(path) && MoveFileEx(path, null, MoveFileFlags.DelayUntilReboot))
                pending.Add(rel);
            else if (File.Exists(path))
                pending.Add(rel);
            return false;
        }

        private static void RemoveGeneratedBackups(string targetFolder, List<string> pending, ref int removed, List<string> warnings)
        {
            try
            {
                var backupPrefix = Path.GetFullPath(Path.Combine(targetFolder, BackupFolderName))
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                foreach (var file in Directory.GetFiles(targetFolder, "*", SearchOption.AllDirectories))
                {
                    string full;
                    try { full = Path.GetFullPath(file); }
                    catch { continue; }
                    if (full.StartsWith(backupPrefix, StringComparison.OrdinalIgnoreCase)) continue;

                    var name = Path.GetFileName(file);
                    var isOverrideBackup =
                        string.Equals(name, "amd_fidelityfx_upscaler_dx12.dll.orig", StringComparison.OrdinalIgnoreCase) ||
                        name.EndsWith(".fsr4xyz.orig", StringComparison.OrdinalIgnoreCase);
                    var isDisabledReshade = name.StartsWith("ReShade", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith(".dll.disabled", StringComparison.OrdinalIgnoreCase) &&
                        ReshadeToggler.IsReshadeBinary(file);
                    if (!isOverrideBackup && !isDisabledReshade) continue;

                    var relative = file.Substring(targetFolder.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (DeleteInstalledFile(file, relative, pending)) removed++;
                }
            }
            catch (Exception ex)
            {
                pending.Add(".generated-backups");
                warnings.Add("Could not inspect generated backup or disabled ReShade files: " + ex.Message);
            }
        }

        private const string BackupFolderName = ".optiscaler_backup";
        private const string BackupIndexFileName = "index.json";

        private static readonly string[] SnapshotRootFiles =
        {
            "dxgi.dll", "winmm.dll", "version.dll", "dbghelp.dll", "wininet.dll", "winhttp.dll", "d3d12.dll", "d3d11.dll",
            "nvapi64.dll", "fakenvapi.dll", "fakenvapi.ini", "OptiScaler.ini"
        };

        private static readonly string[] SnapshotDeepNames =
        {
            "amd_fidelityfx_dx12.dll", "amd_fidelityfx_upscaler_dx12.dll", "amd_fidelityfx_loader_dx12.dll",
            "amd_fidelityfx_framegeneration_dx12.dll", "amd_fidelityfx_vk.dll"
        };

        /// <summary>
        /// Copies the game's own files that injection would overwrite into a hidden backup folder, once, before
        /// the first injection. Remove restores them. A folder that already holds an injection from an older
        /// version of the extension gets an empty snapshot, because the files in place are OptiScaler's.
        /// </summary>
        internal static void EnsureOriginalSnapshot(string targetFolder)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder)) return;
                var dir = Path.Combine(targetFolder, BackupFolderName);
                var index = Path.Combine(dir, BackupIndexFileName);
                if (File.Exists(index)) return;
                Directory.CreateDirectory(dir);

                var saved = new List<string>();
                // If a manifest already exists, the folder is already an injector install — do not snapshot
                // anything (those files are ours, not the game's originals).
                if (!File.Exists(Path.Combine(targetFolder, ManifestFileName)))
                {
                    var rels = new List<string>();
                    foreach (var name in SnapshotRootFiles.Concat(CoreFiles))
                    {
                        var full = Path.Combine(targetFolder, name);
                        if (!File.Exists(full)) continue;
                        if (IsInjectorOwnedBackup(name, full)) continue;
                        rels.Add(name);
                    }

                    foreach (var name in SnapshotDeepNames)
                    {
                        try
                        {
                            foreach (var full in Directory.EnumerateFiles(targetFolder, name, SearchOption.AllDirectories))
                            {
                                var rel = full.Substring(targetFolder.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                                if (rel.StartsWith(BackupFolderName, StringComparison.OrdinalIgnoreCase) ||
                                    rel.StartsWith("HelixSR" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                                    rel.StartsWith("OptiScaler" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                                    continue;
                                if (IsInjectorOwnedBackup(rel, full)) continue;
                                rels.Add(rel);
                            }
                        }
                        catch { }
                    }

                    foreach (var rel in rels.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        try
                        {
                            var src = Path.Combine(targetFolder, rel);
                            if (IsInjectorOwnedBackup(rel, src)) continue;
                            var dest = Path.Combine(dir, rel);
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));
                            File.Copy(src, dest, true);
                            saved.Add(rel);
                        }
                        catch { }
                    }
                }

                File.WriteAllText(index, Playnite.SDK.Data.Serialization.ToJson(saved));
            }
            catch { }
        }

        /// <summary>
        /// True when a backup candidate is injector-owned (OptiScaler proxy, our INI, fakenvapi we installed)
        /// and must never be treated as a game original.
        /// </summary>
        private static bool IsInjectorOwnedBackup(string relativePath, string fullPath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return true;
            var name = Path.GetFileName(relativePath) ?? string.Empty;
            if (string.Equals(name, OptiScalerIniFileName, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, ManifestFileName, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "OptiScaler.log", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(name, "OptiScaler.dll", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith(".optiscaler_", StringComparison.OrdinalIgnoreCase)) return true;
            try
            {
                if (!string.IsNullOrWhiteSpace(fullPath) && File.Exists(fullPath) && DllIdentity.IsOptiScaler(fullPath))
                    return true;
            }
            catch { }
            return false;
        }

        [Flags]
        private enum MoveFileFlags : uint
        {
            DelayUntilReboot = 0x00000004
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, MoveFileFlags flags);

        /// <summary>
        /// Writes a shortcut key into [Menu] only when the user picked something
        /// other than "auto". Strips the human-readable suffix from combo values
        /// like "0x2D (Insert)" so the ini gets a clean token.
        /// </summary>
        private static void ApplyShortcutKey(string iniPath, string keyName, string rawValue)
        {
            var normalized = OptiScalerInjectorSettings.NormalizeShortcutKey(rawValue);
            if (string.IsNullOrWhiteSpace(normalized) ||
                string.Equals(normalized, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            IniEditor.SetValue(iniPath, "Menu", keyName, normalized);
        }

        private static void ApplyIfNotAuto(string iniPath, string section, string key, string rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue) ||
                string.Equals(rawValue.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            IniEditor.SetValue(iniPath, section, key, rawValue.Trim());
        }

        private static void CopyPayloadDirectory(string source, string destination, string gameRoot, List<string> copiedFiles)
        {
            Directory.CreateDirectory(destination);
            foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                var rel = dir.Substring(source.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                Directory.CreateDirectory(Path.Combine(destination, rel));
            }
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(source.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var dest = Path.Combine(destination, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                if (dest.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && File.Exists(dest)) continue;
                File.Copy(file, dest, true);
                copiedFiles.Add(Path.Combine("OptiScaler", rel));
            }
        }


        /// <summary>
        /// Removes files from the previous managed OptiScaler payload before switching
        /// release channels. ReShade/other INI files and HelixSR/custom folders are preserved;
        /// OptiScaler.ini is only deleted when <paramref name="removeIni"/> is set.
        /// </summary>
        /// <param name="removeIni">
        /// True when the game is moving to a different OptiScaler build: OptiScaler.ini is deleted as well, so the
        /// new build starts from its own ini (and the global defaults) instead of inheriting the old build's file.
        /// A plain re-injection / update keeps the ini.
        /// </param>
        public static void PrepareForChannelSwitch(string targetFolder, bool removeIni = false)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder)) return;
            if (removeIni)
            {
                try { File.Delete(Path.Combine(targetFolder, OptiScalerIniFileName)); }
                catch { }
            }
            var manifestPath = Path.Combine(targetFolder, ManifestFileName);
            if (!File.Exists(manifestPath)) return;

            List<string> existing;
            try
            {
                existing = Playnite.SDK.Data.Serialization.FromJson<List<string>>(File.ReadAllText(manifestPath)) ?? new List<string>();
            }
            catch { return; }

            foreach (var rel in existing.OrderByDescending(x => x?.Length ?? 0))
            {
                if (string.IsNullOrWhiteSpace(rel)) continue;
                if (rel.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) continue;
                if (rel.StartsWith("HelixSR" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var full = Path.Combine(targetFolder, rel);
                    if (File.Exists(full) && !DllIdentity.IsDxvkModule(full)) File.Delete(full);
                }
                catch { }
            }

            try
            {
                var payload = Path.Combine(targetFolder, "OptiScaler");
                if (Directory.Exists(payload) && !Directory.EnumerateFileSystemEntries(payload).Any())
                    Directory.Delete(payload, true);
            }
            catch { }

            try { File.Delete(manifestPath); } catch { }
        }

        private static void WriteManifest(string targetFolder, List<string> copiedFiles)
        {
            var manifestPath = Path.Combine(targetFolder, ManifestFileName);
            var json = Playnite.SDK.Data.Serialization.ToJson(copiedFiles);
            File.WriteAllText(manifestPath, json);
        }

        /// <summary>
        /// Folds a set of newly-copied files into whatever manifest already exists for
        /// a folder (or creates one, if this is the first thing ever injected there),
        /// so a standalone FakeNvapi injection is still fully covered by "Remove OptiScaler"
        /// afterward instead of leaving orphaned files behind.
        /// </summary>
        internal static void MergeIntoManifest(string targetFolder, List<string> newFiles)
        {
            var manifestPath = Path.Combine(targetFolder, ManifestFileName);
            var existing = new List<string>();

            if (File.Exists(manifestPath))
            {
                try
                {
                    var json = File.ReadAllText(manifestPath);
                    existing = Playnite.SDK.Data.Serialization.FromJson<List<string>>(json) ?? new List<string>();
                }
                catch
                {
                    existing = new List<string>();
                }
            }

            foreach (var file in newFiles)
            {
                if (!existing.Contains(file, StringComparer.OrdinalIgnoreCase))
                {
                    existing.Add(file);
                }
            }

            WriteManifest(targetFolder, existing);
        }

        /// <summary>
        /// Drops specific entries out of an existing manifest (used when removing just
        /// FakeNvapi's files so "Remove OptiScaler" afterward doesn't try to delete
        /// files that are already gone). No-ops if there's no manifest yet.
        /// </summary>
        internal static void RemoveFromManifest(string targetFolder, List<string> filesToRemove)
        {
            var manifestPath = Path.Combine(targetFolder, ManifestFileName);
            if (!File.Exists(manifestPath))
            {
                return;
            }

            List<string> existing;
            try
            {
                var json = File.ReadAllText(manifestPath);
                existing = Playnite.SDK.Data.Serialization.FromJson<List<string>>(json) ?? new List<string>();
            }
            catch
            {
                return;
            }

            existing.RemoveAll(f => filesToRemove.Contains(f, StringComparer.OrdinalIgnoreCase));
            WriteManifest(targetFolder, existing);
        }
    }
}
