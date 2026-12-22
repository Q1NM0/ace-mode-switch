using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace LocalAceSwitch
{
    internal static class RecoveryLinkTests
    {
        [STAThread]
        private static void Main()
        {
            string root=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"AceLink-"+Guid.NewGuid().ToString("N"))).FullName;
            string exe=Assembly.GetExecutingAssembly().Location;
            object shell=null,link=null;
            try
            {
                string name=Path.Combine(root,"恢复显示设置.lnk");
                RecoveryLink.Create(root,exe);
                if(!File.Exists(name)) throw new Exception("shortcut missing");
                shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
                link=shell.GetType().InvokeMember("CreateShortcut",BindingFlags.InvokeMethod,null,shell,new object[]{name});
                Func<string,string> read=key=>(string)link.GetType().InvokeMember(key,BindingFlags.GetProperty,null,link,null);
                if(!String.Equals(read("TargetPath"),exe,StringComparison.OrdinalIgnoreCase) ||
                   read("Arguments")!="--restore-display") throw new Exception("wrong shortcut");
                File.WriteAllText(name,"unrelated file");
                try { RecoveryLink.Create(root,exe); throw new Exception("overwritten"); }
                catch(IOException) {}
                if(File.ReadAllText(name)!="unrelated file") throw new Exception("overwrite");
                Console.WriteLine("PASS per-account desktop shortcut, exact restore switch and no overwrite");
            }
            finally
            {
                if(link!=null) Marshal.FinalReleaseComObject(link);
                if(shell!=null) Marshal.FinalReleaseComObject(shell);
                File.Delete(Path.Combine(root,"恢复显示设置.lnk"));
                Directory.Delete(root);
            }
        }
    }
}
