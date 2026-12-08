using System;
using System.Linq;
using System.Windows;
using CapsWriterTW.Shared;

namespace CapsWriterTW.App
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            InstallerEngine.EnsureTls();

            bool checkUi = e.Args.Any(a => string.Equals(a, "--check-ui", StringComparison.OrdinalIgnoreCase));
            var win = new MainWindow(checkUi);
            MainWindow = win;
            win.Show();

            if (checkUi)
            {
                win.Close();
                Shutdown(0);
            }
        }
    }
}
