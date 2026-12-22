using System;
using System.IO;
using System.Text;

namespace LocalAceSetup
{
    internal static class LocationRulesTests
    {
        private static void Need(bool value, string reason)
        {
            if (!value) throw new Exception(reason);
        }
        private static void TestPreflight(string root, string app, string data)
        {
            const long mb = 1024L * 1024;
            int calls = 0;
            // Both destinations and the temporary folder may share the system disk.
            string advice = InstallPreflight.Space(@"C:\app", @"c:\data", @"C:\temp", @"C:\Windows",
                delegate { ++calls; return 8 * mb; });
            Need(calls == 1 && advice.Contains("C:") && advice.Contains("空间"), "Shared volume budget");
            calls = 0;
            advice = InstallPreflight.Space(@"D:\app", @"E:\data", @"C:\temp", @"C:\Windows",
                delegate(string drive) { ++calls; return drive == @"D:\" ? mb : 100 * mb; });
            Need(calls == 3 && advice.Contains("D:") && !advice.Contains("E:") && !advice.Contains("C:"), "Independent disks");
            try
            {
                InstallPreflight.Space(app,data,root,Environment.SystemDirectory,delegate { return 0L; });
                throw new Exception("Full disk accepted");
            }
            catch (PreflightException e) { Need(e.Code == "SPACE","Full volume diagnostic"); }
            Need(InstallPreflight.CanCreate(root,true,true), "Writable directory rights");
            Need(!InstallPreflight.CanCreate(data,true,false), "Do not create a missing directory");
            Need(InstallPreflight.Access(app,true,delegate(string path,bool files,bool folders) {
                Need(path == app && files && !folders,"Existing program location needs file rights");
                return false;
            }).Contains("程序目录"),"Program write diagnostic");
            Need(InstallPreflight.Access(data,false,delegate(string path,bool files,bool folders) {
                Need(path == root && !files && folders,"Missing data path needs parent creation rights");
                return false;
            }).Contains("数据目录"),"Data write diagnostic");
            InstallPreflight.CheckTemp(root);
            try { InstallPreflight.CheckTemp(data); throw new Exception("Missing temp accepted"); }
            catch (PreflightException e) { Need(e.Code == "TEMP","Temporary directory diagnostic"); }
            Need(!Directory.Exists(data) && Directory.GetFileSystemEntries(app).Length == 0,"Preflight touched proposed targets");
            Need(InstallPreflight.Previous(app,app,true).Contains("不完整"),"Incomplete previous install");
            string main = Path.Combine(app,"AceModeSwitch.exe"), login = Path.Combine(app,"ModeLogin.exe");
            try
            {
                File.WriteAllText(main,"keep");
                try { LocationRules.Check(app,data); throw new Exception("Unregistered binary accepted"); }
                catch (PreflightException e) { Need(e.Code == "OLD","Old binary diagnostic"); }
                File.WriteAllText(login,"keep");
                Need(InstallPreflight.Previous(app,app,true) == "", "Ordinary upgrade");
                Need(InstallPreflight.Previous(data,app,true) == "", "Moved installation");
                Need(InstallPreflight.Previous(data,app,false).Contains("登记"),"Old registration not recognized by Windows Installer");
                try { InstallPreflight.Previous(app,app,false); throw new Exception("Unowned app contents accepted"); }
                catch (PreflightException e) { Need(e.Code == "OLD","Orphan registration diagnostic"); }
                Need(File.ReadAllText(main) == "keep" && File.ReadAllText(login) == "keep","Previous files changed");
            }
            finally { File.Delete(main); File.Delete(login); }
            InstallPreflight.Check(app,data,true);
            Need(!Directory.Exists(data) && Directory.GetFileSystemEntries(app).Length == 0, "Unexpected preflight writes");
            Console.WriteLine("PASS preflight space by volume, read-only access, missing TEMP, valid upgrade, stale files and registration");
        }
        private static int Main()
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            string root = Path.Combine(Path.GetTempPath(),"ACE Paths " + Guid.NewGuid().ToString("N"));
            string app = Path.Combine(root,"个人 工具");
            string data = Path.Combine(root,"备份 数据");
            try
            {
                Directory.CreateDirectory(root);
                LocationRules.Check(app,data);
                Directory.CreateDirectory(app);
                LocationRules.Check(app,data);
                TestPreflight(root,app,data);
                int count = 0;
                foreach (var blocked in new [] { app, app.ToLowerInvariant() + "\\", Path.Combine(app,"Data"),
                    root, Environment.SystemDirectory, Path.GetPathRoot(root), @"\\example\folder",
                    @"C:data", @"C:\this\..\that", @"D:\temp\bad.", @"D:\NUL.txt",
                    @"D:\temp:a", @"D:\[ProgramFiles]", @"D:\bad%var%", @"D:\Program Files",
                    @"D:\Recovery\example", @"D:\." + new String('x',160) })
                {
                    try { LocationRules.Check(app,blocked); }
                    catch (IOException) { count++; continue; }
                    throw new Exception("Accepted: " + blocked);
                }
                File.WriteAllText(Path.Combine(app,"sentinel.txt"),"keep");
                try { LocationRules.Check(app,data); throw new Exception("Non-empty app was accepted"); }
                catch (IOException) { count++; }
                if (Directory.Exists(data) || File.ReadAllText(Path.Combine(app,"sentinel.txt")) != "keep")
                    throw new Exception("Validation changed files");
                Console.WriteLine("PASS installer path validation, Chinese and spaces, empty, " + count + " rejected choices, no writes");
                return 0;
            }
            finally
            {
                File.Delete(Path.Combine(app,"sentinel.txt"));
                Directory.Delete(app);
                Directory.Delete(root);
            }
        }
    }
}
