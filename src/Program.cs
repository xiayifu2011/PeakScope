using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

namespace PeakScope
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Diag.Init(args);
            Diag.Log("Main start");
            try { Application.EnableVisualStyles(); } catch { }
            try { Application.SetCompatibleTextRenderingDefault(false); } catch { }
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e)
            {
                // Never crash on a sampling/UI glitch: keep the monitor alive.
                Diag.Log(e.Exception, "ThreadException");
            };
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
            {
                Diag.Log(e.ExceptionObject as Exception, "Unhandled");
            };

            try
            {
                Diag.Log("creating form");
                var form = new MainForm();
                Diag.Log("form created");
                Application.Run(form);
                                Diag.Log("loop exited");
                Application.Exit();
            }
            catch (Exception ex)
            {
                Diag.Log(ex, "Main");
                // Last resort: exit quietly rather than showing a .NET crash dialog.
            }
        }
    }
}
