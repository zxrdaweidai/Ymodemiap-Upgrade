using System;
using System.Windows.Forms;

namespace YmodemIapTool
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += Application_ThreadException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            Application.Run(new MainForm());
        }

        private static void Application_ThreadException(object sender, System.Threading.ThreadExceptionEventArgs e)
        {
            MessageBox.Show("程序发生未处理异常:\n" + e.Exception.Message, "YmodemIapTool",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Exception ex = e.ExceptionObject as Exception;
            MessageBox.Show("程序发生致命异常:\n" + (ex == null ? e.ExceptionObject.ToString() : ex.Message),
                "YmodemIapTool", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
