using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CapsWriterTW.Shared
{
    public sealed class InstallProgress
    {
        public string Stage { get; set; }
        public double Percent { get; set; }
        public string Detail { get; set; }
    }

    public sealed class InstallOptions
    {
        public string InstallDir { get; set; }
        public RecommendationResult Recommendation { get; set; }
        public bool CreateDesktopShortcut { get; set; }
        public bool CreateStartMenuShortcut { get; set; }
        public bool TraditionalConvert { get; set; }
        public string TraditionalLocale { get; set; }
        public bool PasteMode { get; set; }
        public bool SaveAudio { get; set; }

        public InstallOptions()
        {
            TraditionalConvert = true;
            TraditionalLocale = "zh-tw";
            PasteMode = true;
            SaveAudio = false;
            CreateDesktopShortcut = true;
            CreateStartMenuShortcut = true;
        }
    }

    public static class InstallerEngine
    {
        private static readonly HttpClient SharedHttpClient = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CapsWriterTW-Setup/1.0");
            return client;
        }

        public static void EnsureTls()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
        }

        public static async Task<int> RunFullInstallAsync(
            InstallOptions options,
            IProgress<InstallProgress> progress,
            CancellationToken ct)
        {
            EnsureTls();
            string installDir = Path.GetFullPath(options.InstallDir.Trim());
            string dlDir = Path.Combine(installDir, "_downloads");
            Directory.CreateDirectory(installDir);
            Directory.CreateDirectory(dlDir);

            try
            {
                // 1. Download runtime zip
                string appZip = Path.Combine(dlDir, ModelCatalog.AppArchiveFileName);
                await DownloadFileWithRetryAsync(
                    ModelCatalog.AppArchiveUrl,
                    appZip,
                    ModelCatalog.AppArchiveApproxBytes,
                    "正在下載離線語音主程式...",
                    0, 20, progress, ct);

                // 2. Download model zip
                var model = options.Recommendation.Model;
                string modelZip = Path.Combine(dlDir, model.ArchiveFileName);
                await DownloadFileWithRetryAsync(
                    model.DownloadUrl,
                    modelZip,
                    model.ApproxSizeBytes,
                    string.Format("正在下載語音模型：{0}...", model.DisplayName),
                    20, 75, progress, ct);

                // 3. Extract runtime zip (CP936 encoding for upstream Chinese names)
                progress.Report(new InstallProgress { Stage = "正在解壓縮主程式執行環境...", Percent = 76, Detail = "這可能需要幾秒鐘" });
                await Task.Run(() => ExtractUpstreamAppZip(appZip, installDir, ct), ct);

                // 4. Extract embedded Traditional Chinese overlay
                progress.Report(new InstallProgress { Stage = "正在套用繁體中文介面與無個資預設設定...", Percent = 86, Detail = "寫入繁體 UI 與乾淨設定" });
                await Task.Run(() => ApplyEmbeddedOverlay(installDir), ct);

                // 5. Extract model zip
                progress.Report(new InstallProgress { Stage = "正在部署語音模型權重...", Percent = 88, Detail = model.TargetSubDir });
                await Task.Run(() => ExtractModelZip(modelZip, installDir, model, ct), ct);

                // 6. Pick free loopback port & write config
                progress.Report(new InstallProgress { Stage = "正在寫入最佳化運算環境設定...", Percent = 95, Detail = options.Recommendation.SummaryBadge });
                int port = PortHelper.FindAvailablePort(16156);
                ConfigManager.ApplyInstallConfig(
                    installDir,
                    options.Recommendation,
                    port,
                    options.TraditionalConvert,
                    options.TraditionalLocale,
                    options.PasteMode,
                    options.SaveAudio,
                    disableTrayInWorkers: true);

                // 7. Extract CapsWriterTW.exe + portable helper scripts
                progress.Report(new InstallProgress { Stage = "正在建立前台控制中心與捷徑...", Percent = 97, Detail = "CapsWriterTW.exe" });
                ExtractEmbeddedFile("CapsWriterTW.exe", Path.Combine(installDir, "CapsWriterTW.exe"));
                WritePortableScripts(installDir, port);

                if (options.CreateDesktopShortcut)
                {
                    string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    CreateShortcut(
                        Path.Combine(desktop, "CapsWriter 繁體語音輸入.lnk"),
                        Path.Combine(installDir, "CapsWriterTW.exe"),
                        installDir,
                        Path.Combine(installDir, "assets", "icon.ico"),
                        "CapsWriter 離線繁體語音打字控制中心");
                }

                if (options.CreateStartMenuShortcut)
                {
                    string programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
                    string folder = Path.Combine(programs, "CapsWriter 繁體語音輸入");
                    Directory.CreateDirectory(folder);
                    CreateShortcut(
                        Path.Combine(folder, "CapsWriter 繁體語音輸入.lnk"),
                        Path.Combine(installDir, "CapsWriterTW.exe"),
                        installDir,
                        Path.Combine(installDir, "assets", "icon.ico"),
                        "CapsWriter 離線繁體語音打字控制中心");
                }

                // 8. Clean _downloads
                try { Directory.Delete(dlDir, true); } catch { }

                progress.Report(new InstallProgress { Stage = "安裝完成！", Percent = 100, Detail = installDir });
                return port;
            }
            catch
            {
                try { if (Directory.Exists(dlDir)) Directory.Delete(dlDir, true); } catch { }
                throw;
            }
        }

        public static async Task DownloadAndInstallModelOnlyAsync(
            string installDir,
            ModelDefinition model,
            IProgress<InstallProgress> progress,
            CancellationToken ct)
        {
            EnsureTls();
            string dlDir = Path.Combine(installDir, "_downloads");
            Directory.CreateDirectory(dlDir);
            try
            {
                string modelZip = Path.Combine(dlDir, model.ArchiveFileName);
                await DownloadFileWithRetryAsync(
                    model.DownloadUrl,
                    modelZip,
                    model.ApproxSizeBytes,
                    string.Format("正在下載 {0}...", model.DisplayName),
                    0, 85, progress, ct);

                progress.Report(new InstallProgress { Stage = "正在解壓模型權重...", Percent = 88, Detail = model.TargetSubDir });
                await Task.Run(() => ExtractModelZip(modelZip, installDir, model, ct), ct);
                progress.Report(new InstallProgress { Stage = "模型安裝完成！", Percent = 100, Detail = model.DisplayName });
            }
            finally
            {
                try { if (Directory.Exists(dlDir)) Directory.Delete(dlDir, true); } catch { }
            }
        }

        private static async Task DownloadFileWithRetryAsync(
            string url,
            string destinationPath,
            long approxTotalBytes,
            string stageText,
            double pctStart,
            double pctEnd,
            IProgress<InstallProgress> progress,
            CancellationToken ct)
        {
            const int maxRetries = 3;
            Exception lastEx = null;

            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (File.Exists(destinationPath))
                        File.Delete(destinationPath);

                    using (var response = await SharedHttpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
                    {
                        response.EnsureSuccessStatusCode();
                        long totalBytes = response.Content.Headers.ContentLength ?? approxTotalBytes;

                        using (var contentStream = await response.Content.ReadAsStreamAsync())
                        using (var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 131072, true))
                        {
                            byte[] buffer = new byte[131072];
                            long totalRead = 0;
                            var sw = Stopwatch.StartNew();
                            long lastReportMs = 0;

                            while (true)
                            {
                                int read = await contentStream.ReadAsync(buffer, 0, buffer.Length, ct);
                                if (read == 0) break;
                                await fileStream.WriteAsync(buffer, 0, read, ct);
                                totalRead += read;

                                long elapsedMs = sw.ElapsedMilliseconds;
                                if (elapsedMs - lastReportMs >= 150 || totalRead == totalBytes)
                                {
                                    lastReportMs = elapsedMs;
                                    double ratio = totalBytes > 0 ? Math.Min(1.0, (double)totalRead / totalBytes) : 0;
                                    double pct = pctStart + (pctEnd - pctStart) * ratio;
                                    double mbRead = totalRead / (1024.0 * 1024.0);
                                    double mbTotal = totalBytes / (1024.0 * 1024.0);
                                    double mbPerSec = elapsedMs > 50 ? (mbRead / (elapsedMs / 1000.0)) : 0;

                                    progress.Report(new InstallProgress
                                    {
                                        Stage = stageText,
                                        Percent = pct,
                                        Detail = string.Format("{0:0.1} MB / {1:0.1} MB（{2:0.1} MB/s）", mbRead, mbTotal, mbPerSec)
                                    });
                                }
                            }
                        }
                    }

                    var fi = new FileInfo(destinationPath);
                    if (!fi.Exists || fi.Length < 1024 * 1024)
                        throw new IOException("下載檔案大小異常，可能連線中斷。");

                    return;
                }
                catch (OperationCanceledException)
                {
                    try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
                    throw;
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
                    if (attempt < maxRetries)
                    {
                        progress.Report(new InstallProgress
                        {
                            Stage = stageText,
                            Percent = pctStart,
                            Detail = string.Format("下載失敗，正在重試 ({0}/{1})...", attempt + 1, maxRetries)
                        });
                        await Task.Delay(1500, ct);
                    }
                }
            }

            throw new IOException("下載失敗：" + (lastEx != null ? lastEx.Message : "未知錯誤"), lastEx);
        }

        private static void ExtractUpstreamAppZip(string zipPath, string installDir, CancellationToken ct)
        {
            Encoding cp936 = Encoding.GetEncoding(936);
            string llmDir = Path.Combine(installDir, "LLM");
            if (Directory.Exists(llmDir))
                Directory.Delete(llmDir, true);

            using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Read, false, cp936))
            {
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    string rel = entry.FullName.Replace('/', '\\');
                    if (rel.StartsWith("CapsWriter-Offline\\", StringComparison.OrdinalIgnoreCase))
                        rel = rel.Substring("CapsWriter-Offline\\".Length);

                    if (string.IsNullOrEmpty(rel) || rel.EndsWith("\\"))
                        continue;

                    // Exclude upstream garbled LLM folder & any user data folders
                    if (rel.StartsWith("LLM\\", StringComparison.OrdinalIgnoreCase) ||
                        rel.StartsWith("logs\\", StringComparison.OrdinalIgnoreCase) ||
                        rel.StartsWith("202", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string dest = Path.GetFullPath(Path.Combine(installDir, rel));
                    if (!dest.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                        continue;

                    string parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(parent))
                        Directory.CreateDirectory(parent);

                    entry.ExtractToFile(dest, true);
                }
            }
        }

        private static void ApplyEmbeddedOverlay(string installDir)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("tw_overlay.zip"))
            {
                if (stream == null)
                    throw new InvalidOperationException("找不到內嵌繁體中文覆蓋套件 tw_overlay.zip。");

                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, false, Encoding.UTF8))
                {
                    foreach (var entry in archive.Entries)
                    {
                        string rel = entry.FullName.Replace('/', '\\');
                        if (string.IsNullOrEmpty(rel) || rel.EndsWith("\\"))
                            continue;

                        string dest = Path.GetFullPath(Path.Combine(installDir, rel));
                        if (!dest.StartsWith(installDir, StringComparison.OrdinalIgnoreCase))
                            continue;

                        string parent = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(parent))
                            Directory.CreateDirectory(parent);

                        entry.ExtractToFile(dest, true);
                    }
                }
            }
        }

        private static void ExtractModelZip(string zipPath, string installDir, ModelDefinition model, CancellationToken ct)
        {
            string targetDir = Path.Combine(installDir, model.TargetSubDir);
            Directory.CreateDirectory(targetDir);

            using (var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Read, false, Encoding.UTF8))
            {
                foreach (var entry in archive.Entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry.Length == 0 && entry.FullName.EndsWith("/"))
                        continue;

                    string fileName = Path.GetFileName(entry.FullName);
                    if (string.IsNullOrEmpty(fileName))
                        continue;

                    string dest = Path.Combine(targetDir, fileName);
                    entry.ExtractToFile(dest, true);
                }
            }

            if (!model.IsInstalled(installDir))
                throw new IOException("模型解壓後檔案不完整，請重新安裝模型。");
        }

        private static void ExtractEmbeddedFile(string resourceName, string destPath)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("找不到內嵌資源：" + resourceName);

                using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    stream.CopyTo(fs);
                }
            }
        }

        private static void WritePortableScripts(string installDir, int port)
        {
            var utf8NoBom = new UTF8Encoding(false);

            string startBat =
                "@echo off\r\n" +
                "chcp 65001 >nul\r\n" +
                "setlocal\r\n" +
                "cd /d \"%~dp0\"\r\n" +
                "if exist \"%~dp0CapsWriterTW.exe\" (\r\n" +
                "    start \"\" \"%~dp0CapsWriterTW.exe\"\r\n" +
                "    exit /b 0\r\n" +
                ")\r\n" +
                "taskkill /IM start_client.exe /F /T >nul 2>&1\r\n" +
                "taskkill /IM start_server.exe /F /T >nul 2>&1\r\n" +
                "start \"CapsWriter-Server\" \"%~dp0start_server.exe\"\r\n" +
                "start \"CapsWriter-Client\" \"%~dp0start_client.exe\"\r\n" +
                "set /a WAIT_COUNT=0\r\n" +
                ":WAIT_LOOP\r\n" +
                string.Format("netstat -ano | findstr \"127.0.0.1:{0}\" | findstr \"ESTABLISHED\" >nul 2>&1\r\n", port) +
                "if %errorlevel%==0 goto READY\r\n" +
                "set /a WAIT_COUNT+=1\r\n" +
                "if %WAIT_COUNT% GEQ 50 goto READY\r\n" +
                "ping -n 2 127.0.0.1 >nul\r\n" +
                "goto WAIT_LOOP\r\n" +
                ":READY\r\n" +
                "echo [CapsWriter] Ready!\r\n";

            string stopBat =
                "@echo off\r\n" +
                "cd /d \"%~dp0\"\r\n" +
                "taskkill /IM CapsWriterTW.exe /F >nul 2>&1\r\n" +
                "taskkill /IM start_client.exe /F /T >nul 2>&1\r\n" +
                "taskkill /IM start_server.exe /F /T >nul 2>&1\r\n";

            string readme =
                "# CapsWriter 繁體中文離線語音輸入\r\n\r\n" +
                "- 雙擊 `CapsWriterTW.exe` 即可開啟控制中心並一鍵啟動語音打字。\r\n" +
                "- 預設熱鍵：長按 `CapsLock` 或滑鼠側鍵 `X2` 說話，放開自動上屏。\r\n" +
                "- 本資料夾完全可攜，停止服務後可直接搬移至其他硬碟或 Windows 電腦。\r\n";

            File.WriteAllText(Path.Combine(installDir, "一鍵啟動.bat"), startBat, utf8NoBom);
            File.WriteAllText(Path.Combine(installDir, "停止服務.bat"), stopBat, utf8NoBom);
            File.WriteAllText(Path.Combine(installDir, "README_使用說明.md"), readme, utf8NoBom);
        }

        private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string iconPath, string description)
        {
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic shortcut = shell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = targetPath;
                shortcut.WorkingDirectory = workingDir;
                if (File.Exists(iconPath))
                    shortcut.IconLocation = iconPath;
                shortcut.Description = description;
                shortcut.Save();
            }
            catch { }
        }
    }
}
