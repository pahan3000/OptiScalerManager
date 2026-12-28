using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace OptiScalerInjector.Services
{
    public enum AnrFgState
    {
        /// <summary>No OptiScaler.ini in the game folder (OptiScaler is not injected).</summary>
        NotFound,
        /// <summary>OptiScaler is there but ANR FG is not the active frame generation provider.</summary>
        Disabled,
        /// <summary>ANR FG files are in the game's OptiScaler\custom folder and OptiScaler.ini selects them.</summary>
        Enabled
    }

    public class AnrFgResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public AnrFgState NewState { get; set; }
    }

    /// <summary>
    /// Apex Neural Rendering FG (github.com/apex-compute/ANR) as a custom frame generation provider for an
    /// OptiScaler that is already injected. It does exactly what the package's own install.cmd / uninstall.cmd do,
    /// so the official scripts keep working on a game this class set up (and the other way round):
    ///   - copies "Apex Neural Rendering FG" into &lt;OptiScaler payload&gt;\custom\ (an existing nr_fg.ini is kept),
    ///   - sets [FrameGen] FGInput=nvngxfg, FGNvngxReplacement=Apex Neural Rendering FG, DisableHudless=false,
    ///   - records the previous values in nr_fg_install.json so disabling puts them back.
    /// The package itself is downloaded once into &lt;OptiScaler folder&gt;\ANR-FG and reused for every game.
    /// Same on-disk-state approach as ForceReflexToggler/FakeNvapiToggler: no per-game flag is needed to read the state.
    /// </summary>
    public static class AnrFgToggler
    {
        public const string ProviderName = "Apex Neural Rendering FG";
        public const string RepoUrl = "https://github.com/apex-compute/ANR";
        public const string ReleasesPageUrl = "https://github.com/apex-compute/ANR/releases";

        internal const string VersionMarker = ".optiscaler_anr_fg.version";
        internal const string AssetMarker = ".optiscaler_anr_fg.asset";
        private const string ProviderDll = "nvngx_dlssg.dll";
        private const string InstallRecord = "nr_fg_install.json";
        private const string UserConfig = "nr_fg.ini";
        private const string LegacyFolderName = "nrfg";

        // ---------------------------------------------------------------- long paths

        /// <summary>
        /// The package nests files ~100 characters deep (Apex Neural Rendering FG\dlssg\programs\fg-lite-...\pack.nrx), so under a long
        /// OptiScaler or temp folder the full path passes Windows' 260-character limit. The \\?\ form lifts it.
        /// </summary>
        public static string LongPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            var full = Path.GetFullPath(path);
            if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + full.Substring(2);
            return @"\\?\" + full;
        }

        // Path.GetDirectoryName can reject very long paths on older runtimes; cut the string instead.
        private static string ParentDir(string path)
        {
            var i = path.LastIndexOf('\\');
            return i > 0 ? path.Substring(0, i) : path;
        }

        private static string StripLongPath(string path)
        {
            if (path == null) return null;
            if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + path.Substring(8);
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path.Substring(4);
            return path;
        }

        /// <summary>Extracts a zip with long-path support (ZipFile.ExtractToDirectory throws PathTooLongException on this package).</summary>
        public static void ExtractZip(string zipPath, string destDir)
        {
            var root = LongPath(destDir).TrimEnd('\\') + "\\";
            Directory.CreateDirectory(root);
            using (var zip = System.IO.Compression.ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in zip.Entries)
                {
                    var rel = entry.FullName.Replace('/', '\\');
                    if (rel.Split('\\').Any(part => part == ".." ) || Path.IsPathRooted(rel))
                        throw new InvalidDataException("The archive contains an unsafe path: " + entry.FullName);
                    var longTarget = root + rel;
                    if (string.IsNullOrEmpty(entry.Name)) { Directory.CreateDirectory(longTarget.TrimEnd('\\')); continue; }
                    Directory.CreateDirectory(ParentDir(longTarget));
                    using (var input = entry.Open())
                    using (var output = new FileStream(longTarget, FileMode.Create, FileAccess.Write, FileShare.None))
                        input.CopyTo(output);
                }
            }
        }

        // ---------------------------------------------------------------- managed package (download once)

        public static string PackageProviderFolder(string managedFolder) =>
            string.IsNullOrWhiteSpace(managedFolder) ? string.Empty : Path.Combine(managedFolder, ProviderName);

        public static bool IsInstalled(string managedFolder)
        {
            var folder = PackageProviderFolder(managedFolder);
            return folder.Length > 0 && File.Exists(Path.Combine(folder, "dlssg", ProviderDll));
        }

        public static string ReadInstalledVersion(string managedFolder) => ReadMarker(managedFolder, VersionMarker);
        public static string ReadInstalledAssetFingerprint(string managedFolder) => ReadMarker(managedFolder, AssetMarker);

        /// <summary>
        /// Installs an extracted addon package into the managed folder. Verifies the provider DLL against the hash the
        /// package itself declares (nr_fg_package.json) so a truncated or tampered download is never put in a game.
        /// The old copy is only replaced once the new one is complete.
        /// </summary>
        public static void InstallExtractedPackage(string extractedDir, string managedFolder, string tag, string assetFingerprint)
        {
            if (string.IsNullOrWhiteSpace(managedFolder))
                throw new InvalidOperationException("Set the OptiScaler folder first; ANR FG is kept beside it.");

            var root = FindPackageRoot(extractedDir);
            if (root == null)
                throw new InvalidDataException("The archive has no '" + ProviderName + "' folder: it is not an ANR FG addon package.");

            var dll = Path.Combine(root, ProviderName, "dlssg", ProviderDll);
            if (!File.Exists(dll))
                throw new InvalidDataException("The package is missing " + ProviderName + "\\dlssg\\" + ProviderDll + ".");

            var declared = ReadDeclaredProviderHash(Path.Combine(root, "nr_fg_package.json"));
            if (!string.IsNullOrEmpty(declared))
            {
                var actual = Sha256Hex(dll);
                if (!string.Equals(declared, actual, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The downloaded " + ProviderDll + " does not match the hash its package declares " +
                                                   "(download corrupted). Nothing was installed; try again.");
            }

            var parent = Path.GetDirectoryName(managedFolder.TrimEnd('\\', '/'));
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            var staging = managedFolder.TrimEnd('\\', '/') + ".new";
            var previous = managedFolder.TrimEnd('\\', '/') + ".old";
            DeleteDirectoryQuiet(staging);
            DeleteDirectoryQuiet(previous);
            Directory.CreateDirectory(staging);
            try
            {
                CopyDirectory(Path.Combine(root, ProviderName), Path.Combine(staging, ProviderName), keepExistingNames: null);
                var pkgJson = Path.Combine(root, "nr_fg_package.json");
                if (File.Exists(pkgJson)) File.Copy(pkgJson, Path.Combine(staging, "nr_fg_package.json"), true);
                File.WriteAllText(Path.Combine(staging, VersionMarker), tag ?? string.Empty, new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(staging, AssetMarker), assetFingerprint ?? string.Empty, new UTF8Encoding(false));

                if (Directory.Exists(managedFolder)) Directory.Move(managedFolder, previous);
                try { Directory.Move(staging, managedFolder); }
                catch
                {
                    // Put the old copy back rather than leave nothing installed.
                    if (!Directory.Exists(managedFolder) && Directory.Exists(previous)) Directory.Move(previous, managedFolder);
                    throw;
                }
            }
            finally
            {
                DeleteDirectoryQuiet(staging);
                DeleteDirectoryQuiet(previous);
            }
        }

        public static void RemoveManagedPackage(string managedFolder)
        {
            if (string.IsNullOrWhiteSpace(managedFolder)) return;
            if (Directory.Exists(managedFolder)) Directory.Delete(managedFolder, true);
        }

        // ---------------------------------------------------------------- per game

        public static AnrFgState GetState(string targetFolder)
        {
            var ini = IniPath(targetFolder);
            if (ini == null) return AnrFgState.NotFound;
            var dest = DestFolder(targetFolder, ini);
            if (dest == null || !File.Exists(Path.Combine(dest, "dlssg", ProviderDll))) return AnrFgState.Disabled;

            var replacement = IniEditor.GetValue(ini, "FrameGen", "FGNvngxReplacement");
            var input = IniEditor.GetValue(ini, "FrameGen", "FGInput");
            return string.Equals(replacement, ProviderName, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(input, "nvngxfg", StringComparison.OrdinalIgnoreCase)
                ? AnrFgState.Enabled
                : AnrFgState.Disabled;
        }

        /// <summary>Folder the game's ANR FG files live in, or null when OptiScaler isn't injected.</summary>
        public static string GetGameProviderFolder(string targetFolder)
        {
            var ini = IniPath(targetFolder);
            return ini == null ? null : DestFolder(targetFolder, ini);
        }

        /// <summary>Installed ANR FG version in a game (the package it was copied from), or empty.</summary>
        public static string ReadGameVersion(string targetFolder)
        {
            var dest = GetGameProviderFolder(targetFolder);
            return dest == null ? string.Empty : ReadMarker(dest, VersionMarker);
        }

        /// <summary>
        /// Turns ANR FG on for a game, or refreshes it from the managed package when it already is on (that is how an
        /// update reaches a game). Safe to call repeatedly.
        /// </summary>
        public static AnrFgResult Enable(string managedFolder, string targetFolder)
        {
            var result = new AnrFgResult { NewState = AnrFgState.NotFound };
            try
            {
                var ini = IniPath(targetFolder);
                if (ini == null)
                    return Fail(result, "OptiScaler.ini not found in that folder. Inject OptiScaler into the game first.");
                if (!IsInstalled(managedFolder))
                    return Fail(result, "ANR FG is not downloaded yet. Use Settings > Downloads > ANR FG first.");
                if (!IniMentionsProviderSupport(ini))
                    return Fail(result, "This game's OptiScaler build has no custom frame generation provider support " +
                                        "(its OptiScaler.ini has no FGNvngxReplacement setting). ANR FG needs a newer OptiScaler build: " +
                                        "switch the game to the Nightly build, re-inject, and try again.");
                if (GameIsRunning(targetFolder))
                    return Fail(result, "Close the game first (it is running); nothing was changed.");

                var dest = DestFolder(targetFolder, ini);
                if (dest == null) return Fail(result, "Could not work out OptiScaler's folder from OptiDllPath in OptiScaler.ini.");

                // Earlier ANR builds called the folder "nrfg".
                var legacy = Path.Combine(Path.GetDirectoryName(dest) ?? string.Empty, LegacyFolderName);
                if (File.Exists(Path.Combine(legacy, InstallRecord)))
                {
                    if (Directory.Exists(dest)) Directory.Delete(legacy, true);
                    else Directory.Move(legacy, dest);
                }

                var record = Path.Combine(dest, InstallRecord);
                // A leftover folder without our record (copied by hand or by an earlier inject) is taken over below.
                Directory.CreateDirectory(dest);
                if (!File.Exists(record))
                    File.WriteAllText(record, BuildInstallRecord(ini,
                        IniEditor.GetValue(ini, "FrameGen", "FGInput"),
                        string.Equals(IniEditor.GetValue(ini, "FrameGen", "FGNvngxReplacement"), ProviderName, StringComparison.OrdinalIgnoreCase)
                            ? null : IniEditor.GetValue(ini, "FrameGen", "FGNvngxReplacement"),
                        IniEditor.GetValue(ini, "FrameGen", "DisableHudless")), Encoding.ASCII);

                // nr_fg.ini holds the user's own ANR FG settings (path, max_generated...): never overwrite it.
                var copied = CopyDirectory(PackageProviderFolder(managedFolder), dest, keepExistingNames: new[] { UserConfig });
                File.WriteAllText(Path.Combine(dest, VersionMarker), ReadInstalledVersion(managedFolder), new UTF8Encoding(false));

                IniEditor.SetValue(ini, "FrameGen", "FGInput", "nvngxfg");
                IniEditor.SetValue(ini, "FrameGen", "FGNvngxReplacement", ProviderName);
                // ANR FG generates from the HUD-less color and draws the HUD over it; "Disable HUDless" would strip it.
                IniEditor.SetValue(ini, "FrameGen", "DisableHudless", "false");

                RegisterInManifest(targetFolder, dest, copied);

                result.Success = true;
                result.NewState = AnrFgState.Enabled;
                result.Message = "ANR FG enabled (FGInput=nvngxfg, FGNvngxReplacement=" + ProviderName + "). " +
                                 "Turn on DLSS frame generation in the game; restart the game if it is running.";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = "Failed to enable ANR FG: " + ex.Message;
            }
            return result;
        }

        /// <summary>Removes ANR FG from a game and puts OptiScaler.ini's three settings back as they were.</summary>
        public static AnrFgResult Disable(string targetFolder)
        {
            var result = new AnrFgResult { NewState = AnrFgState.NotFound };
            try
            {
                var ini = IniPath(targetFolder);
                if (ini == null) return Fail(result, "OptiScaler.ini not found in that folder.");
                if (GameIsRunning(targetFolder))
                    return Fail(result, "Close the game first (it is running); nothing was changed.");

                var dest = DestFolder(targetFolder, ini);
                var record = dest == null ? null : Path.Combine(dest, InstallRecord);
                if (record != null && File.Exists(record))
                {
                    var text = File.ReadAllText(record);
                    foreach (var key in new[] { "FGInput", "FGNvngxReplacement", "DisableHudless" })
                    {
                        string before;
                        if (TryReadRecordValue(text, key, out before)) IniEditor.SetValue(ini, "FrameGen", key, before);
                        else IniEditor.RemoveValue(ini, "FrameGen", key);
                    }
                }
                else if (string.Equals(IniEditor.GetValue(ini, "FrameGen", "FGNvngxReplacement"), ProviderName, StringComparison.OrdinalIgnoreCase))
                {
                    // Set by hand without our record: fall back to the provider-less defaults.
                    IniEditor.SetValue(ini, "FrameGen", "FGNvngxReplacement", "auto");
                }

                if (dest != null && Directory.Exists(dest))
                {
                    var files = Directory.GetFiles(dest, "*", SearchOption.AllDirectories).ToList();
                    Directory.Delete(dest, true);
                    UnregisterFromManifest(targetFolder, files);
                    var custom = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(custom) && Directory.Exists(custom) && !Directory.EnumerateFileSystemEntries(custom).Any())
                        Directory.Delete(custom);
                }

                result.Success = true;
                result.NewState = AnrFgState.Disabled;
                result.Message = "ANR FG removed; OptiScaler.ini's FGInput, FGNvngxReplacement and DisableHudless are as before.";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = "Failed to remove ANR FG: " + ex.Message;
            }
            return result;
        }

        // ---------------------------------------------------------------- release lookup

        /// <summary>
        /// Newest release that carries an addon package. Uses the injector's cached/ETag GitHub API call; when the
        /// anonymous API limit is used up it falls back to github.com's own "releases/latest" redirect, which is not
        /// rate limited, and builds the asset URL from the release naming (anr-fg-V.Bxx-addon.zip).
        /// </summary>
        internal static AnrFgRelease GetLatestRelease()
        {
            try
            {
                var releases = ManagedUpdateChecker.GetAnrFgReleases();
                foreach (var r in releases)
                {
                    if (r.draft) continue;
                    var asset = PickAddonAsset(r);
                    if (asset != null)
                        return new AnrFgRelease
                        {
                            Tag = r.tag_name,
                            Version = VersionFromTag(r.tag_name),
                            AssetName = asset.name,
                            AssetUrl = asset.browser_download_url,
                            Fingerprint = string.Join("|",
                                asset.id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                asset.size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                                asset.updated_at ?? string.Empty, asset.digest ?? string.Empty)
                        };
                }
                throw new InvalidOperationException("No ANR FG release with an addon package was found.");
            }
            catch (GitHubRateLimitException)
            {
                var viaRedirect = ResolveLatestViaRedirect();
                if (viaRedirect != null) return viaRedirect;
                throw;
            }
        }

        internal static GitHubAsset PickAddonAsset(GitHubRelease release)
        {
            return release?.assets?.FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a.browser_download_url) &&
                Regex.IsMatch(a.name ?? string.Empty, @"^anr-fg-.+-addon\.zip$", RegexOptions.IgnoreCase));
        }

        /// <summary>"FG-V.B20" -> "V.B20" (what the asset names use).</summary>
        internal static string VersionFromTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return string.Empty;
            return Regex.Replace(tag.Trim(), @"^FG-", string.Empty, RegexOptions.IgnoreCase);
        }

        private static AnrFgRelease ResolveLatestViaRedirect()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(ReleasesPageUrl + "/latest");
                req.AllowAutoRedirect = false;
                req.Method = "HEAD";
                req.UserAgent = "OptiScalerInjector";
                req.Timeout = 20000;
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    var location = resp.Headers["Location"];
                    var m = location == null ? null : Regex.Match(location, @"/releases/tag/(?<tag>[^/?#]+)$");
                    if (m == null || !m.Success) return null;
                    var tag = Uri.UnescapeDataString(m.Groups["tag"].Value);
                    var version = VersionFromTag(tag);
                    var name = "anr-fg-" + version + "-addon.zip";
                    return new AnrFgRelease
                    {
                        Tag = tag,
                        Version = version,
                        AssetName = name,
                        AssetUrl = ReleasesPageUrl + "/download/" + Uri.EscapeDataString(tag) + "/" + name,
                        Fingerprint = string.Empty
                    };
                }
            }
            catch (WebException ex)
            {
                // A 3xx is returned as a normal response above; anything landing here is a real failure.
                var resp = ex.Response as HttpWebResponse;
                var location = resp?.Headers["Location"];
                if (resp != null && !string.IsNullOrEmpty(location))
                {
                    var m = Regex.Match(location, @"/releases/tag/(?<tag>[^/?#]+)$");
                    if (m.Success)
                    {
                        var tag = Uri.UnescapeDataString(m.Groups["tag"].Value);
                        var version = VersionFromTag(tag);
                        var name = "anr-fg-" + version + "-addon.zip";
                        return new AnrFgRelease
                        {
                            Tag = tag, Version = version, AssetName = name, Fingerprint = string.Empty,
                            AssetUrl = ReleasesPageUrl + "/download/" + Uri.EscapeDataString(tag) + "/" + name
                        };
                    }
                }
                return null;
            }
            catch { return null; }
        }

        // ---------------------------------------------------------------- helpers

        private static AnrFgResult Fail(AnrFgResult result, string message)
        {
            result.Success = false;
            result.Message = message;
            return result;
        }

        private static string IniPath(string targetFolder)
        {
            if (string.IsNullOrWhiteSpace(targetFolder) || !Directory.Exists(targetFolder)) return null;
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            return File.Exists(ini) ? ini : null;
        }

        /// <summary>&lt;OptiScaler folder&gt;\custom\Apex Neural Rendering FG, honouring OptiDllPath like the official installer.</summary>
        private static string DestFolder(string targetFolder, string ini)
        {
            var main = ResolveOptiScalerFolder(targetFolder, ini);
            return main == null ? null : Path.Combine(main, "custom", ProviderName);
        }

        private static string ResolveOptiScalerFolder(string targetFolder, string ini)
        {
            var path = ReadKeyInAnySection(ini, "OptiDllPath");
            if (path.Length == 0 || string.Equals(path, "auto", StringComparison.OrdinalIgnoreCase))
                return OptiScalerLayout.GetGamePayloadFolder(targetFolder);
            return Path.IsPathRooted(path) ? path : Path.Combine(targetFolder, path);
        }

        /// <summary>First "key = value" anywhere in the ini (the package's own script looks it up the same way), or empty.</summary>
        private static string ReadKeyInAnySection(string ini, string key)
        {
            try
            {
                var m = Regex.Match(File.ReadAllText(ini), "^[ \\t]*" + Regex.Escape(key) + "[ \\t]*=[ \\t]*(?<v>[^\\r\\n;]*)",
                    RegexOptions.Multiline | RegexOptions.IgnoreCase);
                return m.Success ? m.Groups["v"].Value.Trim() : string.Empty;
            }
            catch { return string.Empty; }
        }

        /// <summary>
        /// The addon only works with an OptiScaler that knows FGNvngxReplacement. Its ini documents every key, so a
        /// build that has never heard of it has no such line (the injector only writes the key when a non-auto value is set).
        /// </summary>
        private static bool IniMentionsProviderSupport(string ini)
        {
            try { return File.ReadAllText(ini).IndexOf("FGNvngxReplacement", StringComparison.OrdinalIgnoreCase) >= 0; }
            catch { return true; }
        }

        private static bool GameIsRunning(string targetFolder)
        {
            try
            {
                var prefix = Path.GetFullPath(targetFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    try
                    {
                        var file = p.MainModule?.FileName;
                        if (file != null && file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch { /* protected processes cannot be inspected: not the game */ }
                }
            }
            catch { }
            return false;
        }

        private static string FindPackageRoot(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
            if (Directory.Exists(Path.Combine(dir, ProviderName))) return dir;
            foreach (var sub in Directory.GetDirectories(dir))
                if (Directory.Exists(Path.Combine(sub, ProviderName))) return sub;
            return null;
        }

        private static string ReadDeclaredProviderHash(string packageJson)
        {
            try
            {
                if (!File.Exists(packageJson)) return null;
                var m = Regex.Match(File.ReadAllText(packageJson), "\"provider_sha256\"\\s*:\\s*\"(?<h>[0-9a-fA-F]{64})\"");
                return m.Success ? m.Groups["h"].Value : null;
            }
            catch { return null; }
        }

        private static string Sha256Hex(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", string.Empty);
        }

        /// <summary>Copies a tree; files whose name is in keepExistingNames are skipped when already present. Returns the files written.</summary>
        private static List<string> CopyDirectory(string source, string dest, string[] keepExistingNames)
        {
            var written = new List<string>();
            var src = LongPath(source).TrimEnd('\\', '/');
            var dst = LongPath(dest).TrimEnd('\\', '/');
            Directory.CreateDirectory(dst);
            foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(src.Length).TrimStart('\\', '/');
                var target = dst + "\\" + rel;
                Directory.CreateDirectory(ParentDir(target));
                if (keepExistingNames != null && File.Exists(target) &&
                    keepExistingNames.Any(n => string.Equals(n, Path.GetFileName(target), StringComparison.OrdinalIgnoreCase)))
                    continue;
                File.Copy(file, target, true);
                written.Add(StripLongPath(target));
            }
            return written;
        }

        private static void RegisterInManifest(string targetFolder, string dest, List<string> files)
        {
            try
            {
                var full = Path.GetFullPath(targetFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                var rels = new List<string>();
                foreach (var f in files.Concat(new[] { Path.Combine(dest, InstallRecord), Path.Combine(dest, VersionMarker) }))
                {
                    var abs = Path.GetFullPath(f);
                    if (abs.StartsWith(full, StringComparison.OrdinalIgnoreCase)) rels.Add(abs.Substring(full.Length));
                }
                if (rels.Count > 0) FileInjector.MergeIntoManifest(targetFolder, rels);
            }
            catch { /* the OptiScaler folder delete on Remove covers the nested layout anyway */ }
        }

        private static void UnregisterFromManifest(string targetFolder, List<string> absoluteFiles)
        {
            try
            {
                var full = Path.GetFullPath(targetFolder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                var rels = absoluteFiles
                    .Select(Path.GetFullPath)
                    .Where(a => a.StartsWith(full, StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.Substring(full.Length))
                    .ToList();
                if (rels.Count > 0) FileInjector.RemoveFromManifest(targetFolder, rels);
            }
            catch { }
        }

        // nr_fg_install.json is written in the shape the package's own scripts use, so install.cmd/uninstall.cmd interoperate.
        private static string BuildInstallRecord(string ini, string input, string replacement, string hudless)
        {
            return "{\"optiscaler_ini\":" + JsonString(ini) + ",\"before\":{" +
                   "\"FGInput\":" + JsonStringOrNull(input) + "," +
                   "\"FGNvngxReplacement\":" + JsonStringOrNull(replacement) + "," +
                   "\"DisableHudless\":" + JsonStringOrNull(hudless) + "}}";
        }

        private static bool TryReadRecordValue(string json, string key, out string value)
        {
            value = null;
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(?:null|\"(?<v>(?:[^\"\\\\]|\\\\.)*)\")");
            if (!m.Success || !m.Groups["v"].Success) return false;
            value = Regex.Unescape(m.Groups["v"].Value);
            return true;
        }

        private static string JsonStringOrNull(string s) => s == null ? "null" : JsonString(s);

        private static string JsonString(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in s ?? string.Empty)
            {
                if (c == '\\' || c == '"') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        private static string ReadMarker(string folder, string file)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder)) return string.Empty;
                var p = Path.Combine(folder, file);
                return File.Exists(p) ? File.ReadAllText(p).Trim() : string.Empty;
            }
            catch { return string.Empty; }
        }

        private static void DeleteDirectoryQuiet(string dir)
        {
            try { var d = LongPath(dir); if (Directory.Exists(d)) Directory.Delete(d, true); } catch { }
        }
    }

    internal sealed class AnrFgRelease
    {
        public string Tag { get; set; }
        /// <summary>Tag without the "FG-" prefix, e.g. V.B20.</summary>
        public string Version { get; set; }
        public string AssetName { get; set; }
        public string AssetUrl { get; set; }
        /// <summary>Asset id|size|updated|digest; empty when resolved through the redirect fallback.</summary>
        public string Fingerprint { get; set; }
    }
}
