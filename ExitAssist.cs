using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace LocalAceSwitch
{
    internal enum ExitResult { Ready, Waiting, Uncertain, TimedOut, Cancelled }

    // This worker never applies a plan. A fresh full inspection and the normal
    // confirmation dialog are still required after the last window disappears.
    internal static class ExitAssist
    {
        internal static ExitResult State(Mode target, ComponentReport report)
        {
            if (report == null || report.GameUncertain || (target == Mode.Daily && report.Unknown))
                return ExitResult.Uncertain;
            if (report.GameActive || (target == Mode.Daily && !report.CanPause)) return ExitResult.Waiting;
            return ExitResult.Ready;
        }

        internal static ExitResult DisplayState(ComponentReport report,IEnumerable<ExitTarget> targets)
        {
            var state=State(Mode.Ace,report);
            if(state!=ExitResult.Waiting) return state;
            // An active match cannot be distinguished from a game menu. Leave both alone.
            var clients=targets.ToList();
            if(clients.Count==0 || clients.Any(t=>t.Game || t.Shared || t.Pid<=0 || String.IsNullOrEmpty(t.Path)))
                return ExitResult.Uncertain;
            int known=clients.Select(t=>t.Path).Distinct(StringComparer.OrdinalIgnoreCase).Sum(p=>report.CountAt(p));
            return known>0 && known==report.GameProcesses ? ExitResult.Waiting : ExitResult.Uncertain;
        }

        internal static ExitResult RunDisplay(IList<ExitTarget> choices,IList<ExitTarget> approved,
            CancellationToken stop,Func<ComponentReport> inspect,Func<ExitTarget,CancellationToken,bool> request,
            Action<string> progress,Func<ExitTarget,bool> platformOpen,int intervalMs=1800)
        {
            if(approved.Count==0 || approved.Any(t=>!choices.Contains(t) || t.Game || t.Shared))
                return ExitResult.Uncertain;
            using(var requests=CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                requests.CancelAfter(30000);
                return Run(Mode.Ace,approved,stop,delegate {
                    var now=inspect();
                    return DisplayState(now,choices)==ExitResult.Uncertain ? null : now;
                },target=>{
                    if(requests.IsCancellationRequested) return false;
                    var live=inspect();
                    return DisplayState(live,choices)==ExitResult.Waiting && live.CountAt(target.Path)>0 &&
                        request(target,requests.Token);
                },progress,30000,intervalMs,platformOpen);
            }
        }

        internal static bool Available(Mode target, Plan plan, ComponentReport report)
        {
            return plan != null && plan.Edits.Count != 0 && Diagnostics.OnlyOccupied(plan) &&
                State(target,report) == ExitResult.Waiting;
        }

        internal static string Remaining(ComponentReport report, Mode target)
        {
            if (report.GameActive && report.TrayClientProcesses == report.GameProcesses)
                return "启动器仍在运行。若弹出确认框，请在启动器内处理。";
            if (report.GameActive)
                return "仍有 " + report.GameProcesses + " 个游戏相关进程。请留意程序的退出确认。";
            if (target == Mode.Daily && report.OtherActive > 0)
                return "等待 " + report.OtherActive + " 个组件自行结束。无需手动退出 ACE 托盘。";
            return "正在复查运行状态…";
        }

        internal static ExitResult Run(Mode target, IEnumerable<ExitTarget> approved, CancellationToken stop,
            Func<ComponentReport> inspect, Func<ExitTarget,bool> request, Action<string> update,
            int timeoutMs = 30000, int intervalMs = 1800, Func<ExitTarget,bool> platformOpen = null)
        {
            var timer = Stopwatch.StartNew();
            bool first = true;
            int refused = 0;
            var requested = approved.ToList();
            var platforms = requested.Where(x => x.Shared).ToList();
            var dedicated = requested.Where(x=>x.Special).ToList();
            if (dedicated.Any(x=>x.Shared || x.Game || !x.Tray || platformOpen==null))
                return ExitResult.Uncertain;
            if (platforms.Count>1 || (platforms.Count>0 && (platformOpen==null || target!=Mode.Daily ||
                !platforms[0].Tray || platforms[0].Game))) return ExitResult.Uncertain;
            bool sharedSent=false;
            var refusedTrays = new List<ExitTarget>();
            while (!stop.IsCancellationRequested)
            {
                var current = inspect();
                if (stop.IsCancellationRequested) return ExitResult.Cancelled;
                var state = State(target,current);
                if (state==ExitResult.Uncertain) return state;
                var shared=platforms.SingleOrDefault();
                bool platformActive=shared!=null && platformOpen(shared);
                var running=dedicated.Where(x=>platformOpen(x)).ToList();
                if (state==ExitResult.Ready && !platformActive && running.Count==0) return state;
                if (timer.ElapsedMilliseconds >= timeoutMs) return ExitResult.TimedOut;
                if (first)
                {
                    // Never close a replacement window or an application that appeared later.
                    var sent = new HashSet<int>();
                    foreach (var item in requested.Where(x => !x.Shared).OrderByDescending(x => x.Game))
                    {
                        if (item.Special ? !running.Contains(item) : !current.GameActive) continue;
                        if (stop.IsCancellationRequested) return ExitResult.Cancelled;
                        if (timer.ElapsedMilliseconds >= timeoutMs) return ExitResult.TimedOut;
                        if (sent.Add(item.Pid) && !request(item))
                        {
                            if (item.Tray) refusedTrays.Add(item);
                            else refused++;
                        }
                    }
                }
                first = false;
                // A shared platform might still be needed for a running game.
                if (platformActive && !sharedSent && !current.GameActive && running.Count==0)
                {
                    if (stop.IsCancellationRequested) return ExitResult.Cancelled;
                    sharedSent=true;
                    if (!request(shared)) refusedTrays.Add(shared);
                }
                if (stop.IsCancellationRequested) return ExitResult.Cancelled;
                int left = timeoutMs - (int)timer.ElapsedMilliseconds;
                if (left <= 0) return ExitResult.TimedOut;
                var refusedItem=refusedTrays.FirstOrDefault(t=>t.Shared ? platformActive :
                    t.Special ? running.Contains(t) : current.CountAt(t.Path)>0);
                update((refusedItem!=null ? "未确认托盘菜单退出，请手动退出 " + refusedItem.Name + "。" :
                    running.Count>0 && !current.GameActive ? "正在等待 "+running[0].Name+" 启动器退出，请留意确认框。" :
                    platformActive && !current.GameActive ? "正在等待 WeGame 退出，请留意确认框。" :
                    (refused == 0 ? "" : "有窗口未接受请求。") + Remaining(current,target)) +
                    "  " + ((left + 999) / 1000) + " 秒");
                if (stop.WaitHandle.WaitOne(Math.Min(intervalMs,left))) return ExitResult.Cancelled;
            }
            return ExitResult.Cancelled;
        }
    }
}
