using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CapsWriterTW.Shared;
using WinForms = System.Windows.Forms;

namespace CapsWriterTW.Setup
{
    public partial class SetupWindow : Window
    {
        private sealed class SetupDeviceOption
        {
            public ComputeDeviceMode Mode;
            public GpuInfo Gpu;
            public string Label;
            public override string ToString() { return Label; }
        }

        private HardwareProfile _hardware;
        private RecommendationResult _recommendation;
        private CancellationTokenSource _cts;
        private bool _isInstalling;
        private bool _installCompleted;
        private string _installedDir;

        public SetupWindow()
        {
            InitializeComponent();
            foreach (var m in ModelCatalog.Models)
            {
                ModelCombo.Items.Add(new ComboBoxItem
                {
                    Content = string.Format("{0} — 約 {1}", m.DisplayName, m.SizeDisplay),
                    Tag = m.Id
                });
            }
            AccelCombo.Items.Add(new SetupDeviceOption { Mode = ComputeDeviceMode.Auto, Label = "自動推薦（偵測中）" });
            AccelCombo.SelectedIndex = 0;

            string defaultDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CapsWriterTW");
            InstallPathTextBox.Text = defaultDir;

            Loaded += SetupWindow_Loaded;
        }

        private async void SetupWindow_Loaded(object sender, RoutedEventArgs e)
        {
            _hardware = await Task.Run(() => HardwareDetector.Detect());
            _recommendation = ModelCatalog.Recommend(_hardware);

            HwSummaryText.Text = _hardware.BuildSummaryText();
            RecReasonText.Text = _recommendation.Reason;
            RecBadgeText.Text = "推薦：" + _recommendation.SummaryBadge;

            AccelCombo.Items.Clear();
            AccelCombo.Items.Add(new SetupDeviceOption { Mode = ComputeDeviceMode.Auto, Label = "自動推薦（預設）" });
            AccelCombo.Items.Add(new SetupDeviceOption { Mode = ComputeDeviceMode.Cpu, Label = "僅 CPU 運算（0 MB 顯存）" });
            foreach (var igpu in _hardware.IntegratedGpus)
                AccelCombo.Items.Add(new SetupDeviceOption { Mode = ComputeDeviceMode.IGpu, Gpu = igpu, Label = "內顯：" + igpu.ShortName });
            foreach (var dgpu in _hardware.DiscreteGpus)
                AccelCombo.Items.Add(new SetupDeviceOption { Mode = ComputeDeviceMode.DGpu, Gpu = dgpu, Label = "獨顯：" + dgpu.ShortName });
            AccelCombo.SelectedIndex = 0;

            for (int i = 0; i < ModelCombo.Items.Count; i++)
            {
                var item = ModelCombo.Items[i] as ComboBoxItem;
                if (item != null && string.Equals(item.Tag as string, _recommendation.Model.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ModelCombo.SelectedIndex = i;
                    break;
                }
            }

            UpdateDiskSpaceDisplay();
            InstallBtn.IsEnabled = true;
        }

        private void ModelOrAccel_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_hardware == null) return;
            var rec = GetEffectiveRecommendation();
            RecBadgeText.Text = rec.SummaryBadge;
            UpdateDiskSpaceDisplay();
        }

        private RecommendationResult GetEffectiveRecommendation()
        {
            var mItem = ModelCombo.SelectedItem as ComboBoxItem;
            string modelId = mItem != null ? mItem.Tag as string : null;

            var devOpt = AccelCombo.SelectedItem as SetupDeviceOption;
            ComputeDeviceMode mode = devOpt != null ? devOpt.Mode : ComputeDeviceMode.Auto;
            GpuInfo targetGpu = devOpt != null ? devOpt.Gpu : null;

            return ModelCatalog.ApplyOverride(_hardware, modelId, mode, targetGpu, 0);
        }

