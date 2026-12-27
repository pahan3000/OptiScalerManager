using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;

namespace OptiScalerInjector.Services
{
    internal sealed class ManagedUpdateReport
    {
        public bool HasUpdates { get; set; }
        public bool HasApplicableUpdates { get; set; }
        public bool HasIncompleteChecks { get; set; }
        public string Summary { get; set; }
        public bool OptiScalerHasUpdate { get; set; }
        public bool OptiStableHasUpdate { get; set; }
        public bool OptiNightlyHasUpdate { get; set; }
        /// <summary>GPU packages (see Fsr4ShaderOverrideToggler.Packages) that are installed and have a newer release.</summary>
        public HashSet<string> CybomanPackagesWithUpdate { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public bool HelixSrHasUpdate { get; set; }
        public bool AnrFgHasUpdate { get; set; }
        public bool CybomanHasUpdate { get; set; }
    }

    /// <summary>GitHub's anonymous API limit is used up. Message holds the full explanation (with the reset time).</summary>
    internal sealed class GitHubRateLimitException : WebException
    {
        internal const string Brief = "GitHub API rate limit reached.";
        public GitHubRateLimitException(string message, Exception inner) : base(message, inner) { }
    }

    internal static class ManagedUpdateChecker
    {
        private const string OptiStableApi = "https://api.github.com/repos/optiscaler/OptiScaler/releases/latest";
        private const string OptiNightlyApi = "https://api.github.com/repos/optiscaler/OptiScaler-nightly/releases?per_page=1";
        private const string HelixReleasesApi = "https://api.github.com/repos/lonewolf0622/HelixSR/releases?per_page=20";
        private const string AnrFgReleasesApi = "https://api.github.com/repos/apex-compute/ANR/releases?per_page=10";
        internal const string HelixReleaseAssetMarker = ".optiscaler_helixsr.asset";
        private const string CybomanReleasesApi = "https://api.github.com/repos/zgauthier2000/fsr4-shader-performance-overrides/releases?per_page=50";

        internal static bool IsDue(OptiScalerInjectorSettings settings)
        {
            if (settings == null || !settings.CheckForUpdatesAutomatically) return false;
            if (string.Equals(settings.UpdateCheckInterval, "On launch", StringComparison.OrdinalIgnoreCase)) return true;
            DateTime last;
            if (!DateTime.TryParse(settings.LastUpdateCheckUtcIso, null, System.Globalization.DateTimeStyles.RoundtripKind, out last))
                return true;
            var interval = GetInterval(settings.UpdateCheckInterval);
            return DateTime.UtcNow - last.ToUniversalTime() >= interval;
        }

        internal static TimeSpan GetInterval(string value)
        {
            if (string.Equals(value, "1 day", StringComparison.OrdinalIgnoreCase)) return TimeSpan.FromDays(1);
            if (string.Equals(value, "1 month", StringComparison.OrdinalIgnoreCase)) return TimeSpan.FromDays(30);
            return TimeSpan.FromDays(7);
        }

