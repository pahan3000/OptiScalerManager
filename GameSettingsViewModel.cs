using OptiScalerInjector.Services;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;

namespace OptiScalerInjector
{
    public class GameSettingsViewModel : ObservableObject
    {
        private const string UseGlobalDefaultLabel = "(use global default)";
        /// <summary>FSR 4 INT8 mode entry that enables HelixSR DLSS on non-HelixSR Opti builds.</summary>
        public const string HelixSrDlssMode = "HelixSR DLSS";

        private readonly OptiScalerInjectorPlugin plugin;
        private string cachedTargetFolder;
        private bool targetFolderResolved;

        public Game Game { get; }

        /// <summary>
        /// Resolves the inject folder once per window open; reuse across all Refresh* calls
        /// so opening the per-game menu does not re-scan the install tree a dozen times.
        /// </summary>
        private string TargetFolder
        {
            get
            {
                if (!targetFolderResolved)
                {
                    cachedTargetFolder = plugin.ResolveTargetFolder(Game);
                    targetFolderResolved = true;
                }
                return cachedTargetFolder;
            }
        }

        private void InvalidateTargetFolder()
        {
            targetFolderResolved = false;
            cachedTargetFolder = null;
        }

        public string GameName => Game.Name;

        public string TargetFolderDisplay
        {
            get
            {
                var folder = TargetFolder;
                var chosen = plugin.Settings.GetGameExecutableOverride(Game.Id);
                if (string.IsNullOrWhiteSpace(folder))
                    return !string.IsNullOrWhiteSpace(chosen)
                        ? "Selected location is missing. Choose the folder again."
                        : "Not determined. Choose the injection folder.";
                return folder;
            }
        }

        private bool IsOptiScalerInjected => FileInjector.FolderLooksInjected(TargetFolder);

        public System.Windows.Visibility InjectButtonVisibility => IsOptiScalerInjected
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;

        public System.Windows.Visibility RemoveButtonVisibility => IsOptiScalerInjected
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;

        private void RefreshInjectionButtonVisibility()
        {
            OnPropertyChanged(nameof(InjectButtonVisibility));
            OnPropertyChanged(nameof(RemoveButtonVisibility));
        }

        private void RefreshTargetSelection()
        {
            InvalidateTargetFolder();
            OnPropertyChanged(nameof(TargetFolderDisplay));
            RefreshInjectionButtonVisibility();
            RefreshReshadeState();
            RefreshFsrModelState();
            RefreshFakeNvapiState();
            RefreshForceReflexState();
            RefreshHelixSrState();
            RefreshFsr4ShaderOverrideState();
            RefreshFsr4XyzState();
            RefreshFrameGenState();
            RefreshPresetOverrideState();
            RefreshLatencyState();
        }


        public List<string> OptiScalerVersionOptions { get; } = new List<string> { "Stable", "Nightly", "Discord / Custom" };

        private const string HelixSrVersionLabel = "HelixSR Scaler";

        private static string VersionLabelForChannel(string channel)
        {
            return string.Equals(channel, "nightly", StringComparison.OrdinalIgnoreCase) ? "Nightly"
                : string.Equals(channel, "discord", StringComparison.OrdinalIgnoreCase) ? "Discord / Custom"
                : string.Equals(channel, "helixsr", StringComparison.OrdinalIgnoreCase) ? HelixSrVersionLabel
                : "Stable";
        }

        private static string ChannelForVersionLabel(string label)
        {
            return label.StartsWith("Nightly", StringComparison.OrdinalIgnoreCase) ? "nightly"
                : label.StartsWith("Discord", StringComparison.OrdinalIgnoreCase) ? "discord"
                : label.StartsWith("HelixSR", StringComparison.OrdinalIgnoreCase) ? "helixsr"
                : "stable";
        }
        private bool suppressOptiScalerVersionApply;
        private string selectedOptiScalerVersion = "Stable";
        public string SelectedOptiScalerVersion
        {
            get => selectedOptiScalerVersion;
            set
            {
                var v = string.IsNullOrWhiteSpace(value) ? "Stable" : value;
                if (selectedOptiScalerVersion == v) return;
                selectedOptiScalerVersion = v;
                OnPropertyChanged(nameof(SelectedOptiScalerVersion));
                if (!suppressOptiScalerVersionApply)
                {
                    var channel = ChannelForVersionLabel(v);
                    if (plugin.SwitchOptiScalerChannelForGame(Game, channel, showDialogs: true))
                    {
                        plugin.Settings.SetOptiScalerChannelForGame(Game.Id, channel);
                        RefreshForceFsr4Int8OverHelixSrState();
                        OnPropertyChanged(nameof(ShowFakeNvapiSettings));
                    }
                    else
                    {
                        suppressOptiScalerVersionApply = true;
                        var current = plugin.Settings.GetOptiScalerChannelForGame(Game.Id);
                        selectedOptiScalerVersion = VersionLabelForChannel(current);
                        OnPropertyChanged(nameof(SelectedOptiScalerVersion));
                        suppressOptiScalerVersionApply = false;
                    }
                }
            }
        }

        public List<string> ProxyOptions { get; }

        private string selectedProxyOption;
        public string SelectedProxyOption
        {
            get => selectedProxyOption;
            set
            {
                var next = string.IsNullOrWhiteSpace(value) ? UseGlobalDefaultLabel : value;
                if (string.Equals(selectedProxyOption, next, StringComparison.OrdinalIgnoreCase)) return;
                if (!plugin.SetProxyDllForGame(Game, next, showDialogs: true))
                {
                    OnPropertyChanged(nameof(SelectedProxyOption));
                    return;
                }
                SetValue(ref selectedProxyOption, next);
            }
        }

        private string reshadeStateText;
        public string ReshadeStateText
        {
            get => reshadeStateText;
            private set => SetValue(ref reshadeStateText, value);
        }

        private bool isReshadeOn;
        public bool IsReshadeOn
        {
            get => isReshadeOn;
            private set => SetValue(ref isReshadeOn, value);
        }

        private bool isReshadeToggleEnabled;
        public bool IsReshadeToggleEnabled
        {
            get => isReshadeToggleEnabled;
            private set => SetValue(ref isReshadeToggleEnabled, value);
        }

        private string fsr41StateText;
        public string Fsr41StateText
        {
            get => fsr41StateText;
            private set => SetValue(ref fsr41StateText, value);
        }

        private bool isFsr41On;
        public bool IsFsr41On
        {
            get => isFsr41On;
            private set => SetValue(ref isFsr41On, value);
        }

        private bool isFsr41ToggleEnabled;
        public bool IsFsr41ToggleEnabled
        {
            get => isFsr41ToggleEnabled;
            private set => SetValue(ref isFsr41ToggleEnabled, value);
        }

        private bool isFsr41LossyOn;
        public bool IsFsr41LossyOn
        {
            get => isFsr41LossyOn;
            private set => SetValue(ref isFsr41LossyOn, value);
        }

        private bool isFsr41LossyToggleEnabled;
        public bool IsFsr41LossyToggleEnabled
        {
            get => isFsr41LossyToggleEnabled;
            private set => SetValue(ref isFsr41LossyToggleEnabled, value);
        }

        private string fsr4Int8StateText;
        public string Fsr4Int8StateText
        {
            get => fsr4Int8StateText;
            private set => SetValue(ref fsr4Int8StateText, value);
        }

        private bool isFsr4Int8On;
        public bool IsFsr4Int8On
        {
            get => isFsr4Int8On;
            private set => SetValue(ref isFsr4Int8On, value);
        }

        private bool isFsr4Int8ToggleEnabled;
        public bool IsFsr4Int8ToggleEnabled
        {
            get => isFsr4Int8ToggleEnabled;
            private set => SetValue(ref isFsr4Int8ToggleEnabled, value);
        }

        private string fakeNvapiStateText;
        public string FakeNvapiStateText
        {
            get => fakeNvapiStateText;
            private set => SetValue(ref fakeNvapiStateText, value);
        }

        private bool isFakeNvapiOn;
        public bool IsFakeNvapiOn
        {
            get => isFakeNvapiOn;
            private set => SetValue(ref isFakeNvapiOn, value);
        }

        private bool isFakeNvapiToggleEnabled;
        public bool IsFakeNvapiToggleEnabled
        {
            get => isFakeNvapiToggleEnabled;
            private set => SetValue(ref isFakeNvapiToggleEnabled, value);
        }

        private string forceReflexStateText;
        public string ForceReflexStateText
        {
            get => forceReflexStateText;
            private set => SetValue(ref forceReflexStateText, value);
        }

        private bool isForceReflexOn;
        public bool IsForceReflexOn
        {
            get => isForceReflexOn;
            private set => SetValue(ref isForceReflexOn, value);
        }

        private bool isForceReflexToggleEnabled;
        public bool IsForceReflexToggleEnabled
        {
            get => isForceReflexToggleEnabled;
            private set => SetValue(ref isForceReflexToggleEnabled, value);
        }

        private bool isHelixSrEnabled;
        public bool IsHelixSrEnabled
        {
            get => isHelixSrEnabled;
            private set => SetValue(ref isHelixSrEnabled, value);
        }

