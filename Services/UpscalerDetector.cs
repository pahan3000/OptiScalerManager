using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OptiScalerInjector.Services
{
    public enum UpscalerTech
    {
        DLSS,
        FSR2,
        FSR3,
        XeSS
    }

    /// <summary>
    /// Detects DLSS/FSR/XeSS support by looking for telltale DLLs the game itself
    /// already ships with. This is more reliable than a wiki lookup because it
    /// reflects the exact installed build, not just "the game supports X in general".
    /// </summary>
    public static class UpscalerDetector
    {
        // Only DLLs that prove super-resolution support. DLSS frame generation (nvngx_dlssg.dll) and ray
        // reconstruction (nvngx_dlssd.dll) are deliberately NOT listed: a game can ship them without SR.
        private static readonly Dictionary<string, UpscalerTech> Signatures =
            new Dictionary<string, UpscalerTech>(StringComparer.OrdinalIgnoreCase)
        {
            { "nvngx_dlss.dll", UpscalerTech.DLSS },
            { "nvngx.dll", UpscalerTech.DLSS },
            { "ffx_fsr2_x64.dll", UpscalerTech.FSR2 },
            { "ffx_fsr3_x64.dll", UpscalerTech.FSR3 },
            { "ffx_fsr3upscaler_x64.dll", UpscalerTech.FSR3 },
            { "amd_fidelityfx_dx12.dll", UpscalerTech.FSR3 },
            { "amd_fidelityfx_vk.dll", UpscalerTech.FSR3 },
            { "libxess.dll", UpscalerTech.XeSS },
            { "libxess_dx11.dll", UpscalerTech.XeSS },
            { "sl.dlss.dll", UpscalerTech.DLSS },
            { "ffx_fsr2_api_x64.dll", UpscalerTech.FSR2 },
            { "ffx_fsr2_api_dx12_x64.dll", UpscalerTech.FSR2 },
            { "ffx_fsr2_api_vk_x64.dll", UpscalerTech.FSR2 },
            { "amd_fidelityfx_upscaler_dx12.dll", UpscalerTech.FSR3 },
        };

        private static readonly HashSet<string> SkipDirNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Content", "Engine", "Intermediate", "Saved", "DerivedDataCache",
                ".git", "node_modules", "__pycache__", "Redist", "Redistributables",
                "DirectX", "Support", "_CommonRedist", "EasyAntiCheat", "BattlEye",
                "NvAftermath", "Symbol", "Symbols", "PDB",
                // Never treat injector bookkeeping / payload folders as the game target.
                ".optiscaler_backup", "optiscaler_backup", "OptiScaler", "HelixSR"
            };

        /// <summary>
        /// Scans for known upscaler DLLs near the game binary (shallow), not the whole install tree.
        /// </summary>
        public static List<UpscalerTech> Detect(string installDirectory)
        {
            var found = new List<UpscalerTech>();
            if (string.IsNullOrWhiteSpace(installDirectory) || !Directory.Exists(installDirectory))
                return found;

            try
            {
                // Prefer the resolved exe folder + a few levels — not AllDirectories over Content/.
                foreach (var file in EnumerateFilesLimited(installDirectory, "*.dll", maxDepth: 3, maxFiles: 8000))
                {
                    var name = Path.GetFileName(file);
                    if (Signatures.TryGetValue(name, out var tech) && !found.Contains(tech))
                        found.Add(tech);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            return found;
        }

        // Directories that never hold upscaler DLLs. Unlike the shallow scan, Engine and
        // Plugins are NOT skipped here: Unreal ships nvngx_dlss.dll / FSR / XeSS DLLs under
        // Engine\Plugins\... or <Game>\Plugins\..., far from the executable.
        private static readonly HashSet<string> DeepSkipDirNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Content", "Paks", "Saved", "Intermediate", "DerivedDataCache", ".git",
                "node_modules", "__pycache__", "Redist", "Redistributables", "_CommonRedist",
                "DirectX", "EasyAntiCheat", "BattlEye", "Symbols", "PDB", "Movies", "Videos",
                "Localization", "Audio", "Sounds", "Streaming", "StreamingAssets",
                ".optiscaler_backup", "optiscaler_backup", "OptiScaler", "HelixSR"
            };

        /// <summary>
        /// Checks whether a game ships DLSS / FSR / XeSS by scanning the exe folder (shallow)
        /// and then the whole install directory (deeper). Returns an empty list when none of
        /// the known upscaler DLLs are present.
        /// </summary>
        public static List<UpscalerTech> DetectForGame(string installDirectory, string targetFolder)
        {
            var found = Detect(targetFolder);
            if (found.Count > 0)
                return found;

            if (string.IsNullOrWhiteSpace(installDirectory) || !Directory.Exists(installDirectory))
                return found;

            try
            {
                var queue = new Queue<Tuple<string, int>>();
                queue.Enqueue(Tuple.Create(installDirectory, 0));
                int dirs = 0;
                const int maxDepth = 8;
                const int maxDirs = 4000;

                while (queue.Count > 0 && dirs < maxDirs)
                {
                    var item = queue.Dequeue();
                    dirs++;

                    try
                    {
                        foreach (var file in Directory.EnumerateFiles(item.Item1, "*.dll"))
                        {
                            if (Signatures.TryGetValue(Path.GetFileName(file), out var tech) && !found.Contains(tech))
                                found.Add(tech);
                        }
                    }
                    catch { continue; }

                    if (found.Count > 0)
                        return found;

                    if (item.Item2 >= maxDepth) continue;

                    try
                    {
                        foreach (var sub in Directory.EnumerateDirectories(item.Item1))
                        {
                            if (DeepSkipDirNames.Contains(Path.GetFileName(sub))) continue;
                            queue.Enqueue(Tuple.Create(sub, item.Item2 + 1));
                        }
                    }
                    catch { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            return found;
        }

        /// <summary>
        /// Resolve an injection directory from a real game executable, never from an
        /// upscaler DLL alone. NGX, DLSS, XeSS and plugin directories often contain
        /// SDK DLLs but are not the directory of the running game.
        /// </summary>
        public static string FindLikelyExecutableFolder(string installDirectory, string knownExePath)
        {
            string knownDir = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(knownExePath) && File.Exists(knownExePath) &&
                    string.Equals(Path.GetExtension(knownExePath), ".exe", StringComparison.OrdinalIgnoreCase) &&
                    !LooksLikeNonGameExe(knownExePath) && !IsInjectorInternalPath(Path.GetDirectoryName(knownExePath)))
                    knownDir = Path.GetDirectoryName(Path.GetFullPath(knownExePath));
            }
            catch { }

            if (string.IsNullOrWhiteSpace(installDirectory) || !Directory.Exists(installDirectory))
                return knownDir;

            // issn_pc packages inFAMOUS Second Son.exe in the root as a launcher,
            // while the actual game process is bin\issn-probe.exe. Don't treat
            // similarly named capability tools or the root launcher as that process.
            // Source: https://github.com/Liondarkz/issn_pc/blob/issn/packaging/windows/package.sh
            try
            {
                var root = Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var binDir = Path.Combine(root, "bin");
                var probe = Path.Combine(binDir, "issn-probe.exe");
                var directDir = string.IsNullOrWhiteSpace(knownDir) ? null :
                    Path.GetFullPath(knownDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (File.Exists(probe) && !IsInjectorInternalPath(binDir) &&
                    (directDir == null || string.Equals(directDir, root, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(directDir, binDir, StringComparison.OrdinalIgnoreCase)))
                    return binDir;
            }
            catch { }

            // Several native ports ship a root launcher and put the actual game
            // process in bin beside a separate GPU-capability helper. Recognize the
            // package signature, not just the existence of a bin folder or a DLL.
            // SotC packaging: https://github.com/AjncSystem/ShadowOfTheColossus-PC/blob/main/packaging/windows/package_sotc.sh
            // Bloodborne packaging: https://github.com/AjncSystem/ShadowOfTheColossus-PC/blob/main/packaging/windows/README.md
            try
            {
                var root = Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var bin = Path.Combine(root, "bin");
                if ((knownDir == null || SameFolder(knownDir, root) || SameFolder(knownDir, bin)) &&
                    IsPackagedProbeRuntime(root, bin))
                    return bin;
            }
            catch { }

            // Trust a configured game EXE outside the install root. Root EXEs can be
            // bootstrappers, so examine real game executables in common layouts first.
            try
            {
                var root = Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (knownDir != null && !SameFolder(knownDir, root)) return knownDir;

                // Unreal's actual game is generally the Shipping executable, not the
                // root bootstrapper or an Engine utility. Never guess between builds.
                List<FileInfo> candidates;
                if (!TryCollectGameExecutables(root, out candidates)) return null;
                var shipping = candidates.Where(IsUnrealShippingExecutable).ToList();
                if (shipping.Count > 0)
                {
                    var folders = shipping.Select(f => f.DirectoryName)
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (folders.Count == 1)
                    {
                        if (knownDir == null) return folders[0];
                        var rootSize = new FileInfo(knownExePath).Length;
                        var sameName = shipping.Any(f => SameGameName(f.Name, Path.GetFileName(knownExePath)));
                        // A differently named Shipping EXE is convincing only when the
                        // root action is small enough to plausibly be a bootstrapper.
                        if (sameName || (rootSize > 0 && rootSize <= 10 * 1024 * 1024 &&
                            shipping.Any(f => f.Length >= 4.0 * rootSize))) return folders[0];
                        return null;
                    }
                    if (knownDir != null)
                    {
                        var matching = shipping.Where(f => SameGameName(f.Name, Path.GetFileName(knownExePath)))
                            .Select(f => f.DirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                        if (matching.Count == 1) return matching[0];
                    }
                    return null;
                }

                if (knownDir != null)
                {
                    var knownSize = new FileInfo(knownExePath).Length;
                    // Only override a root play action when a same-named real EXE in a
                    // conventional runtime directory is clearly larger. A large different
                    // EXE is ambiguous: ask rather than silently inject into the root.
                    var alternatives = candidates.Where(f => IsConventionalRuntimeFolder(root, f.DirectoryName) &&
                        !SameFolder(f.DirectoryName, root) && f.Length >= 2.0 * Math.Max(knownSize, 1)).ToList();
                    var matches = alternatives.Where(f => SameGameName(f.Name, Path.GetFileName(knownExePath)))
                        .Select(f => f.DirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (matches.Count == 1 && alternatives.All(f => SameFolder(f.DirectoryName, matches[0])))
                        return matches[0];
                    if (alternatives.Count > 0) return null;
                    return knownDir;
                }

                // Without a trustworthy file action, only choose if every plausible EXE
                // points to the same folder. Size alone doesn't identify the game process.
                var candidateFolders = candidates.Select(f => f.DirectoryName)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return candidateFolders.Count == 1 ? candidateFolders[0] : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }

        private static bool IsPackagedProbeRuntime(string root, string bin)
        {
            try
            {
                if (!Directory.Exists(bin) || IsInjectorInternalPath(bin) ||
                    (File.GetAttributes(bin) & FileAttributes.ReparsePoint) != 0) return false;

                // The published ShadowOfTheColossus-PC package identifies its
                // launcher and runner explicitly, even if a helper is missing.
                var sotcProbe = Path.Combine(bin, "bb-probe.exe");
                if (File.Exists(Path.Combine(root, "SotC.exe")) &&
                    File.Exists(Path.Combine(root, "sotc.py")) && File.Exists(sotcProbe) &&
                    new FileInfo(sotcProbe).Length > 0) return true;

                // Generalize to other packaged ports using the same convention:
                // <name>-probe.exe (the game) and <name>-gpu-capabilities.exe
                // (a helper) beside one another in bin, with launcher resources.
                // Never infer a target from a directory or DLL alone.
                if (!Directory.Exists(Path.Combine(root, "launcher")) ||
                    !(Directory.Exists(Path.Combine(root, "scripts")) || File.Exists(Path.Combine(root, "run.py"))))
                    return false;
                foreach (var probe in Directory.EnumerateFiles(bin, "*-probe.exe"))
                {
                    var name = Path.GetFileName(probe);
                    const string suffix = "-probe.exe";
                    if (!name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                    var prefix = name.Substring(0, name.Length - suffix.Length);
                    if (prefix.Length == 0 || new FileInfo(probe).Length <= 0) continue;
                    if (File.Exists(Path.Combine(bin, prefix + "-gpu-capabilities.exe"))) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool SameFolder(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            return string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsConventionalRuntimeFolder(string root, string folder)
        {
            var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var fullFolder = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!fullFolder.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
            var parts = fullFolder.Substring(fullRoot.Length + 1).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            // Covers bin, bin\x64, bin\x64_dx12, Binaries\Win64, WinGDK,
            // binaries and Retail, including one project-name directory above them.
            return parts.Any(part => string.Equals(part, "bin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(part, "binaries", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(part, "retail", StringComparison.OrdinalIgnoreCase));
        }

        private static string NormalizedGameName(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            // Strip common platform/build suffixes but preserve the game's own name.
            bool changed;
            do
            {
                changed = false;
                foreach (var suffix in new[] { "-shipping", "_shipping", "-win64", "_win64", "-win32", "_win32",
                    "-wingdk", "_wingdk", "-x64", "_x64", "-x86", "_x86", "-dx12", "_dx12", "-dx11", "_dx11" })
                {
                    if (!name.EndsWith(suffix, StringComparison.Ordinal)) continue;
                    name = name.Substring(0, name.Length - suffix.Length);
                    changed = true;
                    break;
                }
            } while (changed);
            return new string(name.Where(char.IsLetterOrDigit).ToArray());
        }

        private static bool SameGameName(string left, string right)
        {
            var a = NormalizedGameName(left);
            var b = NormalizedGameName(right);
            return a.Length >= 3 && string.Equals(a, b, StringComparison.Ordinal);
        }

        /// <summary>
        /// Detect earlier managed installations before auto-injecting elsewhere. Search
        /// only the game tree and never recurse into payloads, backups or junctions.
        /// </summary>
        public static bool HasExistingInjectionInTree(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return false;
            var queue = new Queue<Tuple<string, int>>();
            queue.Enqueue(Tuple.Create(root, 0));
            int visited = 0;
            try
            {
                while (queue.Count > 0)
                {
                    if (++visited > 1000) return true; // Incomplete scan: fail safe.
                    var item = queue.Dequeue();
                    if (File.Exists(Path.Combine(item.Item1, "optiscaler_injector.manifest.json")) ||
                        File.Exists(Path.Combine(item.Item1, "OptiScaler.ini"))) return true;
                    if (item.Item2 >= 4) continue;
                    foreach (var sub in Directory.EnumerateDirectories(item.Item1))
                    {
                        if (SkipDirNames.Contains(Path.GetFileName(sub))) continue;
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                        queue.Enqueue(Tuple.Create(sub, item.Item2 + 1));
                    }
                }
                return false;
            }
            catch { return true; } // Can't confidently rule out an existing installation.
        }

        /// <summary>
        /// Prefer a directory that already contains known upscaler / Streamline DLLs so OptiScaler
        /// lands next to the game's real upscaler path, not next to a launcher-only EXE.
        /// </summary>
        private static string FindUpscalerHostFolder(string installDirectory)
        {
            try
            {
                // Fast common layouts first (issn_pc, many native ports, Steamworks layouts).
                // Prefer the real runtime folder (bin) over pure SDK leaves (bin\dlss, bin\xess).
                // Streamline/XeSS SDK folders hold interposer/libxess DLLs but the process
                // loads from bin — OptiScaler must land next to the EXE.
                string[] preferredRel =
                {
                    "bin",
                    Path.Combine("bin", "x64"),
                    Path.Combine("bin", "win64"),
                    Path.Combine("Binaries", "Win64"),
                    Path.Combine("Binaries", "Win32"),
                    "plugins",
                    Path.Combine("Engine", "Binaries", "ThirdParty", "NVIDIA", "Win64"),
                    // SDK leaves last — only used when parent bin has no signature of its own
                    // and PromoteSdkLeafToParent does not move them up.
                    Path.Combine("bin", "dlss"),
                };
                foreach (var rel in preferredRel)
                {
                    var dir = Path.Combine(installDirectory, rel);
                    if (Directory.Exists(dir) && FolderHasUpscalerSignature(dir))
                        return PromoteSdkLeafToParent(dir);
                }

                // One level of game subfolders: GameName\bin\dlss
                foreach (var sub in Directory.EnumerateDirectories(installDirectory))
                {
                    var name = Path.GetFileName(sub);
                    if (SkipDirNames.Contains(name) || DeepSkipDirNames.Contains(name)) continue;
                    foreach (var rel in preferredRel)
                    {
                        var dir = Path.Combine(sub, rel);
                        if (Directory.Exists(dir) && FolderHasUpscalerSignature(dir))
                            return PromoteSdkLeafToParent(dir);
                    }
                    if (FolderHasUpscalerSignature(sub))
                        return PromoteSdkLeafToParent(sub);
                }

                // Shallow scan for any signature DLL; pick the deepest match under bin/plugins-ish.
                string best = null;
                int bestScore = -1;
                foreach (var file in EnumerateFilesLimited(installDirectory, "*.dll", maxDepth: 5, maxFiles: 6000))
                {
                    var name = Path.GetFileName(file);
                    if (!Signatures.ContainsKey(name) &&
                        !string.Equals(name, "sl.interposer.dll", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(name, "sl.common.dll", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var dir = Path.GetDirectoryName(file);
                    if (string.IsNullOrEmpty(dir) || IsInjectorInternalPath(dir)) continue;
                    var score = ScoreUpscalerHostFolder(installDirectory, dir, name);
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = dir;
                    }
                }

                return PromoteSdkLeafToParent(best);
            }
            catch { return null; }
        }

        /// <summary>
        /// Pure SDK leaves (bin\dlss, bin\xess, fsr*) hold interposer / libxess / FSR DLLs but
        /// usually no game EXE. OptiScaler has to sit next to the process, so promote to the
        /// parent when that parent has executables (issn_pc, similar native ports).
        /// </summary>
        private static string PromoteSdkLeafToParent(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return dir;
            try
            {
                var leaf = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                var isSdkLeaf =
                    string.Equals(leaf, "dlss", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "xess", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "fsr", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "fsr2", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "fsr3", StringComparison.OrdinalIgnoreCase);
                if (!isSdkLeaf) return dir;
                if (Directory.EnumerateFiles(dir, "*.exe").Any()) return dir;

                var parent = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parent) &&
                    Directory.Exists(parent) &&
                    Directory.EnumerateFiles(parent, "*.exe").Any())
                    return parent;
            }
            catch { }
            return dir;
        }

        /// <summary>
        /// True when <paramref name="dir"/> is (or is under) an injector-owned folder that must
        /// never be the injection target — .optiscaler_backup nests, OptiScaler\ payload, HelixSR\.
        /// </summary>
        public static bool IsInjectorInternalPath(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                var full = Path.GetFullPath(dir);
                var parts = full.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                    StringSplitOptions.RemoveEmptyEntries);
                foreach (var part in parts)
                {
                    if (string.Equals(part, ".optiscaler_backup", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(part, "optiscaler_backup", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }

        /// <summary>Walk up out of injector-internal folders to a usable game folder, or null.</summary>
        public static string EscapeInjectorInternalPath(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return dir;
            try
            {
                var current = Path.GetFullPath(dir);
                for (var i = 0; i < 8 && IsInjectorInternalPath(current); i++)
                {
                    var parent = Path.GetDirectoryName(current);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                        return null;
                    current = parent;
                }
                return IsInjectorInternalPath(current) ? null : current;
            }
            catch { return dir; }
        }

        private static bool FolderHasUpscalerSignature(string dir)
        {
            try
            {
                // File.Exists is far cheaper than EnumerateFiles on folders with hundreds of DLLs.
                foreach (var name in Signatures.Keys)
                {
                    if (File.Exists(Path.Combine(dir, name)))
                        return true;
                }
                if (File.Exists(Path.Combine(dir, "sl.interposer.dll"))) return true;
                if (File.Exists(Path.Combine(dir, "sl.common.dll"))) return true;
            }
            catch { }
            return false;
        }

        private static int ScoreUpscalerHostFolder(string installRoot, string dir, string fileName)
        {
            var score = 10;
            // Prefer real upscaler DLLs over interposer-only folders.
            if (Signatures.ContainsKey(fileName)) score += 50;
            if (string.Equals(fileName, "nvngx_dlss.dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "sl.dlss.dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "amd_fidelityfx_upscaler_dx12.dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fileName, "amd_fidelityfx_vk.dll", StringComparison.OrdinalIgnoreCase))
                score += 30;
            try
            {
                var full = Path.GetFullPath(dir);
                var root = Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var rel = full.Length > root.Length
                    ? full.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    : "";
                if (rel.IndexOf("dlss", StringComparison.OrdinalIgnoreCase) >= 0) score += 25;
                if (rel.StartsWith("bin", StringComparison.OrdinalIgnoreCase)) score += 15;
                if (rel.IndexOf("Binaries", StringComparison.OrdinalIgnoreCase) >= 0) score += 10;
                // Mild preference for deeper host folders (bin\\dlss over root).
                score += Math.Min(rel.Count(c => c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar), 4) * 3;

                // Strongly prefer folders that actually contain game executables. Pure SDK
                // subfolders (e.g. bin\xess on issn_pc) only hold libxess*.dll and must not
                // win over the parent bin where the real process lives and where OptiScaler
                // has to be injected.
                try
                {
                    if (Directory.EnumerateFiles(dir, "*.exe").Any())
                        score += 40;
                }
                catch { }

                // Explicit penalty for common pure-SDK leaf folders so bin\xess / bin\dlss lose to bin.
                var leaf = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                if (string.Equals(leaf, "dlss", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "xess", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "fsr", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "fsr2", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(leaf, "fsr3", StringComparison.OrdinalIgnoreCase))
                    score -= 35;

                // Snapshot / payload folders must never win host selection.
                if (IsInjectorInternalPath(full))
                    score -= 1000;
            }
            catch { }
            return score;
        }

        private static bool LooksLikeUeBootstrapperDir(string installRoot, string exeDir)
        {
            if (string.IsNullOrEmpty(installRoot) || string.IsNullOrEmpty(exeDir)) return false;
            try
            {
                var root = Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var dir = Path.GetFullPath(exeDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                // Bootstrapper is usually the install root (or one level down), not Binaries\Win64.
                if (!dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
                var rel = dir.Length > root.Length ? dir.Substring(root.Length).TrimStart('\\', '/') : "";
                if (string.IsNullOrEmpty(rel)) return true;
                // Has Binaries sibling or child → likely root-style layout
                if (Directory.Exists(Path.Combine(root, "Binaries")) ||
                    Directory.Exists(Path.Combine(root, "Engine")))
                    return rel.IndexOf("Binaries", StringComparison.OrdinalIgnoreCase) < 0;
            }
            catch { }
            return false;
        }

        private static bool TryCollectGameExecutables(string root, out List<FileInfo> candidates)
        {
            candidates = new List<FileInfo>();
            var queue = new Queue<Tuple<string, int>>();
            queue.Enqueue(Tuple.Create(root, 0));
            int dirs = 0, files = 0;
            try
            {
                while (queue.Count > 0)
                {
                    // Incomplete or inaccessible scans are ambiguous, not proof that
                    // the candidates seen so far are the only game executables.
                    if (++dirs > 2000) return false;
                    var item = queue.Dequeue();
                    foreach (var file in Directory.EnumerateFiles(item.Item1, "*.exe"))
                    {
                        if (++files > 8000) return false;
                        if (LooksLikeNonGameExe(file) || IsInjectorInternalPath(item.Item1)) continue;
                        var info = new FileInfo(file);
                        if (info.Length > 0) candidates.Add(info);
                    }
                    if (item.Item2 >= 5) continue;
                    foreach (var sub in Directory.EnumerateDirectories(item.Item1))
                    {
                        var name = Path.GetFileName(sub);
                        if (SkipDirNames.Contains(name) || string.Equals(name, "Plugins", StringComparison.OrdinalIgnoreCase)) continue;
                        if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue;
                        queue.Enqueue(Tuple.Create(sub, item.Item2 + 1));
                    }
                }
                return true;
            }
            catch { return false; }
        }

        private static bool IsUnrealShippingExecutable(FileInfo file)
        {
            // A game-project Binaries folder, never Engine or a DLL-only SDK folder.
            var parts = file.DirectoryName.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            if (!parts.Any(p => string.Equals(p, "Binaries", StringComparison.OrdinalIgnoreCase))) return false;
            return new[] { "-Win64-Shipping.exe", "-Win32-Shipping.exe", "-WinGDK-Shipping.exe" }
                .Any(suffix => file.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// BFS file enumeration with directory skip list and depth/file caps.
        /// </summary>
        private static IEnumerable<string> EnumerateFilesLimited(
            string root, string pattern, int maxDepth, int maxFiles)
        {
            var queue = new Queue<Tuple<string, int>>();
            queue.Enqueue(Tuple.Create(root, 0));
            int yielded = 0;
            int dirs = 0;
            const int maxDirs = 120;

            while (queue.Count > 0 && yielded < maxFiles && dirs < maxDirs)
            {
                var item = queue.Dequeue();
                var dir = item.Item1;
                var depth = item.Item2;
                dirs++;

                IEnumerable<string> files = null;
                try { files = Directory.EnumerateFiles(dir, pattern); }
                catch { continue; }

                foreach (var f in files)
                {
                    yield return f;
                    if (++yielded >= maxFiles) yield break;
                }

                if (depth >= maxDepth) continue;

                IEnumerable<string> subs = null;
                try { subs = Directory.EnumerateDirectories(dir); }
                catch { continue; }

                foreach (var sub in subs)
                {
                    var name = Path.GetFileName(sub);
                    if (SkipDirNames.Contains(name)) continue;
                    try { if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0) continue; }
                    catch { continue; }
                    queue.Enqueue(Tuple.Create(sub, depth + 1));
                }
            }
        }

        private static bool LooksLikeNonGameExe(string path)
        {
            var name = Path.GetFileName(path).ToLowerInvariant();
            string[] blacklist =
            {
                "unins", "setup", "redist", "vcredist", "directx", "crashpad",
                "crashreporter", "battleye", "easyanticheat", "launcher"
            };
            return blacklist.Any(name.Contains) || name.StartsWith("eac", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("play ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("play_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("start ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("start_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("unitycrashhandler", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("crashhandler") || name.Contains("crashreport") ||
                name.Contains("benchmark") || name.Contains("capabilities") ||
                name.Equals("play.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("start.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("updater.exe", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("config.exe", StringComparison.OrdinalIgnoreCase);
        }
    }
}