        internal static ManagedUpdateReport Check(OptiScalerInjectorSettings settings)
        {
            var lines = new List<string>();
            var updates = false;
            var optiUpdate = false;
            var stableUpdate = false;
            var nightlyUpdate = false;
            var updatedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var helixUpdate = false;
            var anrUpdate = false;
            var cybomanUpdate = false;
            var selectedCybomanUpdate = false;
            var selectedChannel = (settings?.OptiScalerDownloadChannel ?? "stable").Trim();
            var selectedOptiUpdate = false;
            var incomplete = false;
            string rateLimitNote = null;
            // A rate limit hits every component at once: name it briefly per line and explain it once at the end.
            string Why(Exception ex)
            {
                var rl = ex as GitHubRateLimitException;
                if (rl == null) return ex.Message;
                rateLimitNote = rl.Message;
                return GitHubRateLimitException.Brief;
            }

            // Each installed channel is independent of the selected default build.
            foreach (var channel in new[] { "stable", "nightly" })
            {
                try
                {
                    var buildFolder = settings?.GetOptiScalerBuildFolder(channel);
                    if (string.IsNullOrWhiteSpace(buildFolder) ||
                        string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(buildFolder, "OptiScaler.dll")))
                    {
                        // Older installs used the managed root directly. Only associate it with
                        // a channel if its channel marker explicitly identifies that channel.
                        var legacy = settings?.OptiScalerFolder;
                        if (string.IsNullOrWhiteSpace(legacy) ||
                            !string.Equals(ReadMarker(legacy, ".optiscaler_source.channel"), channel, StringComparison.OrdinalIgnoreCase) ||
                            string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(legacy, "OptiScaler.dll")))
                            continue;
                        buildFolder = legacy;
                    }

                    var opti = channel == "nightly" ? GetFirstRelease(OptiNightlyApi) : GetRelease(OptiStableApi);
                    var latest = opti?.tag_name;
                    if (string.IsNullOrWhiteSpace(latest))
                        throw new InvalidOperationException("No release version was returned.");
                    var installed = ReadMarker(buildFolder, ".optiscaler_source.version");
                    var installedChannel = ReadMarker(buildFolder, ".optiscaler_source.channel");
                    if (string.IsNullOrWhiteSpace(installed) ||
                        (!string.IsNullOrWhiteSpace(installedChannel) && !string.Equals(installedChannel, channel, StringComparison.OrdinalIgnoreCase)))
                    {
                        incomplete = true;
                        lines.Add($"OptiScaler ({channel}): installed version unknown; latest {latest}. Reinstall this build to track its version.");
                    }
                    else if (!string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase))
                    {
                        updates = true;
                        optiUpdate = true;
                        if (channel == "stable") stableUpdate = true; else nightlyUpdate = true;
                        var selected = string.Equals(selectedChannel, channel, StringComparison.OrdinalIgnoreCase);
                        if (selected) selectedOptiUpdate = true;
                        lines.Add($"OptiScaler ({channel}): {installed} -> {latest}" +
                            (selected ? "" : " (select this build to update it using Update all)."));
                    }
                    else lines.Add($"OptiScaler ({channel}): up to date ({installed}).");
                }
                catch (Exception ex)
                {
                    incomplete = true;
                    lines.Add($"OptiScaler ({channel}) check failed: {Why(ex)}");
                }
            }

            // Discord builds have no public release API; never pretend they were checked.
            try
            {
                var discordFolder = settings?.GetOptiScalerBuildFolder("discord");
                if (!string.IsNullOrWhiteSpace(discordFolder) &&
                    !string.IsNullOrWhiteSpace(OptiScalerLayout.FindSourceFile(discordFolder, "OptiScaler.dll")))
                {
                    incomplete = true;
                    lines.Add("OptiScaler (Discord/custom): installed; check for updates manually.");
                }
            }
            catch (Exception ex) { incomplete = true; lines.Add("OptiScaler (Discord/custom) detection failed: " + ex.Message); }

