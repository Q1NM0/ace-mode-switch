using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace LocalAceSwitch
{
    // Synthetic registration, process and menu inputs. Never open a live tray menu here.
    internal static class LauncherTrayTests
    {
        private static void Check(bool ok,string reason)
        {
            if (!ok) { Console.Error.WriteLine("FAIL " + reason); Environment.Exit(1); }
        }
        private static ExitTarget Owner(string path)
        {
            return new ExitTarget { Name="无畏契约",Pid=43,Path=path,Started=100,Window=new IntPtr(42),Tray=true,Icon=3,Protocol=TrayProtocol.Electron };
        }
        private static void CheckAdapters()
        {
            const string title="示例星球";
            const string file="OrbitStarter.exe";
            const string publisher="Example Games Ltd.";
            const string product="Orbit Desktop";
            const string label="退出示例星球启动器";
            const string line="client|示例星球|OrbitStarter.exe|Orbit Desktop|Example Games Ltd.|qt|退出示例星球启动器";
            var game=new GameInfo { Name=title, Root=@"F:\游戏\星球",
                Evidence=@"F:\游戏\星球\Win64\AntiCheatExpert\ACE-Setup64.exe" };
            var games=new List<GameInfo>{game};
            var path=game.Root+@"\Launcher\"+file;
            Check(ExitWindows.Candidates(games,new[]{path}).Count==0,"not built in");
            foreach (var bad in new[]{line.Replace(file,@"..\Other.exe"),line.Replace(file,"cmd.exe"),
                line.Replace(file,"WeGameLauncher.exe"),line.Replace(file,"ACE-Launcher.exe"),
                line.Replace(file,"GuardStarter.exe"),line.Replace(file,"GameCenterLauncher.exe"),
                line.Replace(file,"*.exe"),line.Replace("qt","postmessage"),line.Replace("qt","https://example.invalid"),
                line.Replace(label,"退出登录"),line.Replace(label,"进入游戏"),line.Replace(label,"退出其他游戏启动器"),
                line.Replace(publisher,"*"),line.Replace("client","platform"),line.Replace(title,"示例\u202E星球")})
            {
                try { LauncherRules.Parse(1,new[]{bad}); Check(false,"accepted unsafe data"); }
                catch (System.IO.InvalidDataException) { }
            }
            try { LauncherRules.Parse(1,new[]{line,line.Replace(label,"退出")}); Check(false,"duplicate adapter"); }
            catch (System.IO.InvalidDataException) { }
            var rules=LauncherRules.Parse(1,new[]{line});
            LauncherRules.Publish(rules);
            var item=ExitWindows.Candidates(games,new[]{path,@"F:\其他\"+file}).Single();
            Check(item.OnlineOnly && item.Tray && item.Path==path,"new launcher in own game only");
            LauncherRules.Entry entry; bool extra;
            Check(!ExitWindows.MatchDedicated(item,product,file,"Bad Publisher",TrayProtocol.Qt,out entry,out extra) &&
                !ExitWindows.MatchDedicated(item,product,"wrong.exe",publisher,TrayProtocol.Qt,out entry,out extra) &&
                !ExitWindows.MatchDedicated(item,"Wrong Product",file,publisher,TrayProtocol.Qt,out entry,out extra) &&
                !ExitWindows.MatchDedicated(item,product,file,publisher,TrayProtocol.Native,out entry,out extra),"identity mismatch");
            Check(ExitWindows.MatchDedicated(item,product,file,publisher,TrayProtocol.Qt,out entry,out extra) &&
                extra && entry!=null,"exact match");
            var picked=Owner(path);
            picked.Name=title; picked.Adapter=entry; picked.Protocol=TrayProtocol.Qt; picked.OnlineOnly=true;
            Check(LauncherTray.Accepts(picked,label) && !LauncherTray.Accepts(picked,"退出") &&
                !LauncherTray.Accepts(picked,"退出登录") && !LauncherTray.Accepts(picked,"退出无畏契约登录器"),
                "only the specific approved menu");
            LauncherRules.Publish(LauncherRules.Parse(2,new[]{"builtin"}));
            Check(!ExitWindows.SameWindow(picked,picked) && !LauncherTray.Accepts(picked,label) &&
                ExitWindows.Candidates(games,new[]{path}).Count==0,"revocation while user was reviewing the list");
            LauncherRules.Publish(LauncherRules.BuiltIn);
            Console.WriteLine("PASS supplemental launcher identity, consent binding, menu constraints and withdrawal");
        }
        private static void Dedicated(string title,string file,string product,string original,string signer,
            TrayProtocol protocol,string exit)
        {
            var item=new ExitTarget {Path=@"E:\Launcher\"+file,Name=title,Tray=true,Special=true,
                Pid=37,Icon=1,Started=10,Window=new IntPtr(45),Protocol=protocol};
            Check(!LauncherTray.Accepts(item,exit),"unverified profile cannot select a menu item");
            bool extra;
            LauncherRules.Entry entry;
            Check(ExitWindows.MatchDedicated(item,product,original,signer,protocol,out entry,out extra) &&
                item.Profile.Name==title &&
                !extra && entry==null && LauncherTray.Accepts(item,exit) && LauncherTray.Accepts(item,"退出"),
                title+" dedicated launcher");
            foreach(var label in new[]{"退出登录","退出账号","退出游戏","Exit Game","Log Out","Sign Out","Quit...","退出 "})
                Check(!LauncherTray.Accepts(item,label),"unsafe menu "+label);
            Check(!ExitWindows.MatchDedicated(item,product,original,signer+" X",protocol,out entry,out extra) &&
                !ExitWindows.MatchDedicated(item,product,file,signer,protocol,out entry,out extra) &&
                !ExitWindows.MatchDedicated(item,product,null,signer,protocol,out entry,out extra) &&
                !ExitWindows.MatchDedicated(item,"other",original,signer,protocol,out entry,out extra) &&
                !ExitWindows.MatchDedicated(item,product,original,signer,TrayProtocol.Native,out entry,out extra),
                title+" mismatched identity");
            Check(!ExitWindows.DistinctLaunchers(new List<ExitTarget>{item,item}).Any(),"ambiguous tray owner");
            item.Special=false;
            Check(!ExitWindows.MatchDedicated(item,product,original,signer,protocol,out entry,out extra),"generic filename gate");
            item.Special=true;
            item.Shared=true;
            Check(!LauncherTray.Accepts(item,exit),"no platform dispatch");
            item.Shared=false;
            item.Path=@"E:\Other\"+file;
            item.Game=true;
            Check(!LauncherTray.Accepts(item,exit),"no game dispatch");
            item.Game=false;
            foreach(var root in new[]{@"E:\Steam\client\",@"E:\AntiCheatExpert\",@"E:\SGuard\"})
            {
                item.Path=root+file;
                Check(!ExitWindows.MatchDedicated(item,product,original,signer,protocol,out entry,out extra) &&
                    ExitWindows.Candidates(new List<GameInfo>(),new[]{item.Path}).Count==0,"excluded path "+root);
            }
        }
        private static void CheckProfiles()
        {
            const string source="strinova|qt|StrinovaLauncher.exe|StrinovaLauncherGUI.exe|Strinova Launcher|Shenzhen iDreamsky Technology Company Limited|uninstall.exe|uninstall.exe|Strinova uninstaller|退出启动器,Exit Launcher";
            const string path=@"F:\游戏\Strinova\StrinovaLauncher.exe";
            var game=new GameInfo{Name="Strinova",Root=@"F:\游戏\Strinova",Launcher=path,
                Evidence=@"F:\游戏\Strinova\AntiCheatExpert\ACE-GameInfo.dat"};
            var games=new List<GameInfo>{game};
            foreach(string bad in new[]{
                source.Replace("strinova|","other|"),
                source.Replace("|qt|","|winforms|"),
                source.Replace("|qt|","|native|"),
                source.Replace("StrinovaLauncher.exe","StrinovaGame.exe"),
                source.Replace("StrinovaLauncher.exe","wegame.exe"),
                source.Replace("StrinovaLauncher.exe","ACE.exe"),
                source.Replace("StrinovaLauncher.exe","StrinovaUpdater.exe"),
                source.Replace("StrinovaLauncher.exe",@"..\StrinovaLauncher.exe"),
                source.Replace("StrinovaLauncher.exe","StrinovaLauncher.exe.exe"),
                source.Replace("StrinovaLauncher.exe","Strinova*.exe"),
                source.Replace("StrinovaLauncherGUI.exe","svchost.exe"),
                source.Replace("Strinova Launcher|","Steam|"),
                source.Replace("uninstall.exe","cmd.exe"),
                source.Replace("uninstall.exe","StrinovaLauncher.exe"),
                source.Replace("uninstall.exe","-"),
                source.Replace("Strinova uninstaller"," "),
                source.Replace("iDreamsky","Other"),
                source.Replace("iDreamsky","iDreamsky X"),
                source.Replace("退出启动器","退出登录"),
                source.Replace("退出启动器","退出游戏"),
                source.Replace("退出启动器","Exit Launcher"),
                source.Replace("Exit Launcher","Exit\u202E Launcher"),
                source.Replace("Exit Launcher","https://example.invalid"),
                source.Replace("Exit Launcher",""),
                source+"|other"
            })
            {
                try { LauncherProfiles.Parse(2,new[]{bad}); Check(false,"unsafe profile accepted"); }
                catch (System.IO.InvalidDataException) { }
            }
            foreach(string[] bad in new[]{new[]{source,source.Replace("退出启动器","退出")},
                new[]{source,"none"},new[]{"builtin",source},new string[0]})
            {
                try { LauncherProfiles.Parse(2,bad); Check(false,"malformed profile set"); }
                catch (System.IO.InvalidDataException) { }
            }
            const string kuro="wuthering-cn|winforms|WuWa.exe|launcher_main.dll|鸣潮|广州库洛科技有限公司|launcher_main.dll|launcher_main.dll|鸣潮|退出";
            try { LauncherProfiles.Parse(2,new[]{kuro}); Check(false,"unqualified game executable"); }
            catch (System.IO.InvalidDataException) { }
            var next=LauncherProfiles.Parse(2,new[]{source});
            LauncherProfiles.Publish(next);
            var item=ExitWindows.Candidates(games,new[]{path}).Single(x=>x.Path==path);
            Check(item.Special && item.Tray,"special target wins over generic launcher");
            item.Protocol=TrayProtocol.Qt; item.Pid=5; item.Window=new IntPtr(9); item.Started=77;
            LauncherRules.Entry adapter;
            bool online;
            Check(ExitWindows.MatchDedicated(item,"Strinova Launcher","StrinovaLauncherGUI.exe",
                "Shenzhen iDreamsky Technology Company Limited",item.Protocol,out adapter,out online) &&
                !online && adapter==null && item.Profile.Side=="uninstall.exe" &&
                item.Profile.MatchesSide("Strinova uninstaller","uninstall.exe",item.Profile.Signer) &&
                !item.Profile.MatchesSide("Strinova uninstaller","uninstall.exe","Shenzhen iDreamsky Technology Co., Ltd.") &&
                !item.Profile.MatchesSide("Strinova uninstaller","uninst.exe",item.Profile.Signer) &&
                !item.Profile.MatchesSide("Wrong","uninstall.exe",item.Profile.Signer),"new exact metadata");
            Check(ExitWindows.SameWindow(item,item) && LauncherTray.Accepts(item,"退出启动器") &&
                LauncherTray.Accepts(item,"Exit Launcher") && !LauncherTray.Accepts(item,"退出") &&
                !LauncherTray.Accepts(item,"Quit"),"specific exit vocabulary only");
            LauncherProfiles.Publish(LauncherProfiles.Parse(2,new[]{source.Replace("退出启动器","退出")}));
            Check(!ExitWindows.SameWindow(item,item) && !LauncherTray.Accepts(item,"Exit Launcher"),"identity drift");
            LauncherProfiles.Publish(LauncherProfiles.Parse(3,new[]{source}));
            Check(!ExitWindows.SameWindow(item,item) && !LauncherTray.Accepts(item,"退出启动器"),"new revision requires fresh consent");
            LauncherProfiles.Publish(LauncherProfiles.Parse(4,new[]{"none"}));
            Check(LauncherProfiles.Active.Count==0 && !ExitWindows.Candidates(games,new[]{path}).Any(x=>x.Path==path),
                "revoked special cannot fall back to generic launcher handling");
            LauncherProfiles.Publish(LauncherProfiles.Parse(5,new[]{kuro.Replace("WuWa.exe","WuWaLauncher2.exe").Replace("退出","退出启动器")}));
            var forms=Owner(@"E:\Kuro\WuWaLauncher2.exe");
            forms.Protocol=TrayProtocol.WinForms; forms.Special=true;
            Check(ExitWindows.MatchDedicated(forms,"鸣潮","launcher_main.dll","广州库洛科技有限公司",
                forms.Protocol,out adapter,out online) && LauncherTray.Accepts(forms,"退出启动器") &&
                !LauncherTray.Accepts(forms,"退出"),"new WinForms executable and menu");
            LauncherProfiles.Publish(LauncherProfiles.Parse(6,new[]{"builtin"}));
            Check(LauncherProfiles.Active.Count==5 && !LauncherTray.Accepts(forms,"退出启动器"),"restore exact defaults");
            LauncherProfiles.Publish(LauncherProfiles.BuiltIn);
            Console.WriteLine("PASS signed-profile model, renamed pair, exact side metadata, withdrawal and fresh consent");
        }
        internal static int Main()
        {
            CheckAdapters();
            CheckProfiles();
            Dedicated("鸣潮","launcher_main.exe","鸣潮","launcher_main.dll","广州库洛科技有限公司",TrayProtocol.WinForms,"退出");
            Dedicated("Wuthering Waves","launcher_main.exe","Wuthering Waves","launcher_main.dll",
                "KURO TECHNOLOGY (HONG KONG) CO., LIMITED",TrayProtocol.WinForms,"Exit");
            Dedicated("卡拉彼丘","CalabiYau.exe","LauncherGUI","LauncherGUI.exe","深圳市创梦天地科技有限公司",TrayProtocol.Qt,"退出");
            Dedicated("Strinova","Strinova.exe","LauncherGUI","LauncherGUI.exe","Shenzhen iDreamsky Technology Co., Ltd.",TrayProtocol.Qt,"Quit");
            Dedicated("异环国际版 (NTE)","NTEGlobalGame.exe","NTE Launcher","GameLauncher.exe","N2E Entertainment PTE. LTD.",TrayProtocol.Qt,"Exit");
            Console.WriteLine("PASS five built-in tray identities, protocol, menu, isolation and duplicates");
            var delta = new GameInfo { Name="三角洲行动", Root=@"E:\朋友的游戏\三角洲行动",
                Evidence=@"E:\朋友的游戏\三角洲行动\DeltaForce\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe" };
            string df = delta.Root + @"\Launcher\df_launcher.exe";
            Check(ExitWindows.Candidates(new List<GameInfo>{delta},new[]{df}).Any(x=>!x.Game && x.Tray && x.Path==df),
                "dedicated Delta Force launcher without separate startup registration");
            delta.Launcher=df;
            Check(ExitWindows.Candidates(new List<GameInfo>{delta},new[]{df}).Count(x=>x.Path==df)==1,"registered DF once only");
            delta.SteamId="123";
            Check(!ExitWindows.Candidates(new List<GameInfo>{delta},new[]{df}).Any(x=>!x.Game),"shared store");
            delta.SteamId=null;
            delta.Launcher=null;
            Check(ExitWindows.ProductMatches(delta.Name,df,"Delta Force Launcher","df_launcher.exe",true) &&
                !ExitWindows.ProductMatches(delta.Name,df,"Delta Force Launcher","df_launcher.exe",false),
                "translated DF product requires trusted publisher");
            var extra = new GameInfo { Name="示例星球", Root=@"F:\WeGameApps\rail_apps\Planet",
                Evidence=@"F:\WeGameApps\rail_apps\Planet\Bin\AntiCheatExpert\ACE-Setup64.exe" };
            string custom = extra.Root+@"\bin\星球登录器.exe";
            var auto=ExitWindows.Candidates(new List<GameInfo>{extra},new[]{custom,custom,
                extra.Root+@"\AntiCheatExpert\Launcher.exe",extra.Root+@"\We GameLauncher.exe",
                extra.Root+@"\UpdateLauncher.exe",extra.Root+@"\SteamLauncher.exe",extra.Root+@"2\Launcher.exe"});
            Check(auto.Count==1 && auto[0].Tray && auto[0].Path==custom,"unnamed games with launcher in library");
            Check(ExitWindows.ProductMatches(extra.Name,custom,"示例星球 Launcher","星球登录器.exe",false) &&
                !ExitWindows.ProductMatches(extra.Name,custom,"示例星球","other.exe",false) &&
                !ExitWindows.ProductMatches(extra.Name,custom,"示例星球2","星球登录器.exe",false) &&
                !ExitWindows.ProductMatches(extra.Name,custom,"WeGame","星球登录器.exe",true),"product validation");
            Check(LauncherTray.Protocol("Qt5152QWindowTrayIconMessageWindowClass")==TrayProtocol.Qt &&
                LauncherTray.Protocol("Electron_NotifyIconHostWindow")==TrayProtocol.Electron &&
                LauncherTray.Protocol("XQt5152QWindowTrayIconMessageWindowClass")==TrayProtocol.Native,"protocols");
            Check(LauncherTray.IsExitName("退出WeGame",true) && !LauncherTray.IsExitName("退出WeGame") &&
                !LauncherTray.IsExitName("退出登录",true) && !LauncherTray.IsExitName("退出游戏",true),"platform labels");
            var game = new GameInfo { IsValorant=true, Name="无畏契约", Root=@"E:\朋友的游戏\Valorant",
                Launcher=@"F:\国服 登录器\ACLOS\aclos-launcher.exe",
                Evidence=@"E:\朋友的游戏\Valorant\live\ShooterGame\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe" };
            string file=@"F:\国服 登录器\ACLOS\Launcher\无畏契约登录器.exe";
            Check(game.TrayLauncher==file && ExitWindows.Candidates(new List<GameInfo>{game}).Single(x=>x.Tray).Path==file,
                "separate game and client disks");
            var inventory = new ComponentReport.Inventory();
            inventory.Game(game);
            inventory.Process("无畏契约登录器.exe",@"F:\Other\Launcher\无畏契约登录器.exe");
            inventory.Process("ACE-Tray.exe",null);
            Check(!inventory.Report().GameActive && inventory.Report().CanPause,"same filename elsewhere or ACE tray");
            for(int i=0;i<7;i++) inventory.Process("无畏契约登录器.exe",file);
            var occupied=inventory.Report();
            Check(occupied.GameActive && !occupied.CanPause && occupied.TrayClientProcesses==7 &&
                !occupied.Detail.Contains(file),"bootstrap gone, client still blocks, no path disclosure");
            var target=Owner(file);
            foreach(Action<ExitTarget> mutate in new Action<ExitTarget>[] { x=>x.Icon=4,x=>x.Tray=false,x=>x.Window=IntPtr.Zero,
                x=>x.Pid++,x=>x.Game=true,x=>x.Started++,x=>x.Path=@"F:\Other\Launcher\无畏契约登录器.exe" })
            {
                var changed=Owner(file);
                mutate(changed);
                Check(!ExitWindows.SameWindow(target,changed),"reject changed icon/identity");
            }
            var helper=new ExitTarget { Pid=50, Path=file };
            Check(ExitWindows.DistinctLaunchers(new List<ExitTarget>{target,helper}).Single()==target,"one client");
            var second=Owner(file);
            second.Pid++;
            Check(ExitWindows.DistinctLaunchers(new List<ExitTarget>{target,second,helper}).Count==0,"ambiguous client");
            Check(LauncherTray.IsExitName("退出") && LauncherTray.IsExitName("退出启动器"),"normal quit");
            foreach(var label in new[]{null,"退出登录","退出账号","注销","切换账号","退出游戏","进入游戏","退出并清理","Exit account","退出…"})
                Check(!LauncherTray.IsExitName(label),"unsafe menu item");
            Check(!ExitWindows.Request(target,new CancellationToken(true)),"cancel before request");
            int calls=0,scans=0;
            var idle=new ComponentReport.Inventory().Report();
            var platform=Owner(@"G:\Tencent\WeGame\WeGame.exe");
            platform.Name="WeGame";
            platform.Shared=true;
            platform.Pid++;
            Check(!ExitWindows.SameWindow(platform,Owner(platform.Path)),"shared identity");
            var duplicate=Owner(@"G:\Tencent\WeGame\WeGameApp.exe");
            duplicate.Shared=true;
            Check(ExitWindows.DistinctLaunchers(new List<ExitTarget>{platform,duplicate}).Count==0,
                "two main executables with tray icons are ambiguous");
            var stages=new List<int>();
            int tick=0;
            var flow=ExitAssist.Run(Mode.Daily,new[]{platform,target},CancellationToken.None,()=>++tick<3?occupied:idle,
                t=>{stages.Add(tick);return true;},delegate{},2000,1,t=>tick<4);
            Check(flow==ExitResult.Ready && stages.SequenceEqual(new[]{1,3}) && tick==4,"wait for games then shared host");
            flow=ExitAssist.Run(Mode.Daily,new[]{platform},CancellationToken.None,()=>idle,t=>true,delegate{},70,1,t=>true);
            Check(flow==ExitResult.TimedOut,"accepting the request does not imply exit");
            flow=ExitAssist.Run(Mode.Daily,new ExitTarget[0],CancellationToken.None,()=>idle,
                t=>{throw new Exception();},delegate{},2000,1,t=>true);
            Check(flow==ExitResult.Ready,"unselected WeGame does not block");
            flow=ExitAssist.Run(Mode.Ace,new[]{platform},CancellationToken.None,()=>idle,
                t=>{throw new Exception();},delegate{},2000,1,t=>true);
            Check(flow==ExitResult.Uncertain,"WeGame only offered on the way to daily");
            var result=ExitAssist.Run(Mode.Daily,new[]{target},CancellationToken.None,()=>++scans<3 ? occupied : idle,
                t=> {calls++;return true;},delegate {},2000,2);
            Check(result==ExitResult.Ready && calls==1 && scans==3,"wait for all client processes, do not repeat");
            string message="";
            result=ExitAssist.Run(Mode.Daily,new[]{target},CancellationToken.None,()=>occupied,
                t=>false,text=>message=text,70,2);
            Check(result==ExitResult.TimedOut && message.Contains("托盘菜单"),"unavailable menu blocks");
            var other = new ComponentReport.Inventory();
            other.Game(game);
            other.Process("VALORANT.exe",game.Root+@"\live\VALORANT.exe");
            scans=0;
            result=ExitAssist.Run(Mode.Daily,new[]{target},CancellationToken.None,()=>++scans==1 ? occupied : other.Report(),
                t=>false,text=>message=text,100,2);
            Check(result==ExitResult.TimedOut && message.Contains("游戏相关") && !message.Contains("托盘菜单"),"manual tray exit");
            game.Launcher=@"F:\Other\Steam.exe";
            Check(game.TrayLauncher==null,"platform");
            game.Launcher=null;
            Check(game.TrayLauncher==null,"not installed");
            Console.WriteLine("PASS tray client paths, identity changes, duplicates, menu labels, cancellation, refusal and release");
            return 0;
        }
    }
}
