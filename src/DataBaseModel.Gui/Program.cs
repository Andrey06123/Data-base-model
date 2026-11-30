using System;
using System.Windows.Forms;

namespace DataBaseModel.Gui
{
    internal static class Program
    {
        /// <summary>DataBaseModelGui [database-dir]</summary>
        [STAThread]
        private static void Main(string[] args)
        {
            ApplicationConfiguration.Initialize();
            Application.ThreadException += (s, e) =>
                MessageBox.Show(e.Exception.Message, "Unexpected error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        }
    }
}
