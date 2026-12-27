using System;
using System.IO;

namespace OptiScalerInjector.Services
{
    public static class Fsr4XyzToggler
    {
        private const string Section = "OptiScalerInjector";
        private const string Key = "Fsr4Xyz";
        private const string ForwardedName = "amd_fidelityfx_upscaler_dx12.amd.dll";

        public static bool GetState(string targetFolder)
        {
            var ini = Path.Combine(targetFolder ?? "", "OptiScaler.ini");
            return File.Exists(ini) && string.Equals(IniEditor.GetValue(ini, Section, Key), "true", StringComparison.OrdinalIgnoreCase);
        }

        public static void SetEnabled(string managedFolder, string targetFolder, bool enabled)
        {
            var ini = Path.Combine(targetFolder, "OptiScaler.ini");
            if (!File.Exists(ini)) throw new FileNotFoundException("OptiScaler.ini was not found. Inject OptiScaler first.", ini);
            var src = Path.Combine(managedFolder ?? "", "amd_fidelityfx_upscaler_dx12.dll");
            var helixEnabled = HelixSrToggler.UsesFfxForwarding(targetFolder);

            if (enabled)
            {
                if (!File.Exists(src)) throw new FileNotFoundException("fsr4xyz is not installed. Download it from Settings > Downloads first.", src);
                if (helixEnabled)
                {
                    var helix = Path.Combine(targetFolder, "HelixSR"); Directory.CreateDirectory(helix);
                    var myFsr = Path.Combine(helix, "my-fsr");
                    if (HelixSrToggler.SupportsMyFsrFolder(targetFolder))
                    {
                        Directory.CreateDirectory(myFsr);
                        File.Copy(src, Path.Combine(myFsr, "amd_fidelityfx_upscaler_dx12.dll"), true);
                    }
                    else
                    {
                        File.Copy(src, Path.Combine(helix, ForwardedName), true);
                        var hi = Path.Combine(helix, "helixsr.ini"); if (!File.Exists(hi)) File.WriteAllText(hi, "; HelixSR per-game settings" + Environment.NewLine);
                        IniEditor.SetValue(hi, "Forwarding", "UpscalerDll", ForwardedName);
                    }
                }
                else
                {
                    var dst = OptiScalerLayout.GetGamePayloadFile(targetFolder, "amd_fidelityfx_upscaler_dx12.dll");
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    var bak = dst + ".fsr4xyz.orig"; if (File.Exists(dst) && !File.Exists(bak)) File.Copy(dst, bak, false);
                    File.Copy(src, dst, true);
                }
                // fsr4xyz is an INT8 build: it runs with exactly the same ini settings as every
                // other FSR 4 INT8 DLL (see Fsr4Int8Toggler.ApplyInt8Settings).
                Fsr4Int8Toggler.Apply(ini, true);
                IniEditor.SetValue(ini, Section, Key, "true");
            }
            else
            {
                if (helixEnabled)
                {
                    var helix = Path.Combine(targetFolder, "HelixSR");
                    var myFsrDll = Path.Combine(helix, "my-fsr", "amd_fidelityfx_upscaler_dx12.dll");
                    if (File.Exists(myFsrDll)) File.Delete(myFsrDll);
                    var f = Path.Combine(helix, ForwardedName); if (File.Exists(f)) File.Delete(f);
                    var hi = Path.Combine(helix, "helixsr.ini"); if (File.Exists(hi)) IniEditor.SetValue(hi, "Forwarding", "UpscalerDll", "");
                }
                else
                {
                    var dst = OptiScalerLayout.GetGamePayloadFile(targetFolder, "amd_fidelityfx_upscaler_dx12.dll");
                    var bak = dst + ".fsr4xyz.orig"; if (File.Exists(bak)) { File.Copy(bak, dst, true); File.Delete(bak); }
                }
                IniEditor.SetValue(ini, Section, Key, "false");
            }
        }
    }
}
