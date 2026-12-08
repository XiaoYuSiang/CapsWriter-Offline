using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CapsWriterTW.Shared
{
    public enum GpuVendor
    {
        Unknown,
        Nvidia,
        Amd,
        Intel
    }

    public sealed class GpuInfo
    {
        public string Name { get; set; }
        public string VendorName { get; set; }
        public GpuVendor Vendor { get; set; }
        public double VramGb { get; set; }
        public string DriverVersion { get; set; }
        public bool IsDiscrete { get; set; }

        public string DisplayText
        {
            get
            {
                string kind = IsDiscrete ? "獨顯" : "內顯";
                string vram = VramGb > 0 ? string.Format("{0:0.#} GB VRAM", VramGb) : "共用記憶體";
                return string.Format("{0}（{1} / {2}）", Name, kind, vram);
            }
        }
    }

    public sealed class NpuInfo
    {
        public string Name { get; set; }
        public string Manufacturer { get; set; }
    }

    public sealed class HardwareProfile
    {
        public string CpuName { get; set; }
        public int CpuCores { get; set; }
        public int CpuThreads { get; set; }
        public double TotalRamGb { get; set; }
        public string OsCaption { get; set; }
        public List<GpuInfo> Gpus { get; set; }
        public List<NpuInfo> Npus { get; set; }
        public bool HasVulkan { get; set; }
        public bool HasVcRuntime { get; set; }

        public HardwareProfile()
        {
            Gpus = new List<GpuInfo>();
            Npus = new List<NpuInfo>();
        }

        public GpuInfo BestGpu
        {
            get
            {
                return Gpus
                    .OrderByDescending(g => g.IsDiscrete ? 1 : 0)
                    .ThenByDescending(g => g.Vendor == GpuVendor.Nvidia ? 2 : (g.Vendor == GpuVendor.Amd ? 1 : 0))
                    .ThenByDescending(g => g.VramGb)
                    .FirstOrDefault();
            }
        }

        public bool HasNpu { get { return Npus.Count > 0; } }

        public string BuildSummaryText()
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Format("處理器：{0}（{1} 核心 / {2} 執行緒）", CpuName, CpuCores, CpuThreads));
            sb.AppendLine(string.Format("記憶體：{0:0.#} GB RAM", TotalRamGb));
            if (Gpus.Count > 0)
            {
                foreach (var g in Gpus)
                    sb.AppendLine("顯示卡：" + g.DisplayText);
            }
            else
            {
                sb.AppendLine("顯示卡：未偵測到獨立或硬體加速顯示卡（將使用 CPU 模式）");
            }

            if (Npus.Count > 0)
                sb.AppendLine("AI NPU：" + string.Join("；", Npus.Select(n => n.Name)));
            else
                sb.AppendLine("AI NPU：未偵測到專用 NPU 加速單元");

            sb.AppendLine(string.Format("加速元件：Vulkan {0} / VC++ 執行庫 {1}",
                HasVulkan ? "就緒" : "未偵測到",
                HasVcRuntime ? "已安裝" : "可能缺少"));
            return sb.ToString().TrimEnd();
        }
    }

    public static class HardwareDetector
    {
        private static readonly string[] VirtualGpuKeywords =
        {
            "Microsoft Basic Display",
            "Microsoft Remote Display",
            "Citrix",
            "Parsec",
            "Virtual Desktop",
            "TeamViewer",
            "IddSampleDriver",
            "Mirage",
            "VMware SVGA",
            "QXL"
        };

        private static readonly Regex NpuNameRegex = new Regex(
            @"\b(NPU|IPU)\b|AI Boost|Neural Processing|Hexagon|Ryzen AI",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static HardwareProfile Detect()
        {
            var profile = new HardwareProfile();
            DetectCpu(profile);
            DetectRamAndOs(profile);
            DetectGpus(profile);
            DetectNpus(profile);
            DetectSystemDlls(profile);
            return profile;
        }

        private static void DetectCpu(HardwareProfile profile)
        {
            profile.CpuName = "未知處理器";
            profile.CpuCores = Environment.ProcessorCount;
            profile.CpuThreads = Environment.ProcessorCount;
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        var name = obj["Name"] as string;
                        if (!string.IsNullOrWhiteSpace(name))
                            profile.CpuName = Regex.Replace(name.Trim(), @"\s+", " ");
                        if (obj["NumberOfCores"] != null)
                            profile.CpuCores = Convert.ToInt32(obj["NumberOfCores"]);
                        if (obj["NumberOfLogicalProcessors"] != null)
                            profile.CpuThreads = Convert.ToInt32(obj["NumberOfLogicalProcessors"]);
                        break;
                    }
                }
            }
            catch { }
        }

        private static void DetectRamAndOs(HardwareProfile profile)
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        if (obj["TotalPhysicalMemory"] != null)
                        {
                            double bytes = Convert.ToDouble(obj["TotalPhysicalMemory"]);
                            profile.TotalRamGb = Math.Round(bytes / (1024.0 * 1024.0 * 1024.0), 1);
                        }
                        break;
                    }
                }
            }
            catch { }

            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Caption FROM Win32_OperatingSystem"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        profile.OsCaption = (obj["Caption"] as string ?? "Windows").Trim();
                        break;
                    }
                }
            }
            catch
            {
                profile.OsCaption = "Windows";
            }
        }

        private static void DetectGpus(HardwareProfile profile)
        {
            var gpus = new List<GpuInfo>();
            try
            {
                const string videoClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
                using (var baseKey = Registry.LocalMachine.OpenSubKey(videoClassKey))
                {
                    if (baseKey != null)
                    {
                        foreach (string subName in baseKey.GetSubKeyNames())
                        {
                            if (!Regex.IsMatch(subName, @"^\d{4}$")) continue;
                            using (var sub = baseKey.OpenSubKey(subName))
                            {
                                if (sub == null) continue;
                                string desc = (sub.GetValue("DriverDesc") as string ?? "").Trim();
                                if (string.IsNullOrEmpty(desc) || IsVirtualGpu(desc)) continue;

                                string provider = (sub.GetValue("ProviderName") as string ?? "").Trim();
                                string driverVer = (sub.GetValue("DriverVersion") as string ?? "").Trim();
                                ulong vramBytes = ReadUlongValue(sub.GetValue("HardwareInformation.qwMemorySize"));
                                if (vramBytes == 0)
                                    vramBytes = ReadUlongValue(sub.GetValue("HardwareInformation.MemorySize"));

                                var gpu = BuildGpuInfo(desc, provider, driverVer, vramBytes);
                                if (!gpus.Any(g => string.Equals(g.Name, gpu.Name, StringComparison.OrdinalIgnoreCase)))
                                    gpus.Add(gpu);
                            }
                        }
                    }
                }
            }
            catch { }

            if (gpus.Count == 0)
            {
                try
                {
                    using (var searcher = new ManagementObjectSearcher("SELECT Name, AdapterCompatibility, DriverVersion, AdapterRAM FROM Win32_VideoController"))
                    {
                        foreach (ManagementObject obj in searcher.Get())
                        {
                            string name = (obj["Name"] as string ?? "").Trim();
                            if (string.IsNullOrEmpty(name) || IsVirtualGpu(name)) continue;
                            string vendor = (obj["AdapterCompatibility"] as string ?? "").Trim();
                            string driver = (obj["DriverVersion"] as string ?? "").Trim();
                            ulong ram = obj["AdapterRAM"] != null ? Convert.ToUInt64(obj["AdapterRAM"]) : 0;
                            var gpu = BuildGpuInfo(name, vendor, driver, ram);
                            if (!gpus.Any(g => string.Equals(g.Name, gpu.Name, StringComparison.OrdinalIgnoreCase)))
                                gpus.Add(gpu);
                        }
                    }
                }
                catch { }
            }

            profile.Gpus = gpus
                .OrderByDescending(g => g.IsDiscrete ? 1 : 0)
                .ThenByDescending(g => g.VramGb)
                .ToList();
        }

        private static GpuInfo BuildGpuInfo(string name, string vendorName, string driverVer, ulong vramBytes)
        {
            GpuVendor vendor = IdentifyVendor(name, vendorName);
            double vramGb = vramBytes > 0 ? Math.Round(vramBytes / (1024.0 * 1024.0 * 1024.0), 2) : 0;
            bool isDiscrete = IsDiscreteGpu(name, vendor, vramGb);
            return new GpuInfo
            {
                Name = name,
                VendorName = vendorName,
                Vendor = vendor,
                VramGb = vramGb,
                DriverVersion = driverVer,
                IsDiscrete = isDiscrete
            };
        }

        private static GpuVendor IdentifyVendor(string name, string vendorName)
        {
            string combined = (name + " " + vendorName).ToLowerInvariant();
            if (combined.Contains("nvidia") || combined.Contains("geforce") || combined.Contains("quadro") || combined.Contains("rtx") || combined.Contains("gtx"))
                return GpuVendor.Nvidia;
            if (combined.Contains("amd") || combined.Contains("radeon") || combined.Contains("ati "))
                return GpuVendor.Amd;
            if (combined.Contains("intel") || combined.Contains("uhd") || combined.Contains("iris") || combined.Contains("arc"))
                return GpuVendor.Intel;
            return GpuVendor.Unknown;
        }

        private static bool IsDiscreteGpu(string name, GpuVendor vendor, double vramGb)
        {
            string lower = name.ToLowerInvariant();
            if (vendor == GpuVendor.Nvidia)
                return true;
            if (vendor == GpuVendor.Intel)
                return lower.Contains("arc") && vramGb >= 3.5;
            if (vendor == GpuVendor.Amd)
            {
                if (lower.Contains("radeon rx") || lower.Contains("radeon pro") || vramGb >= 3.5)
                    return !lower.Contains("radeon(tm) graphics") && !lower.Contains("780m") && !lower.Contains("680m") && !lower.Contains("890m");
            }
            return vramGb >= 3.5;
        }

        private static bool IsVirtualGpu(string name)
        {
            return VirtualGpuKeywords.Any(k => name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static ulong ReadUlongValue(object val)
        {
            if (val == null) return 0;
            try
            {
                if (val is long)
                {
                    long lv = (long)val;
                    return lv > 0 ? (ulong)lv : 0;
                }
                if (val is int)
                {
                    int iv = (int)val;
                    return iv > 0 ? (ulong)(uint)iv : 0;
                }
                var bytes = val as byte[];
                if (bytes != null)
                {
                    if (bytes.Length >= 8) return BitConverter.ToUInt64(bytes, 0);
                    if (bytes.Length >= 4) return BitConverter.ToUInt32(bytes, 0);
                }
                return Convert.ToUInt64(val);
            }
            catch
            {
                return 0;
            }
        }

        private static void DetectNpus(HardwareProfile profile)
        {
            var npus = new List<NpuInfo>();
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, Manufacturer, PNPClass FROM Win32_PnPEntity WHERE PNPClass = 'ComputeAccelerator'"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string name = (obj["Name"] as string ?? "").Trim();
                        if (string.IsNullOrEmpty(name)) continue;
                        string mfg = (obj["Manufacturer"] as string ?? "").Trim();
                        if (!npus.Any(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)))
                            npus.Add(new NpuInfo { Name = name, Manufacturer = mfg });
                    }
                }
            }
            catch { }

            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Name, Manufacturer, PNPClass FROM Win32_PnPEntity"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string name = (obj["Name"] as string ?? "").Trim();
                        if (string.IsNullOrEmpty(name)) continue;
                        string pnpClass = (obj["PNPClass"] as string ?? "").Trim();
                        if (string.Equals(pnpClass, "HIDClass", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(pnpClass, "USB", StringComparison.OrdinalIgnoreCase))
                            continue;

                        if (NpuNameRegex.IsMatch(name) && !npus.Any(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase)))
                        {
                            string mfg = (obj["Manufacturer"] as string ?? "").Trim();
                            npus.Add(new NpuInfo { Name = name, Manufacturer = mfg });
                        }
                    }
                }
            }
            catch { }

            profile.Npus = npus;
        }

        private static void DetectSystemDlls(HardwareProfile profile)
        {
            string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
            profile.HasVulkan = File.Exists(Path.Combine(sys32, "vulkan-1.dll"));
            profile.HasVcRuntime = File.Exists(Path.Combine(sys32, "vcruntime140.dll"));
        }
    }
}
