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
            RefreshModelsList();
        }

        private void LoadSettingsToUi()
        {
            _settings = ConfigManager.ReadSettings(_installDir);
            PasteModeCheckBox.IsChecked = _settings.PasteMode;
            SaveAudioCheckBox.IsChecked = _settings.SaveAudio;

            string targetTag = _settings.TraditionalConvert ? _settings.TraditionalLocale : "zh-cn";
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

            string accelText = _settings.LlmUseGpu
                ? (_settings.OnnxProvider == "DML" ? "DirectML + Vulkan GPU" : "Vulkan GPU")
                : (_settings.OnnxProvider == "DML" ? "DirectML GPU" : "CPU 模式");
            EngineBadgeText.Text = string.Format("{0} · {1}", _settings.ModelType, accelText);
        }

        private void PollTimer_Tick(object sender, EventArgs e)
        {
            RefreshRunningStatus();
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
                return;
            }

            if (!File.Exists(Path.Combine(_installDir, "start_server.exe")))
            {
                MessageBox.Show("目前資料夾缺少 start_server.exe，請透過安裝程式完成部署後再啟動。", "無法啟動", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _isTransitioning = true;
            ToggleServiceBtn.IsEnabled = false;
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(245, 158, 11));
            StatusTitleText.Text = "正在啟動服務...";
            _serviceCts = new CancellationTokenSource();

            try
            {
                _settings = ConfigManager.ReadSettings(_installDir);
                bool hide = HideConsoleCheckBox.IsChecked == true;
                await ProcessController.StartServicesAsync(
                    _installDir,
                    _settings.Port,
                    hide,
                    msg => Dispatcher.Invoke(() => StatusSubText.Text = msg),
                    _serviceCts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                ProcessController.StopServices(_installDir);
                MessageBox.Show("啟動失敗：\n" + ex.Message, "啟動失敗", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isTransitioning = false;
                ToggleServiceBtn.IsEnabled = true;
                RefreshRunningStatus();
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

            var rec = ModelCatalog.ApplyOverride(_hardware, modelId, AccelOverrideMode.Auto);
            _settings = ConfigManager.ReadSettings(_installDir);
            ConfigManager.UpdateRuntimePreferences(
                _installDir,
                rec.Model.ConfigModelType,
                rec.OnnxProvider,
                rec.LlmUseGpu,
                _settings.TraditionalConvert,
                _settings.TraditionalLocale,
                _settings.PasteMode,
                _settings.SaveAudio);
            LoadSettingsToUi();
            RefreshModelsList();

            if (ProcessController.IsServerRunning(_installDir))
            {
                var ans = MessageBox.Show("模型已切換，需要重新啟動背景語音服務才會生效。要立即重啟嗎？", "模型已切換", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (ans == MessageBoxResult.Yes)
                {
                    ProcessController.StopServices(_installDir);
                    ToggleServiceBtn_Click(this, new RoutedEventArgs());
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
