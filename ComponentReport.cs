using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // A point-in-time inventory only. No process, service or driver is controlled here.
    internal sealed class ComponentReport
    {
        internal string Summary, Detail, Discovery;
        internal string SupportDetails;
        internal int RuleRevision;
        internal bool Warning, Busy, Unknown, CanPause, GameActive;
        internal bool GameUncertain, ServiceAccessDenied;
        internal bool OnlyDisabledServiceAccessDenied;
        internal int GameProcesses, TrayClientProcesses, OtherActive;
        // Local-only detail for consent and rechecks. Never include file paths in the copied report.
        private Dictionary<string,int> activePaths;
        internal IEnumerable<string> ActiveGamePaths
        {
            get { return activePaths==null ? (IEnumerable<string>)new string[0] : activePaths.Keys; }
        }
        internal int CountAt(string path)
        {
            int count;
            return activePaths!=null && !String.IsNullOrEmpty(path) && activePaths.TryGetValue(path,out count) ? count : 0;
        }
        // A stopped service and an absent service with a leftover key are
        // different observations. Neither may be inferred from global idleness.
        private HashSet<string> stopped, residue;
        internal bool ConfirmedStopped(string name)
        {
            return stopped != null && stopped.Contains(name);
        }
        internal bool ConfirmedResidue(string name)
        {
            return residue != null && residue.Contains(name);
        }
        internal bool ResidueMatches(string[] names)
        {
            return residue == null ? names.Length == 0 : residue.SetEquals(names);
        }

        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
        private static readonly Regex DriverName = new Regex(
            @"^ACE-(?:BOOT|ADVT|BASE|CORE[0-9]*|GAME(?:-[0-9]+)?|SSC-DRV(?:32|64)?)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex AceProgram = new Regex(
            @"^(?:ACE-(?:Service|Setup|Helper|Game)|SGuard(?:Svc)?)(?:32|64)?\.exe$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static bool KnownService(string name)
        {
            return Same.Equals(name,"AntiCheatExpert Protection") || Same.Equals(name,"AntiCheatExpert Service") ||
                Same.Equals(name,"AntiCheatExpert") || DriverName.IsMatch(name);
        }

        // Discovery is for display only. Keep it out of Related(), service status
        // checks and the set of names that can be changed by mode switching.
        private static bool Prefix(string name)
        {
            return name.StartsWith("ACE-",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("AntiCheatExpert",StringComparison.OrdinalIgnoreCase);
        }

        private static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        private static readonly string ProgramFiles32 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        private static readonly Regex DisplayName = new Regex(@"\A[\p{L}\p{Nd} ._(){}$-]{1,80}\z",RegexOptions.CultureInvariant);
        private static readonly char[] InvalidSegment = Path.GetInvalidFileNameChars();
        private static readonly Regex Device = new Regex(@"\A(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|\z)",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // Only the executable token is relevant, never a command argument. Expand
        // only the two system program directories, never arbitrary user variables.
        private static string StandardImage(string image,HashSet<string> folders,int longestFolder)
        {
            if (String.IsNullOrWhiteSpace(image) || image.Length > 4096) return null;
            string file = image.Trim();
            bool quoted = file[0] == '"';
            if (quoted)
            {
                int end = file.IndexOf('"',1);
                if (end < 2 || (end+1 < file.Length && !Char.IsWhiteSpace(file[end+1]))) return null;
                file = file.Substring(1,end-1);
            }
            if (file.StartsWith(@"\??\",StringComparison.Ordinal)) file = file.Substring(4);
            if (file.StartsWith(@"%ProgramFiles%\",StringComparison.OrdinalIgnoreCase))
                file = ProgramFiles + file.Substring("%ProgramFiles%".Length);
            else if (file.StartsWith(@"%ProgramW6432%\",StringComparison.OrdinalIgnoreCase))
                file = ProgramFiles + file.Substring("%ProgramW6432%".Length);
            else if (file.StartsWith(@"%ProgramFiles(x86)%\",StringComparison.OrdinalIgnoreCase))
                file = ProgramFiles32 + file.Substring("%ProgramFiles(x86)%".Length);
            foreach (string root in new[] { ProgramFiles,ProgramFiles32 })
            {
                if (String.IsNullOrEmpty(root)) continue;
                string prefix = root + "\\";
                if (!file.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) continue;
                // An unquoted filename with spaces is ambiguous. Only the known
                // program-folder prefix may contain spaces in an unquoted path.
                if (!quoted)
                {
                    int split = file.IndexOfAny(new[] { ' ', '\t' },prefix.Length);
                    if (split >= 0) file = file.Substring(0,split);
                }
                if (!file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                    !file.EndsWith(".sys",StringComparison.OrdinalIgnoreCase)) return null;
                // Match complete directory segments of the observed path. Never
                // construct or enumerate a filesystem path from an online rule.
                string relative = file.Substring(prefix.Length);
                bool matched = false;
                int end = relative.IndexOf('\\');
                while (end >= 0 && end <= longestFolder)
                {
                    if (folders.Contains(relative.Substring(0,end))) { matched = true; break; }
                    end = relative.IndexOf('\\',end+1);
                }
                if (!matched) return null;
                foreach (string segment in relative.Split('\\'))
                    if (segment.Length == 0 || segment.Trim() != segment || segment.EndsWith(".",StringComparison.Ordinal) ||
                        segment.Contains("%") || segment.IndexOfAny(InvalidSegment) >= 0 || Device.IsMatch(segment)) return null;
                return Same.Equals(Path.GetFullPath(file),file) ? file : null;
            }
            return null;
        }

        private static bool PlainFile(string path)
        {
            return NonRedirected(path,File.GetAttributes);
        }

        internal static bool NonRedirected(string path,Func<string,FileAttributes> attributes)
        {
            var parents = new Stack<string>();
            for (var p = Directory.GetParent(path); p != null; p = p.Parent) parents.Push(p.FullName);
            const FileAttributes flags = FileAttributes.Directory | FileAttributes.ReparsePoint;
            foreach (string parent in parents)
                if ((attributes(parent) & flags) != FileAttributes.Directory) return false;
            return (attributes(path) & flags) == 0;
        }

        // A matching name prefix alone is insufficient for an unfamiliar registration.
        internal static bool Related(string name, string image)
        {
            if (String.IsNullOrEmpty(name)) return false;
            if (KnownService(name)) return true;
            return (name.StartsWith("ACE-",StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("AntiCheatExpert ",StringComparison.OrdinalIgnoreCase)) &&
                image != null && image.IndexOf(@"\AntiCheatExpert\",StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private sealed class Counts
        {
            internal int Running, Stopped, Transition, Unknown;
            internal int Active { get { return Running + Transition; } }
            internal void Add(ServiceControllerStatus? status)
            {
                if (!status.HasValue || !Enum.IsDefined(typeof(ServiceControllerStatus),status.Value)) Unknown++;
                else if (status == ServiceControllerStatus.Stopped) Stopped++;
                else if (status == ServiceControllerStatus.Running) Running++;
                else Transition++; // Paused and pending states are not stopped.
            }
            internal string Describe()
            {
                var parts = new List<string>();
                if (Running != 0) parts.Add(Running + " 项运行中");
                if (Transition != 0) parts.Add(Transition + " 项暂停或切换中");
                if (Stopped != 0) parts.Add(Stopped + " 项已停止");
                if (Unknown != 0) parts.Add(Unknown + " 项状态未知");
                return parts.Count == 0 ? "未发现登记" : String.Join("，",parts);
            }
        }

        internal sealed class Inventory
        {
            private readonly Counts boot = new Counts(), drivers = new Counts(), services = new Counts();
            private readonly HashSet<string> stopped = new HashSet<string>(Same);
            private readonly HashSet<string> residue = new HashSet<string>(Same);
            private readonly HashSet<string> uncertainOrActive = new HashSet<string>(Same);
            private readonly HashSet<string> roots = new HashSet<string>(Same);
            private readonly HashSet<string> launchers = new HashSet<string>(Same);
            private readonly HashSet<string> trayClients = new HashSet<string>(Same);
            private readonly Dictionary<string,int> running = new Dictionary<string,int>(Same);
            private readonly HashSet<string> possible = new HashSet<string>(Same);
            private readonly SortedSet<string> discoveries = new SortedSet<string>(Same);
            private readonly HashSet<string> hintNames = new HashSet<string>(Same);
            private readonly HashSet<string> hintFolders = new HashSet<string>(Same) { "AntiCheatExpert" };
            private readonly string[] hintPrefixes;
            private readonly int longestFolder;
            private int tray, ace, game, clientParts;
            internal bool RegistrationUnknown, ProcessUnknown, GameUnknown, DriverListIncomplete;
            internal bool ServiceAccessDenied;
            private int deniedDisabledServices;
            private readonly List<string> observations=new List<string>();

            private readonly int revision;
            internal Inventory() : this(DiscoveryRules.Active) { }
            internal Inventory(DiscoveryRules rules)
            {
                // An update may arrive during the scan. Take one immutable view
                // and use it only when adding informational discovery hints.
                hintPrefixes = (string[])rules.Prefixes.Clone();
                revision = rules.Revision;
                hintNames.UnionWith(rules.Names);
                hintFolders.UnionWith(rules.Folders);
                foreach (var folder in hintFolders) longestFolder = Math.Max(longestFolder,folder.Length);
            }

            private bool HintName(string name)
            {
                if (Prefix(name) || hintNames.Contains(name)) return true;
                foreach (string prefix in hintPrefixes)
                    if (!String.IsNullOrWhiteSpace(prefix) && name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }

            internal void Discover(string name, string image, Func<string,bool> fileCheck)
            {
                if (String.IsNullOrWhiteSpace(name) || KnownService(name)) return;
                if (!HintName(name))
                {
                    string path = StandardImage(image,hintFolders,longestFolder);
                    if (path == null || !fileCheck(path)) return;
                }
                discoveries.Add(name);
            }

            private string DiscoveryText()
            {
                if (discoveries.Count == 0) return "";
                var names = new List<string>();
                foreach (string name in discoveries)
                {
                    if (names.Count == 8) break;
                    if (DisplayName.IsMatch(name)) names.Add(name);
                }
                return "发现 " + discoveries.Count + " 项疑似 ACE 服务或驱动" +
                    (names.Count == 0 ? "" : "　" + String.Join("、",names) +
                        (names.Count < discoveries.Count ? " 等" : "")) +
                    "。仅根据名称或安装位置提示，尚未确认归属，不会自动管理。";
            }

            internal void Residue(string name) { residue.Add(name); }
            internal void UnreadableStatus(string name,bool driver,object type,object start,Exception error)
            {
                if(AccessDenied(error))
                {
                    ServiceAccessDenied=true;
                    // Only SCM status reads for disabled Win32 services qualify.
                    // A failed registry read, a driver or an ambiguous type never does.
                    int kind=type is int ? (int)type & ~0x100 : 0;
                    if(!driver && (kind==0x10 || kind==0x20) && Object.Equals(start,4))
                        deniedDisabledServices++;
                }
                Service(name,driver,null,AccessDenied(error));
            }
            internal void Service(string name, bool driver, ServiceControllerStatus? status,bool denied=false)
            {
                if (Same.Equals(name,"ACE-BOOT") && !driver) RegistrationUnknown = true;
                var group = Same.Equals(name,"ACE-BOOT") ? boot : driver ? drivers : services;
                group.Add(status);
                if (status == ServiceControllerStatus.Stopped) stopped.Add(name);
                else uncertainOrActive.Add(name);
                // Never copy discovered service names, registry paths or exception text.
                if(status!=ServiceControllerStatus.Stopped && observations.Count<16)
                {
                    string label=name!=null && name.Length<=48 && KnownService(name) && !name.Contains("\n")
                        ? name : driver ? "其他驱动" : "其他服务";
                    string reason=denied ? "拒绝访问" : !status.HasValue ? "状态未知" :
                        status==ServiceControllerStatus.Running ? "运行中" : "未确认停止";
                    observations.Add(label+"　"+reason);
                }
            }

            // A matching file name can flag an unreadable process for review.
            // A name by itself is never proof that this game is running.
            internal void Candidate(string file) { possible.Add(Path.GetFileName(file)); }

            internal void Game(GameInfo item)
            {
                if (item == null || String.IsNullOrEmpty(item.Root)) { GameUnknown = true; return; }
                roots.Add(item.Root.TrimEnd('\\') + "\\");
                if (!String.IsNullOrEmpty(item.Launcher) && String.IsNullOrEmpty(item.SteamId))
                {
                    launchers.Add(item.Launcher);
                    if (!item.IsValorant) trayClients.Add(item.Launcher);
                    Candidate(item.Launcher);
                    string trayClient = item.TrayLauncher;
                    if (trayClient != null)
                    {
                        launchers.Add(trayClient);
                        trayClients.Add(trayClient);
                        Candidate(trayClient);
                    }
                }
                if (item.IsValorant)
                {
                    possible.Add("VALORANT.exe");
                    possible.Add("VALORANT-Win64-Shipping.exe");
                    possible.Add("aclos-launcher.exe");
                    possible.Add("AclosGameProxy.exe");
                    possible.Add("无畏契约登录器.exe");
                }
            }

            internal void Process(string name, string path)
            {
                if (String.IsNullOrEmpty(name)) { ProcessUnknown = true; return; }
                if (Same.Equals(name,"ACE-Tray.exe")) { tray++; return; }
                if (AceProgram.IsMatch(name)) { ace++; return; }
                if (String.IsNullOrWhiteSpace(path))
                {
                    // Windows also withholds paths of unrelated protected processes.
                    // An inaccessible candidate must not be counted as a confirmed game.
                    if (possible.Contains(name)) GameUnknown = true;
                    return;
                }
                if (path.IndexOf(@"\AntiCheatExpert\",StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (name.StartsWith("ACE-",StringComparison.OrdinalIgnoreCase) ||
                     name.StartsWith("SGuard",StringComparison.OrdinalIgnoreCase))) { ace++; return; }
                if (launchers.Contains(path))
                {
                    if (trayClients.Contains(path)) clientParts++;
                    CountGame(path);
                    return;
                }
                foreach (string root in roots)
                    if (path.StartsWith(root,StringComparison.OrdinalIgnoreCase)) { CountGame(path); return; }
            }

            private void CountGame(string path)
            {
                int n;
                running.TryGetValue(path,out n);
                running[path]=n+1;
                game++;
            }

            private string Processes(int count)
            {
                if (count > 0) return count + " 个运行中";
                return ProcessUnknown ? "状态未知" : "未发现运行项";
            }

            internal ComponentReport Report()
            {
                var leftovers = new HashSet<string>(residue,Same);
                leftovers.ExceptWith(uncertainOrActive);
                leftovers.ExceptWith(stopped);
                bool otherUnknown = leftovers.Count != residue.Count || RegistrationUnknown || ProcessUnknown ||
                    GameUnknown || DriverListIncomplete || boot.Unknown + drivers.Unknown > 0;
                bool uncertain = otherUnknown || services.Unknown > 0;
                bool other = drivers.Active + services.Active + ace + game > 0;
                bool busy = other || boot.Active + tray > 0;
                var lines = new List<string> {
                    "预启动驱动　" + boot.Describe(),
                    "其他 ACE 驱动　" + drivers.Describe(),
                    "ACE 服务　" + services.Describe(),
                    "ACE 托盘　" + Processes(tray),
                    "其他 ACE 进程　" + Processes(ace),
                    "游戏目录进程及专用启动器　" + (GameUnknown && game == 0 ? "状态未知" : Processes(game))
                };
                if (leftovers.Count > 0) lines.Add("残留登记　" + leftovers.Count + " 项文件缺失，未检测到加载。");
                if (DriverListIncomplete) lines.Add("无法完整读取本次开机的驱动列表，无法确认缺失的驱动是否仍在运行。");
                if (RegistrationUnknown || leftovers.Count != residue.Count) lines.Add("部分服务或驱动登记无法读取或状态不一致。");
                if (ServiceAccessDenied) lines.Add("Windows 拒绝读取部分服务或驱动的状态，无法据此判断是否有程序占用。");
                if (ProcessUnknown) lines.Add("无法完整核对各登录会话的进程。");
                if (GameUnknown) lines.Add("部分游戏或启动器的占用状态未知。");
                lines.Add("仅核对已识别项，未发现活动也不能确认所有游戏和组件均已退出。");
                string summary = game > 0 ? "检测到游戏相关活动" :
                    busy ? "ACE 仍有活动项" : uncertain ? "部分状态未知" : "已识别项未见活动";
                if (busy && uncertain) summary += "，部分状态未知";
                var confirmed = new HashSet<string>(stopped,Same);
                var support=new List<string>(observations);
                if(RegistrationUnknown || leftovers.Count!=residue.Count) support.Add("部分登记无法核实");
                if(DriverListIncomplete) support.Add("驱动列表读取不完整");
                if(ProcessUnknown) support.Add("进程状态无法核实");
                if(GameUnknown) support.Add("游戏或启动器状态无法核实");
                if(game>0) support.Add("游戏或启动器仍在运行");
                if(ace>0) support.Add("其他 ACE 进程仍在运行");
                confirmed.ExceptWith(uncertainOrActive);
                confirmed.ExceptWith(residue);
                return new ComponentReport {
                    stopped = confirmed, residue = leftovers,
                    Summary = summary, Detail = String.Join("\r\n",lines), Discovery = DiscoveryText(), RuleRevision = revision,
                    SupportDetails = String.Join("\r\n",support),
                    Busy = busy, Unknown = uncertain, Warning = busy || uncertain, GameActive = game > 0,
                    GameUncertain = GameUnknown || ProcessUnknown, ServiceAccessDenied = ServiceAccessDenied,
                    OnlyDisabledServiceAccessDenied = !busy && !otherUnknown && deniedDisabledServices>0 &&
                        services.Unknown==deniedDisabledServices,
                    GameProcesses = game, TrayClientProcesses = clientParts,
                    activePaths = new Dictionary<string,int>(running,Same),
                    OtherActive = drivers.Active + services.Active + ace + boot.Transition,
                    CanPause = !uncertain && !other && boot.Transition == 0
                };
            }
        }

        internal static bool AccessDenied(Exception error)
        {
            for (var e = error; e != null; e = e.InnerException)
                if (e is UnauthorizedAccessException || e is System.Security.SecurityException ||
                    e.HResult == unchecked((int)0x80070005) ||
                    (e is System.ComponentModel.Win32Exception && ((System.ComponentModel.Win32Exception)e).NativeErrorCode == 5))
                    return true;
            return false;
        }

        private static void ReadServices(Inventory inventory)
        {
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            using (var services = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
            {
                if (services == null) { inventory.RegistrationUnknown = true; return; }
                var names = services.GetSubKeyNames();
                var loaded = new Lazy<HashSet<string>>(() => {
                    HashSet<string> namesRead = null;
                    try { namesRead = DriverResidue.LoadedNames(); }
                    catch (Exception) { /* Unavailable or incomplete samples must stay unknown. */ }
                    inventory.DriverListIncomplete = namesRead == null || namesRead.Count == 0;
                    return namesRead;
                });
                foreach (string name in names)
                {
                    if (!Prefix(name)) continue;
                    inventory.Discover(name,null,PlainFile);
                    bool driver = DriverName.IsMatch(name);
                    try
                    {
                        using (var key = services.OpenSubKey(name))
                        {
                            if (key == null) { inventory.RegistrationUnknown = true; continue; }
                            string image = key.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            if (!KnownService(name) && !Related(name,image)) continue;
                            var type = key.GetValue("Type");
                            if (type is int) driver = ((int)type & 3) != 0;
                            if (!(type is int) || ((int)type & 0x33) == 0 ||
                                (Same.Equals(name,"ACE-BOOT") && (int)type != 1))
                                inventory.RegistrationUnknown = true;
                            using (var service = new ServiceController(name))
                            {
                                ServiceControllerStatus status;
                                try { status = service.Status; }
                                catch (Exception e)
                                {
                                    var start = key.GetValue("Start");
                                    if (type is int && start is int &&
                                        DriverResidue.Check(name,(int)type,(int)start,image,e,DriverResidue.MissingInPlace,()=>loaded.Value))
                                        inventory.Residue(name);
                                    else inventory.UnreadableStatus(name,driver,type,start,e);
                                    continue;
                                }
                                inventory.Service(name,driver,status);
                            }
                        }
                    }
                    catch (Exception e)
                    {
                        if (AccessDenied(e)) inventory.ServiceAccessDenied = true;
                        inventory.Service(name,driver,null);
                    }
                }
                // A separate, bounded pass may find a service with a new naming
                // scheme. Its availability must never affect the status checks.
                var time = System.Diagnostics.Stopwatch.StartNew();
                int scanned = 0;
                foreach (string name in names)
                {
                    if (++scanned > 4096 || time.ElapsedMilliseconds > 300) break;
                    if (Prefix(name)) continue;
                    try
                    {
                        using (var key = services.OpenSubKey(name))
                        {
                            if (key == null) continue;
                            object type = key.GetValue("Type");
                            if (!(type is int) || ((int)type & 0x33) == 0) continue;
                            string image = key.GetValue("ImagePath",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            inventory.Discover(name,image,PlainFile);
                        }
                    }
                    catch (Exception) { /* Unrelated or inaccessible entries are not evidence. */ }
                }
            }
        }

        private static void ReadGames(Inventory inventory)
        {
            var folders = new HashSet<string>(Same);
            foreach (var item in GameCatalog.Scan())
            {
                inventory.Game(item);
                if (item == null || String.IsNullOrEmpty(item.Root)) continue;
                folders.Add(item.Root);
                if (String.IsNullOrEmpty(item.Evidence)) continue;
                string local = Path.GetDirectoryName(item.Evidence);
                if (Same.Equals(Path.GetFileName(local),"AntiCheatExpert")) local = Path.GetDirectoryName(local);
                if (!String.IsNullOrEmpty(local) && local.StartsWith(item.Root.TrimEnd('\\') + "\\",StringComparison.OrdinalIgnoreCase))
                    folders.Add(local);
            }
            foreach (string folder in folders)
            {
                try
                {
                    int count = 0;
                    foreach (string path in Directory.EnumerateFiles(folder,"*.exe",SearchOption.TopDirectoryOnly))
                    {
                        if (++count > 256) { inventory.GameUnknown = true; break; }
                        inventory.Candidate(path);
                    }
                }
                catch (Exception) { inventory.GameUnknown = true; }
            }
        }

        private static void ReadProcesses(Inventory inventory)
        {
            // No session filter: other signed-in users can still have a game open.
            using (var query = new ManagementObjectSearcher("SELECT Name, ExecutablePath FROM Win32_Process"))
            {
                query.Options.Timeout = TimeSpan.FromSeconds(3);
                query.Options.Rewindable = false;
                using (var rows = query.Get())
                foreach (ManagementObject row in rows)
                using (row)
                {
                    try { inventory.Process(row["Name"] as string,row["ExecutablePath"] as string); }
                    catch (Exception) { inventory.ProcessUnknown = true; }
                }
            }
        }

        internal static ComponentReport Inspect()
        {
            var inventory = new Inventory();
            try { ReadGames(inventory); }
            catch (Exception) { inventory.GameUnknown = true; }
            try { ReadServices(inventory); }
            catch (Exception) { inventory.RegistrationUnknown = true; }
            try { ReadProcesses(inventory); }
            catch (Exception) { inventory.ProcessUnknown = true; }
            return inventory.Report();
        }
    }
}
