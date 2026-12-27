using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace OptiScalerInjector.Services
{
    // Strong signals in the actual injection directory: an installed DXVK module, a Vulkan import in the
    // selected game executable, or (GraphicsApiDetector, ported from the ReShade Injector extension) Vulkan
    // loaded at run time by an exe / game DLL with no Direct3D (shadPS4-style emulators, volk, SDL).
    // The detector only ever says "Vulkan" when there is no Direct3D import, so DirectX games keep their normal proxy.
    internal static class VulkanProxyDetector
    {
        internal static bool IsVulkanOrDxvk(string folder, params string[] executables)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;
                foreach (var name in new[] { "dxgi.dll", "d3d11.dll", "d3d10core.dll", "d3d9.dll" })
                    if (DllIdentity.IsDxvkModule(Path.Combine(folder, name))) return true;

                foreach (var exe in executables ?? new string[0])
                    if (InFolder(exe, folder) && (ImportsVulkan(exe) || DetectorSaysVulkan(exe))) return true;

                // A launcher often lives elsewhere. If there is exactly one exe here,
                // it is a better candidate than a launcher outside the injection directory.
                var files = Directory.GetFiles(folder, "*.exe", SearchOption.TopDirectoryOnly);
                if (files.Length == 1 && (ImportsVulkan(files[0]) || DetectorSaysVulkan(files[0]))) return true;

                // Nothing decisive in the exe: look at the biggest game DLLs and Vulkan / SPIR-V files beside it.
                var sibling = GraphicsApiDetector.DetectFromSiblings(folder);
                if (sibling != null && sibling.Api == GraphicsApi.Vulkan) return true;
            }
            catch { /* An unreadable directory is not evidence of Vulkan. */ }
            return false;
        }

        private static bool DetectorSaysVulkan(string exe)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return false;
                var hint = GraphicsApiDetector.DetectVulkan(exe, HasD3D12Runtime(Path.GetDirectoryName(Path.GetFullPath(exe))));
                return hint != null && hint.Api == GraphicsApi.Vulkan;
            }
            catch { return false; }
        }

        // A game that ships the D3D12 runtime (UE: D3D12\x64\D3D12Core.dll) is a DirectX 12 game, not a Vulkan one.
        private static bool HasD3D12Runtime(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir)) return false;
                return File.Exists(Path.Combine(dir, "D3D12Core.dll")) ||
                       File.Exists(Path.Combine(dir, "D3D12", "D3D12Core.dll")) ||
                       File.Exists(Path.Combine(dir, "D3D12", "x64", "D3D12Core.dll"));
            }
            catch { return false; }
        }

        private static bool InFolder(string file, string folder)
        {
            try { return !string.IsNullOrWhiteSpace(file) && File.Exists(file) &&
                string.Equals(Path.GetDirectoryName(Path.GetFullPath(file)).TrimEnd('\\', '/'),
                    Path.GetFullPath(folder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        private struct Section { public uint Address, Size, Raw, RawSize; }

        // PE import directory [1] and delay-import directory [13], bounded and read-only.
        private static bool ImportsVulkan(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new BinaryReader(stream))
                {
                    if (stream.Length < 64 || reader.ReadUInt16() != 0x5A4D) return false;
                    stream.Position = 0x3c;
                    var pe = reader.ReadUInt32();
                    if (pe > stream.Length - 24) return false;
                    stream.Position = pe;
                    if (reader.ReadUInt32() != 0x4550) return false;
                    reader.ReadUInt16();
                    var count = reader.ReadUInt16();
                    if (count == 0 || count > 96) return false;
                    stream.Position += 12;
                    var optionalSize = reader.ReadUInt16();
                    reader.ReadUInt16();
                    var optional = stream.Position;
                    var magic = reader.ReadUInt16();
                    var directory = magic == 0x20b ? 112 : magic == 0x10b ? 96 : 0;
                    if (directory == 0 || optionalSize < directory || optional + optionalSize > stream.Length) return false;
                    stream.Position = optional + directory - 4;
                    var dirs = reader.ReadUInt32();
                    var sections = new List<Section>();
                    stream.Position = optional + optionalSize;
                    for (int i = 0; i < count; i++)
                    {
                        stream.Position += 8;
                        var size = reader.ReadUInt32();
                        var address = reader.ReadUInt32();
                        var rawSize = reader.ReadUInt32();
                        var raw = reader.ReadUInt32();
                        stream.Position += 16;
                        sections.Add(new Section { Address = address, Size = Math.Max(size, rawSize), Raw = raw, RawSize = rawSize });
                    }
                    long Offset(uint rva)
                    {
                        foreach (var s in sections)
                        {
                            var delta = (long)rva - s.Address;
                            if (delta >= 0 && delta < s.Size && delta < s.RawSize && (long)s.Raw + delta < stream.Length)
                                return (long)s.Raw + delta;
                        }
                        return -1;
                    }
                    bool TableHasVulkan(int index, int stride, int nameOffset, bool delay)
                    {
                        if (dirs <= index || optionalSize < directory + (index + 1) * 8) return false;
                        stream.Position = optional + directory + index * 8;
                        var rva = reader.ReadUInt32();
                        var size = reader.ReadUInt32();
                        var start = Offset(rva);
                        if (rva == 0 || size < stride || start < 0) return false;
                        var max = (int)Math.Min(4096L, (long)size / stride);
                        for (int i = 0; i < max; i++)
                        {
                            var pos = start + (long)i * stride;
                            if (pos < 0 || pos + stride > stream.Length) break;
                            stream.Position = pos;
                            var first = reader.ReadUInt32();
                            stream.Position = pos + nameOffset;
                            var name = reader.ReadUInt32();
                            if (first == 0 && name == 0) break;
                            // Old delay-load descriptors can store VAs, not RVAs: skip rather than guess.
                            if (delay && (first & 1) == 0) continue;
                            var namePos = Offset(name);
                            if (namePos < 0) continue;
                            stream.Position = namePos;
                            var bytes = new List<byte>();
                            for (int j = 0; j < 260; j++)
                            {
                                int b = stream.ReadByte();
                                if (b < 0) break;
                                if (b == 0)
                                {
                                    if (string.Equals(Encoding.ASCII.GetString(bytes.ToArray()), "vulkan-1.dll", StringComparison.OrdinalIgnoreCase)) return true;
                                    break;
                                }
                                bytes.Add((byte)b);
                            }
                        }
                        return false;
                    }
                    return TableHasVulkan(1, 20, 12, false) || TableHasVulkan(13, 32, 4, true);
                }
            }
            catch { return false; }
        }
    }
}
