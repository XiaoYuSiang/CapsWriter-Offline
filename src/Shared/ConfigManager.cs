using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace CapsWriterTW.Shared
{
    public sealed class AppSettingsSnapshot
    {
        public string ModelType { get; set; }
        public string OnnxProvider { get; set; }
        public bool LlmUseGpu { get; set; }
        public int Port { get; set; }
        public bool TraditionalConvert { get; set; }
        public string TraditionalLocale { get; set; }
        public bool PasteMode { get; set; }
        public bool SaveAudio { get; set; }

        // 運算裝置設定
        public string ComputeDeviceMode { get; set; }      // auto | cpu | igpu | dgpu
        public string ComputeDeviceName { get; set; }
        public uint ComputeDeviceVendorId { get; set; }
        public uint ComputeDevicePciId { get; set; }
        public string ComputeDeviceLuid { get; set; }
        public int ComputeCpuThreads { get; set; }

        public AppSettingsSnapshot()
        {
            ModelType = "qwen_asr";
            OnnxProvider = "DML";
            LlmUseGpu = true;
            Port = 16156;
            TraditionalConvert = true;
            TraditionalLocale = "zh-tw";
            PasteMode = true;
            SaveAudio = false;
            ComputeDeviceMode = "auto";
            ComputeDeviceName = "";
            ComputeDeviceVendorId = 0;
            ComputeDevicePciId = 0;
            ComputeDeviceLuid = "";
            ComputeCpuThreads = 0;
        }
    }

    public sealed class RuntimeDeviceSnapshot
    {
        public int Pid { get; set; }
        public int ParentPid { get; set; }
        public string ModelType { get; set; }
        public string RequestedMode { get; set; }
        public string EffectiveMode { get; set; }
        public string OnnxBackend { get; set; }
        public int OnnxDeviceId { get; set; }
        public string LlmBackend { get; set; }
        public int LlmVkIndex { get; set; }
        public string DeviceName { get; set; }
        public string DeviceKind { get; set; }
        public string ShortDeviceLabel { get; set; }
        public int CpuThreads { get; set; }
        public bool FallbackOccurred { get; set; }
        public string FallbackReason { get; set; }
    }

    public static class ConfigManager
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static AppSettingsSnapshot ReadSettings(string installDir)
        {
            var snap = new AppSettingsSnapshot();
            string serverCfg = Path.Combine(installDir, "config_server.py");
            string clientCfg = Path.Combine(installDir, "config_client.py");

            if (File.Exists(serverCfg))
            {
                string s = File.ReadAllText(serverCfg, Utf8NoBom);
                string serverBlock = ExtractClassBlock(s, "ServerConfig");
                snap.ModelType = ReadQuoted(serverBlock, @"model_type\s*=\s*'([^']+)'", "qwen_asr");
                snap.Port = ReadInt(serverBlock, @"port\s*=\s*'?(\d+)'?", 16156);

                string sectionPattern = GetServerSectionClass(snap.ModelType);
                string sectionText = ExtractClassBlock(s, sectionPattern);
                snap.OnnxProvider = ReadQuoted(sectionText, @"onnx_provider\s*=\s*'([^']+)'", "CPU");
                snap.LlmUseGpu = ReadBool(sectionText, @"llm_use_gpu\s*=\s*(True|False)", false);

                bool hasMode = Regex.IsMatch(serverBlock, @"\bcompute_device_mode\s*=");
                if (hasMode)
                {
                    snap.ComputeDeviceMode = ReadQuoted(serverBlock, @"compute_device_mode\s*=\s*'([^']*)'", "auto");
                    snap.ComputeDeviceName = ReadQuoted(serverBlock, @"compute_device_name\s*=\s*'([^']*)'", "");
                    snap.ComputeDeviceVendorId = ReadUint(serverBlock, @"compute_device_vendor_id\s*=\s*(0x[0-9a-fA-F]+|\d+)", 0);
                    snap.ComputeDevicePciId = ReadUint(serverBlock, @"compute_device_pci_id\s*=\s*(0x[0-9a-fA-F]+|\d+)", 0);
                    snap.ComputeDeviceLuid = ReadQuoted(serverBlock, @"compute_device_luid\s*=\s*'([^']*)'", "");
                    snap.ComputeCpuThreads = ReadInt(serverBlock, @"compute_cpu_threads\s*=\s*(\d+)", 0);
                }
                else
                {
                    snap.ComputeDeviceMode = (string.Equals(snap.OnnxProvider, "CPU", StringComparison.OrdinalIgnoreCase) && !snap.LlmUseGpu)
                        ? "cpu"
                        : "auto";
                }
            }

            if (File.Exists(clientCfg))
            {
                string c = File.ReadAllText(clientCfg, Utf8NoBom);
                snap.TraditionalConvert = ReadBool(c, @"traditional_convert\s*=\s*(True|False)", true);
                snap.TraditionalLocale = ReadQuoted(c, @"traditional_locale\s*=\s*'([^']+)'", "zh-tw");
                snap.PasteMode = ReadBool(c, @"\bpaste\s*=\s*(True|False)", true);
                snap.SaveAudio = ReadBool(c, @"save_audio\s*=\s*(True|False)", false);
            }

            return snap;
        }

        public static RuntimeDeviceSnapshot ReadRuntimeDeviceStatus(string installDir)
        {
            string path = Path.Combine(installDir, "logs", "runtime_device.json");
            if (!File.Exists(path)) return null;

            try
            {
                string json = File.ReadAllText(path, Encoding.UTF8);
                int pid = ReadJsonInt(json, "pid", 0);
                int parentPid = ReadJsonInt(json, "parent_pid", 0);

                if (pid > 0 && !IsProcessAlive(pid) && (parentPid <= 0 || !IsProcessAlive(parentPid)))
                    return null;

                return new RuntimeDeviceSnapshot
                {
                    Pid = pid,
                    ParentPid = parentPid,
                    ModelType = ReadJsonString(json, "model_type", ""),
                    RequestedMode = ReadJsonString(json, "requested_mode", ""),
                    EffectiveMode = ReadJsonString(json, "effective_mode", ""),
                    OnnxBackend = ReadJsonString(json, "onnx_backend", ""),
                    OnnxDeviceId = ReadJsonInt(json, "onnx_device_id", -1),
                    LlmBackend = ReadJsonString(json, "llm_backend", ""),
                    LlmVkIndex = ReadJsonInt(json, "llm_vk_index", -1),
                    DeviceName = ReadJsonString(json, "device_name", ""),
                    DeviceKind = ReadJsonString(json, "device_kind", ""),
                    ShortDeviceLabel = ReadJsonString(json, "short_device_label", ""),
                    CpuThreads = ReadJsonInt(json, "cpu_threads", 0),
                    FallbackOccurred = ReadJsonBool(json, "fallback_occurred", false),
                    FallbackReason = ReadJsonString(json, "fallback_reason", "")
                };
            }
            catch
            {
                return null;
            }
        }

        private static bool IsProcessAlive(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                    return !p.HasExited;
            }
            catch
            {
                return false;
            }
        }

        public static void ApplyInstallConfig(
            string installDir,
            RecommendationResult rec,
            int port,
            bool traditionalConvert,
            string traditionalLocale,
            bool pasteMode,
            bool saveAudio,
            bool disableTrayInWorkers)
        {
            string serverCfg = Path.Combine(installDir, "config_server.py");
            string clientCfg = Path.Combine(installDir, "config_client.py");

            if (File.Exists(serverCfg))
            {
                string s = File.ReadAllText(serverCfg, Utf8NoBom);
                s = ReplaceInClass(s, "ServerConfig", @"addr\s*=\s*'[^']*'", "addr = '127.0.0.1'");
                s = ReplaceInClass(s, "ServerConfig", @"port\s*=\s*'?(\d+)'?", string.Format("port = '{0}'", port));
                s = ReplaceInClass(s, "ServerConfig", @"model_type\s*=\s*'[^']*'", string.Format("model_type = '{0}'", rec.Model.ConfigModelType));
                s = ReplaceInClass(s, "ServerConfig", @"enable_tray\s*=\s*(True|False)", disableTrayInWorkers ? "enable_tray = False" : "enable_tray = True");
                s = ReplaceInClass(s, "ServerConfig", @"gpu_boost_enabled\s*=\s*(True|False)", "gpu_boost_enabled = False");

                string modeStr = ModelCatalog.ToConfigModeString(rec.DeviceMode);
                string devName = EscapePySingleQuote(rec.TargetGpu != null ? rec.TargetGpu.Name : "");
                uint vendorId = rec.TargetGpu != null ? rec.TargetGpu.VendorId : 0u;
                uint pciId = rec.TargetGpu != null ? rec.TargetGpu.PciDeviceId : 0u;
                string luid = EscapePySingleQuote(rec.TargetGpu != null ? (rec.TargetGpu.Luid ?? "") : "");

                s = UpsertServerComputeSettings(s, modeStr, devName, vendorId, pciId, luid, rec.CpuThreads);

                string targetClass = GetServerSectionClass(rec.Model.ConfigModelType);
                s = ReplaceInClass(s, targetClass, @"onnx_provider\s*=\s*'[^']*'", string.Format("onnx_provider = '{0}'", rec.OnnxProvider));
                if (targetClass == "Qwen3ASRGGUFArgs" || targetClass == "FunASRNanoGGUFArgs")
                {
                    s = ReplaceInClass(s, targetClass, @"llm_use_gpu\s*=\s*(True|False)", rec.LlmUseGpu ? "llm_use_gpu = True" : "llm_use_gpu = False");
                    if (targetClass == "FunASRNanoGGUFArgs")
                        s = ReplaceInClass(s, targetClass, @"vulkan_force_fp32\s*=\s*(True|False)", rec.DisableVkF16 ? "vulkan_force_fp32 = True" : "vulkan_force_fp32 = False");
                }

                File.WriteAllText(serverCfg, s, Utf8NoBom);
            }

            if (File.Exists(clientCfg))
            {
                string c = File.ReadAllText(clientCfg, Utf8NoBom);
                c = ReplaceInClass(c, "ClientConfig", @"addr\s*=\s*'[^']*'", "addr = '127.0.0.1'");
                c = ReplaceInClass(c, "ClientConfig", @"port\s*=\s*'?(\d+)'?", string.Format("port = '{0}'", port));
                c = ReplaceInClass(c, "ClientConfig", @"\bpaste\s*=\s*(True|False)", pasteMode ? "paste        = True" : "paste        = False");
                c = ReplaceInClass(c, "ClientConfig", @"restore_clip\s*=\s*(True|False)", "restore_clip = True");
                c = ReplaceInClass(c, "ClientConfig", @"save_audio\s*=\s*(True|False)", saveAudio ? "save_audio = True" : "save_audio = False");
                c = ReplaceInClass(c, "ClientConfig", @"traditional_convert\s*=\s*(True|False)", traditionalConvert ? "traditional_convert = True" : "traditional_convert = False");
                c = ReplaceInClass(c, "ClientConfig", @"traditional_locale\s*=\s*'[^']*'", string.Format("traditional_locale = '{0}'", traditionalLocale));
                c = ReplaceInClass(c, "ClientConfig", @"llm_enabled\s*=\s*(True|False)", "llm_enabled = False");
                c = ReplaceInClass(c, "ClientConfig", @"enable_tray\s*=\s*(True|False)", disableTrayInWorkers ? "enable_tray = False" : "enable_tray = True");

                File.WriteAllText(clientCfg, c, Utf8NoBom);
            }
        }

        public static void UpdateRuntimePreferences(
            string installDir,
            string modelType,
            string onnxProvider,
            bool llmUseGpu,
            bool traditionalConvert,
            string traditionalLocale,
            bool pasteMode,
            bool saveAudio,
            string computeDeviceMode = null,
            string computeDeviceName = null,
            uint computeDeviceVendorId = 0,
            uint computeDevicePciId = 0,
            string computeDeviceLuid = null,
            int computeCpuThreads = -1,
            bool? vulkanForceFp32 = null)
        {
            string serverCfg = Path.Combine(installDir, "config_server.py");
            string clientCfg = Path.Combine(installDir, "config_client.py");

            if (File.Exists(serverCfg))
            {
                string s = File.ReadAllText(serverCfg, Utf8NoBom);
                if (!string.IsNullOrEmpty(modelType))
                {
                    s = ReplaceInClass(s, "ServerConfig", @"model_type\s*=\s*'[^']*'", string.Format("model_type = '{0}'", modelType));
                    string targetClass = GetServerSectionClass(modelType);
                    s = ReplaceInClass(s, targetClass, @"onnx_provider\s*=\s*'[^']*'", string.Format("onnx_provider = '{0}'", onnxProvider));
                    if (targetClass == "Qwen3ASRGGUFArgs" || targetClass == "FunASRNanoGGUFArgs")
                    {
                        s = ReplaceInClass(s, targetClass, @"llm_use_gpu\s*=\s*(True|False)", llmUseGpu ? "llm_use_gpu = True" : "llm_use_gpu = False");
                        if (targetClass == "FunASRNanoGGUFArgs" && vulkanForceFp32.HasValue)
                            s = ReplaceInClass(s, targetClass, @"vulkan_force_fp32\s*=\s*(True|False)", vulkanForceFp32.Value ? "vulkan_force_fp32 = True" : "vulkan_force_fp32 = False");
                    }
                }

                if (!string.IsNullOrEmpty(computeDeviceMode))
                {
                    s = UpsertServerComputeSettings(
                        s,
                        computeDeviceMode,
                        EscapePySingleQuote(computeDeviceName ?? ""),
                        computeDeviceVendorId,
                        computeDevicePciId,
                        EscapePySingleQuote(computeDeviceLuid ?? ""),
                        computeCpuThreads >= 0 ? computeCpuThreads : 0);
                }

                File.WriteAllText(serverCfg, s, Utf8NoBom);
            }

            if (File.Exists(clientCfg))
            {
                string c = File.ReadAllText(clientCfg, Utf8NoBom);
                c = ReplaceInClass(c, "ClientConfig", @"\bpaste\s*=\s*(True|False)", pasteMode ? "paste        = True" : "paste        = False");
                c = ReplaceInClass(c, "ClientConfig", @"save_audio\s*=\s*(True|False)", saveAudio ? "save_audio = True" : "save_audio = False");
                c = ReplaceInClass(c, "ClientConfig", @"traditional_convert\s*=\s*(True|False)", traditionalConvert ? "traditional_convert = True" : "traditional_convert = False");
                c = ReplaceInClass(c, "ClientConfig", @"traditional_locale\s*=\s*'[^']*'", string.Format("traditional_locale = '{0}'", traditionalLocale));
                File.WriteAllText(clientCfg, c, Utf8NoBom);
            }
        }

        private static string UpsertServerComputeSettings(
            string serverText,
            string mode,
            string deviceName,
            uint vendorId,
            uint pciId,
            string luid,
            int cpuThreads)
        {
            serverText = UpsertInClass(serverText, "ServerConfig", @"compute_device_mode\s*=\s*'[^']*'", string.Format("compute_device_mode = '{0}'", mode));
            serverText = UpsertInClass(serverText, "ServerConfig", @"compute_device_name\s*=\s*'[^']*'", string.Format("compute_device_name = '{0}'", deviceName));
            serverText = UpsertInClass(serverText, "ServerConfig", @"compute_device_vendor_id\s*=\s*(?:0x[0-9a-fA-F]+|\d+)", string.Format("compute_device_vendor_id = 0x{0:X4}", vendorId));
            serverText = UpsertInClass(serverText, "ServerConfig", @"compute_device_pci_id\s*=\s*(?:0x[0-9a-fA-F]+|\d+)", string.Format("compute_device_pci_id = 0x{0:X4}", pciId));
            serverText = UpsertInClass(serverText, "ServerConfig", @"compute_device_luid\s*=\s*'[^']*'", string.Format("compute_device_luid = '{0}'", luid));
            serverText = UpsertInClass(serverText, "ServerConfig", @"compute_cpu_threads\s*=\s*\d+", string.Format("compute_cpu_threads = {0}", Math.Max(0, cpuThreads)));
            return serverText;
        }

        private static string EscapePySingleQuote(string val)
        {
            return (val ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
        }

        private static string GetServerSectionClass(string modelType)
        {
            switch ((modelType ?? "").ToLowerInvariant())
            {
                case "fun_asr_nano": return "FunASRNanoGGUFArgs";
                case "sensevoice": return "SenseVoiceArgs";
                case "paraformer": return "ParaformerArgs";
                default: return "Qwen3ASRGGUFArgs";
            }
        }

        private static string ExtractClassBlock(string text, string className)
        {
            var m = Regex.Match(text, @"class\s+" + Regex.Escape(className) + @"\b[\s\S]*?(?=\r?\nclass\s|\z)");
            return m.Success ? m.Value : "";
        }

        private static string ReplaceInClass(string text, string className, string pattern, string replacement)
        {
            var m = Regex.Match(text, @"class\s+" + Regex.Escape(className) + @"\b[\s\S]*?(?=\r?\nclass\s|\z)");
            if (!m.Success) return text;
            string updatedBlock = Regex.Replace(m.Value, pattern, replacement);
            return text.Substring(0, m.Index) + updatedBlock + text.Substring(m.Index + m.Length);
        }

        private static string UpsertInClass(string text, string className, string pattern, string replacement)
        {
            var m = Regex.Match(text, @"class\s+" + Regex.Escape(className) + @"\b[\s\S]*?(?=\r?\nclass\s|\z)");
            if (!m.Success) return text;
            string block = m.Value;
            string updatedBlock;
            if (Regex.IsMatch(block, pattern))
            {
                updatedBlock = Regex.Replace(block, pattern, replacement);
            }
            else
            {
                string trimmed = block.TrimEnd('\r', '\n');
                string trailing = block.Substring(trimmed.Length);
                string nl = text.Contains("\r\n") ? "\r\n" : "\n";
                updatedBlock = trimmed + nl + "    " + replacement + (string.IsNullOrEmpty(trailing) ? nl : trailing);
            }
            return text.Substring(0, m.Index) + updatedBlock + text.Substring(m.Index + m.Length);
        }

        private static string ReadQuoted(string text, string pattern, string fallback)
        {
            var m = Regex.Match(text, pattern);
            return m.Success ? m.Groups[1].Value : fallback;
        }

        private static int ReadInt(string text, string pattern, int fallback)
        {
            var m = Regex.Match(text, pattern);
            int val;
            return m.Success && int.TryParse(m.Groups[1].Value, out val) ? val : fallback;
        }

        private static uint ReadUint(string text, string pattern, uint fallback)
        {
            var m = Regex.Match(text, pattern);
            if (!m.Success) return fallback;
            string raw = m.Groups[1].Value.Trim();
            try
            {
                if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    return Convert.ToUInt32(raw.Substring(2), 16);
                uint v;
                return uint.TryParse(raw, out v) ? v : fallback;
            }
            catch
            {
                return fallback;
            }
        }

        private static bool ReadBool(string text, string pattern, bool fallback)
        {
            var m = Regex.Match(text, pattern);
            return m.Success ? string.Equals(m.Groups[1].Value, "True", StringComparison.OrdinalIgnoreCase) : fallback;
        }

        private static string ReadJsonString(string json, string key, string fallback)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:\\\\.|[^\"\\\\])*)\"");
            if (!m.Success) return fallback;
            return Regex.Unescape(m.Groups[1].Value);
        }

        private static int ReadJsonInt(string json, string key, int fallback)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(-?\\d+)");
            int v;
            return m.Success && int.TryParse(m.Groups[1].Value, out v) ? v : fallback;
        }

        private static bool ReadJsonBool(string json, string key, bool fallback)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(key) + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            return m.Success ? string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase) : fallback;
        }
    }
}
