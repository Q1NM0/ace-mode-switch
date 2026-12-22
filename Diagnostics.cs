using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;

namespace LocalAceSwitch
{
    internal enum TrayTone { Loading, Daily, Ace, Warning }

    // Summarise only the observed snapshot. Previewing the other mode must
    // never change the tray icon or turn ordinary game activity into a fault.
    internal sealed class Diagnostics
    {
        internal readonly List<string> Problems = new List<string>();
        internal readonly List<string> Advice = new List<string>();
        internal bool PermissionIssue;
        internal Edit[] Differences = new Edit[0];
        internal string DifferenceSummary;
        // Compare verified settings with the last successful mode. A transfer
        // between Run and PausedGames, and a backup write, are derived changes.
        // Never infer the previous mode from the selected radio button, a log
        // message, a service's running state or an unverified registration.
        private static Edit[] CompareLastMode(Snapshot s)
        {
            if(!s.LastApplied.HasValue) return new Edit[0];
            var plan=s.For(s.LastApplied.Value);
            if(plan.Issues.Any(x=>x.Contains("权限不足"))) return new Edit[0];
            return plan.Edits.Where(e=>!e.GameTransfer && e.Slot!=null &&
                (e.Slot.Service!=null || e.Slot.Name=="ACE-Tray")).ToArray();
        }
        private static string Summary(Snapshot s,int count)
        {
            return "与上次选择的"+Engine.Name(s.LastApplied.Value)+"相比，"+count+" 项启动设置不一致";
        }
        // Build from a small set of facts. The ordinary report, raw errors and
        // duplicate evidence can contain paths, account names or local commands.
        internal static string SupportReport(Snapshot s,bool retained,bool recordError)
        {
            var lines=new List<string> { "ACE 模式切换 "+typeof(Diagnostics).Assembly.GetName().Version.ToString(3)+"　故障诊断" };
            lines.Add("显示恢复　"+(recordError ? "记录无法读取" : retained ? "有待恢复记录" : "无待恢复记录"));
            if(s==null) lines.Add("未能完成检查，请核对数据盘、访问权限和安装位置。");
            else
            {
                lines.Add("配置　"+(s.Saved==Mode.Daily ? "日常模式" : s.Saved==Mode.Ace ? "ACE 模式" : "未匹配预设")+
                    (s.Waiting ? "，待重启" : ""));
                var differences=CompareLastMode(s);
                if(differences.Length>0) lines.Add(Summary(s,differences.Length));
                lines.Add("预启动驱动　"+(!s.DriverFile ? "文件缺失或不可读" :
                    s.Driver=="运行中" || s.Driver=="已停止" ? s.Driver : "状态未知"));
                lines.Add("ACE 托盘　"+(!s.TrayFile ? "文件缺失或不可读" :
                    s.Tray=="运行中" || s.Tray=="未运行" ? s.Tray : "状态未知"));
                if(!s.Helper) lines.Add("登录助手缺失或不可读");
                if(s.AccessDenied || s.UnreadableFiles.Count!=0) lines.Add("配置或文件读取受限");
                if(s.Duplicates!=null && s.Duplicates.Warning) lines.Add("安装记录需复核");
                lines.Add("极简启动　"+(s.MinimalStartup ? "已开启" : "未开启"));
                var c=s.Components;
                lines.Add("游戏占用　"+(c==null || c.GameUncertain ? "无法核实" : !c.GameActive ? "未检测到" :
                    "游戏相关进程 "+c.GameProcesses+"，其中已识别启动器进程 "+c.TrayClientProcesses));
                if(c==null) lines.Add("组件状态不可用");
                else
                {
                    lines.Add("识别规则 R"+c.RuleRevision+"　"+(c.Busy ? "有活动项" : "未发现活动")+
                        (c.Unknown ? "，部分状态未知" : ""));
                    if(c.ServiceAccessDenied) lines.Add("服务或驱动查询被拒绝");
                    if(!String.IsNullOrEmpty(c.SupportDetails)) lines.Add(c.SupportDetails);
                }
                if(s.Daily.CoverageWarning) lines.Add("组件登记检查未通过");
                lines.Add("缺失且已停止 "+s.Daily.InactiveMissing.Length+" 项，残留登记 "+s.Daily.ResidualMissing.Length+" 项");
                lines.Add("待检查项目　日常 "+s.Daily.Issues.Count+" 项，ACE "+s.Ace.Issues.Count+" 项");
            }
            return String.Join("\r\n",lines);
        }
        internal static bool OnlyOccupied(Plan plan)
        {
            return plan.Issues.Count == 1 && plan.Issues[0] == Engine.Occupied;
        }
        internal static string Detail(Snapshot snapshot, string issue)
        {
            foreach (string file in snapshot.UnreadableFiles)
                if ((issue.StartsWith("未找到 ",StringComparison.Ordinal) && issue.EndsWith(file,StringComparison.OrdinalIgnoreCase)) ||
                    (file == "ModeLogin.exe" && issue.Contains("缺少登录检查助手")))
                    return file + " 目前无法读取，请核对文件和访问权限。";
            return issue;
        }
        internal TrayTone Tone;
        internal bool Warning { get { return Tone == TrayTone.Warning; } }
        internal string Heading
        {
            get { return Problems.Count > 0 ? "有 " + Problems.Count + " 项需要核对" :
                Warning ? "等待重启核对" : "未发现需要处理的问题"; }
        }
        private void Add(string problem, string advice)
        {
            if (!Problems.Contains(problem)) Problems.Add(problem);
            if (!String.IsNullOrWhiteSpace(advice) && !Advice.Contains(advice)) Advice.Add(advice);
        }
        internal static bool Elevated()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception) { return false; }
        }
        internal static string ReadFailure(Exception error)
        {
            return Engine.PermissionFailure(error)
                ? "没有权限读取配置。请通过已安装的快捷方式重新打开，确认管理员授权，并检查当前账户的数据目录访问权限。"
                : "读取配置失败。请确认数据盘可用，再刷新状态。若仍失败，请保留备份并检查本工具的安装。\n" + error.Message;
        }

        internal static Diagnostics Review(Snapshot state, bool elevated)
        {
            var d = new Diagnostics();
            var issues = state.Daily.Issues.Concat(state.Ace.Issues).Distinct().ToList();
            d.PermissionIssue = !elevated || state.AccessDenied || issues.Any(s => s.Contains("权限不足"));
            if (d.PermissionIssue) d.Add(!elevated ? "未取得管理员权限" : "部分项目拒绝访问",
                "请从已安装的快捷方式打开，确认管理员授权，并检查当前账户的数据目录权限。");
            if (state.UnreadableFiles.Count > 0) d.Add("无法读取 " + String.Join("、",state.UnreadableFiles),
                "确认安装目录可访问后重新诊断。");
            if (!state.Helper && !state.UnreadableFiles.Contains("ModeLogin.exe"))
                d.Add("登录检查助手缺失","用本工具的正式安装包修复安装，保留原数据目录。");
            var missing = new List<string>();
            if (!state.DriverFile && !state.UnreadableFiles.Contains("ACE-BOOT.sys")) missing.Add("预启动驱动");
            if (!state.TrayFile && !state.UnreadableFiles.Contains("ACE-Tray.exe")) missing.Add("托盘程序");
            if (missing.Count > 0)
                d.Add("未找到 ACE " + String.Join("、",missing),"如需使用 ACE 模式，请在游戏官方客户端检查或修复游戏文件。");
            if (state.Duplicates.Warning)
                d.Add(state.Duplicates.Summary,"请核对下方安装记录和路径，再通过官方客户端确认安装版本。");
            if (state.Daily.CoverageWarning)
                d.Add("部分组件登记无法核实","请查看下方的组件明细，核对文件和安装位置后重新诊断。");
            if (state.Components == null || state.Components.Unknown)
                d.Add("部分组件状态未知",state.Components != null && state.Components.ServiceAccessDenied ?
                    Engine.DeniedStatus : "请查看组件明细并刷新。状态未知不代表游戏正在运行。");
            d.Differences=CompareLastMode(state);
            if(d.Differences.Length>0)
            {
                d.DifferenceSummary=Summary(state,d.Differences.Length);
                d.Add(d.DifferenceSummary,"请核对下方差异。若需恢复上次模式，请在首页选择该模式，预览后再确认。");
            }
            else if (state.LegacyDaily)
                d.Add("仍在使用旧版日常配置",state.Hint);
            else if (!state.Saved.HasValue && issues.Count == 0)
                d.Add("启动配置与两种预设都不一致","选择模式查看变更预览。若使用了自定义配置，可以保留现状。");
            else if (state.Waiting)
                d.Advice.Add("请先保存工作，重启并登录后再核对。");
            else if (state.Saved.HasValue && state.Helper && state.DriverFile && state.TrayFile &&
                     state.Components != null && !state.Components.Unknown)
            {
                if (state.Saved == Mode.Daily && (state.Components.Busy || state.Driver != "已停止" || state.Tray != "未运行"))
                    d.Add("日常模式仍有活动项或状态不明",state.Components.GameActive ?
                        "请在游戏和启动器正常退出后刷新。" : "无需手动退出 ACE 托盘。保存工作，重启后再核对。");
                if (state.Saved == Mode.Ace && state.Driver != "运行中")
                    d.Add("ACE 预启动驱动未正常运行","请先确认是否已经重启，再通过游戏官方客户端检查安装。");
                if (state.Saved == Mode.Ace && state.Tray != "运行中" && state.Audit == null)
                    d.Add("ACE 托盘未运行","请在下次登录后复查托盘状态。");
            }
            if (issues.Any(s => s != Engine.Occupied && s != Engine.DeniedStatus && s != Engine.UnknownUse && !s.Contains("权限不足") &&
                !s.Contains("缺少登录检查助手") && !s.StartsWith("未找到 ",StringComparison.Ordinal)))
                d.Add("模式配置检查未通过","请按下方的具体原因核对配置，再刷新状态。");
            if (d.Problems.Count == 0 && !state.Waiting && state.Attention)
                d.Add("当前配置需要核对",state.Hint);
            d.Tone = d.Problems.Count > 0 || state.Waiting ? TrayTone.Warning :
                state.Saved == Mode.Ace ? TrayTone.Ace : TrayTone.Daily;
            return d;
        }
    }
}
