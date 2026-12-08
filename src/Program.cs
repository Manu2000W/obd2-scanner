using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace OBD2Scanner
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            // Alleen voor de zelftest (tools\updatetest.ps1): exe-wissel uitvoeren met een lokaal bestand.
            if (args.Length == 2 && args[0] == "--test-swap")
            {
                Updater.Verify(args[1], new UpdateInfo());
                Updater.InstallAndRestart(args[1]);
                return;
            }
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => ShowError(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ShowError(e.ExceptionObject as Exception);
            Lang.InitFromSettings();
            Updater.CleanupAfterUpdate();
            Application.Run(new MainForm());
        }

        private static void ShowError(Exception ex)
        {
            try
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OBD2Scanner");
                System.IO.Directory.CreateDirectory(dir);
                System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "fouten.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\r\n{ex}\r\n\r\n");
            }
            catch { }
            Msg.Show(Lang.T("Er is een onverwachte fout opgetreden:") + "\n\n" + ex?.Message, "OBD-2 Scanner",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}



