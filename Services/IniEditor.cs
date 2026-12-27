using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OptiScalerInjector.Services
{
    /// <summary>
    /// Sets a single key's value inside a specific [Section] of an ini file, in place,
    /// without disturbing anything else — comments, spacing, other sections and keys
    /// are left exactly as they were. Built for editing OptiScaler.ini / fakenvapi.ini,
    /// which are heavily commented and should stay human-readable after edits.
    /// </summary>
    public static class IniEditor
    {
        private static readonly object locksSync = new object();
        private static readonly Dictionary<string, object> pathLocks = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        private static object LockFor(string path)
        {
            var fullPath = Path.GetFullPath(path);
            lock (locksSync)
            {
                if (!pathLocks.TryGetValue(fullPath, out var gate)) pathLocks[fullPath] = gate = new object();
                return gate;
            }
        }

        private static void WriteAtomically(string path, string contents)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, contents);
                if (File.Exists(path))
                {
                    try { File.Replace(temp, path, null); }
                    catch (PlatformNotSupportedException) { File.Copy(temp, path, true); }
                    catch (IOException) { File.Copy(temp, path, true); }
                }
                else File.Move(temp, path);
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }
        /// <summary>
        /// Reads a key's current value from a section, or null if the file, section,
        /// or key doesn't exist.
        /// </summary>
        public static string GetValue(string filePath, string section, string key)
        {
            lock (LockFor(filePath))
            {
                if (!File.Exists(filePath)) return null;
                var lines = SplitLines(File.ReadAllText(filePath), out _);
                FindSection(lines, section, out var sectionStart, out var sectionEnd);
                if (sectionStart == -1) return null;
                for (var i = sectionStart + 1; i < sectionEnd; i++)
                    if (TryParseKeyValue(lines[i], key, out var val)) return val;
                return null;
            }
        }

        /// <summary>
        /// Sets key=value under [section]. Creates the file/section/key if any part
        /// of it doesn't exist yet. Existing comments and every other line are untouched.
        /// </summary>
        public static void SetValue(string filePath, string section, string key, string value)
        {
            lock (LockFor(filePath))
            {
                var existing = File.Exists(filePath) ? File.ReadAllText(filePath) : string.Empty;
                var lines = SplitLines(existing, out var newline);
                FindSection(lines, section, out var sectionStart, out var sectionEnd);
                if (sectionStart == -1)
                {
                    if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[lines.Count - 1])) lines.Add(string.Empty);
                    lines.Add($"[{section}]");
                    lines.Add($"{key}={value}");
                }
                else
                {
                    var keyFound = false;
                    for (var i = sectionStart + 1; i < sectionEnd; i++)
                    {
                        if (!TryParseKeyValue(lines[i], key, out _)) continue;
                        var indent = lines[i].Substring(0, lines[i].Length - lines[i].TrimStart().Length);
                        lines[i] = $"{indent}{key}={value}";
                        keyFound = true;
                        break;
                    }
                    if (!keyFound) lines.Insert(sectionEnd, $"{key}={value}");
                }
                WriteAtomically(filePath, string.Join(newline, lines));
            }
        }

        /// <summary>
        /// Removes a key from a section while preserving all unrelated lines.
        /// </summary>
        public static void RemoveValue(string filePath, string section, string key)
        {
            lock (LockFor(filePath))
            {
                if (!File.Exists(filePath)) return;
                var lines = SplitLines(File.ReadAllText(filePath), out var newline);
                FindSection(lines, section, out var sectionStart, out var sectionEnd);
                if (sectionStart == -1) return;
                for (var i = sectionStart + 1; i < sectionEnd; i++)
                {
                    if (!TryParseKeyValue(lines[i], key, out _)) continue;
                    lines.RemoveAt(i);
                    WriteAtomically(filePath, string.Join(newline, lines));
                    return;
                }
            }
        }

        /// <summary>
        /// Reads a simple key=value line. Blank lines, comments, and lines without
        /// an equals sign are ignored.
        /// </summary>
        private static bool TryParseKeyValue(string line, string key, out string value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(line))
            {
                return false;
            }

            var trimmed = line.Trim();
            if (trimmed.StartsWith(";", StringComparison.Ordinal) ||
                trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                return false;
            }

            var separator = trimmed.IndexOf('=');
            if (separator <= 0 ||
                !trimmed.Substring(0, separator).Trim().Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            value = trimmed.Substring(separator + 1).Trim();
            return true;
        }

        private static List<string> SplitLines(string content, out string newline)
        {
            newline = content.Contains("\r\n") ? "\r\n" : "\n";
            return content.Length == 0
                ? new List<string>()
                : content.Replace("\r\n", "\n").Split('\n').ToList();
        }

        /// <summary>
        /// Finds a [section] header and its body. Sets start/end to (-1, -1) if the
        /// section isn't present. end is exclusive — the index of the next section
        /// header, or the line count if this is the last section.
        /// </summary>
        private static void FindSection(List<string> lines, string section, out int start, out int end)
        {
            var header = $"[{section}]";
            for (var i = 0; i < lines.Count; i++)
            {
                if (!lines[i].Trim().Equals(header, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                start = i;
                end = lines.Count;
                for (var j = i + 1; j < lines.Count; j++)
                {
                    var t = lines[j].Trim();
                    if (t.StartsWith("[") && t.EndsWith("]"))
                    {
                        end = j;
                        break;
                    }
                }

                return;
            }

            start = -1;
            end = -1;
        }
    }
}
