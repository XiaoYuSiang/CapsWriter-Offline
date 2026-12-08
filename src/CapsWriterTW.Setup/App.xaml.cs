using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CapsWriterTW.Shared;

namespace CapsWriterTW.Setup
{
    public partial class App : Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            InstallerEngine.EnsureTls();

            if (e.Args.Any(a => string.Equals(a, "--detect-only", StringComparison.OrdinalIgnoreCase)))
            {
                var hw = HardwareDetector.Detect();
                var rec = ModelCatalog.Recommend(hw);
                Console.WriteLine("=== HARDWARE ===");
                Console.WriteLine(hw.BuildSummaryText());
                Console.WriteLine("=== RECOMMENDATION ===");
                Console.WriteLine("Model: " + rec.Model.Id + " | " + rec.Model.DisplayName);
                Console.WriteLine("Accel: " + rec.SummaryBadge + " (onnx=" + rec.OnnxProvider + ", gpu=" + rec.LlmUseGpu + ")");
                Console.WriteLine("Reason: " + rec.Reason);
                Shutdown(0);
                return;
            }

            int silentIdx = Array.FindIndex(e.Args, a => string.Equals(a, "--silent-install", StringComparison.OrdinalIgnoreCase));
            if (silentIdx >= 0)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                int code = await RunSilentInstallAsync(e.Args, silentIdx);
                Shutdown(code);
                return;
            }

            var win = new SetupWindow();
            MainWindow = win;
            win.Show();
        }

        private static async Task<int> RunSilentInstallAsync(string[] args, int silentIdx)
        {
            try
            {
                string installDir = (silentIdx + 1 < args.Length)
                    ? args[silentIdx + 1]
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CapsWriterTW");

                string modelOverride = null;
                int modelIdx = Array.FindIndex(args, a => string.Equals(a, "--model", StringComparison.OrdinalIgnoreCase));
                if (modelIdx >= 0 && modelIdx + 1 < args.Length)
                    modelOverride = args[modelIdx + 1];

                bool noShortcut = args.Any(a => string.Equals(a, "--no-shortcut", StringComparison.OrdinalIgnoreCase));

                var hw = HardwareDetector.Detect();
                var rec = ModelCatalog.ApplyOverride(hw, modelOverride, AccelOverrideMode.Auto);

                var opts = new InstallOptions
                {
                    InstallDir = installDir,
                    Recommendation = rec,
                    CreateDesktopShortcut = !noShortcut,
                    CreateStartMenuShortcut = !noShortcut,
                    TraditionalConvert = true,
                    TraditionalLocale = "zh-tw",
                    PasteMode = true,
                    SaveAudio = false
                };

                string lastStage = "";
                var progress = new Progress<InstallProgress>(p =>
                {
                    if (p.Stage != lastStage)
                    {
                        lastStage = p.Stage;
                        Console.WriteLine(string.Format("[{0:0}%] {1} ({2})", p.Percent, p.Stage, p.Detail));
                    }
                });

                int port = await InstallerEngine.RunFullInstallAsync(opts, progress, CancellationToken.None);
                Console.WriteLine(string.Format("INSTALL_OK port={0} dir={1} model={2}", port, installDir, rec.Model.Id));
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("INSTALL_FAIL: " + ex);
                return 1;
            }
        }
    }
}
