using System;
using System.IO;
using System.Threading;

namespace LocalAceSwitch
{
    internal static class DesktopGameTests
    {
        private static void Reject(string target)
        {
            bool sent = false;
            try { DesktopGame.RequestOpen(target, (path, folder) => sent = true); }
            catch (InvalidOperationException) { if (!sent) return; }
            throw new Exception("Unexpected target accepted: " + target);
        }

        private static void Accept(string target, string directory)
        {
            DesktopGame.Check(target);
            int count = 0;
            DesktopGame.RequestOpen(target, (path, folder) => {
                if (path != target || folder != directory) throw new Exception("Wrong Explorer arguments");
                count++;
            });
            if (count != 1) throw new Exception("Expected one Explorer request");
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                foreach (string target in new[] { null, "", "  ", "https://example.invalid/aclos-launcher.exe",
                    "aclos-launcher.exe", @"\\remote\share\aclos-launcher.exe", @"\\?\D:\aclos-launcher.exe",
                    @"%USERPROFILE%\aclos-launcher.exe", @"D:\aclos-launcher.exe --user",
                    typeof(DesktopGameTests).Assembly.Location, Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.Windows), "explorer.exe") }) Reject(target);
                if (args.Length == 1 && args[0] == "--inspect")
                {
                    string launcher = DesktopGame.Valorant();
                    if (launcher != null)
                    {
                        Accept(launcher, Path.GetDirectoryName(launcher));
                        Reject(launcher + " -some-arg");
                        Reject("\"" + launcher + "\"");
                        Reject(launcher.Replace("\\", "/"));
                        Reject(Path.Combine(Path.GetDirectoryName(launcher), ".", ClientInfo.ChinaExe));
                    }
                    Console.WriteLine("Verified ACLOS: " + (launcher != null));
                    DesktopGame.InspectDesktop();
                    Console.WriteLine("Verified desktop (STA)");
                    Exception failure = null;
                    var thread = new Thread(() => {
                        try { DesktopGame.InspectDesktop(); }
                        catch (Exception e) { failure = e; }
                    });
                    thread.SetApartmentState(ApartmentState.MTA);
                    thread.Start();
                    thread.Join();
                    if (failure != null) throw new Exception("MTA inspection failed", failure);
                    Console.WriteLine("Verified desktop (MTA)");
                }
                Console.WriteLine("VALORANT launcher checks passed (no game launched).");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
