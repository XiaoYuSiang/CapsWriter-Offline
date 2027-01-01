using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CapsWriterTW.Shared;

namespace CapsWriterTW.App
{
    public sealed class ModelItemViewModel
    {
        public string ModelId { get; set; }
        public string DisplayName { get; set; }
        public string SizeBadge { get; set; }
        public string Description { get; set; }
        public string ActionText { get; set; }
        public bool ActionEnabled { get; set; }
    }

    public sealed class ComputeDeviceOption
    {
        public ComputeDeviceMode Mode { get; set; }
        public GpuInfo Gpu { get; set; }
        public string Label { get; set; }

        public override string ToString()
        {
            return Label;
        }
    }

    public partial class MainWindow : Window
    {
        private readonly string _installDir;
        private readonly bool _checkUiOnly;
        private readonly DispatcherTimer _pollTimer;
        private TrayIconHelper _tray;
        private HardwareProfile _hardware;
        private AppSettingsSnapshot _settings;
        private CancellationTokenSource _serviceCts;
        private CancellationTokenSource _downloadCts;
        private bool _isTransitioning;
        private bool _allowExit;
        private bool _suppressDeviceChange;

        public MainWindow(bool checkUiOnly = false)
        {
            InitializeComponent();
            _checkUiOnly = checkUiOnly;
            _installDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');

            if (_checkUiOnly)
                return;

            _tray = new TrayIconHelper(
                _installDir,
                RestoreFromTray,
                () => Dispatcher.Invoke(() => ToggleServiceBtn_Click(this, new RoutedEventArgs())),
                () => Dispatcher.Invoke(() => OpenHotwordsBtn_Click(this, new RoutedEventArgs())),
                ExitApplication);

            _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _pollTimer.Tick += PollTimer_Tick;

            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSettingsToUi();
            RefreshRunningStatus();
            _pollTimer.Start();

            _hardware = await Task.Run(() => HardwareDetector.Detect());
            HardwareSummaryText.Text = _hardware.BuildSummaryText();
            PopulateComputeDeviceControls();
            RefreshModelsList();
            UpdateEngineBadge();
        }

