using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal enum StartupManager { Logins, Tasks, PersonalFolder, CommonFolder }

    // Local evidence only. Discovered names never enter the launch command, logs or reports.
    internal sealed class StartupSource
    {
        internal readonly string Type, Name;
        internal readonly StartupManager Manager;
        internal StartupSource(StartupManager manager,string type,string name)
        {
            Manager=manager;
            Type=type;
            var clean=new StringBuilder();
            foreach(char c in name ?? "")
            {
                if(clean.Length>=256) { clean.Append('…'); break; }
                var kind=Char.GetUnicodeCategory(c);
                if(kind==UnicodeCategory.Format || kind==UnicodeCategory.Control ||
                    kind==UnicodeCategory.LineSeparator || kind==UnicodeCategory.ParagraphSeparator) continue;
                clean.Append(c);
            }
            Name=clean.ToString().Trim();
            if(Name.Length==0) Name="未命名";
        }
        internal static ProcessStartInfo Management(StartupManager manager)
        {
            string system=Environment.SystemDirectory;
            string utility,args;
            switch(manager)
            {
                case StartupManager.Logins:
                    utility=Path.Combine(system,"Taskmgr.exe");
                    args="/startup";
                    break;
                case StartupManager.Tasks:
                    utility=Path.Combine(system,"mmc.exe");
                    args="\""+Path.Combine(system,"taskschd.msc")+"\"";
                    break;
                case StartupManager.PersonalFolder:
                case StartupManager.CommonFolder:
                    utility=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
                    args=manager==StartupManager.CommonFolder ? "\"shell:common startup\"" : "shell:startup";
                    break;
                default: throw new ArgumentOutOfRangeException("manager");
            }
            if(!Path.IsPathRooted(utility)) throw new InvalidOperationException();
            return new ProcessStartInfo(utility,args) { UseShellExecute=false, WorkingDirectory=system };
        }
    }

    // Advisory only. Match a direct target against a launcher already found by
    // the game catalog. Never interpret arguments, resolve scripts or edit entries.
    internal sealed class StartupSources
    {
        private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        private readonly string account,sid;
        private readonly Dictionary<string,Dictionary<string,StartupSource>> entries=
            new Dictionary<string,Dictionary<string,StartupSource>>(Same);
        internal StartupSources(string account,string sid)
        {
            this.account=account; this.sid=sid;
        }
        private bool Mine(string value)
        {
            return !String.IsNullOrWhiteSpace(value) && (Same.Equals(value,account) || Same.Equals(value,sid) ||
                (account.StartsWith(Environment.MachineName+"\\",StringComparison.OrdinalIgnoreCase) &&
                    Same.Equals(value,account.Substring(account.IndexOf('\\')+1))));
        }
        private void Add(string id,string path,StartupSource source)
        {
            if(String.IsNullOrWhiteSpace(path) || path.Length>1024) return;
            path=Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).Replace('/','\\');
            if(path.Length<7 || !Char.IsLetter(path[0]) || path[1]!=':' || path[2]!='\\' || path.IndexOf(':',2)>=0 ||
                !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || path.IndexOfAny(Path.GetInvalidPathChars())>=0) return;
            if(Same.Equals(Path.GetFileName(path),"ModeLogin.exe") || Same.Equals(Path.GetFileName(path),"AceModeSwitch.exe")) return;
            Dictionary<string,StartupSource> found;
            if(!entries.TryGetValue(path,out found)) entries.Add(path,found=new Dictionary<string,StartupSource>(Same));
            if(!found.ContainsKey(id)) found.Add(id,source);
        }
        internal void TaskEntry(string id,string target,bool enabled,string trigger,bool active,string user,string principal)
        {
            if(!enabled || !active || String.IsNullOrWhiteSpace(id)) return;
            bool boot=trigger=="Boot";
            if(!boot && (trigger!="Logon" || (!String.IsNullOrEmpty(user) && !Mine(user)))) return;
            bool system=Same.Equals(principal,"SYSTEM") || Same.Equals(principal,@"NT AUTHORITY\SYSTEM") ||
                Same.Equals(principal,"S-1-5-18");
            if(!Mine(principal) && !system) return;
            Add("task:"+id,target,new StartupSource(StartupManager.Tasks,
                (system?"系统":"")+(boot?"开机任务":"登录任务"),id));
        }
        internal void Apply(StartupOption option)
        {
            if(option.Game==null || option.Game.Launcher==null) return;
            var sources=new Dictionary<string,StartupSource>(Same);
            foreach(string path in new[]{option.Game.Launcher,option.Game.TrayLauncher})
            {
                Dictionary<string,StartupSource> matches;
                if(path==null || !entries.TryGetValue(path,out matches)) continue;
                foreach(var pair in matches) if(!sources.ContainsKey(pair.Key)) sources.Add(pair.Key,pair.Value);
            }
            option.Sources.RemoveAll(x=>x.Manager!=StartupManager.Logins);
            option.Sources.AddRange(sources.Values);
            option.OtherSources=sources.Values.Select(x=>x.Type).ToArray();
        }
        private static bool Approved(object marker)
        {
            if(marker==null) return true;
            var b=marker as byte[];
            if(b==null || b.Length!=12) return false;
            var flag=BitConverter.ToInt32(b,0);
            return flag==2 || flag==6;
        }
        internal void LinkEntry(string link,string target,object personal,object common,bool all=false)
        {
            if(Approved(personal) && Approved(common)) Add("link:"+link,target,new StartupSource(
                all ? StartupManager.CommonFolder : StartupManager.PersonalFolder,
                all ? "公共启动文件夹" : "个人启动文件夹",Path.GetFileName(link)));
        }
        internal static bool InWindow(string start,string end,DateTimeOffset now)
        {
            DateTimeOffset value;
            return (String.IsNullOrEmpty(start) ||
                (DateTimeOffset.TryParse(start,CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out value) && value<=now)) &&
                (String.IsNullOrEmpty(end) ||
                (DateTimeOffset.TryParse(end,CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out value) && value>now));
        }
        private bool partial;
        private static ManagementBaseObject[] Children(ManagementBaseObject row,string name)
        {
            return row[name] as ManagementBaseObject[] ?? new ManagementBaseObject[0];
        }
        private void Tasks()
        {
            // Only read locally registered tasks. Query the trigger and direct
            // executable separately, never the task command line or its arguments.
            using(var search=new ManagementObjectSearcher(@"root\Microsoft\Windows\TaskScheduler",
                "SELECT TaskName,TaskPath,State,Triggers,Actions,Principal,Settings FROM MSFT_ScheduledTask WHERE State <> 1"))
            {
                search.Options.Timeout=TimeSpan.FromSeconds(2);
                search.Options.Rewindable=false;
                using(var tasks=search.Get())
                foreach(ManagementObject row in tasks)
                using(row)
                try
                {
                    var settings=row["Settings"] as ManagementBaseObject;
                    var principal=row["Principal"] as ManagementBaseObject;
                    if(principal==null || settings==null || !Object.Equals(settings["Enabled"],true) ||
                        Convert.ToInt32(row["State"])<2) continue;
                    string accountId=principal["UserId"] as string;
                    string id=(string)row["TaskPath"]+(string)row["TaskName"];
                    foreach(var trigger in Children(row,"Triggers"))
                    {
                        string kind=trigger.ClassPath.ClassName;
                        bool boot=kind=="MSFT_TaskBootTrigger";
                        if(!boot && kind!="MSFT_TaskLogonTrigger") continue;
                        if(!InWindow(trigger["StartBoundary"] as string,trigger["EndBoundary"] as string,DateTimeOffset.Now)) continue;
                        foreach(var action in Children(row,"Actions"))
                            if(action.ClassPath.ClassName=="MSFT_TaskExecAction")
                                TaskEntry(id,action["Execute"] as string,true,boot?"Boot":"Logon",
                                    Object.Equals(trigger["Enabled"],true),boot?null:trigger["UserId"] as string,accountId);
                    }
                }
                catch(Exception) { partial=true; }
            }
        }

        // Read the raw path without resolving a broken shortcut or starting its target.
        [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            [PreserveSig] int GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int length,
                IntPtr findData,uint flags);
        }
        private static string ReadLink(string file)
        {
            object shell=null;
            using(var input=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            try
            {
                if(input.Length<76 || input.Length>1024*1024) return null;
                shell=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true));
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)shell).Load(file,0);
                var path=new StringBuilder(1024);
                return ((IShellLinkW)shell).GetPath(path,path.Capacity,IntPtr.Zero,4)==0 ? path.ToString() : null;
            }
            finally { if(shell!=null) Marshal.FinalReleaseComObject(shell); }
        }
        // The known Start Menu tree may legitimately carry the System bit.
        // Still refuse remote volumes, redirection points and offline content.
        private static bool SafeFolder(string path)
        {
            if(path.Length<4 || path[1]!=':' || path[2]!='\\' ||
                new DriveInfo(path.Substring(0,3)).DriveType!=DriveType.Fixed) return false;
            string current=path.Substring(0,3);
            foreach(string part in Path.GetFullPath(path).Substring(3).Split('\\'))
            {
                current=Path.Combine(current,part);
                if((File.GetAttributes(current)&(FileAttributes.Directory|FileAttributes.Offline|FileAttributes.ReparsePoint))
                    !=FileAttributes.Directory) return false;
            }
            return true;
        }
        private void Links(bool all)
        {
            const string approvals=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
            string folder=Environment.GetFolderPath(all ? Environment.SpecialFolder.CommonStartup :
                Environment.SpecialFolder.Startup,Environment.SpecialFolderOption.DoNotVerify);
            if(String.IsNullOrEmpty(folder)) return;
            if(!SafeFolder(folder)) { partial=true; return; }
            int inspected=0;
            using(var user=Registry.CurrentUser.OpenSubKey(approvals))
            using(var machine=all ? Registry.LocalMachine.OpenSubKey(approvals) : null)
            foreach(string file in Directory.EnumerateFiles(folder,"*.lnk"))
            {
                if(++inspected>128) { partial=true; break; }
                try
                {
                    if(!Same.Equals(Path.GetExtension(file),".lnk") ||
                        (File.GetAttributes(file)&(FileAttributes.Directory|FileAttributes.Offline|FileAttributes.ReparsePoint))!=0) continue;
                    string name=Path.GetFileName(file);
                    object personal=user==null ? null : user.GetValue(name);
                    object global=machine==null ? null : machine.GetValue(name);
                    if(Approved(personal) && Approved(global)) LinkEntry(file,ReadLink(file),personal,global,all);
                }
                catch(Exception) { partial=true; }
            }
        }
        internal static StartupSources Read()
        {
            StartupSources sources;
            using(var identity=WindowsIdentity.GetCurrent())
                sources=new StartupSources(identity.Name,identity.User.Value);
            try { sources.Links(false); } catch(Exception) { sources.partial=true; }
            try { sources.Links(true); } catch(Exception) { sources.partial=true; }
            try { sources.Tasks(); } catch(Exception) { sources.partial=true; }
            return sources;
        }
        // A permissions error or slow Task Scheduler is never an apply failure.
        // Never start a second audit while the previous one is still pending.
        private static readonly object Gate=new object();
        private static Task<StartupSources> pending;
        internal static List<StartupOption> Annotate(List<StartupOption> items)
        {
            if(!items.Any(x=>x.Game!=null && x.Game.Launcher!=null)) return items;
            StartupSources sources=null;
            try
            {
                Task<StartupSources> scan;
                lock(Gate)
                {
                    if(pending==null || pending.IsCompleted) pending=Task.Run(()=>Read());
                    scan=pending;
                }
                if(scan.Wait(1200))
                {
                    sources=scan.Result;
                    lock(Gate) if(pending==scan) pending=null;
                }
            }
            catch(Exception) {}
            foreach(var item in items)
            {
                item.AuditPartial=sources==null || sources.partial;
                if(sources!=null) sources.Apply(item);
            }
            return items;
        }
    }
}
