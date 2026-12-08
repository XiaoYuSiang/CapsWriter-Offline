using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CapsWriterTW.Shared
{
    public sealed class RecognitionRecord
    {
        public string Time { get; set; }
        public string Text { get; set; }
        public string Delay { get; set; }
    }

    public static class ProcessController
    {
        public static bool IsServerRunning(string installDir)
        {
            return GetMatchingProcessIds(installDir, "start_server.exe").Count > 0;
        }

        public static bool IsClientRunning(string installDir)
        {
            return GetMatchingProcessIds(installDir, "start_client.exe").Count > 0;
        }

        public static async Task StartServicesAsync(string installDir, int port, bool hideConsole, Action<string> onStatus, CancellationToken ct)
        {
            StopServices(installDir);

            string serverExe = Path.Combine(installDir, "start_server.exe");
            string clientExe = Path.Combine(installDir, "start_client.exe");

            if (!File.Exists(serverExe) || !File.Exists(clientExe))
                throw new FileNotFoundException("安裝目錄缺少 start_server.exe 或 start_client.exe。");

            if (onStatus != null) onStatus("正在啟動背景推理服務並載入模型...");

            var srvPsi = new ProcessStartInfo
            {
                FileName = serverExe,
                WorkingDirectory = installDir,
                UseShellExecute = true,
                WindowStyle = hideConsole ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Minimized
            };
            Process.Start(srvPsi);

            bool listening = false;
            for (int i = 0; i < 45; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (PortHelper.IsPortListening("127.0.0.1", port, 350))
                {
                    listening = true;
                    break;
                }
                if (i > 2 && !IsServerRunning(installDir))
                    throw new InvalidOperationException("服務端啟動失敗，請點擊「開啟日誌」檢查 logs\\server_latest.log。");
                await Task.Delay(800, ct);
            }

            if (!listening)
                throw new TimeoutException("等待服務端載入模型逾時，請檢查 logs\\server_latest.log。");

            if (onStatus != null) onStatus("模型就緒，正在啟動麥克風客戶端...");
            StartClientOnly(installDir, hideConsole);
        }

        public static void StartClientOnly(string installDir, bool hideConsole)
        {
            StopMatchingProcesses(installDir, "start_client.exe");
            string clientExe = Path.Combine(installDir, "start_client.exe");
            if (!File.Exists(clientExe)) return;

            var cliPsi = new ProcessStartInfo
            {
                FileName = clientExe,
                WorkingDirectory = installDir,
                UseShellExecute = true,
                WindowStyle = hideConsole ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Minimized
            };
            Process.Start(cliPsi);
        }

        public static void StopServices(string installDir)
        {
            StopMatchingProcesses(installDir, "start_client.exe");
            StopMatchingProcesses(installDir, "start_server.exe");
        }

        private static List<int> GetMatchingProcessIds(string installDir, string exeName)
        {
            var ids = new List<int>();
            string normalizedDir = Path.GetFullPath(installDir).TrimEnd('\\') + "\\";
            try
            {
                string query = string.Format("SELECT ProcessId, ExecutablePath FROM Win32_Process WHERE Name = '{0}'", exeName);
                using (var searcher = new ManagementObjectSearcher(query))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        string path = obj["ExecutablePath"] as string;
                        if (!string.IsNullOrEmpty(path) && path.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase))
                        {
                            ids.Add(Convert.ToInt32(obj["ProcessId"]));
                        }
                    }
                }
            }
            catch { }
            return ids;
        }

        private static void StopMatchingProcesses(string installDir, string exeName)
        {
            foreach (int pid in GetMatchingProcessIds(installDir, exeName))
            {
                try
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        p.Kill();
                        p.WaitForExit(2000);
                    }
                }
                catch { }
            }
        }

        public static List<RecognitionRecord> ReadRecentRecognitions(string installDir, int maxCount)
        {
            var results = new List<RecognitionRecord>();
            string logPath = Path.Combine(installDir, "logs", "client_latest.log");
            if (!File.Exists(logPath)) return results;

            try
            {
                var lines = new List<string>();
                using (var fs = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                        lines.Add(line);
                }

                var regex = new Regex(@"^(\d{2}:\d{2}:\d{2})\.\d+\s+INFO\s+.*?收到最终识别结果:\s*(.*?),\s*时延:\s*([\d.]+s)\s*$");
                for (int i = lines.Count - 1; i >= 0 && results.Count < maxCount; i--)
                {
                    var m = regex.Match(lines[i]);
                    if (m.Success)
                    {
                        string text = m.Groups[2].Value.Trim();
                        if (string.IsNullOrEmpty(text)) continue;
                        results.Add(new RecognitionRecord
                        {
                            Time = m.Groups[1].Value,
                            Text = text,
                            Delay = m.Groups[3].Value
                        });
                    }
                }
            }
            catch { }

            return results;
        }
    }
}
