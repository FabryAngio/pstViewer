using System;
using System.IO;
using System.Windows.Forms;
using PstViewer.UI;

namespace PstViewer
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) =>
                MessageBox.Show(e.Exception.Message, "PST Viewer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            try
            {
                Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
            }
            finally
            {
                TempFiles.Cleanup();
            }
        }
    }

    /// <summary>Copie temporanee degli allegati aperti, eliminate alla chiusura.</summary>
    internal static class TempFiles
    {
        static string _dir;

        public static string NewPath(string fileName)
        {
            if (_dir == null)
            {
                _dir = Path.Combine(Path.GetTempPath(), "PstViewer_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(_dir);
            }
            var sub = Path.Combine(_dir, Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(sub);
            return Path.Combine(sub, fileName);
        }

        public static void Cleanup()
        {
            if (_dir == null) return;
            try { Directory.Delete(_dir, true); } catch { /* file ancora aperti da altre app */ }
        }
    }
}