        private void InstallPathTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateDiskSpaceDisplay();
        }

        private void UpdateDiskSpaceDisplay()
        {
            if (DiskSpaceText == null || _hardware == null) return;
            string path = (InstallPathTextBox.Text ?? "").Trim();
            var rec = GetEffectiveRecommendation();
            long requiredBytes = ModelCatalog.AppArchiveApproxBytes + rec.Model.ApproxSizeBytes + 450L * 1024 * 1024;
            double reqGb = requiredBytes / (1024.0 * 1024.0 * 1024.0);

            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                var di = new DriveInfo(root);
                double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                if (di.AvailableFreeSpace < requiredBytes)
                {
                    DiskSpaceText.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                    DiskSpaceText.Text = string.Format("磁碟 {0} 剩餘空間不足！需要約 {1:0.2} GB，目前僅剩 {2:0.2} GB。", root, reqGb, freeGb);
                }
                else
                {
                    DiskSpaceText.Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                    DiskSpaceText.Text = string.Format("預估需要空間約 {0:0.2} GB · 目標磁碟 {1} 可用空間 {2:0.2} GB", reqGb, root, freeGb);
                }
            }
            catch
            {
                DiskSpaceText.Foreground = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                DiskSpaceText.Text = "請輸入有效的本機安裝路徑（例如 D:\\Tools\\CapsWriterTW）。";
            }
        }

        private void BrowseBtn_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "選擇 CapsWriter 繁體離線語音輸入的安裝位置";
                dlg.ShowNewFolderButton = true;
                if (Directory.Exists(InstallPathTextBox.Text))
                    dlg.SelectedPath = InstallPathTextBox.Text;

                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    string selected = dlg.SelectedPath;
                    if (!selected.EndsWith("CapsWriterTW", StringComparison.OrdinalIgnoreCase))
                        selected = Path.Combine(selected, "CapsWriterTW");
                    InstallPathTextBox.Text = selected;
                }
            }
        }

        private async void InstallBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isInstalling) return;
            if (_installCompleted)
            {
                Close();
                return;
            }

            string targetDir = (InstallPathTextBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(targetDir))
            {
                MessageBox.Show("請選擇有效的安裝位置。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var rec = GetEffectiveRecommendation();
            var options = new InstallOptions
            {
                InstallDir = targetDir,
                Recommendation = rec,
                CreateDesktopShortcut = ShortcutCheckBox.IsChecked == true,
                CreateStartMenuShortcut = ShortcutCheckBox.IsChecked == true,
                TraditionalConvert = TradCheckBox.IsChecked == true,
                TraditionalLocale = "zh-tw",
                PasteMode = PasteCheckBox.IsChecked == true,
                SaveAudio = SaveAudioCheckBox.IsChecked == true
            };

            _isInstalling = true;
            SetControlsEnabled(false);
            ProgressCard.Visibility = Visibility.Visible;
            CancelBtn.Visibility = Visibility.Visible;
            InstallBtn.Content = "安裝中...";
            _cts = new CancellationTokenSource();

            var progress = new Progress<InstallProgress>(p =>
            {
                StageText.Text = p.Stage;
                InstallProgressBar.Value = p.Percent;
                PercentText.Text = string.Format("{0:0}%", p.Percent);
                DetailText.Text = p.Detail;
            });

            try
            {
                int port = await InstallerEngine.RunFullInstallAsync(options, progress, _cts.Token);
                _installedDir = Path.GetFullPath(targetDir);
                _installCompleted = true;
                CancelBtn.Visibility = Visibility.Collapsed;
                FinishActionsPanel.Visibility = Visibility.Visible;
                InstallBtn.Content = "完成並關閉";
                InstallBtn.IsEnabled = true;
                DetailText.Text = string.Format("安裝完成！已配置連接埠 127.0.0.1:{0} 與 {1}。", port, rec.Model.DisplayName);
            }
            catch (OperationCanceledException)
            {
                StageText.Text = "安裝已取消";
                DetailText.Text = "已清除下載暫存檔案。";
                SetControlsEnabled(true);
                CancelBtn.Visibility = Visibility.Collapsed;
                InstallBtn.Content = "開始安裝並下載模型";
            }
            catch (Exception ex)
            {
                StageText.Text = "安裝發生錯誤";
                DetailText.Text = ex.Message;
                SetControlsEnabled(true);
                CancelBtn.Visibility = Visibility.Collapsed;
                InstallBtn.Content = "重試安裝";
                MessageBox.Show("安裝過程發生錯誤：\n" + ex.Message, "安裝失敗", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isInstalling = false;
            }
        }

        private void CancelBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_cts != null && !_cts.IsCancellationRequested)
            {
                CancelBtn.IsEnabled = false;
                StageText.Text = "正在取消...";
                _cts.Cancel();
            }
        }

        private void SetControlsEnabled(bool enabled)
        {
            ModelCombo.IsEnabled = enabled;
            AccelCombo.IsEnabled = enabled;
            InstallPathTextBox.IsEnabled = enabled;
            BrowseBtn.IsEnabled = enabled;
            ShortcutCheckBox.IsEnabled = enabled;
            TradCheckBox.IsEnabled = enabled;
            PasteCheckBox.IsEnabled = enabled;
            SaveAudioCheckBox.IsEnabled = enabled;
            InstallBtn.IsEnabled = enabled;
        }

        private void OpenInstalledFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_installedDir) && Directory.Exists(_installedDir))
                Process.Start(new ProcessStartInfo { FileName = _installedDir, UseShellExecute = true });
        }

        private void LaunchInstalledApp_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_installedDir)) return;
            string exe = Path.Combine(_installedDir, "CapsWriterTW.exe");
            if (File.Exists(exe))
            {
                Process.Start(new ProcessStartInfo { FileName = exe, WorkingDirectory = _installedDir, UseShellExecute = true });
                Close();
            }
        }
    }
}
