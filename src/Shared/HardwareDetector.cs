using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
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
        public double DedicatedVramGb { get; set; }
        public double SharedMemGb { get; set; }
        public string DriverVersion { get; set; }
        public bool IsDiscrete { get; set; }
        public int DxgiIndex { get; set; }
        public int VulkanIndex { get; set; }
        public uint VendorId { get; set; }
        public uint PciDeviceId { get; set; }
        public string Luid { get; set; }

        public GpuInfo()
        {
            DxgiIndex = -1;
            VulkanIndex = -1;
            Luid = "";
        }

        public string ShortName
        {
            get { return HardwareDetector.FormatShortGpuName(Name); }
        }

        public string DisplayText
        {
            get
            {
                string kind = IsDiscrete ? "獨顯" : "內顯";
                string mem;
                if (IsDiscrete)
                {
                    double gb = DedicatedVramGb > 0 ? DedicatedVramGb : VramGb;
                    mem = gb > 0 ? string.Format("{0:0.#} GB VRAM", gb) : "共用記憶體";
                }
                else
                {
                    mem = SharedMemGb > 0 ? string.Format("共用 {0:0.#} GB", SharedMemGb) : "共用記憶體";
                }
                return string.Format("{0}（{1} / {2}）", Name, kind, mem);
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

        public List<GpuInfo> DiscreteGpus
        {
            get { return Gpus.Where(g => g.IsDiscrete).ToList(); }
        }

        public List<GpuInfo> IntegratedGpus
        {
            get { return Gpus.Where(g => !g.IsDiscrete).ToList(); }
        }

        public int RecommendedCpuThreads
        {
            get
            {
                int cores = CpuCores > 0 ? CpuCores : Math.Max(4, Environment.ProcessorCount / 2);
                return Math.Min(Math.Max(4, cores / 2), 8);
            }
        }

        public GpuInfo BestGpu
        {
            get
            {
                return Gpus
                    .OrderByDescending(g => g.IsDiscrete ? 1 : 0)
                    .ThenByDescending(g => g.Vendor == GpuVendor.Nvidia ? 2 : (g.Vendor == GpuVendor.Amd ? 1 : 0))
                    .ThenByDescending(g => g.DedicatedVramGb > 0 ? g.DedicatedVramGb : g.VramGb)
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
            "Microsoft Basic Render",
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

        public static string FormatShortGpuName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "GPU";
            string s = name.Trim();
            s = Regex.Replace(s, @"\(R\)|\(TM\)|®|™", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^NVIDIA\s+GeForce\s+", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^NVIDIA\s+", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"^AMD\s+Radeon\s+", "Radeon ", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\bGraphics\b", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"\s+", " ").Trim();
            return string.IsNullOrEmpty(s) ? name.Trim() : s;
        }

        private static string NormalizeGpuName(string name)
        {
            string s = Regex.Replace(name ?? "", @"\(R\)|\(TM\)|®|™", "", RegexOptions.IgnoreCase);
            return Regex.Replace(s, @"\s+", " ").Trim().ToLowerInvariant();
        }

        public static HardwareProfile Detect()
        {
            var profile = new HardwareProfile();
            DetectCpu(profile);
            DetectRamAndOs(profile);
            DetectSystemDlls(profile);
            DetectGpus(profile);
            DetectNpus(profile);
            return profile;
        }

        private static void DetectCpu(HardwareProfile profile)
        {
            profile.CpuName = "未知處理器";
            profile.CpuCores = Math.Max(1, Environment.ProcessorCount / 2);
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

        // =========================================================================
        // DXGI + Vulkan 原生列舉與 8-byte LUID 三層精準對齊
        // =========================================================================

        private sealed class RawDxgiGpu
        {
            public int DxgiIndex;
            public string Name;
            public uint VendorId;
            public uint DeviceId;
            public double DedicatedVramGb;
            public double SharedMemGb;
            public string Luid;
        }

        private sealed class RawVulkanGpu
        {
            public int VulkanIndex;
            public string Name;
            public uint VendorId;
            public uint DeviceId;
            public uint DeviceType; // 1 = IntegratedGPU, 2 = DiscreteGPU
            public string Luid;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public uint AdapterLuidLow;
            public int AdapterLuidHigh;
            public uint Flags;
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            int SetPrivateData();
            int SetPrivateDataInterface();
            int GetPrivateData();
            int GetParent();
            int EnumOutputs();
            int GetDesc();
            int CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
        }

        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            int SetPrivateData();
            int SetPrivateDataInterface();
            int GetPrivateData();
            int GetParent();
            int EnumAdapters();
            int MakeWindowAssociation();
            int GetWindowAssociation();
            int CreateSwapChain();
            int CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint Adapter, out IDXGIAdapter1 ppAdapter);
        }

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 ppFactory);

        [StructLayout(LayoutKind.Sequential)]
        private struct VkApplicationInfo
        {
            public uint sType;
            public IntPtr pNext;
            public IntPtr pApplicationName;
            public uint applicationVersion;
            public IntPtr pEngineName;
            public uint engineVersion;
            public uint apiVersion;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VkInstanceCreateInfo
        {
            public uint sType;
            public IntPtr pNext;
            public uint flags;
            public IntPtr pApplicationInfo;
            public uint enabledLayerCount;
            public IntPtr ppEnabledLayerNames;
            public uint enabledExtensionCount;
            public IntPtr ppEnabledExtensionNames;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VkPhysicalDeviceIDProperties
        {
            public uint sType;
            public IntPtr pNext;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] deviceUUID;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] driverUUID;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] deviceLUID;
            public uint deviceNodeMask;
            public uint deviceLUIDValid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VkPhysicalDeviceProperties
        {
            public uint apiVersion;
            public uint driverVersion;
            public uint vendorID;
            public uint deviceID;
            public uint deviceType;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string deviceName;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] pipelineCacheUUID;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 504)] public byte[] limits;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 20)] public byte[] sparseProperties;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct VkPhysicalDeviceProperties2
        {
            public uint sType;
            public IntPtr pNext;
            public VkPhysicalDeviceProperties properties;
        }

        [DllImport("vulkan-1.dll")]
        private static extern int vkCreateInstance(ref VkInstanceCreateInfo pCreateInfo, IntPtr pAllocator, out IntPtr pInstance);

        [DllImport("vulkan-1.dll")]
        private static extern void vkDestroyInstance(IntPtr instance, IntPtr pAllocator);

        [DllImport("vulkan-1.dll")]
        private static extern int vkEnumeratePhysicalDevices(IntPtr instance, ref uint pPhysicalDeviceCount, IntPtr[] pPhysicalDevices);

        [DllImport("vulkan-1.dll")]
        private static extern void vkGetPhysicalDeviceProperties2(IntPtr physicalDevice, ref VkPhysicalDeviceProperties2 pProperties);

        private static List<RawDxgiGpu> EnumerateDxgiGpus()
        {
            var list = new List<RawDxgiGpu>();
            try
            {
                Guid iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                IDXGIFactory1 factory;
                if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == null)
                    return list;

                try
                {
                    for (uint i = 0; ; i++)
                    {
                        IDXGIAdapter1 adapter;
                        if (factory.EnumAdapters1(i, out adapter) != 0 || adapter == null)
                            break;
                        try
                        {
                            DXGI_ADAPTER_DESC1 desc;
                            if (adapter.GetDesc1(out desc) == 0)
                            {
                                bool isSoftware = (desc.Flags & 0x2u) != 0;
                                string name = (desc.Description ?? "").Trim();
                                if (!isSoftware && !string.IsNullOrEmpty(name) && !IsVirtualGpu(name))
                                {
                                    list.Add(new RawDxgiGpu
                                    {
                                        DxgiIndex = (int)i,
                                        Name = name,
                                        VendorId = desc.VendorId,
                                        DeviceId = desc.DeviceId,
                                        DedicatedVramGb = Math.Round(desc.DedicatedVideoMemory.ToUInt64() / 1073741824.0, 2),
                                        SharedMemGb = Math.Round(desc.SharedSystemMemory.ToUInt64() / 1073741824.0, 2),
                                        Luid = string.Format("{0:X8}_{1:X8}", (uint)desc.AdapterLuidHigh, desc.AdapterLuidLow)
                                    });
                                }
                            }
                        }
                        finally
                        {
                            Marshal.ReleaseComObject(adapter);
                        }
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(factory);
                }
            }
            catch { }
            return list;
        }

        private static List<RawVulkanGpu> EnumerateVulkanGpus()
        {
            var list = new List<RawVulkanGpu>();
            try
            {
                var appInfo = new VkApplicationInfo { sType = 0, apiVersion = (1u << 22) | (1u << 12) };
                IntPtr appPtr = Marshal.AllocHGlobal(Marshal.SizeOf(appInfo));
                IntPtr inst = IntPtr.Zero;
                try
                {
                    Marshal.StructureToPtr(appInfo, appPtr, false);
                    var createInfo = new VkInstanceCreateInfo { sType = 1, pApplicationInfo = appPtr };
                    if (vkCreateInstance(ref createInfo, IntPtr.Zero, out inst) != 0 || inst == IntPtr.Zero)
                        return list;
                }
                finally
                {
                    Marshal.FreeHGlobal(appPtr);
                }

                try
                {
                    uint count = 0;
                    vkEnumeratePhysicalDevices(inst, ref count, null);
                    if (count == 0) return list;
                    var devs = new IntPtr[count];
                    if (vkEnumeratePhysicalDevices(inst, ref count, devs) != 0) return list;

                    for (uint i = 0; i < count; i++)
                    {
                        var idProps = new VkPhysicalDeviceIDProperties
                        {
                            sType = 1000071004,
                            deviceUUID = new byte[16],
                            driverUUID = new byte[16],
                            deviceLUID = new byte[8]
                        };
                        IntPtr idPtr = Marshal.AllocHGlobal(Marshal.SizeOf(idProps));
                        try
                        {
                            Marshal.StructureToPtr(idProps, idPtr, false);
                            var props2 = new VkPhysicalDeviceProperties2 { sType = 1000059001, pNext = idPtr };
                            vkGetPhysicalDeviceProperties2(devs[i], ref props2);
                            idProps = (VkPhysicalDeviceIDProperties)Marshal.PtrToStructure(idPtr, typeof(VkPhysicalDeviceIDProperties));

                            if (props2.properties.deviceType == 4) continue; // CPU/software
                            string luid = "";
                            if (idProps.deviceLUIDValid != 0 && idProps.deviceLUID != null && idProps.deviceLUID.Length == 8)
                            {
                                uint luidLow = BitConverter.ToUInt32(idProps.deviceLUID, 0);
                                uint luidHigh = BitConverter.ToUInt32(idProps.deviceLUID, 4);
                                luid = string.Format("{0:X8}_{1:X8}", luidHigh, luidLow);
                            }

                            list.Add(new RawVulkanGpu
                            {
                                VulkanIndex = (int)i,
                                Name = (props2.properties.deviceName ?? "").Trim(),
                                VendorId = props2.properties.vendorID,
                                DeviceId = props2.properties.deviceID,
                                DeviceType = props2.properties.deviceType,
                                Luid = luid
                            });
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(idPtr);
                        }
                    }
                }
                finally
                {
                    if (inst != IntPtr.Zero)
                        vkDestroyInstance(inst, IntPtr.Zero);
                }
            }
            catch { }
            return list;
        }

        private static GpuVendor VendorFromId(uint vendorId, string name)
        {
            if (vendorId == 0x10DE) return GpuVendor.Nvidia;
            if (vendorId == 0x8086) return GpuVendor.Intel;
            if (vendorId == 0x1002) return GpuVendor.Amd;
            return IdentifyVendor(name ?? "", "");
        }

        private static void DetectGpus(HardwareProfile profile)
        {
            var gpus = new List<GpuInfo>();
            var dxgiList = EnumerateDxgiGpus();
            var vkList = profile.HasVulkan ? EnumerateVulkanGpus() : new List<RawVulkanGpu>();
            var matchedVk = new HashSet<int>();

            foreach (var d in dxgiList)
            {
                RawVulkanGpu v = null;
                // Tier 1: LUID
                if (!string.IsNullOrEmpty(d.Luid))
                    v = vkList.FirstOrDefault(x => !matchedVk.Contains(x.VulkanIndex) && string.Equals(x.Luid, d.Luid, StringComparison.OrdinalIgnoreCase));
                // Tier 2: (VendorId, DeviceId)
                if (v == null)
                    v = vkList.FirstOrDefault(x => !matchedVk.Contains(x.VulkanIndex) && x.VendorId == d.VendorId && x.DeviceId == d.DeviceId);
                // Tier 3: VendorId + Normalized Name
                if (v == null)
                {
                    string dn = NormalizeGpuName(d.Name);
                    v = vkList.FirstOrDefault(x => !matchedVk.Contains(x.VulkanIndex) && x.VendorId == d.VendorId &&
                        (NormalizeGpuName(x.Name) == dn || NormalizeGpuName(x.Name).Contains(dn)));
                }

                GpuVendor vendor = VendorFromId(d.VendorId, d.Name);
                bool isDiscrete = IsDiscreteGpu(d.Name, vendor, d.DedicatedVramGb);
                int vkIndex = -1;
                if (v != null)
                {
                    matchedVk.Add(v.VulkanIndex);
                    vkIndex = v.VulkanIndex;
                    if (v.DeviceType == 2) isDiscrete = true;
                    else if (v.DeviceType == 1) isDiscrete = false;
                }

                gpus.Add(new GpuInfo
                {
                    Name = d.Name,
                    VendorName = vendor.ToString(),
                    Vendor = vendor,
                    VramGb = isDiscrete ? d.DedicatedVramGb : d.SharedMemGb,
                    DedicatedVramGb = d.DedicatedVramGb,
                    SharedMemGb = d.SharedMemGb,
                    IsDiscrete = isDiscrete,
                    DxgiIndex = d.DxgiIndex,
                    VulkanIndex = vkIndex,
                    VendorId = d.VendorId,
                    PciDeviceId = d.DeviceId,
                    Luid = d.Luid
                });
            }

            foreach (var v in vkList)
            {
                if (matchedVk.Contains(v.VulkanIndex)) continue;
                GpuVendor vendor = VendorFromId(v.VendorId, v.Name);
                bool isDiscrete = v.DeviceType == 2 || (v.DeviceType != 1 && IsDiscreteGpu(v.Name, vendor, 0));
                gpus.Add(new GpuInfo
                {
                    Name = v.Name,
                    VendorName = vendor.ToString(),
                    Vendor = vendor,
                    IsDiscrete = isDiscrete,
                    DxgiIndex = -1,
                    VulkanIndex = v.VulkanIndex,
                    VendorId = v.VendorId,
                    PciDeviceId = v.DeviceId,
                    Luid = v.Luid
                });
            }

            // Fallback to Registry / WMI if DXGI/Vulkan unavailable
            if (gpus.Count == 0)
            {
                DetectGpusFallbackRegistryWmi(gpus);
            }

            profile.Gpus = gpus
                .OrderByDescending(g => g.IsDiscrete ? 1 : 0)
                .ThenByDescending(g => g.DedicatedVramGb > 0 ? g.DedicatedVramGb : g.VramGb)
                .ToList();
        }

        private static void DetectGpusFallbackRegistryWmi(List<GpuInfo> gpus)
        {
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
        }

        private static GpuInfo BuildGpuInfo(string name, string vendorName, string driverVer, ulong vramBytes)
        {
            GpuVendor vendor = IdentifyVendor(name, vendorName);
            double vramGb = vramBytes > 0 ? Math.Round(vramBytes / (1024.0 * 1024.0 * 1024.0), 2) : 0;
            bool isDiscrete = IsDiscreteGpu(name, vendor, vramGb);
            uint vendorId = vendor == GpuVendor.Nvidia ? 0x10DEu : (vendor == GpuVendor.Intel ? 0x8086u : (vendor == GpuVendor.Amd ? 0x1002u : 0u));
            return new GpuInfo
            {
                Name = name,
                VendorName = vendorName,
                Vendor = vendor,
                VendorId = vendorId,
                VramGb = vramGb,
                DedicatedVramGb = isDiscrete ? vramGb : 0,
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
