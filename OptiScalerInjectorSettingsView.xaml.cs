using OptiScalerInjector.Services;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OptiScalerInjector
{
    public partial class OptiScalerInjectorSettingsView : UserControl
    {
        /// <summary>Opens the Updates section (used when an update notification is clicked).</summary>
        public void ShowUpdates()
        {
            Dispatcher.BeginInvoke(new System.Action(() =>
            {
                UpdatesSection.IsExpanded = true;
                UpdatesSection.BringIntoView();
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        public OptiScalerInjectorSettingsView()
        {
            InitializeComponent();
            UpdateFsr4VariantPanel();
            ActivityList.ItemsSource = activityLog;
            Loaded += (_, __) =>
            {
                activeView = this;
                AttachAppearanceSettings();
                OptiScalerInjectorPlugin.ActivityReported -= OnPluginActivity;
                OptiScalerInjectorPlugin.ActivityReported += OnPluginActivity;
                Settings?.EnsureOptiScalerFolder();
                RefreshInstallButtonLabels();
                RefreshDownloadChannelUi();
            };
            Unloaded += (_, __) =>
            {
                OptiScalerInjectorPlugin.ActivityReported -= OnPluginActivity;
                DetachAppearanceSettings();
            };
            DataContextChanged += (_, __) =>
            {
                if (IsLoaded) AttachAppearanceSettings();
                RefreshInstallButtonLabels();
                RefreshDownloadChannelUi();
            };
        }

        private OptiScalerInjectorSettings Settings => DataContext as OptiScalerInjectorSettings;
        private OptiScalerInjectorSettings appearanceSettings;

        private MessageBoxResult ShowPopupMessage(string message, string title, MessageBoxButton buttons, MessageBoxImage image)
        {
            if (buttons == MessageBoxButton.OK && Settings?.ShowPopups != true)
                return MessageBoxResult.OK;
            return MessageBox.Show(message, title, buttons, image);
        }

        private void AttachAppearanceSettings()
        {
            if (!ReferenceEquals(appearanceSettings, Settings))
            {
                DetachAppearanceSettings();
                appearanceSettings = Settings;
                if (appearanceSettings != null) appearanceSettings.PropertyChanged += AppearanceSettingsChanged;
            }
            AppearancePalette.Apply(this, appearanceSettings?.ThemePreset, appearanceSettings?.GlassEffect == true);
        }

        private void DetachAppearanceSettings()
        {
            if (appearanceSettings != null) appearanceSettings.PropertyChanged -= AppearanceSettingsChanged;
            appearanceSettings = null;
        }

        private void AppearanceSettingsChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) ||
                e.PropertyName == nameof(OptiScalerInjectorSettings.ThemePreset) ||
                e.PropertyName == nameof(OptiScalerInjectorSettings.GlassEffect))
                AppearancePalette.Apply(this, appearanceSettings?.ThemePreset, appearanceSettings?.GlassEffect == true);
        }

        private ManagedUpdateReport lastUpdateReport;

        private void CapturePlayniteHotkey_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var settings = Settings;
            if (settings == null || !PlayniteHotkey.TryCapture(e, out var binding)) return;
            settings.PlayniteMenuHotkey = binding;
            e.Handled = true;
        }

        private void ClearPlayniteHotkey_Click(object sender, RoutedEventArgs e)
        {
            var settings = Settings;
            if (settings != null) settings.PlayniteMenuHotkey = "None";
        }

        private void CaptureGlobalSettingsHotkey_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var settings = Settings;
            if (settings == null || !PlayniteHotkey.TryCapture(e, out var binding)) return;
            settings.GlobalSettingsHotkey = binding;
            e.Handled = true;
        }

        private void ClearGlobalSettingsHotkey_Click(object sender, RoutedEventArgs e)
        {
            var settings = Settings;
            if (settings != null) settings.GlobalSettingsHotkey = "None";
        }

        private void RefreshInstallButtonLabels()
        {
            Settings?.NotifyCustomFsr4ModesChanged(); // re-evaluates which FSR 4 modes are installed

            if (Fsr4OverrideInstallButton != null)
            {
                var package = Fsr4ShaderOverrideToggler.NormalizePackage(Settings?.Fsr4ShaderOverridePackage);
                var root = Settings?.Fsr4ShaderOverrideFolder;
                SetOverrideButtonLabel(null, root, package, "exact", Fsr4OverrideExactInstalledBadge);
                SetOverrideButtonLabel(null, root, package, "lossy", Fsr4OverrideLossyInstalledBadge);
                SetOverrideButtonLabel(null, root, package, "4.1.2l-exact", Fsr4OverrideLiteExactInstalledBadge);
                SetOverrideButtonLabel(null, root, package, "4.1.2l-lossy", Fsr4OverrideLiteLossyInstalledBadge);

                var selectedVariant = GetSelectedFsr4OverrideVariant();
                var selectedDll = string.IsNullOrWhiteSpace(root)
                    ? null
                    : Path.Combine(root, package, selectedVariant, "amd_fidelityfx_upscaler_dx12.dll");
                var selectedInstalled = !string.IsNullOrWhiteSpace(selectedDll) && File.Exists(selectedDll);
                if (Fsr4OverrideInstallButton != null)
                    Fsr4OverrideInstallButton.Content = selectedInstalled
                        ? (Settings?.IsCybomanPackageUpdateAvailable(package) == true ? "Update" : "Verify")
                        : "Download";
            }

            RefreshDownloadChannelUi();
        }

        private void SetOverrideButtonLabel(Button button, string root, string package, string variant, Border installedBadge)
        {
            var dll = string.IsNullOrWhiteSpace(root) ? null : Path.Combine(root, package, variant, "amd_fidelityfx_upscaler_dx12.dll");
            var installed = !string.IsNullOrWhiteSpace(dll) && File.Exists(dll);
            if (button != null)
                button.Content = installed
                    ? (Settings?.IsCybomanPackageUpdateAvailable(package) == true ? "Update" : "Verify")
                    : "Download";
            if (installedBadge != null)
                installedBadge.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// True when the configured folder exists and contains OptiScaler.dll.
        /// </summary>
        private bool IsOptiScalerInstalled()
        {
            if (Settings == null) return false;
            var folder = Settings.GetOptiScalerBuildFolder(Settings.OptiScalerDownloadChannel);
            if (!string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) &&
                !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(folder, "OptiScaler.dll")))
                return true;
            // Backward compatibility for pre-channel-folder installs.
            folder = Settings.OptiScalerFolder;
            return !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) &&
                   !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(folder, "OptiScaler.dll"));
        }

        private bool IsHelixSrInstalled()
        {
            var folder = Settings?.HelixSrFolder;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return false;

            // The managed marker is reliable for newer layouts where setup moves the runtime DLL
            // or nests it under HelixSR. Keep file checks as a fallback for legacy/manual installs.
            if (!string.IsNullOrWhiteSpace(ReadInstalledHelixSrVersion(folder)) ||
                HelixSrToggler.FindBuiltRuntimeDll(folder) != null)
                return true;

            return File.Exists(Path.Combine(folder, "helixsr.dll"))
                   || File.Exists(Path.Combine(folder, "HelixSR", "helixsr.dll"))
                   || File.Exists(Path.Combine(folder, "nvngx.dll"))
                   || File.Exists(Path.Combine(folder, "manual-install", "dxgi.dll"))
                   || File.Exists(Path.Combine(folder, "amd_fidelityfx_dx12.dll"))
                   || File.Exists(Path.Combine(folder, "amd_fidelityfx_upscaler_dx12.dll"));
        }

        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select your extracted OptiScaler release folder"
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && Settings != null)
            {
                Settings.OptiScalerFolder = dialog.SelectedPath;
                RefreshInstallButtonLabels();
            }
        }

        private void OpenOptiScalerFolder_Click(object sender, RoutedEventArgs e)
        {
            var folder = Settings?.EnsureOptiScalerFolder();
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                ShowPopupMessage("Could not open the extension data folder.", "OptiScaler Manager",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = folder,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                ShowPopupMessage(ex.Message, "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Fsr4Int8DllFolderBrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select FSR 4.0.2 INT8 DLL folder"
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && Settings != null)
            {
                Settings.Fsr4Int8DllFolder = dialog.SelectedPath;
            }
        }

        private void Fsr41LossyDllFolderBrowseButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select Lossy FSR 4.1 DLL folder"
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && Settings != null)
            {
                Settings.Fsr41LossyDllFolder = dialog.SelectedPath;
            }
        }

        // ---- FSR 4.1.2 INT8: amdxcffx64.dll + amdvkffx64.dll ----

        private bool EnsureFsr412FolderReady()
        {
            if (Settings == null) return false;
            Settings.EnsureOptiScalerFolder();
            if (!string.IsNullOrWhiteSpace(Settings.Fsr412Folder)) return true;
            ShowPopupMessage(
                "Could not resolve the extension data folder for AMD driver files.",
                "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        private void ReportFsr412Import(List<string> imported)
        {
            Settings.NotifyFsr412ImportChanged();
            var missing = Fsr412Toggler.MissingDriverFiles(Settings.Fsr412Folder);
            if (imported.Count == 0)
            {
                ShowPopupMessage(
                    "None of the files were imported. Expected: " + string.Join(", ", Fsr412Toggler.DriverFileNames) + ".",
                    "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (missing.Count > 0)
            {
                ShowPopupMessage(
                    "Imported " + string.Join(", ", imported) + ".\n\nStill missing: " + string.Join(", ", missing) + ".",
                    "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                ShowPopupMessage(
                    "Imported " + string.Join(" and ", imported) + ".\n\nGames already using an FSR 4.1.2 mode pick the files up the next time that mode is applied (re-select it, switch builds, or use Update installed games).",
                    "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ImportFsr412FromDriver_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureFsr412FolderReady()) return;
            try
            {
                var found = Fsr412Toggler.FindInstalledDriverFiles();
                if (found.Count == 0)
                {
                    ShowPopupMessage(
                        "amdxcffx64.dll and amdvkffx64.dll were not found in System32 or the driver store. Install an AMD driver that ships FSR 4.1.2, or use \"Browse for files…\" to pick them from somewhere else.",
                        "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var imported = Fsr412Toggler.ImportFiles(found.Values, Settings.Fsr412Folder);
                ReportFsr412Import(imported);
            }
            catch (Exception ex)
            {
                ShowPopupMessage("Could not import the FSR 4.1.2 files:\n" + ex.Message,
                    "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ImportFsr412Browse_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureFsr412FolderReady()) return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select amdxcffx64.dll and amdvkffx64.dll (select both at once)",
                Filter = "FSR 4.1.2 driver files|amdxcffx64.dll;amdvkffx64.dll|DLL files (*.dll)|*.dll",
                Multiselect = true,
                CheckFileExists = true
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var imported = Fsr412Toggler.ImportFiles(dialog.FileNames, Settings.Fsr412Folder);
                ReportFsr412Import(imported);
            }
            catch (Exception ex)
            {
                ShowPopupMessage("Could not import the FSR 4.1.2 files:\n" + ex.Message,
                    "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Fsr4XyzRemove_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null || string.IsNullOrWhiteSpace(Settings.Fsr4XyzFolder)) return;
            RemoveManagedFsrSource("FSR4 XYZ", Settings.Fsr4XyzFolder);
            Settings.NotifyCustomFsr4ModesChanged();
        }

        private void RemoveFsr412Files_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null || string.IsNullOrWhiteSpace(Settings.Fsr412Folder)) return;
            try
            {
                DeleteManagedPathFully(Settings.Fsr412Folder);
                Settings.NotifyFsr412ImportChanged();
            }
            catch (Exception ex)
            {
                ShowPopupMessage("Could not remove the imported files:\n" + ex.Message,
                    "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Deletes a file or directory (recursive) under the managed OptiScaler tree, then
        /// prunes empty parent folders up to — but not including — the OptiScaler root.
        /// </summary>
        private void DeleteManagedPathFully(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;

            try
            {
                path = Path.GetFullPath(path);
            }
            catch
            {
                return;
            }

            if (File.Exists(path))
            {
                try { File.Delete(path); } catch { /* best effort */ }
            }
            else if (Directory.Exists(path))
            {
                try
                {
                    Directory.Delete(path, true);
                }
                catch
                {
                    // Retry after clearing read-only attributes that block recursive deletes.
                    try
                    {
                        foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                        {
                            try { info.Attributes = FileAttributes.Normal; } catch { }
                        }
                        Directory.Delete(path, true);
                    }
                    catch
                    {
                        throw;
                    }
                }
            }

            PruneEmptyParents(path);
        }

        private void PruneEmptyParents(string deletedPath)
        {
            var stopRoot = Settings?.OptiScalerFolder;
            if (string.IsNullOrWhiteSpace(stopRoot)) return;
            try { stopRoot = Path.GetFullPath(stopRoot); } catch { return; }

            string current;
            try { current = Path.GetDirectoryName(Path.GetFullPath(deletedPath)); }
            catch { return; }

            while (!string.IsNullOrWhiteSpace(current))
            {
                string full;
                try { full = Path.GetFullPath(current); }
                catch { break; }

                // Never delete the managed OptiScaler root itself.
                if (string.Equals(full, stopRoot, StringComparison.OrdinalIgnoreCase)) break;
                if (!full.StartsWith(stopRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                    !full.StartsWith(stopRoot + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    break;

                if (!Directory.Exists(full))
                {
                    current = Path.GetDirectoryName(full);
                    continue;
                }

                try
                {
                    if (Directory.EnumerateFileSystemEntries(full).Any()) break;
                    Directory.Delete(full, false);
                }
                catch { break; }

                current = Path.GetDirectoryName(full);
            }
        }

        private void AddCustomFsr4Dll_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            var items = new List<CustomFsr4DllEntry>(Settings.CustomFsr4Dlls ?? new List<CustomFsr4DllEntry>());
            var index = 1;
            string name;
            do { name = $"Custom FSR 4 {index++}"; }
            while (items.Any(x => string.Equals(x?.Name, name, StringComparison.OrdinalIgnoreCase)));
            items.Add(new CustomFsr4DllEntry { Name = name });
            Settings.CustomFsr4Dlls = items;
        }

        private void RemoveCustomFsr4Dll_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null || !(sender is Button button) || !(button.Tag is CustomFsr4DllEntry entry)) return;

            // Custom DLLs selected through this UI are imported into the managed
            // OptiScaler folder. Remove that private copy when the entry is removed,
            // but never delete a file that lives outside our managed CustomFsr4 tree.
            try
            {
                var managedRoot = GetManagedCustomFsr4Root();
                var dllPath = Path.GetFullPath(entry.DllPath ?? string.Empty);
                if (!string.IsNullOrWhiteSpace(managedRoot) && IsPathInside(dllPath, managedRoot) && File.Exists(dllPath))
                    DeleteManagedPathFully(dllPath);
            }
            catch
            {
                // Entry removal should not be blocked by a stale/locked managed file.
            }

            var items = new List<CustomFsr4DllEntry>(Settings.CustomFsr4Dlls ?? new List<CustomFsr4DllEntry>());
            items.Remove(entry);
            Settings.CustomFsr4Dlls = items;
        }

        private void BrowseCustomFsr4Dll_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null || !(sender is Button button) || !(button.Tag is CustomFsr4DllEntry entry)) return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select a custom FSR 4 DLL",
                Filter = "DLL files (*.dll)|*.dll|All files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    Settings.EnsureOptiScalerFolder();
                    if (string.IsNullOrWhiteSpace(Settings.OptiScalerFolder))
                    {
                        ShowPopupMessage(
                            "Could not resolve the extension data folder for custom FSR 4 DLLs.",
                            "OptiScaler Manager",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        return;
                    }

                    if (string.IsNullOrWhiteSpace(entry.Name) || entry.Name.StartsWith("Custom FSR 4", StringComparison.OrdinalIgnoreCase))
                        entry.Name = Path.GetFileNameWithoutExtension(dialog.FileName);

                    var managedRoot = GetManagedCustomFsr4Root();
                    Directory.CreateDirectory(managedRoot);

                    var safeName = MakeSafeFolderName(entry.Name);
                    if (string.IsNullOrWhiteSpace(safeName)) safeName = "Custom FSR 4";
                    var entryFolder = GetUniqueManagedCustomFsr4Folder(managedRoot, safeName, entry.DllPath);
                    Directory.CreateDirectory(entryFolder);

                    var destination = Path.Combine(entryFolder, "amd_fidelityfx_upscaler_dx12.dll");
                    var sourceFull = Path.GetFullPath(dialog.FileName);
                    var destinationFull = Path.GetFullPath(destination);
                    if (!string.Equals(sourceFull, destinationFull, StringComparison.OrdinalIgnoreCase))
                        File.Copy(sourceFull, destinationFull, true);

                    entry.DllPath = destinationFull;
                    Settings.NotifyCustomFsr4ModesChanged();
                }
                catch (Exception ex)
                {
                    ShowPopupMessage(
                        "Could not import the custom FSR 4 DLL into the OptiScaler folder:\n" + ex.Message,
                        "OptiScaler Manager",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
        }

        private string GetManagedCustomFsr4Root()
        {
            return string.IsNullOrWhiteSpace(Settings?.OptiScalerFolder)
                ? string.Empty
                : Path.Combine(Settings.OptiScalerFolder, "CustomFsr4");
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

        private static string GetUniqueManagedCustomFsr4Folder(string root, string safeName, string currentDllPath)
        {
            var preferred = Path.Combine(root, safeName);
            if (!Directory.Exists(preferred)) return preferred;

            if (!string.IsNullOrWhiteSpace(currentDllPath))
            {
                try
                {
                    var currentDir = Path.GetDirectoryName(Path.GetFullPath(currentDllPath));
                    if (string.Equals(currentDir, Path.GetFullPath(preferred), StringComparison.OrdinalIgnoreCase))
                        return preferred;
                }
                catch { }
            }

            for (var i = 2; i < 10000; i++)
            {
                var candidate = Path.Combine(root, safeName + " " + i);
                if (!Directory.Exists(candidate)) return candidate;
            }

            return Path.Combine(root, safeName + " " + Guid.NewGuid().ToString("N"));
        }

        private void CustomFsr4Name_TextChanged(object sender, TextChangedEventArgs e)
        {
            Settings?.NotifyCustomFsr4ModesChanged();
        }


        private const string HelixSrLatestReleaseApiUrl =
            "https://api.github.com/repos/lonewolf0622/HelixSR/releases/latest";
        private const string HelixSrReleasesApiUrl =
            "https://api.github.com/repos/lonewolf0622/HelixSR/releases?per_page=20";
        private const string HelixSrVersionMarkerFileName = ".optiscaler_helixsr.version";
        private const string HelixSrDlssFileName = "nvngx_dlss_310.7.0.dll";
        private const string HelixSrDlssDownloadUrl =
            "https://raw.githubusercontent.com/NVIDIA/DLSS/v310.7.0/lib/Windows_x86_64/rel/nvngx_dlss.dll";
        private const string Fsr4OverrideLatestReleaseApiUrl =
            "https://api.github.com/repos/zgauthier2000/fsr4-shader-performance-overrides/releases/latest";
        private const string OptiScalerStableApiUrl =
            "https://api.github.com/repos/optiscaler/OptiScaler/releases/latest";
        private const string OptiScalerNightlyApiUrl =
            "https://api.github.com/repos/optiscaler/OptiScaler-nightly/releases?per_page=1";

        private async void HelixSrDownloadLatest_Click(object sender, RoutedEventArgs e)
        {
            // Preserve the Verify action unless an update check explicitly found a newer HelixSR release.
            if (IsHelixSrInstalled())
            {
                var updateRequested = string.Equals(
                    DownloadInstallButton?.Content as string, "Update", StringComparison.OrdinalIgnoreCase);
                await InstallHelixSrAsync(null, checkOnlyUpdate: updateRequested).ConfigureAwait(true);
            }
            else
                await InstallHelixSrAsync(null).ConfigureAwait(true);
        }

        /// <summary>
        /// Opens HelixSR Desktop if installed; otherwise silently downloads the Windows setup exe
        /// and runs it with silent installer flags (no UI prompts). Status text tracks progress.
        /// Desktop still owns one-time shader setup inside the app after install.
        /// </summary>
        private async Task OpenOrInstallHelixSrDesktopAsync()
        {
            try
            {
                var exe = FindHelixSrDesktopExe();
                if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                {
                    SetHelixSrStatus("Opening HelixSR Desktop…");
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exe,
                        UseShellExecute = true
                    });
                    SetHelixSrStatus("HelixSR Desktop launched. Use Set up once for shaders; later updates stay in Desktop.");
                    RefreshInstallButtonLabels();
                    return;
                }

                Mouse.OverrideCursor = Cursors.Wait;
                SetBusy(true);
                SetHelixSrStatus("HelixSR Desktop not found — downloading installer silently…");

                var info = await Task.Run(() => GetLatestHelixSrDesktopDownload()).ConfigureAwait(true);
                var cacheDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "OptiScalerInjector",
                    "Downloads");
                Directory.CreateDirectory(cacheDir);
                var setupPath = Path.Combine(cacheDir, info.FileName);

                if (!(File.Exists(setupPath) && new FileInfo(setupPath).Length > 0))
                {
                    SetHelixSrStatus("Downloading " + info.FileName + "…");
                    await Task.Run(() => DownloadFile(info.Url, setupPath)).ConfigureAwait(true);
                }
                else
                {
                    SetHelixSrStatus("Using cached " + info.FileName + "…");
                }

                SetHelixSrStatus("Installing HelixSR Desktop silently (no installer UI)…");
                await Task.Run(() => RunSilentDesktopInstaller(setupPath)).ConfigureAwait(true);

                // Give the shell a moment to finish writing shortcuts / files.
                await Task.Delay(1500).ConfigureAwait(true);

                exe = FindHelixSrDesktopExe();
                if (!string.IsNullOrWhiteSpace(exe) && File.Exists(exe))
                {
                    SetHelixSrStatus("HelixSR Desktop installed. Launching…");
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = exe,
                        UseShellExecute = true
                    });
                    SetHelixSrStatus("HelixSR Desktop ready (" + info.Tag + "). Run Set up once inside Desktop for shaders.");
                }
                else
                {
                    SetHelixSrStatus("Silent install finished (" + info.Tag + "). Open HelixSR Desktop from the Start menu and run Set up once.");
                }

                RefreshInstallButtonLabels();
            }
            catch (Exception ex)
            {
                SetHelixSrStatus("HelixSR Desktop silent install failed: " + ex.Message);
                // Keep a single error box so failures are not invisible.
                ShowPopupMessage(
                    "Silent HelixSR Desktop install failed:\n" + ex.Message +
                    "\n\nYou can still use Install from archive… or download the setup exe from GitHub.",
                    "OptiScaler Manager — HelixSR Desktop",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                SetBusy(false);
            }
        }

        /// <summary>
        /// Runs the Desktop setup exe with common silent switches (NSIS /S and Inno /VERYSILENT).
        /// Waits for the process to exit. Throws if every attempt fails with a non-zero exit code
        /// and Desktop is still not found afterward.
        /// </summary>
        private static void RunSilentDesktopInstaller(string setupPath)
        {
            if (string.IsNullOrWhiteSpace(setupPath) || !File.Exists(setupPath))
                throw new FileNotFoundException("HelixSR Desktop setup exe not found.", setupPath);

            // Tauri / NSIS packages use /S; some builds use Inno-style switches.
            var attempts = new[]
            {
                "/S",
                "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-",
                "/silent /norestart"
            };

            Exception last = null;
            foreach (var args in attempts)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = setupPath,
                        Arguments = args,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var proc = Process.Start(psi))
                    {
                        if (proc == null) continue;
                        // Desktop installers are small; 10 minutes is plenty.
                        if (!proc.WaitForExit(10 * 60 * 1000))
                        {
                            try { proc.Kill(); } catch { }
                            last = new TimeoutException("Installer still running after 10 minutes (" + args + ").");
                            continue;
                        }

                        // 0 = success for NSIS/Inno. Some return 0 even when silent switch was ignored.
                        if (proc.ExitCode == 0 || FindHelixSrDesktopExe() != null)
                            return;

                        last = new InvalidOperationException(
                            "Installer exit code " + proc.ExitCode + " with args: " + args);
                    }
                }
                catch (Exception ex)
                {
                    last = ex;
                }
            }

            // Last resort: interactive launch (user may need UAC).
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = setupPath,
                    UseShellExecute = true
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc != null)
                        proc.WaitForExit(15 * 60 * 1000);
                }
                if (FindHelixSrDesktopExe() != null)
                    return;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            throw last ?? new InvalidOperationException("Silent HelixSR Desktop install did not complete.");
        }

        /// <summary>
        /// Best-effort locate of an installed HelixSR Desktop executable.
        /// </summary>
        private static string FindHelixSrDesktopExe()
        {
            var candidates = new List<string>();

            try
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

                foreach (var root in new[] { local, roaming, pf, pf86 })
                {
                    if (string.IsNullOrWhiteSpace(root)) continue;
                    candidates.Add(Path.Combine(root, "HelixSR Desktop", "HelixSR Desktop.exe"));
                    candidates.Add(Path.Combine(root, "HelixSR Desktop", "HelixSR.Desktop.exe"));
                    candidates.Add(Path.Combine(root, "HelixSR.Desktop", "HelixSR Desktop.exe"));
                    candidates.Add(Path.Combine(root, "HelixSR.Desktop", "HelixSR.Desktop.exe"));
                    candidates.Add(Path.Combine(root, "HelixSR", "HelixSR Desktop.exe"));
                    candidates.Add(Path.Combine(root, "HelixSR", "HelixSR.Desktop.exe"));
                }

                // Start Menu shortcuts → resolve .lnk target is hard without COM; scan Programs folders for exe only.
                var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
                var commonStart = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
                foreach (var sm in new[] { startMenu, commonStart })
                {
                    if (string.IsNullOrWhiteSpace(sm) || !Directory.Exists(sm)) continue;
                    try
                    {
                        foreach (var f in Directory.GetFiles(sm, "*HelixSR*Desktop*.exe", SearchOption.AllDirectories))
                            candidates.Add(f);
                    }
                    catch { }
                }
            }
            catch { }

            foreach (var c in candidates)
            {
                try
                {
                    if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
                        return c;
                }
                catch { }
            }

            // Last resort: search LocalAppData one level for HelixSR*.exe with Desktop in the name.
            try
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (Directory.Exists(local))
                {
                    foreach (var dir in Directory.GetDirectories(local, "*HelixSR*"))
                    {
                        foreach (var f in Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly))
                        {
                            var name = Path.GetFileName(f) ?? "";
                            if (name.IndexOf("Desktop", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                name.IndexOf("HelixSR.Desktop", StringComparison.OrdinalIgnoreCase) >= 0)
                                return f;
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        private static HelixSrDownloadInfo GetLatestHelixSrDesktopDownload()
        {
            var release = ManagedUpdateChecker.GetLatestWindowsCompatibleHelixRelease();
            if (release?.assets == null)
                throw new InvalidOperationException("No HelixSR release assets were returned.");

            // Prefer Windows setup: HelixSR.Desktop_*_x64-setup.exe or HelixSR-Desktop_*_x64-setup.exe
            var asset = release.assets.FirstOrDefault(a =>
            {
                var n = a?.name ?? "";
                return n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                       n.IndexOf("Desktop", StringComparison.OrdinalIgnoreCase) >= 0 &&
                       (n.IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        n.IndexOf("x64", StringComparison.OrdinalIgnoreCase) >= 0);
            });

            if (asset == null || string.IsNullOrWhiteSpace(asset.browser_download_url))
                throw new InvalidOperationException(
                    "The newest HelixSR release has no Windows Desktop installer (.exe). Open the GitHub releases page and download HelixSR.Desktop_*_x64-setup.exe manually.");

            return new HelixSrDownloadInfo
            {
                Tag = string.IsNullOrWhiteSpace(release.tag_name) ? "desktop" : release.tag_name,
                Url = asset.browser_download_url,
                FileName = asset.name
            };
        }

        /// <summary>
        /// Verify path for an already-installed HelixSR: report the current version and package health
        /// (especially whether the shader network is built) without hitting the network first. Only
        /// downloads / updates when the user confirms.
        /// </summary>
        private async Task VerifyHelixSrAsync()
        {
            if (Settings == null) return;

            var optiScalerFolder = Settings.EnsureOptiScalerFolder();
            if (string.IsNullOrWhiteSpace(optiScalerFolder) || !Directory.Exists(optiScalerFolder))
            {
                ShowPopupMessage(
                    "Could not resolve the extension data folder for HelixSR.",
                    "OptiScaler Manager — HelixSR",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var installDir = Path.Combine(optiScalerFolder.TrimEnd('\\', '/'), "HelixSR");
            var currentTag = ReadInstalledHelixSrVersion(installDir);
            if (string.IsNullOrWhiteSpace(currentTag))
                currentTag = "(version marker missing)";

            var hasPresetE = HelixSrToggler.HasBuiltNetwork(installDir); // Model E / default network cache
            var hasPresetK = HelixSrToggler.HasPresetK(installDir);
            var hasHlx = HlxFsr4Toggler.FindSource(installDir, full: false) != null;
            var hasHlxFull = HlxFsr4Toggler.FindSource(installDir, full: true) != null;
            var presetKOk = hasPresetK || !OptiScalerInjectorSettings.PresetKWanted;
            var shadersMissing = !hasPresetE || !presetKOk;
            var fsr4Missing = !hasHlx && !hasHlxFull;
            var complete = hasPresetE && presetKOk && (hasHlx || hasHlxFull);

            string OkMiss(bool ok) => ok ? "OK" : "MISSING";

            var statusLines = new List<string>
            {
                "Installed HelixSR version: " + currentTag,
                "",
                "Shader caches:",
                "  • Preset E (Model E):  " + OkMiss(hasPresetE) + (hasPresetE ? "" : "  — needs compile"),
                "  • Preset K:            " + (presetKOk ? (hasPresetK ? "OK" : "not wanted") : "MISSING  — needs compile"),
                "",
                "FSR 4 DLLs:",
                "  • HLX FSR 4:           " + OkMiss(hasHlx),
                "  • HLX FSR 4 Full:      " + OkMiss(hasHlxFull),
            };

            if (complete)
            {
                statusLines.Add("");
                statusLines.Add("Everything looks present.");
            }
            else
            {
                statusLines.Add("");
                statusLines.Add("Something is missing.");
                if (shadersMissing)
                {
                    statusLines.Add("Shader cache is incomplete — setup can compile the missing preset(s) from the files on disk (several minutes, no re-download of the zip).");
                }
                if (fsr4Missing)
                {
                    statusLines.Add("No HLX FSR 4 DLL was found — a HelixSR release update (or install from archive) is needed to restore those files.");
                }
                statusLines.Add("");
                if (shadersMissing && !fsr4Missing)
                {
                    statusLines.Add("Yes = compile missing shader caches now (local rebuild, no download).");
                    statusLines.Add("No  = leave everything as-is.");
                }
                else if (fsr4Missing && !shadersMissing)
                {
                    statusLines.Add("Yes = check for / download a HelixSR update to restore missing FSR 4 DLLs.");
                    statusLines.Add("No  = leave everything as-is.");
                }
                else
                {
                    // Both shaders and FSR4 DLLs missing: offer local compile first (covers shaders);
                    // mention update is also available if FSR4 is still missing after.
                    statusLines.Add("Yes = compile missing shaders now, then check for a release update if FSR 4 DLLs are still missing.");
                    statusLines.Add("No  = leave everything as-is.");
                }
            }

            if (complete)
            {
                ShowPopupMessage(
                    string.Join("\n", statusLines),
                    "OptiScaler Manager — HelixSR Verify",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                SetHelixSrStatus("HelixSR " + currentTag + " — verified, no changes.");
                RefreshInstallButtonLabels();
                return;
            }

            SetHelixSrStatus("HelixSR " + currentTag + " — incomplete. Waiting for your choice…");

            var answer = ShowPopupMessage(
                string.Join("\n", statusLines),
                "OptiScaler Manager — HelixSR Verify",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (answer != MessageBoxResult.Yes)
            {
                SetHelixSrStatus("HelixSR " + currentTag + " — incomplete; left unchanged.");
                return;
            }

            // Incomplete package
            if (shadersMissing)
            {
                await RepairHelixSrLocalAsync(installDir, currentTag).ConfigureAwait(true);

                // After local compile, FSR4 may still be missing — offer update if so.
                hasHlx = HlxFsr4Toggler.FindSource(installDir, full: false) != null;
                hasHlxFull = HlxFsr4Toggler.FindSource(installDir, full: true) != null;
                if (!hasHlx && !hasHlxFull)
                {
                    var updateAnswer = ShowPopupMessage(
                        "Shader compile finished, but no HLX FSR 4 DLL is present yet.\n\n" +
                        "Check GitHub and download a HelixSR update to restore the FSR 4 DLLs?",
                        "OptiScaler Manager — HelixSR Verify",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (updateAnswer == MessageBoxResult.Yes)
                        await InstallHelixSrAsync(null, checkOnlyUpdate: false).ConfigureAwait(true);
                }
                return;
            }

            // Only FSR4 missing (shaders OK) → update/download path
            await InstallHelixSrAsync(null, checkOnlyUpdate: false).ConfigureAwait(true);
        }

        /// <summary>
        /// Rebuilds the HelixSR network / Preset K / package pieces from the files already on disk.
        /// Does not contact GitHub or download anything.
        /// </summary>
        private async Task RepairHelixSrLocalAsync(string installDir, string currentTag, bool vulkan = false)
        {
            if (Settings == null) return;

            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            SetHelixSrStatus("Rebuilding missing HelixSR pieces from the local install (no download)…");
            try
            {
                var isNgx = IsHelixSrNgxGeneration(currentTag);
                var isModern = IsHelixSrModernFsrGeneration(currentTag) ||
                               (!isNgx && string.IsNullOrWhiteSpace(currentTag)); // unknown marker → modern path

                var cachedDlss = await EnsureHelixSrDlssCacheAsync().ConfigureAwait(true);
                await Task.Run(() => RunHelixSrSetup(installDir, cachedDlss, isNgx, isModern, (msg, pct) =>
                {
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            SetHelixSrStatus("HelixSR setup: " + msg);
                            if (DownloadProgressPanel != null)
                            {
                                DownloadProgressPanel.Visibility = Visibility.Visible;
                                if (pct.HasValue)
                                {
                                    DownloadProgressBar.IsIndeterminate = false;
                                    DownloadProgressBar.Value = pct.Value;
                                    DownloadProgressText.Text = "Building HelixSR network — " + pct.Value + "%  " + msg;
                                }
                                else
                                {
                                    DownloadProgressBar.IsIndeterminate = true;
                                    DownloadProgressText.Text = "HelixSR setup: " + msg;
                                }
                            }
                        }));
                    }
                    catch { }
                    // No -Rebuild: setup builds whatever is missing and reuses its own build cache
                    // (%LOCALAPPDATA%\HelixSR\build-cache), so a stripped network comes back in seconds
                    // when the earlier build is still cached. -Rebuild would switch that cache off.
                }, forceRebuild: false, vulkan: vulkan)).ConfigureAwait(true);

                if (DownloadProgressPanel != null)
                    DownloadProgressPanel.Visibility = Visibility.Collapsed;

                if (isModern && !IsHelixSrPackageComplete(installDir, out var stillMissing))
                {
                    SetHelixSrStatus("Rebuild finished but still incomplete: " + stillMissing);
                    ShowPopupMessage(
                        "Local rebuild finished, but the package is still incomplete:\n" + stillMissing +
                        "\n\nYou may need a full HelixSR release zip (Install from archive…) if files are missing from disk.",
                        "OptiScaler Manager — HelixSR",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                IsHelixSrPackageComplete(installDir, out var packageSummary);
                Settings.MoveLegacyHelixSrScalerFolder();
                var propagation = "\n\n" + Settings.UpdateHelixSrInstalledGames();
                RefreshInstallButtonLabels();
                SetHelixSrStatus("Local rebuild complete — " + (packageSummary ?? "ok") + ".");
                ShowPopupMessage(
                    "Rebuilt HelixSR from the local install (no download).\n\n" +
                    (packageSummary ?? "") +
                    "\n\nGames that use the HelixSR Scaler were refreshed." + propagation,
                    "OptiScaler Manager — HelixSR",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                SetHelixSrStatus("Local rebuild failed.");
                ShowPopupMessage(
                    "HelixSR local rebuild failed:\n" + ex.Message,
                    "OptiScaler Manager — HelixSR",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                if (DownloadProgressPanel != null)
                    DownloadProgressPanel.Visibility = Visibility.Collapsed;
                Mouse.OverrideCursor = null;
                SetBusy(false);
            }
        }

        /// <summary>
        /// Installs HelixSR from the newest GitHub release, or from a release archive the user picked
        /// (localArchive). Both go through the same unpack / network-cache / setup / games-refresh steps.
        /// When <paramref name="checkOnlyUpdate"/> is true (Verify → Yes on a complete install), the zip is
        /// only downloaded if GitHub reports a newer tag than the one already installed.
        /// </summary>
        private async Task InstallHelixSrAsync(string localArchive, bool checkOnlyUpdate = false)
        {
            if (Settings == null) return;

            // Always under ExtensionsData\{plugin-id}\HelixSR — no manual folder required.
            var optiScalerFolder = Settings.EnsureOptiScalerFolder();
            if (string.IsNullOrWhiteSpace(optiScalerFolder) || !Directory.Exists(optiScalerFolder))
            {
                ShowPopupMessage(
                    "Could not resolve the extension data folder for HelixSR.",
                    "OptiScaler Manager — HelixSR",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var installDir = Path.Combine(optiScalerFolder.TrimEnd('\\', '/'), "HelixSR");
            var isUpdate = IsHelixSrInstalled();

            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            SetHelixSrStatus(localArchive == null
                ? "Checking the newest Windows-compatible HelixSR release…"
                : "Reading " + Path.GetFileName(localArchive) + "…");
            string archivePath = null;
            var installedSuccessfully = false;

            try
            {
                HelixSrDownloadInfo downloadInfo;
                try
                {
                    downloadInfo = localArchive == null
                        ? await Task.Run(() => GetLatestHelixSrDownload()).ConfigureAwait(true)
                        : ReadHelixSrArchiveInfo(localArchive);
                }
                catch (Exception ex)
                {
                    // Network flaky (504 etc.) — if already installed, keep local copy and explain.
                    if (isUpdate && localArchive == null)
                    {
                        var currentTag = ReadInstalledHelixSrVersion(installDir);
                        IsHelixSrPackageComplete(installDir, out var localSummary);
                        var hasNetwork = HelixSrToggler.HasBuiltNetwork(installDir);
                        SetHelixSrStatus("Could not reach GitHub. Local install kept.");
                        ShowPopupMessage(
                            "Could not check for a HelixSR update (network error):\n" + ex.Message +
                            "\n\nInstalled version: " + (string.IsNullOrWhiteSpace(currentTag) ? "(unknown)" : currentTag) +
                            "\n" + (localSummary ?? "") +
                            (hasNetwork ? "" : "\n\nShader network is still MISSING — use \"Install from archive…\" with a local HelixSR zip, or retry when GitHub is reachable.") +
                            "\n\nYour local files were not changed.",
                            "OptiScaler Manager — HelixSR",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        return;
                    }
                    throw;
                }

                var installedTag = ReadInstalledHelixSrVersion(installDir);
                var sameVersion = isUpdate && localArchive == null &&
                    string.Equals(installedTag, downloadInfo.Tag, StringComparison.OrdinalIgnoreCase);
                var sameAssetRevision = sameVersion &&
                    string.Equals(
                        ReadInstalledHelixSrAssetRevision(installDir),
                        downloadInfo.AssetFingerprint,
                        StringComparison.OrdinalIgnoreCase);
                var assetRevisionChanged = sameVersion && !sameAssetRevision;

                // Verify → check for update: both the tag and release archive must match.
                // HelixSR can replace an asset in place without changing its version tag.
                if (checkOnlyUpdate && sameVersion && sameAssetRevision)
                {
                    Settings.HelixSrUpdateAvailable = false;
                    Settings.Persist();
                    IsHelixSrPackageComplete(installDir, out var sameSummary);
                    SetHelixSrStatus("HelixSR " + downloadInfo.Tag + " is already the newest release.");
                    RefreshInstallButtonLabels();
                    ShowPopupMessage(
                        "You already have the newest Windows-compatible HelixSR release.\n\n" +
                        "Installed: " + downloadInfo.Tag + "\n" +
                        (sameSummary ?? "") +
                        "\n\nNo download was started.",
                        "OptiScaler Manager — HelixSR",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                // Only skip when the same version is fully present (network, Preset K, HLX FSR).
                // Incomplete installs fall through so missing pieces are built.
                if (sameVersion && sameAssetRevision &&
                    IsHelixSrPackageComplete(installDir, out var completeSummary))
                {
                    Settings.MoveLegacyHelixSrScalerFolder();
                    if (Settings.IsHelixSrScalerInstalled)
                    {
                        SetHelixSrStatus($"HelixSR {downloadInfo.Tag} package is complete — nothing to rebuild.");
                        var reuseSummary = "\n\n" + Settings.UpdateHelixSrInstalledGames();
                        installedSuccessfully = true;
                        Settings.HelixSrUpdateAvailable = false;
                        Settings.Persist();
                        RefreshInstallButtonLabels();
                        ShowPopupMessage(
                            $"HelixSR {downloadInfo.Tag} is fully installed.\n\n" +
                            completeSummary +
                            "\n\nEverything is in the package — you're good to go." +
                            "\n\nGames that use the HelixSR Scaler were refreshed." + reuseSummary,
                            "OptiScaler Manager — HelixSR",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                        return;
                    }
                }

                var cacheDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "OptiScalerInjector",
                    "Downloads");
                Directory.CreateDirectory(cacheDir);

                if (localArchive == null)
                {
                    archivePath = Path.Combine(cacheDir, downloadInfo.FileName);
                    if (assetRevisionChanged && File.Exists(archivePath))
                    {
                        // The release keeps the same filename when an asset is replaced in place.
                        try { File.Delete(archivePath); } catch { }
                    }
                    // Reuse a previously downloaded zip for this tag instead of hitting GitHub again.
                    if (File.Exists(archivePath) && new FileInfo(archivePath).Length > 0)
                    {
                        SetHelixSrStatus($"Using cached {downloadInfo.FileName} for {downloadInfo.Tag} (no re-download)…");
                    }
                    else
                    {
                        SetHelixSrStatus($"Downloading {downloadInfo.Tag}…");
                        await Task.Run(() => DownloadFile(downloadInfo.Url, archivePath)).ConfigureAwait(true);
                    }
                }
                else
                {
                    archivePath = localArchive;
                    SetHelixSrStatus($"Using {Path.GetFileName(localArchive)} ({downloadInfo.Tag}).");
                }

                var previousTag = ReadInstalledHelixSrVersion(installDir);
                var canReuseNetwork = CanReuseSeparateNetworkFiles(previousTag, downloadInfo.Tag, installDir) && !IsHelixSrModernFsrGeneration(downloadInfo.Tag);

                SetHelixSrStatus($"{(isUpdate ? "Updating" : "Installing")} {downloadInfo.Tag}…");
                var targetIsNgxGeneration = IsHelixSrNgxGeneration(downloadInfo.Tag);
                var targetIsModernFsrGeneration = IsHelixSrModernFsrGeneration(downloadInfo.Tag);
                PrepareHelixSrInstallDirectory(installDir, previousTag, downloadInfo.Tag);
                if (targetIsModernFsrGeneration &&
                    (!string.Equals(previousTag, downloadInfo.Tag, StringComparison.OrdinalIgnoreCase) || assetRevisionChanged))
                    RemoveStaleBuiltHelixSrRuntime(installDir);
                await Task.Run(() => InstallHelixSrArchive(archivePath, installDir, targetIsNgxGeneration)).ConfigureAwait(true);

                var isNgxGeneration = targetIsNgxGeneration;

                // HelixSR 1.7+: the network only depends on the DLSS source, not on the HelixSR version, so an
                // update re-attaches the network built earlier to the new runtime DLL instead of recompiling.
                var reusedCachedNetwork = false;
                string rebuildReason = null;
                if (targetIsModernFsrGeneration && !isNgxGeneration)
                {
                    SetHelixSrStatus("Checking for a reusable HelixSR network…");
                    reusedCachedNetwork = TryReuseHelixSrNetwork(installDir, downloadInfo.Tag, out rebuildReason);
                }
                var preSetupLengths = SnapshotHelixSrRuntimeLengths(installDir);
                // 3.2 -> 3.3 (and any minor series bump) can change network parts (Vulkan kernels, Full FSR, Preset K).
                var seriesChanged = !string.IsNullOrWhiteSpace(previousTag) &&
                    !string.Equals(HelixSrSeries(previousTag), HelixSrSeries(downloadInfo.Tag), StringComparison.OrdinalIgnoreCase);
                string incompleteReason = null;
                var packageIncomplete = targetIsModernFsrGeneration && !IsHelixSrPackageComplete(installDir, out incompleteReason);
                var forceRebuild = seriesChanged || packageIncomplete || !HelixSrToggler.HasBuiltNetwork(installDir)
                    || (targetIsModernFsrGeneration && (OptiScalerInjectorSettings.PresetKWanted && !HelixSrToggler.HasPresetK(installDir)));

                if (isNgxGeneration || forceRebuild || (targetIsModernFsrGeneration ? !reusedCachedNetwork : !canReuseNetwork))
                {
                    var cachedDlss = await EnsureHelixSrDlssCacheAsync().ConfigureAwait(true);
                    var why = forceRebuild && seriesChanged
                        ? " because this is a new HelixSR series (" + HelixSrSeries(downloadInfo.Tag) + ".x)"
                        : packageIncomplete
                            ? " because the package is incomplete (" + incompleteReason + ")"
                            : (rebuildReason != null ? " because " + rebuildReason : "");
                    SetHelixSrStatus(isNgxGeneration
                        ? "Running HelixSR 1.6.x setup with the cached DLSS source…"
                        : targetIsModernFsrGeneration
                            ? "Rebuilding the HelixSR network" + why +
                              ". This takes several minutes (the DirectX Compiler processes in Task Manager are the shader build). If its own game-install step fails after the network is built, the extension will still propagate the generated runtime itself."
                            : "Building HelixSR network files using the cached DLSS source…");
                    await Task.Run(() => RunHelixSrSetup(installDir, cachedDlss, isNgxGeneration, targetIsModernFsrGeneration, (msg, pct) =>
                    {
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                SetHelixSrStatus("HelixSR setup: " + msg);
                                if (DownloadProgressPanel != null)
                                {
                                    DownloadProgressPanel.Visibility = Visibility.Visible;
                                    if (pct.HasValue)
                                    {
                                        DownloadProgressBar.IsIndeterminate = false;
                                        DownloadProgressBar.Value = pct.Value;
                                        DownloadProgressText.Text = "Building HelixSR network — " + pct.Value + "%  " + msg;
                                    }
                                    else
                                    {
                                        DownloadProgressBar.IsIndeterminate = true;
                                        DownloadProgressText.Text = "HelixSR setup: " + msg;
                                    }
                                }
                            }));
                        }
                        catch { }
                    }, forceRebuild)).ConfigureAwait(true);
                    if (DownloadProgressPanel != null) DownloadProgressPanel.Visibility = Visibility.Collapsed;
                    if (targetIsModernFsrGeneration && !isNgxGeneration)
                        SaveHelixSrNetworkCache(installDir, preSetupLengths, downloadInfo.Tag);
                }
                else
                {
                    SetHelixSrStatus(reusedCachedNetwork
                        ? "HelixSR network reused — no shader recompile needed."
                        : "HelixSR network files are compatible — reusing the existing local build.");
                }

                WriteInstalledHelixSrVersion(installDir, downloadInfo.Tag, downloadInfo.AssetFingerprint);
                // Move the release's helixsr-scaler folder into Builds so the addon takes OptiScaler.dll from there.
                Settings.MoveLegacyHelixSrScalerFolder();

                // Final gate: if setup still left something out, run it again with -Rebuild.
                if (targetIsModernFsrGeneration && !IsHelixSrPackageComplete(installDir, out var stillMissing))
                {
                    SetHelixSrStatus("Package still incomplete (" + stillMissing + ") — running setup again…");
                    var cachedDlss2 = await EnsureHelixSrDlssCacheAsync().ConfigureAwait(true);
                    await Task.Run(() => RunHelixSrSetup(installDir, cachedDlss2, isNgxGeneration, targetIsModernFsrGeneration, (msg, pct) =>
                    {
                        try
                        {
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                SetHelixSrStatus("HelixSR setup: " + msg);
                                if (DownloadProgressPanel != null)
                                {
                                    DownloadProgressPanel.Visibility = Visibility.Visible;
                                    if (pct.HasValue)
                                    {
                                        DownloadProgressBar.IsIndeterminate = false;
                                        DownloadProgressBar.Value = pct.Value;
                                        DownloadProgressText.Text = "Building HelixSR network — " + pct.Value + "%  " + msg;
                                    }
                                    else
                                    {
                                        DownloadProgressBar.IsIndeterminate = true;
                                        DownloadProgressText.Text = "HelixSR setup: " + msg;
                                    }
                                }
                            }));
                        }
                        catch { }
                    }, forceRebuild: true)).ConfigureAwait(true);
                    if (DownloadProgressPanel != null) DownloadProgressPanel.Visibility = Visibility.Collapsed;
                    SaveHelixSrNetworkCache(installDir, SnapshotHelixSrRuntimeLengths(installDir), downloadInfo.Tag);
                }

                if (targetIsModernFsrGeneration && !IsHelixSrPackageComplete(installDir, out var finalMissing))
                    throw new InvalidOperationException(
                        "HelixSR setup finished but the package is still incomplete: " + finalMissing +
                        ". Check the setup output / GPU drivers and try Verify again.");

                IsHelixSrPackageComplete(installDir, out var packageSummary);
                var propagationSummary = "\n\n" + Settings.UpdateHelixSrInstalledGames();
                installedSuccessfully = true;
                Settings.HelixSrUpdateAvailable = false;
                Settings.Persist();
                RefreshInstallButtonLabels();
                var actionText = (isUpdate ? "Updated" : "Installed") + " and set up";
                SetHelixSrStatus(actionText + $" HelixSR {downloadInfo.Tag} — package complete.");

                ShowPopupMessage(
                    actionText + " HelixSR " + downloadInfo.Tag + " to:\n" + installDir +
                    "\n\n" + packageSummary +
                    "\n\nEverything is in the package — you're good to go." +
                    "\n\nGames that use the HelixSR Scaler were refreshed." + propagationSummary,
                    "OptiScaler Manager — HelixSR",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                SetHelixSrStatus(isUpdate ? "Update failed." : "Install failed.");
                ShowPopupMessage(
                    (isUpdate ? "HelixSR update failed:\n" : "HelixSR install failed:\n") + ex.Message,
                    "OptiScaler Manager — HelixSR",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                // The release archive is only a temporary installer cache. Once installation
                // succeeds, remove it so updates do not leave stale ZIPs behind.
                // (A archive the user picked is theirs and is never deleted.)
                if (installedSuccessfully && localArchive == null && !string.IsNullOrWhiteSpace(archivePath))
                {
                    try { File.Delete(archivePath); } catch { }
                }

                Mouse.OverrideCursor = null;
                SetBusy(false);
                RefreshInstallButtonLabels();
            }
        }

        // "HelixSR-3.2.0.zip" -> tag "v3.2.0". The version drives the setup flow, so it has to be readable.
        private static HelixSrDownloadInfo ReadHelixSrArchiveInfo(string archivePath)
        {
            var match = System.Text.RegularExpressions.Regex.Match(Path.GetFileName(archivePath) ?? string.Empty, @"(\d+)\.(\d+)(?:\.(\d+))?");
            if (!match.Success)
                throw new InvalidOperationException("Could not read the HelixSR version from the file name. Name the archive like HelixSR-3.2.0.zip.");
            var tag = "v" + match.Groups[1].Value + "." + match.Groups[2].Value + "." + (match.Groups[3].Success ? match.Groups[3].Value : "0");
            return new HelixSrDownloadInfo { Tag = tag, Url = null, FileName = Path.GetFileName(archivePath) };
        }

        private async void InstallFromArchive_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null || string.IsNullOrWhiteSpace(Settings.OptiScalerFolder) || !Directory.Exists(Settings.OptiScalerFolder))
            {
                ShowPopupMessage("Set or install the OptiScaler folder first.", "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select an archive to install from",
                Filter = "Archives (*.zip;*.7z)|*.zip;*.7z|All files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog() != true) return;
            await InstallDllsFromArchiveAsync(dialog.FileName);
        }

        /// <summary>
        /// Installs whatever a local archive contains, the same way the matching download would: a HelixSR release
        /// (full setup), HLX-FSR4, Cyboman exact/lossy/lossy2 folders, or the FSR 4.1.2 AMD driver files.
        /// </summary>
        private async Task InstallDllsFromArchiveAsync(string archivePath)
        {
            const string upscalerName = "amd_fidelityfx_upscaler_dx12.dll";
            var fileName = Path.GetFileName(archivePath);
            var temp = Path.Combine(Path.GetTempPath(), "OptiScalerInjector_archive_" + Guid.NewGuid().ToString("N"));
            var handOverToHelixSr = false;

            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            try
            {
                LogActivity("Opening " + fileName + "…");
                await PaintNowAsync();
                Directory.CreateDirectory(temp);
                await Task.Run(() => ExtractArchive(archivePath, temp)).ConfigureAwait(true);

                if (Directory.GetFiles(temp, "helixsr-setup.bat", SearchOption.AllDirectories).Any())
                {
                    LogActivity("This is a HelixSR release. Installing it like a downloaded one…");
                    handOverToHelixSr = true;
                }

                if (!handOverToHelixSr)
                {
                var allDlls = Directory.GetFiles(temp, "*.dll", SearchOption.AllDirectories);
                Func<string, string> parentName = f => new DirectoryInfo(Path.GetDirectoryName(f)).Name;
                Func<string, bool> isUpscaler = f => string.Equals(Path.GetFileName(f), upscalerName, StringComparison.OrdinalIgnoreCase);
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var installed = new List<string>();
                var anyModeInstalled = false;

                // FSR 4.1.2 AMD driver files
                var driverFiles = allDlls.Where(f => Fsr412Toggler.DriverFileNames.Any(n =>
                    string.Equals(n, Path.GetFileName(f), StringComparison.OrdinalIgnoreCase))).ToList();
                if (driverFiles.Count > 0)
                {
                    var imported = Fsr412Toggler.ImportFiles(driverFiles, Settings.Fsr412Folder);
                    if (imported.Count > 0)
                    {
                        LogActivity("Installed FSR 4.1.2 driver files: " + string.Join(", ", imported));
                        installed.Add("FSR 4.1.2 driver files (" + string.Join(", ", imported) + ")");
                        anyModeInstalled = true;
                    }
                }

                // HLX FSR 4 (ships in the HelixSR release as HLX-FSR4\...)
                var hlxDll = allDlls.FirstOrDefault(f => isUpscaler(f) && string.Equals(parentName(f), "HLX-FSR4", StringComparison.OrdinalIgnoreCase));
                if (hlxDll != null)
                {
                    var hlxDir = Path.Combine(Settings.HelixSrFolder, "HLX-FSR4");
                    Directory.CreateDirectory(hlxDir);
                    File.Copy(hlxDll, Path.Combine(hlxDir, upscalerName), true);
                    used.Add(hlxDll);
                    LogActivity("Installed HLX FSR 4 into the HelixSR folder.");
                    installed.Add("HLX FSR 4");
                    anyModeInstalled = true;
                }

                // Cyboman FSR 4.1.2 overrides, including legacy archive layouts.
                var package = Fsr4ShaderOverrideToggler.PackageFromArchiveName(fileName)
                    ?? Fsr4ShaderOverrideToggler.NormalizePackage(Settings.Fsr4ShaderOverridePackage);
                foreach (var variant in new[] { "exact", "lossy", "4.1.2l-exact", "4.1.2l-lossy", "lossy2" })
                {
                    var dll = allDlls.FirstOrDefault(f => isUpscaler(f) && string.Equals(parentName(f), variant, StringComparison.OrdinalIgnoreCase));
                    if (dll == null) continue;

                    var variantDir = Path.Combine(Settings.Fsr4ShaderOverrideFolder, package, variant);
                    Directory.CreateDirectory(variantDir);
                    File.Copy(dll, Path.Combine(variantDir, upscalerName), true);
                    var warning = Path.Combine(Path.GetDirectoryName(dll), "WARNING.txt");
                    if (File.Exists(warning)) File.Copy(warning, Path.Combine(variantDir, "WARNING.txt"), true);
                    File.WriteAllText(Path.Combine(variantDir, ".version"), "archive: " + fileName);
                    used.Add(dll);
                    var modeName = Fsr4ShaderOverrideToggler.ModeForVariant(variant);
                    LogActivity("Installed " + modeName + " (" + package + ").");
                    installed.Add(modeName);
                    anyModeInstalled = true;
                }

                // Loose upscaler DLLs outside a recognized variant folder are not installable (FSR 4.0.2d / 4.1.1b are gone).
                var loose = allDlls.Where(f => isUpscaler(f) && !used.Contains(f)).ToList();
                if (loose.Count > 0)
                    LogActivity("Skipped " + loose.Count + " upscaler DLL(s) outside a recognized variant folder.");

                if (installed.Count == 0)
                    throw new InvalidOperationException(
                        "Nothing installable was found in the archive. Expected a HelixSR release, an FSR 4.1.2 / HLX-FSR4 / Cyboman variant folder, " +
                        "or amdxcffx64.dll with amdvkffx64.dll.");

                string propagation = string.Empty;
                if (anyModeInstalled)
                {
                    LogActivity("Refreshing games that use these files…");
                    await PaintNowAsync();
                    propagation = PropagateManagedSourceUpdate(string.Join(", ", installed));
                }

                RefreshInstallButtonLabels();
                ShowPopupMessage("Installed: " + string.Join(", ", installed) + "." + propagation,
                    "OptiScaler Manager — Install from archive", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                LogActivity("Failed: " + ex.Message);
                ShowPopupMessage(ex.Message, "OptiScaler Manager — Install from archive", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
                Mouse.OverrideCursor = null;
                SetBusy(false);
                RefreshInstallButtonLabels();
            }

            // The HelixSR installer runs its own busy/activity session, so it starts after this one ended.
            if (handOverToHelixSr)
                await InstallHelixSrAsync(archivePath);
        }

        private void HelixSrRemove_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;

            var result = ShowPopupMessage(
                "Remove the managed HelixSR install and disable HelixSR for games that currently use it?\n\nGame OptiScaler builds and INI files will be kept.",
                "OptiScaler Manager — HelixSR",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;

            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            try
            {
                var gameSummary = Settings.RemoveHelixSrInstalledGames();
                var folder = Settings.HelixSrFolder;
                var scalerBuild = Settings.HelixSrScalerFolder;
                // Delete Scaler first, then the HelixSR tree (and prune empty Builds / parents).
                DeleteManagedPathFully(scalerBuild);
                DeleteManagedPathFully(folder);

                SetHelixSrStatus("HelixSR removed. " + gameSummary);
                RefreshInstallButtonLabels();
                ShowPopupMessage("HelixSR removed.\n\n" + gameSummary, "OptiScaler Manager — HelixSR", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                SetHelixSrStatus("Remove failed.");
                ShowPopupMessage(ex.Message, "OptiScaler Manager — HelixSR", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                SetBusy(false);
            }
        }

        private static void InstallHelixSrArchive(string archivePath, string installDir, bool isNgxGeneration)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "helixsr_extract_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                ExtractArchive(archivePath, tempDir);
                var setup = Directory.GetFiles(tempDir, "helixsr-setup.bat", SearchOption.AllDirectories).FirstOrDefault();
                var legacyDll = Directory.GetFiles(tempDir, "amd_fidelityfx_dx12.dll", SearchOption.AllDirectories)
                    .Concat(Directory.GetFiles(tempDir, "amd_fidelityfx_upscaler_dx12.dll", SearchOption.AllDirectories))
                    .FirstOrDefault();

                if (string.IsNullOrWhiteSpace(setup) && string.IsNullOrWhiteSpace(legacyDll))
                    throw new InvalidOperationException("The HelixSR release archive did not contain helixsr-setup.bat or a supported legacy runtime.");

                var releaseRoot = !string.IsNullOrWhiteSpace(setup)
                    ? Path.GetDirectoryName(setup)
                    : Path.GetDirectoryName(legacyDll);
                if (string.IsNullOrWhiteSpace(releaseRoot))
                    throw new InvalidOperationException("Could not determine the HelixSR release folder.");

                CopyDirectoryContents(releaseRoot, installDir, preserveExistingIni: true);

                // A 1.6+ update may be installed over a legacy 1.4.x managed folder.
                // Remove the obsolete FSR 3.1 runtime after the new release is copied so
                // stale files cannot make the setup path look like a legacy release.
                if (isNgxGeneration)
                {
                    foreach (var obsolete in new[]
                    {
                        "amd_fidelityfx_dx12.dll",
                        "amd_fidelityfx_upscaler_dx12.dll",
                        "helixsr_weights.bin",
                        "helixsr_kernels.pak",
                        "helixsr.ini"
                    })
                    {
                        try
                        {
                            var obsoletePath = Path.Combine(installDir, obsolete);
                            if (File.Exists(obsoletePath)) File.Delete(obsoletePath);
                        }
                        catch { }
                    }
                }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }


        private static void RunHelixSrSetup(string installDir, string dlssPath, bool isNgxGeneration, bool isModernFsrGeneration, Action<string, int?> progress = null, bool forceRebuild = false, bool vulkan = false)
        {
            // Prefer PowerShell entry (HelixSR 3.x). The .bat only wraps it and ends with "pause".
            var setupPs1 = Directory.GetFiles(installDir, "helixsr-setup.ps1", SearchOption.AllDirectories).FirstOrDefault();
            var setupBat = Directory.GetFiles(installDir, "helixsr-setup.bat", SearchOption.AllDirectories).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(setupPs1) && string.IsNullOrWhiteSpace(setupBat))
                throw new FileNotFoundException("HelixSR's helixsr-setup.ps1 / helixsr-setup.bat was not found in the release.");

            var setupPath = !string.IsNullOrWhiteSpace(setupPs1) ? setupPs1 : setupBat;
            var setupDir = Path.GetDirectoryName(setupPath) ?? installDir;

            // HelixSR 3.x: helixsr-setup [-Dlss path] [-Rebuild] [-Vulkan] [-Yes]
            // -Yes answers every question with its default. With no game folders passed, the
            // install step leaves discovered Steam games alone (only named folders are touched).
            // -Vulkan (3.3+) builds native HLX DLSS Vulkan kernels; optional and slow — not enabled by default.
            ProcessStartInfo psi;
            if (!string.IsNullOrWhiteSpace(setupPs1) && isModernFsrGeneration)
            {
                var args = new System.Text.StringBuilder();
                args.Append("-NoProfile -ExecutionPolicy Bypass -File \"");
                args.Append(setupPs1);
                args.Append("\" -Yes");
                if (OptiScalerInjectorSettings.PresetKWanted) args.Append(" -PresetK");
                if (!string.IsNullOrWhiteSpace(dlssPath) && File.Exists(dlssPath))
                {
                    args.Append(" -Dlss \"");
                    args.Append(dlssPath);
                    args.Append("\"");
                }
                // -Rebuild only when asked for: it also disables HelixSR's build cache. A missing network is built
                // by setup without it (restored from the cache when the same build is cached).
                if (forceRebuild || vulkan)
                    args.Append(" -Rebuild");
                if (vulkan)
                    args.Append(" -Vulkan");

                psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = args.ToString(),
                    WorkingDirectory = setupDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    // Progress is shown inside Playnite (HelixSR status + progress bar).
                    CreateNoWindow = true
                };
            }
            else
            {
                var setupArgs = new System.Text.StringBuilder();
                if (!isNgxGeneration && !isModernFsrGeneration) setupArgs.Append("-SeparateFiles ");
                if (isModernFsrGeneration) setupArgs.Append(OptiScalerInjectorSettings.PresetKWanted ? "-Yes -PresetK " : "-Yes ");
                if (!string.IsNullOrWhiteSpace(dlssPath) && File.Exists(dlssPath))
                    setupArgs.Append("-Dlss \"").Append(dlssPath).Append("\" ");
                if (isModernFsrGeneration && forceRebuild)
                    setupArgs.Append("-Rebuild ");

                psi = new ProcessStartInfo
                {
                    FileName = setupBat ?? setupPath,
                    Arguments = setupArgs.ToString().Trim(),
                    WorkingDirectory = setupDir,
                    UseShellExecute = true
                };
            }

            int exitCode;
            var setupLog = new System.Text.StringBuilder();
            using (var proc = Process.Start(psi))
            {
                if (proc == null)
                    throw new InvalidOperationException("Failed to start HelixSR setup.");

                if (psi.RedirectStandardOutput)
                {
                    var stdoutDone = new System.Threading.ManualResetEventSlim(false);
                    var stderrDone = new System.Threading.ManualResetEventSlim(false);
                    Action<string> handleLine = line =>
                    {
                        if (string.IsNullOrWhiteSpace(line)) return;
                        lock (setupLog) setupLog.AppendLine(line);
                        var cleaned = line.Trim();
                        // Strip the common "[helixsr-setup]" prefix when present.
                        if (cleaned.StartsWith("[helixsr-setup]", StringComparison.OrdinalIgnoreCase))
                            cleaned = cleaned.Substring("[helixsr-setup]".Length).Trim();
                        int? percent = null;
                        var m = System.Text.RegularExpressions.Regex.Match(cleaned, @"(\d{1,3})\s*%");
                        if (m.Success && int.TryParse(m.Groups[1].Value, out var p) && p >= 0 && p <= 100)
                            percent = p;
                        // Prefer the stage text after the progress bar (e.g. "shaders 141/372").
                        var stage = cleaned;
                        var barIdx = cleaned.LastIndexOf('|');
                        if (barIdx >= 0 && barIdx + 1 < cleaned.Length)
                            stage = cleaned.Substring(barIdx + 1).Trim();
                        progress?.Invoke(string.IsNullOrWhiteSpace(stage) ? cleaned : stage, percent);
                    };
                    proc.OutputDataReceived += (s, e) =>
                    {
                        if (e.Data == null) stdoutDone.Set();
                        else handleLine(e.Data);
                    };
                    proc.ErrorDataReceived += (s, e) =>
                    {
                        if (e.Data == null) stderrDone.Set();
                        else handleLine(e.Data);
                    };
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();
                    proc.WaitForExit();
                    stdoutDone.Wait(2000);
                    stderrDone.Wait(2000);
                }
                else
                {
                    proc.WaitForExit();
                }

                exitCode = proc.ExitCode;
            }

            if (isNgxGeneration)
            {
                var nvngx = Path.Combine(setupDir, "nvngx.dll");
                var manualProxy = Path.Combine(setupDir, "manual-install", "dxgi.dll");
                if (!File.Exists(nvngx) || !File.Exists(manualProxy))
                    throw new InvalidOperationException(
                        "HelixSR setup did not generate the 1.6.x runtime (nvngx.dll/manual-install\\dxgi.dll missing). " +
                        "Setup exit code: " + exitCode + ".");
                return;
            }

            var weights = Path.Combine(setupDir, "helixsr_weights.bin");
            var kernels = Path.Combine(setupDir, "helixsr_kernels.pak");
            var dx12 = Path.Combine(setupDir, "amd_fidelityfx_dx12.dll");
            var upscaler = Path.Combine(setupDir, "amd_fidelityfx_upscaler_dx12.dll");

            // HelixSR 1.8+ appends the network to its runtime DLL and removes the two separate files,
            // so a built network is either embedded in the DLL or present as weights + kernels.
            // Where that DLL lives depends on the release: HelixSR <= 3.0 builds it into an amd_fidelityfx_*.dll
            // next to the setup, HelixSR 3.1+ into HelixSR\helixsr.dll. Look in both places, and accept any DLL
            // that carries the network rather than only the two FSR 3.1 file names.
            var builtRuntime = HelixSrToggler.FindBuiltRuntimeDll(setupDir);
            var networkEmbedded = builtRuntime != null;
            var networkSeparate = File.Exists(weights) && File.Exists(kernels);
            if (!networkEmbedded && !networkSeparate)
            {
                var logTail = setupLog.Length == 0
                    ? string.Empty
                    : "\n\nSetup output (tail):\n" + (
                        setupLog.Length > 2000
                            ? setupLog.ToString(setupLog.Length - 2000, 2000)
                            : setupLog.ToString());
                throw new InvalidOperationException(
                    "HelixSR setup did not build the network (no network inside the runtime DLL and no helixsr_weights.bin / helixsr_kernels.pak). " +
                    "Looked in: " + setupDir + " and " + Path.Combine(setupDir, "HelixSR") + ". " +
                    "Setup exit code: " + exitCode + "." +
                    "\n\nLeave the setup window open until shader compile finishes (DirectX Compiler in Task Manager). " +
                    "If it keeps failing, run helixsr-setup.bat yourself in that folder with a local DLSS DLL." +
                    logTail);
            }

            if (isModernFsrGeneration && !networkEmbedded && !File.Exists(dx12) && !File.Exists(upscaler))
                throw new InvalidOperationException(
                    "HelixSR 1.7+ setup built the network, but no runtime DLL was found. " +
                    "Setup exit code: " + exitCode + ".");

            // HelixSR 1.7's setup also tries to install/update detected games. That stage can
            // return exit 1 even after the network and runtime were built successfully. The
            // extension manages game propagation itself, so treat a valid generated runtime as
            // success and do not throw merely because the upstream game-install stage failed.

            if (!string.Equals(Path.GetFullPath(setupDir).TrimEnd('\\'), Path.GetFullPath(installDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(weights)) File.Copy(weights, Path.Combine(installDir, "helixsr_weights.bin"), true);
                if (File.Exists(kernels)) File.Copy(kernels, Path.Combine(installDir, "helixsr_kernels.pak"), true);
                if (File.Exists(dx12)) File.Copy(dx12, Path.Combine(installDir, "amd_fidelityfx_dx12.dll"), true);
                if (File.Exists(upscaler)) File.Copy(upscaler, Path.Combine(installDir, "amd_fidelityfx_upscaler_dx12.dll"), true);
                if (builtRuntime != null)
                {
                    // Keep the built DLL at the same relative place (HelixSR\helixsr.dll for 3.1+).
                    var relative = builtRuntime.Substring(setupDir.TrimEnd('\\', '/').Length).TrimStart('\\', '/');
                    var runtimeDest = Path.Combine(installDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(runtimeDest));
                    File.Copy(builtRuntime, runtimeDest, true);
                }
            }
        }


        private string GetHelixSrDlssCachePath()
        {
            var cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OptiScalerInjector",
                "HelixSR");
            Directory.CreateDirectory(cacheDir);
            return Path.Combine(cacheDir, HelixSrDlssFileName);
        }

        private async Task<string> EnsureHelixSrDlssCacheAsync(bool allowPrompt = true)
        {
            var cached = GetHelixSrDlssCachePath();
            if (File.Exists(cached) && new FileInfo(cached).Length > 0)
                return cached;

            if (!allowPrompt)
                throw new InvalidOperationException("The DLSS setup cache is missing; update HelixSR manually.");

            var answer = ShowPopupMessage(
                "HelixSR needs NVIDIA DLSS 310.7.0 to build its local network.\n\n" +
                "The extension can download that exact DLL once from NVIDIA's official GitHub and keep a private local cache so future HelixSR updates do not ask for it again.\n\n" +
                "Download and cache it now?",
                "OptiScaler Manager — HelixSR setup",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
                throw new OperationCanceledException("HelixSR setup was cancelled because the cached DLSS source is missing.");

            SetHelixSrStatus("Downloading NVIDIA DLSS 310.7.0 once for the HelixSR setup cache…");
            await Task.Run(() => DownloadFile(HelixSrDlssDownloadUrl, cached)).ConfigureAwait(true);
            if (!File.Exists(cached) || new FileInfo(cached).Length == 0)
                throw new InvalidOperationException("The cached NVIDIA DLSS download was empty or missing.");
            return cached;
        }

        private static string ReadInstalledHelixSrVersion(string installDir)
        {
            try
            {
                var marker = Path.Combine(installDir, HelixSrVersionMarkerFileName);
                return File.Exists(marker) ? File.ReadAllText(marker).Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string ReadInstalledHelixSrAssetRevision(string installDir)
        {
            try
            {
                var marker = Path.Combine(installDir, ManagedUpdateChecker.HelixReleaseAssetMarker);
                return File.Exists(marker) ? File.ReadAllText(marker).Trim() : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void WriteInstalledHelixSrVersion(string installDir, string tag, string assetFingerprint = null)
        {
            Directory.CreateDirectory(installDir);
            File.WriteAllText(Path.Combine(installDir, HelixSrVersionMarkerFileName), tag ?? string.Empty);
            var assetMarker = Path.Combine(installDir, ManagedUpdateChecker.HelixReleaseAssetMarker);
            if (!string.IsNullOrWhiteSpace(assetFingerprint))
                File.WriteAllText(assetMarker, assetFingerprint);
            else
            {
                try { if (File.Exists(assetMarker)) File.Delete(assetMarker); } catch { }
            }
        }

        // ---- HelixSR network cache -------------------------------------------------------------
        // A HelixSR 1.8+ setup appends the built network (plus a footer) to its runtime DLL. The bytes it
        // appended are saved once after a real build; later updates append them to the new release's DLL
        // instead of recompiling the DLSS shaders. Delete %LocalAppData%\OptiScalerInjector\HelixSR\network.*
        // to force a full rebuild on the next install.
        private static readonly string[] HelixSrRuntimeDllNames = { "amd_fidelityfx_dx12.dll", "amd_fidelityfx_upscaler_dx12.dll" };

        private static string HelixSrNetworkCacheDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OptiScalerInjector", "HelixSR");
        }

        // Every top-level DLL that does not carry a network yet, with its length before setup runs.
        private static Dictionary<string, long> SnapshotHelixSrRuntimeLengths(string installDir)
        {
            var lengths = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var path in Directory.GetFiles(installDir, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    if (!HelixSrToggler.HasEmbeddedNetwork(path))
                        lengths[Path.GetFileName(path)] = new FileInfo(path).Length;
                }
            }
            catch { }
            return lengths;
        }

        // "3.3" for tag v3.3.0. A network built by one HelixSR series is only reused by the same series: a new
        // minor/major release can add network parts (e.g. Full in 3.2.1, Vulkan / Full GPU paths in 3.3),
        // and re-attaching an older network would silently give the old feature set. Patch releases (3.3.x) reuse it.
        private static string HelixSrSeries(string tag)
        {
            Version version;
            return TryParseReleaseVersion(tag, out version) ? version.Major + "." + version.Minor : (tag ?? string.Empty).Trim();
        }

        private static void SaveHelixSrNetworkCache(string installDir, Dictionary<string, long> lengthsBeforeSetup, string tag)
        {
            try
            {
                foreach (var pair in lengthsBeforeSetup)
                {
                    var name = pair.Key;
                    var before = pair.Value;
                    var path = Path.Combine(installDir, name);
                    if (!File.Exists(path) || !HelixSrToggler.HasEmbeddedNetwork(path)) continue;
                    var total = new FileInfo(path).Length;
                    if (total <= before) continue;

                    var dir = HelixSrNetworkCacheDir();
                    Directory.CreateDirectory(dir);
                    var binPath = Path.Combine(dir, "network.bin");
                    using (var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var dst = new FileStream(binPath, FileMode.Create, FileAccess.Write))
                    {
                        src.Seek(before, SeekOrigin.Begin);
                        src.CopyTo(dst);
                    }
                    File.WriteAllLines(Path.Combine(dir, "network.meta"), new[] { name, HelixSrDlssFileName, HelixSrSeries(tag) });
                    return;
                }
            }
            catch { }
        }

        // Built DLLs left from an older release. Their network is kept in the cache, so removing them is safe
        // and makes sure only the new release's DLL (plus a rebuilt or re-attached network) is ever picked up.
        private static void RemoveStaleBuiltHelixSrRuntime(string installDir)
        {
            try
            {
                // Both layouts: the install folder itself (HelixSR <= 3.0) and its HelixSR subfolder (3.1+).
                foreach (var folder in HelixSrToggler.RuntimeFolders(installDir).Where(Directory.Exists))
                {
                    foreach (var path in Directory.GetFiles(folder, "*.dll", SearchOption.TopDirectoryOnly))
                    {
                        if (!HelixSrToggler.HasEmbeddedNetwork(path)) continue;
                        try { File.Delete(path); } catch { }
                    }
                }
            }
            catch { }
        }

        private static bool TryReuseHelixSrNetwork(string installDir, string tag, out string reason)
        {
            reason = null;
            try
            {
                var dir = HelixSrNetworkCacheDir();
                var binPath = Path.Combine(dir, "network.bin");
                var metaPath = Path.Combine(dir, "network.meta");
                if (!File.Exists(binPath) || !File.Exists(metaPath))
                {
                    reason = "no previously built network is cached";
                    return false;
                }

                var meta = File.ReadAllLines(metaPath);
                if (meta.Length < 2 || !string.Equals(meta[1].Trim(), HelixSrDlssFileName, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "the cached network was built from a different DLSS source";
                    return false;
                }

                var cachedSeries = meta.Length >= 3 ? meta[2].Trim() : string.Empty;
                var wantedSeries = HelixSrSeries(tag);
                if (!string.Equals(cachedSeries, wantedSeries, StringComparison.OrdinalIgnoreCase))
                {
                    reason = string.IsNullOrEmpty(cachedSeries)
                        ? "the cached network has no version info (it was built by an older extension)"
                        : $"the cached network was built by HelixSR {cachedSeries}.x and this is {wantedSeries}.x, which can add network parts";
                    return false;
                }

                // The DLL the network belongs to: the one it was built into, else any runtime DLL without a network.
                var target = Path.Combine(installDir, meta[0].Trim());
                if (!File.Exists(target))
                {
                    target = Directory.GetFiles(installDir, "*.dll", SearchOption.TopDirectoryOnly)
                        .FirstOrDefault(f =>
                        {
                            var n = Path.GetFileName(f);
                            return HelixSrRuntimeDllNames.Any(r => string.Equals(r, n, StringComparison.OrdinalIgnoreCase)) &&
                                   !HelixSrToggler.HasEmbeddedNetwork(f);
                        });
                }
                if (target == null || !File.Exists(target))
                {
                    reason = "the new release has no runtime DLL to attach the cached network to";
                    return false;
                }
                if (HelixSrToggler.HasEmbeddedNetwork(target)) return true;

                var originalLength = new FileInfo(target).Length;
                try
                {
                    using (var src = new FileStream(binPath, FileMode.Open, FileAccess.Read))
                    using (var dst = new FileStream(target, FileMode.Append, FileAccess.Write))
                        src.CopyTo(dst);
                    if (HelixSrToggler.HasEmbeddedNetwork(target)) return true;
                }
                catch { }

                // Undo a partial or invalid append so the normal setup starts from the release DLL.
                try { using (var fs = new FileStream(target, FileMode.Open, FileAccess.Write)) fs.SetLength(originalLength); } catch { }
                reason = "the cached network could not be attached";
                return false;
            }
            catch (Exception ex)
            {
                reason = "the network cache could not be read (" + ex.Message + ")";
                return false;
            }
        }

        private static bool CanReuseSeparateNetworkFiles(string previousTag, string newTag, string installDir)
        {
            // No local separate-files build means setup is mandatory.
            if (!File.Exists(Path.Combine(installDir, "helixsr_weights.bin")) ||
                !File.Exists(Path.Combine(installDir, "helixsr_kernels.pak")))
                return false;

            Version previous;
            Version next;
            if (!TryParseReleaseVersion(previousTag, out previous) || !TryParseReleaseVersion(newTag, out next))
                return false;

            // HelixSR's release notes treat network-format changes as setup-requiring
            // feature/minor updates (1.3 -> 1.4), while 1.4.0 -> 1.4.1 explicitly keeps
            // the separate network files compatible. Reuse only within the same major/minor
            // series; a new minor version safely forces one rebuild.
            return previous.Major == next.Major && previous.Minor == next.Minor;
        }

        private static bool TryParseReleaseVersion(string tag, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(tag)) return false;
            var text = tag.Trim();
            if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase)) text = text.Substring(1);
            return Version.TryParse(text, out version);
        }

        private static bool IsHelixSrNgxGeneration(string tag)
        {
            Version version;
            // HelixSR 1.6.x briefly used the NGX/nvngx.dll layout.
            // 1.7.0 moved back to the FSR 3.1-facing layout, so do not classify
            // every version >= 1.6 as NGX.
            return TryParseReleaseVersion(tag, out version) &&
                   version.Major == 1 && version.Minor == 6;
        }

        private static bool IsHelixSrModernFsrGeneration(string tag)
        {
            Version version;
            return TryParseReleaseVersion(tag, out version) &&
                   (version.Major > 1 || (version.Major == 1 && version.Minor >= 7));
        }

        /// <summary>
        /// True when a modern HelixSR install has everything needed for game use:
        /// built network, Preset K, and HLX FSR 4. Builds a human-readable summary of what is present/missing.
        /// </summary>
        private static bool IsHelixSrPackageComplete(string helixSrFolder, out string summary)
        {
            summary = null;
            if (string.IsNullOrWhiteSpace(helixSrFolder) || !Directory.Exists(helixSrFolder))
            {
                summary = "HelixSR folder is missing";
                return false;
            }

            var hasNetwork = HelixSrToggler.HasBuiltNetwork(helixSrFolder);
            var hasPresetK = HelixSrToggler.HasPresetK(helixSrFolder);
            var hasHlx = HelixSrToggler.HasHlxFsr4(helixSrFolder);

            var parts = new List<string>();
            if (hasNetwork) parts.Add("network built");
            else parts.Add("network missing");
            if (hasPresetK) parts.Add("Preset K present");
            else if (OptiScalerInjectorSettings.PresetKWanted) parts.Add("Preset K missing");
            if (hasHlx) parts.Add("HLX FSR 4 present");
            else parts.Add("HLX FSR 4 missing");

            summary = string.Join("; ", parts);
            return hasNetwork && (hasPresetK || !OptiScalerInjectorSettings.PresetKWanted) && hasHlx;
        }

        private static int GetHelixSrGeneration(string tag)
        {
            if (IsHelixSrNgxGeneration(tag)) return 16;
            if (IsHelixSrModernFsrGeneration(tag)) return 17;
            return 14;
        }

        private static void PrepareHelixSrInstallDirectory(string installDir, string previousTag, string newTag)
        {
            // The upstream layout changed twice in quick succession (1.4 -> 1.6 -> 1.7).
            // Never overlay one generation on top of another: stale setup/install scripts can
            // make the new setup build the network successfully and then fail its game stage.
            if (!Directory.Exists(installDir))
            {
                Directory.CreateDirectory(installDir);
                return;
            }

            if (GetHelixSrGeneration(previousTag) == GetHelixSrGeneration(newTag)) return;

            try { Directory.Delete(installDir, true); } catch { }
            Directory.CreateDirectory(installDir);
        }

        private static HelixSrDownloadInfo GetLatestHelixSrDownload()
        {
            // Pick the newest HelixSR release that supports Windows. 1.5.x is skipped, while
            // 1.6+ is accepted and handled through the NGX/DLSS layout.
            var release = ManagedUpdateChecker.GetLatestWindowsCompatibleHelixRelease();
            var url = ManagedUpdateChecker.GetZipAssetUrl(release);
            if (string.IsNullOrWhiteSpace(url))
                throw new InvalidOperationException("The newest Windows-compatible HelixSR release has no ZIP asset.");
            return new HelixSrDownloadInfo
            {
                Tag = string.IsNullOrWhiteSpace(release.tag_name) ? "latest-compatible" : release.tag_name,
                Url = url,
                FileName = Path.GetFileName(new Uri(url).LocalPath),
                AssetFingerprint = ManagedUpdateChecker.GetHelixReleaseAssetFingerprint(release)
            };
        }

        // ---- Live download progress ------------------------------------------------------------
        // Every download goes through DownloadFile, which reports to the progress panel at the top of the
        // settings page. Callers run it on a worker thread (Task.Run), so blocking on the async download is safe.
        private static OptiScalerInjectorSettingsView activeView;

        private static void DownloadFile(string url, string destination)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var name = Path.GetFileName(destination);
            const int maxAttempts = 3;
            Exception lastError = null;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                var clock = Stopwatch.StartNew();
                long lastReportMs = -1000;
                long lastBytes = 0;
                var ok = false;
                LogActivityStatic(attempt == 1
                    ? "Downloading " + name + "…"
                    : "Retrying download of " + name + " (attempt " + attempt + "/" + maxAttempts + ")…");
                ReportDownloadProgress(name, 0, -1, 0);
                try
                {
                    // Wipe a partial file from a previous failed attempt.
                    try { if (File.Exists(destination)) File.Delete(destination); } catch { }

                    using (var client = new WebClient())
                    {
                        client.Headers[HttpRequestHeader.UserAgent] = "OptiScalerInjector";
                        client.DownloadProgressChanged += (s, e) =>
                        {
                            lastBytes = e.BytesReceived;
                            var ms = clock.ElapsedMilliseconds;
                            var done = e.TotalBytesToReceive > 0 && e.BytesReceived >= e.TotalBytesToReceive;
                            if (!done && ms - lastReportMs < 100) return;
                            lastReportMs = ms;
                            var speed = ms > 0 ? e.BytesReceived * 1000.0 / ms : 0;
                            ReportDownloadProgress(name, e.BytesReceived, e.TotalBytesToReceive, speed);
                        };
                        client.DownloadFileTaskAsync(new Uri(url), destination).GetAwaiter().GetResult();
                        ok = true;
                    }
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    var transient = IsTransientDownloadError(ex);
                    ReportDownloadFinished(name, lastBytes, false);
                    if (!transient || attempt >= maxAttempts)
                        throw new InvalidOperationException(
                            "Download failed: " + name + " — " + ex.Message +
                            (transient ? " (GitHub timed out; try again in a minute or use Install from archive…)" : ""),
                            ex);
                    // Brief pause before retry on 502/503/504.
                    System.Threading.Thread.Sleep(1500 * attempt);
                    continue;
                }
                finally
                {
                    if (ok) ReportDownloadFinished(name, lastBytes, true);
                }

                if (ok) return;
            }

            throw lastError ?? new InvalidOperationException("Download failed: " + name);
        }

        private static bool IsTransientDownloadError(Exception ex)
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                var msg = e.Message ?? string.Empty;
                if (msg.IndexOf("504", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("503", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("502", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("Gateway Timeout", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    msg.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                if (e is WebException webEx)
                {
                    if (webEx.Status == WebExceptionStatus.Timeout ||
                        webEx.Status == WebExceptionStatus.ReceiveFailure ||
                        webEx.Status == WebExceptionStatus.ConnectFailure)
                        return true;
                    if (webEx.Response is HttpWebResponse http &&
                        ((int)http.StatusCode == 502 || (int)http.StatusCode == 503 || (int)http.StatusCode == 504))
                        return true;
                }
            }
            return false;
        }

        private static void ReportDownloadProgress(string fileName, long received, long total, double bytesPerSecond)
        {
            var view = activeView;
            if (view == null) return;
            view.Dispatcher.BeginInvoke(new Action(() => view.ApplyDownloadProgress(fileName, received, total, bytesPerSecond, false)));
        }

        private static void ReportDownloadFinished(string fileName, long bytes, bool ok)
        {
            var view = activeView;
            if (view == null) return;
            view.Dispatcher.BeginInvoke(new Action(() =>
            {
                view.ApplyDownloadProgress(fileName, bytes, bytes, 0, true);
                view.LogActivity(ok
                    ? "Downloaded " + fileName + (bytes > 0 ? " (" + FormatDownloadBytes(bytes) + ")" : string.Empty)
                    : "Download failed: " + fileName);
            }));
        }

        private void ApplyDownloadProgress(string fileName, long received, long total, double bytesPerSecond, bool finished)
        {
            if (DownloadProgressPanel == null) return;
            if (finished)
            {
                DownloadProgressPanel.Visibility = Visibility.Collapsed;
                return;
            }

            DownloadProgressPanel.Visibility = Visibility.Visible;
            if (total > 0)
            {
                var percent = Math.Min(100.0, received * 100.0 / total);
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = percent;
                DownloadProgressText.Text =
                    $"Downloading {fileName} — {FormatDownloadBytes(received)} of {FormatDownloadBytes(total)} ({percent:0}%)" +
                    (bytesPerSecond > 0 ? $" · {FormatDownloadBytes((long)bytesPerSecond)}/s" : string.Empty);
            }
            else
            {
                DownloadProgressBar.IsIndeterminate = true;
                DownloadProgressText.Text = $"Downloading {fileName}…" + (received > 0 ? " " + FormatDownloadBytes(received) : string.Empty);
            }
        }

        private static string FormatDownloadBytes(long bytes)
        {
            if (bytes >= 1024L * 1024L) return (bytes / 1048576.0).ToString("0.0") + " MB";
            if (bytes >= 1024L) return (bytes / 1024.0).ToString("0") + " KB";
            return bytes + " B";
        }

        private void SetHelixSrStatus(string text)
        {
            // The current downloads UI uses the shared status line for every channel.
            SetDownloadStatus(text);
        }

        private sealed class HelixSrDownloadInfo
        {
            public string Tag { get; set; }
            public string Url { get; set; }
            public string FileName { get; set; }
            public string AssetFingerprint { get; set; }
        }


        private void Fsr4OverrideVariantCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateFsr4VariantPanel();
        }

        private string GetSelectedFsr4OverrideVariant()
        {
            var selected = Fsr4OverrideVariantCombo?.SelectedItem as ComboBoxItem;
            return Fsr4ShaderOverrideToggler.NormalizeVariant(selected?.Tag as string ?? "exact");
        }

        private async void Fsr4OverrideDownload_Click(object sender, RoutedEventArgs e)
        {
            var variant = GetSelectedFsr4OverrideVariant();
            var label = Fsr4OverrideInstallButton?.Content as string;
            // "Verify" on an installed variant must not download anything unless it is actually outdated.
            if (string.Equals(label, "Download", StringComparison.OrdinalIgnoreCase) || !IsFsr4OverrideVariantInstalled(variant))
            {
                await InstallFsr4OverrideVariantAsync(variant).ConfigureAwait(true);
                return;
            }

            if (await VerifyFsr4OverrideVariantAsync(variant, string.Equals(label, "Update", StringComparison.OrdinalIgnoreCase)).ConfigureAwait(true))
                await InstallFsr4OverrideVariantAsync(variant).ConfigureAwait(true);
        }

        private bool IsFsr4OverrideVariantInstalled(string variant)
        {
            if (Settings == null || string.IsNullOrWhiteSpace(Settings.Fsr4ShaderOverrideFolder)) return false;
            var package = Fsr4ShaderOverrideToggler.NormalizePackage(Settings.Fsr4ShaderOverridePackage);
            var dll = Path.Combine(Settings.Fsr4ShaderOverrideFolder, package, Fsr4ShaderOverrideToggler.NormalizeVariant(variant), "amd_fidelityfx_upscaler_dx12.dll");
            return File.Exists(dll);
        }

        /// <summary>
        /// Verify for an installed Cyboman variant: checks the local DLL and compares the installed release tag with
        /// the newest one (a release lookup only, no archive download). Returns true only when a download should
        /// happen: the variant is outdated (asked first, unless <paramref name="updateRequested"/>), its version is
        /// unknown, or the DLL is missing/empty and the user agrees to re-download it.
        /// </summary>
        private async Task<bool> VerifyFsr4OverrideVariantAsync(string variant, bool updateRequested)
        {
            if (Settings == null) return false;
            const string title = "OptiScaler Manager — FSR4 overrides";
            var package = Fsr4ShaderOverrideToggler.NormalizePackage(Settings.Fsr4ShaderOverridePackage);
            var variantName = Fsr4ShaderOverrideToggler.NormalizeVariant(variant);
            var root = Path.Combine(Settings.Fsr4ShaderOverrideFolder, package, variantName);
            var dll = Path.Combine(root, "amd_fidelityfx_upscaler_dx12.dll");
            var what = package + " / " + variantName;

            long size = 0;
            var looksValid = false;
            try
            {
                var fi = new FileInfo(dll);
                size = fi.Exists ? fi.Length : 0;
                if (size > 1024)
                {
                    using (var fs = File.OpenRead(dll))
                        looksValid = fs.ReadByte() == 'M' && fs.ReadByte() == 'Z';
                }
            }
            catch { }

            if (!looksValid)
            {
                var redo = ShowPopupMessage(
                    "The DLL for " + what + " is missing, empty or not a valid Windows DLL:\n" + dll +
                    "\n\nDownload it again?",
                    title, MessageBoxButton.YesNo, MessageBoxImage.Warning);
                return redo == MessageBoxResult.Yes;
            }

            var installed = NormalizeCybomanMarker(ReadVersionMarker(root, ".version"));

            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            string latest = null;
            Exception checkError = null;
            try
            {
                SetFsr4OverrideStatus("Checking latest release…");
                latest = await Task.Run(() => ManagedUpdateChecker.GetLatestCybomanRelease(package)?.tag_name).ConfigureAwait(true);
            }
            catch (Exception ex) { checkError = ex; }
            finally
            {
                Mouse.OverrideCursor = null;
                SetBusy(false);
                SetFsr4OverrideStatus(string.Empty);
            }

            var sizeText = (size / 1024.0 / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";

            if (checkError != null || string.IsNullOrWhiteSpace(latest))
            {
                ShowPopupMessage(
                    "Could not check for a newer release:\n" + (checkError?.Message ?? "No release version was returned.") +
                    "\n\n" + what + " DLL is present (" + sizeText + ")." +
                    "\nInstalled version: " + (string.IsNullOrWhiteSpace(installed) ? "(unknown)" : installed) +
                    "\n\nNothing was downloaded or changed.",
                    title, MessageBoxButton.OK, MessageBoxImage.Warning);
                RefreshInstallButtonLabels();
                return false;
            }

            if (SameVersion(installed, latest))
            {
                SetFsr4OverrideStatus(string.Empty);
                ShowPopupMessage(
                    what + " is installed and up to date.\n\nVersion: " + latest + "\nDLL: present (" + sizeText + ")" +
                    "\n\nNo download was started.",
                    title, MessageBoxButton.OK, MessageBoxImage.Information);
                RefreshInstallButtonLabels();
                return false;
            }

            if (string.IsNullOrWhiteSpace(installed))
            {
                var track = ShowPopupMessage(
                    what + " DLL is present (" + sizeText + "), but its version is unknown (installed manually or by an older version of this extension).\n\n" +
                    "Latest release: " + latest + "\n\nYes = download " + latest + " and replace it (the version is tracked from then on).\nNo = leave it as it is.",
                    title, MessageBoxButton.YesNo, MessageBoxImage.Question);
                return track == MessageBoxResult.Yes;
            }

            if (updateRequested) return true; // button said "Update" and the tags really differ

            var update = ShowPopupMessage(
                "A newer release is available for " + what + ".\n\nInstalled: " + installed + "\nLatest: " + latest +
                "\n\nDownload and update now?",
                title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            return update == MessageBoxResult.Yes;
        }

        private void Fsr4OverrideRemove_Click(object sender, RoutedEventArgs e)
        {
            var variant = GetSelectedFsr4OverrideVariant();
            RemoveCybomanVariant(variant, Fsr4ShaderOverrideToggler.ModeForVariant(variant));
        }

        private void Fsr4OverridePackageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsInitialized) Dispatcher.BeginInvoke(new Action(RefreshInstallButtonLabels));
        }

        private void UpdateFsr4VariantPanel()
        {
            if (Fsr4OverrideVariantCombo == null) return;
            RefreshInstallButtonLabels();
        }

        private void Fsr4OverrideExactRemove_Click(object sender, RoutedEventArgs e)
        {
            RemoveCybomanVariant("exact", "FSR 4.1.2 Cyboman Exact");
        }

        private void Fsr4OverrideLossyRemove_Click(object sender, RoutedEventArgs e)
        {
            RemoveCybomanVariant("lossy", "FSR 4.1.2 Cyboman Lossy");
        }

        private void Fsr4OverrideLossy2Remove_Click(object sender, RoutedEventArgs e)
        {
            RemoveCybomanVariant("lossy2", Fsr4ShaderOverrideToggler.ModeLossy2);
        }

        private void RemoveCybomanVariant(string variant, string modeName)
        {
            if (Settings == null) return;
            try
            {
                foreach (var package in Fsr4ShaderOverrideToggler.AllPackageFolders)
                {
                    var dir = Path.Combine(Settings.Fsr4ShaderOverrideFolder, package, variant);
                    DeleteManagedPathFully(dir);
                }
                // Drop empty package / FSR4ShaderOverrides folders if nothing else remains.
                foreach (var package in Fsr4ShaderOverrideToggler.AllPackageFolders)
                    DeleteManagedPathFully(Path.Combine(Settings.Fsr4ShaderOverrideFolder, package));
                DeleteManagedPathFully(Settings.Fsr4ShaderOverrideFolder);
            }
            catch (Exception ex)
            {
                ShowPopupMessage(ex.Message, "OptiScaler Manager — remove " + modeName, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            ClearRemovedFsrModeSelections(modeName);
            SetFsr4OverrideStatus("Removed managed " + modeName + " files.");
            Settings.Persist();
            RefreshInstallButtonLabels();
        }

        private void RemoveManagedFsrSource(string modeName, string directory)
        {
            if (Settings == null) return;
            try
            {
                DeleteManagedPathFully(directory);
                ClearRemovedFsrModeSelections(modeName);
                Settings.Persist();
            }
            catch (Exception ex)
            {
                ShowPopupMessage(ex.Message, "OptiScaler Manager — remove " + modeName, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ClearRemovedFsrModeSelections(string modeName)
        {
            if (Settings == null || string.IsNullOrWhiteSpace(modeName)) return;
            if (string.Equals(Settings.Fsr4DefaultMode, modeName, StringComparison.OrdinalIgnoreCase))
                Settings.Fsr4DefaultMode = "Off";
            var ids = Settings.Fsr4ModeOverrides
                .Where(kv => string.Equals(kv.Value, modeName, StringComparison.OrdinalIgnoreCase))
                .Select(kv => kv.Key).ToList();
            foreach (var id in ids) Settings.Fsr4ModeOverrides[id] = "Off";
        }

        private async void Fsr4OverrideExactDownloadLatest_Click(object sender, RoutedEventArgs e)
        {
            await InstallFsr4OverrideVariantAsync("exact");
        }

        private async void Fsr4OverrideLossyDownloadLatest_Click(object sender, RoutedEventArgs e)
        {
            await InstallFsr4OverrideVariantAsync("lossy");
        }

        private async void Fsr4OverrideLossy2DownloadLatest_Click(object sender, RoutedEventArgs e)
        {
            await InstallFsr4OverrideVariantAsync("lossy2");
        }

        private async void Fsr4OverrideLiteExactDownloadLatest_Click(object sender, RoutedEventArgs e)
        {
            await InstallFsr4OverrideVariantAsync("4.1.2l-exact");
        }

        private async void Fsr4OverrideLiteLossyDownloadLatest_Click(object sender, RoutedEventArgs e)
        {
            await InstallFsr4OverrideVariantAsync("4.1.2l-lossy");
        }

        private void Fsr4OverrideLiteExactRemove_Click(object sender, RoutedEventArgs e)
        {
            RemoveCybomanVariant("4.1.2l-exact", Fsr4ShaderOverrideToggler.ModeLiteExact);
        }

        private void Fsr4OverrideLiteLossyRemove_Click(object sender, RoutedEventArgs e)
        {
            RemoveCybomanVariant("4.1.2l-lossy", Fsr4ShaderOverrideToggler.ModeLiteLossy);
        }

        private async System.Threading.Tasks.Task InstallFsr4OverrideVariantAsync(string variant)
        {
            if (Settings == null) return;
            if (string.IsNullOrWhiteSpace(Settings.OptiScalerFolder) || !Directory.Exists(Settings.OptiScalerFolder))
            {
                ShowPopupMessage("Set or install the OptiScaler folder first.", "OptiScaler Manager — FSR4 overrides", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var package = Fsr4ShaderOverrideToggler.NormalizePackage(Settings.Fsr4ShaderOverridePackage);
            var variantName = Fsr4ShaderOverrideToggler.NormalizeVariant(variant);
            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            string archivePath = null;
            var success = false;
            try
            {
                SetFsr4OverrideStatus("Checking latest release…");
                var info = await Task.Run(() => GetLatestFsr4OverrideDownload(package)).ConfigureAwait(true);
                var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptiScalerInjector", "Downloads");
                Directory.CreateDirectory(cacheDir);
                archivePath = Path.Combine(cacheDir, info.FileName);
                SetFsr4OverrideStatus("Downloading " + info.Tag + "…");
                await Task.Run(() => DownloadFile(info.Url, archivePath)).ConfigureAwait(true);

                var temp = Path.Combine(Path.GetTempPath(), "fsr4_override_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                try
                {
                    ExtractArchive(archivePath, temp);
                    var src = Directory.GetFiles(temp, "amd_fidelityfx_upscaler_dx12.dll", SearchOption.AllDirectories)
                        .FirstOrDefault(f => string.Equals(new DirectoryInfo(Path.GetDirectoryName(f)).Name, variantName, StringComparison.OrdinalIgnoreCase));
                    if (src == null)
                        throw new InvalidOperationException("The release archive did not contain the " + variantName + " FSR4 override DLL.");

                    var root = Path.Combine(Settings.Fsr4ShaderOverrideFolder, package, variantName);
                    Directory.CreateDirectory(root);
                    File.Copy(src, Path.Combine(root, "amd_fidelityfx_upscaler_dx12.dll"), true);
                    if (variantName != "exact")
                    {
                        // Each lossy folder carries its own WARNING.txt next to the DLL.
                        var warning = Path.Combine(Path.GetDirectoryName(src), "WARNING.txt");
                        if (File.Exists(warning)) File.Copy(warning, Path.Combine(root, "WARNING.txt"), true);
                    }
                    File.WriteAllText(Path.Combine(root, ".version"), info.Tag ?? "latest");
                }
                finally { try { Directory.Delete(temp, true); } catch { } }

                SetFsr4OverrideStatus(string.Empty);
                ShowPopupMessage(
                    "Cyboman DLL downloaded and saved: " + package + " / " + variantName + ".\n\n" +
                    "No game files were changed, and OptiScaler payloads were not updated.",
                    "Cyboman FSR 4.1.2", MessageBoxButton.OK, MessageBoxImage.Information);
                success = true;
                RefreshInstallButtonLabels();
            }
            catch (Exception ex)
            {
                SetFsr4OverrideStatus("Install/update failed.");
                ShowPopupMessage(ex.Message, "OptiScaler Manager — FSR4 overrides", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (success && !string.IsNullOrWhiteSpace(archivePath)) try { File.Delete(archivePath); } catch { }
                Mouse.OverrideCursor = null;
                SetBusy(false);
            }
        }

        private void SetFsr4OverrideStatus(string text)
        {
            if (!string.IsNullOrWhiteSpace(text)) LogActivity(text);
            if (Fsr4OverrideStatusText == null) return;
            Fsr4OverrideStatusText.Text = text ?? string.Empty;
            Fsr4OverrideStatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string NormalizeCybomanMarker(string marker)
        {
            if (string.IsNullOrWhiteSpace(marker)) return string.Empty;
            var value = marker.Trim();
            if (!value.StartsWith("archive:", StringComparison.OrdinalIgnoreCase)) return value;
            var match = Regex.Match(value, @"(?<date>20\d{2}-\d{2}-\d{2})", RegexOptions.IgnoreCase);
            return match.Success ? "dll-" + match.Groups["date"].Value : string.Empty;
        }

        private static HelixSrDownloadInfo GetLatestFsr4OverrideDownload(string package)
        {
            // Newest release that actually carries the DLL zip (the repo also publishes timing kits).
            var release = ManagedUpdateChecker.GetLatestCybomanRelease(package);
            // The .7z is 5.6 MB, the .zip 82 MB (same files). Use the .7z when a 7-Zip is available to extract it.
            var url = ManagedUpdateChecker.GetCybomanAssetUrl(release, package, prefer7z: FindSevenZip() != null);
            if (string.IsNullOrWhiteSpace(url))
                throw new InvalidOperationException("No matching .7z or .zip asset was found in the latest FSR4 override release.");
            return new HelixSrDownloadInfo
            {
                Tag = string.IsNullOrWhiteSpace(release.tag_name) ? "latest" : release.tag_name,
                Url = url,
                FileName = Path.GetFileName(new Uri(url).LocalPath)
            };
        }

        private string PropagateManagedSourceUpdate(string sourceName)
        {
            if (Settings == null)
                return string.Empty;

            try
            {
                var summary = Settings.UpdateInstalledGames();
                return "\n\n" + sourceName + " was also propagated to games that already use managed OptiScaler payloads.\n" + summary;
            }
            catch (Exception ex)
            {
                return "\n\nThe managed source was updated, but refreshing installed games failed: " + ex.Message;
            }
        }

        // GitHub API text: shared caching / rate-limit handling lives in ManagedUpdateChecker.Download.
        private static string DownloadText(string url) => ManagedUpdateChecker.Download(url);

        private void InstallFromZip_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;

            var ofd = new System.Windows.Forms.OpenFileDialog
            {
                Title = "Select OptiScaler release archive",
                Filter =
                    "OptiScaler archives (*.7z;*.zip)|*.7z;*.zip|" +
                    "7-Zip archives (*.7z)|*.7z|" +
                    "ZIP archives (*.zip)|*.zip|" +
                    "All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (ofd.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                return;

            var channel = Settings.OptiScalerDownloadChannel ?? "stable";
            InstallFromArchivePath(ofd.FileName, deleteArchiveAfter: false, channel: channel);
        }


        private static void RemoveLegacyRootOptiScalerPayload(string rootDir)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir)) return;
            // Only run when the old root itself is an extracted OptiScaler release.
            if (string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(rootDir, "OptiScaler.dll"))) return;

            var keepDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Builds", "HelixSR", "FSR4ShaderOverrides", "FSR4XYZ", "FSR4-4.0.2d"
            };
            foreach (var file in Directory.GetFiles(rootDir, "*", SearchOption.TopDirectoryOnly))
            {
                try { File.Delete(file); } catch { }
            }
            foreach (var dir in Directory.GetDirectories(rootDir, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(dir);
                if (keepDirs.Contains(name)) continue;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private static void CopyDirectoryContents(string sourceDir, string destDir, bool preserveExistingIni = false, string skipDirectoryName = null)
        {
            Directory.CreateDirectory(destDir);
            foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(sourceDir.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.IsNullOrWhiteSpace(skipDirectoryName) &&
                    rel.StartsWith(skipDirectoryName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                var dest = Path.Combine(destDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest) ?? destDir);
                if (preserveExistingIni && file.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && File.Exists(dest))
                    continue;
                File.Copy(file, dest, overwrite: true);
            }
        }

        private static void ExtractArchive(string archivePath, string extractDir)
        {
            LogActivityStatic("Extracting " + Path.GetFileName(archivePath) + "…");
            var ext = Path.GetExtension(archivePath)?.ToLowerInvariant() ?? "";

            if (ext == ".zip")
            {
                ZipFile.ExtractToDirectory(archivePath, extractDir);
                return;
            }

            var sevenZip = FindSevenZip();
            if (sevenZip == null)
            {
                throw new InvalidOperationException(
                    "No 7za.exe found (bundled Tools\\7za.exe or system 7-Zip).");
            }

            var psi = new ProcessStartInfo
            {
                FileName = sevenZip,
                Arguments = $"x \"{archivePath}\" -y -mmt=on -o\"{extractDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using (var proc = Process.Start(psi))
            {
                if (proc == null)
                    throw new InvalidOperationException("Failed to start 7za.");

                var stdout = proc.StandardOutput.ReadToEnd();
                var stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit();

                if (proc.ExitCode != 0)
                {
                    throw new InvalidOperationException(
                        $"7za failed (exit {proc.ExitCode}).\n{stderr}\n{stdout}".Trim());
                }
            }
        }

        private static string FindSevenZip()
        {
            try
            {
                var asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? "";
                foreach (var rel in new[]
                {
                    Path.Combine("Tools", "7za.exe"),
                    "7za.exe",
                    Path.Combine("Tools", "7z.exe"),
                })
                {
                    var bundled = Path.Combine(asmDir, rel);
                    if (File.Exists(bundled))
                        return bundled;
                }
            }
            catch { }

            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "7-Zip", "7z.exe"),
                "7z.exe",
                "7za.exe",
            };

            foreach (var c in candidates)
            {
                try
                {
                    if (c.IndexOf(Path.DirectorySeparatorChar) >= 0 ||
                        c.IndexOf(Path.AltDirectorySeparatorChar) >= 0)
                    {
                        if (File.Exists(c))
                            return c;
                    }
                    else
                    {
                        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                        foreach (var dir in pathEnv.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var full = Path.Combine(dir.Trim(), c);
                            if (File.Exists(full))
                                return full;
                        }
                    }
                }
                catch { }
            }

            return null;
        }

        private const string DiscordTestBuildsUrl =
            "https://discord.com/channels/995299945492008990/1371201835477499975";
        private const string StableReleasesUrl =
            "https://github.com/optiscaler/OptiScaler/releases/latest";
        private const string NightlyReleasesUrl =
            "https://github.com/optiscaler/OptiScaler-nightly/releases/latest";
        private const string OptiScalerGitHubUrl = "https://github.com/optiscaler/OptiScaler";
        private const string OptiScalerNightlyGitHubUrl = "https://github.com/optiscaler/OptiScaler-nightly";
        private const string HelixSrGitHubUrl = "https://github.com/lonewolf0622/HelixSR";
        private const string CybomanGitHubUrl = "https://github.com/zgauthier2000/fsr4-shader-performance-overrides";

        private static void OpenExternalUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return;
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }

        // ---- Apex Neural Rendering FG (frame generation provider) ------------------------------------

        private void AnrFgGitHub_Click(object sender, RoutedEventArgs e)
        {
            try { OpenExternalUrl(AnrFgToggler.RepoUrl); }
            catch (Exception ex) { ShowPopupMessage(ex.Message, "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void SetAnrFgStatus(string text)
        {
            if (!string.IsNullOrWhiteSpace(text)) LogActivity(text);
            if (AnrFgStatusText == null) return;
            AnrFgStatusText.Text = text ?? string.Empty;
            AnrFgStatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private bool HasHlxFsr4Build(bool full)
        {
            try
            {
                if (HlxFsr4Toggler.FindSource(Settings?.HelixSrFolder, full) != null) return true;
                var scaler = Settings?.HelixSrScalerFolder;
                return !string.IsNullOrWhiteSpace(scaler) && HlxFsr4Toggler.FindSource(scaler, full) != null;
            }
            catch { return false; }
        }

        private void RefreshHlxFsr4Ui()
        {
            var hasStd = HasHlxFsr4Build(false);
            var hasFull = HasHlxFsr4Build(true);
            if (HlxFsr4StandardInstalledBadge != null)
                HlxFsr4StandardInstalledBadge.Visibility = hasStd ? Visibility.Visible : Visibility.Collapsed;
            if (HlxFsr4FullInstalledBadge != null)
                HlxFsr4FullInstalledBadge.Visibility = hasFull ? Visibility.Visible : Visibility.Collapsed;
            if (HlxFsr4InstallButton != null)
                HlxFsr4InstallButton.Content = IsHelixSrInstalled()
                    ? (Settings?.HelixSrUpdateAvailable == true ? "Update" : "Verify")
                    : "Download";
        }

        // HLX FSR 4 / Full come inside the HelixSR package, so this is the same install/verify/update flow as the HelixSR channel.
        private async void HlxFsr4Download_Click(object sender, RoutedEventArgs e)
        {
            if (IsHelixSrInstalled())
            {
                var updateRequested = string.Equals(
                    HlxFsr4InstallButton?.Content as string, "Update", StringComparison.OrdinalIgnoreCase);
                await InstallHelixSrAsync(null, checkOnlyUpdate: updateRequested).ConfigureAwait(true);
            }
            else
                await InstallHelixSrAsync(null).ConfigureAwait(true);
            RefreshHlxFsr4Ui();
        }

        private void RefreshAnrFgUi()
        {
            var installed = Settings != null && Settings.IsAnrFgInstalled;
            if (AnrFgInstalledBadge != null)
                AnrFgInstalledBadge.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
            // Same labels as the other downloads: Download -> Verify (or Update when a newer release exists).
            if (AnrFgInstallButton != null)
                AnrFgInstallButton.Content = installed
                    ? (Settings.AnrFgUpdateAvailable ? "Update" : "Verify")
                    : "Download";
        }

        /// <summary>
        /// Download ANR FG (first time), or check and update it. The addon package is fetched from the newest apex-compute/ANR
        /// release, its provider DLL is verified against the hash the package declares, and the copy in every game that
        /// already uses ANR FG is refreshed afterwards.
        /// </summary>
        private async void AnrFgDownload_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            const string title = "OptiScaler Manager — ANR FG";
            if (string.IsNullOrWhiteSpace(Settings.OptiScalerFolder) || !Directory.Exists(Settings.OptiScalerFolder))
            {
                ShowPopupMessage("Set or install the OptiScaler folder first; ANR FG is kept beside it.", title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var wasInstalled = Settings.IsAnrFgInstalled;
            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            string archivePath = null;
            var success = false;
            try
            {
                SetAnrFgStatus("Checking latest release…");
                var info = await Task.Run(() => AnrFgToggler.GetLatestRelease()).ConfigureAwait(true);

                if (wasInstalled)
                {
                    var current = AnrFgToggler.ReadInstalledVersion(Settings.AnrFgFolder);
                    var currentAsset = AnrFgToggler.ReadInstalledAssetFingerprint(Settings.AnrFgFolder);
                    var sameTag = string.Equals(current, info.Tag, StringComparison.OrdinalIgnoreCase);
                    var sameAsset = string.IsNullOrWhiteSpace(info.Fingerprint) || string.IsNullOrWhiteSpace(currentAsset) ||
                                    string.Equals(currentAsset, info.Fingerprint, StringComparison.OrdinalIgnoreCase);
                    if (sameTag && sameAsset)
                    {
                        Settings.ClearAnrFgUpdateNotice();
                        SetAnrFgStatus("ANR FG " + info.Version + " is up to date.");
                        success = true;
                        RefreshAnrFgUi();
                        return;
                    }
                }

                var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptiScalerInjector", "Downloads");
                Directory.CreateDirectory(cacheDir);
                archivePath = Path.Combine(cacheDir, info.AssetName);
                SetAnrFgStatus("Downloading ANR FG " + info.Version + "…");
                await Task.Run(() => DownloadFile(info.AssetUrl, archivePath)).ConfigureAwait(true);

                var temp = Path.Combine(Path.GetTempPath(), "anr" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(temp);
                try
                {
                    SetAnrFgStatus("Installing…");
                    // Settings is read through the view's DataContext, which only the UI thread may touch: capture before Task.Run.
                    var anrFolder = Settings.AnrFgFolder;
                    var anrTag = info.Tag;
                    var anrFingerprint = info.Fingerprint;
                    var zipPath = archivePath;
                    await Task.Run(() =>
                    {
                        AnrFgToggler.ExtractZip(zipPath, temp);
                        AnrFgToggler.InstallExtractedPackage(temp, anrFolder, anrTag, anrFingerprint);
                    }).ConfigureAwait(true);
                }
                finally { try { Directory.Delete(AnrFgToggler.LongPath(temp), true); } catch { } }

                Settings.ClearAnrFgUpdateNotice();
                Settings.NotifyCustomFsr4ModesChanged();

                var refreshed = wasInstalled ? Settings.RefreshAnrFgInGames() : string.Empty;
                SetAnrFgStatus("ANR FG " + info.Version + (wasInstalled ? " updated." : " installed."));
                ShowPopupMessage(
                    "ANR FG " + info.Version + (wasInstalled ? " updated." : " downloaded.") + "\n\n" +
                    (wasInstalled
                        ? refreshed
                        : "Turn it on per game (right-click > OptiScaler > Toggle ANR frame generation, or the per-game window), " +
                          "or pick it as the Nvngx replacement for all games. Then switch on DLSS frame generation in the game.") +
                    "\n\nANR FG needs an OptiScaler build with custom frame generation providers (the Nightly build).",
                    title, MessageBoxButton.OK, MessageBoxImage.Information);
                success = true;
                RefreshAnrFgUi();
            }
            catch (Exception ex)
            {
                SetAnrFgStatus("ANR FG download failed: " + ex.Message);
                LogActivity(ex.GetType().Name + ": " + ex.Message);
                ShowPopupMessage(ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (success && !string.IsNullOrWhiteSpace(archivePath)) try { File.Delete(archivePath); } catch { }
                Mouse.OverrideCursor = null;
                SetBusy(false);
            }
        }

        private void AnrFgRemove_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null || !Settings.IsAnrFgInstalled) return;
            var confirm = ShowPopupMessage(
                "Remove the downloaded ANR FG package?\n\n" + Settings.AnrFgFolder +
                "\n\nGames that already use ANR FG keep their copy (turn it off per game to remove it there). " +
                "Turning it on for another game needs the download again.",
                "OptiScaler Manager — Remove ANR FG", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
            try
            {
                AnrFgToggler.RemoveManagedPackage(Settings.AnrFgFolder);
                Settings.ClearAnrFgUpdateNotice();
                Settings.NotifyCustomFsr4ModesChanged();
                SetAnrFgStatus("ANR FG removed.");
                RefreshAnrFgUi();
            }
            catch (Exception ex)
            {
                ShowPopupMessage("Could not remove ANR FG:\n" + ex.Message, "OptiScaler Manager — Remove ANR FG", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OptiScalerGitHub_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Use the Downloads selector, not the default game-build channel.
                var channel = Settings?.OptiScalerDownloadChannel ?? "stable";
                if (OptiScalerDownloadActionCombo?.SelectedItem is ComboBoxItem actionItem && actionItem.Tag is string actionTag)
                    channel = actionTag;

                var url = string.Equals(channel, "nightly", StringComparison.OrdinalIgnoreCase)
                    ? OptiScalerNightlyGitHubUrl
                    : string.Equals(channel, "discord", StringComparison.OrdinalIgnoreCase)
                        ? DiscordTestBuildsUrl
                        : string.Equals(channel, "helixsr", StringComparison.OrdinalIgnoreCase)
                            ? HelixSrGitHubUrl
                            : OptiScalerGitHubUrl;
                OpenExternalUrl(url);
            }
            catch (Exception ex) { ShowPopupMessage(ex.Message, "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void HelixSrGitHub_Click(object sender, RoutedEventArgs e)
        {
            try { OpenExternalUrl(HelixSrGitHubUrl); }
            catch (Exception ex) { ShowPopupMessage(ex.Message, "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void CybomanGitHub_Click(object sender, RoutedEventArgs e)
        {
            try { OpenExternalUrl(CybomanGitHubUrl); }
            catch (Exception ex) { ShowPopupMessage(ex.Message, "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private string[] HelixSrSourceFolders() => new[] { Settings.HelixSrFolder, Settings.HelixSrScalerFolder };

        private void RefreshHelixSrSwitches(bool show)
        {
            if (HelixSrSwitches == null) return;
            HelixSrSwitches.Visibility = show && Settings != null ? Visibility.Visible : Visibility.Collapsed;
            if (!show || Settings == null) return;

            HelixSrPresetKToggle.IsChecked = Settings.BuildHelixSrPresetK;
            HelixSrVulkan.GetState(HelixSrSourceFolders(), out var on, out var off);
            HelixSrVulkanToggle.IsChecked = on;
            HelixSrVulkanToggle.IsEnabled = on || off;
            HelixSrVulkanBuildButton.Visibility = on || off ? Visibility.Collapsed : Visibility.Visible;
        }

        private void HelixSrPresetK_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            // Only decides whether setup builds Preset K. The model a game uses is the DLSS model dropdown.
            Settings.BuildHelixSrPresetK = HelixSrPresetKToggle.IsChecked == true;
        }

        private void HelixSrVulkan_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            var on = HelixSrVulkanToggle.IsChecked == true;
            var errors = new System.Collections.Generic.List<string>();
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                var folders = HelixSrSourceFolders().Concat(Settings.HelixSrGameFolders()).ToList();
                var changed = HelixSrVulkan.Set(folders, on, errors);
                HelixSrVulkan.RememberOff(Settings.HelixSrFolder, !on);
                SetHelixSrStatus($"Vulkan kernels {(on ? "on" : "off")}: {changed} HelixSR copies changed.");
            }
            catch (Exception ex) { errors.Add(ex.Message); }
            finally { Mouse.OverrideCursor = null; }

            if (errors.Count > 0)
                ShowPopupMessage("Vulkan kernels (close any running game and try again):\n" + string.Join("\n", errors),
                    "OptiScaler Manager — HelixSR", MessageBoxButton.OK, MessageBoxImage.Error);
            RefreshDownloadChannelUi();
        }

        private async void HelixSrVulkanBuild_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            var installDir = Settings.HelixSrFolder;
            var tag = ReadInstalledHelixSrVersion(installDir);
            HelixSrVulkanBuildButton.IsEnabled = false;
            HelixSrVulkan.RememberOff(installDir, false);
            await RepairHelixSrLocalAsync(installDir, tag, vulkan: true).ConfigureAwait(true);
            SaveHelixSrNetworkCache(installDir, SnapshotHelixSrRuntimeLengths(installDir), tag);
            HelixSrVulkanBuildButton.IsEnabled = true;
            RefreshDownloadChannelUi();
        }

        private void RefreshDownloadChannelUi()
        {
            // Downloads action channel — independent of default build selection.
            var actionChannel = "stable";
            if (OptiScalerDownloadActionCombo?.SelectedItem is ComboBoxItem actionItem && actionItem.Tag is string actionTag)
                actionChannel = actionTag;

            var isDiscord = string.Equals(actionChannel, "discord", StringComparison.OrdinalIgnoreCase);
            var isHelixSr = string.Equals(actionChannel, "helixsr", StringComparison.OrdinalIgnoreCase);
            var channelInstalled = isHelixSr ? IsHelixSrInstalled() : Settings != null &&
                (string.Equals(actionChannel, "stable", StringComparison.OrdinalIgnoreCase) ? Settings.HasStableOptiScalerBuild :
                 string.Equals(actionChannel, "nightly", StringComparison.OrdinalIgnoreCase) ? Settings.HasNightlyOptiScalerBuild :
                 string.Equals(actionChannel, "discord", StringComparison.OrdinalIgnoreCase) && Settings.HasDiscordOptiScalerBuild);
            if (DownloadInstallButton != null)
            {
                DownloadInstallButton.Content = isDiscord ? "Open Discord"
                    : isHelixSr
                        ? (channelInstalled
                            ? (Settings?.HelixSrUpdateAvailable == true ? "Update" : "Verify")
                            : "Download")
                    : channelInstalled
                        ? (string.Equals(actionChannel, "stable", StringComparison.OrdinalIgnoreCase)
                            ? (Settings?.OptiStableUpdateAvailable == true ? "Update" : "Verify")
                            : string.Equals(actionChannel, "nightly", StringComparison.OrdinalIgnoreCase) &&
                              Settings?.OptiNightlyUpdateAvailable == true ? "Update" : "Verify")
                        : "Download & install";
                DownloadInstallButton.IsEnabled = true;
            }

            var hasStable = Settings?.HasStableOptiScalerBuild == true;
            var hasNightly = Settings?.HasNightlyOptiScalerBuild == true;
            var hasDiscord = Settings?.HasDiscordOptiScalerBuild == true;
            var hasHelixSr = IsHelixSrInstalled();
            RefreshHelixSrSwitches(isHelixSr && hasHelixSr);
            if (HelixSrDesktopCopyButton != null)
                HelixSrDesktopCopyButton.Visibility = isHelixSr ? Visibility.Visible : Visibility.Collapsed;
            if (StableBuildInstalledBadge != null) StableBuildInstalledBadge.Visibility = hasStable ? Visibility.Visible : Visibility.Collapsed;
            if (NightlyBuildInstalledBadge != null) NightlyBuildInstalledBadge.Visibility = hasNightly ? Visibility.Visible : Visibility.Collapsed;
            if (DiscordBuildInstalledBadge != null) DiscordBuildInstalledBadge.Visibility = hasDiscord ? Visibility.Visible : Visibility.Collapsed;
            if (HelixSrOptiScalerInstalledBadge != null) HelixSrOptiScalerInstalledBadge.Visibility = hasHelixSr ? Visibility.Visible : Visibility.Collapsed;
            if (OptiScalerBuildsNotInstalledText != null)
                OptiScalerBuildsNotInstalledText.Visibility = hasStable || hasNightly || hasDiscord || hasHelixSr
                    ? Visibility.Collapsed
                    : Visibility.Visible;

            // Default build selection channel (OptiScaler section) still drives Discord archive install button.
            var defaultChannel = Settings?.OptiScalerDownloadChannel ?? "stable";
            if (DownloadChannelCombo?.SelectedItem is ComboBoxItem selected && selected.Tag is string selectedTag)
                defaultChannel = selectedTag;
            if (InstallDiscordArchiveButton != null)
                InstallDiscordArchiveButton.Visibility =
                    string.Equals(defaultChannel, "discord", StringComparison.OrdinalIgnoreCase)
                        ? Visibility.Visible
                        : Visibility.Collapsed;
            RefreshDittoSrUi();
            RefreshHlxFsr4Ui();
            RefreshAnrFgUi();
        }

        private void OptiScalerDownloadActionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshDownloadChannelUi();
        }

        private async void RemoveBuild_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;

            // Prefer explicit channel from the button Tag (Installed components list).
            var channel = (sender as FrameworkElement)?.Tag as string;
            if (string.IsNullOrWhiteSpace(channel))
            {
                channel = Settings.OptiScalerDownloadChannel ?? "stable";
                if (DownloadChannelCombo?.SelectedItem is ComboBoxItem selected && selected.Tag is string selectedTag)
                    channel = selectedTag;
            }

            if (string.Equals(channel, "helixsr", StringComparison.OrdinalIgnoreCase))
            {
                ShowPopupMessage("The HelixSR Scaler is part of HelixSR, so it is removed together with HelixSR (HelixSR section > Remove).",
                    "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var name = string.Equals(channel, "discord", StringComparison.OrdinalIgnoreCase) ? "Discord test builds"
                : string.Equals(channel, "nightly", StringComparison.OrdinalIgnoreCase) ? "Nightly" : "Stable";
            var folder = Settings.GetOptiScalerBuildFolder(channel);
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                ShowPopupMessage("No " + name + " build is installed.", "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var assigned = Settings.OptiScalerChannelOverrides.Count(kv => string.Equals(kv.Value, channel, StringComparison.OrdinalIgnoreCase));
            var isDefault = string.Equals(Settings.OptiScalerDownloadChannel, channel, StringComparison.OrdinalIgnoreCase);
            var detail = (assigned > 0 ? "\n\n" + assigned + " game(s) are set to this build." : string.Empty) +
                         (isDefault ? "\nIt is also the default build for games without their own choice." : string.Empty);
            var confirm = ShowPopupMessage(
                "Remove the " + name + " OptiScaler build?\n\n" + folder +
                "\n\nGames that already have OptiScaler keep their files. Injecting or updating a game that uses this build needs it downloaded or installed again first." + detail,
                "OptiScaler Manager — Remove build", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            try
            {
                LogActivity("Removing the " + name + " build…");
                LogActivity(folder);
                await PaintNowAsync();
                await Task.Run(() =>
                {
                    // DeleteManagedPathFully uses Settings on the UI thread for prune root;
                    // do the hard delete here, then prune on the UI thread.
                    if (Directory.Exists(folder))
                    {
                        try { Directory.Delete(folder, true); }
                        catch
                        {
                            foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                            {
                                try { info.Attributes = FileAttributes.Normal; } catch { }
                            }
                            Directory.Delete(folder, true);
                        }
                    }
                }).ConfigureAwait(true);
                PruneEmptyParents(folder);
                SetDownloadStatus(name + " build removed.");
            }
            catch (Exception ex)
            {
                LogActivity("Failed: " + ex.Message);
                ShowPopupMessage("Could not remove the build completely (a file may be in use):\n" + ex.Message,
                    "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                SetBusy(false);
                RefreshInstallButtonLabels();
                RefreshDownloadChannelUi();
            }
        }

        private void InstallDiscordArchive_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;

            // The Discord channel has no stable release asset API. The user downloads the
            // archive from Discord, and this imports it into the dedicated managed build.
            // Do not switch the global Build selection — only fill the discord folder.

            var ofd = new System.Windows.Forms.OpenFileDialog
            {
                Title = "Select downloaded OptiScaler Discord / custom build",
                Filter =
                    "OptiScaler archives (*.7z;*.zip)|*.7z;*.zip|" +
                    "7-Zip archives (*.7z)|*.7z|" +
                    "ZIP archives (*.zip)|*.zip|" +
                    "All files (*.*)|*.*",
                CheckFileExists = true
            };

            if (ofd.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                return;

            var result = InstallFromArchivePath(ofd.FileName, deleteArchiveAfter: false, channel: "discord");
            SetDownloadStatus(result);
            RefreshInstallButtonLabels();
            RefreshDownloadChannelUi();
        }

        private void DownloadChannelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Settings == null) return;
            if (DownloadChannelCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                Settings.OptiScalerDownloadChannel = tag;
                Settings.Persist();
                RefreshDownloadChannelUi();
            }
        }

        private void UpdateInstalledGames_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            try
            {
                SetDownloadStatus("Updating OptiScaler DLLs in installed games…");
                var summary = Settings.UpdateInstalledGames();
                SetDownloadStatus(summary);
                ShowPopupMessage(summary, "OptiScaler Manager — installed games", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                SetDownloadStatus("Installed-game update failed.");
                ShowPopupMessage(ex.Message, "OptiScaler Manager — installed games", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                SetBusy(false);
            }
        }

        private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            ManagedUpdateReport report = null;
            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            try
            {
                SetDownloadStatus("Checking managed downloads for updates…");
                report = ManagedUpdateChecker.Check(Settings);
                lastUpdateReport = report;
                Settings.RecordUpdateAvailability(report);
                Settings.PublishUpdateNotifications(report);
                RefreshInstallButtonLabels();
                Settings.LastUpdateCheckUtcIso = DateTime.UtcNow.ToString("o");
                Settings.Persist();
                SetDownloadStatus(report.HasUpdates ? "Updates are available." :
                    report.HasIncompleteChecks ? "Update check incomplete; see details." : "No managed updates found.");
            }
            catch (Exception ex)
            {
                SetDownloadStatus("Update check failed.");
                ShowPopupMessage(ex.Message, "OptiScaler Manager — update check", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            finally
            {
                Mouse.OverrideCursor = null;
                SetBusy(false);
            }

            if (report.HasUpdates)
            {
                var result = ShowPopupMessage(
                    "Updates were found:\n\n" + report.Summary +
                    "\n\nInstall these updates now? Games that already have OptiScaler installed will also be refreshed.", 
                    "OptiScaler Manager — updates available",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (result == MessageBoxResult.Yes)
                    await RunUpdateAllAsync(silent: false, report: report, refreshGamesImmediately: true);
            }
            else
            {
                ShowPopupMessage(report.Summary,
                    report.HasIncompleteChecks ? "OptiScaler Manager — check incomplete" : "OptiScaler Manager — up to date",
                    MessageBoxButton.OK,
                    report.HasIncompleteChecks ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
        }

        /// <summary>
        /// Opens the selected release page in the browser (GitHub blocks unauthenticated
        /// in-app downloads with 403). User downloads the archive there, then uses
        /// Install from archive…
        /// </summary>
        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            // Prefer the Downloads-section channel selector so downloading does not change the default build.
            var channel = "stable";
            if (OptiScalerDownloadActionCombo?.SelectedItem is ComboBoxItem actionItem && actionItem.Tag is string actionTag)
                channel = actionTag;
            else if (DownloadChannelCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag)
                channel = tag;
            else if (Settings != null)
                channel = Settings.OptiScalerDownloadChannel ?? "stable";

            if (channel == "helixsr")
            {
                HelixSrDownloadLatest_Click(sender, e);
                return;
            }

            if (channel == "discord")
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = DiscordTestBuildsUrl, UseShellExecute = true });
                    SetDownloadStatus("Discord test builds do not expose a stable release asset API; opened the channel.");
                }
                catch (Exception ex) { ShowPopupMessage(ex.Message, "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error); }
                return;
            }

            // "Verify" on an installed build must not re-download it when it is already the newest release.
            if (Settings != null &&
                (string.Equals(channel, "stable", StringComparison.OrdinalIgnoreCase) ? Settings.HasStableOptiScalerBuild :
                 string.Equals(channel, "nightly", StringComparison.OrdinalIgnoreCase) && Settings.HasNightlyOptiScalerBuild))
            {
                var label = DownloadInstallButton?.Content as string;
                if (!await VerifyOptiScalerBuildAsync(channel, string.Equals(label, "Update", StringComparison.OrdinalIgnoreCase)).ConfigureAwait(true))
                {
                    RefreshInstallButtonLabels();
                    return;
                }
            }

            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            string archivePath = null;
            var success = false;
            try
            {
                SetDownloadStatus("Checking " + channel + " release…");
                var api = channel == "nightly" ? OptiScalerNightlyApiUrl : OptiScalerStableApiUrl;
                var info = await Task.Run(() => GetLatestArchiveDownload(api, "OptiScaler")).ConfigureAwait(true);
                var cacheDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptiScalerInjector", "Downloads");
                Directory.CreateDirectory(cacheDir);
                archivePath = Path.Combine(cacheDir, info.FileName);
                SetDownloadStatus("Downloading " + info.Tag + "…");
                await Task.Run(() => DownloadFile(info.Url, archivePath)).ConfigureAwait(true);
                SetBusy(false);
                Mouse.OverrideCursor = null;
                var installResult = InstallFromArchivePath(archivePath, deleteArchiveAfter: true, channel: channel);
                if (installResult == null ||
                    !(installResult.StartsWith("Updated", StringComparison.Ordinal) || installResult.StartsWith("Installed", StringComparison.Ordinal)))
                    throw new InvalidOperationException(installResult ?? "OptiScaler was not installed.");
                if (Settings != null && !string.IsNullOrWhiteSpace(Settings.OptiScalerFolder) && Directory.Exists(Settings.OptiScalerFolder))
                {
                    try
                    {
                        var markerFolder = Settings.GetOptiScalerBuildFolder(channel);
                        Directory.CreateDirectory(markerFolder);
                        File.WriteAllText(Path.Combine(markerFolder, ".optiscaler_source.channel"), channel);
                        File.WriteAllText(Path.Combine(markerFolder, ".optiscaler_source.version"), info.Tag ?? string.Empty);
                    }
                    catch { }
                    // Do not change OptiScalerDownloadChannel (Build selection). Downloading a
                    // Nightly/Stable/Discord build only fills that channel's folder; the default
                    // stays whatever the user set in the Build selection dropdown.
                }
                if (Settings != null)
                {
                    if (string.Equals(channel, "stable", StringComparison.OrdinalIgnoreCase))
                        Settings.OptiStableUpdateAvailable = false;
                    else if (string.Equals(channel, "nightly", StringComparison.OrdinalIgnoreCase))
                        Settings.OptiNightlyUpdateAvailable = false;
                    Settings.Persist();
                }
                success = true;
                SetDownloadStatus("Downloaded and installed " + info.Tag + " (" + channel + "). Games already on that build were refreshed.");
            }
            catch (Exception ex)
            {
                SetDownloadStatus("Download/install failed.");
                ShowPopupMessage("OptiScaler download failed:\n" + ex.Message, "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                if (!success && !string.IsNullOrWhiteSpace(archivePath)) { /* keep failed download for diagnosis */ }
                Mouse.OverrideCursor = null;
                SetBusy(false);
                RefreshInstallButtonLabels();
            }
        }


        /// <summary>
        /// Verify for an installed OptiScaler stable/nightly build: compares the tracked version marker with the
        /// newest release (a release lookup only, no archive download). Returns true only when a download should
        /// happen (outdated, or version unknown, and the user agrees).
        /// </summary>
        private async Task<bool> VerifyOptiScalerBuildAsync(string channel, bool updateRequested)
        {
            if (Settings == null) return false;
            const string title = "OptiScaler Manager";
            var folder = Settings.GetOptiScalerBuildFolder(channel);
            var dllPath = OptiScalerLayout.FindSourceFile(folder, "OptiScaler.dll");
            if (string.IsNullOrWhiteSpace(dllPath)) return true; // nothing installed after all: plain download

            var installed = ReadVersionMarker(folder, ".optiscaler_source.version");
            var installedChannel = ReadVersionMarker(folder, ".optiscaler_source.channel");
            var markerUsable = !string.IsNullOrWhiteSpace(installed) &&
                               !installed.StartsWith("archive:", StringComparison.OrdinalIgnoreCase) &&
                               (string.IsNullOrWhiteSpace(installedChannel) || string.Equals(installedChannel, channel, StringComparison.OrdinalIgnoreCase));

            Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            HelixSrDownloadInfo latest = null;
            Exception checkError = null;
            try
            {
                SetDownloadStatus("Checking " + channel + " release…");
                var api = channel == "nightly" ? OptiScalerNightlyApiUrl : OptiScalerStableApiUrl;
                latest = await Task.Run(() => GetLatestArchiveDownload(api, "OptiScaler")).ConfigureAwait(true);
            }
            catch (Exception ex) { checkError = ex; }
            finally
            {
                Mouse.OverrideCursor = null;
                SetBusy(false);
            }

            if (checkError != null || latest == null)
            {
                SetDownloadStatus("Could not check for updates. Local build kept.");
                ShowPopupMessage(
                    "Could not check for a newer OptiScaler " + channel + " release:\n" + (checkError?.Message ?? "No release was returned.") +
                    "\n\nOptiScaler.dll is present." +
                    "\nInstalled version: " + (markerUsable ? installed : "(unknown)") +
                    "\n\nNothing was downloaded or changed.",
                    title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            if (markerUsable && SameVersion(installed, latest.Tag))
            {
                if (string.Equals(channel, "stable", StringComparison.OrdinalIgnoreCase))
                    Settings.OptiStableUpdateAvailable = false;
                else if (string.Equals(channel, "nightly", StringComparison.OrdinalIgnoreCase))
                    Settings.OptiNightlyUpdateAvailable = false;
                Settings.Persist();
                SetDownloadStatus("OptiScaler " + channel + " " + latest.Tag + " is already the newest release.");
                ShowPopupMessage(
                    "OptiScaler " + channel + " is installed and up to date.\n\nVersion: " + latest.Tag +
                    "\nOptiScaler.dll: present\n\nNo download was started.",
                    title, MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            if (!markerUsable)
            {
                var track = ShowPopupMessage(
                    "OptiScaler " + channel + " is installed (OptiScaler.dll is present), but its version is unknown (installed from an archive or by an older version of this extension).\n\n" +
                    "Latest release: " + latest.Tag + "\n\nYes = download " + latest.Tag + " and install it (the version is tracked from then on).\nNo = leave it as it is.",
                    title, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (track != MessageBoxResult.Yes) SetDownloadStatus(string.Empty);
                return track == MessageBoxResult.Yes;
            }

            if (updateRequested) return true; // button said "Update" and the tags really differ

            var update = ShowPopupMessage(
                "A newer OptiScaler " + channel + " release is available.\n\nInstalled: " + installed + "\nLatest: " + latest.Tag +
                "\n\nDownload and update now?",
                title, MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (update != MessageBoxResult.Yes) SetDownloadStatus(string.Empty);
            return update == MessageBoxResult.Yes;
        }

        private static string BackupForAutomaticUpdate(string folder)
        {
            if (!Directory.Exists(folder)) return null;
            var backup = Path.Combine(Path.GetDirectoryName(folder), ".optiscaler-update-backup-" + Guid.NewGuid().ToString("N"));
            try { CopyDirectoryContents(folder, backup); return backup; }
            catch { try { if (Directory.Exists(backup)) Directory.Delete(backup, true); } catch { } throw; }
        }

        private static void RestoreAutomaticUpdateBackup(string folder, string backup)
        {
            if (string.IsNullOrEmpty(backup)) return;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.Move(backup, folder);
        }

        private static void DeleteAutomaticUpdateBackup(string backup)
        {
            try { if (!string.IsNullOrEmpty(backup) && Directory.Exists(backup)) Directory.Delete(backup, true); } catch { }
        }

        private static string ReadVersionMarker(string folder, string fileName)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder)) return string.Empty;
                var path = Path.Combine(folder, fileName);
                return File.Exists(path) ? (File.ReadAllText(path) ?? string.Empty).Trim() : string.Empty;
            }
            catch { return string.Empty; }
        }

        private static bool SameVersion(string installed, string latest)
        {
            return !string.IsNullOrWhiteSpace(installed) &&
                   !string.IsNullOrWhiteSpace(latest) &&
                   string.Equals(installed.Trim(), latest.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // The notification itself is not actionable in Playnite, so it opens this
        // managed-updates window through the extension menu. Both quick-action buttons
        // require confirmation before replacing any managed files.
        private void UpdateAllFromMenu_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            var result = ShowPopupMessage(
                "Check for and install the latest managed OptiScaler, HelixSR, and configured FSR DLL packages?\n\nThis may replace managed files and refresh DLLs in installed games.",
                "OptiScaler Manager — update managed DLLs",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;
            UpdateAll_Click(sender, e);
        }

        private async void UpdateAll_Click(object sender, RoutedEventArgs e)
        {
            await RunUpdateAllAsync(silent: false);
        }

        /// <summary>
        /// Checks every managed source and installs what is newer, then refreshes the games that use it. With
        /// <paramref name="silent"/> there are no dialogs and no wait cursor (the update when Playnite starts).
        /// Returns a one-line summary, or null when there was nothing to do it for.
        /// </summary>
        /// <summary>True when the last Update all finished but one or more sources failed.</summary>
        internal bool LastUpdateAllHadFailures { get; private set; }

        internal async Task<string> RunUpdateAllAsync(
            bool silent,
            ManagedUpdateReport report = null,
            bool refreshGamesImmediately = false,
            bool excludeHelixSr = false)
        {
            if (Settings == null) return null;
            Settings.EnsureOptiScalerFolder();
            string summary = null;

            if (!silent) Mouse.OverrideCursor = Cursors.Wait;
            SetBusy(true);
            SetDownloadStatus("Update all: checking for updates…");
            await PaintNowAsync();
            var notes = new System.Collections.Generic.List<string>();
            var failures = new System.Collections.Generic.List<string>();
            LastUpdateAllHadFailures = false;
            var anySourceUpdated = false;
            var autoUpdatedChannels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var autoUpdatedCybomanVariants = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var autoUpdatedHelix = false;
            var refreshOptiScalerManagedGames = false;
            var refreshHelixSrGames = false;
            var cacheDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OptiScalerInjector", "Downloads");
            Directory.CreateDirectory(cacheDir);

            try
            {
                // Each source below is independent: one that fails (a download error, a HelixSR setup that cannot
                // build) is reported and skipped, and the others still install and still reach the games. Before,
                // the first failure aborted the whole run, so what had already been downloaded and installed into
                // the managed folders was never put into any game.
                var selectedChannel = string.IsNullOrWhiteSpace(Settings.OptiScalerDownloadChannel)
                    ? "stable"
                    : Settings.OptiScalerDownloadChannel.ToLowerInvariant();
                // Only builds that are actually downloaded are updated. A manual Update all used to take the selected
                // channel whether or not it was installed, and so downloaded builds nobody had asked for.
                var channels = report == null
                    ? new[] { "stable", "nightly" }.Where(c => c == "stable" ? Settings.HasStableOptiScalerBuild : Settings.HasNightlyOptiScalerBuild).ToArray()
                    : new[] { "stable", "nightly" }.Where(c => c == "stable" ? report.OptiStableHasUpdate : report.OptiNightlyHasUpdate).ToArray();
                if (report == null && channels.Length == 0)
                    notes.Add("OptiScaler: no downloaded build to update.");

                // Each installed channel is independent of the selected default.
                foreach (var channel in channels)
                {
                try
                {
                if (channel == "discord")
                {
                    notes.Add("OptiScaler: Discord/custom channel skipped (no direct release asset API). Existing managed files were kept.");
                }
                else
                {
                    SetDownloadStatus("Update all: updating OptiScaler " + channel + "…");
                    var api = channel == "nightly" ? OptiScalerNightlyApiUrl : OptiScalerStableApiUrl;
                    var info = await Task.Run(() => GetLatestArchiveDownload(api, "OptiScaler")).ConfigureAwait(true);

                    // We already know the configured folder is the destination for an update.
                    if (report == null && !IsOptiScalerInstalled())
                        throw new InvalidOperationException("Update all needs an existing OptiScaler files folder. Install OptiScaler once first.");

                    var selectedBuildFolder = Settings.GetOptiScalerBuildFolder(channel);
                    var installedOptiVersion = ReadVersionMarker(selectedBuildFolder, ".optiscaler_source.version");
                    var installedOptiChannel = ReadVersionMarker(selectedBuildFolder, ".optiscaler_source.channel");
                    if (report != null && (string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(selectedBuildFolder, "OptiScaler.dll")) ||
                        string.IsNullOrWhiteSpace(installedOptiVersion) || installedOptiVersion.StartsWith("archive:", StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrWhiteSpace(installedOptiChannel) && !string.Equals(installedOptiChannel, channel, StringComparison.OrdinalIgnoreCase))))
                        throw new InvalidOperationException("Build location or tracked version is unavailable; update this build manually.");
                    if (SameVersion(installedOptiVersion, info.Tag) && (report != null || string.Equals(installedOptiChannel, channel, StringComparison.OrdinalIgnoreCase)))
                    {
                        notes.Add("OptiScaler " + channel + ": already up to date (" + installedOptiVersion + ").");
                    }
                    else
                    {
                        var archive = Path.Combine(cacheDir, info.FileName);
                        await Task.Run(() => DownloadFile(info.Url, archive)).ConfigureAwait(true);
                        var backup = report == null ? null : await Task.Run(() => BackupForAutomaticUpdate(selectedBuildFolder)).ConfigureAwait(true);
                        try
                        {
                        var installOutcome = InstallFromArchivePath(
                            archive,
                            deleteArchiveAfter: true,
                            assumeOverwrite: true,
                            showSummary: false,
                            refreshInstalledGames: false,
                            channel: channel,
                            removeLegacyRoot: report == null);
                        // InstallFromArchivePath reports problems as text instead of throwing. Do not write the
                        // version marker (and claim "updated") when nothing was installed.
                        if (installOutcome == null ||
                            !(installOutcome.StartsWith("Updated", StringComparison.Ordinal) || installOutcome.StartsWith("Installed", StringComparison.Ordinal)))
                            throw new InvalidOperationException(installOutcome ?? "OptiScaler was not installed.");

                        var markerFolder = Settings.GetOptiScalerBuildFolder(channel);
                        Directory.CreateDirectory(markerFolder);
                        File.WriteAllText(Path.Combine(markerFolder, ".optiscaler_source.channel"), channel);
                        File.WriteAllText(Path.Combine(markerFolder, ".optiscaler_source.version"), info.Tag ?? string.Empty);
                        // Do not switch the global Build selection when updating a channel.
                        anySourceUpdated = true;
                        refreshOptiScalerManagedGames = true;
                        if (report != null) autoUpdatedChannels.Add(channel);
                        notes.Add("OptiScaler " + channel + ": updated to " + (info.Tag ?? "latest") + ".");
                        DeleteAutomaticUpdateBackup(backup);
                        }
                        catch
                        {
                            if (backup != null) RestoreAutomaticUpdateBackup(selectedBuildFolder, backup);
                            throw;
                        }
                    }
                }
                }
                catch (Exception ex) { failures.Add("OptiScaler " + channel + ": " + ex.Message); }
                }

                // 2) HelixSR (newest Windows-compatible release), only when it is installed.
                if (!excludeHelixSr && (report == null ? IsHelixSrInstalled() : report.HelixSrHasUpdate))
                try
                {
                if (!string.IsNullOrWhiteSpace(Settings.EnsureOptiScalerFolder()) && Directory.Exists(Settings.OptiScalerFolder))
                {
                    SetDownloadStatus("Update all: updating HelixSR…");
                    var helix = await Task.Run(() => GetLatestHelixSrDownload()).ConfigureAwait(true);
                    var helixDir = Path.Combine(Settings.OptiScalerFolder.TrimEnd('\\', '/'), "HelixSR");
                    var oldTag = ReadInstalledHelixSrVersion(helixDir);
                    var sameHelixVersion = SameVersion(oldTag, helix.Tag);
                    var sameHelixAsset = sameHelixVersion &&
                        string.Equals(
                            ReadInstalledHelixSrAssetRevision(helixDir),
                            helix.AssetFingerprint,
                            StringComparison.OrdinalIgnoreCase);
                    var helixAssetRevisionChanged = sameHelixVersion && !sameHelixAsset;
                    if (report != null && (!IsHelixSrInstalled() || string.IsNullOrWhiteSpace(oldTag) || oldTag.StartsWith("archive:", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("Installed HelixSR version is unavailable; update it manually.");
                    if (report != null && (!File.Exists(GetHelixSrDlssCachePath()) || new FileInfo(GetHelixSrDlssCachePath()).Length == 0))
                        throw new InvalidOperationException("DLSS setup cache is missing; update HelixSR manually.");
                    string helixPkgSummary = null;
                    var helixPackageComplete = Directory.Exists(helixDir) && IsHelixSrPackageComplete(helixDir, out helixPkgSummary);
                    if (sameHelixVersion && sameHelixAsset && (helixPackageComplete || report != null))
                    {
                        notes.Add("HelixSR: already up to date (" + oldTag + ").");
                    }
                    else
                    {
                        // Version bump OR incomplete package (missing network / Preset K / HLX FSR): repair or update.
                        var helixArchive = Path.Combine(cacheDir, helix.FileName);
                        if (helixAssetRevisionChanged && File.Exists(helixArchive))
                        {
                            // GitHub can replace an asset without changing its tag or filename.
                            try { File.Delete(helixArchive); } catch { }
                        }
                        if (!sameHelixVersion || helixAssetRevisionChanged || !File.Exists(helixArchive))
                        {
                            SetDownloadStatus(sameHelixVersion
                                ? "Update all: refreshing the revised HelixSR package…"
                                : "Update all: downloading HelixSR " + helix.Tag + "…");
                            await Task.Run(() => DownloadFile(helix.Url, helixArchive)).ConfigureAwait(true);
                        }
                        var helixBackup = report == null ? null : await Task.Run(() => BackupForAutomaticUpdate(helixDir)).ConfigureAwait(true);
                        string scalerBackup = null;
                        var scalerDir = Path.Combine(Settings.OptiScalerFolder, "Builds", "helixsr-scaler");
                        var scalerExisted = Directory.Exists(scalerDir);
                        try
                        {
                        if (report != null && scalerExisted)
                            scalerBackup = await Task.Run(() => BackupForAutomaticUpdate(scalerDir)).ConfigureAwait(true);
                        var helixIsNgxGeneration = IsHelixSrNgxGeneration(helix.Tag);
                        var helixIsModernFsrGeneration = IsHelixSrModernFsrGeneration(helix.Tag);
                        var reuse = !helixIsNgxGeneration && !helixIsModernFsrGeneration && CanReuseSeparateNetworkFiles(oldTag, helix.Tag, helixDir);
                        if (!sameHelixVersion || helixAssetRevisionChanged)
                        {
                            PrepareHelixSrInstallDirectory(helixDir, oldTag, helix.Tag);
                            if (helixIsModernFsrGeneration &&
                                (!sameHelixVersion || helixAssetRevisionChanged))
                                RemoveStaleBuiltHelixSrRuntime(helixDir);
                            await Task.Run(() => InstallHelixSrArchive(helixArchive, helixDir, helixIsNgxGeneration)).ConfigureAwait(true);
                        }
                        else if (File.Exists(helixArchive))
                        {
                            // Same version but incomplete: refresh files from archive without wiping a good network if present.
                            await Task.Run(() => InstallHelixSrArchive(helixArchive, helixDir, helixIsNgxGeneration)).ConfigureAwait(true);
                        }

                        // Same rule as the HelixSR Install/Update button: HelixSR 1.7+ builds a network that only
                        // depends on the DLSS source, so re-attach the one built earlier instead of recompiling.
                        var reusedCachedNetwork = false;
                        string helixRebuildReason = null;
                        if (helixIsModernFsrGeneration && !helixIsNgxGeneration)
                        {
                            SetDownloadStatus("Update all: checking for a reusable HelixSR network…");
                            reusedCachedNetwork = TryReuseHelixSrNetwork(helixDir, helix.Tag, out helixRebuildReason);
                        }
                        var helixPreSetupLengths = SnapshotHelixSrRuntimeLengths(helixDir);
                        var helixPrevTag = ReadInstalledHelixSrVersion(helixDir);
                        var helixSeriesChanged = !string.IsNullOrWhiteSpace(helixPrevTag) &&
                            !string.Equals(HelixSrSeries(helixPrevTag), HelixSrSeries(helix.Tag), StringComparison.OrdinalIgnoreCase);
                        string helixIncompleteReason = null;
                        var helixPackageIncomplete = helixIsModernFsrGeneration && !IsHelixSrPackageComplete(helixDir, out helixIncompleteReason);
                        var helixForceRebuild = helixSeriesChanged || helixPackageIncomplete
                            || !HelixSrToggler.HasBuiltNetwork(helixDir)
                            || (helixIsModernFsrGeneration && (OptiScalerInjectorSettings.PresetKWanted && !HelixSrToggler.HasPresetK(helixDir)));

                        if (helixIsNgxGeneration || helixForceRebuild || (helixIsModernFsrGeneration ? !reusedCachedNetwork : !reuse))
                        {
                            var cachedDlss = await EnsureHelixSrDlssCacheAsync(allowPrompt: report == null).ConfigureAwait(true);
                            if (helixForceRebuild && helixSeriesChanged)
                                SetDownloadStatus("Update all: rebuilding the HelixSR network because this is a new series (" + HelixSrSeries(helix.Tag) + ".x)…");
                            else if (helixRebuildReason != null)
                                SetDownloadStatus("Update all: rebuilding the HelixSR network because " + helixRebuildReason + " (several minutes)…");
                            await Task.Run(() => RunHelixSrSetup(helixDir, cachedDlss, helixIsNgxGeneration, helixIsModernFsrGeneration, (msg, pct) =>
                            {
                                try
                                {
                                    Dispatcher.BeginInvoke(new Action(() =>
                                    {
                                        SetHelixSrStatus("HelixSR setup: " + msg);
                                        if (DownloadProgressPanel != null)
                                        {
                                            DownloadProgressPanel.Visibility = Visibility.Visible;
                                            if (pct.HasValue)
                                            {
                                                DownloadProgressBar.IsIndeterminate = false;
                                                DownloadProgressBar.Value = pct.Value;
                                                DownloadProgressText.Text = "Building HelixSR network — " + pct.Value + "%  " + msg;
                                            }
                                            else
                                            {
                                                DownloadProgressBar.IsIndeterminate = true;
                                                DownloadProgressText.Text = "HelixSR setup: " + msg;
                                            }
                                        }
                                    }));
                                }
                                catch { }
                            }, helixForceRebuild)).ConfigureAwait(true);
                            if (DownloadProgressPanel != null) DownloadProgressPanel.Visibility = Visibility.Collapsed;
                            if (helixIsModernFsrGeneration && !helixIsNgxGeneration)
                                SaveHelixSrNetworkCache(helixDir, helixPreSetupLengths, helix.Tag);
                        }
                        reuse = reuse || reusedCachedNetwork;
                        // Final package check (same as the HelixSR Reinstall button).
                        if (helixIsModernFsrGeneration && !IsHelixSrPackageComplete(helixDir, out var helixStillMissing))
                        {
                            SetDownloadStatus("Update all: HelixSR still incomplete (" + helixStillMissing + ") — setup again…");
                            var cachedDlss2 = await EnsureHelixSrDlssCacheAsync(allowPrompt: report == null).ConfigureAwait(true);
                            await Task.Run(() => RunHelixSrSetup(helixDir, cachedDlss2, helixIsNgxGeneration, helixIsModernFsrGeneration, null, forceRebuild: true)).ConfigureAwait(true);
                            SaveHelixSrNetworkCache(helixDir, SnapshotHelixSrRuntimeLengths(helixDir), helix.Tag);
                        }
                        if (helixIsModernFsrGeneration && !IsHelixSrPackageComplete(helixDir, out var helixFinalMissing))
                            throw new InvalidOperationException("HelixSR package still incomplete: " + helixFinalMissing);

                        IsHelixSrPackageComplete(helixDir, out var helixDoneSummary);
                        WriteInstalledHelixSrVersion(helixDir, helix.Tag, helix.AssetFingerprint);
                        Settings.MoveLegacyHelixSrScalerFolder();
                        Settings.HelixSrFolder = helixDir;
                        try { File.Delete(helixArchive); } catch { }
                        anySourceUpdated = true;
                        refreshHelixSrGames = true;
                        if (report != null) autoUpdatedHelix = true;
                        notes.Add("HelixSR: " + helix.Tag + " ready. " + helixDoneSummary.Replace("\n", "; ") +
                                  " — everything is in the package, good to go." +
                                  (reuse || reusedCachedNetwork ? " (network reused where possible)." : " (setup rebuilt)."));
                        DeleteAutomaticUpdateBackup(helixBackup);
                        DeleteAutomaticUpdateBackup(scalerBackup);
                        }
                        catch
                        {
                            if (report != null)
                            {
                                if (helixBackup != null) RestoreAutomaticUpdateBackup(helixDir, helixBackup);
                                if (scalerBackup != null) RestoreAutomaticUpdateBackup(scalerDir, scalerBackup);
                                else if (!scalerExisted && Directory.Exists(scalerDir)) Directory.Delete(scalerDir, true);
                            }
                            throw;
                        }
                    }
                }
                }
                catch (Exception ex) { failures.Add("HelixSR: " + ex.Message); }

                // 3) Update each installed Cyboman package independently of the selected default.
                var selectedPackage = Fsr4ShaderOverrideToggler.NormalizePackage(Settings.Fsr4ShaderOverridePackage);
                var allCyboVariants = new[] { "exact", "lossy", "4.1.2l-exact", "4.1.2l-lossy", "lossy2" };
                Func<string, bool> cyboPackageInstalled = pkg => allCyboVariants.Any(v =>
                    File.Exists(Path.Combine(Settings.Fsr4ShaderOverrideFolder, pkg, v, "amd_fidelityfx_upscaler_dx12.dll")));
                // Only GPU packages with at least one installed variant are updated, and only those variants.
                var packages = report == null
                    ? Fsr4ShaderOverrideToggler.Packages.Where(cyboPackageInstalled).ToArray()
                    : Fsr4ShaderOverrideToggler.Packages.Where(p => report.CybomanPackagesWithUpdate.Contains(p)).ToArray();
                foreach (var package in packages)
                {
                try
                {
                SetDownloadStatus("Update all: updating FSR 4.1.2 Cyboman…");
                var cybo = await Task.Run(() => GetLatestFsr4OverrideDownload(package)).ConfigureAwait(true);
                var cyboRoot = Path.Combine(Settings.Fsr4ShaderOverrideFolder, package);
                var cyboVariants = allCyboVariants.Where(v =>
                {
                    var folder = Path.Combine(cyboRoot, v);
                    if (!File.Exists(Path.Combine(folder, "amd_fidelityfx_upscaler_dx12.dll"))) return false;
                    if (report == null) return true;
                    var version = NormalizeCybomanMarker(ReadVersionMarker(folder, ".version"));
                    return !string.IsNullOrWhiteSpace(version) && !SameVersion(version, cybo.Tag);
                }).ToArray();
                if (cyboVariants.Length == 0)
                {
                    if (report != null)
                        throw new InvalidOperationException("No tracked variant can be updated automatically; update the package manually.");
                    continue;
                }
                var cyboCurrent = cyboVariants.All(v =>
                {
                    var variantRoot = Path.Combine(cyboRoot, v);
                    var dllExists = File.Exists(Path.Combine(variantRoot, "amd_fidelityfx_upscaler_dx12.dll"));
                    var marker = ReadVersionMarker(variantRoot, ".version");
                    return dllExists && SameVersion(NormalizeCybomanMarker(marker), cybo.Tag);
                });
                if (cyboCurrent)
                {
                    notes.Add("FSR 4.1.2 Cyboman: already up to date (" + cybo.Tag + ").");
                }
                else
                {
                var cyboArchive = Path.Combine(cacheDir, cybo.FileName);
                await Task.Run(() => DownloadFile(cybo.Url, cyboArchive)).ConfigureAwait(true);
                var cyboTemp = Path.Combine(Path.GetTempPath(), "cybo_all_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(cyboTemp);
                try
                {
                    ExtractArchive(cyboArchive, cyboTemp);
                    var allDlls = Directory.GetFiles(cyboTemp, "amd_fidelityfx_upscaler_dx12.dll", SearchOption.AllDirectories);
                    var root = Path.Combine(Settings.Fsr4ShaderOverrideFolder, package);
                    foreach (var variant in cyboVariants)
                    {
                        var source = allDlls.FirstOrDefault(f => string.Equals(new DirectoryInfo(Path.GetDirectoryName(f)).Name, variant, StringComparison.OrdinalIgnoreCase));
                        if (source == null) throw new InvalidOperationException("Cyboman archive did not contain the " + variant + " DLL.");
                        var target = Path.Combine(root, variant);
                        Directory.CreateDirectory(target);
                        // Release folders intentionally use the stable AMD loader name; keep it unchanged.
                        File.Copy(source, Path.Combine(target, "amd_fidelityfx_upscaler_dx12.dll"), true);
                        var warning = Path.Combine(Path.GetDirectoryName(source), "WARNING.txt");
                        if (File.Exists(warning)) File.Copy(warning, Path.Combine(target, "WARNING.txt"), true);
                        File.WriteAllText(Path.Combine(target, ".version"), cybo.Tag ?? "latest");
                        // Per-game Cyboman selection currently uses the global GPU package.
                        if (report != null && string.Equals(package, selectedPackage, StringComparison.OrdinalIgnoreCase))
                            autoUpdatedCybomanVariants.Add(variant);
                    }
                    if (report == null) File.WriteAllText(Path.Combine(root, ".version"), cybo.Tag ?? "latest");
                }
                finally { try { Directory.Delete(cyboTemp, true); } catch { } try { File.Delete(cyboArchive); } catch { } }
                anySourceUpdated = true;
                refreshOptiScalerManagedGames = true;
                notes.Add("FSR 4.1.2 Cyboman: updated to " + (cybo.Tag ?? "latest") + " (" + package + ").");
                }
                }
                catch (Exception ex) { failures.Add("FSR 4.1.2 Cyboman " + package + ": " + ex.Message); }
                }

                Settings.Persist();

                // Propagate only the source types that actually changed. A HelixSR-only update
                // must not reinstall the selected Stable/Nightly/Discord OptiScaler payload.
                if (report != null)
                {
                    if (anySourceUpdated || autoUpdatedCybomanVariants.Count > 0)
                    {
                        SetDownloadStatus("Updating games that already have OptiScaler installed…");
                        await PaintNowAsync();
                        notes.Add(refreshGamesImmediately
                            ? Settings.UpdateInstalledGames()
                            : Settings.QueueAutomaticGameRefresh(autoUpdatedChannels, autoUpdatedHelix, false, false, autoUpdatedCybomanVariants));
                    }
                }
                else if (refreshOptiScalerManagedGames)
                {
                    SetDownloadStatus("Update all: injecting refreshed managed DLLs into installed games…");
                    await PaintNowAsync();
                    notes.Add(Settings.UpdateInstalledGames());
                }
                else if (refreshHelixSrGames)
                {
                    SetDownloadStatus("Update all: refreshing HelixSR-enabled games…");
                    await PaintNowAsync();
                    notes.Add(Settings.UpdateHelixSrInstalledGames());
                }
                else if (!anySourceUpdated && failures.Count == 0)
                {
                    notes.Add("Everything is already current. No game DLLs were rewritten.");
                }

                if (failures.Count > 0)
                {
                    LastUpdateAllHadFailures = true;
                    notes.Add("Failed (everything else was installed): " + string.Join(" | ", failures));
                }
                else
                {
                    notes.Add("Everything is in the package — you're good to go.");
                }

                Settings.LastUpdateCheckUtcIso = DateTime.UtcNow.ToString("o");
                Settings.Persist();
                lastUpdateReport = null;
                if (report == null || failures.Count == 0)
                {
                    var preserveHelixSr = excludeHelixSr && report?.HelixSrHasUpdate == true;
                    Settings.ClearUpdateAvailability(preserveHelixSr);
                    Settings.ClearUpdateNotifications(preserveHelixSr);
                }
                RefreshInstallButtonLabels();
                SetDownloadStatus(failures.Count > 0 ? "Update all completed with errors." : "Update all completed.");
                RefreshInstallButtonLabels();

                summary = string.Join(" ", notes);
                if (!silent)
                    ShowPopupMessage(
                        string.Join(Environment.NewLine, notes),
                        "OptiScaler Manager — update all",
                        MessageBoxButton.OK,
                        failures.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LastUpdateAllHadFailures = true;
                SetDownloadStatus("Update all failed: " + ex.Message);
                summary = "Update stopped because one source failed: " + ex.Message +
                          (notes.Count > 0 ? " Completed before the failure: " + string.Join(" ", notes) : string.Empty);
                if (!silent)
                    ShowPopupMessage(
                        "Update all stopped because one source failed:\n\n" + ex.Message +
                        (notes.Count > 0 ? "\n\nCompleted before the failure:\n" + string.Join(Environment.NewLine, notes) : string.Empty),
                        "OptiScaler Manager — update all",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
            }
            finally
            {
                if (!silent) Mouse.OverrideCursor = null;
                SetBusy(false);
            }

            return summary;
        }

        private static HelixSrDownloadInfo GetLatestArchiveDownload(string apiUrl, string productName)
        {
            var json = DownloadText(apiUrl);
            var tagMatch = Regex.Match(json, @"""tag_name""\s*:\s*""(?<tag>[^""]+)""");
            var matches = Regex.Matches(json, @"""browser_download_url""\s*:\s*""(?<url>[^""]+\.(?:7z|zip))""", RegexOptions.IgnoreCase);
            if (matches.Count == 0) throw new InvalidOperationException("The latest " + productName + " release has no .7z or .zip asset.");
            var url = matches.Cast<Match>().Select(m => m.Groups["url"].Value.Replace("\\/", "/"))
                .FirstOrDefault(u => u.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
                ?? matches[0].Groups["url"].Value.Replace("\\/", "/");
            return new HelixSrDownloadInfo
            {
                Tag = tagMatch.Success ? tagMatch.Groups["tag"].Value : "latest",
                Url = url,
                FileName = Path.GetFileName(new Uri(url).LocalPath)
            };
        }

        private void ApplyLatencyToInstalled_Click(object sender, RoutedEventArgs e)
        {
            var confirm = ShowPopupMessage(
                "Write the Latency & FPS values above into the OptiScaler.ini of every game that already has OptiScaler installed?\n\n" +
                "This overwrites those options in each game, including any per-game choices.",
                "OptiScaler Manager", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;

            string summary;
            try
            {
                summary = Settings.ApplyLatencyDefaultsToInstalledGames();
            }
            catch (Exception ex)
            {
                summary = "Could not apply the values: " + ex.Message;
            }

            ShowPopupMessage(summary, "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void SetDownloadStatus(string text)
        {
            LogActivity(text);
            if (DownloadStatusText != null)
                DownloadStatusText.Text = text ?? "";
            if (HlxFsr4StatusText != null)
                HlxFsr4StatusText.Text = text ?? "";
            if (UpdateStatusText != null)
            {
                UpdateStatusText.Text = text ?? "";
                UpdateStatusText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
            }
            if (BusyText != null && BusyPanel != null && BusyPanel.Visibility == Visibility.Visible &&
                !string.IsNullOrWhiteSpace(text))
                BusyText.Text = text;
        }

        /// <summary>
        /// Locks the settings content and shows a banner with a moving bar, so long-running
        /// work (downloads, updating installed games) is visibly in progress.
        /// </summary>
        // ---- Activity log -----------------------------------------------------------------------
        // Replaces the old "please wait" banner: every step that is performed is listed while the page is locked,
        // and stays readable afterwards until dismissed.
        private readonly System.Collections.ObjectModel.ObservableCollection<string> activityLog =
            new System.Collections.ObjectModel.ObservableCollection<string>();
        private string lastActivity;
        private bool busyActive;

        private void SetBusy(bool busy)
        {
            busyActive = busy;
            if (MainScroll != null) MainScroll.IsEnabled = !busy;
            if (BusyPanel == null) return;

            if (busy)
            {
                activityLog.Clear();
                lastActivity = null;
                if (BusyText != null) BusyText.Text = "Working…";
                if (ActivityDismissButton != null) ActivityDismissButton.Visibility = Visibility.Collapsed;
                BusyPanel.Visibility = Visibility.Visible;
            }
            else if (activityLog.Count == 0)
            {
                BusyPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                LogActivity("Finished.");
                if (BusyText != null) BusyText.Text = "Finished";
                if (ActivityDismissButton != null) ActivityDismissButton.Visibility = Visibility.Visible;
            }
        }

        private void ActivityDismiss_Click(object sender, RoutedEventArgs e)
        {
            if (BusyPanel != null && !busyActive) BusyPanel.Visibility = Visibility.Collapsed;
        }

        private void OnPluginActivity(string text)
        {
            LogActivity(text);
        }

        private static void LogActivityStatic(string text)
        {
            activeView?.LogActivity(text);
        }

        private void LogActivity(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => LogActivity(text)));
                return;
            }

            text = text.Trim();
            if (BusyPanel == null || (!busyActive && BusyPanel.Visibility != Visibility.Visible)) return;
            if (string.Equals(text, lastActivity, StringComparison.Ordinal)) return;
            lastActivity = text;

            activityLog.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + text);
            while (activityLog.Count > 300) activityLog.RemoveAt(0);
            if (busyActive && BusyText != null) BusyText.Text = text;
            ActivityScroll?.ScrollToEnd();

            // A long synchronous step on the UI thread would otherwise hide the line until it finishes.
            if (busyActive)
                Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() => { }));
        }

        // Lets WPF paint the banner/status before a long synchronous step blocks the UI thread.
        private System.Windows.Threading.DispatcherPriorityAwaitable PaintNowAsync()
        {
            return System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>
        /// Shared install path used by Download (file picker still has its own flow).
        /// </summary>
        private string InstallFromArchivePath(string archivePath, bool deleteArchiveAfter = false, bool assumeOverwrite = false, bool showSummary = true, bool refreshInstalledGames = true, string channel = null, bool removeLegacyRoot = true)
        {
            if (Settings == null || string.IsNullOrEmpty(archivePath) || !File.Exists(archivePath))
                return "Archive not found.";

            var selectedChannel = string.IsNullOrWhiteSpace(channel)
                ? (Settings.OptiScalerDownloadChannel ?? "stable")
                : channel.Trim().ToLowerInvariant();

            var rootDir = Settings.EnsureOptiScalerFolder();
            if (string.IsNullOrWhiteSpace(rootDir))
                return "Could not resolve the extension data folder for managed installs.";

            var extractDir = Path.Combine(rootDir, "Builds", selectedChannel);
            var isUpdate = Directory.Exists(extractDir) &&
                           !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(extractDir, "OptiScaler.dll"));

            if (isUpdate && !assumeOverwrite)
            {
                var overwrite = ShowPopupMessage(
                    $"Replace the managed {selectedChannel} build?\n{extractDir}\n\nThe build folder will be replaced completely. User game configs are not stored here.",
                    "OptiScaler Manager", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (overwrite != MessageBoxResult.Yes)
                    return "Update cancelled.";
            }

            var tempDir = Path.Combine(Path.GetTempPath(), "optiscaler_extract_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                ExtractArchive(archivePath, tempDir);
                var withDll = Directory.GetFiles(tempDir, "OptiScaler.dll", SearchOption.AllDirectories)
                    .Select(Path.GetDirectoryName)
                    .FirstOrDefault(d => !string.IsNullOrEmpty(d));
                if (withDll == null)
                    return "OptiScaler.dll was not found in the archive.";

                // Each channel is a self-contained managed build. Replacing a channel removes
                // every old file from that channel first so Stable/Nightly/Discord never mix.
                if (Directory.Exists(extractDir))
                    Directory.Delete(extractDir, recursive: true);
                Directory.CreateDirectory(extractDir);
                CopyDirectoryContents(withDll, extractDir, preserveExistingIni: false);
                if (removeLegacyRoot) RemoveLegacyRootOptiScalerPayload(rootDir);

                // Installing a build must NOT change the global default (Build selection).
                // The UI explicitly says downloads do not change the default selection.
                // Only refresh games that already use this channel.
                try { File.WriteAllText(Path.Combine(extractDir, ".optiscaler_source.channel"), selectedChannel); } catch { }
                RefreshInstallButtonLabels();

                var bulkSummary = refreshInstalledGames
                    ? Settings.UpdateInstalledGames(selectedChannel)
                    : "Installed-game refresh deferred.";
                if (showSummary)
                {
                    ShowPopupMessage(
                        (isUpdate ? "Updated" : "Installed") + $" OptiScaler {selectedChannel} build to:\n" + extractDir +
                        "\n\n" + bulkSummary,
                        "OptiScaler Manager", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return (isUpdate ? "Updated" : "Installed") + $" OptiScaler {selectedChannel}. " + bulkSummary;
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
                if (deleteArchiveAfter)
                {
                    try { File.Delete(archivePath); } catch { }
                }
            }
        }

    }
}
