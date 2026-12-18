// DiskAnalyzer GUI — точка входа.
using System;
using System.IO;
using System.Windows.Forms;
using System.Threading;

namespace DiskAnalyzerGui
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            try
            {
                // Поддержка длинных путей в .NET Framework 4.6.2+ (если включена в системе).
                AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
                AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            }
            catch { }

            try
            {
                // Если при обновлении остался старый exe рядом (DiskAnalyzer.old.exe), убираем его.
                string oldExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DiskAnalyzer.old.exe");
                if (File.Exists(oldExe)) File.Delete(oldExe);
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                MessageBox.Show("Непредвиденная ошибка:\n" + e.Exception.Message, "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            };

            try
            {
                Application.Run(new MainForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show("Критическая ошибка:\n" + ex.Message, "DiskAnalyzer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
