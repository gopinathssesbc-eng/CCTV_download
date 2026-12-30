using System;
using System.IO;
using System.Windows.Forms;

namespace VbCctvDownloader
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            Application.ThreadException += (s, e) =>
            {
                LogFatal(e.Exception);
                MessageBox.Show("Unexpected error:\n" + e.Exception.Message, "VB CCTV Downloader", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                if (ex != null) LogFatal(ex);
            };

            Application.Run(new MainForm());
        }

        private static void LogFatal(Exception ex)
        {
            try
            {
                Storage.AppendLog("FATAL: " + ex.ToString());
            }
            catch
            {
                // Best effort
            }
        }
    }
}
