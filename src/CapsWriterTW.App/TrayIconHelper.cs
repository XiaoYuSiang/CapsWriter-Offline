using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace CapsWriterTW.App
{
    public sealed class TrayIconHelper : IDisposable
    {
        private readonly NotifyIcon _notifyIcon;
        private readonly ToolStripMenuItem _toggleItem;

        public TrayIconHelper(string installDir, Action onShowWindow, Action onToggleService, Action onOpenHotwords, Action onExit)
        {
            Icon icon = LoadIcon(installDir);
            var menu = new ContextMenuStrip();

            var showItem = new ToolStripMenuItem("顯示主視窗", null, (s, e) => onShowWindow());
            showItem.Font = new Font(showItem.Font, FontStyle.Bold);
            _toggleItem = new ToolStripMenuItem("啟動語音輸入", null, (s, e) => onToggleService());
            var hotItem = new ToolStripMenuItem("編輯熱詞 (hot.txt)", null, (s, e) => onOpenHotwords());
            var exitItem = new ToolStripMenuItem("結束並釋放顯存", null, (s, e) => onExit());

            menu.Items.Add(showItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_toggleItem);
            menu.Items.Add(hotItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);

            _notifyIcon = new NotifyIcon
            {
                Icon = icon,
                Text = "CapsWriter 繁體離線語音輸入",
                ContextMenuStrip = menu,
                Visible = true
            };
            _notifyIcon.DoubleClick += (s, e) => onShowWindow();
        }

        public void SetRunningState(bool isRunning)
        {
            _toggleItem.Text = isRunning ? "停止語音輸入（釋放顯存）" : "啟動語音輸入";
            _notifyIcon.Text = isRunning
                ? "CapsWriter 繁體語音輸入（運行中 - 長按 CapsLock）"
                : "CapsWriter 繁體語音輸入（已停止）";
        }

        private static Icon LoadIcon(string installDir)
        {
            try
            {
                string diskIcon = Path.Combine(installDir, "assets", "icon.ico");
                if (File.Exists(diskIcon))
                    return new Icon(diskIcon);

                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.ico"))
                {
                    if (s != null) return new Icon(s);
                }
            }
            catch { }
            return SystemIcons.Application;
        }

        public void Dispose()
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
    }
}
