using System;
using System.IO;
using System.Text;

namespace OptiScalerInjector.Services
{
    /// <summary>
    /// Recognises DXVK's DLLs and OptiScaler's own proxy by what is inside the file. DXVK needs the names dxgi.dll,
    /// d3d11.dll, d3d10core.dll and d3d9.dll, which is also where OptiScaler (dxgi.dll by default) and other
    /// proxies like to live, so the two have to be kept apart.
    /// </summary>
    internal static class DllIdentity
    {
        private static readonly string[] DxvkModuleNames = { "dxgi.dll", "d3d11.dll", "d3d10core.dll", "d3d9.dll" };

        /// <summary>True when the file is a ReShade build, judged by its version resource (not by its name).</summary>
        public static bool IsReshade(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                var text = v.ProductName + " " + v.FileDescription + " " + v.InternalName + " " + v.OriginalFilename + " " + v.CompanyName;
                return text.IndexOf("reshade", StringComparison.OrdinalIgnoreCase) >= 0 ||
                       text.IndexOf("crosire", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        public static bool IsDxvk(string path)
        {
            return ContainsText(path, "DXVK");
        }

        public static bool IsOptiScaler(string path)
        {
            return ContainsText(path, "OptiScaler");
        }

        /// <summary>
        /// True for a file that carries one of DXVK's module names AND is DXVK. Only those four names are ever
        /// scanned, so deleting OptiScaler's big DLLs stays fast.
        /// OptiScaler binaries can contain the literal "DXVK" in embedded strings; never treat an
        /// OptiScaler proxy as DXVK or reinjection will bounce to winmm.dll / version.dll.
        /// </summary>
        public static bool IsDxvkModule(string path)
        {
            var name = Path.GetFileName(path) ?? string.Empty;
            foreach (var module in DxvkModuleNames)
            {
                if (!string.Equals(name, module, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (IsOptiScaler(path))
                    return false;
                return IsDxvk(path);
            }
            return false;
        }

        /// <summary>True when the file contains the text, as ASCII or UTF-16, ignoring case.</summary>
        public static bool ContainsText(string path, string text)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;

                var lower = text.ToLowerInvariant();
                var ascii = Encoding.ASCII.GetBytes(lower);
                var wide = Encoding.Unicode.GetBytes(lower);

                const int chunk = 1 << 20;
                var buffer = new byte[chunk + wide.Length];
                var carry = 0;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    int read;
                    while ((read = stream.Read(buffer, carry, chunk)) > 0)
                    {
                        var total = carry + read;
                        if (Find(buffer, total, ascii) || Find(buffer, total, wide)) return true;
                        carry = Math.Min(wide.Length - 1, total);
                        Buffer.BlockCopy(buffer, total - carry, buffer, 0, carry);
                    }
                }
            }
            catch
            {
                // unreadable: treat as "not identified"
            }
            return false;
        }

        private static bool Find(byte[] data, int length, byte[] needle)
        {
            var last = length - needle.Length;
            for (var i = 0; i <= last; i++)
            {
                var j = 0;
                for (; j < needle.Length; j++)
                {
                    var b = data[i + j];
                    if (b >= (byte)'A' && b <= (byte)'Z') b = (byte)(b + 32);
                    if (b != needle[j]) break;
                }
                if (j == needle.Length) return true;
            }
            return false;
        }
    }
}
