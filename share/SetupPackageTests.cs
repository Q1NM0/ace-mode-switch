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
    private static void RepairCheck()
    {
        string folder = Path.Combine(Path.GetTempPath(),"ACE-RepairTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string main=Path.Combine(folder,"AceModeSwitch.exe"), helper=Path.Combine(folder,"ModeLogin.exe");
        string menu=Path.Combine(folder,"menu.lnk"), restore=Path.Combine(folder,"restore.lnk");
        string desktop=Path.Combine(folder,"desktop.lnk");
        string digest="BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
        Func<bool,string> inspect = wantDesktop => SetupPackage.Inspect(folder,digest,digest,menu,restore,
            wantDesktop ? desktop : null);
        try
        {
            File.WriteAllText(main,"abc");
            File.WriteAllText(helper,"abc");
            Link(menu,main,"");
            Link(restore,main,"--restore-display");
            Need(inspect(false)=="");
            Need(inspect(true).Contains("桌面"));
            Link(desktop,main,"");
            Need(inspect(true)=="");
            File.Delete(helper);
            Need(inspect(true).Contains("登录助手"));
            File.WriteAllText(helper,"abc");
            File.WriteAllText(main,"abd");
            Need(inspect(true).Contains("主程序"));
            File.WriteAllText(main,"abc");
            Link(restore,main,"");
            Need(inspect(true).Contains("恢复显示"));
            Link(restore,main,"--restore-display");
            Link(menu,helper,"");
            Need(inspect(true).Contains("开始菜单"));
            File.WriteAllText(menu,"corrupt");
            Need(inspect(true).Contains("开始菜单"));
            Need(File.ReadAllText(main)=="abc" && File.ReadAllText(menu)=="corrupt");
            File.Delete(helper);
            Directory.CreateDirectory(helper);
            try
            {
                try { inspect(true); throw new Exception("A directory at the helper path must block repair."); }
                catch (IOException) {}
            }
            finally { Directory.Delete(helper); }
            File.WriteAllText(helper,"abc");
            File.Delete(main);
            Need(inspect(true).Contains("主程序"));
            File.WriteAllText(main,"abc");
            File.WriteAllText(helper,"bad");
            Need(inspect(true).Contains("登录助手"));
            File.WriteAllText(helper,"abc");
            File.Delete(restore);
            Need(inspect(true).Contains("恢复显示"));
            File.Delete(menu);
            File.WriteAllText(menu,new string('X',700));
            Need(inspect(true).Contains("开始菜单"));
            Console.WriteLine("PASS repair detects missing and changed binaries, broken or misdirected shortcuts, desktop preference; no mutation.");
        }
        finally
        {
            foreach (var path in new [] { main,helper,menu,restore,desktop }) File.Delete(path);
            Directory.Delete(folder);
        }
    }

    static void Link(string path,string target,string arguments)
    {
        File.Delete(path);
        var type=Type.GetTypeFromProgID("WScript.Shell",true);
        object shell=Activator.CreateInstance(type), link=null;
        try
        {
            const System.Reflection.BindingFlags set=System.Reflection.BindingFlags.SetProperty,
                invoke=System.Reflection.BindingFlags.InvokeMethod;
            link=type.InvokeMember("CreateShortcut",invoke,null,shell,new object[] { path });
            link.GetType().InvokeMember("TargetPath",set,null,link,new object[] { target });
            link.GetType().InvokeMember("Arguments",set,null,link,new object[] { arguments });
            link.GetType().InvokeMember("Save",invoke,null,link,null);
        }
        finally
        {
            if (link!=null) Marshal.FinalReleaseComObject(link);
            Marshal.FinalReleaseComObject(shell);
        }
    }
    [STAThread]
    static int Main(string[] args)
    {
        RepairCheck();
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
        Need(SetupPackage.Command(@"D:\新 文件夹\安装包.msi",@"D:\新 文件夹\MSI.log",true) ==
            "/i \"D:\\新 文件夹\\安装包.msi\" /norestart /Liweamo! \"D:\\新 文件夹\\MSI.log\" /qb REINSTALL=ALL REINSTALLMODE=vas MSIRESTARTMANAGERCONTROL=Disable");
        Console.WriteLine("PASS confirmed repair uses the staged package, all files and shortcuts, no restart.");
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
