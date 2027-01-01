using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
            await StopServicesAndWaitAsync(installDir, port, ct);

            string serverExe = Path.Combine(installDir, "start_server.exe");
            string clientExe = Path.Combine(installDir, "start_client.exe");

            if (!File.Exists(serverExe) || !File.Exists(clientExe))
                throw new FileNotFoundException("安裝目錄缺少 start_server.exe 或 start_client.exe。");

            if (onStatus != null) onStatus("正在載入語音模型並同步初始化客戶端...");

            var srvPsi = new ProcessStartInfo
            {
                FileName = serverExe,
                WorkingDirectory = installDir,
                UseShellExecute = true,
                WindowStyle = hideConsole ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Minimized
            };
            Process.Start(srvPsi);

            var cliPsi = new ProcessStartInfo
            {
                FileName = clientExe,
                WorkingDirectory = installDir,
                UseShellExecute = true,
                WindowStyle = hideConsole ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Minimized
            };
            Process.Start(cliPsi);

            var sw = Stopwatch.StartNew();
            bool listeningNotified = false;
            while (sw.Elapsed.TotalSeconds < 90)
            {
                ct.ThrowIfCancellationRequested();

                bool listening = PortHelper.IsPortListening("127.0.0.1", port);
                bool established = listening && PortHelper.HasEstablishedLoopbackConnection(port);

                if (established)
                    return;

                if (listening && !listeningNotified)
                {
                    listeningNotified = true;
                    if (onStatus != null) onStatus("模型已就緒，正在等待麥克風與快捷鍵完成連線...");
                }

                if (sw.Elapsed.TotalSeconds > 3 && !IsServerRunning(installDir))
                    throw new InvalidOperationException("服務端啟動失敗，請點擊「開啟日誌」檢查 logs\\server_latest.log。");

                if (sw.Elapsed.TotalSeconds > 6 && !IsClientRunning(installDir))
                    throw new InvalidOperationException("客戶端啟動失敗，請點擊「開啟日誌」檢查 logs\\client_latest.log。");

                await Task.Delay(300, ct);
            }

            if (!PortHelper.IsPortListening("127.0.0.1", port))
                throw new TimeoutException("等待服務端載入模型逾時，請檢查 logs\\server_latest.log。");
            throw new TimeoutException("服務端已就緒，但等待客戶端建立連線逾時，請檢查 logs\\client_latest.log。");
        }

        public static async Task RestartServicesAsync(string installDir, int port, bool hideConsole, Action<string> onStatus, CancellationToken ct)
        {
            if (onStatus != null) onStatus("正在停止舊服務並徹底釋放顯存...");
            await StopServicesAndWaitAsync(installDir, port, ct);
            await StartServicesAsync(installDir, port, hideConsole, onStatus, ct);
        }

        public static async Task StopServicesAndWaitAsync(string installDir, int port, CancellationToken ct)
        {
            StopServices(installDir);

            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 8)
            {
                ct.ThrowIfCancellationRequested();
                bool anyRunning = IsServerRunning(installDir) || IsClientRunning(installDir);
                bool portBusy = port > 0 && PortHelper.IsPortListening("127.0.0.1", port);
                if (!anyRunning && !portBusy)
                    break;
                if (anyRunning && sw.Elapsed.TotalSeconds > 2)
                    StopServices(installDir);
                await Task.Delay(200, ct);
            }

            // 預留短暫 WDDM 驅動回收 VRAM 時間
            await Task.Delay(400, ct);
            DeleteStaleRuntimeDeviceFile(installDir);
        }

        public static async Task StartClientAndWaitReadyAsync(string installDir, int port, bool hideConsole, CancellationToken ct)
        {
            StartClientOnly(installDir, hideConsole);
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < 30)
            {
                ct.ThrowIfCancellationRequested();
                if (PortHelper.IsPortListening("127.0.0.1", port) && PortHelper.HasEstablishedLoopbackConnection(port))
                    return;
                if (sw.Elapsed.TotalSeconds > 6 && !IsClientRunning(installDir))
                    throw new InvalidOperationException("客戶端重啟失敗，請檢查 logs\\client_latest.log。");
                await Task.Delay(300, ct);
            }
        }

        public static void StartClientOnly(string installDir, bool hideConsole)
        {
            StopMatchingProcessTrees(installDir, "start_client.exe");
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
            StopMatchingProcessTrees(installDir, "start_client.exe");
            StopMatchingProcessTrees(installDir, "start_server.exe");
            DeleteStaleRuntimeDeviceFile(installDir);
        }

        private static void DeleteStaleRuntimeDeviceFile(string installDir)
        {
            try
            {
                string path = Path.Combine(installDir, "logs", "runtime_device.json");
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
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

        private static void StopMatchingProcessTrees(string installDir, string exeName)
        {
            var rootIds = GetMatchingProcessIds(installDir, exeName);
            if (rootIds.Count == 0) return;

            // 透過 WMI 建立父子行程對照表，確保先終止 multiprocessing Worker 子行程再終止父行程
            var parentToChildren = new Dictionary<int, List<int>>();
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId FROM Win32_Process"))
                {
                    foreach (ManagementObject obj in searcher.Get())
                    {
                        if (obj["ProcessId"] == null || obj["ParentProcessId"] == null) continue;
                        int pid = Convert.ToInt32(obj["ProcessId"]);
                        int ppid = Convert.ToInt32(obj["ParentProcessId"]);
                        List<int> children;
                        if (!parentToChildren.TryGetValue(ppid, out children))
                        {
                            children = new List<int>();
                            parentToChildren[ppid] = children;
                        }
                        children.Add(pid);
                    }
                }
            }
            catch { }

            // 深度優先收集子孫行程（子在前、父在後）
            var orderedToKill = new List<int>();
            var visited = new HashSet<int>();
            Action<int> dfs = null;
            dfs = pid =>
            {
                if (!visited.Add(pid)) return;
                List<int> children;
                if (parentToChildren.TryGetValue(pid, out children))
                {
                    foreach (int c in children)
                        dfs(c);
                }
                orderedToKill.Add(pid);
            };

            foreach (int rid in rootIds)
                dfs(rid);

            foreach (int pid in orderedToKill)
            {
                try
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        if (!p.HasExited)
                        {
                            p.Kill();
                            p.WaitForExit(2000);
                        }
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
