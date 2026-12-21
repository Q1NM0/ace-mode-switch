using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;

namespace LocalAceSwitch
{
    internal sealed class ExitTarget
    {
        internal string Name, Path;
        internal int Pid;
        internal bool Game;
        internal bool Tray, Shared, Special;
        internal bool OnlineOnly;
        internal LauncherRules.Entry Adapter;
        internal LauncherProfiles.Entry Profile;
        internal TrayProtocol Protocol;
        internal uint Icon;
        internal long Started;
        internal IntPtr Window;
        internal GameInfo Source;
    }

    // The only non-window target is the verified launcher's own notification icon.
    internal static class ExitWindows
    {
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private const string ValorantBin = @"\live\ShooterGame\Binaries\Win64";
        private static readonly Regex ProtectedPath = new Regex(
            @"(?:^|\\)ACE[-_.\\]|SGuard|anti.?cheat|battleye",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex SharedPlatform = new Regex(
            @"steam|epic[\W_]*games|we[\W_]*game|riot[\W_]*client|ubisoft|battle[\W_]*net|galaxy[\W_]*client|game[\W_]*center|ea[\W_]*app|ea[\W_]*desktop|腾讯游戏平台",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static bool PlatformPath(string path)
        {
            // WeGameApps is a game library, not the WeGame program directory.
            return SharedPlatform.IsMatch(Regex.Replace(path,@"\\WeGameApps\\",@"\",RegexOptions.IgnoreCase));
        }

        private static void Add(List<ExitTarget> list, GameInfo source, string path, bool game, bool tray = false,bool onlineOnly=false)
        {
            // Protected folders apply to the entire executable path. A signed
            // game can live under a platform's library, but never close the platform.
            if (String.IsNullOrEmpty(path) || ProtectedPath.IsMatch(path) ||
                PlatformPath(game ? Path.GetFileName(path) : path) ||
                (!game && SharedPlatform.IsMatch(source.Name ?? ""))) return;
            list.Add(new ExitTarget { Name = source.Name, Path = path, Game = game, Tray = tray, Source = source,
                OnlineOnly=onlineOnly });
        }

        // Deliberately narrow. A process somewhere below a game directory can
        // block switching, but that does not mean it is a game window.
        internal static List<ExitTarget> Candidates(List<GameInfo> games,IEnumerable<string> activePaths=null)
        {
            var list = new List<ExitTarget>();
            var adapters=LauncherRules.Active;
            var profiles=LauncherProfiles.Active;
            var paths=(activePaths ?? new string[0]).Where(p=>!String.IsNullOrWhiteSpace(p)).Distinct(Same).ToList();
            foreach (var game in games)
            {
                if (String.IsNullOrEmpty(game.Root) || String.IsNullOrEmpty(game.Name) || String.IsNullOrEmpty(game.Evidence) ||
                    !game.Evidence.StartsWith(game.Root + "\\",StringComparison.OrdinalIgnoreCase)) continue;
                string marker = Path.GetDirectoryName(game.Evidence);
                if (game.IsValorant)
                {
                    string bin = game.Root + ValorantBin;
                    if (!Same.Equals(marker,bin + @"\AntiCheatExpert")) continue;
                    Add(list,game,game.Root + @"\live\VALORANT.exe",true);
                    Add(list,game,bin + @"\VALORANT-Win64-Shipping.exe",true);
                }
                else if (marker.EndsWith(@"\Binaries\Win64\AntiCheatExpert",StringComparison.OrdinalIgnoreCase))
                {
                    string bin = Path.GetDirectoryName(marker);
                    string project = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(bin)));
                    if (Regex.IsMatch(project,@"^[a-zA-Z0-9_]{2,64}$"))
                        Add(list,game,bin + "\\" + project + "-Win64-Shipping.exe",true);
                }
                // Use the active game inventory, not a list of game names. A signed launcher
                // can outlive its registered bootstrap. These extra paths never become login entries.
                if (String.IsNullOrEmpty(game.SteamId) && !game.IsValorant &&
                    Same.Equals(Path.GetFileName(marker),"AntiCheatExpert"))
                {
                    foreach (var path in paths)
                    {
                        if (!path.StartsWith(game.Root+"\\",StringComparison.OrdinalIgnoreCase) ||
                            games.Any(g=>Same.Equals(g.Launcher,path)) ||
                            games.Count(g=>!String.IsNullOrEmpty(g.Root) &&
                                path.StartsWith(g.Root+"\\",StringComparison.OrdinalIgnoreCase))!=1) continue;
                        string name=Path.GetFileName(path);
                        if (LauncherProfiles.Reserved(name)) continue;
                        bool standard=Regex.IsMatch(name,@"(?:launcher|启动器|登录器)(?:[-_.]?(?:x?64|x?86|win64|win32))?\.exe\z",
                            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                        if ((standard || adapters.Candidate(game.Name,name)) &&
                            !Regex.IsMatch(name,@"unins|卸载|安装|setup|install|update|repair|bootstrap|helper|service|aclos|guard|crash",
                                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                            Add(list,game,path,false,true,!standard);
                    }
                }
                if (!String.IsNullOrEmpty(game.SteamId) || String.IsNullOrEmpty(game.Launcher) ||
                    games.Any(g => g != game && Same.Equals(g.Launcher,game.Launcher))) continue;
                if (LauncherProfiles.Reserved(Path.GetFileName(game.Launcher))) continue;
                if (game.IsValorant ? Same.Equals(Path.GetFileName(game.Launcher),ClientInfo.ChinaExe) :
                    GameCatalog.Launcher(game.Root,game.Launcher) != null)
                {
                    Add(list,game,game.Launcher,false);
                    if (game.TrayLauncher != null) Add(list,game,game.TrayLauncher,false,true);
                }
            }
            foreach (var path in paths)
            {
                if (!profiles.Clients.Contains(Path.GetFileName(path),Same) || PlatformPath(path) ||
                    ProtectedPath.IsMatch(path) || games.Count(g=>Same.Equals(g.Launcher,path))>1) continue;
                var owners=games.Where(g=>!String.IsNullOrEmpty(g.Root) &&
                    path.StartsWith(g.Root+"\\",StringComparison.OrdinalIgnoreCase)).ToList();
                if (owners.Count>1 || owners.Any(g=>g.IsValorant || !String.IsNullOrEmpty(g.SteamId))) continue;
                list.Add(new ExitTarget {Path=path,Name=Path.GetFileNameWithoutExtension(path),Special=true,Tray=true});
            }
            return list.GroupBy(t => t.Path,Same).Where(g => g.Count() == 1).Select(g => g.First()).ToList();
        }

        private static string Title(string name)
        {
            string title = Regex.Replace(name ?? "",@"[\s._-]","").Trim();
            return Regex.Replace(title,@"(?:Launcher|启动器|登录器)(?:x?(?:64|86)|win(?:32|64))?$","",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private static bool Delta(string name)
        {
            var title=Title(name);
            return Same.Equals(title,"三角洲行动") || Same.Equals(title,"DeltaForce");
        }

        internal static bool ProductMatches(string name,string path,string product,string original,bool tencent)
        {
            if (String.IsNullOrWhiteSpace(product) || String.IsNullOrWhiteSpace(name) ||
                SharedPlatform.IsMatch(product) || SharedPlatform.IsMatch(name) || PlatformPath(path) ||
                ProtectedPath.IsMatch(path) || (!String.IsNullOrEmpty(original) && !Same.Equals(original,Path.GetFileName(path))))
                return false;
            string title=Title(name);
            if (Delta(name)) return tencent && (Delta(product) || Same.Equals(Title(product),"DF") ||
                Same.Equals(Title(product),"DFM"));
            return title.Length>=2 && Same.Equals(title,Title(product));
        }

        internal static bool MatchDedicated(ExitTarget item,string product,string original,string publisher,
            TrayProtocol protocol,out LauncherRules.Entry adapter,out bool onlineOnly)
        {
            adapter=null;
            onlineOnly=false;
            if (item.Game || item.Shared || protocol==TrayProtocol.None || String.IsNullOrWhiteSpace(publisher) ||
                String.IsNullOrWhiteSpace(product) || SharedPlatform.IsMatch(product) || SharedPlatform.IsMatch(item.Name) ||
                PlatformPath(item.Path) || ProtectedPath.IsMatch(item.Path)) return false;
            if (item.Special)
            {
                if (!item.Tray || item.OnlineOnly || item.Adapter!=null) return false;
                var match=LauncherProfiles.Active.Match(Path.GetFileName(item.Path),product,original,publisher,protocol.ToString());
                if (match==null) return false;
                item.Profile=match;
                item.Name=match.Name;
                return true;
            }
            if (protocol==TrayProtocol.WinForms || LauncherProfiles.Reserved(Path.GetFileName(item.Path)) ||
                (!String.IsNullOrEmpty(original) && !Same.Equals(original,Path.GetFileName(item.Path)))) return false;
            bool tencent=Same.Equals(publisher,"Tencent Technology (Shenzhen) Company Limited");
            if (Delta(item.Name) && !tencent) return false;
            adapter=LauncherRules.Active.Match(false,item.Name,Path.GetFileName(item.Path),product,publisher,protocol.ToString());
            onlineOnly=item.OnlineOnly || !ProductMatches(item.Name,item.Path,product,original,tencent);
            return !onlineOnly || adapter!=null;
        }

        private static bool Verified(ExitTarget item,TrayProtocol protocol,out LauncherRules.Entry adapter,out bool onlineOnly)
        {
            adapter=null;
            onlineOnly=false;
            bool tray=protocol!=TrayProtocol.None;
            if (protocol==TrayProtocol.WinForms && !item.Special) return false;
            if (!Same.Equals(GameCatalog.Local(item.Path,false),item.Path)) return false;
            using (var file = File.Open(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!item.Game)
                {
                    if (item.Special)
                    {
                        var meta=FileVersionInfo.GetVersionInfo(item.Path);
                        string signerName=ClientInfo.VerifiedPublisher(file);
                        if (!MatchDedicated(item,meta.ProductName,meta.OriginalFilename,signerName,protocol,
                            out adapter,out onlineOnly)) return false;
                        return DedicatedLaunchers.Companion(item.Path,item.Profile);
                    }
                    if (item.Shared)
                    {
                        var meta=FileVersionInfo.GetVersionInfo(item.Path);
                        string signerName=ClientInfo.VerifiedPublisher(file);
                        if (!tray || !WeGameRegistration.Matches(item.Path,meta.ProductName,meta.OriginalFilename,signerName))
                            return false;
                        adapter=LauncherRules.Active.Match(true,item.Name,Path.GetFileName(item.Path),meta.ProductName,
                            signerName,protocol.ToString());
                        return true;
                    }
                    if (item.Source.IsValorant)
                    {
                        string path = ClientInfo.InstalledPath();
                        string verified=ClientInfo.VerifiedPublisher(file);
                        if (!Same.Equals(path,item.Source.Launcher) ||
                            !Same.Equals(verified,"Tencent Technology (Shenzhen) Company Limited")) return false;
                        if (!item.Tray) return Same.Equals(path,item.Path);
                        adapter=LauncherRules.Active.Match(false,item.Name,Path.GetFileName(item.Path),"无畏契约登录器",
                            verified,protocol.ToString());
                        return Same.Equals(item.Source.TrayLauncher,item.Path) &&
                            Same.Equals(GameCatalog.Local(path,false),path) && ClientInfo.VerifyPublisher(path) &&
                            Same.Equals(FileVersionInfo.GetVersionInfo(item.Path).ProductName,"无畏契约登录器");
                    }
                    var version = FileVersionInfo.GetVersionInfo(item.Path);
                    string original = version.OriginalFilename;
                    if (tray)
                    {
                        string publisher=ClientInfo.VerifiedPublisher(file);
                        return MatchDedicated(item,version.ProductName,original,publisher,protocol,out adapter,out onlineOnly) &&
                            (item.Tray ? Same.Equals(GameCatalog.Local(item.Source.Evidence,false),item.Source.Evidence) :
                                GameEntry.Eligible(item.Source));
                    }
                    return (String.IsNullOrEmpty(original) || Same.Equals(original,Path.GetFileName(item.Path))) &&
                        GameEntry.Eligible(item.Source);
                }
                string signer = ClientInfo.VerifiedPublisher(file);
                if (String.IsNullOrWhiteSpace(signer)) return false;
                if (item.Source.IsValorant)
                    return Same.Equals(signer,"Riot Games, Inc.") || Same.Equals(signer,"Tencent Technology (Shenzhen) Company Limited");
                string product = FileVersionInfo.GetVersionInfo(item.Path).ProductName;
                return !String.IsNullOrWhiteSpace(product) && Same.Equals(product.Trim(),item.Name);
            }
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr window);

        internal static bool SameAccount(string sid, int session, string owner, int ownerSession)
        {
            return !String.IsNullOrEmpty(sid) && session > 0 && session == ownerSession && sid == owner;
        }

        private static bool Owned(Process process)
        {
            using (var me = Process.GetCurrentProcess())
            using (var id = WindowsIdentity.GetCurrent())
            using (var instance = new ManagementObject("Win32_Process.Handle='" +
                process.Id.ToString(CultureInfo.InvariantCulture) + "'"))
            using (var result = instance.InvokeMethod("GetOwnerSid", null,
                new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(3) }))
                return (uint)result["ReturnValue"] == 0 &&
                    SameAccount(id.User.Value, me.SessionId, result["Sid"] as string, process.SessionId);
        }

        internal static bool SameWindow(ExitTarget expected, ExitTarget live)
        {
            return live != null && expected != null && expected.Pid > 0 && expected.Window != IntPtr.Zero &&
                expected.Started > 0 && expected.Pid == live.Pid && expected.Window == live.Window &&
                expected.Started == live.Started && Same.Equals(expected.Path,live.Path) &&
                expected.Name == live.Name && expected.Game == live.Game &&
                expected.Shared == live.Shared && expected.Tray == live.Tray && expected.Icon == live.Icon &&
                expected.OnlineOnly==live.OnlineOnly && expected.Special==live.Special &&
                (!expected.Special ? expected.Profile==null && live.Profile==null :
                    DedicatedLaunchers.Current(expected) && DedicatedLaunchers.Current(live) &&
                    expected.Profile.Identity==live.Profile.Identity && expected.Profile.Revision==live.Profile.Revision) &&
                (expected.Adapter==null ? live.Adapter==null : live.Adapter!=null &&
                    live.Adapter.Identity==expected.Adapter.Identity && LauncherRules.Active.Contains(expected.Adapter)) &&
                expected.Protocol == live.Protocol && (!expected.Shared || expected.Tray) &&
                (!expected.Tray || (!expected.Game && expected.Protocol != TrayProtocol.None &&
                    (expected.Icon != 0 || expected.Protocol != TrayProtocol.Electron)));
        }

        private static bool Visible(Process process, IntPtr window)
        {
            int pid;
            return window != IntPtr.Zero && IsWindowVisible(window) && IsWindowEnabled(window) &&
                GetWindowThreadProcessId(window,out pid) != 0 && pid == process.Id &&
                !String.IsNullOrWhiteSpace(process.MainWindowTitle);
        }

        private static ExitTarget Inspect(Process process, ExitTarget candidate)
        {
            uint icon = 0;
            if (!Same.Equals(process.MainModule.FileName,candidate.Path)) return null;
            TrayProtocol protocol=TrayProtocol.None;
            bool ambiguous=false;
            bool probe=candidate.Tray || (!candidate.Game && !candidate.Source.IsValorant);
            IntPtr window = probe ? LauncherTray.Host(process.Id,out icon,out protocol,out ambiguous) : IntPtr.Zero;
            if (ambiguous) return null;
            bool tray = window != IntPtr.Zero;
            if (!tray)
            {
                // Never treat a renderer/helper of the multi-process login client as a launcher.
                if (candidate.Tray) return null;
                icon = 0;
                window = process.MainWindowHandle;
            }
            if (window == IntPtr.Zero || (!tray && !Visible(process,window))) return null;
            long started = process.StartTime.ToUniversalTime().Ticks;
            LauncherRules.Entry adapter;
            bool onlineOnly;
            if (!Owned(process) || !Verified(candidate,protocol,out adapter,out onlineOnly)) return null;
            process.Refresh();
            if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != started) return null;
            if (tray)
            {
                if (!LauncherTray.Matches(process.Id,window,icon,protocol)) return null;
            }
            else if (window != process.MainWindowHandle || !Visible(process,window)) return null;
            return new ExitTarget { Pid = process.Id, Started = started, Window = window, Name = candidate.Name,
                Path = candidate.Path, Game = candidate.Game, Tray=tray, Icon=icon, Protocol=protocol, Shared=candidate.Shared,
                Special=candidate.Special,Profile=candidate.Profile,Adapter=adapter,OnlineOnly=onlineOnly };
        }

        internal static List<ExitTarget> Find(bool games,bool shared,IEnumerable<string> activePaths)
        {
            var result = new List<ExitTarget>();
            var paths=(games ? activePaths : null) ?? new string[0];
            if (games || shared) paths=paths.Concat(DedicatedLaunchers.RunningPaths());
            var candidates = Candidates(games ? GameCatalog.Scan() : new List<GameInfo>(),paths);
            if (shared)
                foreach (var path in WeGameRegistration.Paths())
                    if (!ProtectedPath.IsMatch(path))
                        candidates.Add(new ExitTarget { Name="WeGame", Path=path, Shared=true, Tray=true });
            foreach (var candidate in candidates)
            {
                Process[] matches = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(candidate.Path));
                try
                {
                    foreach (Process process in matches)
                    {
                        try
                        {
                            var target = Inspect(process,candidate);
                            if (target != null) result.Add(target);
                        }
                        catch (Exception) { /* Exited or could not verify. Never guess by name. */ }
                    }
                }
                finally { foreach (var match in matches) match.Dispose(); }
            }
            return DistinctLaunchers(result);
        }

        internal static List<ExitTarget> DistinctLaunchers(List<ExitTarget> targets)
        {
            // When the same client owns both a tray icon and visible auxiliary
            // windows, offer only the single verified icon owner. Ambiguity blocks it.
            return targets.Where(x => {
                if (x.Game) return true;
                if (x.Special) return x.Tray && targets.Count(y=>y.Special && Same.Equals(x.Name,y.Name))==1;
                if (x.Shared) return x.Tray && targets.Count(y => y.Shared) == 1;
                int icons = targets.Count(y => y.Tray && Same.Equals(x.Path,y.Path));
                return icons == 0 || (icons == 1 && x.Tray);
            }).ToList();
        }

        internal static bool StillOpen(ExitTarget item)
        {
            try
            {
                using(var process=Process.GetProcessById(item.Pid))
                    return !process.HasExited && process.StartTime.ToUniversalTime().Ticks==item.Started;
            }
            catch (ArgumentException) { return false; }
            catch (Exception) { return true; }
        }

        internal static bool Request(ExitTarget item,System.Threading.CancellationToken stop)
        {
            try
            {
                if (item == null || item.Pid <= 0 || item.Window == IntPtr.Zero || stop.IsCancellationRequested) return false;
                Func<bool> verify=()=>!stop.IsCancellationRequested &&
                    Find(!item.Shared,item.Shared,new[]{item.Path}).Any(live => SameWindow(item,live));
                if (!verify() || stop.IsCancellationRequested) return false;
                if (item.Tray) return LauncherTray.Exit(item,stop,delegate {
                    if (!verify()) return false;
                    if (!item.Shared) return true;
                    var report=ComponentReport.Inspect();
                    return !report.Unknown && !report.GameUncertain && !report.GameActive && StillOpen(item);
                });
                using (var process = Process.GetProcessById(item.Pid))
                {
                    if (item.Shared || process.StartTime.ToUniversalTime().Ticks!=item.Started ||
                        process.MainWindowHandle!=item.Window || !Visible(process,item.Window) ||
                        stop.IsCancellationRequested) return false;
                    return process.CloseMainWindow();
                }
            }
            catch (Exception) { return false; }
        }
    }
}
