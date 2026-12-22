using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal sealed class StartupOption
    {
        internal GameInfo Game;
        internal bool Enabled, NativeOn, ManagedOn, Available, Shared;
        internal string Key, Description, Command;
        internal Plan Change;
        internal string Title { get { return Game == null ? "已移除游戏的自启项" : Game.Name; } }
    }

    internal static class GameStartup
    {
        internal const string Prefix = "LocalAceSwitch.Game.";
        internal const string China = "LocalAceSwitch.China";
        private const string Run = StartupAudit.Run;
        // A paused selection is the same logical game preference as its Run
        // value, but Explorer never executes anything under this private key.
        internal const string Paused = @"Software\LocalAceSwitch\PausedGames";
        private const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        private const RegistryHive User = RegistryHive.CurrentUser;
        private const RegistryHive Machine = RegistryHive.LocalMachine;
        private const RegistryView View = RegistryView.Registry64;
        private static bool Same(string a,string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
        internal static bool Daily(Plan plan)
        {
            return Object.Equals(plan.Value(Machine,View,@"SYSTEM\CurrentControlSet\Services\ACE-BOOT","Start"),4)
                && plan.Value(Machine,View,Run,"ACE-Tray")==null;
        }
        internal static Slot At(string path,string name)
        {
            return new Slot { Hive=User, View=View, Path=path, Name=name };
        }
        internal static bool IsExtra(string name)
        {
            return name != null && name.StartsWith(Prefix,StringComparison.Ordinal) && GameEntry.IsId(name.Substring(Prefix.Length));
        }
        internal static string ExtraCommand(string name)
        {
            return IsExtra(name) ? "\"" + LauncherPlan.LoginHelper + "\" game " + name.Substring(Prefix.Length) : null;
        }
        internal static bool Owned(string name, string command)
        {
            if (String.IsNullOrEmpty(command)) return false;
            if (Same(name,China)) return LauncherPlan.ReadHelperTarget(command,China) != null;
            if (!IsExtra(name)) return false;
            string helper = ClientInfo.CommandPath(command);
            return helper != null && InstallLocation.IsHelperPath(helper) &&
                command == "\"" + helper + "\" game " + name.Substring(Prefix.Length);
        }

        // Only the executable of an exact, app-owned Run value may move. Never
        // derive the new executable from a registry value or execute the old one.
        internal static Setting CurrentHelperSetting(string name, Setting before)
        {
            var command = before.Data as string;
            if (before.Kind != RegistryValueKind.String || String.IsNullOrEmpty(command)) return before;
            bool verify = name == StartupAudit.Name;
            if (verify ? StartupAudit.Parse(command) == null : !Owned(name,command)) return before;
            string helper = ClientInfo.CommandPath(command);
            if (helper == null || helper == LauncherPlan.LoginHelper) return before;
            string parameters = command.Substring(helper.Length + 2);
            if (Same(name,China) && !parameters.StartsWith(" china \"",StringComparison.Ordinal)) return before;
            return Setting.From("\"" + LauncherPlan.LoginHelper + "\"" + parameters);
        }

        internal static void Transfer(SystemStore store,Plan plan,bool pause,bool restore=false)
        {
            string source=pause ? Run : Paused, target=pause ? Paused : Run;
            foreach(var name in store.Names(User,View,source).OrderBy(n=>n,StringComparer.Ordinal))
            {
                if(name!=China && !IsExtra(name)) continue;
                var from=At(source,name);
                if(restore && plan.Edits.Any(e=>Same(e.Slot.Id,from.Id))) continue;
                var before=store.Read(from);
                if(before.Kind!=RegistryValueKind.String || !Owned(name,before.Data as string)) continue;
                // An explicit Windows opt-out must never be turned back on. Keep
                // that entry and its approval together, exactly as the user left it.
                if(!Allowed(plan,User,"Run",name)) continue;
                var to=At(target,name);
                var current=store.Read(to);
                var wanted=CurrentHelperSetting(name,before);
                if(!Same(ClientInfo.CommandPath(wanted.Data as string),LauncherPlan.LoginHelper))
                {
                    plan.Check(false,"游戏登录助手位置不匹配，请先核对自启设置。");
                    continue;
                }
                var existing=plan.Edits.FirstOrDefault(e=>Same(e.Slot.Id,to.Id));
                if(current.Data!=null || (existing!=null && !existing.After.Same(wanted)))
                {
                    plan.Check(false,"游戏自启记录冲突，请先核对「游戏自启」及 Windows 启动应用。");
                    continue;
                }
                if(existing==null)
                    plan.Edits.Add(new Edit { Slot=to, Before=current, After=wanted, GameTransfer=true });
                else existing.GameTransfer=true;
                plan.Edits.Add(new Edit { Slot=from, Before=before, After=Setting.From(null), GameTransfer=true });
            }
        }

        internal static Plan LoginPathChanges(SystemStore store)
        {
            var plan = new Plan(store);
            Edit verification = null;
            foreach (var path in new[]{Run,Paused})
            foreach (var name in store.Names(User,View,path))
            {
                if (name != China && name != StartupAudit.Name && !IsExtra(name)) continue;
                if(path==Paused && name==StartupAudit.Name) continue;
                var slot=At(path,name);
                var before = store.Read(slot);
                var after = CurrentHelperSetting(name,before);
                if (before.Same(after)) continue;
                var edit = new Edit { Slot = slot, Before = before, After = after };
                if (name == StartupAudit.Name) verification = edit;
                else plan.Edits.Add(edit);
            }
            // The one-time verification entry is deliberately not in the backup.
            Baseline.CheckConflicts(store,plan);
            if (verification != null) plan.Edits.Add(verification);
            return plan;
        }

        internal static int MigrateLoginPaths()
        {
            string binary = System.Reflection.Assembly.GetExecutingAssembly().Location;
            if (!InstallLocation.IsInstalled || !Same(binary,Path.Combine(InstallLocation.Folder,"AceModeSwitch.exe"))) return 0;
            int changed = 0;
            Engine.WithLock(delegate {
                var store = new SystemStore();
                var plan = LoginPathChanges(store);
                if (plan.Edits.Count!=0)
                {
                    if (!InstallLocation.IsHelperPath(LauncherPlan.LoginHelper) || !File.Exists(LauncherPlan.LoginHelper))
                        throw new InvalidOperationException("新安装目录中缺少可用的登录助手，已保留登录项。");
                    Engine.ApplyReadBack(store,plan);
                    changed=plan.Edits.Count;
                }
                // Upgrade a previously saved Daily profile on first normal open.
                // A conflict leaves the UI accessible for diagnosis and review.
                var legacy=new Plan(store);
                if(Daily(legacy))
                {
                    Transfer(store,legacy,true);
                    Baseline.CheckConflicts(store,legacy);
                    if(legacy.Issues.Count==0 && legacy.Edits.Count!=0 && Daily(legacy))
                    {
                        Engine.ApplyReadBack(store,legacy);
                        changed+=legacy.Edits.Count;
                    }
                }
            });
            return changed;
        }
        private static bool Allowed(Plan plan, RegistryHive hive, string group,string name)
        {
            var data = plan.Value(hive,View,Approval+group,name);
            if (data == null) return true;
            var bytes = data as byte[];
            int status = bytes != null && bytes.Length == 12 ? BitConverter.ToInt32(bytes,0) : -1;
            plan.Check(status == 2 || status == 3 || status == 6,"Windows 启动许可状态无法识别，请先在启动应用中核对。");
            return status == 2 || status == 6;
        }
        private static void NativeEntries(StartupOption option,Plan p, RegistryHive hive,RegistryView view)
        {
            var game = option.Game;
            if (game == null || String.IsNullOrWhiteSpace(game.Launcher) || option.Shared) return;
            string group = view == View ? "Run" : "Run32";
            foreach (string name in p.Names(hive,view,Run))
            {
                if (name.StartsWith("LocalAceSwitch.",StringComparison.OrdinalIgnoreCase) || Same(name,"ACE-Tray")) continue;
                var command = p.Value(hive,view,Run,name) as string;
                if (!Same(ClientInfo.CommandPath(command), game.Launcher)) continue;
                if (Allowed(p,hive,group,name))
                {
                    option.NativeOn = true;
                    LauncherPlan.SetApproval(p,hive,group,name,false);
                }
            }
        }
        internal static StartupOption Read(SystemStore store, GameInfo game, string key, bool shared)
        {
            var p = new Plan(store);
            var option = new StartupOption { Game = game, Key = key, Shared = shared, Change = p };
            object active = p.Value(User,View,Run,key);
            object saved = p.Value(User,View,Paused,key);
            bool parked = saved!=null;
            p.Check(!parked || active==null,"同一游戏存在两条自启记录，请先核对。");
            object existing = saved ?? active;
            string command = existing as string;
            bool ours = Owned(key,command);
            p.Check(ours || existing == null, "同名自启项属于其他程序，已保留。");
            option.Command = command;
            option.ManagedOn = ours && Allowed(p,User,"Run",key);
            NativeEntries(option,p,User,View);
            NativeEntries(option,p,Machine,View);
            NativeEntries(option,p,Machine,RegistryView.Registry32);
            option.Enabled = option.ManagedOn || option.NativeOn;
            bool remove = option.Enabled || (game == null && ours);
            if (remove)
            {
                if (ours) p.Set(User,View,parked ? Paused : Run,key,null);
            }
            else if (game != null)
            {
                p.Check(!shared,"多款游戏共用这个启动器，请在平台中管理，避免影响其他游戏。");
                string target = null;
                if (game.IsValorant)
                {
                    p.ClientPath = ClientInfo.InstalledPath(p.Value);
                    bool ok = p.ClientPath != null && Same(p.ClientPath,game.Launcher) && ClientInfo.VerifyPublisher(p.ClientPath);
                    p.Check(ok,"找不到已验证的无畏契约官方启动器。");
                    if (ok) target = "\"" + LauncherPlan.LoginHelper + "\" china \"" + p.ClientPath + "\"";
                }
                else
                {
                    p.Check(IsExtra(key) && GameEntry.Eligible(game),
                        "未找到可单独验证的游戏入口，请在官方平台中管理自启。");
                    target = ExtraCommand(key);
                }
                p.Check(File.Exists(LauncherPlan.LoginHelper),"未找到登录助手，请修复工具安装。");
                p.Check(File.Exists(game.Evidence),"游戏安装记录已变化，请重新扫描。");
                if (p.Issues.Count == 0 && target != null)
                {
                    bool pause=Daily(p);
                    bool move=ours && parked!=pause;
                    if(move && !Same(command,target))
                        p.Check(false,"游戏登录启动项已有变化，请先核对。");
                    p.Set(User,View,pause ? Paused : Run,key,target);
                    if(move)
                    {
                        p.Set(User,View,parked ? Paused : Run,key,null);
                        foreach(var edit in p.Edits)
                            if(edit.Slot.Hive==User && Same(edit.Slot.Name,key) &&
                                (Same(edit.Slot.Path,Paused) || Same(edit.Slot.Path,Run)))
                                edit.GameTransfer=true;
                    }
                    LauncherPlan.SetApproval(p,User,"Run",key,true);
                }
            }
            Baseline.CheckConflicts(store,p);
            option.Available = p.Issues.Count == 0 && p.Edits.Count != 0;
            option.Description = option.NativeOn ? (option.ManagedOn ? "原有自启与本工具均开启" : "原有启动器 · 每次登录") :
                option.ManagedOn ? (parked ? "已选择 · 日常模式暂停" : "已开启 · 仅 ACE 模式") :
                game == null ? "旧记录 · 未启用" : shared ? "共享启动器" :
                !String.IsNullOrEmpty(game.SteamId) ? "已关闭 · Steam 单款游戏" : "已关闭";
            return option;
        }

        internal static List<StartupOption> Scan(string folder = null)
        {
            var games = GameCatalog.Scan(folder);
            var store = new SystemStore();
            var results = new List<StartupOption>();
            foreach (var game in games)
            {
                string key = game.IsValorant ? China : Prefix + GameEntry.Id(game);
                if (results.Any(r => r.Key == key)) continue;
                bool shared = game.Launcher != null && games.Any(x => x != game && Same(x.Launcher,game.Launcher));
                try { results.Add(Read(store,game,key,shared)); }
                catch (Exception) {
                    var blocked = new Plan(store);
                    blocked.Check(false,"暂时无法核对该游戏的自启状态，请刷新。");
                    results.Add(new StartupOption { Game = game, Key = key, Description = "待核对", Change = blocked });
                }
            }
            foreach (var path in new[]{Run,Paused})
            foreach (var name in store.Names(User,View,path))
            {
                if ((!IsExtra(name) && !Same(name,China)) || results.Any(r => Same(r.Key,name))) continue;
                var cmd = new Plan(store).Value(User,View,path,name) as string;
                if (Owned(name,cmd)) results.Add(Read(store,null,name,false));
            }
            return results;
        }

        internal static void Commit(SystemStore store,StartupOption choice)
        {
            if (choice == null || !choice.Available) throw new InvalidOperationException("没有可保存的更改。");
            var current = Read(store,choice.Game,choice.Key,choice.Shared);
            if (!current.Available || current.Enabled != choice.Enabled || current.Command != choice.Command ||
                !current.Change.Matches(choice.Change))
                throw new InvalidOperationException("自启项发生变化，未写入设置，请重新扫描。");
            var protectedPlan = Baseline.WithBackup(store,current.Change);
            Engine.ApplyReadBack(store,protectedPlan);
        }
        internal static void Apply(StartupOption choice)
        {
            try
            {
                Engine.WithLock(delegate {
                    var valid = Scan().SingleOrDefault(item => item.Key == choice.Key);
                    if (valid == null || valid.Shared != choice.Shared || (valid.Game == null) != (choice.Game == null) ||
                        (valid.Game != null && (!Same(valid.Game.Root,choice.Game.Root) || !Same(valid.Game.Launcher,choice.Game.Launcher))))
                        throw new InvalidOperationException("安装记录发生变化或未登记，未写入设置。");
                    Commit(new SystemStore(),choice);
                });
                Activity.Log("游戏自启", choice.Enabled || choice.Game == null ? "已关闭一项登录启动" : "已开启一项 ACE 模式自启");
            }
            catch (Exception error) { Activity.Log("自启失败",Engine.FailureReason(error)); throw; }
        }
        internal static Plan Cleanup(SystemStore store)
        {
            var plan = new Plan(store);
            Engine.RemoveStartupOptions(plan);
            foreach (var path in new[]{Run,Paused})
            foreach (string name in plan.Names(User,View,path))
                if ((Same(name,China) || IsExtra(name)) && Owned(name,plan.Value(User,View,path,name) as string))
                    plan.Set(User,View,path,name,null);
            return plan;
        }
    }
}
