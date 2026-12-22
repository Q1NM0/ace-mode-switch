using System;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // Per-account, bounded, human-readable messages only. No paths or command lines.
    internal static class Activity
    {
        private const string Path = @"Software\LocalAceSwitch\Activity";
        internal static string[] Read()
        {
            try
            {
                if (InstallLocation.IsInstalled) return UserData.Current.ReadRecent();
                using (var key = Registry.CurrentUser.OpenSubKey(Path))
                {
                    var data = key == null ? null : key.GetValue("Recent") as string[];
                    return data == null ? new string[0] : data.Where(x => x.Length < 220).Take(30).ToArray();
                }
            }
            catch (Exception) { return new string[0]; }
        }
        internal static void Clear()
        {
            if (InstallLocation.IsInstalled) { UserData.Current.WriteRecent(new string[0]); return; }
            using (var key = Registry.CurrentUser.OpenSubKey(Path,true))
                if (key != null) key.DeleteValue("Recent",false);
        }
        internal static void Log(string category, string detail)
        {
            try
            {
                using (var gate = new Mutex(false,@"Local\LocalAceSwitch.Recent"))
                {
                    try { if (!gate.WaitOne(1500)) return; }
                    catch (AbandonedMutexException) { }
                    try
                    {
                        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)
                            + "　" + category + "　" + detail;
                        string[] rows = new[] { line }.Concat(Read()).Take(30).ToArray();
                        if (InstallLocation.IsInstalled) { UserData.Current.WriteRecent(rows); return; }
                        using (var key = Registry.CurrentUser.CreateSubKey(Path))
                            key.SetValue("Recent", rows, RegistryValueKind.MultiString);
                    }
                    finally { gate.ReleaseMutex(); }
                }
            }
            catch (Exception) { } // Recording a status must not undo a successful switch.
        }
    }

    internal sealed class StartupAudit
    {
        internal const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal const string Name = "LocalAceSwitch.Verify";
        private static readonly string Prefix = "\"" + InstallLocation.Helper + "\" ";
        internal bool Ace, Restart;
        internal long Boot;
        internal string Command;
        private static bool Same(string x,string y) { return String.Equals(x,y,StringComparison.OrdinalIgnoreCase); }

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        internal static long BootTime()
        {
            try
            {
                using (var query = new ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem"))
                {
                    query.Options.Timeout = TimeSpan.FromSeconds(2);
                    using (var rows = query.Get())
                    foreach (ManagementObject row in rows)
                        using (row)
                            return ManagementDateTimeConverter.ToDateTime((string)row["LastBootUpTime"]).ToUniversalTime().Ticks / TimeSpan.TicksPerSecond;
                }
            }
            catch (Exception) { }
            return DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond - (long)(GetTickCount64() / 1000UL);
        }
        internal static string Create(bool ace,bool restart,long boot)
        {
            return Prefix + "verify " + (ace ? "ace" : "daily") + (restart ? " boot " : " login ") +
                boot.ToString(CultureInfo.InvariantCulture) + " " + Guid.NewGuid().ToString("N");
        }
        internal static StartupAudit Parse(string command)
        {
            // A pending one-time check survives moving the installed application.
            // VerifyAtLogin still requires the exact command for today's installation.
            string helper = ClientInfo.CommandPath(command);
            if (helper == null || !InstallLocation.IsHelperPath(helper)) return null;
            string prefix = "\"" + helper + "\" ";
            if (!command.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) return null;
            var a = command.Substring(prefix.Length).Split(' ');
            long boot;
            Guid nonce;
            if (a.Length != 5 || a[0] != "verify" || (a[1] != "ace" && a[1] != "daily") ||
                (a[2] != "boot" && a[2] != "login") || !Int64.TryParse(a[3],NumberStyles.None,CultureInfo.InvariantCulture,out boot) ||
                boot <= 0 || boot > DateTime.MaxValue.Ticks / TimeSpan.TicksPerSecond ||
                !Guid.TryParseExact(a[4],"N",out nonce)) return null;
            return new StartupAudit { Ace = a[1] == "ace", Restart = a[2] == "boot", Boot = boot, Command = command };
        }
        internal bool Pending(long boot) { return Restart && Math.Abs(boot - Boot) <= 3; }

        private static string Current()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Run))
                return key == null ? null : key.GetValue(Name,null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        internal static string Diagnose(bool ace, int start, string driver, bool tray)
        {
            if (start != (ace ? 1 : 4)) return "驱动启动配置已变化。";
            if (driver != "运行中" && driver != "已停止") return "暂时无法确认驱动状态。";
            if (!ace && (driver != "已停止" || tray)) return "预启动驱动或托盘仍在运行。";
            if (ace && driver != "运行中") return "ACE 预启动驱动尚未运行。";
            if (ace && !tray) return "未检测到 ACE 托盘，请核对启动应用。";
            return null;
        }
        private static bool PausedSettingsMatch()
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var saved = machine.OpenSubKey(@"SOFTWARE\LocalAceSwitch"))
            {
                object value = saved == null ? null : saved.GetValue("PausedComponents");
                if (value == null) return true;
                string text = value as string;
                if (String.IsNullOrEmpty(text) || text.Length > 16384) return false;
                foreach (string line in text.Split('\n'))
                {
                    string[] fields = line.Split('|');
                    if (fields.Length != 4 || fields[0].IndexOfAny(new[]{'\\','/'}) >= 0 ||
                        !ComponentReport.Related(fields[0],fields[3])) return false;
                    using (var entry = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + fields[0]))
                        if (entry == null || !Object.Equals(entry.GetValue("Start"),4)) return false;
                }
                return true;
            }
        }
        internal sealed class LoginCheck
        {
            internal readonly string History, Message;
            internal readonly bool Complete;
            private LoginCheck()
            {
                History="日常模式，权限不足，部分已禁用服务的运行状态未核实。其余检查正常。";
            }
            internal static readonly LoginCheck Limited = new LoginCheck();
            internal LoginCheck(bool ace,string problem)
            {
                string mode=ace ? "ACE 模式" : "日常模式";
                Complete=problem==null;
                History=mode+(Complete ? "核对通过" : "需检查。"+problem);
                Message=Complete ? null : mode+"需要检查。\n\n"+problem+"\n可打开「ACE 模式切换」查看故障诊断。";
            }
        }
        internal static LoginCheck DailyCheck(ComponentReport report,int start,bool settingsMatch,string driver,bool tray)
        {
            if(report.Busy || (report.Unknown && !report.OnlyDisabledServiceAccessDenied))
                return new LoginCheck(false,report.Summary+"，请在故障诊断中复核。");
            if(start==3) return new LoginCheck(false,"旧版日常设置仍为按需启动，请打开程序核对。");
            if(!settingsMatch) return new LoginCheck(false,"有组件的启动设置已变化，请打开程序核对。");
            string problem=Diagnose(false,start,driver,tray);
            return problem==null && report.OnlyDisabledServiceAccessDenied ?
                LoginCheck.Limited : new LoginCheck(false,problem);
        }
        private static LoginCheck Probe(bool ace)
        {
            try
            {
                int start;
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ACE-BOOT"))
                    start = key == null ? -1 : (int)key.GetValue("Start",-1);
                if (ace && InstallLocation.PausePending)
                    return new LoginCheck(true,"仍有暂存的组件设置，请重新核对 ACE 模式。");
                var report = ace ? null : ComponentReport.Inspect();
                using (var driver = new ServiceController("ACE-BOOT"))
                {
                    var status=driver.Status;
                    string state=status==ServiceControllerStatus.Running ? "运行中" :
                        status==ServiceControllerStatus.Stopped ? "已停止" : "未知";
                    bool tray=ClientInfo.InSession("ACE-Tray");
                    return ace ? new LoginCheck(true,Diagnose(true,start,state,tray)) :
                        DailyCheck(report,start,PausedSettingsMatch(),state,tray);
                }
            }
            catch (Exception) { return new LoginCheck(ace,"无法读取本次登录的 ACE 状态。"); }
        }
        internal static LoginCheck CheckUntilSettled(Func<LoginCheck> probe,Action wait)
        {
            for(int i=0;;i++)
            {
                var current=probe();
                // No verification claim for a denied read. Only retry a reportable issue.
                if(current==null || current.Message==null || i==12) return current;
                wait();
            }
        }
        internal static string VerifyAtLogin(string[] args)
        {
            var item = Parse(Prefix + String.Join(" ",args));
            if (item == null || !Same(Current(),item.Command) || item.Pending(BootTime())) return null;
            using (var gate = new Mutex(false,@"Local\LocalAceSwitch.Audit"))
            {
                try { if (!gate.WaitOne(0)) return null; }
                catch (AbandonedMutexException) { }
                try
                {
                    var check=CheckUntilSettled(
                        ()=>Same(Current(),item.Command) ? Probe(item.Ace) : null,
                        ()=>Thread.Sleep(2000));
                    if(check==null) return null;
                    using (var key = Registry.CurrentUser.OpenSubKey(Run,true))
                    {
                        if (key == null || !Same(key.GetValue(Name) as string,item.Command)) return null;
                        key.DeleteValue(Name,false);
                    }
                    Activity.Log("登录检查",check.History);
                    return check.Message;
                }
                finally { gate.ReleaseMutex(); }
            }
        }
    }
}
