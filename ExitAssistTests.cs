using System;
using System.ServiceProcess;
using System.Threading;
using System.ComponentModel;
using Inventory = LocalAceSwitch.ComponentReport.Inventory;

namespace LocalAceSwitch
{
    internal static class ExitAssistTests
    {
        private static void Check(bool ok, string name)
        {
            if (!ok) { Console.Error.WriteLine("FAIL " + name); Environment.Exit(1); }
        }

        internal static int Main()
        {
            var inventory = new Inventory();
            inventory.Process("ACE-Tray.exe",null);
            inventory.Service("ACE-BOOT",true,ServiceControllerStatus.Running);
            var tray = inventory.Report();
            Check(tray.CanPause && !Engine.Occupied.Contains("再点刷新"),"Do not require manual refresh or tray exit");
            inventory.Game(new GameInfo { Root=@"D:\Sample",Launcher=@"D:\Sample\Launcher.exe" });
            inventory.Process("Launcher.exe",@"D:\Sample\Launcher.exe");
            var playing = inventory.Report();
            var plan = new Plan(null);
            plan.Edits.Add(new Edit());
            Engine.CheckIdle(plan,playing);
            Check(playing.GameActive && !playing.CanPause && plan.Issues.Contains(Engine.Occupied),"do not skip game check");
            Console.WriteLine("PASS active game blocks daily, tray and stable driver do not");
            Check(ExitAssist.Available(Mode.Daily,plan,playing),"offer assist");
            plan.Check(false,"other issue");
            Check(!ExitAssist.Available(Mode.Daily,plan,playing),"never override other issues");
            var restoring = new Plan(null);
            Engine.CheckGame(restoring,playing);
            Check(Diagnostics.OnlyOccupied(restoring),"restore checks game activity");
            var services = new Inventory();
            services.Service("ACE-Service",false,ServiceControllerStatus.Running);
            Check(ExitAssist.State(Mode.Ace,services.Report()) == ExitResult.Ready &&
                ExitAssist.State(Mode.Daily,services.Report()) == ExitResult.Waiting, "target-aware checks");
            var denied = new Inventory { ServiceAccessDenied = true };
            denied.Service("test",false,null);
            var deniedPlan = new Plan(null);
            Engine.CheckIdle(deniedPlan,denied.Report());
            Check(deniedPlan.Issues.Contains(Engine.DeniedStatus) && !Diagnostics.OnlyOccupied(deniedPlan) &&
                ComponentReport.AccessDenied(new InvalidOperationException("",new Win32Exception(5))),"permission distinction");
            var unknown = new Inventory { GameUnknown = true }.Report();
            Check(ExitAssist.State(Mode.Ace,unknown) == ExitResult.Uncertain, "unverified game");
            var launcher = new ExitTarget { Pid=2 };
            var game = new ExitTarget { Pid=1, Game=true };
            var visible=new ExitTarget { Pid=3,Path=@"D:\Sample\Launcher.exe" };
            Check(ExitAssist.DisplayState(playing,new[]{visible})==ExitResult.Waiting,"verified launcher");
            Check(ExitAssist.DisplayState(playing,new[]{game,visible})==ExitResult.Uncertain,"never offer display exit during gameplay");
            Check(ExitAssist.DisplayState(playing,new[]{launcher})==ExitResult.Uncertain,"unmatched process cannot be closed");
            Check(ExitAssist.DisplayState(unknown,new[]{visible})==ExitResult.Uncertain &&
                ExitAssist.DisplayState(tray,new ExitTarget[0])==ExitResult.Ready,"unknown vs safe tray");
            Console.WriteLine("PASS display-only launcher review, unverified paths and game protection");
            int scans=0, calls=0;
            var shown=new[]{visible};
            Check(ExitAssist.RunDisplay(shown,shown,CancellationToken.None,()=>++scans<3?playing:tray,
                (item,token)=>{calls++; return item==visible;},s=>{},t=>false,1)==ExitResult.Ready &&
                calls==1 && scans==3,"one verified display request followed by an idle check");
            scans=0;
            Check(ExitAssist.RunDisplay(shown,shown,CancellationToken.None,()=>++scans==1?playing:unknown,
                (item,token)=>{throw new Exception("stale review");},s=>{},t=>false,1)==ExitResult.Uncertain,
                "unknown inventory must stop before sending");
            Check(ExitAssist.RunDisplay(shown,new[]{game},CancellationToken.None,()=>playing,
                (item,token)=>{throw new Exception();},s=>{},t=>false,1)==ExitResult.Uncertain,"unexpected game target");
            using(var revoked=new CancellationTokenSource())
            {
                revoked.Cancel();
                Check(ExitAssist.RunDisplay(shown,shown,revoked.Token,()=>{throw new Exception();},
                    (item,token)=>{throw new Exception();},s=>{},t=>false,1)==ExitResult.Cancelled,"cancel display exit");
            }
            scans=calls=0;
            var status=ExitAssist.Run(Mode.Daily,new[]{launcher,game,launcher},CancellationToken.None,
                () => ++scans < 3 ? playing : tray, item => { ++calls; return item.Pid == calls; },
                msg => {Check(!msg.Contains("未接受"),"game before launcher");},3000,1);
            Check(status==ExitResult.Ready && scans==3 && calls==2,"approved once only");
            calls=0;
            status=ExitAssist.Run(Mode.Daily,new[]{launcher},CancellationToken.None,
                () => playing, item => {calls++;return false;}, delegate {},45,1);
            Check(status==ExitResult.TimedOut && calls==1,"refused or minimized window");
            using(var cancel = new CancellationTokenSource())
            {
                status=ExitAssist.Run(Mode.Daily,new[]{game,launcher},cancel.Token,() => playing,
                    item => { cancel.Cancel(); return true; },delegate {throw new Exception();});
                Check(status==ExitResult.Cancelled,"stop between windows");
                status=ExitAssist.Run(Mode.Ace,new[]{game},cancel.Token,() => {throw new Exception();},
                    item => {throw new Exception();},delegate {});
                Check(status==ExitResult.Cancelled,"cancel before scan");
            }
            scans=0;
            status=ExitAssist.Run(Mode.Daily,new ExitTarget[0],CancellationToken.None,
                () => ++scans == 1 ? playing : unknown,item => {throw new Exception();},delegate {},3000,1);
            Check(status==ExitResult.Uncertain,"no selection waits and stops on unknown");
            status=ExitAssist.Run(Mode.Daily,new[]{launcher},CancellationToken.None,() => denied.Report(),
                item => {throw new Exception();},delegate {});
            Check(status==ExitResult.Uncertain,"no request on access error");
            var separate=new ExitTarget { Pid=10,Name="鸣潮",Special=true,Tray=true };
            calls=scans=0;
            status=ExitAssist.Run(Mode.Daily,new[]{separate},CancellationToken.None,
                () => {scans++;return tray;},item=>{calls++;return true;},delegate {},3000,1,item=>calls==0);
            Check(status==ExitResult.Ready && calls==1 && scans==2,"launcher installed on another drive exits and is rechecked");
            calls=0;
            status=ExitAssist.Run(Mode.Daily,new[]{separate},CancellationToken.None,
                () => tray,item=>{calls++;return false;},delegate {},45,1,item=>true);
            Check(status==ExitResult.TimedOut && calls==1,"declining a menu action cannot fall back to forced exit");
            status=ExitAssist.Run(Mode.Daily,new[]{separate},CancellationToken.None,
                () => tray,item=>{throw new Exception();},delegate {},3000,1,item=>false);
            Check(status==ExitResult.Ready,"already closed launcher");
            status=ExitAssist.Run(Mode.Daily,new[]{separate},CancellationToken.None,
                () => unknown,item=>{throw new Exception();},delegate {},3000,1,item=>true);
            Check(status==ExitResult.Uncertain,"no new request on uncertain inspection");
            Console.WriteLine("PASS permissions, confirmation scope, refusal, cancellation, wait, timeout and recheck");
            return 0;
        }
    }
}
