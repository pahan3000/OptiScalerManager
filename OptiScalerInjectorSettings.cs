using OptiScalerInjector.Services;
using Playnite.SDK;
using Playnite.SDK.Data;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OptiScalerInjector
{
    public class CustomFsr4DllEntry : ObservableObject
    {
        private string name = string.Empty;
        private string dllPath = string.Empty;

        public string Name
        {
            get => name;
            set => SetValue(ref name, value ?? string.Empty);
        }

        public string DllPath
        {
            get => dllPath;
            set => SetValue(ref dllPath, value ?? string.Empty);
        }
    }

    public class OptiScalerInjectorSettings : ObservableObject, ISettings
    {
        private string optiScalerFolder = string.Empty;
        private string proxyDllName = "dxgi.dll";
        private bool autoInjectOnInstall = false;
        private bool enableFrameGenByDefault = false;
        private string fgInput = "auto";
        private string fgOutput = "auto";
        private string fgNvngxReplacement = "auto";
        private bool notifyOptiScalerUpdate = true;
        private bool notifyHelixSrUpdate = true;
        private bool notifyAnrFgUpdate = true;
        private Dictionary<Guid, bool> anrFgOverrides = new Dictionary<Guid, bool>();
        private bool notifyFsrDllUpdates = true;
        private bool notifyAutoInjectSuccess = true;
        private bool notifyAutoInjectProblems = true;
        private string latencyFpsLimit = "0";
        private string latencyInput = "auto";
        private string latencyOutput = "auto";
        private string latencyForceState = "0";
        private bool latencyOverrideVsync = false;
        private string latencyForceVsync = "auto";
        private string latencySyncInterval = "auto";
        private bool enableFakeNvapi = false;
        private bool forceDisableReflex = false;
        private bool enableReshadeByDefault = true;
        private bool forceFsr41ByDefault = false;
        private bool forceFsr4Int8ByDefault = false;
        private string fsr4DefaultMode = null;
        private string fsr4Int8DllFolder = string.Empty;
        private string fsr41LossyDllFolder = string.Empty;
        private List<CustomFsr4DllEntry> customFsr4Dlls = new List<CustomFsr4DllEntry>();
        private string helixSrFolder = string.Empty;
        private bool enableHelixSrByDefault = false;
        private string fsr4ShaderOverridePackage = "rx7000";
        private string fsr4ShaderOverrideVariant = "exact";
        private string fsr4XyzVariant = "rdna2";
        private string defaultUpscaler = "auto";
        private string optiScalerDownloadChannel = "stable";
        private bool checkForUpdatesAutomatically = true;
        private string updateCheckInterval = "1 day";
        private bool updateIntervalMigrationDone = false;
        private string lastUpdateCheckUtcIso = string.Empty;
        private bool overrideSharpnessByDefault = false;
        private double sharpnessValue = 0.3;
        private bool disableSplashByDefault = false;
        private string menuShortcutKey = "auto";
        private string playniteMenuHotkey = "None";
        private string globalSettingsHotkey = "None";
        private string fpsShortcutKey = "auto";
        private string fgShortcutKey = "auto";
        private Dictionary<Guid, string> proxyDllOverrides = new Dictionary<Guid, string>();
        private Dictionary<Guid, string> gameExecutableOverrides = new Dictionary<Guid, string>();
        private Dictionary<Guid, bool> helixSrOverrides = new Dictionary<Guid, bool>();
        private bool forceFsr4Int8OverHelixSr = false;
        private Dictionary<Guid, bool> helixSrFsr4Int8Overrides = new Dictionary<Guid, bool>();
        private Dictionary<Guid, string> fsr4ModeOverrides = new Dictionary<Guid, string>();
        private Dictionary<Guid, string> optiScalerChannelOverrides = new Dictionary<Guid, string>();
        /// <summary>
        /// Games the user manually removed OptiScaler from. Auto-inject will not touch these
        /// until the user injects again from the menu.
        /// </summary>
        private Dictionary<Guid, bool> autoInjectOptOut = new Dictionary<Guid, bool>();

        public string OptiScalerFolder
        {
            get => optiScalerFolder;
            set
            {
                SetValue(ref optiScalerFolder, value);
                OnPropertyChanged(nameof(Fsr412ImportStatus));
                OnPropertyChanged(nameof(CurrentOptiScalerBuildText));
            }
        }

        public string ProxyDllName
        {
            get => string.IsNullOrWhiteSpace(proxyDllName) ? "dxgi.dll" : proxyDllName;
            set => SetValue(ref proxyDllName, string.IsNullOrWhiteSpace(value) ? "dxgi.dll" : value.Trim());
        }

        public bool AutoInjectOnInstall
        {
            get => autoInjectOnInstall;
            set => SetValue(ref autoInjectOnInstall, value);
        }

        private bool showTopPanelButton = true;
        /// <summary>Show the OptiScaler Manager icon in Playnite's top bar.</summary>
        public bool ShowTopPanelButton
        {
            get => showTopPanelButton;
            set => SetValue(ref showTopPanelButton, value);
        }

        private bool showPopups;
        /// <summary>Show informational/error dialogs and Playnite notifications. Required confirmations remain visible.</summary>
        public bool ShowPopups
        {
            get => showPopups;
            set => SetValue(ref showPopups, value);
        }

        private string themePreset = "Follow Playnite";
        /// <summary>Appearance preset for the extension's settings and per-game panel.</summary>
        public string ThemePreset
        {
            get => themePreset;
            set => SetValue(ref themePreset,
                string.Equals(value, "Steam Dark", StringComparison.OrdinalIgnoreCase) ? "Steam Dark" :
                (string.Equals(value, "Windows 11", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(value, "Dark Blue", StringComparison.OrdinalIgnoreCase)) ? "Windows 11" :
                string.Equals(value, "Steam", StringComparison.OrdinalIgnoreCase) ? "Steam" : "Follow Playnite");
        }

        private bool glassEffect;
        /// <summary>Use the translucent glass treatment in extension settings and panels.</summary>
        public bool GlassEffect
        {
            get => glassEffect;
            set => SetValue(ref glassEffect, value);
        }

        private bool useReshadeManagerBuild = true;
        /// <summary>
        /// The ReShade toggle uses the ReShade DLL from the folder set in the ReShade Manager extension
        /// (kept up to date there) instead of the one inside the OptiScaler build.
        /// </summary>
        public bool UseReshadeManagerBuild
        {
            get => useReshadeManagerBuild;
            set
            {
                SetValue(ref useReshadeManagerBuild, true); // no UI: always on
                ReshadeManagerLink.Enabled = useReshadeManagerBuild;
            }
        }

        // Games awaiting an automatic refresh survive a restart or a running game.
        public List<Guid> PendingAutomaticGameUpdates { get; set; } = new List<Guid>();

        private bool autoUpdateOnLaunch;
        /// <summary>
        /// Install OptiScaler and FSR DLL updates found by the check when Playnite starts and refresh the games
        /// that use them, without asking. HelixSR remains notification-only. Off = check and notify only.
        /// </summary>
        public bool AutoUpdateOnLaunch
        {
            get => autoUpdateOnLaunch;
            set => SetValue(ref autoUpdateOnLaunch, value);
        }

        // Latest update-check results are persisted so component action buttons can show "Update"
        // when the user opens settings after a launch-time notification.
        public bool OptiStableUpdateAvailable { get; set; }
        public bool OptiNightlyUpdateAvailable { get; set; }
        public bool HelixSrUpdateAvailable { get; set; }
        public bool AnrFgUpdateAvailable { get; set; }
        public List<string> CybomanPackagesWithUpdates { get; set; } = new List<string>();

        /// <summary>Obsolete — kept for loading old settings JSON only.</summary>
        public bool RequireUpscalerDetectionForAutoInject
        {
            get => false;
            set { /* merged into AutoInjectOnInstall behavior: always inject when path ready */ }
        }

        // ---- Notifications ----
        public bool NotifyOptiScalerUpdate
        {
            get => notifyOptiScalerUpdate;
            set => SetValue(ref notifyOptiScalerUpdate, value);
        }

        public bool NotifyHelixSrUpdate
        {
            get => notifyHelixSrUpdate;
            set => SetValue(ref notifyHelixSrUpdate, value);
        }

        public bool NotifyAnrFgUpdate
        {
            get => notifyAnrFgUpdate;
            set => SetValue(ref notifyAnrFgUpdate, value);
        }

        public bool NotifyFsrDllUpdates
        {
            get => notifyFsrDllUpdates;
            set => SetValue(ref notifyFsrDllUpdates, value);
        }

        public bool NotifyAutoInjectSuccess
        {
            get => notifyAutoInjectSuccess;
            set => SetValue(ref notifyAutoInjectSuccess, value);
        }

        public bool NotifyAutoInjectProblems
        {
            get => notifyAutoInjectProblems;
            set => SetValue(ref notifyAutoInjectProblems, value);
        }

        // ---- Latency & FPS defaults, applied to the OptiScaler.ini of newly injected games ----
        public string LatencyFpsLimit
        {
            get => latencyFpsLimit;
            set
            {
                if (LatencySettings.TryNormalizeFpsLimit(value, out var n))
                    SetValue(ref latencyFpsLimit, n);
                else
                    OnPropertyChanged(nameof(LatencyFpsLimit));
            }
        }

        public string LatencyInput
        {
            get => latencyInput;
            set => SetValue(ref latencyInput, string.IsNullOrWhiteSpace(value) ? "auto" : value);
        }

        public string LatencyOutput
        {
            get => latencyOutput;
            set => SetValue(ref latencyOutput, string.IsNullOrWhiteSpace(value) ? "auto" : value);
        }

        public string LatencyForceState
        {
            get => latencyForceState;
            set => SetValue(ref latencyForceState, string.IsNullOrWhiteSpace(value) ? "0" : value);
        }

        public bool LatencyOverrideVsync
        {
            get => latencyOverrideVsync;
            set => SetValue(ref latencyOverrideVsync, value);
        }

        public string LatencyForceVsync
        {
            get => latencyForceVsync;
            set => SetValue(ref latencyForceVsync, string.IsNullOrWhiteSpace(value) ? "auto" : value);
        }

        public string LatencySyncInterval
        {
            get => latencySyncInterval;
            set => SetValue(ref latencySyncInterval, string.IsNullOrWhiteSpace(value) ? "auto" : value);
        }

        [DontSerialize]
        public List<LatencyOption> LatencyInputOptions => LatencySettings.InputOptions;
        [DontSerialize]
        public List<LatencyOption> LatencyOutputOptions => LatencySettings.OutputOptions;
        [DontSerialize]
        public List<LatencyOption> LatencyForceStateOptions => LatencySettings.ForceStateOptions;
        [DontSerialize]
        public List<LatencyOption> LatencyForceVsyncOptions => LatencySettings.ForceVsyncOptions;
        [DontSerialize]
        public List<LatencyOption> LatencySyncIntervalOptions => LatencySettings.SyncIntervalOptions;

        public bool EnableFrameGenByDefault
        {
            get => enableFrameGenByDefault;
            set => SetValue(ref enableFrameGenByDefault, value);
        }

        public string FgInput
        {
            get => fgInput;
            set => SetValue(ref fgInput, string.IsNullOrWhiteSpace(value) ? "auto" : value.Trim());
        }

        public string FgOutput
        {
            get => fgOutput;
            set => SetValue(ref fgOutput, string.IsNullOrWhiteSpace(value) ? "auto" : value.Trim());
        }

        public string FgNvngxReplacement
        {
            get => fgNvngxReplacement;
            set => SetValue(ref fgNvngxReplacement, string.IsNullOrWhiteSpace(value) ? "auto" : value.Trim());
        }

        public bool EnableFakeNvapi
        {
            get => enableFakeNvapi;
            set => SetValue(ref enableFakeNvapi, value);
        }

        public bool ForceDisableReflex
        {
            get => forceDisableReflex;
            set => SetValue(ref forceDisableReflex, false); // no global UI: Reflex follows the game (auto)
        }

        public bool EnableReshadeByDefault
        {
            get => enableReshadeByDefault;
            set => SetValue(ref enableReshadeByDefault, value);
        }

        public bool ForceFsr41ByDefault
        {
            get => forceFsr41ByDefault;
            set => SetValue(ref forceFsr41ByDefault, value);
        }

        public bool ForceFsr4Int8ByDefault
        {
            get => forceFsr4Int8ByDefault;
            set => SetValue(ref forceFsr4Int8ByDefault, value);
        }


        public string Fsr4DefaultMode
        {
            get => string.IsNullOrWhiteSpace(fsr4DefaultMode) ? "Off" : fsr4DefaultMode;
            set
            {
                var normalized = string.IsNullOrWhiteSpace(value) ? "Off" : value;
                // FSR 4.0.2d and FSR 4.1.1b were removed; anything that still names them (or their old display names) means Off.
                if (string.Equals(normalized, "FSR 4.0.2 INT8", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized, "FSR 4 INT8", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized, "FSR 4.0.2d", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized, "fsr4xyz RDNA2 fix", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized, "FSR 4.1.1b", StringComparison.OrdinalIgnoreCase))
                    normalized = "Off";
                else if (string.Equals(normalized, "FSR4 shader perf override", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(normalized, "FSR 4.1.1 Cyboman", StringComparison.OrdinalIgnoreCase))
                    normalized = Fsr4ShaderOverrideToggler.ModeForVariant(Fsr4ShaderOverrideVariant);
                else if (string.Equals(normalized, "FSR 4.1", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(normalized, "Lossy FSR 4.1", StringComparison.OrdinalIgnoreCase))
                    normalized = "Off";

                SetValue(ref fsr4DefaultMode, normalized);
            }
        }

        public string Fsr4Int8DllFolder
        {
            get => fsr4Int8DllFolder;
            set => SetValue(ref fsr4Int8DllFolder, value);
        }

        public string Fsr41LossyDllFolder
        {
            get => fsr41LossyDllFolder;
            set => SetValue(ref fsr41LossyDllFolder, value);
        }

        public List<CustomFsr4DllEntry> CustomFsr4Dlls
        {
            get => customFsr4Dlls;
            set
            {
                SetValue(ref customFsr4Dlls, value ?? new List<CustomFsr4DllEntry>());
                OnPropertyChanged(nameof(AvailableFsr4Modes));
            }
        }

        public CustomFsr4DllEntry FindCustomFsr4Dll(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            return CustomFsr4Dlls.FirstOrDefault(x =>
                x != null && string.Equals((x.Name ?? string.Empty).Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        public void NotifyCustomFsr4ModesChanged()
        {
            OnPropertyChanged(nameof(AvailableFsr4Modes));
            OnPropertyChanged(nameof(HasFsr412ExactInstalled));
            OnPropertyChanged(nameof(HasFsr412LossyInstalled));
            OnPropertyChanged(nameof(HasFsr412LiteExactInstalled));
            OnPropertyChanged(nameof(HasFsr412LiteLossyInstalled));
            OnPropertyChanged(nameof(IsHelixSrScalerInstalled));
            OnPropertyChanged(nameof(IsAnrFgInstalled));
            OnPropertyChanged(nameof(IsHelixSrAnyInstalled));
            OnPropertyChanged(nameof(HasFsr412DriverFilesInstalled));
            OnPropertyChanged(nameof(HasFsr4XyzInstalled));
        }

        public string HelixSrFolder
        {
            get
            {
                // Keep HelixSR with the OptiScaler payload so users never need to choose
                // a second install location. The backing value is retained only for
                // compatibility with settings saved by older extension versions.
                if (!string.IsNullOrWhiteSpace(OptiScalerFolder))
                {
                    return Path.Combine(OptiScalerFolder, "HelixSR");
                }

                return helixSrFolder;
            }
            set => SetValue(ref helixSrFolder, value);
        }

        /// <summary>
        /// The HelixSR Scaler is an OptiScaler build that ships inside the HelixSR package. After
        /// install its helixsr-scaler folder is moved to &lt;OptiScaler folder&gt;\\Builds\\helixsr-scaler,
        /// next to the Stable, Nightly and Discord builds, and the addon takes OptiScaler.dll from there.
        /// It is offered once HelixSR is installed and its network has been built, since the
        /// upscaler (HelixSR\\helixsr.dll) only exists after the setup has run.
        /// </summary>
        [DontSerialize]
        public string HelixSrScalerFolder
        {
            get
            {
                if (string.IsNullOrWhiteSpace(OptiScalerFolder)) return string.Empty;
                MoveLegacyHelixSrScalerFolder();
                return Path.Combine(OptiScalerFolder, "Builds", "helixsr-scaler");
            }
        }

        /// <summary>Folder the HelixSR release unpacks the Scaler into, before it is moved to Builds.</summary>
        [DontSerialize]
        public string HelixSrScalerSourceFolder =>
            string.IsNullOrWhiteSpace(OptiScalerFolder) ? string.Empty : Path.Combine(OptiScalerFolder, "HelixSR", "helixsr-scaler");

        /// <summary>
        /// Moves HelixSR\\helixsr-scaler to Builds\\helixsr-scaler (replacing an older copy there).
        /// Also migrates installs made before the folder lived in Builds. Safe to call repeatedly.
        /// </summary>
        public void MoveLegacyHelixSrScalerFolder()
        {
            try
            {
                var source = HelixSrScalerSourceFolder;
                if (string.IsNullOrWhiteSpace(source) || !Directory.Exists(source)) return;
                var dest = Path.Combine(OptiScalerFolder, "Builds", "helixsr-scaler");

                // Keep any user-edited ini from the existing Builds copy across the update.
                string keptIni = null;
                var destIni = Path.Combine(dest, "OptiScaler.ini");
                if (File.Exists(destIni)) keptIni = File.ReadAllText(destIni);

                if (Directory.Exists(dest)) Directory.Delete(dest, true);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                try
                {
                    Directory.Move(source, dest);
                }
                catch
                {
                    CopyFolder(source, dest);
                    try { Directory.Delete(source, true); } catch { }
                }
                if (keptIni != null) File.WriteAllText(destIni, keptIni);
            }
            catch { }
        }

        private static void CopyFolder(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(source.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var target = Path.Combine(dest, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target, true);
            }
        }

        [DontSerialize]
        public bool IsHelixSrScalerInstalled
        {
            get
            {
                var folder = HelixSrScalerFolder;
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) ||
                    string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(folder, "OptiScaler.dll")))
                    return false;
                // HelixSR <= 3.0 builds the network into an amd_fidelityfx_*.dll next to the setup; 3.1+ builds it
                // into HelixSR\helixsr.dll. Either counts.
                return HelixSrToggler.FindBuiltRuntimeDll(HelixSrFolder) != null;
            }
        }

        public bool EnableHelixSrByDefault
        {
            get => enableHelixSrByDefault;
            set => SetValue(ref enableHelixSrByDefault, value);
        }

        /// <summary>Global default HelixSR DLSS network: "E" (Model E) or "K" (Preset K).</summary>
        private string helixSrDlssModel = "E";
        public string HelixSrDlssModel
        {
            get => NormalizeHelixSrDlssModel(helixSrDlssModel);
            set => SetValue(ref helixSrDlssModel, NormalizeHelixSrDlssModel(value));
        }

        /// <summary>Whether HelixSR setup also builds Preset K. Does not change which model games use.</summary>
        internal static bool PresetKWanted { get; private set; } = true;
        private bool buildHelixSrPresetK = true;
        public bool BuildHelixSrPresetK
        {
            get => buildHelixSrPresetK;
            set { SetValue(ref buildHelixSrPresetK, value); PresetKWanted = value; }
        }

        [DontSerialize]
        public System.Collections.Generic.List<string> HelixSrDlssModelOptions { get; } =
            new System.Collections.Generic.List<string> { "E", "K" };

        private System.Collections.Generic.Dictionary<System.Guid, string> helixSrDlssModelOverrides =
            new System.Collections.Generic.Dictionary<System.Guid, string>();
        public System.Collections.Generic.Dictionary<System.Guid, string> HelixSrDlssModelOverrides
        {
            get => helixSrDlssModelOverrides;
            set => helixSrDlssModelOverrides = value ?? new System.Collections.Generic.Dictionary<System.Guid, string>();
        }

        public static string NormalizeHelixSrDlssModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return "E";
            var m = model.Trim();
            if (m.Equals("K", System.StringComparison.OrdinalIgnoreCase) ||
                m.IndexOf("Preset K", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                m.Equals("Model K", System.StringComparison.OrdinalIgnoreCase))
                return "K";
            return "E";
        }

        public string GetHelixSrDlssModel(System.Guid gameId)
        {
            if (HelixSrDlssModelOverrides != null && HelixSrDlssModelOverrides.TryGetValue(gameId, out var v))
                return NormalizeHelixSrDlssModel(v);
            return HelixSrDlssModel;
        }

        public bool HasHelixSrDlssModelOverride(System.Guid gameId)
        {
            return HelixSrDlssModelOverrides != null &&
                   HelixSrDlssModelOverrides.ContainsKey(gameId);
        }

        public void SetHelixSrDlssModelForGame(System.Guid gameId, string model)
        {
            model = NormalizeHelixSrDlssModel(model);
            if (model == HelixSrDlssModel)
            {
                if (HelixSrDlssModelOverrides != null) HelixSrDlssModelOverrides.Remove(gameId);
            }
            else
            {
                if (HelixSrDlssModelOverrides == null)
                    HelixSrDlssModelOverrides = new System.Collections.Generic.Dictionary<System.Guid, string>();
                HelixSrDlssModelOverrides[gameId] = model;
            }
        }

        /// <summary>Managed folder holding the downloaded Apex Neural Rendering FG addon package.</summary>
        [DontSerialize]
        public string AnrFgFolder => !string.IsNullOrWhiteSpace(OptiScalerFolder)
            ? Path.Combine(OptiScalerFolder, "ANR-FG")
            : string.Empty;

        [DontSerialize]
        public bool IsAnrFgInstalled => AnrFgToggler.IsInstalled(AnrFgFolder);

        public bool GetAnrFgForGame(Guid gameId)
        {
            if (AnrFgOverrides != null && AnrFgOverrides.TryGetValue(gameId, out var explicitChoice)) return explicitChoice;
            // No explicit choice: follow the global "Nvngx replacement" pick, like the other FG providers.
            return string.Equals(FgNvngxReplacement, AnrFgToggler.ProviderName, StringComparison.OrdinalIgnoreCase);
        }

        public void SetAnrFgForGame(Guid gameId, bool enabled)
        {
            if (AnrFgOverrides == null) AnrFgOverrides = new Dictionary<Guid, bool>();
            AnrFgOverrides[gameId] = enabled;
            try { plugin?.SavePluginSettings(this); } catch { }
        }

        public string Fsr4ShaderOverrideFolder => !string.IsNullOrWhiteSpace(OptiScalerFolder)
            ? Path.Combine(OptiScalerFolder, "FSR4ShaderOverrides")
            : string.Empty;

        public string Fsr4XyzFolder => !string.IsNullOrWhiteSpace(OptiScalerFolder)
            ? Path.Combine(OptiScalerFolder, "FSR4XYZ")
            : string.Empty;

        /// <summary>Managed folder holding the imported AMD driver DLLs FSR 4.1.2 needs (amdxcffx64.dll, amdvkffx64.dll).</summary>
        public string Fsr412Folder => !string.IsNullOrWhiteSpace(OptiScalerFolder)
            ? Path.Combine(OptiScalerFolder, "FSR412")
            : string.Empty;

        [DontSerialize]
        public string Fsr412ImportStatus
        {
            get
            {
                if (string.IsNullOrWhiteSpace(OptiScalerFolder))
                    return "Set the OptiScaler folder first; the files are imported into it.";
                var missing = Fsr412Toggler.MissingDriverFiles(Fsr412Folder);
                if (missing.Count == 0)
                    return "Imported: " + string.Join(", ", Fsr412Toggler.DriverFileNames) + ". The FSR 4.1.2 modes are ready to use.";
                if (missing.Count == Fsr412Toggler.DriverFileNames.Length)
                    return "Not imported yet. Needed: " + string.Join(", ", Fsr412Toggler.DriverFileNames) + ".";
                return "Missing: " + string.Join(", ", missing) + ".";
            }
        }

        public void NotifyFsr412ImportChanged()
        {
            OnPropertyChanged(nameof(Fsr412ImportStatus));
            OnPropertyChanged(nameof(HasFsr412DriverFilesInstalled));
            OnPropertyChanged(nameof(AvailableFsr4Modes)); // the 4.1.2 modes only list once the files are imported
        }

        public string Fsr4ShaderOverridePackage
        {
            get => fsr4ShaderOverridePackage;
            set
            {
                // Older versions saved "dgpu" / "igpu"; they map to the RX 7000 / RDNA 3 packages.
                var normalized = Fsr4ShaderOverrideToggler.NormalizePackage(value);
                if (string.Equals(fsr4ShaderOverridePackage, normalized, StringComparison.OrdinalIgnoreCase))
                    return;
                SetValue(ref fsr4ShaderOverridePackage, normalized);
                // Install state is package-specific (one folder per GPU package).
                OnPropertyChanged(nameof(Fsr4ShaderOverridePackageDescription));
                NotifyCustomFsr4ModesChanged();
            }
        }

        [DontSerialize]
        public string Fsr4ShaderOverridePackageDescription => Fsr4ShaderOverrideToggler.PackageDescription(Fsr4ShaderOverridePackage);

        public string Fsr4ShaderOverrideVariant
        {
            get => fsr4ShaderOverrideVariant;
            set => SetValue(ref fsr4ShaderOverrideVariant, string.IsNullOrWhiteSpace(value) ? "exact" : value);
        }

        public string Fsr4XyzVariant
        {
            get => fsr4XyzVariant;
            set => SetValue(ref fsr4XyzVariant, string.IsNullOrWhiteSpace(value) ? "rdna2" : value);
        }


        public string OptiScalerDownloadChannel
        {
            get => string.IsNullOrWhiteSpace(optiScalerDownloadChannel) ? "stable" : optiScalerDownloadChannel;
            set
            {
                SetValue(ref optiScalerDownloadChannel, string.IsNullOrWhiteSpace(value) ? "stable" : value.Trim().ToLowerInvariant());
                OnPropertyChanged(nameof(ShowFakeNvapiSettings));
                OnPropertyChanged(nameof(CurrentOptiScalerBuildText));
                OnPropertyChanged(nameof(IsHelixSrChannelSelected));
            }
        }

        /// <summary>True when the default OptiScaler build is HelixSR Scaler (used to show HelixSR-only options).</summary>
        [DontSerialize]
        public bool IsHelixSrChannelSelected =>
            string.Equals(OptiScalerDownloadChannel, "helixsr", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The OptiScaler nightly and the HelixSR Scaler bundle their own latency handling (Latency &amp; FPS
        /// page), so when either is the default channel the FakeNvapi / Reflex switches are hidden everywhere.
        /// </summary>
        public bool ShowFakeNvapiSettings => ShowFakeNvapiSettingsForChannel(OptiScalerDownloadChannel);

        public static bool ShowFakeNvapiSettingsForChannel(string channel)
        {
            // FakeNvapi / Reflex switches are no longer offered on any build (Stable included); injection never uses them.
            return false;
        }

        /// <summary>FakeNvapi / Reflex switches are not offered for a game whose build is nightly or the HelixSR Scaler.</summary>
        public bool ShowFakeNvapiSettingsForGame(Guid gameId) => ShowFakeNvapiSettingsForChannel(GetOptiScalerChannelForGame(gameId));

        // What injection should actually use: the hidden switches never take effect on those builds.
        public bool EffectiveEnableFakeNvapi => ShowFakeNvapiSettings && EnableFakeNvapi;
        public bool EffectiveForceDisableReflex => ShowFakeNvapiSettings && ForceDisableReflex;
        public bool GetEffectiveEnableFakeNvapi(string channel) => ShowFakeNvapiSettingsForChannel(channel) && EnableFakeNvapi;
        public bool GetEffectiveForceDisableReflex(string channel) => ShowFakeNvapiSettingsForChannel(channel) && ForceDisableReflex;

        public bool CheckForUpdatesAutomatically
        {
            get => checkForUpdatesAutomatically;
            set => SetValue(ref checkForUpdatesAutomatically, value);
        }

        public string UpdateCheckInterval
        {
            get => string.IsNullOrWhiteSpace(updateCheckInterval) ? "1 day" : updateCheckInterval;
            set => SetValue(ref updateCheckInterval, string.IsNullOrWhiteSpace(value) ? "1 day" : value.Trim());
        }

        [DontSerialize]
        public string AutomaticUpdateBehavior
        {
            get
            {
                if (AutoUpdateOnLaunch) return "Check and install on launch";
                if (!CheckForUpdatesAutomatically) return "Never";
                if (string.Equals(UpdateCheckInterval, "On launch", StringComparison.OrdinalIgnoreCase)) return "Check on launch";
                if (string.Equals(UpdateCheckInterval, "1 day", StringComparison.OrdinalIgnoreCase)) return "Check daily";
                if (string.Equals(UpdateCheckInterval, "1 month", StringComparison.OrdinalIgnoreCase)) return "Check monthly";
                return "Check weekly";
            }
            set
            {
                switch ((value ?? "Never").Trim())
                {
                    case "Never":
                        CheckForUpdatesAutomatically = false;
                        AutoUpdateOnLaunch = false;
                        break;
                    case "Check on launch":
                        CheckForUpdatesAutomatically = true;
                        UpdateCheckInterval = "On launch";
                        AutoUpdateOnLaunch = false;
                        break;
                    case "Check daily":
                        CheckForUpdatesAutomatically = true;
                        UpdateCheckInterval = "1 day";
                        AutoUpdateOnLaunch = false;
                        break;
                    case "Check weekly":
                        CheckForUpdatesAutomatically = true;
                        UpdateCheckInterval = "1 week";
                        AutoUpdateOnLaunch = false;
                        break;
                    case "Check monthly":
                        CheckForUpdatesAutomatically = true;
                        UpdateCheckInterval = "1 month";
                        AutoUpdateOnLaunch = false;
                        break;
                    case "Check and install on launch":
                        CheckForUpdatesAutomatically = true;
                        UpdateCheckInterval = "On launch";
                        AutoUpdateOnLaunch = true;
                        break;
                    default:
                        return;
                }
                OnPropertyChanged(nameof(AutomaticUpdateBehavior));
            }
        }

        // One-time flag: the default check interval moved from 1 week to 1 day.
        public bool UpdateIntervalMigrationDone
        {
            get => updateIntervalMigrationDone;
            set => SetValue(ref updateIntervalMigrationDone, value);
        }

        public string LastUpdateCheckUtcIso
        {
            get => lastUpdateCheckUtcIso;
            set => SetValue(ref lastUpdateCheckUtcIso, value ?? string.Empty);
        }

        public string DefaultUpscaler
        {
            get => defaultUpscaler;
            set => SetValue(ref defaultUpscaler, value);
        }

        public bool OverrideSharpnessByDefault
        {
            get => overrideSharpnessByDefault;
            set => SetValue(ref overrideSharpnessByDefault, value);
        }

        public double SharpnessValue
        {
            get => sharpnessValue;
            set => SetValue(ref sharpnessValue, value);
        }

        public bool DisableSplashByDefault
        {
            get => disableSplashByDefault;
            set => SetValue(ref disableSplashByDefault, value);
        }

        public string MenuShortcutKey
        {
            get => menuShortcutKey;
            set => SetValue(ref menuShortcutKey, value);
        }

        public string PlayniteMenuHotkey
        {
            get => playniteMenuHotkey;
            set => SetValue(ref playniteMenuHotkey, value ?? "None");
        }

        /// <summary>Playnite library shortcut that opens this plugin's global settings window.</summary>
        public string GlobalSettingsHotkey
        {
            get => globalSettingsHotkey;
            set => SetValue(ref globalSettingsHotkey, value ?? "None");
        }

        public string FpsShortcutKey
        {
            get => fpsShortcutKey;
            set => SetValue(ref fpsShortcutKey, value);
        }

        public string FgShortcutKey
        {
            get => fgShortcutKey;
            set => SetValue(ref fgShortcutKey, value);
        }

        // Legacy entries are EXE paths; new entries are manually selected folders.
        // Both are resolved explicitly and a missing selection never falls back silently.
        public Dictionary<Guid, string> GameExecutableOverrides
        {
            get => gameExecutableOverrides;
            set => SetValue(ref gameExecutableOverrides, value ?? new Dictionary<Guid, string>());
        }

        public string GetGameExecutableOverride(Guid gameId)
        {
            return GameExecutableOverrides.TryGetValue(gameId, out var path) ? path : null;
        }

        public void SetGameExecutableOverride(Guid gameId, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) GameExecutableOverrides.Remove(gameId);
            else GameExecutableOverrides[gameId] = path;
            plugin?.SavePluginSettings(this);
        }

        public Dictionary<Guid, string> ProxyDllOverrides
        {
            get => proxyDllOverrides;
            set => SetValue(ref proxyDllOverrides, value ?? new Dictionary<Guid, string>());
        }

        public Dictionary<Guid, bool> HelixSrOverrides
        {
            get => helixSrOverrides;
            set => SetValue(ref helixSrOverrides, value ?? new Dictionary<Guid, bool>());
        }

        /// <summary>Per-game ANR FG choice. A game without an entry follows the global Nvngx replacement setting.</summary>
        public Dictionary<Guid, bool> AnrFgOverrides
        {
            get => anrFgOverrides;
            set => SetValue(ref anrFgOverrides, value ?? new Dictionary<Guid, bool>());
        }

        public Dictionary<Guid, string> OptiScalerChannelOverrides
        {
            get => optiScalerChannelOverrides;
            set => SetValue(ref optiScalerChannelOverrides, value ?? new Dictionary<Guid, string>());
        }

        public Dictionary<Guid, bool> HelixSrFsr4Int8Overrides
        {
            get => helixSrFsr4Int8Overrides;
            set => SetValue(ref helixSrFsr4Int8Overrides, value ?? new Dictionary<Guid, bool>());
        }

        /// <summary>
        /// For games on the HelixSR Scaler build: use an FSR 4 INT8 DLL instead of HelixSR.
        /// Global default; per-game overrides are kept in HelixSrFsr4Int8Overrides.
        /// </summary>
        public bool ForceFsr4Int8OverHelixSr
        {
            get => forceFsr4Int8OverHelixSr;
            set => SetValue(ref forceFsr4Int8OverHelixSr, value);
        }

        public bool GetForceFsr4Int8OverHelixSr(Guid gameId)
        {
            return HelixSrFsr4Int8Overrides.TryGetValue(gameId, out var v) ? v : ForceFsr4Int8OverHelixSr;
        }

        public void SetForceFsr4Int8OverHelixSrForGame(Guid gameId, bool enabled)
        {
            if (enabled == ForceFsr4Int8OverHelixSr)
                HelixSrFsr4Int8Overrides.Remove(gameId);
            else
                HelixSrFsr4Int8Overrides[gameId] = enabled;
            plugin?.SavePluginSettings(this);
        }

        private Dictionary<Guid, string> fsr4NativeModelOverrides = new Dictionary<Guid, string>();

        /// <summary>Per-game model of the "FSR 4" mode (INT8 / RDNA 2 / Lite).</summary>
        public Dictionary<Guid, string> Fsr4NativeModelOverrides
        {
            get => fsr4NativeModelOverrides;
            set => SetValue(ref fsr4NativeModelOverrides, value ?? new Dictionary<Guid, string>());
        }

        public string GetFsr4NativeModelForGame(Guid gameId)
        {
            string saved;
            return Fsr4Int8Toggler.NormalizeNativeModel(
                Fsr4NativeModelOverrides != null && Fsr4NativeModelOverrides.TryGetValue(gameId, out saved) ? saved : null);
        }

        public void SetFsr4NativeModelForGame(Guid gameId, string model)
        {
            Fsr4NativeModelOverrides[gameId] = Fsr4Int8Toggler.NormalizeNativeModel(model);
            plugin?.SavePluginSettings(this);
        }

        public Dictionary<Guid, string> Fsr4ModeOverrides
        {
            get => fsr4ModeOverrides;
            set => SetValue(ref fsr4ModeOverrides, value ?? new Dictionary<Guid, string>());
        }

        public Dictionary<Guid, bool> AutoInjectOptOut
        {
            get => autoInjectOptOut;
            set => SetValue(ref autoInjectOptOut, value ?? new Dictionary<Guid, bool>());
        }

        public bool IsAutoInjectOptedOut(Guid gameId)
        {
            return AutoInjectOptOut != null &&
                   AutoInjectOptOut.TryGetValue(gameId, out var opted) &&
                   opted;
        }

        public void SetAutoInjectOptOut(Guid gameId, bool optedOut)
        {
            if (AutoInjectOptOut == null)
                AutoInjectOptOut = new Dictionary<Guid, bool>();
            if (optedOut)
                AutoInjectOptOut[gameId] = true;
            else
                AutoInjectOptOut.Remove(gameId);
            try { plugin?.SavePluginSettings(this); } catch { }
        }

        [DontSerialize]
        public List<string> AvailableProxyNames { get; } = new List<string>
        {
            "dxgi.dll", "winmm.dll", "version.dll", "dbghelp.dll", "wininet.dll", "d3d12.dll"
        };

        [DontSerialize]
        public List<string> AvailableUpscalers { get; } = new List<string>
        {
            "auto", "dlss", "xess", "fsr21", "fsr22", "fsr31", "fsr4"
        };


        [DontSerialize]
        public string DittoSrFolder => string.IsNullOrWhiteSpace(OptiScalerFolder) ? string.Empty : Path.Combine(OptiScalerFolder, "DittoSR");

        [DontSerialize]
        public List<string> AvailableFsr4Modes
        {
            get
            {
                var modes = new List<string>
                {
                    "Off",
                    Fsr4Int8Toggler.ModeNative,
                    Fsr4ShaderOverrideToggler.ModeExact,
                    Fsr4ShaderOverrideToggler.ModeLossy,
                    Fsr4ShaderOverrideToggler.ModeLiteExact,
                    Fsr4ShaderOverrideToggler.ModeLiteLossy,
                    Fsr412Toggler.ModeRdna2,
                    Fsr412Toggler.ModeLite,
                    HlxFsr4Toggler.Mode,
                    HlxFsr4Toggler.ModeFull,
                    DittoSrToggler.Mode
                }.Where(IsFsr4ModeInstalled).ToList();

                foreach (var entry in CustomFsr4Dlls ?? new List<CustomFsr4DllEntry>())
                {
                    var name = (entry?.Name ?? string.Empty).Trim();
                    var dllPath = (entry?.DllPath ?? string.Empty).Trim();
                    // Keep incomplete/stale rows editable in settings, but don't expose
                    // them as selectable FSR modes until their DLL actually exists.
                    if (name.Length == 0 || !File.Exists(dllPath) ||
                        modes.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    modes.Add(name);
                }

                // Never blank the selector: the current default stays listed even if its files are gone.
                var current = Fsr4DefaultMode;
                if (!string.IsNullOrWhiteSpace(current) && !modes.Any(x => string.Equals(x, current, StringComparison.OrdinalIgnoreCase)))
                    modes.Add(current);
                return modes;
            }
        }

        /// <summary>
        /// True when everything an FSR 4 mode needs is installed, so dropdowns only offer usable modes.
        /// "Off" and custom entries (already filtered by their file) are always usable.
        /// </summary>
        public bool IsFsr4ModeInstalled(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode) || string.Equals(mode, "Off", StringComparison.OrdinalIgnoreCase)) return true;
            const string upscaler = "amd_fidelityfx_upscaler_dx12.dll";
            try
            {
                var variant = Fsr4ShaderOverrideToggler.VariantForMode(mode);
                if (variant != null)
                {
                    var pkg = Fsr4ShaderOverrideToggler.NormalizePackage(Fsr4ShaderOverridePackage);
                    return !string.IsNullOrWhiteSpace(Fsr4ShaderOverrideFolder) &&
                           File.Exists(Path.Combine(Fsr4ShaderOverrideFolder, pkg, variant, upscaler));
                }

                if (Fsr412Toggler.ModelForMode(mode) != null) return Fsr412Toggler.HasDriverFiles(Fsr412Folder);
                if (mode == DittoSrToggler.Mode) return DittoSrToggler.IsInstalled(DittoSrFolder);
                if (HlxFsr4Toggler.IsMode(mode))
                {
                    var full = HlxFsr4Toggler.IsFullMode(mode);
                    if (HlxFsr4Toggler.FindSource(HelixSrFolder, full) != null) return true;
                    // Full lives under the Scaler custom folder after managed install moves it to Builds.
                    try
                    {
                        if (HlxFsr4Toggler.FindSource(HelixSrScalerFolder, full) != null) return true;
                    }
                    catch { }
                    return false;
                }
            }
            catch { return false; }
            return true;
        }

        /// <summary>True when a managed OptiScaler.dll exists for the given channel (not HelixSR).</summary>
        private bool HasOptiScalerChannelBuild(string channel)
        {
            try
            {
                var folder = GetOptiScalerBuildFolder(channel);
                return !string.IsNullOrWhiteSpace(folder) &&
                       !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(folder, "OptiScaler.dll"));
            }
            catch { return false; }
        }

        [DontSerialize]
        public bool HasStableOptiScalerBuild => HasOptiScalerChannelBuild("stable");

        [DontSerialize]
        public bool HasNightlyOptiScalerBuild => HasOptiScalerChannelBuild("nightly");

        [DontSerialize]
        public bool HasDiscordOptiScalerBuild => HasOptiScalerChannelBuild("discord");

        [DontSerialize]
        public bool HasFsr412ExactInstalled => HasCybomanVariantInAnyPackage("exact");

        [DontSerialize]
        public bool HasFsr412LossyInstalled => HasCybomanVariantInAnyPackage("lossy");

        [DontSerialize]
        public bool HasFsr412LiteExactInstalled => HasCybomanVariantInAnyPackage("4.1.2l-exact");

        [DontSerialize]
        public bool HasFsr412LiteLossyInstalled => HasCybomanVariantInAnyPackage("4.1.2l-lossy");

        /// <summary>True when the Cyboman variant is downloaded for any GPU package, not only the one selected right now.</summary>
        private bool HasCybomanVariantInAnyPackage(string variant)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(Fsr4ShaderOverrideFolder)) return false;
                foreach (var package in Fsr4ShaderOverrideToggler.AllPackageFolders)
                    if (File.Exists(Path.Combine(Fsr4ShaderOverrideFolder, package, variant, "amd_fidelityfx_upscaler_dx12.dll"))) return true;
            }
            catch { }
            return false;
        }

        [DontSerialize]
        public bool HasFsr412DriverFilesInstalled
        {
            get { try { return !string.IsNullOrWhiteSpace(Fsr412Folder) && Directory.Exists(Fsr412Folder) && Fsr412Toggler.MissingDriverFiles(Fsr412Folder).Count < Fsr412Toggler.DriverFileNames.Length; } catch { return false; } }
        }

        [DontSerialize]
        public bool HasFsr4XyzInstalled
        {
            get { try { return !string.IsNullOrWhiteSpace(Fsr4XyzFolder) && File.Exists(Path.Combine(Fsr4XyzFolder, "amd_fidelityfx_upscaler_dx12.dll")); } catch { return false; } }
        }

        /// <summary>
        /// HelixSR DLSS can be added to any OptiScaler build (Stable included): all it needs is HelixSR's built helixsr.dll,
        /// not the HelixSR Scaler build.
        /// </summary>
        [DontSerialize]
        public bool CanUseHelixSrDlssAddon
        {
            get
            {
                try { return IsHelixSrScalerInstalled || (!string.IsNullOrWhiteSpace(HelixSrFolder) && HelixSrToggler.FindBuiltRuntimeDll(HelixSrFolder) != null); }
                catch { return false; }
            }
        }

        /// <summary>HelixSR is downloaded (with or without the Scaler); drives the Installed components row.</summary>
        [DontSerialize]
        public bool IsHelixSrAnyInstalled
        {
            get
            {
                try
                {
                    if (IsHelixSrScalerInstalled) return true;
                    var f = HelixSrFolder;
                    if (string.IsNullOrWhiteSpace(f) || !Directory.Exists(f)) return false;
                    return File.Exists(Path.Combine(f, ".optiscaler_helixsr.version")) || HelixSrToggler.FindBuiltRuntimeDll(f) != null
                        || HlxFsr4Toggler.FindSource(f, false) != null || HlxFsr4Toggler.FindSource(f, true) != null;
                }
                catch { return false; }
            }
        }

        [DontSerialize]
        public List<string> AvailableAutomaticUpdateBehaviors { get; } = new List<string>
        {
            "Never", "Check on launch", "Check daily", "Check weekly", "Check monthly", "Check and install on launch"
        };

        [DontSerialize]
        public List<string> AvailableFgInputs { get; } = new List<string>
        {
            "auto", "nofg", "dlssg", "nvngxfg", "fsrfg", "upscaler", "fsrfg30", "xefg"
        };

        [DontSerialize]
        public List<string> AvailableFgOutputs { get; } = new List<string>
        {
            "auto", "nofg", "fsrfg", "xefg", "dlssg"
        };

        [DontSerialize]
        public List<string> AvailableFgNvngxReplacements
        {
            get
            {
                var all = new[] { "auto", "None", "Nukems", "Arturs", "FFX", "Combo", "HelixSR", "HelixSR-FG", AnrFgToggler.ProviderName };
                // Keep the current pick listed so a saved choice never disappears.
                return all.Where(o => string.Equals(o, FgNvngxReplacement, StringComparison.OrdinalIgnoreCase) || IsFgProviderAvailable(o)).ToList();
            }
        }

        private bool IsFgProviderAvailable(string provider)
        {
            if (provider == "Nukems")
                return !string.IsNullOrWhiteSpace(OptiScalerFolder) &&
                       File.Exists(Path.Combine(OptiScalerFolder, "Nukems", "dlssg_to_fsr3_amd_is_better.dll"));
            if (provider == "HelixSR" || provider == "HelixSR-FG") return IsHelixSrAnyInstalled;
            if (provider == AnrFgToggler.ProviderName) return IsAnrFgInstalled;
            return true;
        }

        [DontSerialize]
        public List<string> AvailableShortcutKeys { get; } = new List<string>
        {
            "auto",
            "0x2D (Insert)",
            "0x24 (Home)",
            "0x23 (End)",
            "0x21 (Page Up)",
            "0x22 (Page Down)",
            "0x2E (Delete)",
            "0x70 (F1)",
            "0x71 (F2)",
            "0x72 (F3)",
            "0x73 (F4)",
            "0x74 (F5)",
            "0x75 (F6)",
            "0x76 (F7)",
            "0x77 (F8)",
            "0x78 (F9)",
            "0x79 (F10)",
            "0x7A (F11)",
            "0x7B (F12)",
            "0x08 (Backspace)",
            "-1 (disabled)"
        };

        [DontSerialize]
        private readonly OptiScalerInjectorPlugin plugin;

        [DontSerialize]
        private OptiScalerInjectorSettings editingClone;

        public OptiScalerInjectorSettings()
        {
        }

        public OptiScalerInjectorSettings(OptiScalerInjectorPlugin plugin)
        {
            this.plugin = plugin;

            var saved = plugin.LoadPluginSettings<OptiScalerInjectorSettings>();
            if (saved != null)
            {
                OptiScalerFolder = saved.OptiScalerFolder;
                ProxyDllName = saved.ProxyDllName;
                AutoInjectOnInstall = saved.AutoInjectOnInstall;
                UseReshadeManagerBuild = saved.UseReshadeManagerBuild;
                ShowTopPanelButton = saved.ShowTopPanelButton;
                ShowPopups = saved.ShowPopups;
                ThemePreset = saved.ThemePreset;
                GlassEffect = saved.GlassEffect;
                AutoUpdateOnLaunch = saved.AutoUpdateOnLaunch;
                OptiStableUpdateAvailable = saved.OptiStableUpdateAvailable;
                OptiNightlyUpdateAvailable = saved.OptiNightlyUpdateAvailable;
                HelixSrUpdateAvailable = saved.HelixSrUpdateAvailable;
                AnrFgUpdateAvailable = saved.AnrFgUpdateAvailable;
                CybomanPackagesWithUpdates = saved.CybomanPackagesWithUpdates ?? new List<string>();
                PendingAutomaticGameUpdates = saved.PendingAutomaticGameUpdates ?? new List<Guid>();
                EnableFrameGenByDefault = saved.EnableFrameGenByDefault;
                FgInput = string.IsNullOrWhiteSpace(saved.FgInput) ? "auto" : saved.FgInput;
                FgOutput = string.IsNullOrWhiteSpace(saved.FgOutput) ? "auto" : saved.FgOutput;
                FgNvngxReplacement = string.IsNullOrWhiteSpace(saved.FgNvngxReplacement) ? "auto" : saved.FgNvngxReplacement;
                NotifyOptiScalerUpdate = saved.NotifyOptiScalerUpdate;
                NotifyHelixSrUpdate = saved.NotifyHelixSrUpdate;
                NotifyAnrFgUpdate = saved.NotifyAnrFgUpdate;
                NotifyFsrDllUpdates = saved.NotifyFsrDllUpdates;
                NotifyAutoInjectSuccess = saved.NotifyAutoInjectSuccess;
                NotifyAutoInjectProblems = saved.NotifyAutoInjectProblems;
                LatencyFpsLimit = saved.LatencyFpsLimit;
                LatencyInput = saved.LatencyInput;
                LatencyOutput = saved.LatencyOutput;
                LatencyForceState = saved.LatencyForceState;
                LatencyOverrideVsync = saved.LatencyOverrideVsync;
                LatencyForceVsync = saved.LatencyForceVsync;
                LatencySyncInterval = saved.LatencySyncInterval;
                EnableFakeNvapi = saved.EnableFakeNvapi;
                ForceDisableReflex = saved.ForceDisableReflex;
                EnableReshadeByDefault = saved.EnableReshadeByDefault;
                ForceFsr41ByDefault = saved.ForceFsr41ByDefault;
                ForceFsr4Int8ByDefault = saved.ForceFsr4Int8ByDefault;
                // Compact selector migration. Existing users keep their previous choice;
                // new defaults are only used when no saved value exists.
                if (!string.IsNullOrWhiteSpace(saved.fsr4DefaultMode))
                {
                    Fsr4DefaultMode = saved.fsr4DefaultMode;
                }
                else if (saved.ForceFsr4Int8ByDefault)
                {
                    Fsr4DefaultMode = "Off";
                }
                else if (saved.ForceFsr41ByDefault)
                {
                    Fsr4DefaultMode = "Off";
                }
                else
                {
                    Fsr4DefaultMode = "Off";
                }
                Fsr4Int8DllFolder = saved.Fsr4Int8DllFolder;
                Fsr41LossyDllFolder = saved.Fsr41LossyDllFolder;
                CustomFsr4Dlls = saved.CustomFsr4Dlls ?? new List<CustomFsr4DllEntry>();
                // One-time migration for settings that predate the custom DLL list. The legacy folders are still
                // saved and still exist, so doing this whenever the list is empty brought deleted entries back
                // after every restart or extension update. Once config.json has the list, the list is the truth.
                if (CustomFsr4Dlls.Count == 0 && !SavedConfigHasCustomFsr4List())
                {
                    if (!string.IsNullOrWhiteSpace(saved.Fsr4Int8DllFolder))
                    {
                        var legacy = Path.Combine(saved.Fsr4Int8DllFolder, "amd_fidelityfx_upscaler_dx12.dll");
                        if (!File.Exists(legacy)) legacy = Path.Combine(saved.Fsr4Int8DllFolder, "amd_fidelityfx_dx12.dll");
                        if (File.Exists(legacy)) CustomFsr4Dlls.Add(new CustomFsr4DllEntry { Name = "Manual FSR 4.0.2d", DllPath = legacy });
                    }
                    if (!string.IsNullOrWhiteSpace(saved.Fsr41LossyDllFolder))
                    {
                        var legacy = Path.Combine(saved.Fsr41LossyDllFolder, "amd_fidelityfx_upscaler_dx12.dll");
                        if (!File.Exists(legacy)) legacy = Path.Combine(saved.Fsr41LossyDllFolder, "amd_fidelityfx_dx12.dll");
                        if (File.Exists(legacy)) CustomFsr4Dlls.Add(new CustomFsr4DllEntry { Name = "Manual Lossy FSR 4.1", DllPath = legacy });
                    }
                    NotifyCustomFsr4ModesChanged();
                }
                HelixSrFolder = saved.HelixSrFolder;
                EnableHelixSrByDefault = saved.EnableHelixSrByDefault;
                ForceFsr4Int8OverHelixSr = saved.ForceFsr4Int8OverHelixSr;
                BuildHelixSrPresetK = saved.BuildHelixSrPresetK;
                HelixSrDlssModel = saved.HelixSrDlssModel ?? "E";
                HelixSrDlssModelOverrides = saved.HelixSrDlssModelOverrides != null
                    ? new System.Collections.Generic.Dictionary<System.Guid, string>(saved.HelixSrDlssModelOverrides)
                    : new System.Collections.Generic.Dictionary<System.Guid, string>();
                Fsr4ShaderOverridePackage = saved.Fsr4ShaderOverridePackage; // normalized by the setter (legacy dgpu / igpu ids)
                Fsr4ShaderOverrideVariant = string.IsNullOrWhiteSpace(saved.Fsr4ShaderOverrideVariant) ? "exact" : saved.Fsr4ShaderOverrideVariant;
                if (string.Equals(saved.fsr4DefaultMode, "FSR 4.1.1 Cyboman", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(saved.fsr4DefaultMode, "FSR4 shader perf override", StringComparison.OrdinalIgnoreCase))
                {
                    Fsr4DefaultMode = Fsr4ShaderOverrideToggler.ModeForVariant(Fsr4ShaderOverrideVariant);
                }
                Fsr4XyzVariant = string.IsNullOrWhiteSpace(saved.Fsr4XyzVariant) ? "rdna2" : saved.Fsr4XyzVariant;
                DefaultUpscaler = string.IsNullOrWhiteSpace(saved.DefaultUpscaler) ? "auto" : saved.DefaultUpscaler;
                OptiScalerDownloadChannel = string.IsNullOrWhiteSpace(saved.OptiScalerDownloadChannel) ? "stable" : saved.OptiScalerDownloadChannel;
                if (saved.EnableHelixSrByDefault)
                {
                    // The old "HelixSR backend" default is now the HelixSR Scaler build choice.
                    OptiScalerDownloadChannel = "helixsr";
                    EnableHelixSrByDefault = false;
                }
                CheckForUpdatesAutomatically = string.IsNullOrWhiteSpace(saved.UpdateCheckInterval) ? true : saved.CheckForUpdatesAutomatically;
                UpdateCheckInterval = string.IsNullOrWhiteSpace(saved.UpdateCheckInterval) ? "1 day" : saved.UpdateCheckInterval;
                if (!saved.UpdateIntervalMigrationDone)
                {
                    // Old default was "1 week", which let new releases go unnoticed for days.
                    if (string.Equals(UpdateCheckInterval, "1 week", StringComparison.OrdinalIgnoreCase))
                        UpdateCheckInterval = "1 day";
                }
                UpdateIntervalMigrationDone = true;
                LastUpdateCheckUtcIso = saved.LastUpdateCheckUtcIso ?? string.Empty;
                OverrideSharpnessByDefault = saved.OverrideSharpnessByDefault;
                SharpnessValue = saved.SharpnessValue;
                DisableSplashByDefault = saved.DisableSplashByDefault;
                MenuShortcutKey = string.IsNullOrWhiteSpace(saved.MenuShortcutKey) ? "auto" : saved.MenuShortcutKey;
                PlayniteMenuHotkey = string.IsNullOrWhiteSpace(saved.PlayniteMenuHotkey) ? "None" : saved.PlayniteMenuHotkey;
                GlobalSettingsHotkey = string.IsNullOrWhiteSpace(saved.GlobalSettingsHotkey) ? "None" : saved.GlobalSettingsHotkey;
                FpsShortcutKey = string.IsNullOrWhiteSpace(saved.FpsShortcutKey) ? "auto" : saved.FpsShortcutKey;
                FgShortcutKey = string.IsNullOrWhiteSpace(saved.FgShortcutKey) ? "auto" : saved.FgShortcutKey;
                GameExecutableOverrides = saved.GameExecutableOverrides ?? new Dictionary<Guid, string>();
                ProxyDllOverrides = saved.ProxyDllOverrides ?? new Dictionary<Guid, string>();
                HelixSrOverrides = saved.HelixSrOverrides ?? new Dictionary<Guid, bool>();
                AnrFgOverrides = saved.AnrFgOverrides ?? new Dictionary<Guid, bool>();
                HelixSrFsr4Int8Overrides = saved.HelixSrFsr4Int8Overrides ?? new Dictionary<Guid, bool>();
                Fsr4ModeOverrides = saved.Fsr4ModeOverrides ?? new Dictionary<Guid, string>();
                Fsr4NativeModelOverrides = saved.Fsr4NativeModelOverrides ?? new Dictionary<Guid, string>();
                OptiScalerChannelOverrides = saved.OptiScalerChannelOverrides ?? new Dictionary<Guid, string>();
                // Games the user removed OptiScaler from must stay removed after a Playnite restart.
                AutoInjectOptOut = saved.AutoInjectOptOut;
            }

            // Default managed root is the extension data folder (same idea as ReShade / DXVK Manager).
            EnsureOptiScalerFolder();

            // Keep custom/manual FSR DLLs self-contained with the managed OptiScaler
            // payload. Older settings may still point at Downloads or arbitrary folders;
            // import those files once and update their saved path to the managed copy.
            ImportCustomFsr4DllsIntoManagedFolder();
        }

        private bool SavedConfigHasCustomFsr4List()
        {
            try
            {
                var path = Path.Combine(plugin.GetPluginUserDataPath(), "config.json");
                return File.Exists(path) &&
                       File.ReadAllText(path).IndexOf("\"CustomFsr4Dlls\"", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return true; // when unsure, never resurrect entries the user may have deleted
            }
        }

        public void BeginEdit()
        {
            editingClone = Serialization.GetClone(this);
        }

        public void CancelEdit()
        {
            OptiScalerFolder = editingClone.OptiScalerFolder;
            ProxyDllName = editingClone.ProxyDllName;
            AutoInjectOnInstall = editingClone.AutoInjectOnInstall;
            UseReshadeManagerBuild = editingClone.UseReshadeManagerBuild;
            ShowTopPanelButton = editingClone.ShowTopPanelButton;
            ShowPopups = editingClone.ShowPopups;
            ThemePreset = editingClone.ThemePreset;
            GlassEffect = editingClone.GlassEffect;
            AutoUpdateOnLaunch = editingClone.AutoUpdateOnLaunch;
            OptiStableUpdateAvailable = editingClone.OptiStableUpdateAvailable;
            OptiNightlyUpdateAvailable = editingClone.OptiNightlyUpdateAvailable;
            HelixSrUpdateAvailable = editingClone.HelixSrUpdateAvailable;
            AnrFgUpdateAvailable = editingClone.AnrFgUpdateAvailable;
            CybomanPackagesWithUpdates = editingClone.CybomanPackagesWithUpdates != null
                ? new List<string>(editingClone.CybomanPackagesWithUpdates)
                : new List<string>();
            EnableFrameGenByDefault = editingClone.EnableFrameGenByDefault;
            FgInput = editingClone.FgInput;
            FgOutput = editingClone.FgOutput;
            FgNvngxReplacement = editingClone.FgNvngxReplacement;
            NotifyOptiScalerUpdate = editingClone.NotifyOptiScalerUpdate;
            NotifyHelixSrUpdate = editingClone.NotifyHelixSrUpdate;
            NotifyAnrFgUpdate = editingClone.NotifyAnrFgUpdate;
            NotifyFsrDllUpdates = editingClone.NotifyFsrDllUpdates;
            NotifyAutoInjectSuccess = editingClone.NotifyAutoInjectSuccess;
            NotifyAutoInjectProblems = editingClone.NotifyAutoInjectProblems;
            LatencyFpsLimit = editingClone.LatencyFpsLimit;
            LatencyInput = editingClone.LatencyInput;
            LatencyOutput = editingClone.LatencyOutput;
            LatencyForceState = editingClone.LatencyForceState;
            LatencyOverrideVsync = editingClone.LatencyOverrideVsync;
            LatencyForceVsync = editingClone.LatencyForceVsync;
            LatencySyncInterval = editingClone.LatencySyncInterval;
            EnableFakeNvapi = editingClone.EnableFakeNvapi;
            ForceDisableReflex = editingClone.ForceDisableReflex;
            EnableReshadeByDefault = editingClone.EnableReshadeByDefault;
            ForceFsr41ByDefault = editingClone.ForceFsr41ByDefault;
            ForceFsr4Int8ByDefault = editingClone.ForceFsr4Int8ByDefault;
            Fsr4DefaultMode = editingClone.Fsr4DefaultMode;
            Fsr4Int8DllFolder = editingClone.Fsr4Int8DllFolder;
            Fsr41LossyDllFolder = editingClone.Fsr41LossyDllFolder;
            CustomFsr4Dlls = Serialization.GetClone(editingClone.CustomFsr4Dlls ?? new List<CustomFsr4DllEntry>());
            HelixSrFolder = editingClone.HelixSrFolder;
            EnableHelixSrByDefault = editingClone.EnableHelixSrByDefault;
            ForceFsr4Int8OverHelixSr = editingClone.ForceFsr4Int8OverHelixSr;
            BuildHelixSrPresetK = editingClone.BuildHelixSrPresetK;
            HelixSrDlssModel = editingClone.HelixSrDlssModel ?? "E";
            HelixSrDlssModelOverrides = editingClone.HelixSrDlssModelOverrides != null
                ? new System.Collections.Generic.Dictionary<System.Guid, string>(editingClone.HelixSrDlssModelOverrides)
                : new System.Collections.Generic.Dictionary<System.Guid, string>();
            Fsr4ShaderOverridePackage = editingClone.Fsr4ShaderOverridePackage;
            Fsr4ShaderOverrideVariant = editingClone.Fsr4ShaderOverrideVariant;
            Fsr4XyzVariant = editingClone.Fsr4XyzVariant;
            DefaultUpscaler = editingClone.DefaultUpscaler;
            OptiScalerDownloadChannel = editingClone.OptiScalerDownloadChannel;
            CheckForUpdatesAutomatically = editingClone.CheckForUpdatesAutomatically;
            UpdateCheckInterval = editingClone.UpdateCheckInterval;
            LastUpdateCheckUtcIso = editingClone.LastUpdateCheckUtcIso;
            OverrideSharpnessByDefault = editingClone.OverrideSharpnessByDefault;
            SharpnessValue = editingClone.SharpnessValue;
            DisableSplashByDefault = editingClone.DisableSplashByDefault;
            MenuShortcutKey = editingClone.MenuShortcutKey;
            PlayniteMenuHotkey = editingClone.PlayniteMenuHotkey;
            GlobalSettingsHotkey = editingClone.GlobalSettingsHotkey;
            FpsShortcutKey = editingClone.FpsShortcutKey;
            FgShortcutKey = editingClone.FgShortcutKey;
            GameExecutableOverrides = editingClone.GameExecutableOverrides;
            ProxyDllOverrides = editingClone.ProxyDllOverrides;
            HelixSrOverrides = editingClone.HelixSrOverrides;
            AnrFgOverrides = editingClone.AnrFgOverrides;
            HelixSrFsr4Int8Overrides = editingClone.HelixSrFsr4Int8Overrides;
            Fsr4ModeOverrides = editingClone.Fsr4ModeOverrides;
            Fsr4NativeModelOverrides = editingClone.Fsr4NativeModelOverrides;
            OptiScalerChannelOverrides = editingClone.OptiScalerChannelOverrides;
        }

        public void EndEdit()
        {
            try { ImportCustomFsr4DllsIntoManagedFolder(); }
            catch (Exception) { /* non-fatal — settings still save */ }
            try { plugin.SavePluginSettings(this); }
            catch (Exception) { }
            if (!ShowPopups)
            {
                try { plugin.ClearPopupNotifications(); }
                catch { }
            }
            // Do not rewrite every game's files on the UI thread during Save — that raced
            // game launch and crashed Playnite. Defer to a background/UI-safe pass.
            try { plugin.ScheduleLibraryHelixRefresh(); }
            catch (Exception) { }
        }

        private void ImportCustomFsr4DllsIntoManagedFolder()
        {
            if (string.IsNullOrWhiteSpace(OptiScalerFolder) || CustomFsr4Dlls == null || CustomFsr4Dlls.Count == 0) return;

            var managedRoot = Path.Combine(OptiScalerFolder, "CustomFsr4");
            try { Directory.CreateDirectory(managedRoot); }
            catch { return; }

            foreach (var entry in CustomFsr4Dlls)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.DllPath) || !File.Exists(entry.DllPath)) continue;

                try
                {
                    var source = Path.GetFullPath(entry.DllPath);
                    if (IsPathInside(source, managedRoot)) continue;

                    var safeName = MakeSafeFolderName(entry.Name);
                    if (string.IsNullOrWhiteSpace(safeName)) safeName = "Custom FSR 4";

                    var entryFolder = Path.Combine(managedRoot, safeName);
                    var suffix = 2;
                    while (Directory.Exists(entryFolder) &&
                           !string.Equals(Path.GetDirectoryName(source), Path.GetFullPath(entryFolder), StringComparison.OrdinalIgnoreCase))
                    {
                        entryFolder = Path.Combine(managedRoot, safeName + " " + suffix++);
                    }

                    Directory.CreateDirectory(entryFolder);
                    var destination = Path.Combine(entryFolder, "amd_fidelityfx_upscaler_dx12.dll");
                    File.Copy(source, destination, true);
                    entry.DllPath = destination;
                }
                catch
                {
                    // Keep the original external path if an import fails. VerifySettings
                    // will still report a missing file if that original path later vanishes.
                }
            }
        }

        private static string MakeSafeFolderName(string value)
        {
            var name = (value ?? string.Empty).Trim();
            foreach (var c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Trim().TrimEnd('.');
        }

        private static bool IsPathInside(string path, string root)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
        }

        internal void Persist()
        {
            plugin?.SavePluginSettings(this);
        }

        internal string ApplyLatencyDefaultsToInstalledGames()
        {
            if (plugin == null)
                return "The extension is not attached to Playnite.";
            return plugin.ApplyLatencyDefaultsToInstalledGames();
        }

        internal void PublishUpdateNotifications(ManagedUpdateReport report)
        {
            plugin?.PublishUpdateNotifications(report);
        }

        internal void RecordUpdateAvailability(ManagedUpdateReport report)
        {
            if (report == null) return;
            OptiStableUpdateAvailable = report.OptiStableHasUpdate;
            OptiNightlyUpdateAvailable = report.OptiNightlyHasUpdate;
            HelixSrUpdateAvailable = report.HelixSrHasUpdate;
            AnrFgUpdateAvailable = report.AnrFgHasUpdate;
            CybomanPackagesWithUpdates = report.CybomanPackagesWithUpdate.ToList();
            Persist();
        }

        internal bool IsCybomanPackageUpdateAvailable(string package)
        {
            return !string.IsNullOrWhiteSpace(package) &&
                (CybomanPackagesWithUpdates ?? new List<string>())
                    .Contains(package, StringComparer.OrdinalIgnoreCase);
        }

        internal void ClearUpdateAvailability(bool preserveHelixSr = false)
        {
            OptiStableUpdateAvailable = false;
            OptiNightlyUpdateAvailable = false;
            CybomanPackagesWithUpdates = new List<string>();
            if (!preserveHelixSr) HelixSrUpdateAvailable = false;
            AnrFgUpdateAvailable = false;
            Persist();
        }

        internal void ClearUpdateNotifications(bool preserveHelixSr = false)
        {
            plugin?.ClearUpdateNotifications(preserveHelixSr);
        }

        internal string QueueAutomaticGameRefresh(IEnumerable<string> channels, bool helix, bool fsr402, bool fsr411, IEnumerable<string> cybomanVariants)
        {
            return plugin == null ? "Game refresh unavailable." : plugin.QueueAutomaticGameRefresh(channels, helix, fsr402, fsr411, cybomanVariants);
        }

        internal void ClearAnrFgUpdateNotice()
        {
            AnrFgUpdateAvailable = false;
            Persist();
            plugin?.ClearAnrFgUpdateNotification();
        }

        internal string RefreshAnrFgInGames()
        {
            return plugin == null ? "The extension is not attached to Playnite." : plugin.RefreshAnrFgInGames();
        }

        internal string UpdateInstalledGames(string channelFilter = null)
        {
            if (plugin == null)
                return "The extension is not attached to Playnite.";
            return plugin.UpdateInstalledGames(channelFilter);
        }

        internal List<string> HelixSrGameFolders()
        {
            return plugin == null ? new List<string>() : plugin.HelixSrGameFolders();
        }

        internal string UpdateHelixSrInstalledGames()
        {
            if (plugin == null)
                return "The extension is not attached to Playnite.";
            return plugin.UpdateHelixSrInstalledGames();
        }

        internal string RemoveHelixSrInstalledGames()
        {
            if (plugin == null)
                return "The extension is not attached to Playnite.";
            return plugin.RemoveHelixSrInstalledGames();
        }

        public string GetOptiScalerChannelForGame(Guid gameId)
        {
            if (OptiScalerChannelOverrides.TryGetValue(gameId, out var channel) && !string.IsNullOrWhiteSpace(channel))
                return channel.Trim().ToLowerInvariant();
            return OptiScalerDownloadChannel;
        }

        public void SetOptiScalerChannelForGame(Guid gameId, string channel)
        {
            var normalized = string.IsNullOrWhiteSpace(channel) ? OptiScalerDownloadChannel : channel.Trim().ToLowerInvariant();
            if (string.Equals(normalized, OptiScalerDownloadChannel, StringComparison.OrdinalIgnoreCase))
                OptiScalerChannelOverrides.Remove(gameId);
            else
                OptiScalerChannelOverrides[gameId] = normalized;
            plugin?.SavePluginSettings(this);
        }

        /// <summary>
        /// Playnite ExtensionsData\{plugin-id} — all managed OptiScaler / HelixSR / FSR installs live under this.
        /// </summary>
        public string GetManagedRoot()
        {
            try
            {
                var path = plugin?.GetPluginUserDataPath();
                if (!string.IsNullOrWhiteSpace(path))
                    return path;
            }
            catch { }
            return OptiScalerFolder ?? string.Empty;
        }

        /// <summary>
        /// Always points <see cref="OptiScalerFolder"/> at Playnite ExtensionsData\{plugin-id}
        /// (same as ReShade / DXVK Manager). Creates the folder. Migrates away from old custom paths
        /// like C:\Games\OptiScaler so installs never land outside extension data.
        /// </summary>
        public string EnsureOptiScalerFolder()
        {
            var root = GetManagedRoot();
            if (string.IsNullOrWhiteSpace(root))
                return OptiScalerFolder ?? string.Empty;

            try { Directory.CreateDirectory(root); } catch { }

            if (!string.Equals(OptiScalerFolder, root, StringComparison.OrdinalIgnoreCase))
            {
                OptiScalerFolder = root;
                try { plugin?.SavePluginSettings(this); } catch { }
            }

            return OptiScalerFolder;
        }

        /// <summary>Default layout under extension data for a named FSR package folder.</summary>
        public string DefaultFsrPackageFolder(string packageName)
        {
            var root = EnsureOptiScalerFolder();
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(packageName))
                return string.Empty;
            return Path.Combine(root, "FSR", packageName);
        }

        public string GetOptiScalerBuildFolder(string channel)
        {
            EnsureOptiScalerFolder();
            if (string.IsNullOrWhiteSpace(OptiScalerFolder)) return string.Empty;
            var normalized = string.IsNullOrWhiteSpace(channel) ? OptiScalerDownloadChannel : channel.Trim().ToLowerInvariant();
            // The HelixSR Scaler is kept in Builds\\helixsr-scaler.
            if (string.Equals(normalized, "helixsr", StringComparison.OrdinalIgnoreCase))
                return HelixSrScalerFolder;
            return Path.Combine(OptiScalerFolder, "Builds", normalized);
        }

        [DontSerialize]
        public string CurrentOptiScalerBuildText
        {
            get
            {
                var folder = GetOptiScalerBuildFolder(OptiScalerDownloadChannel);
                var marker = string.Empty;
                try
                {
                    var markerPath = Path.Combine(folder ?? string.Empty, ".optiscaler_source.version");
                    if (File.Exists(markerPath)) marker = File.ReadAllText(markerPath).Trim();
                }
                catch { }
                if (!string.IsNullOrWhiteSpace(marker)) return "Current build: " + marker;
                if (!string.IsNullOrWhiteSpace(folder) && !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(folder, "OptiScaler.dll")))
                    return "Current build: installed";
                var legacy = OptiScalerFolder;
                return !string.IsNullOrWhiteSpace(legacy) && !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(legacy, "OptiScaler.dll"))
                    ? "Current build: installed" : "Current build: not installed";
            }
        }

        public string GetOptiScalerFolderForGame(Guid gameId)
        {
            var channel = GetOptiScalerChannelForGame(gameId);
            var managed = GetOptiScalerBuildFolder(channel);
            if (!string.IsNullOrWhiteSpace(managed) && Directory.Exists(managed) &&
                !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(managed, "OptiScaler.dll")))
                return managed;

            // The HelixSR Scaler must always come from HelixSR\helixsr-scaler. Never fall back to the
            // manually set OptiScaler folder for it: that is a plain OptiScaler build without the
            // Scaler and performs worse. Returning the scaler folder lets the caller report it missing.
            if (string.Equals(channel, "helixsr", StringComparison.OrdinalIgnoreCase))
                return managed;

            // Do not fall back to the legacy/root OptiScalerFolder (or stable) when a
            // non-default channel build was deleted or is missing. The game stays on its
            // chosen channel; the caller will surface "build not found" instead of
            // silently injecting a different OptiScaler.
            // Only use the single-folder legacy path when the game is already on the
            // global default channel (or has no override) so old single-folder installs
            // keep working.
            var isDefaultChannel = string.Equals(channel, OptiScalerDownloadChannel, StringComparison.OrdinalIgnoreCase);
            if (isDefaultChannel &&
                Directory.Exists(OptiScalerFolder) &&
                !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(OptiScalerFolder, "OptiScaler.dll")))
                return OptiScalerFolder;

            return managed;
        }

        public string GetProxyOverride(Guid gameId)
        {
            return ProxyDllOverrides.TryGetValue(gameId, out var name) && !string.IsNullOrWhiteSpace(name)
                ? name
                : null;
        }

        public void SetProxyOverride(Guid gameId, string proxyName)
        {
            if (string.IsNullOrWhiteSpace(proxyName))
            {
                ProxyDllOverrides.Remove(gameId);
            }
            else
            {
                ProxyDllOverrides[gameId] = proxyName;
            }

            plugin?.SavePluginSettings(this);
        }

        /// <summary>
        /// Whether HelixSR DLSS (Scaler) should be wired into this game.
        /// Independent of the OptiScaler channel: can sit on stable / nightly / discord,
        /// or come bundled when the game uses the HelixSR Scaler Opti build.
        /// </summary>
        public bool GetHelixSrForGame(Guid gameId)
        {
            // FSR 4 INT8 mode is the primary switch for the HelixSR DLSS add-on on non-HelixSR
            // Opti builds. An explicit non-HelixSR-DLSS mode always wins over a stale HelixSrOverrides flag.
            if (Fsr4ModeOverrides != null &&
                Fsr4ModeOverrides.TryGetValue(gameId, out var fsrMode) &&
                !string.IsNullOrWhiteSpace(fsrMode))
            {
                if (string.Equals(fsrMode, "HelixSR DLSS", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (!string.Equals(fsrMode, "Off", StringComparison.OrdinalIgnoreCase))
                {
                    // HLX FSR 4 / INT8 / etc. — not HelixSR DLSS. Only the HelixSR Opti channel still needs it.
                    return string.Equals(GetOptiScalerChannelForGame(gameId), "helixsr", StringComparison.OrdinalIgnoreCase);
                }
            }

            if (HelixSrOverrides != null && HelixSrOverrides.TryGetValue(gameId, out var explicitChoice))
                return explicitChoice;

            // No explicit preference yet: the HelixSR Scaler Opti channel always needs HelixSR files.
            return string.Equals(GetOptiScalerChannelForGame(gameId), "helixsr", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Saves the HelixSR DLSS preference only. Does not change the OptiScaler channel —
        /// HelixSR is an add-on that can ride on any Opti build.
        /// </summary>
        public void SetHelixSrForGame(Guid gameId, bool enabled)
        {
            if (HelixSrOverrides == null)
                HelixSrOverrides = new Dictionary<Guid, bool>();
            HelixSrOverrides[gameId] = enabled;
            try { plugin?.SavePluginSettings(this); } catch { }
        }

        public string GetFsr4ModeForGame(Guid gameId)
        {
            var mode = Fsr4ModeOverrides.TryGetValue(gameId, out var savedMode) && !string.IsNullOrWhiteSpace(savedMode)
                ? savedMode
                : Fsr4DefaultMode;
            if (string.Equals(mode, "FSR 4.1.1 Cyboman", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "FSR4 shader perf override", StringComparison.OrdinalIgnoreCase))
            {
                return Fsr4ShaderOverrideToggler.ModeForVariant(Fsr4ShaderOverrideVariant);
            }
            if (string.Equals(mode, "FSR 4.1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "Lossy FSR 4.1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "FSR 4.0.2d", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "FSR 4.1.1b", StringComparison.OrdinalIgnoreCase))
            {
                return "Off";
            }
            return mode;
        }

        public void SetFsr4ModeForGame(Guid gameId, string mode)
        {
            Fsr4ModeOverrides[gameId] = string.IsNullOrWhiteSpace(mode) ? "Off" : mode;
            plugin?.SavePluginSettings(this);
        }

        public static string NormalizeShortcutKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "auto";
            }

            var trimmed = value.Trim();
            var spaceIdx = trimmed.IndexOf(' ');
            if (spaceIdx > 0)
            {
                trimmed = trimmed.Substring(0, spaceIdx);
            }

            return string.IsNullOrWhiteSpace(trimmed) ? "auto" : trimmed;
        }

        public bool VerifySettings(out List<string> errors)
        {
            return VerifySettings(out errors, string.Equals(OptiScalerDownloadChannel, "helixsr", StringComparison.OrdinalIgnoreCase));
        }

        internal bool VerifySettings(out List<string> errors, bool validateHelixSr)
        {
            errors = new List<string>();

            if (string.IsNullOrWhiteSpace(OptiScalerFolder) || !Directory.Exists(OptiScalerFolder))
            {
                errors.Add("OptiScaler folder is not set or does not exist.");
            }
            else
            {
                var legacyOk = !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(OptiScalerFolder, "OptiScaler.dll"));
                var buildsRoot = Path.Combine(OptiScalerFolder, "Builds");
                var managedOk = Directory.Exists(buildsRoot) && Directory.GetDirectories(buildsRoot)
                    .Any(d => !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(d, "OptiScaler.dll")));
                if (!legacyOk && !managedOk)
                {
                    errors.Add("No managed OptiScaler build is installed. Download/install Stable, Nightly, or Discord/Custom first.");
                }
            }

            // Optional FSR 4.0.2 INT8 folder: a missing path must not block saving other settings.
            // Clear the stale path so the UI and later checks treat it as unset.
            if (!string.IsNullOrWhiteSpace(Fsr4Int8DllFolder) && !Directory.Exists(Fsr4Int8DllFolder))
            {
                Fsr4Int8DllFolder = string.Empty;
            }


            var seenCustomNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reservedFsrNames = new HashSet<string>(new[] { "Off", Fsr4Int8Toggler.ModeNative, "FSR 4.1", "Lossy FSR 4.1", Fsr4ShaderOverrideToggler.ModeExact, Fsr4ShaderOverrideToggler.ModeLossy, Fsr4ShaderOverrideToggler.ModeLiteExact, Fsr4ShaderOverrideToggler.ModeLiteLossy, Fsr4ShaderOverrideToggler.ModeLossy2, Fsr412Toggler.ModeRdna2, Fsr412Toggler.ModeLite, HlxFsr4Toggler.Mode, HlxFsr4Toggler.ModeFull, DittoSrToggler.Mode }, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in CustomFsr4Dlls ?? new List<CustomFsr4DllEntry>())
            {
                var name = (entry?.Name ?? string.Empty).Trim();
                var path = (entry?.DllPath ?? string.Empty).Trim();
                if (name.Length == 0)
                {
                    errors.Add("A custom FSR 4 DLL entry has no name.");
                    continue;
                }
                if (reservedFsrNames.Contains(name))
                    errors.Add($"Custom FSR 4 DLL name '{name}' conflicts with a built-in mode name.");
                if (!seenCustomNames.Add(name))
                    errors.Add($"Custom FSR 4 DLL name '{name}' is duplicated.");
                // Missing DLLs do not invalidate all extension settings. Keep the row
                // editable so the user can browse to/re-import the file later; unavailable
                // entries are omitted from the global/per-game mode selectors until valid.
            }

            if (validateHelixSr)
            {
                if (string.IsNullOrWhiteSpace(HelixSrFolder) || !Directory.Exists(HelixSrFolder))
                {
                    errors.Add("HelixSR is enabled but its release folder is not set or does not exist.");
                }
                else
                {
                    var ngxRuntime = File.Exists(Path.Combine(HelixSrFolder, "nvngx.dll")) &&
                                     File.Exists(Path.Combine(HelixSrFolder, "manual-install", "dxgi.dll"));
                    var legacyRuntime = File.Exists(Path.Combine(HelixSrFolder, "amd_fidelityfx_dx12.dll")) ||
                                        File.Exists(Path.Combine(HelixSrFolder, "amd_fidelityfx_upscaler_dx12.dll"));
                    var builtRuntime = HelixSrToggler.FindBuiltRuntimeDll(HelixSrFolder) != null;
                    if (!ngxRuntime && !legacyRuntime && !builtRuntime)
                    {
                        errors.Add("HelixSR setup is incomplete. Run the managed HelixSR update/install action and complete helixsr-setup.bat.");
                    }
                    else if (legacyRuntime && !HelixSrToggler.HasBuiltNetwork(HelixSrFolder))
                    {
                        errors.Add("HelixSR setup is incomplete. Run the HelixSR update/install action so the network is built locally.");
                    }
                    else if (!IsHelixSrScalerInstalled)
                    {
                        errors.Add("The HelixSR Scaler comes with HelixSR: install or update HelixSR first so its setup can build the network.");
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(ProxyDllName))
            {
                errors.Add("Proxy DLL name cannot be empty.");
            }

            if (string.IsNullOrWhiteSpace(DefaultUpscaler))
            {
                errors.Add("Default upscaler cannot be empty (use \"auto\" to leave it unset).");
            }

            if (SharpnessValue < 0.0 || SharpnessValue > 1.0)
            {
                errors.Add("Sharpness value must be between 0.0 and 1.0.");
            }

            return errors.Count == 0;
        }
    }
}
