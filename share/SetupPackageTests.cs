using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static class SetupPackageTests
{
    [DllImport("msi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern uint MsiOpenDatabaseW(string file,IntPtr readOnly,out uint database);
    [DllImport("msi.dll")]
    private static extern uint MsiCloseHandle(uint handle);
    static void Need(bool value) { if (!value) throw new Exception("Setup package check failed."); }
    static int Main(string[] args)
    {
        string expected;
        byte[] package = File.ReadAllBytes(args[0]);
        using (var sha = SHA256.Create()) expected = BitConverter.ToString(sha.ComputeHash(package)).Replace("-","");
        int probes = 0;
        try
        {
            SetupPackage.Run(new MemoryStream(package),expected,
                delegate { throw new Exception("Low-space launch"); },
                delegate { ++probes; return package.Length - 1L; });
            throw new Exception("Full staging drives accepted");
        }
        catch (SetupPackage.StagingSpaceException) { Need(probes > 0); }
        Console.WriteLine("PASS insufficient staging space prevents launch.");
        foreach (int result in new [] {0,1602,1603,1618,3010})
        {
            string cached = null;
            int code = SetupPackage.Run(new MemoryStream(package),expected,delegate(string path) {
                cached = path;
                Need(File.Exists(path) && Path.GetExtension(path) == ".msi");
                Need(new FileInfo(path).Length == package.Length);
                uint database;
                uint open = MsiOpenDatabaseW(path, IntPtr.Zero, out database);
                if (open != 0) throw new Exception("Windows Installer failed to read cached MSI, code " + open);
                Need(MsiCloseHandle(database) == 0);
                return result;
            });
            Need(code == result && cached != null && !File.Exists(cached) && !Directory.Exists(Path.GetDirectoryName(cached)));
        }
        Need(SetupPackage.Command(@"D:\新 文件夹\安装包.msi",@"D:\新 文件夹\MSI.log") ==
            "/i \"D:\\新 文件夹\\安装包.msi\" /norestart /Liweamo! \"D:\\新 文件夹\\MSI.log\"");
        int attempts = 0;
        try
        {
            SetupPackage.Run(new MemoryStream(package),expected,delegate { ++attempts; throw new IOException("start"); });
            throw new Exception("Unexpected retry");
        }
        catch (IOException ex) { Need(ex.Message == "start" && attempts == 1); }
        byte[] changed = (byte[])package.Clone();
        changed[changed.Length-1] ^= 1;
        bool blocked = false;
        try { SetupPackage.Run(new MemoryStream(changed),expected,delegate { throw new Exception("Unexpected launch"); }); }
        catch (InvalidDataException) { blocked=true; }
        Need(blocked);
        string temp = Environment.GetEnvironmentVariable("TEMP"), tmp = Environment.GetEnvironmentVariable("TMP");
        try
        {
            // A regular file as TEMP reproduces a broken temporary directory without touching its ACL.
            string invalid = Path.GetFullPath(args[0]);
            Environment.SetEnvironmentVariable("TEMP",invalid);
            Environment.SetEnvironmentVariable("TMP",invalid);
            int calls = 0;
            string folder = null;
            int code = SetupPackage.Run(new MemoryStream(package),expected,delegate(string path) {
                ++calls;
                folder = Path.GetDirectoryName(path);
                Need(File.Exists(path) && !folder.StartsWith(invalid,StringComparison.OrdinalIgnoreCase));
                return 1603;
            });
            Need(calls == 1 && code == 1603 && !Directory.Exists(folder));
            Need(Environment.GetEnvironmentVariable("TEMP") == invalid);
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEMP",temp);
            Environment.SetEnvironmentVariable("TMP",tmp);
        }
        Console.WriteLine("PASS invalid TEMP fallback, no second install on failure, cleanup.");
        Console.WriteLine("PASS Windows Installer read the locked file, cancel/error/restart codes, no leftovers, spaces and Unicode, changed package rejected.");
        return 0;
    }
}