            var helixFolder = settings?.HelixSrFolder;
            if (IsHelixInstalled(helixFolder))
            {
                try
                {
                    var helix = GetLatestWindowsCompatibleHelixRelease();
                    var latest = helix?.tag_name;
                    if (string.IsNullOrWhiteSpace(latest)) throw new InvalidOperationException("No release version was returned.");
                    var installed = ReadMarker(helixFolder, ".optiscaler_helixsr.version");
                    var installedAsset = ReadMarker(helixFolder, HelixReleaseAssetMarker);
                    var latestAsset = GetHelixReleaseAssetFingerprint(helix);
                    if (string.IsNullOrWhiteSpace(installed))
                    { incomplete = true; lines.Add($"HelixSR: installed version unknown; latest {latest}."); }
                    else if (!string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase) ||
                             (!string.IsNullOrWhiteSpace(latestAsset) &&
                              !string.Equals(installedAsset, latestAsset, StringComparison.OrdinalIgnoreCase)))
                    {
                        updates = true;
                        helixUpdate = true;
                        lines.Add(string.Equals(installed, latest, StringComparison.OrdinalIgnoreCase)
                            ? $"HelixSR: {latest} package was revised; an update is available."
                            : $"HelixSR: {installed} -> {latest}");
                    }
                    else lines.Add($"HelixSR: up to date ({installed}).");
                }
                catch (Exception ex) { incomplete = true; lines.Add("HelixSR check failed: " + Why(ex)); }
            }

            // Apex Neural Rendering FG (frame generation provider). Only checked once it is actually downloaded.
            var anrFolder = settings?.AnrFgFolder;
            if (AnrFgToggler.IsInstalled(anrFolder))
            {
                try
                {
                    var anr = AnrFgToggler.GetLatestRelease();
                    var installed = AnrFgToggler.ReadInstalledVersion(anrFolder);
                    var installedAsset = AnrFgToggler.ReadInstalledAssetFingerprint(anrFolder);
                    if (string.IsNullOrWhiteSpace(installed))
                    { incomplete = true; lines.Add($"ANR FG: installed version unknown; latest {anr.Version}."); }
                    else if (!string.Equals(installed, anr.Tag, StringComparison.OrdinalIgnoreCase))
                    {
                        updates = true;
                        anrUpdate = true;
                        lines.Add($"ANR FG: {AnrFgToggler.VersionFromTag(installed)} -> {anr.Version}");
                    }
                    else if (!string.IsNullOrWhiteSpace(anr.Fingerprint) && !string.IsNullOrWhiteSpace(installedAsset) &&
                             !string.Equals(installedAsset, anr.Fingerprint, StringComparison.OrdinalIgnoreCase))
                    {
                        // Same tag, replaced asset (the author re-uploads a fixed package under the same release).
                        updates = true;
                        anrUpdate = true;
                        lines.Add($"ANR FG: {anr.Version} package was revised; an update is available.");
                    }
                    else lines.Add($"ANR FG: up to date ({anr.Version}).");
                }
                catch (Exception ex) { incomplete = true; lines.Add("ANR FG check failed: " + Why(ex)); }
            }

            // Scan each package's actual DLLs before querying its release. Version markers
            // without files do not mean a component is installed.
            var selectedPackage = Fsr4ShaderOverrideToggler.NormalizePackage(settings?.Fsr4ShaderOverridePackage);
            foreach (var package in Fsr4ShaderOverrideToggler.Packages)
            {
                var baseFolder = settings?.Fsr4ShaderOverrideFolder;
                if (string.IsNullOrWhiteSpace(baseFolder)) continue;
                var root = Path.Combine(baseFolder, package);
                var folders = new[] { root, Path.Combine(root, "exact"), Path.Combine(root, "lossy"),
                    Path.Combine(root, "4.1.2l-exact"), Path.Combine(root, "4.1.2l-lossy"), Path.Combine(root, "lossy2") }
                    .Where(folder => File.Exists(Path.Combine(folder, "amd_fidelityfx_upscaler_dx12.dll"))).ToList();
                if (folders.Count == 0) continue;
                try
                {
                    var latest = GetLatestCybomanRelease(package)?.tag_name;
                    if (string.IsNullOrWhiteSpace(latest)) throw new InvalidOperationException("No release version was returned.");
                    var markers = folders.Select(folder => NormalizeCybomanMarker(ReadMarker(folder, ".version"))).ToList();
                    var outdated = markers.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m) && !string.Equals(m, latest, StringComparison.OrdinalIgnoreCase));
                    var unknown = markers.Any(string.IsNullOrWhiteSpace);
                    if (outdated != null)
                    {
                        updates = true; cybomanUpdate = true;
                        updatedPackages.Add(package);
                        if (package == selectedPackage) selectedCybomanUpdate = true;
                        lines.Add($"FSR 4.1.2 Cyboman ({package}): {outdated} -> {latest}" +
                            (package == selectedPackage ? "" : " (select this GPU package to update it using Update all)."));
                    }
                    else if (!unknown) lines.Add($"FSR 4.1.2 Cyboman ({package}): up to date ({latest}).");
                    if (unknown) { incomplete = true; lines.Add($"FSR 4.1.2 Cyboman ({package}): at least one installed version is unknown; latest {latest}."); }
                }
                catch (Exception ex) { incomplete = true; lines.Add($"Cyboman ({package}) check failed: {Why(ex)}"); }
            }

            if (lines.Count == 0) lines.Add("No supported managed components are installed.");
            if (rateLimitNote != null) { lines.Add(string.Empty); lines.Add(rateLimitNote); }

            var report = new ManagedUpdateReport
            {
                HasUpdates = updates,
                HasApplicableUpdates = selectedOptiUpdate || helixUpdate || anrUpdate || selectedCybomanUpdate,
                HasIncompleteChecks = incomplete,
                Summary = string.Join(Environment.NewLine, lines),
                OptiScalerHasUpdate = optiUpdate,
                OptiStableHasUpdate = stableUpdate,
                OptiNightlyHasUpdate = nightlyUpdate,
                HelixSrHasUpdate = helixUpdate,
                AnrFgHasUpdate = anrUpdate,
                CybomanHasUpdate = cybomanUpdate
            };
            foreach (var pkg in updatedPackages) report.CybomanPackagesWithUpdate.Add(pkg);
            return report;
        }

        private static bool IsHelixInstalled(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;
            return File.Exists(Path.Combine(folder, ".optiscaler_helixsr.version")) ||
                   File.Exists(Path.Combine(folder, "helixsr.dll")) ||
                   File.Exists(Path.Combine(folder, "nvngx.dll")) ||
                   File.Exists(Path.Combine(folder, "manual-install", "dxgi.dll")) ||
                   File.Exists(Path.Combine(folder, "amd_fidelityfx_dx12.dll")) ||
                   File.Exists(Path.Combine(folder, "amd_fidelityfx_upscaler_dx12.dll")) ||
                   File.Exists(Path.Combine(folder, "HelixSR", "helixsr.dll")) ||
                   HelixSrToggler.FindBuiltRuntimeDll(folder) != null;
        }

        /// <summary>apex-compute/ANR releases (newest first). Goes through the shared cached/ETag/token GitHub call.</summary>
        internal static List<GitHubRelease> GetAnrFgReleases() => GetReleases(AnrFgReleasesApi);

        internal static GitHubRelease GetLatestWindowsCompatibleHelixRelease()
        {
            var releases = GetReleases(HelixReleasesApi);
            var release = releases.FirstOrDefault(r => !r.draft && HasZip(r) && IsWindowsCompatibleHelix(r));
            if (release == null) throw new InvalidOperationException("No Windows-compatible HelixSR release was found.");
            return release;
        }

        private static bool IsWindowsCompatibleHelix(GitHubRelease release)
        {
            if (release == null) return false;

            var text = (release.body ?? string.Empty).ToLowerInvariant();
            var tag = release.tag_name ?? string.Empty;
            Version version;
            var versionText = tag.TrimStart('v', 'V');

            // 1.5.x was Linux/Proton-only. 1.6.0 restores Windows support (beta) with a
            // new NGX/DLSS layout, so allow 1.6+ and legacy <=1.4 Windows releases.
            if (Version.TryParse(versionText, out version) && version.Major == 1 && version.Minor == 5)
                return false;

            if (text.Contains("windows is not supported") ||
                text.Contains("linux with proton only") ||
                text.Contains("linux/proton-only") ||
                text.Contains("linux/proton only"))
                return false;

            return true;
        }

        internal static string GetZipAssetUrl(GitHubRelease release)
        {
            return GetZipAsset(release)?.browser_download_url;
        }

        internal static GitHubAsset GetZipAsset(GitHubRelease release)
        {
            var zips = release?.assets?
                .Where(a => !string.IsNullOrWhiteSpace(a.browser_download_url) &&
                            a.browser_download_url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (zips == null || zips.Count == 0) return null;

            // Newer HelixSR releases also attach HelixSR-Scaler-x.y.z.zip next to the main package.
            // The main one is HelixSR-<version>.zip; never pick the Scaler/Desktop extras by accident.
            var main = zips.FirstOrDefault(a => System.Text.RegularExpressions.Regex.IsMatch(
                a.name ?? System.IO.Path.GetFileName(a.browser_download_url),
                @"^HelixSR-v?\d+(\.\d+)*\.zip$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            if (main != null) return main;

            var notExtras = zips.FirstOrDefault(a =>
            {
                var n = a.name ?? System.IO.Path.GetFileName(a.browser_download_url);
                return n.IndexOf("scaler", StringComparison.OrdinalIgnoreCase) < 0 &&
                       n.IndexOf("desktop", StringComparison.OrdinalIgnoreCase) < 0 &&
                       n.IndexOf("linux", StringComparison.OrdinalIgnoreCase) < 0;
            });
            return notExtras ?? zips[0];
        }

        internal static string GetHelixReleaseAssetFingerprint(GitHubRelease release)
        {
            var asset = GetZipAsset(release);
            if (asset == null) return null;
            return string.Join("|",
                asset.id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                asset.size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                asset.updated_at ?? string.Empty,
                asset.digest ?? string.Empty);
        }

        /// <summary>
        /// The DLL archive for the package. The release carries each archive as .7z (about 5.6 MB) and .zip
        /// (about 82 MB) with the same files; .7z is preferred unless <paramref name="prefer7z"/> is false
        /// (no 7-Zip available to extract it), then the .zip is taken.
        /// </summary>
        internal static string GetCybomanAssetUrl(GitHubRelease release, string package, bool prefer7z = true)
        {
            var wanted = Fsr4ShaderOverrideToggler.NormalizePackage(package);
            var assets = release?.assets?
                .Where(a => !string.IsNullOrWhiteSpace(a.browser_download_url))
                .Select(a => a.browser_download_url)
                .Where(u =>
                {
                    // fsr4.1.2-cyboman-rx7000-<date>, fsr4.1.2-cyboman-rx6000-<date>,
                    // fsr4.1.2-igpu-cyboman-rdna3-<date>, fsr4.1.2-igpu-cyboman-rdna2-<date> (each as .7z and .zip).
                    var name = Path.GetFileName(u) ?? string.Empty;
                    if (name.IndexOf("cyboman", StringComparison.OrdinalIgnoreCase) < 0) return false;
                    return string.Equals(Fsr4ShaderOverrideToggler.PackageFromArchiveName(name), wanted, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();
            if (assets == null || assets.Count == 0) return null;

            var sevenZip = assets.FirstOrDefault(u => u.EndsWith(".7z", StringComparison.OrdinalIgnoreCase));
            var zip = assets.FirstOrDefault(u => u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            return prefer7z ? (sevenZip ?? zip) : (zip ?? sevenZip);
        }

        /// <summary>
        /// The repo also publishes experimental "timing kit" releases, so "releases/latest" is not
        /// guaranteed to be the DLL package. Take the newest release that carries the DLL zip.
        /// </summary>
        internal static GitHubRelease GetLatestCybomanRelease(string package)
        {
            var releases = GetReleases(CybomanReleasesApi);
            var release = releases.FirstOrDefault(r => !r.draft && !string.IsNullOrWhiteSpace(GetCybomanAssetUrl(r, package)));
            if (release == null) throw new InvalidOperationException("No FSR 4.1.2 Cyboman release with a " + package + " DLL archive was found.");
            return release;
        }

        private static bool HasZip(GitHubRelease release) => !string.IsNullOrWhiteSpace(GetZipAssetUrl(release));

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

        private static string NormalizeCybomanMarker(string marker)
        {
            if (string.IsNullOrWhiteSpace(marker)) return string.Empty;
            var value = marker.Trim();
            if (!value.StartsWith("archive:", StringComparison.OrdinalIgnoreCase)) return value;
            var match = Regex.Match(value, @"(?<date>20\d{2}-\d{2}-\d{2})", RegexOptions.IgnoreCase);
            return match.Success ? "dll-" + match.Groups["date"].Value : string.Empty;
        }

        private static GitHubRelease GetFirstRelease(string url) => GetReleases(url).FirstOrDefault();
        private static GitHubRelease GetRelease(string url)
        {
            var json = Download(url);
            return Deserialize<GitHubRelease>(json);
        }
        private static List<GitHubRelease> GetReleases(string url)
        {
            var json = Download(url);
            var t = json.TrimStart();
            if (t.StartsWith("[")) return Deserialize<List<GitHubRelease>>(json) ?? new List<GitHubRelease>();
            var one = Deserialize<GitHubRelease>(json);
            return one == null ? new List<GitHubRelease>() : new List<GitHubRelease> { one };
        }
        /// <summary>
        /// GitHub API GET shared by every release lookup. Anonymous API access is limited to 60 requests per hour per
        /// IP address and one update check uses several, so this
        ///  - sends If-None-Match with the cached ETag (a 304 answer does not count against the limit),
        ///  - falls back to cached answers on rate limits except for HelixSR, where stale metadata can hide in-place updates,
        ///  - turns a rate-limit 403/429 into a readable message with the time the limit resets,
        ///  - uses a token from OPTISCALER_INJECTOR_GITHUB_TOKEN / GITHUB_TOKEN when one is set (5000 requests per hour).
        /// </summary>
        internal static string Download(string url) => Download(url, true);

        private static readonly string[] TokenVariables = { "OPTISCALER_INJECTOR_GITHUB_TOKEN", "GITHUB_TOKEN" };

        /// <summary>
        /// Token for GitHub API calls, or null. Looked up in: the process environment, then the user and machine
        /// environment stored in Windows (so a variable set after Playnite started needs no restart or sign-out), then
        /// the first line of %LOCALAPPDATA%\OptiScalerInjector\github_token.txt.
        /// </summary>
        internal static string GetGitHubToken()
        {
            foreach (var name in TokenVariables)
                foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
                {
                    try
                    {
                        var v = Environment.GetEnvironmentVariable(name, target);
                        if (!string.IsNullOrWhiteSpace(v)) return v.Trim().Trim('"');
                    }
                    catch { }
                }
            try
            {
                var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "OptiScalerInjector", "github_token.txt");
                if (File.Exists(file))
                {
                    var first = File.ReadAllLines(file).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
                    if (!string.IsNullOrWhiteSpace(first)) return first.Trim().Trim('"');
                }
            }
            catch { }
            return null;
        }

        private static string Download(string url, bool useToken)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var token = useToken ? GetGitHubToken() : null;

            string cachedEtag = null, cachedBody = null;
            var cacheFile = CacheFileFor(url);
            try
            {
                if (File.Exists(cacheFile))
                {
                    var text = File.ReadAllText(cacheFile, Encoding.UTF8);
                    var nl = text.IndexOf('\n');
                    if (nl > 0)
                    {
                        cachedEtag = text.Substring(0, nl).Trim();
                        cachedBody = text.Substring(nl + 1);
                        if (string.IsNullOrWhiteSpace(cachedEtag) || string.IsNullOrWhiteSpace(cachedBody))
                            cachedEtag = cachedBody = null;
                    }
                }
            }
            catch { cachedEtag = cachedBody = null; }

            try
            {
                using (var wc = new WebClient())
                {
                    wc.Headers[HttpRequestHeader.UserAgent] = "OptiScalerInjector";
                    wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                    if (!string.IsNullOrWhiteSpace(token))
                        wc.Headers[HttpRequestHeader.Authorization] = "Bearer " + token.Trim();
                    if (cachedEtag != null) wc.Headers[HttpRequestHeader.IfNoneMatch] = cachedEtag;

                    var body = wc.DownloadString(url);
                    var etag = wc.ResponseHeaders?[HttpResponseHeader.ETag];
                    if (!string.IsNullOrWhiteSpace(etag))
                    {
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile));
                            File.WriteAllText(cacheFile, etag.Trim() + "\n" + body, new UTF8Encoding(false));
                        }
                        catch { }
                    }
                    return body;
                }
            }
            catch (WebException ex)
            {
                var resp = ex.Response as HttpWebResponse;
                if (resp != null)
                {
                    if (resp.StatusCode == HttpStatusCode.NotModified && cachedBody != null)
                        return cachedBody;

                    // A wrong/expired token makes GitHub answer 401 even where anonymous access works: carry on without it.
                    if (resp.StatusCode == HttpStatusCode.Unauthorized && token != null)
                        return Download(url, false);

                    if (resp.StatusCode == HttpStatusCode.Forbidden || (int)resp.StatusCode == 429)
                    {
                        var remaining = resp.Headers["X-RateLimit-Remaining"];
                        var resetHeader = resp.Headers["X-RateLimit-Reset"];
                        var retryAfter = resp.Headers["Retry-After"];
                        string message = null;
                        try { using (var r = new StreamReader(resp.GetResponseStream())) message = r.ReadToEnd(); } catch { }
                        var limited = remaining == "0" || !string.IsNullOrEmpty(retryAfter) ||
                                      (message != null && message.IndexOf("rate limit", StringComparison.OrdinalIgnoreCase) >= 0);
                        if (limited)
                        {
                            // A stale HelixSR release list can hide a same-tag asset replacement.
                            // Report the check as incomplete instead of claiming it is up to date.
                            if (cachedBody != null &&
                                !string.Equals(url, HelixReleasesApi, StringComparison.OrdinalIgnoreCase))
                                return cachedBody;

                            var when = string.Empty;
                            long epoch;
                            if (long.TryParse(resetHeader, out epoch))
                                when = " It resets around " + DateTimeOffset.FromUnixTimeSeconds(epoch).LocalDateTime.ToString("HH:mm") + ".";
                            throw new GitHubRateLimitException(
                                token == null
                                    ? "GitHub's API rate limit for your connection is used up (anonymous access allows 60 requests per hour per IP address; " +
                                      "a VPN or shared network uses it up faster)." + when +
                                      " No GitHub token was found: set the OPTISCALER_INJECTOR_GITHUB_TOKEN environment variable, or put the token in " +
                                      "%LOCALAPPDATA%\\OptiScalerInjector\\github_token.txt, then check again."
                                    : "GitHub's API rate limit is used up even with your token." + when + " Try again later.",
                                ex);
                        }
                    }
                }
                throw;
            }
        }

        private static string CacheFileFor(string url)
        {
            string name;
            using (var sha = System.Security.Cryptography.SHA1.Create())
                name = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(url ?? string.Empty))).Replace("-", string.Empty);
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "OptiScalerInjector", "ApiCache", name + ".json");
        }
        private static T Deserialize<T>(string json)
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(ms);
        }
    }

    [DataContract]
    internal sealed class GitHubRelease
    {
        [DataMember] public string tag_name { get; set; }
        [DataMember] public string body { get; set; }
        [DataMember] public bool draft { get; set; }
        [DataMember] public bool prerelease { get; set; }
        [DataMember] public List<GitHubAsset> assets { get; set; }
    }

    [DataContract]
    internal sealed class GitHubAsset
    {
        [DataMember] public string name { get; set; }
        [DataMember] public string browser_download_url { get; set; }
        [DataMember] public long id { get; set; }
        [DataMember] public long size { get; set; }
        [DataMember] public string updated_at { get; set; }
        [DataMember] public string digest { get; set; }
    }
}
