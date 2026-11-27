using System;
using System.IO;
using System.Text;

namespace PeakScope
{
    /// <summary>Tiny opt-in diagnostic log (enabled with --diag or PEAKSCOPE_DIAG=1).</summary>
    internal static class Diag
    {
        public static bool Enabled;
        private static readonly object Gate = new object();
        private static string _path;

        public static void Init(string[] args)
        {
            Enabled = Environment.GetEnvironmentVariable("PEAKSCOPE_DIAG") == "1";
            if (args != null)
                foreach (var a in args)
                    if (string.Equals(a, "--diag", StringComparison.OrdinalIgnoreCase)) Enabled = true;
            if (!Enabled) return;
            try
            {
                _path = Path.Combine(Path.GetTempPath(), "peakscope-diag.log");
                File.WriteAllText(_path, "PeakScope diag " + DateTime.Now.ToString("O") + Environment.NewLine, Encoding.UTF8);
            }
            catch { Enabled = false; }
        }

        public static void Log(string message)
        {
            if (!Enabled) return;
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(_path, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { }
        }

        public static void Log(Exception ex, string context)
        {
            if (!Enabled || ex == null) return;
            Log("EX " + context + ": " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace);
        }
    }
}