        private bool isForceFsr4Int8OverHelixSr;
        public bool IsForceFsr4Int8OverHelixSr
        {
            get => isForceFsr4Int8OverHelixSr;
            private set => SetValue(ref isForceFsr4Int8OverHelixSr, value);
        }

        private bool showForceFsr4Int8OverHelixSr;
        public bool ShowForceFsr4Int8OverHelixSr
        {
            get => showForceFsr4Int8OverHelixSr;
            private set => SetValue(ref showForceFsr4Int8OverHelixSr, value);
        }

                public ICommand ToggleForceFsr4Int8OverHelixSrCommand { get; }

        public System.Collections.Generic.List<string> HelixSrDlssModelOptions { get; } =
            new System.Collections.Generic.List<string> { "E", "K" };

        private string helixSrDlssModel = "E";
        public string HelixSrDlssModel
        {
            get => helixSrDlssModel;
            set
            {
                var n = OptiScalerInjectorSettings.NormalizeHelixSrDlssModel(value);
                if (string.Equals(helixSrDlssModel, n, StringComparison.Ordinal)) return;
                var previous = helixSrDlssModel;
                SetValue(ref helixSrDlssModel, n);
                plugin.Settings.SetHelixSrDlssModelForGame(Game.Id, n);
                try
                {
                    var folder = TargetFolder;
                    if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(Path.Combine(folder, "HelixSR")))
                        HelixSrToggler.ApplyDlssModel(folder, n, plugin.Settings.HelixSrFolder);
                }
                catch (Exception ex)
                {
                    // Roll back UI if apply failed (e.g. Preset K not built).
                    helixSrDlssModel = previous;
                    OnPropertyChanged(nameof(HelixSrDlssModel));
                    try
                    {
                        plugin.ShowPopupErrorMessage(
                            "Could not apply HelixSR DLSS model \"" + n + "\":\n" + ex.Message,
                            "OptiScaler Manager");
                    }
                    catch { }
                }
            }
        }

        private bool showHelixSrDlssModel;
        public bool ShowHelixSrDlssModel
        {
            get => showHelixSrDlssModel;
            private set => SetValue(ref showHelixSrDlssModel, value);
        }

        private bool IsHelixSrOptiChannel()
        {
            return string.Equals(
                plugin.Settings.GetOptiScalerChannelForGame(Game.Id), "helixsr", StringComparison.OrdinalIgnoreCase);
        }

        private void RefreshHelixSrDlssModelState()
        {
            // Model E/K only when "HelixSR DLSS" is selected in FSR 4 INT8 mode, or the game
            // uses the HelixSR Scaler Opti channel (HelixSR is inherent there).
            // Do not key off GetHelixSrForGame alone — that kept the row visible after mode=Off.
            ShowHelixSrDlssModel =
                IsHelixSrOptiChannel() ||
                string.Equals(SelectedFsr4Mode, HelixSrDlssMode, StringComparison.OrdinalIgnoreCase);
            var saved = plugin.Settings.GetHelixSrDlssModel(Game.Id);
            // When no per-game preference exists, the game INI is the source of truth.
            // This keeps existing K selections from being reset to the global default E.
            if (!plugin.Settings.HasHelixSrDlssModelOverride(Game.Id) &&
                HelixSrToggler.TryGetDlssModel(TargetFolder, out var configuredModel))
                saved = configuredModel;
            if (!string.Equals(helixSrDlssModel, saved, StringComparison.Ordinal))
            {
                helixSrDlssModel = saved;
                OnPropertyChanged(nameof(HelixSrDlssModel));
            }
        }

        private void RebuildFsr4ModeOptions()
        {
            if (Fsr4ModeOptions == null) return;
            Fsr4ModeOptions.Clear();
            foreach (var m in plugin.Settings.AvailableFsr4Modes)
                Fsr4ModeOptions.Add(m);

            // HelixSR DLSS lives in this dropdown for every Opti build except the HelixSR Scaler channel.
            if (!IsHelixSrOptiChannel() && plugin.Settings.IsHelixSrAnyInstalled)
            {
                if (!Fsr4ModeOptions.Any(x => string.Equals(x, HelixSrDlssMode, StringComparison.OrdinalIgnoreCase)))
                {
                    var offIdx = Fsr4ModeOptions.FindIndex(x => string.Equals(x, "Off", StringComparison.OrdinalIgnoreCase));
                    if (offIdx >= 0) Fsr4ModeOptions.Insert(offIdx + 1, HelixSrDlssMode);
                    else Fsr4ModeOptions.Insert(0, HelixSrDlssMode);
                }
            }
            else
            {
                Fsr4ModeOptions.RemoveAll(x => string.Equals(x, HelixSrDlssMode, StringComparison.OrdinalIgnoreCase));
            }

            OnPropertyChanged(nameof(Fsr4ModeOptions));
        }

        private void RefreshForceFsr4Int8OverHelixSrState()
        {
            var targetFolder = TargetFolder;
            // This control belongs only to games using the HelixSR Scaler build.
            ShowForceFsr4Int8OverHelixSr = IsHelixSrOptiChannel();
            RefreshHelixSrDlssModelState();

            // Only the explicit Force toggle marker (or the saved preference). Do not infer from
            // Dx*Upscaler=ffx/fsr31 — selecting HLX FSR 4 / FSR 4.0.2d sets those without enabling Force.
            if (!string.IsNullOrWhiteSpace(targetFolder) && HelixSrToggler.IsScalerMode(targetFolder)
                && HelixSrToggler.GetFsr4Int8Priority(targetFolder))
            {
                IsForceFsr4Int8OverHelixSr = true;
            }
            else
            {
                IsForceFsr4Int8OverHelixSr = plugin.Settings.GetForceFsr4Int8OverHelixSr(Game.Id);
            }
        }

        private bool isHelixSrToggleEnabled;
        public bool IsHelixSrToggleEnabled
        {
            get => isHelixSrToggleEnabled;
            private set => SetValue(ref isHelixSrToggleEnabled, value);
        }

        private bool isFsr4XyzOn;
        public bool IsFsr4XyzOn { get => isFsr4XyzOn; private set => SetValue(ref isFsr4XyzOn, value); }
        private bool isFsr4XyzToggleEnabled;
        public bool IsFsr4XyzToggleEnabled { get => isFsr4XyzToggleEnabled; private set => SetValue(ref isFsr4XyzToggleEnabled, value); }

        private bool isFsr4ShaderOverrideOn;
        public bool IsFsr4ShaderOverrideOn
        {
            get => isFsr4ShaderOverrideOn;
            private set => SetValue(ref isFsr4ShaderOverrideOn, value);
        }

        private bool isFsr4ShaderOverrideToggleEnabled;
        public bool IsFsr4ShaderOverrideToggleEnabled
        {
            get => isFsr4ShaderOverrideToggleEnabled;
            private set => SetValue(ref isFsr4ShaderOverrideToggleEnabled, value);
        }

