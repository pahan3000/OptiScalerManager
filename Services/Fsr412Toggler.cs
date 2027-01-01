using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OptiScalerInjector.Services
{
    /// <summary>
    /// FSR 4.1.2 INT8 models (RDNA 2 and "Lite"). Works with any OptiScaler build: it only needs the
    /// [FSR] Fsr4Model / Fsr4GpuSupport keys, which are written even if the build's ini does not list
    /// them yet (older builds simply ignore them).
    ///
    /// FSR 4.1.2 additionally needs two AMD driver DLLs (amdxcffx64.dll and amdvkffx64.dll). They cannot be
    /// shipped with the extension, so the user imports them once into a managed folder
    /// (&lt;OptiScaler folder&gt;\FSR412) and they are copied next to OptiScaler's other libraries in
    /// each game that uses one of the two modes.
    /// </summary>
    public static class Fsr412Toggler
    {
        public const string ModeRdna2 = "FSR 4.1.2 INT8 RDNA2";
        public const string ModeLite = "FSR 4.1.2 INT8 Lite";

        public const string ModelRdna2 = "rdna2";
        public const string ModelLite = "lite";

        public static readonly string[] DriverFileNames = { "amdxcffx64.dll", "amdvkffx64.dll" };

        private const string IniFileName = "OptiScaler.ini";
        private const string MarkerSection = "OptiScalerInjector";
        private const string MarkerKey = "Fsr412Model";
        private const string FsrSection = "FSR";
        private const string ModelKey = "Fsr4Model";
        private const string GpuSupportKey = "Fsr4GpuSupport";
        private const string LegacyForceInt8Key = "Fsr4ForceEnableInt8";
        private const string LegacyForceModelKey = "Fsr4ForceModel";
        private const string UpscalersSection = "Upscalers";
        private const string AutoValue = "auto";

        // OptiScaler.ini: Fsr4Model 0 = FP8 | 1 = INT8 | 2 = INT8 RDNA2 | 3 = INT8 Lite
        // OptiScaler.ini: Fsr4GpuSupport 0 = none | 1 = FP8 | 2 = INT8 | 3 = INT8-2 (RDNA2) | 4 = INT8 Lite
        private static string ModelValue(string model) => model == ModelLite ? "3" : "2";
        private static string GpuSupportValue(string model) => model == ModelLite ? "4" : "3";

        public static string ModelForMode(string mode)
        {
            if (string.Equals(mode, ModeRdna2, StringComparison.OrdinalIgnoreCase)) return ModelRdna2;
            if (string.Equals(mode, ModeLite, StringComparison.OrdinalIgnoreCase)) return ModelLite;
            return null;
        }

        public static string ModeForModel(string model)
        {
            if (string.Equals(model, ModelRdna2, StringComparison.OrdinalIgnoreCase)) return ModeRdna2;
            if (string.Equals(model, ModelLite, StringComparison.OrdinalIgnoreCase)) return ModeLite;
            return null;
        }

        /// <summary>The FSR 4.1.2 model currently applied to the game ("rdna2" / "lite"), or null.</summary>
        public static string GetModel(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder)) return null;
            var ini = Path.Combine(targetFolder, IniFileName);
            if (!File.Exists(ini)) return null;
            var value = IniEditor.GetValue(ini, MarkerSection, MarkerKey);
            if (string.Equals(value, ModelRdna2, StringComparison.OrdinalIgnoreCase)) return ModelRdna2;
            if (string.Equals(value, ModelLite, StringComparison.OrdinalIgnoreCase)) return ModelLite;
            return null;
        }

        public static List<string> MissingDriverFiles(string managedFolder)
        {
            return DriverFileNames
                .Where(n => string.IsNullOrWhiteSpace(managedFolder) || !File.Exists(Path.Combine(managedFolder, n)))
                .ToList();
        }

        public static bool HasDriverFiles(string managedFolder)
        {
            return MissingDriverFiles(managedFolder).Count == 0;
        }

        /// <summary>
        /// Applies (enabled) or removes (not enabled) an FSR 4.1.2 INT8 model for one game. Returns warnings;
        /// throws when it cannot be applied (no ini, files not imported, HelixSR forwarding active).
        /// </summary>
        public static List<string> SetEnabled(string managedFolder, string targetFolder, string model, bool enabled)
        {
            var warnings = new List<string>();
            var ini = Path.Combine(targetFolder ?? string.Empty, IniFileName);
            if (!File.Exists(ini))
                throw new FileNotFoundException("OptiScaler.ini was not found. Inject OptiScaler first.", ini);

            if (enabled)
            {
                if (model != ModelRdna2 && model != ModelLite)
                    throw new ArgumentException("Unknown FSR 4.1.2 model: " + model);
                if (HelixSrToggler.UsesFfxForwarding(targetFolder))
                    throw new InvalidOperationException("FSR 4.1.2 INT8 cannot be combined with HelixSR's FSR forwarding yet. Switch the game to a normal OptiScaler build first.");

                var missing = MissingDriverFiles(managedFolder);
                if (missing.Count > 0)
                    throw new FileNotFoundException("FSR 4.1.2 needs " + string.Join(" and ", missing) +
                        ". Import them in extension settings > FSR 4 INT8 > FSR 4.1.2 INT8 first.");

                var copied = new List<string>();
                foreach (var name in DriverFileNames)
                {
                    var dst = OptiScalerLayout.GetGamePayloadFile(targetFolder, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    File.Copy(Path.Combine(managedFolder, name), dst, true);
                    copied.Add(RelativeTo(targetFolder, dst));
                }
                FileInjector.MergeIntoManifest(targetFolder, copied);

                if (IniEditor.GetValue(ini, FsrSection, ModelKey) == null)
                    warnings.Add("This OptiScaler build's ini has no Fsr4Model option. It was added anyway, but the build may ignore it until it supports FSR 4.1.2.");

                var ffx = UpscalerSharpnessDefaults.IniUsesFfxNames(ini);
                var keepDlss = HelixSrToggler.ShouldKeepHelixDlss(ini);
                IniEditor.SetValue(ini, UpscalersSection, "Dx11Upscaler", keepDlss ? HelixSrToggler.HelixUpscalerValue(ini) : (ffx ? "ffx_12" : "fsr31_12"));
                IniEditor.SetValue(ini, UpscalersSection, "Dx12Upscaler", keepDlss ? HelixSrToggler.HelixUpscalerValue(ini) : (ffx ? "ffx" : "fsr31"));
                IniEditor.SetValue(ini, UpscalersSection, "VulkanUpscaler", keepDlss ? HelixSrToggler.HelixUpscalerValue(ini) : (ffx ? "ffx_12" : "fsr31_12"));

                // Keys of older builds that would fight with Fsr4Model.
                if (IniEditor.GetValue(ini, FsrSection, LegacyForceInt8Key) != null)
                    IniEditor.SetValue(ini, FsrSection, LegacyForceInt8Key, Fsr4Int8Toggler.Int8Value(ini, false));
                if (IniEditor.GetValue(ini, FsrSection, LegacyForceModelKey) != null)
                    IniEditor.SetValue(ini, FsrSection, LegacyForceModelKey, AutoValue);

                IniEditor.SetValue(ini, FsrSection, ModelKey, ModelValue(model));
                IniEditor.SetValue(ini, FsrSection, GpuSupportKey, GpuSupportValue(model));
                IniEditor.SetValue(ini, MarkerSection, MarkerKey, model);
            }
            else
            {
                // Only undo what this toggler did.
                if (GetModel(targetFolder) == null) return warnings;

                ResetIniOverrides(ini);
                IniEditor.SetValue(ini, UpscalersSection, "Dx11Upscaler", AutoValue);
                IniEditor.SetValue(ini, UpscalersSection, "Dx12Upscaler", AutoValue);
                IniEditor.SetValue(ini, UpscalersSection, "VulkanUpscaler", AutoValue);

                var removedRel = new List<string>();
                foreach (var name in DriverFileNames)
                {
                    foreach (var path in new[] { OptiScalerLayout.GetGamePayloadFile(targetFolder, name), Path.Combine(targetFolder, name) })
                    {
                        try
                        {
                            if (File.Exists(path)) File.Delete(path);
                            removedRel.Add(RelativeTo(targetFolder, path));
                        }
                        catch (Exception ex)
                        {
                            warnings.Add("Could not delete " + name + ": " + ex.Message);
                        }
                    }
                }
                FileInjector.RemoveFromManifest(targetFolder, removedRel);
            }

            return warnings;
        }

        /// <summary>
        /// Returns Fsr4Model / Fsr4GpuSupport to auto when this toggler had set them. Other FSR 4 modes call
        /// this so a stale model override never survives a switch.
        /// </summary>
        public static void ResetIniOverrides(string iniPath)
        {
            if (string.IsNullOrWhiteSpace(iniPath) || !File.Exists(iniPath)) return;
            var marker = IniEditor.GetValue(iniPath, MarkerSection, MarkerKey);
            if (!string.Equals(marker, ModelRdna2, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(marker, ModelLite, StringComparison.OrdinalIgnoreCase))
                return;

            if (IniEditor.GetValue(iniPath, FsrSection, ModelKey) != null)
                IniEditor.SetValue(iniPath, FsrSection, ModelKey, AutoValue);
            if (IniEditor.GetValue(iniPath, FsrSection, GpuSupportKey) != null)
                IniEditor.SetValue(iniPath, FsrSection, GpuSupportKey, AutoValue);
            IniEditor.SetValue(iniPath, MarkerSection, MarkerKey, "false");
        }

        /// <summary>Copies the two driver DLLs (picked by the user) into the managed folder. Returns the imported names.</summary>
        public static List<string> ImportFiles(IEnumerable<string> sourcePaths, string managedFolder)
        {
            var imported = new List<string>();
            if (sourcePaths == null || string.IsNullOrWhiteSpace(managedFolder)) return imported;
            Directory.CreateDirectory(managedFolder);

            foreach (var source in sourcePaths)
            {
                if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) continue;
                var canonical = DriverFileNames.FirstOrDefault(n =>
                    string.Equals(n, Path.GetFileName(source), StringComparison.OrdinalIgnoreCase));
                if (canonical == null) continue;

                var dst = Path.Combine(managedFolder, canonical);
                if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(dst), StringComparison.OrdinalIgnoreCase))
                    File.Copy(source, dst, true);
                if (!imported.Contains(canonical)) imported.Add(canonical);
            }
            return imported;
        }

        /// <summary>
        /// Looks for the two DLLs in the installed AMD driver (System32 and the DriverStore). Prefers a single
        /// driver package that has both, so the pair always matches.
        /// </summary>
        public static Dictionary<string, string> FindInstalledDriverFiles()
        {
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                var system32 = Path.Combine(windows,
                    Environment.Is64BitOperatingSystem && !Environment.Is64BitProcess ? "Sysnative" : "System32");

                var folders = new List<string> { system32 };
                var store = Path.Combine(system32, "DriverStore", "FileRepository");
                if (Directory.Exists(store))
                {
                    foreach (var package in Directory.EnumerateDirectories(store))
                    {
                        folders.Add(package);
                        try { folders.AddRange(Directory.EnumerateDirectories(package)); }
                        catch { }
                    }
                }

                // 1) One folder holding both files (newest wins).
                string bestFolder = null;
                var bestTime = DateTime.MinValue;
                foreach (var folder in folders)
                {
                    try
                    {
                        if (!DriverFileNames.All(n => File.Exists(Path.Combine(folder, n)))) continue;
                        var time = DriverFileNames.Max(n => File.GetLastWriteTimeUtc(Path.Combine(folder, n)));
                        if (bestFolder == null || time > bestTime) { bestFolder = folder; bestTime = time; }
                    }
                    catch { }
                }
                if (bestFolder != null)
                {
                    foreach (var name in DriverFileNames) found[name] = Path.Combine(bestFolder, name);
                    return found;
                }

                // 2) Otherwise the newest copy of each file on its own.
                foreach (var name in DriverFileNames)
                {
                    string newest = null;
                    var newestTime = DateTime.MinValue;
                    foreach (var folder in folders)
                    {
                        try
                        {
                            var path = Path.Combine(folder, name);
                            if (!File.Exists(path)) continue;
                            var time = File.GetLastWriteTimeUtc(path);
                            if (newest == null || time > newestTime) { newest = path; newestTime = time; }
                        }
                        catch { }
                    }
                    if (newest != null) found[name] = newest;
                }
            }
            catch { }
            return found;
        }

        private static string RelativeTo(string root, string full)
        {
            var prefix = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var path = Path.GetFullPath(full);
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? path.Substring(prefix.Length)
                : Path.GetFileName(path);
        }
    }
}
