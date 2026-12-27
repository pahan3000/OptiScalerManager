using System;
using System.IO;

namespace OptiScalerInjector.Services
{
    public static class OptiScalerLayout
    {
        public static bool UsesV10PayloadFolder(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) return false;
            var sub = Path.Combine(root, "OptiScaler");
            return Directory.Exists(sub) &&
                   (File.Exists(Path.Combine(sub, "amd_fidelityfx_upscaler_dx12.dll")) ||
                    File.Exists(Path.Combine(sub, "amd_fidelityfx_loader_dx12.dll")));
        }

        public static string FindSourceFile(string root, string fileName)
        {
            if (string.IsNullOrWhiteSpace(root)) return null;
            var direct = Path.Combine(root, fileName);
            if (File.Exists(direct)) return direct;
            var nested = Path.Combine(root, "OptiScaler", fileName);
            return File.Exists(nested) ? nested : null;
        }

        public static string GetGamePayloadFolder(string targetFolder)
        {
            var nested = Path.Combine(targetFolder, "OptiScaler");
            return Directory.Exists(nested) ? nested : targetFolder;
        }

        public static string GetGamePayloadFile(string targetFolder, string fileName)
        {
            return Path.Combine(GetGamePayloadFolder(targetFolder), fileName);
        }
    }
}
