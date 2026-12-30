using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using OptiScalerInjector.Services;

namespace OptiScalerInjector
{
    public partial class OptiScalerInjectorSettingsView
    {
        private void RefreshDittoSrUi()
        {
            if (DittoSrInstallButton == null || Settings == null) return;
            var installed = DittoSrToggler.IsInstalled(Settings.DittoSrFolder);
            DittoSrInstalledBadge.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
            DittoSrInstallButton.Content = installed ? "Update" : "Download";
        }

        private async void DittoSrDownload_Click(object sender, RoutedEventArgs e)
        {
            if (Settings == null) return;
            var folder = Settings.DittoSrFolder;
            if (string.IsNullOrWhiteSpace(folder))
            {
                DittoSrStatusText.Text = "Set or install the OptiScaler folder first.";
                return;
            }

            SetBusy(true);
            var temp = Path.Combine(Path.GetTempPath(), "ditto" + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                DittoSrStatusText.Text = "Checking latest release…";
                var info = await Task.Run(() => GetLatestArchiveDownload(DittoSrToggler.ReleaseApiUrl, "DittoSR")).ConfigureAwait(true);
                var marker = Path.Combine(folder, DittoSrToggler.VersionFile);
                if (DittoSrToggler.IsInstalled(folder) && File.Exists(marker) && File.ReadAllText(marker).Trim() == info.Tag)
                {
                    DittoSrStatusText.Text = "DittoSR " + info.Tag + " is up to date.";
                    return;
                }

                DittoSrStatusText.Text = "Downloading DittoSR " + info.Tag + "…";
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(temp);
                    var archive = Path.Combine(temp, info.FileName);
                    DownloadFile(info.Url, archive);
                    var extracted = Path.Combine(temp, "x");
                    ExtractArchive(archive, extracted);

                    var dll = Directory.GetFiles(extracted, DittoSrToggler.DllName, SearchOption.AllDirectories).FirstOrDefault();
                    if (dll == null) throw new InvalidOperationException("The release has no " + DittoSrToggler.DllName + ".");
                    Directory.CreateDirectory(folder);
                    File.Copy(dll, Path.Combine(folder, DittoSrToggler.DllName), true);
                    // One DLL serves DirectX 12 and Vulkan.
                    var vk = Path.Combine(Path.GetDirectoryName(dll), DittoSrToggler.VkName);
                    File.Copy(File.Exists(vk) ? vk : dll, Path.Combine(folder, DittoSrToggler.VkName), true);
                    var ini = Directory.GetFiles(extracted, "dittosr.ini", SearchOption.AllDirectories).FirstOrDefault();
                    if (ini != null) File.Copy(ini, Path.Combine(folder, "dittosr.ini"), true);
                    File.WriteAllText(marker, info.Tag);
                }).ConfigureAwait(true);

                DittoSrStatusText.Text = "DittoSR " + info.Tag + " is ready. Pick it in a game's Upscaler addon list.";
                LogActivity(DittoSrStatusText.Text);
            }
            catch (Exception ex)
            {
                DittoSrStatusText.Text = "DittoSR download failed: " + ex.Message;
                LogActivity(DittoSrStatusText.Text);
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
                SetBusy(false);
                RefreshDittoSrUi();
            }
        }

        private void DittoSrGitHub_Click(object sender, RoutedEventArgs e)
        {
            try { OpenExternalUrl(DittoSrToggler.HomeUrl); }
            catch (Exception ex) { DittoSrStatusText.Text = ex.Message; }
        }
    }
}