        private void PopulateComputeDeviceControls()
        {
            if (_hardware == null) return;
            _suppressDeviceChange = true;
            try
            {
                ComputeDeviceCombo.Items.Clear();

                var options = new List<ComputeDeviceOption>();
                options.Add(new ComputeDeviceOption
                {
                    Mode = ComputeDeviceMode.Auto,
                    Gpu = null,
                    Label = "自動（預設，依硬體最佳化選卡）"
                });
                options.Add(new ComputeDeviceOption
                {
                    Mode = ComputeDeviceMode.Cpu,
                    Gpu = null,
                    Label = "僅 CPU 運算（獨顯與內顯 VRAM 皆為 0 MB，適合多開遊戲）"
                });

                foreach (var igpu in _hardware.IntegratedGpus)
                {
                    string mem = igpu.SharedMemGb > 0 ? string.Format("共用 {0:0.#} GB", igpu.SharedMemGb) : "共用記憶體";
                    options.Add(new ComputeDeviceOption
                    {
                        Mode = ComputeDeviceMode.IGpu,
                        Gpu = igpu,
                        Label = string.Format("指定內顯：{0}（{1} · 獨顯 0 MB）", igpu.Name, mem)
                    });
                }

                foreach (var dgpu in _hardware.DiscreteGpus)
                {
                    double vram = dgpu.DedicatedVramGb > 0 ? dgpu.DedicatedVramGb : dgpu.VramGb;
                    string mem = vram > 0 ? string.Format("{0:0.#} GB VRAM", vram) : "獨立顯卡";
                    options.Add(new ComputeDeviceOption
                    {
                        Mode = ComputeDeviceMode.DGpu,
                        Gpu = dgpu,
                        Label = string.Format("指定獨顯：{0}（{1}）", dgpu.Name, mem)
                    });
                }

                foreach (var opt in options)
                    ComputeDeviceCombo.Items.Add(opt);

                // 還原已儲存選項
                ComputeDeviceMode savedMode = ModelCatalog.ParseConfigMode(_settings != null ? _settings.ComputeDeviceMode : "auto");
                int selectedIdx = 0;
                for (int i = 0; i < options.Count; i++)
                {
                    var o = options[i];
                    if (o.Mode != savedMode) continue;
                    if (savedMode == ComputeDeviceMode.Auto || savedMode == ComputeDeviceMode.Cpu)
                    {
                        selectedIdx = i;
                        break;
                    }
                    if (o.Gpu != null && _settings != null)
                    {
                        if (!string.IsNullOrEmpty(_settings.ComputeDeviceLuid) &&
                            string.Equals(o.Gpu.Luid, _settings.ComputeDeviceLuid, StringComparison.OrdinalIgnoreCase))
                        {
                            selectedIdx = i;
                            break;
                        }
                        if (!string.IsNullOrEmpty(_settings.ComputeDeviceName) &&
                            string.Equals(o.Gpu.Name, _settings.ComputeDeviceName, StringComparison.OrdinalIgnoreCase))
                        {
                            selectedIdx = i;
                            break;
                        }
                        selectedIdx = i;
                    }
                }
                ComputeDeviceCombo.SelectedIndex = selectedIdx;

                // CPU 執行緒上限選單
                CpuThreadsCombo.Items.Clear();
                int recThreads = _hardware.RecommendedCpuThreads;
                CpuThreadsCombo.Items.Add(new ComboBoxItem
                {
                    Content = string.Format("自動（建議 {0} 執行緒，防遊戲卡頓）", recThreads),
                    Tag = 0
                });
                foreach (int t in new[] { 4, 6, 8, 12 })
                {
                    if (t <= _hardware.CpuThreads)
                    {
                        CpuThreadsCombo.Items.Add(new ComboBoxItem
                        {
                            Content = string.Format("{0} 執行緒", t),
                            Tag = t
                        });
                    }
                }

                int savedThreads = _settings != null ? _settings.ComputeCpuThreads : 0;
                int tIdx = 0;
                for (int i = 0; i < CpuThreadsCombo.Items.Count; i++)
                {
                    var ci = CpuThreadsCombo.Items[i] as ComboBoxItem;
                    if (ci != null && ci.Tag is int && (int)ci.Tag == savedThreads)
                    {
                        tIdx = i;
                        break;
                    }
                }
                CpuThreadsCombo.SelectedIndex = tIdx;
            }
            finally
            {
                _suppressDeviceChange = false;
            }
            UpdateComputeDeviceHint();
        }

