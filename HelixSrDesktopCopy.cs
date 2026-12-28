using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using OptiScalerInjector.Services;

namespace OptiScalerInjector
{
    // "Copy from HelixSR Desktop": takes over the release HelixSR Desktop already built, so nothing is rebuilt.
    public partial class OptiScalerInjectorSettingsView
    {
        private async void CopyFromHelixSrDesktop_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            const string title = "OptiScaler Manager — HelixSR";
            try
            {
                SetBusy(true);
                Mouse.OverrideCursor = Cursors.Wait;
                SetHelixSrStatus("Looking for HelixSR Desktop's build…");
                var source = await Task.Run(() => FindBuiltHelixSr(HelixSrDesktopDataFolders())).ConfigureAwait(true);
                Mouse.OverrideCursor = null;

                if (source == null)
                {
                    var owner = Window.GetWindow(this);
                    var picked = ModernFolderPicker.Choose("Choose HelixSR Desktop's folder (or an extracted HelixSR folder)",
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        owner == null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle);
                    if (string.IsNullOrWhiteSpace(picked)) { SetHelixSrStatus("Nothing copied."); return; }
                    source = await Task.Run(() => FindBuiltHelixSr(new[] { picked })).ConfigureAwait(true);
                }
                if (source == null)
                {
                    SetHelixSrStatus("No built HelixSR found.");
                    ShowPopupMessage("No built HelixSR was found there. Set HelixSR up in HelixSR Desktop first.",
                        title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var version = HelixSrFolderVersion(source);
                if (version == null)
                    throw new InvalidOperationException("Could not read the HelixSR version in " + source);
                var tag = "v" + version.ToString(3);
                var installDir = Settings.HelixSrFolder;
                var previousTag = ReadInstalledHelixSrVersion(installDir);
                Version previous;
                if (TryParseReleaseVersion(previousTag, out previous) && previous > version)
                {
                    SetHelixSrStatus("Nothing copied.");
                    ShowPopupMessage($"HelixSR Desktop has {tag}, which is older than the installed {previousTag}. Nothing was copied.",
                        title, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                var full = Path.GetFullPath(source).TrimEnd('\\') + "\\";
                if (full.StartsWith(Path.GetFullPath(installDir).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("That is this extension's own HelixSR folder.");

                Mouse.OverrideCursor = Cursors.Wait;
                SetHelixSrStatus($"Copying HelixSR {tag} from HelixSR Desktop…");
                string fingerprint = null;
                await Task.Run(() =>
                {
                    PrepareHelixSrInstallDirectory(installDir, previousTag, tag);
                    RemoveStaleBuiltHelixSrRuntime(installDir);
                    CopyDirectoryContents(source, installDir);
                    try
                    {
                        // So the update check does not offer the same release again. Skipped when offline.
                        var latest = GetLatestHelixSrDownload();
                        if (string.Equals(latest.Tag, tag, StringComparison.OrdinalIgnoreCase))
                            fingerprint = latest.AssetFingerprint;
                    }
                    catch { }
                }).ConfigureAwait(true);

                WriteInstalledHelixSrVersion(installDir, tag, fingerprint);
                Settings.MoveLegacyHelixSrScalerFolder();
                if (fingerprint != null) Settings.HelixSrUpdateAvailable = false;
                var games = Settings.UpdateHelixSrInstalledGames();
                Settings.Persist();

                IsHelixSrPackageComplete(installDir, out var summary);
                SetHelixSrStatus($"Copied HelixSR {tag} — {summary}.");
                ShowPopupMessage($"Copied HelixSR {tag} from:\n{source}\n\n{summary}\n\n{games}",
                    title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                SetHelixSrStatus("Copy failed.");
                ShowPopupMessage("Copy from HelixSR Desktop failed:\n" + ex.Message, title,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
                SetBusy(false);
                RefreshInstallButtonLabels();
                RefreshDownloadChannelUi();
            }
        }

        private static IEnumerable<string> HelixSrDesktopDataFolders()
        {
            foreach (var special in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData })
            {
                var root = Environment.GetFolderPath(special);
                yield return Path.Combine(root, "HelixSR-Desktop");
                yield return Path.Combine(root, "io.github.lonewolf0622.helixsr-desktop");
            }
        }

        // The newest extracted release (it has setup\helixsr_setup.py) whose network is built, or null.
        private static string FindBuiltHelixSr(IEnumerable<string> roots)
        {
            var found = new List<string>();
            var queue = new Queue<KeyValuePair<string, int>>(roots.Select(r => new KeyValuePair<string, int>(r, 0)));
            var visited = 0;
            while (queue.Count > 0 && visited++ < 3000)
            {
                var current = queue.Dequeue();
                try
                {
                    if (File.Exists(Path.Combine(current.Key, "setup", "helixsr_setup.py")))
                    {
                        if (HelixSrToggler.HasBuiltNetwork(current.Key)) found.Add(current.Key);
                        continue;
                    }
                    if (current.Value >= 5 || !Directory.Exists(current.Key)) continue;
                    foreach (var child in Directory.GetDirectories(current.Key))
                        queue.Enqueue(new KeyValuePair<string, int>(child, current.Value + 1));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return found.OrderByDescending(f => HelixSrFolderVersion(f) ?? new Version(0, 0, 0))
                .ThenByDescending(Directory.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }

        // From the folder name (HelixSR-3.4.1), else from the version stamped on HelixSR's DLL.
        private static Version HelixSrFolderVersion(string folder)
        {
            var match = Regex.Match(Path.GetFileName(folder.TrimEnd('\\', '/')), @"(\d+)\.(\d+)\.(\d+)");
            if (match.Success) return new Version(match.Value);
            var dll = Path.Combine(folder, "HelixSR", "helixsr.dll");
            if (!File.Exists(dll)) return null;
            var info = FileVersionInfo.GetVersionInfo(dll);
            return info.FileMajorPart > 0
                ? new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart)
                : null;
        }
    }
}
