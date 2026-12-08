using System;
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

        public AppSettingsSnapshot()
        {
            ModelType = "qwen_asr";
            OnnxProvider = "DML";
            LlmUseGpu = true;
            Port = 16016;
            TraditionalConvert = true;
            TraditionalLocale = "zh-tw";
            PasteMode = true;
            SaveAudio = false;
        }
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
                snap.ModelType = ReadQuoted(s, @"model_type\s*=\s*'([^']+)'", "qwen_asr");
                snap.Port = ReadInt(s, @"port\s*=\s*'?(\d+)'?", 16016);

                string sectionPattern = GetServerSectionClass(snap.ModelType);
                string sectionText = ExtractClassBlock(s, sectionPattern);
                snap.OnnxProvider = ReadQuoted(sectionText, @"onnx_provider\s*=\s*'([^']+)'", "CPU");
                snap.LlmUseGpu = ReadBool(sectionText, @"llm_use_gpu\s*=\s*(True|False)", false);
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

                if (rec.DisableVkCoopmat)
                    s = Regex.Replace(s, @"#\s*(os\.environ\[""GGML_VK_DISABLE_COOPMAT""\]\s*=\s*""1"")", "$1");
                if (rec.DisableVkF16)
                    s = Regex.Replace(s, @"#\s*(os\.environ\[""GGML_VK_DISABLE_F16""\]\s*=\s*""1"")", "$1");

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
            bool saveAudio)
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
                        s = ReplaceInClass(s, targetClass, @"llm_use_gpu\s*=\s*(True|False)", llmUseGpu ? "llm_use_gpu = True" : "llm_use_gpu = False");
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

        private static bool ReadBool(string text, string pattern, bool fallback)
        {
            var m = Regex.Match(text, pattern);
            return m.Success ? string.Equals(m.Groups[1].Value, "True", StringComparison.OrdinalIgnoreCase) : fallback;
        }
    }
}
