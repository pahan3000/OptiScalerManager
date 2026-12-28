using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OptiScalerInjector
{
    /// <summary>
    /// HelixSR's Vulkan kernels are one entry (hx_vk_pak) of its kernel pack. On Windows the pack is appended to the
    /// runtime DLL ([DLL][weights][pack][footer]); older builds keep helixsr_kernels.pak. Switching off takes the entry
    /// out and keeps the full pack beside the file, switching on puts it back. No rebuild needed.
    /// </summary>
    public static class HelixSrVulkan
    {
        private const string Entry = "hx_vk_pak";
        private const string Saved = ".vulkan";
        private const string LoosePak = "helixsr_kernels.pak";
        private const string OffMarker = ".optiscaler_helixsr.vulkan_off";

        private sealed class Pack
        {
            public byte[] File;   // the whole file
            public int Start;     // where the pack begins
            public bool Embedded;
            public byte[] Bytes => File.Skip(Start).Take(File.Length - Start - (Embedded ? 32 : 0)).ToArray();
        }

        private static bool IsEmbedded(byte[] footer) =>
            footer.Length == 32 && Encoding.ASCII.GetString(footer, 0, 8) == "HXSRNET1";

        private static Pack Read(string path)
        {
            if (string.Equals(Path.GetFileName(path), LoosePak, StringComparison.OrdinalIgnoreCase))
                return new Pack { File = System.IO.File.ReadAllBytes(path) };
            using (var fs = System.IO.File.OpenRead(path))
            {
                if (fs.Length < 32) return null;
                var footer = new byte[32];
                fs.Seek(-32, SeekOrigin.End);
                if (fs.Read(footer, 0, 32) != 32 || !IsEmbedded(footer)) return null;
            }
            var data = System.IO.File.ReadAllBytes(path);
            var length = BitConverter.ToInt64(data, data.Length - 16);
            if (length <= 0 || length > data.Length - 32) return null;
            return new Pack { File = data, Start = (int)(data.Length - 32 - length), Embedded = true };
        }

        private static string Name(byte[] pak, int at)
        {
            var end = 0;
            while (end < 32 && pak[at + end] != 0) end++;
            return Encoding.ASCII.GetString(pak, at, end);
        }

        /// <summary>The pack without its Vulkan entry, or null when it has none or is not understood.</summary>
        public static byte[] Strip(byte[] pak)
        {
            if (pak == null || pak.Length < 16) return null;
            var count = BitConverter.ToInt32(pak, 12);
            if (count < 0 || count > 4096 || 16 + 40L * count > pak.Length) return null;
            var keep = new List<int>();
            for (var i = 0; i < count; i++)
            {
                var at = 16 + i * 40;
                long off = BitConverter.ToUInt32(pak, at + 32), len = BitConverter.ToUInt32(pak, at + 36);
                if (off + len > pak.Length) return null;
                if (Name(pak, at) != Entry) keep.Add(at);
            }
            if (keep.Count == count) return null;
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write(pak, 0, 12);
                w.Write((uint)keep.Count);
                var off = 16 + 40 * keep.Count;
                foreach (var at in keep)
                {
                    w.Write(pak, at, 32);
                    w.Write((uint)off);
                    w.Write(BitConverter.ToUInt32(pak, at + 36));
                    off += (int)BitConverter.ToUInt32(pak, at + 36);
                }
                foreach (var at in keep)
                    w.Write(pak, (int)BitConverter.ToUInt32(pak, at + 32), (int)BitConverter.ToUInt32(pak, at + 36));
                w.Flush();
                return ms.ToArray();
            }
        }

        private static void Write(string path, Pack pack, byte[] pak)
        {
            var stamp = System.IO.File.GetLastWriteTimeUtc(path);
            var temp = path + ".tmp";
            using (var fs = System.IO.File.Create(temp))
            {
                fs.Write(pack.File, 0, pack.Start);
                fs.Write(pak, 0, pak.Length);
                if (pack.Embedded)
                {
                    var footer = pack.File.Skip(pack.File.Length - 32).ToArray();
                    BitConverter.GetBytes((long)pak.Length).CopyTo(footer, 16);
                    fs.Write(footer, 0, 32);
                }
            }
            try { System.IO.File.Copy(temp, path, true); }
            finally { System.IO.File.Delete(temp); }
            // The newest built DLL is picked by date, so keep it.
            System.IO.File.SetLastWriteTimeUtc(path, stamp);
        }

        private static bool SetFile(string path, bool on)
        {
            var pack = Read(path);
            if (pack == null) return false;
            var now = pack.Bytes;
            var saved = path + Saved;
            if (on)
            {
                if (!System.IO.File.Exists(saved)) return false;
                var full = System.IO.File.ReadAllBytes(saved);
                var less = Strip(full);
                // Not restored when the pack was rebuilt in the meantime.
                if (less == null || !less.SequenceEqual(now)) return false;
                Write(path, pack, full);
            }
            else
            {
                var less = Strip(now);
                if (less == null) return false;
                System.IO.File.WriteAllBytes(saved, now);
                Write(path, pack, less);
            }
            return true;
        }

        private static IEnumerable<string> Files(IEnumerable<string> folders)
        {
            return folders.Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
                .SelectMany(f =>
                {
                    try
                    {
                        return Directory.GetFiles(f, "*.dll", SearchOption.AllDirectories)
                            .Concat(Directory.GetFiles(f, LoosePak, SearchOption.AllDirectories));
                    }
                    catch { return Enumerable.Empty<string>(); }
                })
                .Distinct(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>On: some pack has the Vulkan kernels. Off: some pack has them switched off.</summary>
        public static void GetState(IEnumerable<string> folders, out bool on, out bool off)
        {
            on = off = false;
            foreach (var path in Files(folders))
            {
                try
                {
                    var pack = Read(path);
                    if (pack == null) continue;
                    if (Strip(pack.Bytes) != null) on = true;
                    else if (System.IO.File.Exists(path + Saved)) off = true;
                }
                catch { }
            }
        }

        /// <summary>Switches every pack in the folders; returns the number of files changed.</summary>
        public static int Set(IEnumerable<string> folders, bool on, List<string> errors)
        {
            var changed = 0;
            foreach (var path in Files(folders))
            {
                try { if (SetFile(path, on)) changed++; }
                catch (Exception ex) { errors.Add(path + ": " + ex.Message); }
            }
            return changed;
        }

        /// <summary>Remembers the choice, so an update or rebuild does not bring the kernels back.</summary>
        public static void RememberOff(string helixSrFolder, bool off)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(helixSrFolder) || !Directory.Exists(helixSrFolder)) return;
                var marker = Path.Combine(helixSrFolder, OffMarker);
                if (off) System.IO.File.WriteAllText(marker, "off");
                else System.IO.File.Delete(marker);
            }
            catch { }
        }

        public static bool RememberedOff(string helixSrFolder) =>
            !string.IsNullOrWhiteSpace(helixSrFolder) && System.IO.File.Exists(Path.Combine(helixSrFolder, OffMarker));
    }
}
