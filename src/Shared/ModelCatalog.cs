using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace CapsWriterTW.Shared
{
    public enum ComputeDeviceMode
    {
        Auto,
        Cpu,
        IGpu,
        DGpu
    }

    public sealed class ModelDefinition
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string ConfigModelType { get; set; }
        public string DownloadUrl { get; set; }
        public string ArchiveFileName { get; set; }
        public long ApproxSizeBytes { get; set; }
        public string TargetSubDir { get; set; }
        public string[] RequiredFiles { get; set; }
        public string Description { get; set; }

        public string SizeDisplay
        {
            get
            {
                double mb = ApproxSizeBytes / (1024.0 * 1024.0);
                return mb >= 1024 ? string.Format("{0:0.2} GB", mb / 1024.0) : string.Format("{0:0} MB", mb);
            }
        }

        public bool IsInstalled(string installDir)
        {
            if (string.IsNullOrEmpty(installDir)) return false;
            string dir = Path.Combine(installDir, TargetSubDir);
            return RequiredFiles.All(f => File.Exists(Path.Combine(dir, f)));
        }
    }

    public sealed class RecommendationResult
    {
        public ModelDefinition Model { get; set; }
        public string OnnxProvider { get; set; }
        public bool LlmUseGpu { get; set; }
        public bool DisableVkCoopmat { get; set; }
        public bool DisableVkF16 { get; set; }
        public ComputeDeviceMode DeviceMode { get; set; }
        public GpuInfo TargetGpu { get; set; }
        public int CpuThreads { get; set; }
        public string SummaryBadge { get; set; }
        public string Reason { get; set; }
    }

    public static class ModelCatalog
    {
        public const string AppArchiveUrl = "https://github.com/HaujetZhao/CapsWriter-Offline/releases/download/v2.6/CapsWriter-Offline-20260914.zip";
        public const string AppArchiveFileName = "CapsWriter-Offline-20260914.zip";
        public const long AppArchiveApproxBytes = 110550000L;

        public static readonly ModelDefinition[] Models =
        {
            new ModelDefinition
            {
                Id = "qwen3_q5",
                DisplayName = "Qwen3-ASR-1.7B（q5_k 高精度版）",
                ConfigModelType = "qwen_asr",
                DownloadUrl = "https://github.com/HaujetZhao/CapsWriter-Offline/releases/download/models/Qwen3-ASR-1.7B-q5_k.zip",
                ArchiveFileName = "Qwen3-ASR-1.7B-q5_k.zip",
                ApproxSizeBytes = 1951560000L,
                TargetSubDir = @"models\Qwen3-ASR\Qwen3-ASR-1.7B",
                RequiredFiles = new[] { "qwen3_asr_encoder_frontend.onnx", "qwen3_asr_encoder_backend.onnx", "qwen3_asr_llm.gguf" },
                Description = "準確率最高，中英混雜與口語表現極佳，適合 4GB+ 獨立顯示卡。"
            },
            new ModelDefinition
            {
                Id = "qwen3_q4",
                DisplayName = "Qwen3-ASR-1.7B（q4_k 輕量高精度版）",
                ConfigModelType = "qwen_asr",
                DownloadUrl = "https://github.com/HaujetZhao/CapsWriter-Offline/releases/download/models/Qwen3-ASR-1.7B-q4_k.zip",
                ArchiveFileName = "Qwen3-ASR-1.7B-q4_k.zip",
                ApproxSizeBytes = 1410580000L,
                TargetSubDir = @"models\Qwen3-ASR\Qwen3-ASR-1.7B",
                RequiredFiles = new[] { "qwen3_asr_encoder_frontend.onnx", "qwen3_asr_encoder_backend.onnx", "qwen3_asr_llm.gguf" },
                Description = "顯存佔用更低，適合 AI PC 與 16GB RAM 以上的高階整合顯卡機種。"
            },
            new ModelDefinition
            {
                Id = "fun_asr_nano",
                DisplayName = "Fun-ASR-Nano（均衡輕量版）",
                ConfigModelType = "fun_asr_nano",
                DownloadUrl = "https://github.com/HaujetZhao/CapsWriter-Offline/releases/download/models/Fun-ASR-Nano-GGUF.zip",
                ArchiveFileName = "Fun-ASR-Nano-GGUF.zip",
                ApproxSizeBytes = 834220000L,
                TargetSubDir = @"models\Fun-ASR-Nano\Fun-ASR-Nano-GGUF",
                RequiredFiles = new[] { "Fun-ASR-Nano-Encoder-Adaptor.fp16.onnx", "Fun-ASR-Nano-CTC.fp16.onnx", "Fun-ASR-Nano-Decoder.q5_k.gguf", "tokens.txt" },
                Description = "體積與速度均衡，適合一般輕薄筆電內顯與文書機。"
            },
            new ModelDefinition
            {
                Id = "sensevoice",
                DisplayName = "SenseVoice-Small（極速多語版）",
                ConfigModelType = "sensevoice",
                DownloadUrl = "https://github.com/HaujetZhao/CapsWriter-Offline/releases/download/models/Sensevoice-Small-ONNX.zip",
                ArchiveFileName = "Sensevoice-Small-ONNX.zip",
                ApproxSizeBytes = 433790000L,
                TargetSubDir = @"models\SenseVoice-Small\Sensevoice-Small-ONNX",
                RequiredFiles = new[] { "SenseVoice-Encoder.fp16.onnx", "SenseVoice-CTC.fp16.onnx", "tokenizer.bpe.model" },
                Description = "體積最小、純 CPU 也非常流暢，額外支援粵語／日語／韓語。"
            }
        };

        public static ModelDefinition GetById(string id)
        {
            return Models.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Models[0];
        }

        public static string ToConfigModeString(ComputeDeviceMode mode)
        {
            switch (mode)
            {
                case ComputeDeviceMode.Cpu: return "cpu";
                case ComputeDeviceMode.IGpu: return "igpu";
                case ComputeDeviceMode.DGpu: return "dgpu";
                default: return "auto";
            }
        }

        public static ComputeDeviceMode ParseConfigMode(string mode)
        {
            switch ((mode ?? "").Trim().ToLowerInvariant())
            {
                case "cpu": return ComputeDeviceMode.Cpu;
                case "igpu": return ComputeDeviceMode.IGpu;
                case "dgpu": return ComputeDeviceMode.DGpu;
                default: return ComputeDeviceMode.Auto;
            }
        }

        public static RecommendationResult Recommend(HardwareProfile hw)
        {
            var best = hw.BestGpu;

            if (best != null && best.IsDiscrete && (best.DedicatedVramGb >= 3.5 || best.VramGb >= 3.5))
            {
                bool isNvidia = best.Vendor == GpuVendor.Nvidia;
                string onnx = isNvidia ? "DML" : "CPU";
                string badge = string.Format("{0} (dGPU)", best.ShortName);
                double vram = best.DedicatedVramGb > 0 ? best.DedicatedVramGb : best.VramGb;
                return new RecommendationResult
                {
                    Model = GetById("qwen3_q5"),
                    OnnxProvider = onnx,
                    LlmUseGpu = hw.HasVulkan,
                    DeviceMode = ComputeDeviceMode.Auto,
                    TargetGpu = best,
                    CpuThreads = 0,
                    SummaryBadge = badge,
                    Reason = string.Format("偵測到獨立顯示卡 {0}（{1:0.#} GB VRAM），推薦使用最高準確率的 Qwen3-ASR-1.7B (q5_k) 與 {2}。", best.Name, vram, badge)
                };
            }

            if (hw.HasNpu && hw.TotalRamGb >= 15.0 && best != null)
            {
                bool isIntel = best.Vendor == GpuVendor.Intel;
                bool isAmd = best.Vendor == GpuVendor.Amd;
                return new RecommendationResult
                {
                    Model = GetById("qwen3_q4"),
                    OnnxProvider = isIntel ? "DML" : "CPU",
                    LlmUseGpu = hw.HasVulkan,
                    DisableVkCoopmat = isAmd,
                    DisableVkF16 = isIntel,
                    DeviceMode = ComputeDeviceMode.Auto,
                    TargetGpu = best,
                    CpuThreads = 0,
                    SummaryBadge = string.Format("{0} (iGPU)", best.ShortName),
                    Reason = string.Format("偵測到 AI PC NPU（{0}）與 {1:0.#} GB 記憶體；推薦兼顧準確率與速度的 Qwen3-ASR-1.7B (q4_k)。", hw.Npus[0].Name, hw.TotalRamGb)
                };
            }

            if (best != null && hw.HasVulkan && hw.TotalRamGb >= 7.5)
            {
                bool isIntel = best.Vendor == GpuVendor.Intel;
                bool isAmd = best.Vendor == GpuVendor.Amd;
                return new RecommendationResult
                {
                    Model = GetById("fun_asr_nano"),
                    OnnxProvider = "DML",
                    LlmUseGpu = true,
                    DisableVkCoopmat = isAmd,
                    DisableVkF16 = isIntel,
                    DeviceMode = ComputeDeviceMode.Auto,
                    TargetGpu = best,
                    CpuThreads = 0,
                    SummaryBadge = string.Format("{0} (iGPU)", best.ShortName),
                    Reason = string.Format("偵測到整合式顯示卡（{0}）與 {1:0.#} GB 記憶體，推薦均衡流暢的 Fun-ASR-Nano。", best.Name, hw.TotalRamGb)
                };
            }

            return new RecommendationResult
            {
                Model = GetById("sensevoice"),
                OnnxProvider = "CPU",
                LlmUseGpu = false,
                DeviceMode = ComputeDeviceMode.Auto,
                TargetGpu = null,
                CpuThreads = 0,
                SummaryBadge = "CPU",
                Reason = "未偵測到足夠顯存的獨立顯示卡或記憶體較精簡，推薦純 CPU 也極度流暢的 SenseVoice-Small 模型。"
            };
        }

        public static RecommendationResult ApplyOverride(
            HardwareProfile hw,
            string modelId,
            ComputeDeviceMode deviceMode,
            GpuInfo targetGpu = null,
            int cpuThreads = 0)
        {
            var rec = Recommend(hw);
            if (!string.IsNullOrEmpty(modelId))
                rec.Model = GetById(modelId);

            rec.DeviceMode = deviceMode;
            rec.CpuThreads = cpuThreads;

            if (deviceMode == ComputeDeviceMode.Cpu)
            {
                rec.TargetGpu = null;
                rec.OnnxProvider = "CPU";
                rec.LlmUseGpu = false;
                rec.DisableVkCoopmat = false;
                rec.DisableVkF16 = false;
                rec.SummaryBadge = "CPU（0 MB 顯存）";
            }
            else if (deviceMode == ComputeDeviceMode.IGpu)
            {
                var igpu = targetGpu ?? hw.IntegratedGpus.FirstOrDefault();
                rec.TargetGpu = igpu;
                if (igpu != null)
                {
                    rec.OnnxProvider = igpu.DxgiIndex >= 0 ? "DML" : "CPU";
                    rec.LlmUseGpu = hw.HasVulkan && igpu.VulkanIndex >= 0;
                    rec.DisableVkF16 = igpu.Vendor == GpuVendor.Intel;
                    rec.DisableVkCoopmat = igpu.Vendor == GpuVendor.Amd;
                    rec.SummaryBadge = string.Format("{0} (iGPU)", igpu.ShortName);
                }
                else
                {
                    rec.OnnxProvider = "CPU";
                    rec.LlmUseGpu = false;
                    rec.SummaryBadge = "CPU（未偵測到內顯）";
                }
            }
            else if (deviceMode == ComputeDeviceMode.DGpu)
            {
                var dgpu = targetGpu ?? hw.DiscreteGpus.FirstOrDefault();
                rec.TargetGpu = dgpu;
                if (dgpu != null)
                {
                    rec.OnnxProvider = dgpu.DxgiIndex >= 0 ? "DML" : "CPU";
                    rec.LlmUseGpu = hw.HasVulkan && dgpu.VulkanIndex >= 0;
                    rec.DisableVkF16 = false;
                    rec.DisableVkCoopmat = false;
                    rec.SummaryBadge = string.Format("{0} (dGPU)", dgpu.ShortName);
                }
                else
                {
                    rec.OnnxProvider = "CPU";
                    rec.LlmUseGpu = false;
                    rec.SummaryBadge = "CPU（未偵測到獨顯）";
                }
            }

            return rec;
        }
    }
}
