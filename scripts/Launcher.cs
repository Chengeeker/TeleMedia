using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

internal static class Launcher
{
    [STAThread]
    private static int Main()
    {
        var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "publish");
        var app = Path.Combine(dir, "TeleMedia.exe");
        if (!File.Exists(app))
        {
            MessageBox.Show("TeleMedia application files are missing. Run scripts\\publish.ps1 to rebuild, or extract the complete application package.", "TeleMedia", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
        try
        {
            Process.Start(new ProcessStartInfo(app) { WorkingDirectory = dir, UseShellExecute = false });
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show(e.Message, "TeleMedia", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
