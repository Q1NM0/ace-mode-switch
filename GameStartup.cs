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
        internal bool AuditPartial;
        internal int VendorCount;
        internal string Key, Description, Command;
        internal Plan Change;
        internal string Title { get { return Game == null ? "已移除游戏的自启项" : Game.Name; } }
        internal string PresetId
        {
            get
            {
                if(!Available || Shared || Game==null) return null;
                return Key==GameStartup.China ? "china" :
                    GameStartup.IsExtra(Key) ? Key.Substring(GameStartup.Prefix.Length) : null;
            }
        }
        // Additional evidence is never part of a write plan or eligibility check.
        internal readonly List<StartupSource> Sources=new List<StartupSource>();
        internal string[] OtherSources=new string[0];
        internal int VendorTotal { get { return VendorCount+OtherSources.Length; } }
        internal string VendorNotice { get { return NoticeFor(ManagedOn); } }
        internal string NoticeFor(bool selected)
        {
            if(VendorTotal==0) return null;
            var labels=new List<string>();
            if(VendorCount>0) labels.Add("Windows 登录项");
            labels.AddRange(OtherSources.Distinct());
            string from=String.Join("、",labels)+" · ";
            if(Shared) return from+"共用启动器可能自行打开，请在平台中核对。";
            return from+(selected || VendorTotal>1 ? "有多个启动来源，可能重复打开。" :
                "日常模式下启动器也可能打开。");
        }
    }

    // The confirmation sheet owns only intent. Rebuild both the catalog and the
    // one-slot changes under the mode lock before adding them to its transaction.
    internal sealed class GameChoices
    {
        internal readonly StartupOption[] Items;
        private readonly HashSet<string> changed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        internal GameChoices(IEnumerable<StartupOption> items)
        {
            Items=items.Where(o=>o.Game!=null && (o.Available || o.VendorTotal!=0)).ToArray();
        }
        internal static GameChoices Load()
        {
            try { return new GameChoices(StartupSources.Annotate(GameStartup.SwitchOptions(new SystemStore()))); }
            catch(Exception) { return null; } // An optional scan must not prevent switching.
        }
        internal bool Covers(Edit edit)
        {
            return edit.GameTransfer && Items.Any(o=>o.Available && o.Key==edit.Slot.Name);
        }
        internal void Select(StartupOption option,bool enabled)
        {
            if(!option.Available || !Items.Contains(option)) throw new InvalidOperationException("请重新核对游戏自启。");
            if(enabled==option.ManagedOn) changed.Remove(option.Key);
            else changed.Add(option.Key);
        }
        internal bool Changed { get { return changed.Count!=0; } }
        internal void Merge(Plan plan,IEnumerable<StartupOption> fresh)
        {
            foreach(var choice in Items.Where(o=>changed.Contains(o.Key)))
            {
                var current=fresh.SingleOrDefault(o=>o.Key==choice.Key);
                if(current==null || !current.Available || current.Shared || current.Game==null ||
                    current.ManagedOn!=choice.ManagedOn || current.VendorCount!=choice.VendorCount ||
                    current.Game.Name!=choice.Game.Name ||
                    !String.Equals(current.Game.Root,choice.Game.Root,StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(current.Game.Launcher,choice.Game.Launcher,StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(current.Game.Evidence,choice.Game.Evidence,StringComparison.OrdinalIgnoreCase) ||
                    !current.Change.Matches(choice.Change) || current.Change.Edits.Count!=1)
                    throw new InvalidOperationException("游戏安装或自启设置已变化，请刷新后重新选择。");
                var edit=current.Change.Edits[0];
                if(edit.Slot.Hive!=RegistryHive.CurrentUser || edit.Slot.Name!=choice.Key ||
                    (edit.Slot.Path!=StartupAudit.Run && edit.Slot.Path!=GameStartup.Paused) ||
                    plan.Edits.Any(e=>!e.GameTransfer && e.Slot.Name==choice.Key))
                    throw new InvalidOperationException("游戏自启设置冲突，请在「游戏自启」中核对。");
                // An opt-out replaces the paused-to-active move. Record this as
                // a real preference change so Backup Center can also undo it.
                plan.Edits.RemoveAll(e=>e.GameTransfer && e.Slot.Name==choice.Key);
                plan.Edits.Add(edit);
            }
        }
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
        private static void NativeEntries(StartupOption option,Plan p, RegistryHive hive,RegistryView view,bool switching)
        {
            var game = option.Game;
            if (game == null || String.IsNullOrWhiteSpace(game.Launcher)) return;
            string group = view == View ? "Run" : "Run32";
            string tray=game.TrayLauncher;
            foreach (string name in p.Names(hive,view,Run))
            {
                if (name.StartsWith("LocalAceSwitch.",StringComparison.OrdinalIgnoreCase) || Same(name,"ACE-Tray")) continue;
                var command = p.Value(hive,view,Run,name) as string;
                var path=ClientInfo.CommandPath(command);
                bool primary=Same(path,game.Launcher);
                if (!primary && (tray==null || !Same(path,tray))) continue;
                if (!Allowed(p,hive,group,name)) continue;
                if (hive==Machine && p.Value(User,View,Run,name)==null && !Allowed(p,User,group,name)) continue;
                option.VendorCount++;
                string scope=hive==User ? "当前用户" : view==View ? "所有用户" : "所有用户 · 32 位";
                option.Sources.Add(new StartupSource(StartupManager.Logins,"Windows 登录项 · "+scope,name));
                // Secondary tray entries and shared platforms are advisory only.
                if(primary && !option.Shared)
                {
                    option.NativeOn = true;
                    if(!switching) LauncherPlan.SetApproval(p,hive,group,name,false);
                }
            }
        }
        internal static StartupOption Read(SystemStore store, GameInfo game, string key, bool shared,bool switching=false)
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
            NativeEntries(option,p,User,View,switching);
            NativeEntries(option,p,Machine,View,switching);
            NativeEntries(option,p,Machine,RegistryView.Registry32,switching);
            option.Enabled = option.ManagedOn || option.NativeOn;
            // Mode changes may only edit this tool's game preference. Never
            // re-enable a Windows opt-out or add a second startup source.
            if(switching && (shared || game==null || !Allowed(p,User,"Run",key) ||
                (ours && store.Read(At(parked ? Paused : Run,key)).Kind!=RegistryValueKind.String) ||
                (!option.ManagedOn && option.VendorCount!=0))) return option;
            bool remove = option.Enabled || (game == null && ours);
            if(!switching && !remove && option.VendorCount!=0)
                p.Check(false,"请先在启动器中关闭它自己的自启，避免重复打开。");
            if (remove && !switching)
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
                if(switching && p.Issues.Count==0 && target!=null)
                {
                    if(!ours) p.Set(User,View,Run,key,target);
                    else if(Same(command,target)) p.Set(User,View,parked ? Paused : Run,key,null);
                    else p.Check(false,"游戏登录启动项已有变化，请先核对。");
                }
                else if (p.Issues.Count == 0 && target != null)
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
                option.VendorCount!=0 ? "本工具未安排自启" :
                !String.IsNullOrEmpty(game.SteamId) ? "已关闭 · Steam 单款游戏" : "已关闭";
            return option;
        }

        internal static List<StartupOption> Scan(string folder = null)
        {
            return StartupSources.Annotate(ScanEntries(new SystemStore(),folder,false));
        }
        internal static List<StartupOption> SwitchOptions(SystemStore store)
        {
            return ScanEntries(store,null,true);
        }
        private static List<StartupOption> ScanEntries(SystemStore store,string folder,bool switching)
        {
            var games = GameCatalog.Scan(folder);
            var results = new List<StartupOption>();
            foreach (var game in games)
            {
                string key = game.IsValorant ? China : Prefix + GameEntry.Id(game);
                if (results.Any(r => r.Key == key)) continue;
                bool shared = game.Launcher != null && games.Any(x => x != game && Same(x.Launcher,game.Launcher));
                try { results.Add(Read(store,game,key,shared,switching)); }
                catch (Exception) {
                    var blocked = new Plan(store);
                    blocked.Check(false,"暂时无法核对该游戏的自启状态，请刷新。");
                    results.Add(new StartupOption { Game = game, Key = key, Description = "待核对", Change = blocked });
                }
            }
            if(switching) return results;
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
                    var valid = ScanEntries(new SystemStore(),null,false).SingleOrDefault(item => item.Key == choice.Key);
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
