using System;
using System.Collections.Generic;
using System.Linq;

namespace LocalAceSwitch
{
    // All window identities are synthetic. Never send a close request to a live application.
    internal static class ExitWindowsTests
    {
        private static void Check(bool ok, string reason)
        {
            if (ok) return;
            Console.Error.WriteLine("FAIL " + reason);
            throw new InvalidOperationException(reason);
        }

        private static ExitTarget Snapshot()
        {
            return new ExitTarget { Name = "Example", Path = @"D:\Example\GameLauncher.exe",
                Pid = 42, Started = 1234, Window = new IntPtr(321) };
        }

        internal static int Main()
        {
            const string klbq=@"F:\游戏\卡拉彼丘\CalabiYau.exe";
            var cn = new GameInfo { Name="卡拉彼丘",Root=@"F:\游戏\卡拉彼丘",
                Evidence=@"F:\游戏\卡拉彼丘\Game\AntiCheatExpert\ACE-Setup64.exe" };
            Check(ExitWindows.Candidates(new List<GameInfo>{cn},new[]{klbq}).Any(
                item=>item.Tray && !item.Game && !item.Shared && item.Path==klbq),"CalabiYau launcher missing");
            var picked=ExitWindows.Candidates(new List<GameInfo>{cn},new[]{klbq}).Single(x=>x.Special);
            bool online;
            LauncherRules.Entry adapter;
            Check(ExitWindows.MatchDedicated(picked,"LauncherGUI","LauncherGUI.exe","深圳市创梦天地科技有限公司",
                TrayProtocol.Qt,out adapter,out online) && adapter==null && !online,"signed CalabiYau metadata");
            string split=@"H:\启动器\鸣潮\3.0.1.0\launcher_main.exe";
            Check(ExitWindows.Candidates(new List<GameInfo>{cn},new[]{split,split}).Count(x=>x.Special && x.Path==split)==1,
                "separate launcher folder");
            var v = new GameInfo { IsValorant = true, Root = @"D:\Example\VALORANT", Name = "无畏契约",
                Launcher = @"D:\Example\ACLOS\aclos-launcher.exe",
                Evidence = @"D:\Example\VALORANT\live\ShooterGame\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe" };
            var a = new GameInfo { Name = "Example", Root = @"D:\Example", Launcher = @"D:\Example\GameLauncher.exe",
                Evidence = @"D:\Example\Project\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe" };
            var games = new List<GameInfo> { a, v };
            var options = ExitWindows.Candidates(games);
            Check(options.Count(x => x.Game) == 3 && options.Count(x => !x.Game) == 3,"Missing signed tray launcher target");
            Check(options.Count(x=>x.Path == @"D:\Example\ACLOS\Launcher\无畏契约登录器.exe")==1,"Resolve actual tray executable relative to registration");
            Check(options.Count(x => x.Game && x.Path.EndsWith(@"Project\Binaries\Win64\Project-Win64-Shipping.exe")) == 1,
                "Generic games require the expected game layout");
            Check(options.All(x => !x.Path.Contains("AntiCheatExpert")),"Must not select security components");
            v.Evidence = @"D:\Example\other\ACE-Setup64.exe";
            Check(ExitWindows.Candidates(games).All(x => x.Name != v.Name),"Wrong evidence");
            v.Launcher = a.Launcher;
            Check(!ExitWindows.Candidates(games).Any(x => !x.Game),"Shared launcher");
            games.Remove(v);
            a.SteamId = "123";
            Check(!ExitWindows.Candidates(games).Any(x => !x.Game),"Shared platform");
            foreach (string folder in new [] { @"D:\AntiCheatExpert", @"D:\Tools\SGuard64", @"D:\ACE-Helper",
                @"D:\Games\SGuard", @"D:\games\ACE-Service\Example", @"D:\EasyAntiCheat", @"D:\Games\BattlEye" })
            {
                a.Root = folder;
                a.Evidence = folder + @"\Project\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe";
                Check(ExitWindows.Candidates(games).Count == 0,"Protected parent " + folder);
            }
            a.Root = @"D:\SteamLibrary\steamapps\common\Example";
            a.Evidence = a.Root + @"\Project\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe";
            Check(ExitWindows.Candidates(games).Single().Game,"Do not treat a game under Steam as a platform");
            a.Root = @"D:\Example";
            a.Evidence = a.Root + @"\Project\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe";
            a.SteamId = null;
            Check(ExitWindows.Candidates(games).Count == 2,"Restore valid launcher fixture");
            foreach (string file in new [] { "SteamLauncher.exe", "EpicGamesLauncher.exe", "WeGameLauncher.exe",
                "ACE-Launcher.exe", @"AntiCheatExpert\Launcher.exe", "SGuardLauncher.exe", "RiotClientLauncher.exe",
                "GameUpdateLauncher.exe", "ACE-Tray.exe", "Game.exe", "GameLauncher.exe.bak" })
            {
                a.Launcher = a.Root + "\\" + file;
                Check(!ExitWindows.Candidates(games).Any(x => !x.Game),file);
            }
            a.Launcher = @"D:\Example2\GameLauncher.exe";
            a.Evidence = @"D:\Example2\Project\Binaries\Win64\AntiCheatExpert\ACE-Setup64.exe";
            Check(ExitWindows.Candidates(games).Count == 0,"Path boundary");
            Check(ExitWindows.SameWindow(Snapshot(),Snapshot()),"Stable target");
            foreach (Action<ExitTarget> change in new Action<ExitTarget>[] {
                x => x.Started++, x => x.Pid++, x => x.Window = IntPtr.Zero,
                x => x.Window = new IntPtr(1), x => x.Path += ".old", x => x.Game = true, x => x.Name += " new" })
            {
                var changed = Snapshot();
                change(changed);
                Check(!ExitWindows.SameWindow(Snapshot(),changed),"Target changed after consent");
            }
            Check(!ExitWindows.SameWindow(Snapshot(),null),"Window disappeared");
            Check(ExitWindows.SameAccount("a",3,"a",3) && !ExitWindows.SameAccount("a",3,"b",3) &&
                !ExitWindows.SameAccount("a",3,"a",4) && !ExitWindows.SameAccount(null,3,null,3),"Account isolation");
            Console.WriteLine("PASS exit assistant target boundaries, platform exclusions, window identity and account checks");
            return 0;
        }
    }
}