        private void ComputeDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDeviceChange) return;
            UpdateComputeDeviceHint();
        }

        private ComputeDeviceOption GetSelectedComputeOption()
        {
            return ComputeDeviceCombo.SelectedItem as ComputeDeviceOption
                ?? new ComputeDeviceOption { Mode = ComputeDeviceMode.Auto, Gpu = null, Label = "自動" };
        }

        private int GetSelectedCpuThreads()
        {
            var ci = CpuThreadsCombo.SelectedItem as ComboBoxItem;
            return (ci != null && ci.Tag is int) ? (int)ci.Tag : 0;
        }

        private void UpdateComputeDeviceHint()
        {
            if (ComputeDeviceHintText == null) return;
            var opt = GetSelectedComputeOption();
            string modelType = _settings != null ? (_settings.ModelType ?? "fun_asr_nano").ToLowerInvariant() : "fun_asr_nano";
            int recThreads = _hardware != null ? _hardware.RecommendedCpuThreads : 8;

            if (opt.Mode == ComputeDeviceMode.Cpu)
            {
                string speedHint = modelType == "sensevoice"
                    ? "SenseVoice-Small 在純 CPU 模式下極速流暢（約 0.2~0.4s）。"
                    : (modelType == "fun_asr_nano"
                        ? "Fun-ASR-Nano 在純 CPU 模式下兼顧準確率與省顯存（約 0.8~1.8s）。"
                        : "Qwen3-ASR-1.7B 在純 CPU 模式下完全不佔用顯存，單句約 2~4.5s。");
                ComputeDeviceHintText.Text = string.Format(
                    "純 CPU 模式：不載入 DirectML 與 Vulkan，獨顯與內顯 VRAM 佔用皆為 0 MB；預設上限 {0} 執行緒保留核心給前景遊戲。{1}",
                    recThreads, speedHint);
            }
            else if (opt.Mode == ComputeDeviceMode.IGpu && opt.Gpu != null)
            {
                string vendorNote = opt.Gpu.Vendor == GpuVendor.Intel
                    ? "已自動啟用 Intel 內顯 FP32 安全補丁防止熔斷亂碼；"
                    : (opt.Gpu.Vendor == GpuVendor.Amd ? "已自動啟用 AMD 內顯 Vulkan 相容補丁；" : "");
                string modelNote = modelType == "qwen_asr"
                    ? "Qwen3-ASR-1.7B 約需 3.0~3.8 GB 內顯共享記憶體，耗時較獨顯慢，若驅動不支援將自動降級回 CPU。"
                    : (modelType == "fun_asr_nano"
                        ? "Fun-ASR-Nano 約需 1.5~2.2 GB 共享記憶體，獨顯 VRAM 為 0 MB。"
                        : "SenseVoice-Small 為純 ONNX 輕量模型，在內顯上佔用低且獨顯 VRAM 為 0 MB。");
                ComputeDeviceHintText.Text = string.Format(
                    "指定內顯（{0}）：透過 DXGI + Vulkan LUID 精準綁定，獨顯 VRAM 佔用 0 MB。{1}{2}",
                    opt.Gpu.ShortName, vendorNote, modelNote);
            }
            else if (opt.Mode == ComputeDeviceMode.DGpu && opt.Gpu != null)
            {
                ComputeDeviceHintText.Text = string.Format(
                    "指定獨顯（{0}）：推論速度最快（約 0.2~0.6s），會佔用獨顯 VRAM（Fun-ASR-Nano 約 2.2 GB、Qwen3-ASR 約 3.8 GB）。",
                    opt.Gpu.ShortName);
            }
            else
            {
                ComputeDeviceHintText.Text = "自動模式：依系統硬體自動選擇最佳加速裝置，並於頂部狀態列顯示實際生效的硬體名稱。";
            }
        }

        private void LoadSettingsToUi()
        {
            _settings = ConfigManager.ReadSettings(_installDir);
            PasteModeCheckBox.IsChecked = _settings.PasteMode;
            SaveAudioCheckBox.IsChecked = _settings.SaveAudio;

            string targetTag = _settings.TraditionalConvert ? _settings.TraditionalLocale : "zh-tw";
            if (!_settings.TraditionalConvert) targetTag = "zh-cn";
            foreach (ComboBoxItem item in OutputLocaleCombo.Items)
            {
                if (string.Equals(item.Tag as string, targetTag, StringComparison.OrdinalIgnoreCase))
                {
                    OutputLocaleCombo.SelectedItem = item;
                    break;
                }
            }
            if (OutputLocaleCombo.SelectedIndex < 0)
                OutputLocaleCombo.SelectedIndex = 0;

            UpdateEngineBadge();
        }

        private void UpdateEngineBadge()
        {
            if (_settings == null) return;
            bool srvRunning = ProcessController.IsServerRunning(_installDir);
            RuntimeDeviceSnapshot rt = srvRunning ? ConfigManager.ReadRuntimeDeviceStatus(_installDir) : null;

            if (rt != null && !string.IsNullOrEmpty(rt.ShortDeviceLabel))
            {
                string modelName = !string.IsNullOrEmpty(rt.ModelType) ? rt.ModelType : _settings.ModelType;
                if (rt.FallbackOccurred)
                {
                    EngineBadgeText.Text = string.Format("{0} · {1}（已降級）", modelName, rt.ShortDeviceLabel);
                    SetBadgeTheme(Color.FromRgb(254, 243, 199), Color.FromRgb(252, 211, 77), Color.FromRgb(146, 64, 14));
                    EngineBadgeBorder.ToolTip = string.IsNullOrEmpty(rt.FallbackReason)
                        ? "已安全降級執行"
                        : ("降級原因：" + rt.FallbackReason);
                }
                else if (string.Equals(rt.DeviceKind, "CPU", StringComparison.OrdinalIgnoreCase))
                {
                    EngineBadgeText.Text = string.Format("{0} · CPU", modelName);
                    SetBadgeTheme(Color.FromRgb(241, 245, 249), Color.FromRgb(203, 213, 225), Color.FromRgb(51, 65, 85));
                    EngineBadgeBorder.ToolTip = string.Format("純 CPU 模式（{0} 執行緒 · 獨顯/內顯 0 MB VRAM）", rt.CpuThreads);
                }
                else if (string.Equals(rt.DeviceKind, "iGPU", StringComparison.OrdinalIgnoreCase))
                {
                    EngineBadgeText.Text = string.Format("{0} · {1}", modelName, rt.ShortDeviceLabel);
                    SetBadgeTheme(Color.FromRgb(236, 254, 255), Color.FromRgb(165, 243, 252), Color.FromRgb(14, 116, 144));
                    EngineBadgeBorder.ToolTip = string.Format("內顯模式：ONNX={0}(id={1}), LLM={2}(vk={3}) · 獨顯 0 MB VRAM",
                        rt.OnnxBackend, rt.OnnxDeviceId, rt.LlmBackend, rt.LlmVkIndex);
                }
                else
                {
                    EngineBadgeText.Text = string.Format("{0} · {1}", modelName, rt.ShortDeviceLabel);
                    SetBadgeTheme(Color.FromRgb(239, 246, 255), Color.FromRgb(191, 219, 254), Color.FromRgb(29, 78, 216));
                    EngineBadgeBorder.ToolTip = string.Format("獨顯模式：ONNX={0}(id={1}), LLM={2}(vk={3})",
                        rt.OnnxBackend, rt.OnnxDeviceId, rt.LlmBackend, rt.LlmVkIndex);
                }
                return;
            }

            // 服務未啟動或尚在載入中：顯示設定檔預計目標
            string preview = BuildConfiguredDevicePreview();
            EngineBadgeText.Text = string.Format("{0} · {1}", _settings.ModelType, preview);
            SetBadgeTheme(Color.FromRgb(239, 246, 255), Color.FromRgb(191, 219, 254), Color.FromRgb(29, 78, 216));
            EngineBadgeBorder.ToolTip = "啟動語音服務後將顯示實際生效硬體與後端狀態";
        }

        private string BuildConfiguredDevicePreview()
        {
            if (_settings == null) return "Auto";
            ComputeDeviceMode mode = ModelCatalog.ParseConfigMode(_settings.ComputeDeviceMode);
            if (mode == ComputeDeviceMode.Cpu)
                return "CPU";
            if (mode == ComputeDeviceMode.IGpu)
            {
                string shortName = !string.IsNullOrEmpty(_settings.ComputeDeviceName)
                    ? HardwareDetector.FormatShortGpuName(_settings.ComputeDeviceName)
                    : (_hardware != null && _hardware.IntegratedGpus.Count > 0 ? _hardware.IntegratedGpus[0].ShortName : "iGPU");
                return string.Format("{0} (iGPU)", shortName);
            }
            if (mode == ComputeDeviceMode.DGpu)
            {
                string shortName = !string.IsNullOrEmpty(_settings.ComputeDeviceName)
                    ? HardwareDetector.FormatShortGpuName(_settings.ComputeDeviceName)
                    : (_hardware != null && _hardware.DiscreteGpus.Count > 0 ? _hardware.DiscreteGpus[0].ShortName : "dGPU");
                return string.Format("{0} (dGPU)", shortName);
            }
            if (_hardware != null && _hardware.BestGpu != null)
            {
                string kind = _hardware.BestGpu.IsDiscrete ? "dGPU" : "iGPU";
                return string.Format("{0} ({1})", _hardware.BestGpu.ShortName, kind);
            }
            return _settings.LlmUseGpu ? "GPU" : "CPU";
        }

        private void SetBadgeTheme(Color bg, Color border, Color fg)
        {
            if (EngineBadgeBorder != null)
            {
                EngineBadgeBorder.Background = new SolidColorBrush(bg);
                EngineBadgeBorder.BorderBrush = new SolidColorBrush(border);
            }
            EngineBadgeText.Foreground = new SolidColorBrush(fg);
        }

        private void PollTimer_Tick(object sender, EventArgs e)
        {
            RefreshRunningStatus();
            UpdateEngineBadge();
            var records = ProcessController.ReadRecentRecognitions(_installDir, 20);
            HistoryListBox.ItemsSource = records;
        }

        private void RefreshRunningStatus()
        {
            if (_isTransitioning) return;

            int port = _settings != null ? _settings.Port : 16156;
            bool srv = ProcessController.IsServerRunning(_installDir);
            bool cli = ProcessController.IsClientRunning(_installDir);
            bool listening = srv && PortHelper.IsPortListening("127.0.0.1", port);
            bool established = listening && cli && PortHelper.HasEstablishedLoopbackConnection(port);

            if (srv && cli && established)
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(16, 185, 129));
                StatusTitleText.Text = "語音輸入運行中（已就緒）";
                StatusSubText.Text = string.Format("已連線 127.0.0.1:{0} · 現在即可長按 CapsLock 或滑鼠側鍵 X2 說話。", port);
                ToggleServiceBtn.Content = "停止服務（釋放顯存）";
                ToggleServiceBtn.Background = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                if (_tray != null) _tray.SetRunningState(true);
            }
            else if (srv && listening)
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                StatusTitleText.Text = "正在連線麥克風與快捷鍵...";
                StatusSubText.Text = "模型已就緒，正在等待客戶端完成初始化與連線，請稍候。";
                ToggleServiceBtn.Content = "停止服務";
                ToggleServiceBtn.Background = new SolidColorBrush(Color.FromRgb(217, 119, 6));
                if (_tray != null) _tray.SetRunningState(true);
            }
            else if (srv)
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                StatusTitleText.Text = "模型載入中...";
                StatusSubText.Text = "服務端正在初始化語音模型並同步載入客戶端，請稍候。";
                ToggleServiceBtn.Content = "停止服務";
                ToggleServiceBtn.Background = new SolidColorBrush(Color.FromRgb(217, 119, 6));
                if (_tray != null) _tray.SetRunningState(true);
            }
            else
            {
                StatusDot.Fill = new SolidColorBrush(Color.FromRgb(148, 163, 184));
                StatusTitleText.Text = "語音服務已停止";
                StatusSubText.Text = "點擊右側「啟動語音輸入」，亮起綠燈後即可長按 CapsLock 或滑鼠側鍵 X2 說話。";
                ToggleServiceBtn.Content = "啟動語音輸入";
                ToggleServiceBtn.Background = new SolidColorBrush(Color.FromRgb(37, 99, 235));
                if (_tray != null) _tray.SetRunningState(false);
            }
        }

        private async void ToggleServiceBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isTransitioning) return;

            if (ProcessController.IsServerRunning(_installDir) || ProcessController.IsClientRunning(_installDir))
            {
                if (_serviceCts != null) _serviceCts.Cancel();
                ProcessController.StopServices(_installDir);
                RefreshRunningStatus();
                UpdateEngineBadge();
                return;
            }

            await StartOrRestartServicesAsync(isRestart: false);
        }

        private async Task StartOrRestartServicesAsync(bool isRestart)
        {
            if (!File.Exists(Path.Combine(_installDir, "start_server.exe")))
            {
                MessageBox.Show("目前資料夾缺少 start_server.exe，請透過安裝程式完成部署後再啟動。", "無法啟動", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _isTransitioning = true;
            ToggleServiceBtn.IsEnabled = false;
            ApplyComputeDeviceBtn.IsEnabled = false;
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11));
            StatusTitleText.Text = isRestart ? "正在熱切換運算裝置..." : "正在啟動服務...";
            _serviceCts = new CancellationTokenSource();

            try
            {
                _settings = ConfigManager.ReadSettings(_installDir);
                bool hide = HideConsoleCheckBox.IsChecked == true;
                if (isRestart)
                {
                    await ProcessController.RestartServicesAsync(
                        _installDir,
                        _settings.Port,
                        hide,
                        msg => Dispatcher.Invoke(() => StatusSubText.Text = msg),
                        _serviceCts.Token);
                }
                else
                {
                    await ProcessController.StartServicesAsync(
                        _installDir,
                        _settings.Port,
                        hide,
                        msg => Dispatcher.Invoke(() => StatusSubText.Text = msg),
                        _serviceCts.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                ProcessController.StopServices(_installDir);
                var mode = ModelCatalog.ParseConfigMode(_settings != null ? _settings.ComputeDeviceMode : "auto");
                if (mode == ComputeDeviceMode.IGpu || mode == ComputeDeviceMode.DGpu)
                {
                    var ans = MessageBox.Show(
                        "啟動失敗：\n" + ex.Message + "\n\n是否改用「僅 CPU 運算模式」重新啟動以確保服務正常？",
                        "啟動失敗",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);
                    if (ans == MessageBoxResult.Yes)
                    {
                        SwitchToCpuAndSave();
                        _isTransitioning = false;
                        ToggleServiceBtn.IsEnabled = true;
                        ApplyComputeDeviceBtn.IsEnabled = true;
                        await StartOrRestartServicesAsync(isRestart: false);
                        return;
                    }
                }
                else
                {
                    MessageBox.Show("啟動失敗：\n" + ex.Message, "啟動失敗", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            finally
            {
                _isTransitioning = false;
                ToggleServiceBtn.IsEnabled = true;
                ApplyComputeDeviceBtn.IsEnabled = true;
                RefreshRunningStatus();
                UpdateEngineBadge();
            }
        }

        private void SwitchToCpuAndSave()
        {
            _settings = ConfigManager.ReadSettings(_installDir);
            ConfigManager.UpdateRuntimePreferences(
                _installDir,
                _settings.ModelType,
                "CPU",
                false,
                _settings.TraditionalConvert,
                _settings.TraditionalLocale,
                _settings.PasteMode,
                _settings.SaveAudio,
                computeDeviceMode: "cpu",
                computeDeviceName: "",
                computeDeviceVendorId: 0,
                computeDevicePciId: 0,
                computeDeviceLuid: "",
                computeCpuThreads: _settings.ComputeCpuThreads,
                vulkanForceFp32: false);
            LoadSettingsToUi();
            PopulateComputeDeviceControls();
        }

        private async void ApplyComputeDeviceBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_hardware == null || _isTransitioning) return;

            var opt = GetSelectedComputeOption();
            int cpuThreads = GetSelectedCpuThreads();
            _settings = ConfigManager.ReadSettings(_installDir);

            string currentModelId = FindModelIdByConfigType(_settings.ModelType);
            var rec = ModelCatalog.ApplyOverride(_hardware, currentModelId, opt.Mode, opt.Gpu, cpuThreads);

            ConfigManager.UpdateRuntimePreferences(
                _installDir,
                _settings.ModelType,
                rec.OnnxProvider,
                rec.LlmUseGpu,
                _settings.TraditionalConvert,
                _settings.TraditionalLocale,
                _settings.PasteMode,
                _settings.SaveAudio,
                computeDeviceMode: ModelCatalog.ToConfigModeString(opt.Mode),
                computeDeviceName: rec.TargetGpu != null ? rec.TargetGpu.Name : "",
                computeDeviceVendorId: rec.TargetGpu != null ? rec.TargetGpu.VendorId : 0u,
                computeDevicePciId: rec.TargetGpu != null ? rec.TargetGpu.PciDeviceId : 0u,
                computeDeviceLuid: rec.TargetGpu != null ? (rec.TargetGpu.Luid ?? "") : "",
                computeCpuThreads: cpuThreads,
                vulkanForceFp32: rec.DisableVkF16);

            LoadSettingsToUi();

            if (ProcessController.IsServerRunning(_installDir))
            {
                await StartOrRestartServicesAsync(isRestart: true);
            }
            else
            {
                MessageBox.Show("運算裝置設定已儲存，下次啟動語音服務時即會生效。", "儲存完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private async void ApplyPrefsBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = OutputLocaleCombo.SelectedItem as ComboBoxItem;
            string tag = (item != null ? item.Tag as string : null) ?? "zh-tw";
            bool tradConvert = !string.Equals(tag, "zh-cn", StringComparison.OrdinalIgnoreCase);
            string locale = tradConvert ? tag : "zh-tw";
            bool paste = PasteModeCheckBox.IsChecked == true;
            bool saveAudio = SaveAudioCheckBox.IsChecked == true;

            _settings = ConfigManager.ReadSettings(_installDir);
            ConfigManager.UpdateRuntimePreferences(
                _installDir,
                _settings.ModelType,
                _settings.OnnxProvider,
                _settings.LlmUseGpu,
                tradConvert,
                locale,
                paste,
                saveAudio);
            LoadSettingsToUi();

            if (ProcessController.IsClientRunning(_installDir))
            {
                ApplyPrefsBtn.IsEnabled = false;
                try
                {
                    await ProcessController.StartClientAndWaitReadyAsync(
                        _installDir,
                        _settings.Port,
                        HideConsoleCheckBox.IsChecked == true,
                        CancellationToken.None);
                    RefreshRunningStatus();
                    MessageBox.Show("設定已儲存，客戶端已完成重啟並就緒！", "套用完成", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("設定已儲存，但重啟客戶端時發生錯誤：\n" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally
                {
                    ApplyPrefsBtn.IsEnabled = true;
                }
            }
            else
            {
                MessageBox.Show("設定已儲存，下次啟動時即會生效。", "套用完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private static string FindModelIdByConfigType(string configModelType)
        {
            var m = ModelCatalog.Models.FirstOrDefault(x =>
                string.Equals(x.ConfigModelType, configModelType, StringComparison.OrdinalIgnoreCase));
            return m != null ? m.Id : ModelCatalog.Models[0].Id;
        }

        private void RefreshModelsList()
        {
            _settings = ConfigManager.ReadSettings(_installDir);
            var list = new List<ModelItemViewModel>();
            foreach (var m in ModelCatalog.Models)
            {
                bool installed = m.IsInstalled(_installDir);
                bool isCurrent = string.Equals(_settings.ModelType, m.ConfigModelType, StringComparison.OrdinalIgnoreCase);
                string actionText = !installed ? "下載並使用" : (isCurrent ? "目前使用中" : "切換為此模型");
                list.Add(new ModelItemViewModel
                {
                    ModelId = m.Id,
                    DisplayName = m.DisplayName,
                    SizeBadge = "(" + m.SizeDisplay + ")",
                    Description = m.Description,
                    ActionText = actionText,
                    ActionEnabled = !isCurrent || !installed
                });
            }
            ModelsListControl.ItemsSource = list;
        }

        private async void ModelActionBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string modelId = btn != null ? btn.Tag as string : null;
            if (string.IsNullOrEmpty(modelId) || _hardware == null) return;

            var model = ModelCatalog.GetById(modelId);
            if (!model.IsInstalled(_installDir))
            {
                if (_downloadCts != null) return;
                _downloadCts = new CancellationTokenSource();
                ModelDownloadPanel.Visibility = Visibility.Visible;
                ModelsListControl.IsEnabled = false;

                var progress = new Progress<InstallProgress>(p =>
                {
                    ModelDlStageText.Text = p.Stage;
                    ModelDlBar.Value = p.Percent;
                    ModelDlDetailText.Text = p.Detail;
                });

                try
                {
                    await InstallerEngine.DownloadAndInstallModelOnlyAsync(_installDir, model, progress, _downloadCts.Token);
                }
                catch (Exception ex)
                {
                    MessageBox.Show("下載模型失敗：\n" + ex.Message, "下載失敗", MessageBoxButton.OK, MessageBoxImage.Error);
                    ModelDownloadPanel.Visibility = Visibility.Collapsed;
                    ModelsListControl.IsEnabled = true;
                    _downloadCts = null;
                    return;
                }
                finally
                {
                    ModelDownloadPanel.Visibility = Visibility.Collapsed;
                    ModelsListControl.IsEnabled = true;
                    _downloadCts = null;
                }
            }

            // 保留使用者已選定的運算裝置，不重置回 Auto
            var opt = GetSelectedComputeOption();
            int cpuThreads = GetSelectedCpuThreads();
            var rec = ModelCatalog.ApplyOverride(_hardware, modelId, opt.Mode, opt.Gpu, cpuThreads);

            _settings = ConfigManager.ReadSettings(_installDir);
            ConfigManager.UpdateRuntimePreferences(
                _installDir,
                rec.Model.ConfigModelType,
                rec.OnnxProvider,
                rec.LlmUseGpu,
                _settings.TraditionalConvert,
                _settings.TraditionalLocale,
                _settings.PasteMode,
                _settings.SaveAudio,
                computeDeviceMode: ModelCatalog.ToConfigModeString(opt.Mode),
                computeDeviceName: rec.TargetGpu != null ? rec.TargetGpu.Name : "",
                computeDeviceVendorId: rec.TargetGpu != null ? rec.TargetGpu.VendorId : 0u,
                computeDevicePciId: rec.TargetGpu != null ? rec.TargetGpu.PciDeviceId : 0u,
                computeDeviceLuid: rec.TargetGpu != null ? (rec.TargetGpu.Luid ?? "") : "",
                computeCpuThreads: cpuThreads,
                vulkanForceFp32: rec.DisableVkF16);

            LoadSettingsToUi();
            RefreshModelsList();
            UpdateComputeDeviceHint();

            if (ProcessController.IsServerRunning(_installDir))
            {
                var ans = MessageBox.Show("模型已切換，需要重新啟動背景語音服務才會生效。要立即平滑重啟嗎？", "模型已切換", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ans == MessageBoxResult.Yes)
                {
                    await StartOrRestartServicesAsync(isRestart: true);
                }
            }
        }

        private void CopyItemBtn_Click(object sender, RoutedEventArgs e)
        {
            var btn = sender as Button;
            string text = btn != null ? btn.Tag as string : null;
            CopyToClipboard(text);
        }

        private void HistoryListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var rec = HistoryListBox.SelectedItem as RecognitionRecord;
            if (rec != null) CopyToClipboard(rec.Text);
        }

        private void CopyToClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                Clipboard.SetText(text);
                CopyHintText.Text = "已複製到剪貼簿！";
            }
            catch { }
        }

        private void OpenHotwordsBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenTarget(Path.Combine(_installDir, "hot.txt"));
        }

        private void OpenRulesBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenTarget(Path.Combine(_installDir, "hot-rule.txt"));
        }

        private void OpenFolderBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenTarget(_installDir);
        }

        private void OpenLogsBtn_Click(object sender, RoutedEventArgs e)
        {
            string logDir = Path.Combine(_installDir, "logs");
            Directory.CreateDirectory(logDir);
            OpenTarget(logDir);
        }

        private static void OpenTarget(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                MessageBox.Show("無法開啟：" + ex.Message, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void RestoreFromTray()
        {
            Dispatcher.Invoke(() =>
            {
                Show();
                WindowState = WindowState.Normal;
                Activate();
            });
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_checkUiOnly || _allowExit)
                return;

            e.Cancel = true;
            Hide();
        }

        private void ExitApplication()
        {
            Dispatcher.Invoke(() =>
            {
                _allowExit = true;
                if (_pollTimer != null) _pollTimer.Stop();
                if (_downloadCts != null) _downloadCts.Cancel();
                ProcessController.StopServices(_installDir);
                if (_tray != null) _tray.Dispose();
                Application.Current.Shutdown();
            });
        }
    }
}
