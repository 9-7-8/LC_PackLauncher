using System;
using System.Threading;
using System.Windows.Forms;
using PackLauncher.Core;

namespace PackLauncher
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            using (var mutex = new Mutex(true, AppInfo.FolderName + "-window", out bool first))
            {
                // Windows starts the app with an nxm:// link when "Handle Nexus download links" is on.
                if (args.Length > 0 && args[0].StartsWith("nxm://", StringComparison.OrdinalIgnoreCase))
                {
                    try { NxmInbox.Post(NxmLink.Parse(args[0]), args[0]); }
                    catch (Exception e) { MessageBox.Show(e.Message, AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                    if (!first) return; // the open window picks it up
                }
                else if (!first)
                {
                    MessageBox.Show($"{AppInfo.Name} is already open.", AppInfo.Name);
                    return;
                }
                Application.Run(new UI.MainForm());
            }
        }
    }
}