        public List<string> Fsr4ModeOptions { get; }
        private void RestoreFsr4ModeSelection()
        {
            // ComboBox may still be transferring the attempted value to the source;
            // notify after that transfer finishes so a rejected choice is visibly reverted.
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null)
                dispatcher.BeginInvoke(new Action(() => OnPropertyChanged(nameof(SelectedFsr4Mode))));
            else
                OnPropertyChanged(nameof(SelectedFsr4Mode));
        }

        // ---- FSR 4 model (INT8 / RDNA 2 / Lite), shown while the "FSR 4" mode is selected ----
        public List<string> Fsr4NativeModelOptions { get; } = new List<string>(Fsr4Int8Toggler.NativeModels);
        public bool ShowFsr4NativeModel => string.Equals(selectedFsr4Mode, Fsr4Int8Toggler.ModeNative, StringComparison.OrdinalIgnoreCase);
        private bool suppressFsr4NativeModelApply;
        private string selectedFsr4NativeModel = Fsr4Int8Toggler.NativeModelInt8;
        public string SelectedFsr4NativeModel
        {
            get => selectedFsr4NativeModel;
            set
            {
                var v = Fsr4Int8Toggler.NormalizeNativeModel(value);
                if (selectedFsr4NativeModel == v) return;
                selectedFsr4NativeModel = v;
                OnPropertyChanged(nameof(SelectedFsr4NativeModel));
                if (suppressFsr4NativeModelApply) return;
                plugin.Settings.SetFsr4NativeModelForGame(Game.Id, v);
                if (ShowFsr4NativeModel) ApplyFsr4Mode(Fsr4Int8Toggler.ModeNative);
            }
        }

        private void SyncFsr4NativeModelFromGame()
        {
            string model = plugin.Settings.GetFsr4NativeModelForGame(Game.Id);
            var folder = TargetFolder;
            if (ShowFsr4NativeModel && !string.IsNullOrWhiteSpace(folder) &&
                System.IO.File.Exists(System.IO.Path.Combine(folder, "OptiScaler.ini")) &&
                Fsr4Int8Toggler.GetModelState(folder) == Fsr4ModelState.Fsr41Forced)
                model = Fsr4Int8Toggler.GetNativeModel(folder); // what the ini actually forces wins
            suppressFsr4NativeModelApply = true;
            SelectedFsr4NativeModel = model;
            suppressFsr4NativeModelApply = false;
        }

        private bool suppressFsr4ModeApply;
        private string selectedFsr4Mode = "Off";
        public string SelectedFsr4Mode
        {
            get => selectedFsr4Mode;
            set
            {
                var v = string.IsNullOrWhiteSpace(value) ? "Off" : value;
                if (selectedFsr4Mode == v) return;
                if (!suppressFsr4ModeApply && string.Equals(v, HelixSrDlssMode, StringComparison.OrdinalIgnoreCase))
                {
                    var channel = plugin.Settings.GetOptiScalerChannelForGame(Game.Id);
                    if (!plugin.Settings.CanUseHelixSrDlssAddon)
                    {
                        plugin.ShowPopupMessage(
                            "HelixSR DLSS is not built yet. The HelixSR download only ships HLX FSR 4 ready to use; HLX DLSS's network is built on your PC by HelixSR's setup (it needs a one-time NVIDIA DLSS download).\n\n" +
                            "Open Settings > Downloads > FSR 4 INT8 > HelixSR and press Verify (or Update) to build it, then pick HelixSR DLSS again.",
                            "OptiScaler Manager — HelixSR DLSS");
                        RestoreFsr4ModeSelection();
                        return;
                    }
                    if (!string.Equals(channel, "helixsr", StringComparison.OrdinalIgnoreCase) &&
                        System.Windows.MessageBox.Show(
                            "HelixSR DLSS runs through this OptiScaler build's DLSS library hook. It works best on the HelixSR Scaler build, but Stable and Nightly can use it too.\n\nContinue?",
                            "OptiScaler Manager — HelixSR compatibility", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) != System.Windows.MessageBoxResult.Yes)
                    {
                        RestoreFsr4ModeSelection();
                        return;
                    }
                }
                selectedFsr4Mode = v;
                OnPropertyChanged(nameof(SelectedFsr4Mode));
                OnPropertyChanged(nameof(ShowFsr4NativeModel));
                if (!suppressFsr4ModeApply)
                {
                    plugin.Settings.SetFsr4ModeForGame(Game.Id, v);
                    ApplyFsr4Mode(v);
                }
                RefreshHelixSrDlssModelState();
                RefreshForceFsr4Int8OverHelixSrState();
            }
        }

        // ---- Frame generation (per-game OptiScaler.ini [FrameGen]) ----
        // One list instead of FG input / output / Nvngx replacement; "Custom" shows those three.
        private const string FgOff = "Off";
        private const string FgNukems = "FSR FG (Nukem's)";
        private const string FgHelix = "HelixSR FG";
        private const string FgApex = "Apex Neural Rendering FG";
        private const string FgCustom = "Custom";

        public System.Collections.ObjectModel.ObservableCollection<string> FgModeOptions { get; } =
            new System.Collections.ObjectModel.ObservableCollection<string>();

        private string selectedFgMode = FgOff;
        public string SelectedFgMode
        {
            get => selectedFgMode;
            set
            {
                if (value == null || value == selectedFgMode || suppressFrameGenApply) return;
                selectedFgMode = value;
                OnPropertyChanged(nameof(SelectedFgMode));
                OnPropertyChanged(nameof(IsFgCustom));
                FgMessage = string.Empty;
                if (value == FgCustom) return;
                // Refresh after the ComboBox has finished changing its selection.
                var problem = ApplyFgMode(value);
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    RefreshFrameGenState();
                    FgMessage = problem ?? (value == FgOff ? string.Empty : "Turn on DLSS Frame Generation in the game.");
                }));
            }
        }

        public bool IsFgCustom => selectedFgMode == FgCustom;

        private string fgMessage = string.Empty;
        public string FgMessage
        {
            get => fgMessage;
            private set => SetValue(ref fgMessage, value);
        }

        /// <summary>Writes the choice to the game. Returns the problem, or null when it worked.</summary>
        private string ApplyFgMode(string mode)
        {
            try
            {
                var folder = plugin.ResolveTargetFolder(Game);
                var ini = folder == null ? null : System.IO.Path.Combine(folder, "OptiScaler.ini");
                if (ini == null || !System.IO.File.Exists(ini)) return "Inject OptiScaler first.";

                if (mode == FgApex)
                {
                    var on = plugin.SetAnrFgForGame(Game, folder, true);
                    if (!on.Success) return on.Message;
                }
                else
                {
                    if (AnrFgToggler.GetState(folder) == AnrFgState.Enabled)
                    {
                        var off = plugin.SetAnrFgForGame(Game, folder, false);
                        if (!off.Success) return off.Message;
                    }
                    // Keeps a later re-inject from putting Apex back.
                    plugin.Settings.SetAnrFgForGame(Game.Id, false);
                }

                if (mode == FgNukems)
                {
                    var missing = EnsureNukemsDll(folder);
                    if (missing != null) return missing;
                }

                var isOff = mode == FgOff;
                IniEditor.SetValue(ini, "FrameGen", "Enabled", isOff ? "false" : "true");
                IniEditor.SetValue(ini, "FrameGen", "FGInput", isOff ? "nofg" : "nvngxfg");
                IniEditor.SetValue(ini, "FrameGen", "FGOutput", isOff ? "nofg" : "auto");
                if (mode != FgApex)
                    IniEditor.SetValue(ini, "FrameGen", "FGNvngxReplacement",
                        isOff ? "None" : mode == FgHelix ? "HelixSR-FG" : "Nukems");
                return null;
            }
            catch (Exception ex) { return "Could not change frame generation: " + ex.Message; }
        }

        private const string NukemsDll = "dlssg_to_fsr3_amd_is_better.dll";

        /// <summary>
        /// Puts Nukem's DLL into the game's OptiScaler folder. It is only downloadable by hand (Nexus Mods), so it
        /// is asked for once and a copy is kept for other games. Returns the problem, or null when the DLL is there.
        /// </summary>
        private string EnsureNukemsDll(string folder)
        {
            try
            {
                var target = OptiScalerLayout.GetGamePayloadFile(folder, NukemsDll);
                if (System.IO.File.Exists(target)) return null;

                var root = plugin.Settings.OptiScalerFolder;
                var kept = string.IsNullOrWhiteSpace(root) ? null : System.IO.Path.Combine(root, "Nukems", NukemsDll);
                var source = kept;
                if (source == null || !System.IO.File.Exists(source))
                {
                    source = plugin.PlayniteApi.Dialogs.SelectFile("Nukem's FSR FG (" + NukemsDll + ")|" + NukemsDll);
                    if (string.IsNullOrWhiteSpace(source))
                        return "Nukem's file is missing. Download dlssg-to-fsr3 from nexusmods.com/site/mods/738, unzip it, then choose Nukem's again and pick " + NukemsDll + ".";
                    if (kept != null)
                    {
                        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(kept));
                        System.IO.File.Copy(source, kept, true);
                    }
                }

                System.IO.File.Copy(source, target, false);
                // So that Remove OptiScaler deletes it again.
                var relative = target.Substring(folder.TrimEnd('\\', '/').Length + 1);
                FileInjector.MergeIntoManifest(folder, new List<string> { relative });
                return null;
            }
            catch (Exception ex) { return "Could not add Nukem's file: " + ex.Message; }
        }

        private void RefreshFgMode(string folder, string iniPath)
        {
            var mode = FgOff;
            var wanted = new List<string> { FgOff, FgNukems };
            if (iniPath != null)
            {
                var payload = OptiScalerLayout.GetGamePayloadFolder(folder);
                var hasHelix = payload != null && System.IO.File.Exists(
                    System.IO.Path.Combine(payload, "custom", "HelixSR-FG", "dlssg", "nvngx_dlssg.dll"));

                var input = selectedFgInput.ToLowerInvariant();
                var replacement = selectedFgNvngx;
                if (input == "nvngxfg" && string.Equals(replacement, FgApex, StringComparison.OrdinalIgnoreCase)) mode = FgApex;
                else if (input == "nvngxfg" && string.Equals(replacement, "HelixSR-FG", StringComparison.OrdinalIgnoreCase)) mode = FgHelix;
                else if (input == "nvngxfg" && string.Equals(replacement, "Nukems", StringComparison.OrdinalIgnoreCase)) mode = FgNukems;
                else if ((input == "nofg" || input == "auto") && !isFrameGenEnabled) mode = FgOff;
                else mode = FgCustom;

                if (hasHelix || mode == FgHelix) wanted.Add(FgHelix);
                if (plugin.Settings.IsAnrFgInstalled || mode == FgApex) wanted.Add(FgApex);
            }
            wanted.Add(FgCustom);

            if (!FgModeOptions.SequenceEqual(wanted))
            {
                FgModeOptions.Clear();
                foreach (var option in wanted) FgModeOptions.Add(option);
            }
            selectedFgMode = mode;
            OnPropertyChanged(nameof(SelectedFgMode));
            OnPropertyChanged(nameof(IsFgCustom));
        }

        public List<string> FgInputOptions { get; }
        public List<string> FgOutputOptions { get; }
        public List<string> FgNvngxOptions { get; }

        private bool isFrameGenEnabled;
        public bool IsFrameGenEnabled
        {
            get => isFrameGenEnabled;
            set
            {
                if (isFrameGenEnabled == value) return;
                isFrameGenEnabled = value;
                OnPropertyChanged(nameof(IsFrameGenEnabled));
                ApplyFrameGenSettings();
            }
        }

        private bool isFrameGenToggleEnabled;
        public bool IsFrameGenToggleEnabled
        {
            get => isFrameGenToggleEnabled;
            private set => SetValue(ref isFrameGenToggleEnabled, value);
        }

        private string selectedFgInput = "auto";
        public string SelectedFgInput
        {
            get => selectedFgInput;
            set
            {
                var v = value ?? "auto";
                if (selectedFgInput == v) return;
                selectedFgInput = v;
                OnPropertyChanged(nameof(SelectedFgInput));
                ApplyFrameGenSettings();
            }
        }

        private string selectedFgOutput = "auto";
        public string SelectedFgOutput
        {
            get => selectedFgOutput;
            set
            {
                var v = value ?? "auto";
                if (selectedFgOutput == v) return;
                selectedFgOutput = v;
                OnPropertyChanged(nameof(SelectedFgOutput));
                ApplyFrameGenSettings();
            }
        }

        private string selectedFgNvngx = "auto";
        public string SelectedFgNvngx
        {
            get => selectedFgNvngx;
            set
            {
                var v = value ?? "auto";
                if (selectedFgNvngx == v) return;
                selectedFgNvngx = v;
                OnPropertyChanged(nameof(SelectedFgNvngx));
                ApplyFrameGenSettings();
            }
        }

        // ---- Preset overrides (per-game OptiScaler.ini quality ratios) ----
        private bool suppressPresetApply;

        private bool isPresetOverrideToggleEnabled;
        public bool IsPresetOverrideToggleEnabled
        {
            get => isPresetOverrideToggleEnabled;
            private set => SetValue(ref isPresetOverrideToggleEnabled, value);
        }

        private bool isPresetOverrideEnabled;
        public bool IsPresetOverrideEnabled
        {
            get => isPresetOverrideEnabled;
            set
            {
                if (isPresetOverrideEnabled == value) return;
                isPresetOverrideEnabled = value;
                OnPropertyChanged(nameof(IsPresetOverrideEnabled));
                ApplyPresetOverrides();
            }
        }

        private string presetStatusText;
        public string PresetStatusText
        {
            get => presetStatusText;
            private set => SetValue(ref presetStatusText, value);
        }

        private string qualityRatioText = QualityRatioOverrides.DefaultQuality;
        public string QualityRatioText
        {
            get => qualityRatioText;
            set => SetRatioText(ref qualityRatioText, value, nameof(QualityRatioText));
        }

        private string balancedRatioText = QualityRatioOverrides.DefaultBalanced;
        public string BalancedRatioText
        {
            get => balancedRatioText;
            set => SetRatioText(ref balancedRatioText, value, nameof(BalancedRatioText));
        }

        private string performanceRatioText = QualityRatioOverrides.DefaultPerformance;
        public string PerformanceRatioText
        {
            get => performanceRatioText;
            set => SetRatioText(ref performanceRatioText, value, nameof(PerformanceRatioText));
        }

        private string ultraPerformanceRatioText = QualityRatioOverrides.DefaultUltraPerformance;
        public string UltraPerformanceRatioText
        {
            get => ultraPerformanceRatioText;
            set => SetRatioText(ref ultraPerformanceRatioText, value, nameof(UltraPerformanceRatioText));
        }

        // ---- Latency & FPS (per-game OptiScaler.ini: Framerate / fakenvapi / V-Sync) ----
        private bool suppressLatencyApply;

        public List<LatencyOption> LatencyInputOptions => LatencySettings.InputOptions;
        public List<LatencyOption> LatencyOutputOptions => LatencySettings.OutputOptions;
        public List<LatencyOption> LatencyForceStateOptions => LatencySettings.ForceStateOptions;
        public List<LatencyOption> LatencyForceVsyncOptions => LatencySettings.ForceVsyncOptions;
        public List<LatencyOption> LatencySyncIntervalOptions => LatencySettings.SyncIntervalOptions;

        private bool isLatencyEnabled;
        public bool IsLatencyEnabled
        {
            get => isLatencyEnabled;
            private set => SetValue(ref isLatencyEnabled, value);
        }

        private string latencyStatusText;
        public string LatencyStatusText
        {
            get => latencyStatusText;
            private set => SetValue(ref latencyStatusText, value);
        }

        private string latencyFpsLimitText = "0";
        public string LatencyFpsLimitText
        {
            get => latencyFpsLimitText;
            set
            {
                if (LatencySettings.TryNormalizeFpsLimit(value, out var normalized))
                {
                    var changed = latencyFpsLimitText != normalized;
                    latencyFpsLimitText = normalized;
                    OnPropertyChanged(nameof(LatencyFpsLimitText));
                    if (changed) WriteLatency(LatencySettings.FramerateSection, LatencySettings.FramerateLimitKey, normalized);
                }
                else
                {
                    OnPropertyChanged(nameof(LatencyFpsLimitText));
                    plugin.ShowPopupErrorMessage(
                        "FPS limit must be a number from 0 (off) to 1000.", "OptiScaler Manager");
                }
            }
        }

        private string latencyInput = "auto";
        public string LatencyInputValue
        {
            get => latencyInput;
            set => SetLatencyChoice(ref latencyInput, value, nameof(LatencyInputValue), LatencySettings.LatencySection, LatencySettings.InputKey);
        }

        private string latencyOutput = "auto";
        public string LatencyOutputValue
        {
            get => latencyOutput;
            set => SetLatencyChoice(ref latencyOutput, value, nameof(LatencyOutputValue), LatencySettings.LatencySection, LatencySettings.OutputKey);
        }

        private string latencyForceState = "0";
        public string LatencyForceStateValue
        {
            get => latencyForceState;
            set => SetLatencyChoice(ref latencyForceState, value, nameof(LatencyForceStateValue), LatencySettings.LatencySection, LatencySettings.ForceStateKey);
        }

        private bool latencyOverrideVsync;
        public bool LatencyOverrideVsync
        {
            get => latencyOverrideVsync;
            set
            {
                if (latencyOverrideVsync == value) return;
                latencyOverrideVsync = value;
                OnPropertyChanged(nameof(LatencyOverrideVsync));
                WriteLatency(LatencySettings.VsyncSection, LatencySettings.OverrideVsyncKey, value ? "true" : "false");
            }
        }

        private string latencyForceVsync = "auto";
        public string LatencyForceVsyncValue
        {
            get => latencyForceVsync;
            set => SetLatencyChoice(ref latencyForceVsync, value, nameof(LatencyForceVsyncValue), LatencySettings.VsyncSection, LatencySettings.ForceVsyncKey);
        }

        private string latencySyncInterval = "auto";
        public string LatencySyncIntervalValue
        {
            get => latencySyncInterval;
            set => SetLatencyChoice(ref latencySyncInterval, value, nameof(LatencySyncIntervalValue), LatencySettings.VsyncSection, LatencySettings.SyncIntervalKey);
        }

        public bool ShowFakeNvapiSettings => plugin.Settings.ShowFakeNvapiSettingsForGame(Game.Id);

        public ICommand DetectCommand { get; }
        public ICommand InjectCommand { get; }
        public ICommand ChooseGameFolderCommand { get; }
        public ICommand ResetGameExeCommand { get; }
        public ICommand OpenTargetFolderCommand { get; }
        public ICommand InjectFakeNvapiCommand { get; }
        public ICommand InjectFsr402DllsCommand { get; }
        public ICommand RemoveFakeNvapiCommand { get; }
        public ICommand RemoveCommand { get; }
        public ICommand ToggleReshadeCommand { get; }

        // ---- Per-game hotkeys (written into this game's OptiScaler.ini) ----------------------------
        public List<string> ShortcutKeyOptions { get; } = new List<string>();

        private string gameMenuKey = "auto";
        public string GameMenuKey { get => gameMenuKey; set => SetValue(ref gameMenuKey, value); }

        private string gameFpsKey = "auto";
        public string GameFpsKey { get => gameFpsKey; set => SetValue(ref gameFpsKey, value); }

        private string gameFgKey = "auto";
        public string GameFgKey { get => gameFgKey; set => SetValue(ref gameFgKey, value); }

        private string hotkeyStatusText;
        public string HotkeyStatusText { get => hotkeyStatusText; private set => SetValue(ref hotkeyStatusText, value); }

        public ICommand ApplyHotkeysCommand { get; }
        public ICommand ToggleFsr41Command { get; }
        public ICommand ToggleFsr41LossyCommand { get; }
        public ICommand ToggleFsr4Int8Command { get; }
        public ICommand ToggleFakeNvapiCommand { get; }
        public ICommand ToggleForceReflexCommand { get; }
        public ICommand ToggleHelixSrCommand { get; }
        public ICommand ToggleFsr4ShaderOverrideCommand { get; }
        public ICommand ToggleFsr4XyzCommand { get; }
        public ICommand CloseCommand { get; }

        public Action CloseRequested { get; set; }

        public GameSettingsViewModel(OptiScalerInjectorPlugin plugin, Game game, string resolvedFolder)
        {
            this.plugin = plugin;
            Game = game;
            // Even a null result is resolved: never retry a slow/ambiguous scan on
            // the UI thread while building the menu.
            cachedTargetFolder = resolvedFolder;
            targetFolderResolved = true;

            suppressOptiScalerVersionApply = true;
            var gameChannel = plugin.Settings.GetOptiScalerChannelForGame(game.Id);
            // The HelixSR Scaler is only offered once HelixSR is installed (or when a game already uses it).
            if (plugin.Settings.IsHelixSrScalerInstalled || string.Equals(gameChannel, "helixsr", StringComparison.OrdinalIgnoreCase))
                OptiScalerVersionOptions.Add(HelixSrVersionLabel);
            selectedOptiScalerVersion = VersionLabelForChannel(gameChannel);
            suppressOptiScalerVersionApply = false;

            ProxyOptions = new List<string> { UseGlobalDefaultLabel }
                .Concat(plugin.Settings.AvailableProxyNames)
                .ToList();

            selectedProxyOption = plugin.Settings.GetProxyOverride(game.Id) ?? UseGlobalDefaultLabel;
            isHelixSrEnabled = plugin.Settings.GetHelixSrForGame(game.Id);
            RefreshHelixSrDlssModelState();

            Fsr4ModeOptions = new List<string>(plugin.Settings.AvailableFsr4Modes);
            RebuildFsr4ModeOptions();
            // Only installed modes are offered, but the game's own saved mode must stay selectable/visible.
            var savedFsr4ModeForList = plugin.Settings.GetFsr4ModeForGame(game.Id);
            if (!string.IsNullOrWhiteSpace(savedFsr4ModeForList) &&
                !Fsr4ModeOptions.Any(x => string.Equals(x, savedFsr4ModeForList, StringComparison.OrdinalIgnoreCase)))
                Fsr4ModeOptions.Add(savedFsr4ModeForList);
            FgInputOptions = new List<string>(plugin.Settings.AvailableFgInputs);
            FgOutputOptions = new List<string>(plugin.Settings.AvailableFgOutputs);
            FgNvngxOptions = new List<string>(plugin.Settings.AvailableFgNvngxReplacements);

            DetectCommand = new RelayCommand(() => plugin.DetectForGame(Game));
            ChooseGameFolderCommand = new RelayCommand(() =>
            {
                if (plugin.ChooseGameFolder(Game)) RefreshTargetSelection();
            });
            ResetGameExeCommand = new RelayCommand(() =>
            {
                plugin.ResetGameExecutable(Game);
                RefreshTargetSelection();
            });
            OpenTargetFolderCommand = new RelayCommand(() =>
            {
                var folder = TargetFolder;
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                {
                    plugin.ShowPopupErrorMessage(
                        "The injection folder could not be found. Choose a folder first.",
                        "OptiScaler Manager");
                    return;
                }
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = folder,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    plugin.ShowPopupErrorMessage("Could not open the injection folder: " + ex.Message, "OptiScaler Manager");
                }
            });

            InjectCommand = new RelayCommand(() =>
            {
                plugin.InjectForGame(Game, showDialogs: true);
                InvalidateTargetFolder();
                OnPropertyChanged(nameof(TargetFolderDisplay));
                RefreshInjectionButtonVisibility();
                RefreshReshadeState();
                RefreshFsrModelState();
                RefreshFakeNvapiState();
                RefreshForceReflexState();
                RefreshHelixSrState();
                RefreshFsr4ShaderOverrideState();
                RefreshFsr4XyzState();
                RefreshFrameGenState();
                RefreshPresetOverrideState();
                RefreshLatencyState();
            });

            InjectFakeNvapiCommand = new RelayCommand(() =>
            {
                plugin.InjectFakeNvapiForGame(Game, showDialogs: true);
                RefreshFakeNvapiState();
                RefreshForceReflexState();
            });

            InjectFsr402DllsCommand = new RelayCommand(() =>
            {
                plugin.InjectFsr402DllsForGame(Game, showDialogs: true);
            });

            RemoveFakeNvapiCommand = new RelayCommand(() =>
            {
                plugin.RemoveFakeNvapiForGame(Game, showDialogs: true);
                RefreshFakeNvapiState();
                RefreshForceReflexState();
            });

            RemoveCommand = new RelayCommand(() =>
            {
                plugin.RemoveForGame(Game, showDialogs: true, confirm: false);
                InvalidateTargetFolder();
                RefreshInjectionButtonVisibility();
                RefreshReshadeState();
                RefreshFsrModelState();
                RefreshFakeNvapiState();
                RefreshForceReflexState();
                RefreshHelixSrState();
                RefreshFsr4ShaderOverrideState();
                RefreshFrameGenState();
                RefreshPresetOverrideState();
                RefreshLatencyState();
            });

            ApplyHotkeysCommand = new RelayCommand(() =>
            {
                HotkeyStatusText = plugin.SetShortcutKeysForGame(Game, GameMenuKey, GameFpsKey, GameFgKey)
                    ? "Hotkeys written to this game's OptiScaler.ini. Restart the game to use them."
                    : "OptiScaler is not injected into this game yet.";
            });

            ToggleReshadeCommand = new RelayCommand(() =>
            {
                plugin.ToggleReshadeForGame(Game, showDialogs: false);
                RefreshReshadeState();
            });

            ToggleFsr41Command = new RelayCommand(() =>
            {
                var enable = !IsFsr41On;
                plugin.SetFsr41ForGame(Game, enable);
                RefreshHelixSrState();
                RefreshFsrModelState();
            });

            ToggleFsr41LossyCommand = new RelayCommand(() =>
            {
                var enable = !IsFsr41LossyOn;
                plugin.SetFsr41LossyForGame(Game, enable);
                RefreshHelixSrState();
                RefreshFsrModelState();
            });

            ToggleFsr4Int8Command = new RelayCommand(() =>
            {
                var enable = !IsFsr4Int8On;
                plugin.SetFsr4Int8ForGame(Game, enable);
                RefreshHelixSrState();
                RefreshFsrModelState();
            });

            ToggleFakeNvapiCommand = new RelayCommand(() =>
            {
                plugin.ToggleFakeNvapiForGame(Game, showDialogs: false);
                RefreshFakeNvapiState();
            });

            ToggleForceReflexCommand = new RelayCommand(() =>
            {
                plugin.ToggleForceReflexForGame(Game, showDialogs: false);
                RefreshForceReflexState();
            });

            ToggleFsr4XyzCommand = new RelayCommand(() =>
            {
                var enable = !IsFsr4XyzOn;
                plugin.ToggleFsr4XyzForGame(Game, enable, showDialogs: false);
                RefreshFsr4XyzState();
                RefreshHelixSrState();
            });

            ToggleFsr4ShaderOverrideCommand = new RelayCommand(() =>
            {
                var enable = !IsFsr4ShaderOverrideOn;
                plugin.ToggleFsr4ShaderOverrideForGame(Game, enable, showDialogs: false);
                RefreshFsr4ShaderOverrideState();
                RefreshHelixSrState();
                RefreshFsrModelState();
            });

            ToggleHelixSrCommand = new RelayCommand(() =>
            {
                var enable = !IsHelixSrEnabled;

                // Preserve the user's selected FSR 4 mode while switching HelixSR on or off.
                // With HelixSR enabled the mode is exposed through HelixSR forwarding/my-fsr;
                // with HelixSR disabled the exact same mode is reapplied directly to OptiScaler.
                // This also preserves managed modes such as FSR 4.1.1b and Cyboman, not only
                // the legacy FSR model states.
                var previousFsrMode = string.IsNullOrWhiteSpace(SelectedFsr4Mode)
                    ? "Off"
                    : SelectedFsr4Mode;

                plugin.ToggleHelixSrForGame(Game, enable, showDialogs: false);

                if (!string.Equals(previousFsrMode, "Off", StringComparison.OrdinalIgnoreCase))
                {
                    ApplyFsr4Mode(previousFsrMode);
                }

                RefreshHelixSrState();
                RefreshFsrModelState();
                RefreshFsr4XyzState();
                RefreshFsr4ShaderOverrideState();
                RefreshFsr4ModeSelector();
            });

            ToggleForceFsr4Int8OverHelixSrCommand = new RelayCommand(() =>
            {
                plugin.SetForceFsr4Int8OverHelixSrForGame(Game, !IsForceFsr4Int8OverHelixSr);
                RefreshForceFsr4Int8OverHelixSrState();
                RefreshFsrModelState();
                RefreshFsr4ModeSelector();
            });

            CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());

            RefreshHotkeys();
            RefreshReshadeState();
            RefreshFsrModelState();
            RefreshFakeNvapiState();
            RefreshForceReflexState();
            RefreshHelixSrState();
            RefreshFsr4ShaderOverrideState();
            RefreshFsr4XyzState();
            RefreshFsr4ModeSelector();
            RefreshFrameGenState();
            RefreshPresetOverrideState();
            RefreshLatencyState();
        }

        private void ApplyFsr4Mode(string mode)
        {
            // Persist HelixSR preference even when Opti is not injected yet so the next Inject
            // copies HelixSR\ and sets Dx*Upscaler=dlss.
            if (string.Equals(mode, HelixSrDlssMode, StringComparison.OrdinalIgnoreCase))
            {
                plugin.Settings.SetHelixSrForGame(Game.Id, true);
            }
            else if (!IsHelixSrOptiChannel())
            {
                plugin.Settings.SetHelixSrForGame(Game.Id, false);
            }

            var targetFolder = TargetFolder;
            if (string.IsNullOrWhiteSpace(targetFolder) || !System.IO.File.Exists(System.IO.Path.Combine(targetFolder, "OptiScaler.ini")))
                return;

            // Leaving HelixSR DLSS mode on a non-HelixSR Opti build: strip HelixSR add-on files.
            if (!string.Equals(mode, HelixSrDlssMode, StringComparison.OrdinalIgnoreCase) &&
                !IsHelixSrOptiChannel() &&
                HelixSrToggler.GetState(targetFolder) == HelixSrState.Enabled)
            {
                plugin.ToggleHelixSrForGame(Game, false, showDialogs: false);
            }

            if (Fsr4XyzToggler.GetState(targetFolder))
                plugin.ToggleFsr4XyzForGame(Game, false, showDialogs: false);
            if (Fsr4ShaderOverrideToggler.GetState(targetFolder))
                plugin.ToggleFsr4ShaderOverrideForGame(Game, false, showDialogs: false);

            // FSR 4.1.2 INT8 (RDNA2 / Lite) shares the upscaler names with the INT8 modes, so clear it first.
            var activeFsr412 = Fsr412Toggler.GetModel(targetFolder);
            if (activeFsr412 != null) plugin.SetFsr412ForGame(Game, activeFsr412, false, showDialogs: false);
            // HLX FSR 4 swaps the game's upscaler DLL, so put the stock one back before anything else is applied.
            if (HlxFsr4Toggler.GetState(targetFolder)) plugin.SetHlxFsr4ForGame(Game, false, showDialogs: false);

            if (DittoSrToggler.GetState(targetFolder)) plugin.SetDittoSrForGame(Game, false, showDialogs: false);

            var model = Fsr4Int8Toggler.GetModelState(targetFolder);
            if (model == Fsr4ModelState.Fsr41Forced) plugin.SetFsr41ForGame(Game, false);
            else if (model == Fsr4ModelState.Fsr41LossyForced) plugin.SetFsr41LossyForGame(Game, false);
            else if (model == Fsr4ModelState.Fsr402Int8Forced) plugin.SetFsr4Int8ForGame(Game, false);

            switch (mode)
            {
                case "Off":
                    Fsr4Int8Toggler.RestoreStockFsrDlls(plugin.Settings.GetOptiScalerFolderForGame(Game.Id), targetFolder);
                    break;
                case Fsr4Int8Toggler.ModeNative:
                    // OptiScaler 0.9.5+ runs FSR 4 INT8 natively: FSR 4 upscalers + chosen model, stock FidelityFX DLLs.
                    plugin.SetFsr4NativeForGame(Game, true);
                    break;
                case "FSR 4.1":
                    plugin.SetFsr41ForGame(Game, true);
                    break;
                case "Lossy FSR 4.1":
                    plugin.SetFsr41LossyForGame(Game, true);
                    break;
                case "FSR 4.0.2d":
                    // FSR 4.0.2d is exposed through OptiScaler's FSR 3.1 interface.
                    // Force that backend immediately so selecting this mode is self-contained.
                    if (!HelixSrToggler.ShouldKeepHelixDlss(System.IO.Path.Combine(targetFolder, "OptiScaler.ini")))
                        IniEditor.SetValue(System.IO.Path.Combine(targetFolder, "OptiScaler.ini"), "Upscalers", "Dx12Upscaler", UpscalerSharpnessDefaults.Dx12FfxValue(System.IO.Path.Combine(targetFolder, "OptiScaler.ini")));
                    plugin.SetFsr4Int8ForGame(Game, true);
                    break;
                case "FSR 4.1.1b":
                    plugin.ToggleFsr4XyzForGame(Game, true, showDialogs: false);
                    break;
                case Fsr4ShaderOverrideToggler.ModeExact:
                case Fsr4ShaderOverrideToggler.ModeLossy:
                case Fsr4ShaderOverrideToggler.ModeLiteExact:
                case Fsr4ShaderOverrideToggler.ModeLiteLossy:
                case Fsr4ShaderOverrideToggler.ModeLossy2:
                case "FSR 4.1.1 Cyboman Exact":
                case "FSR 4.1.1 Cyboman Lossy":
                    plugin.ToggleFsr4ShaderOverrideForGame(Game, true, showDialogs: true, variant: Fsr4ShaderOverrideToggler.VariantForMode(mode));
                    break;
                case Fsr412Toggler.ModeRdna2:
                    // Shows an error when the two AMD driver DLLs have not been imported yet.
                    plugin.SetFsr412ForGame(Game, Fsr412Toggler.ModelRdna2, true, showDialogs: true);
                    break;
                case Fsr412Toggler.ModeLite:
                    plugin.SetFsr412ForGame(Game, Fsr412Toggler.ModelLite, true, showDialogs: true);
                    break;
                case HlxFsr4Toggler.Mode:
                case HlxFsr4Toggler.ModeFull:
                    // HLX FSR 4 needs the stock Opti FFX path — strip leftover HelixSR Scaler files first.
                    if (!IsHelixSrOptiChannel() && HelixSrToggler.IsScalerMode(targetFolder))
                        plugin.ToggleHelixSrForGame(Game, false, showDialogs: false);
                    plugin.SetHlxFsr4ForGame(Game, true, showDialogs: true,
                        full: string.Equals(mode, HlxFsr4Toggler.ModeFull, StringComparison.OrdinalIgnoreCase));
                    break;
                case DittoSrToggler.Mode:
                    if (!IsHelixSrOptiChannel() && HelixSrToggler.IsScalerMode(targetFolder))
                        plugin.ToggleHelixSrForGame(Game, false, showDialogs: false);
                    plugin.SetDittoSrForGame(Game, true, showDialogs: true);
                    break;
                case HelixSrDlssMode:
                    // HelixSR DLSS add-on on stable/nightly/discord (not the HelixSR Scaler Opti channel).
                    plugin.ToggleHelixSrForGame(Game, true, showDialogs: true);
                    break;
                default:
                    if (plugin.Settings.FindCustomFsr4Dll(mode) != null)
                    {
                        // Custom/manual FSR 4 entries use the same FSR 3.1/INT8 routing,
                        // but copy exactly the DLL selected by the user rather than searching
                        // another managed source folder.
                        IniEditor.SetValue(System.IO.Path.Combine(targetFolder, "OptiScaler.ini"), "Upscalers", "Dx12Upscaler", UpscalerSharpnessDefaults.Dx12FfxValue(System.IO.Path.Combine(targetFolder, "OptiScaler.ini")));
                        plugin.SetCustomFsr4ForGame(Game, mode, true);
                    }
                    break;
            }

            RefreshFsrModelState();
            RefreshFsr4XyzState();
            RefreshFsr4ShaderOverrideState();
            RefreshHelixSrState();
            RefreshHelixSrDlssModelState();
            RefreshForceFsr4Int8OverHelixSrState();
        }

        private void RefreshFsr4ModeSelector()
        {
            RebuildFsr4ModeOptions();

            var targetFolder = TargetFolder;
            var detected = "Off";
            if (!string.IsNullOrWhiteSpace(targetFolder))
            {
                // HelixSR DLSS add-on (non-HelixSR Opti channel): scaler files + preference.
                if (!IsHelixSrOptiChannel() &&
                    (HelixSrToggler.IsScalerMode(targetFolder) || plugin.Settings.GetHelixSrForGame(Game.Id)) &&
                    !HlxFsr4Toggler.GetState(targetFolder) &&
                    !DittoSrToggler.GetState(targetFolder) &&
                    Fsr4Int8Toggler.GetModelState(targetFolder) == Fsr4ModelState.None &&
                    !Fsr4XyzToggler.GetState(targetFolder) &&
                    !Fsr4ShaderOverrideToggler.GetState(targetFolder))
                {
                    detected = HelixSrDlssMode;
                }
                else if (Fsr4XyzToggler.GetState(targetFolder))
                    detected = "FSR 4.1.1b";
                else if (Fsr4ShaderOverrideToggler.GetState(targetFolder))
                    detected = Fsr4ShaderOverrideToggler.ModeForVariant(Fsr4ShaderOverrideToggler.GetVariant(targetFolder));
                else if (Fsr412Toggler.ModeForModel(Fsr412Toggler.GetModel(targetFolder)) != null)
                    detected = Fsr412Toggler.ModeForModel(Fsr412Toggler.GetModel(targetFolder));
                else if (DittoSrToggler.GetState(targetFolder))
                    detected = DittoSrToggler.Mode;
                else if (HlxFsr4Toggler.GetState(targetFolder))
                    detected = HlxFsr4Toggler.GetActiveMode(targetFolder) ?? HlxFsr4Toggler.Mode;
                else
                {
                    switch (Fsr4Int8Toggler.GetModelState(targetFolder))
                    {
                        case Fsr4ModelState.Fsr41Forced: detected = Fsr4Int8Toggler.ModeNative; break;
                        case Fsr4ModelState.Fsr41LossyForced: detected = "Lossy FSR 4.1"; break;
                        case Fsr4ModelState.Fsr402Int8Forced: detected = "FSR 4.0.2d"; break;
                    }
                }
            }

            var saved = plugin.Settings.GetFsr4ModeForGame(Game.Id);
            var savedIsCustom = plugin.Settings.FindCustomFsr4Dll(saved) != null;
            var mode = savedIsCustom && !string.Equals(detected, "Off", StringComparison.OrdinalIgnoreCase)
                ? saved
                : (!string.Equals(detected, "Off", StringComparison.OrdinalIgnoreCase)
                    ? detected
                    : (!string.IsNullOrWhiteSpace(saved) ? saved : "Off"));

            suppressFsr4ModeApply = true;
            SelectedFsr4Mode = mode;
            suppressFsr4ModeApply = false;
            SyncFsr4NativeModelFromGame();
            RefreshHelixSrDlssModelState();
            RefreshForceFsr4Int8OverHelixSrState();
        }

        private void RefreshHotkeys()
        {
            var current = plugin.GetShortcutKeysForFolder(TargetFolder);

            // The list is shared; add what this game's ini holds when it is not one of the usual entries.
            ShortcutKeyOptions.Clear();
            ShortcutKeyOptions.AddRange(plugin.Settings.AvailableShortcutKeys);
            foreach (var value in current)
                if (!ShortcutKeyOptions.Any(x => string.Equals(x, value, StringComparison.OrdinalIgnoreCase)))
                    ShortcutKeyOptions.Add(value);

            GameMenuKey = current[0];
            GameFpsKey = current[1];
            GameFgKey = current[2];
        }

        private void RefreshReshadeState()
        {
            var targetFolder = TargetFolder;
            var state = targetFolder != null ? ReshadeToggler.GetState(targetFolder) : ReshadeState.NotFound;

            switch (state)
            {
                case ReshadeState.Enabled:
                    ReshadeStateText = "ReShade: enabled";
                    break;
                case ReshadeState.Disabled:
                    ReshadeStateText = "ReShade: disabled";
                    break;
                default:
                    // Without a ReShade DLL in the game, ReShade Manager's build can be installed by the toggle.
                    ReshadeStateText = ReshadeManagerLink.IsAvailable
                        ? "ReShade: not installed (the switch installs ReShade Manager's build)"
                        : "ReShade: not installed";
                    break;
            }

            IsReshadeOn = state == ReshadeState.Enabled;
            IsReshadeToggleEnabled = state != ReshadeState.NotFound ||
                                     (targetFolder != null && ReshadeManagerLink.IsAvailable);
        }

        private void RefreshFsrModelState()
        {
            var targetFolder = TargetFolder;
            var modelState = targetFolder != null
                ? Fsr4Int8Toggler.GetModelState(targetFolder)
                : Fsr4ModelState.NotFound;

            switch (modelState)
            {
                case Fsr4ModelState.Fsr41Forced:
                    Fsr41StateText = "Force FSR 4.1: enabled";
                    Fsr4Int8StateText = "FSR 4.0.2d: disabled";
                    IsFsr41On = true;
                    IsFsr41LossyOn = false;
                    IsFsr4Int8On = false;
                    IsFsr41ToggleEnabled = true;
                    IsFsr41LossyToggleEnabled = true;
                    IsFsr4Int8ToggleEnabled = true;
                    break;
                case Fsr4ModelState.Fsr41LossyForced:
                    Fsr41StateText = "Force FSR 4.1: disabled";
                    Fsr4Int8StateText = "FSR 4.0.2d: disabled";
                    IsFsr41On = false;
                    IsFsr41LossyOn = true;
                    IsFsr4Int8On = false;
                    IsFsr41ToggleEnabled = true;
                    IsFsr41LossyToggleEnabled = true;
                    IsFsr4Int8ToggleEnabled = true;
                    break;
                case Fsr4ModelState.Fsr402Int8Forced:
                    Fsr41StateText = "Force FSR 4.1: disabled";
                    Fsr4Int8StateText = "FSR 4.0.2d: enabled";
                    IsFsr41On = false;
                    IsFsr41LossyOn = false;
                    IsFsr4Int8On = true;
                    IsFsr41ToggleEnabled = true;
                    IsFsr41LossyToggleEnabled = true;
                    IsFsr4Int8ToggleEnabled = true;
                    break;
                case Fsr4ModelState.None:
                    Fsr41StateText = "Force FSR 4.1: disabled";
                    Fsr4Int8StateText = "FSR 4.0.2d: disabled";
                    IsFsr41On = false;
                    IsFsr41LossyOn = false;
                    IsFsr4Int8On = false;
                    IsFsr41ToggleEnabled = true;
                    IsFsr41LossyToggleEnabled = true;
                    IsFsr4Int8ToggleEnabled = true;
                    break;
                default:
                    Fsr41StateText = "Force FSR 4.1: not installed";
                    Fsr4Int8StateText = "FSR 4.0.2d: not installed";
                    IsFsr41On = false;
                    IsFsr41LossyOn = false;
                    IsFsr4Int8On = false;
                    IsFsr41ToggleEnabled = false;
                    IsFsr41LossyToggleEnabled = false;
                    IsFsr4Int8ToggleEnabled = false;
                    break;
            }
            RefreshFsr4ModeSelector();
        }

        private void RefreshFakeNvapiState()
        {
            var targetFolder = TargetFolder;
            var state = targetFolder != null ? FakeNvapiToggler.GetState(targetFolder) : FakeNvapiState.NotFound;

            switch (state)
            {
                case FakeNvapiState.Enabled:
                    FakeNvapiStateText = "FakeNvapi: enabled";
                    break;
                case FakeNvapiState.Disabled:
                    FakeNvapiStateText = "FakeNvapi: disabled";
                    break;
                default:
                    FakeNvapiStateText = "FakeNvapi: not installed";
                    break;
            }

            IsFakeNvapiOn = state == FakeNvapiState.Enabled;
            IsFakeNvapiToggleEnabled = state != FakeNvapiState.NotFound;
        }

        // ---- OptiScaler.log on/off (per-game OptiScaler.ini [Log]) ----
        private string LogIniPath
        {
            get
            {
                var folder = TargetFolder;
                var ini = folder == null ? null : System.IO.Path.Combine(folder, "OptiScaler.ini");
                return ini != null && System.IO.File.Exists(ini) ? ini : null;
            }
        }

        public bool IsLogToggleEnabled => LogIniPath != null;

        public bool IsLogOn
        {
            get
            {
                var ini = LogIniPath;
                return ini != null && string.Equals(IniEditor.GetValue(ini, "Log", "LogToFile"), "true", StringComparison.OrdinalIgnoreCase);
            }
            set
            {
                var ini = LogIniPath;
                if (ini != null)
                {
                    try { IniEditor.SetValue(ini, "Log", "LogToFile", value ? "true" : "false"); }
                    catch { /* file in use: the switch shows the old value again */ }
                }
                OnPropertyChanged(nameof(IsLogOn));
            }
        }

        private void RefreshForceReflexState()
        {
            OnPropertyChanged(nameof(IsLogOn));
            OnPropertyChanged(nameof(IsLogToggleEnabled));
            var targetFolder = TargetFolder;
            var state = targetFolder != null ? ForceReflexToggler.GetState(targetFolder) : ForceReflexState.NotFound;

            switch (state)
            {
                case ForceReflexState.Enabled:
                    ForceReflexStateText = "Force-disable Reflex: enabled";
                    break;
                case ForceReflexState.Disabled:
                    ForceReflexStateText = "Force-disable Reflex: disabled";
                    break;
                default:
                    ForceReflexStateText = "Force-disable Reflex: not installed";
                    break;
            }

            IsForceReflexOn = state == ForceReflexState.Enabled;
            IsForceReflexToggleEnabled = state != ForceReflexState.NotFound;
        }
        private void RefreshHelixSrState()
        {
            RefreshForceFsr4Int8OverHelixSrState();
            var targetFolder = TargetFolder;
            var state = targetFolder != null ? HelixSrToggler.GetState(targetFolder) : HelixSrState.NotInstalled;

            if (state == HelixSrState.NotInstalled)
            {
                // OptiScaler is not injected yet. Show the saved per-game preference,
                // but the switch remains usable so it can be chosen for next injection.
                IsHelixSrEnabled = plugin.Settings.GetHelixSrForGame(Game.Id);
                IsHelixSrToggleEnabled = true;
            }
            else
            {
                IsHelixSrEnabled = state == HelixSrState.Enabled;
                IsHelixSrToggleEnabled = true;
                plugin.Settings.SetHelixSrForGame(Game.Id, IsHelixSrEnabled);
            }
        }

        private void RefreshFsr4XyzState()
        {
            var targetFolder = TargetFolder;
            var ini = string.IsNullOrWhiteSpace(targetFolder) ? null : System.IO.Path.Combine(targetFolder, "OptiScaler.ini");
            IsFsr4XyzToggleEnabled = ini != null && System.IO.File.Exists(ini);
            IsFsr4XyzOn = IsFsr4XyzToggleEnabled && Fsr4XyzToggler.GetState(targetFolder);
        }

        private void RefreshFsr4ShaderOverrideState()
        {
            var targetFolder = TargetFolder;
            var ini = targetFolder == null ? null : System.IO.Path.Combine(targetFolder, "OptiScaler.ini");
            IsFsr4ShaderOverrideToggleEnabled = ini != null && System.IO.File.Exists(ini);
            IsFsr4ShaderOverrideOn = IsFsr4ShaderOverrideToggleEnabled && Fsr4ShaderOverrideToggler.GetState(targetFolder);
        }

        private bool suppressFrameGenApply;

        private void RefreshFrameGenState()
        {
            suppressFrameGenApply = true;
            try
            {
                var targetFolder = TargetFolder;
                string iniPath = null;
                if (!string.IsNullOrEmpty(targetFolder))
                {
                    var candidate = System.IO.Path.Combine(targetFolder, "OptiScaler.ini");
                    if (System.IO.File.Exists(candidate))
                        iniPath = candidate;
                }

                if (iniPath == null)
                {
                    IsFrameGenToggleEnabled = false;
                    isFrameGenEnabled = false;
                    OnPropertyChanged(nameof(IsFrameGenEnabled));
                    selectedFgInput = "auto";
                    selectedFgOutput = "auto";
                    selectedFgNvngx = "auto";
                    OnPropertyChanged(nameof(SelectedFgInput));
                    OnPropertyChanged(nameof(SelectedFgOutput));
                    OnPropertyChanged(nameof(SelectedFgNvngx));
                    RefreshFgMode(null, null);
                    return;
                }

                IsFrameGenToggleEnabled = true;
                var enabled = IniEditor.GetValue(iniPath, "FrameGen", "Enabled");
                isFrameGenEnabled = string.Equals(enabled, "true", System.StringComparison.OrdinalIgnoreCase)
                    || enabled == "1";
                OnPropertyChanged(nameof(IsFrameGenEnabled));

                selectedFgInput = NormalizeFg(IniEditor.GetValue(iniPath, "FrameGen", "FGInput"), FgInputOptions);
                selectedFgOutput = NormalizeFg(IniEditor.GetValue(iniPath, "FrameGen", "FGOutput"), FgOutputOptions);
                selectedFgNvngx = NormalizeFg(IniEditor.GetValue(iniPath, "FrameGen", "FGNvngxReplacement"), FgNvngxOptions);
                OnPropertyChanged(nameof(SelectedFgInput));
                OnPropertyChanged(nameof(SelectedFgOutput));
                OnPropertyChanged(nameof(SelectedFgNvngx));
                RefreshFgMode(targetFolder, iniPath);
            }
            finally
            {
                suppressFrameGenApply = false;
            }
        }

        private static string NormalizeFg(string value, List<string> options)
        {
            if (string.IsNullOrWhiteSpace(value)) return "auto";
            var v = value.Trim();
            if (options != null)
            {
                var match = options.FirstOrDefault(o => string.Equals(o, v, System.StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            return v;
        }

        private void ApplyFrameGenSettings()
        {
            if (suppressFrameGenApply || !IsFrameGenToggleEnabled) return;
            var targetFolder = TargetFolder;
            if (string.IsNullOrEmpty(targetFolder)) return;
            var iniPath = System.IO.Path.Combine(targetFolder, "OptiScaler.ini");
            if (!System.IO.File.Exists(iniPath)) return;

            try
            {
                isFrameGenEnabled = !string.Equals(SelectedFgInput, "nofg", System.StringComparison.OrdinalIgnoreCase);
                IniEditor.SetValue(iniPath, "FrameGen", "Enabled", isFrameGenEnabled ? "true" : "false");
                IniEditor.SetValue(iniPath, "FrameGen", "FGInput", SelectedFgInput);
                IniEditor.SetValue(iniPath, "FrameGen", "FGOutput", SelectedFgOutput);
                IniEditor.SetValue(iniPath, "FrameGen", "FGNvngxReplacement", SelectedFgNvngx);
                if (!string.Equals(SelectedFgNvngx, FgApex, System.StringComparison.OrdinalIgnoreCase))
                    plugin.Settings.SetAnrFgForGame(Game.Id, false);
                if (string.Equals(SelectedFgNvngx, "Nukems", System.StringComparison.OrdinalIgnoreCase))
                    FgMessage = EnsureNukemsDll(targetFolder) ?? string.Empty;
            }
            catch (Exception ex)
            {
                FgMessage = "Could not change frame generation: " + ex.Message;
            }
        }

        private void SetRatioText(ref string field, string value, string propertyName)
        {
            var incoming = value ?? string.Empty;
            if (QualityRatioOverrides.TryNormalizeRatio(incoming, out var normalized))
            {
                var changed = field != normalized;
                field = normalized;
                OnPropertyChanged(propertyName);
                if (changed) ApplyPresetOverrides();
            }
            else
            {
                // Invalid input: snap the box back to the last good value.
                OnPropertyChanged(propertyName);
                plugin.ShowPopupErrorMessage(
                    "Ratios must be numbers of 1.0 or higher (e.g. 1.5).", "OptiScaler Manager");
            }
        }

        private void RefreshPresetOverrideState()
        {
            suppressPresetApply = true;
            try
            {
                var state = QualityRatioOverrides.GetState(TargetFolder);
                IsPresetOverrideToggleEnabled = state.Found;
                PresetStatusText = state.Found
                    ? string.Empty
                    : "OptiScaler.ini not found for this game. Inject OptiScaler first, then reopen this window.";
                isPresetOverrideEnabled = state.Found && state.Enabled;
                qualityRatioText = state.Quality;
                balancedRatioText = state.Balanced;
                performanceRatioText = state.Performance;
                ultraPerformanceRatioText = state.UltraPerformance;
                OnPropertyChanged(nameof(IsPresetOverrideEnabled));
                OnPropertyChanged(nameof(QualityRatioText));
                OnPropertyChanged(nameof(BalancedRatioText));
                OnPropertyChanged(nameof(PerformanceRatioText));
                OnPropertyChanged(nameof(UltraPerformanceRatioText));
            }
            finally
            {
                suppressPresetApply = false;
            }
        }

        private void ApplyPresetOverrides()
        {
            if (suppressPresetApply || !IsPresetOverrideToggleEnabled) return;

            if (!QualityRatioOverrides.Apply(TargetFolder, isPresetOverrideEnabled,
                    qualityRatioText, balancedRatioText, performanceRatioText, ultraPerformanceRatioText, out var error))
            {
                plugin.ShowPopupErrorMessage(error, "OptiScaler Manager");
                RefreshPresetOverrideState();
                RefreshLatencyState();
            }
        }

        private void SetLatencyChoice(ref string field, string value, string propertyName, string section, string key)
        {
            // ComboBox sends null while ItemsSource/SelectedValue are being reset; ignore it.
            if (value == null || field == value) return;
            field = value;
            OnPropertyChanged(propertyName);
            WriteLatency(section, key, value);
        }

        private void WriteLatency(string section, string key, string value)
        {
            if (suppressLatencyApply || !IsLatencyEnabled) return;
            if (!LatencySettings.Write(TargetFolder, section, key, value, out var error))
            {
                plugin.ShowPopupErrorMessage(error, "OptiScaler Manager");
                RefreshLatencyState();
            }
        }

        private void RefreshLatencyState()
        {
            suppressLatencyApply = true;
            try
            {
                var state = LatencySettings.GetState(TargetFolder);
                IsLatencyEnabled = state.Found;
                LatencyStatusText = state.Found
                    ? string.Empty
                    : "OptiScaler.ini not found for this game. Inject OptiScaler first, then reopen this window.";
                latencyFpsLimitText = state.FramerateLimit;
                latencyInput = state.Input;
                latencyOutput = state.Output;
                latencyForceState = state.ForceState;
                latencyOverrideVsync = state.OverrideVsync;
                latencyForceVsync = state.ForceVsync;
                latencySyncInterval = state.SyncInterval;
                OnPropertyChanged(nameof(LatencyFpsLimitText));
                OnPropertyChanged(nameof(LatencyInputValue));
                OnPropertyChanged(nameof(LatencyOutputValue));
                OnPropertyChanged(nameof(LatencyForceStateValue));
                OnPropertyChanged(nameof(LatencyOverrideVsync));
                OnPropertyChanged(nameof(LatencyForceVsyncValue));
                OnPropertyChanged(nameof(LatencySyncIntervalValue));
            }
            finally
            {
                suppressLatencyApply = false;
            }
        }

    }
}
