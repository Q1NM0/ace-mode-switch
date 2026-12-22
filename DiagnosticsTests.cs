using System;
using System.Drawing;
using System.Linq;

namespace LocalAceSwitch
{
    internal static class DiagnosticsTests
    {
        private static int count;
        private static void Check(bool ok, string label)
        {
            if (!ok) { Console.Error.WriteLine("FAIL "+label); throw new Exception(label); }
            count++;
        }
        private static Snapshot Sample(bool ace)
        {
            var s = new Snapshot {
                Daily = new Plan(new SystemStore()), Ace = new Plan(new SystemStore()),
                Components = new ComponentReport { Busy = ace },
                Driver = ace ? "运行中" : "已停止", Tray = ace ? "运行中" : "未运行",
                Helper = true, DriverFile = true, TrayFile = true, Duplicates = new DuplicateReport()
            };
            (ace ? s.Daily : s.Ace).Edits.Add(new Edit());
            return s;
        }
        private static void CheckLastMode()
        {
            var s=Sample(false);
            var boot=new Edit { Slot=new Slot { Service="ACE-BOOT",Name="Start" },
                Before=Setting.From(1), After=Setting.From(4) };
            var tray=new Edit { Slot=new Slot { Name="ACE-Tray",Path=@"Software\Microsoft\Windows\CurrentVersion\Run" },
                Before=Setting.From(@"D:\Users\Secret\ACE-Tray.exe"), After=Setting.From(null) };
            s.Daily.Edits.Add(boot);
            s.Daily.Edits.Add(tray);
            s.Daily.Edits.Add(new Edit { Slot=new Slot {Name="TrayCommand"} });
            s.Daily.Edits.Add(new Edit { Slot=new Slot {Name="PausedComponents"} });
            s.Daily.Edits.Add(new Edit { Slot=new Slot {Name="LocalAceSwitch.China"},GameTransfer=true });
            Check(!Diagnostics.Review(s,true).Problems.Any(x=>x.Contains("上次")),"no baseline on legacy machines");
            s.LastApplied=Mode.Daily;
            var warning=Diagnostics.Review(s,true);
            Check(warning.Problems.Count==1 && warning.Warning &&
                warning.Problems[0].Contains("上次") && warning.Problems[0].Contains("日常模式") &&
                warning.Problems[0].Contains("2 项"),"verified last mode should identify only the two startup differences");
            Check(s.Daily.Edits.Count==5 && s.Daily.Edits[0]==boot && s.Daily.Edits[1]==tray &&
                Object.Equals(boot.Before.Data,1),"checking must not change the plan");
            var support=Diagnostics.SupportReport(s,false,false);
            Check(support.Contains("日常模式") && support.Contains("2 项") && !support.Contains("Secret") &&
                !support.Contains(@"D:\"),"startup differences should be safe to share");
            s.LegacyDaily=true;
            boot.Before=Setting.From(3);
            Check(Diagnostics.Review(s,true).Differences.Contains(boot),"verified last mode should also detect a changed manual-start driver");
            s.LegacyDaily=false;
            s.Daily.Edits.Clear();
            Check(!Diagnostics.Review(s,true).Warning,"cleared drift on refresh");
            s.LastApplied=Mode.Ace;
            s.Ace.Edits.Clear();
            s.Ace.Edits.Add(new Edit { Slot=new Slot {Service="ACE-BOOT",Name="Start"},
                Before=Setting.From(4), After=Setting.From(1) });
            Check(Diagnostics.Review(s,true).Problems.Any(x=>x.Contains("上次") && x.Contains("ACE 模式")),
                "matching the other preset does not erase evidence of a change");
            s.Ace.Edits.Clear();
            s.Ace.Issues.Add("权限不足");
            Check(!Diagnostics.Review(s,true).Problems.Any(x=>x.Contains("上次")),"unreadable is not drift");
        }
        private static void Main()
        {
            CheckLastMode();
            var s = Sample(false);
            var data=new ComponentReport.Inventory();
            data.UnreadableStatus("AntiCheatExpert Protection",false,272,4,new UnauthorizedAccessException("SecretName"));
            data.Service(@"D:\Users\SecretName",false,null);
            s.Components=data.Report();
            s.Components.Detail=s.Components.Discovery=s.Duplicates.Summary=s.Tray="SecretName";
            s.Daily.Issues.Add(@"D:\Users\SecretName");
            string report=Diagnostics.SupportReport(s,false,false);
            Check(report.Contains("AntiCheatExpert Protection") && report.Contains("拒绝访问") &&
                !report.Contains("SecretName") && !report.Contains("D:\\"),"Runtime report privacy");
            Check(Diagnostics.SupportReport(null,false,true).Contains("未能完成检查"),"Unavailable snapshot");
            s.Components.GameUncertain=true;
            Check(Diagnostics.SupportReport(s,false,false).Contains("游戏占用　无法核实"),"Report must explain uncertain occupancy");
            s.Components.GameUncertain=false;
            s.Components.GameActive=true;
            s.Components.GameProcesses=3;
            s.Components.TrayClientProcesses=2;
            var busyReport=Diagnostics.SupportReport(s,false,false);
            Check(busyReport.Contains("游戏相关进程 3") && busyReport.Contains("已识别启动器进程 2") &&
                busyReport.Contains("极简启动") && !busyReport.Contains("SecretName"),"Report needs safe counts only");
            s=Sample(false);
            Check(Diagnostics.Review(s,true).Tone == TrayTone.Daily,"daily color");
            s.Daily.InactiveMissing = new[]{"old1","old2","old3","old4"};
            Check(!Diagnostics.Review(s,true).Warning,"stale registrations must not warn");
            s.Daily.CoverageWarning = true;
            Check(Diagnostics.Review(s,true).Tone == TrayTone.Warning,"mixed coverage");
            s = Sample(true);
            s.Daily.Check(false,Engine.Occupied);
            Check(Diagnostics.OnlyOccupied(s.Daily) && s.Report().Contains("暂有占用"),"ordinary activity not a configuration fault");
            Check(Diagnostics.Review(s,true).Tone == TrayTone.Ace,"normal in-game activity");
            s.Components.Unknown = true;
            Check(Diagnostics.Review(s,true).Warning,"unknown");
            s = Sample(false);
            s.Components.Busy = true;
            Check(Diagnostics.Review(s,true).Warning,"unexpected activity");
            s.Components.Busy = false;
            s.Duplicates.Warning = true;
            s.Duplicates.Summary = "需要复核安装";
            Check(Diagnostics.Review(s,true).Problems.Contains(s.Duplicates.Summary),"duplicates");
            s = Sample(true);
            s.Helper = false;
            Check(Diagnostics.Review(s,true).Advice.Any(a=>a.Contains("安装包")),"missing helper");
            s = Sample(false);
            s.DriverFile = false;
            Check(Diagnostics.Review(s,true).Advice.Any(a=>a.Contains("官方客户端")),"missing file");
            s.AccessDenied = true;
            s.UnreadableFiles.Add("ACE-BOOT.sys");
            Check(Diagnostics.Detail(s,@"未找到 C:\Example\ACE-BOOT.sys").Contains("无法读取"),"permission detail");
            Check(s.ReportWithStatus("需复核").Contains("需复核"),"diagnostic report status");
            var result = Diagnostics.Review(s,true);
            Check(result.PermissionIssue && result.Problems.Any(x=>x.Contains("无法读取")) &&
                result.Problems.All(x=>!x.Contains("未找到")),"access denied is distinct from not found");
            Check(Diagnostics.ReadFailure(new Exception("test",new UnauthorizedAccessException())).Contains("管理员"),"nested access failure");
            s = Sample(false);
            Check(Diagnostics.Review(s,false).PermissionIssue,"limited rights");
            s.Daily.Edits.Add(new Edit());
            Check(Diagnostics.Review(s,true).Warning,"custom state");
            s = Sample(false);
            s.Ace.Check(false,"自启冲突");
            Check(Diagnostics.Review(s,true).Warning,"configuration issue");
            foreach (TrayTone tone in Enum.GetValues(typeof(TrayTone)))
            using (Icon icon = TrayArtwork.Create(tone))
            using (Bitmap bmp = icon.ToBitmap())
            {
                Color c = bmp.GetPixel(8,16);
                Check(c.A > 200 && (tone == TrayTone.Warning ? c.R > 220 && c.G > 180 && c.B < 100 :
                    tone == TrayTone.Ace ? c.B > c.G && c.G > c.R :
                    tone != TrayTone.Daily || c.G > c.B && c.G > c.R),"icon pixels " + tone);
            }
            Console.WriteLine("PASS " + count + " diagnostics and native icon checks");
        }
    }
}
