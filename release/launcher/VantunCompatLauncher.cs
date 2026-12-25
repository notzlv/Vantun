// Compatibility entry point only; install shortcuts normally target the real client directly.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;
[assembly: AssemblyTitle("Vantun compatibility launcher")]
[assembly: AssemblyProduct("Vantun")]
[assembly: AssemblyDescription("Starts the installed Vantun client in its application directory")]
internal static class VantunCompatLauncher
{
    // Quote one argv value for the Windows CRT convention. Always quoting preserves the empty
    // string; runs of backslashes immediately before a quote or the closing quote are doubled.
    private static string Quote(string s)
    {
        var b = new StringBuilder(s.Length + 2).Append('"');
        int slashes = 0;
        foreach (char c in s) {
            if (c == '\\') { ++slashes; continue; }
            if (c == '"') b.Append('\\', 2 * slashes + 1).Append('"');
            else b.Append('\\', slashes).Append(c);
            slashes = 0;
        }
        return b.Append('\\', 2 * slashes).Append('"').ToString();
    }
    [STAThread]
    private static int Main(string[] args)
    {
        try {
#if NESTED_COMPAT_LAUNCHER
            string dir = AppDomain.CurrentDomain.BaseDirectory;
#else
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "app");
#endif
            string exe = Path.Combine(dir, "Vantun.exe");
            if (!File.Exists(exe)) throw new FileNotFoundException();
            var quoted = Array.ConvertAll(args, Quote);
            using (var p = Process.Start(new ProcessStartInfo {
                FileName=exe, WorkingDirectory=dir, Arguments=string.Join(" ", quoted), UseShellExecute=false
            })) { if (p == null) throw new InvalidOperationException(); }
            return 0; // do not wait for, elevate or take ownership of the client
        } catch (Exception) {
            MessageBox.Show("Vantun could not start. Reinstall the client or open the Vantun shortcut.",
                "Vantun", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
