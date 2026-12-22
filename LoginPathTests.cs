using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // Run from the build directory. All settings, including the encrypted
    // backup, live in this store. No installed program or game is launched.
    internal static class LoginPathTests
    {
        private const RegistryHive User = RegistryHive.CurrentUser;
        private const RegistryView Native = RegistryView.Registry64;
        private const string Run = StartupAudit.Run;
        private const string Id = "0123456789abcdef0123456789abcdef";
        private const string Game = GameStartup.Prefix + Id;
        private const string Client = @"D:\游戏目录\Game Client\aclos-launcher.exe";

        private sealed class MemoryStore : SystemStore
        {
            private readonly Dictionary<string,Setting> values = new Dictionary<string,Setting>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            internal override string[] Names(RegistryHive hive, RegistryView view, string path)
            {
                Check(hive == User && view == Native && (path == Run || path==GameStartup.Paused),
                    "Only this account's startup preferences may be enumerated");
                if(path==GameStartup.Paused) return new string[0];
                return names.ToArray();
            }
            internal override Setting Read(Slot slot)
            {
                Setting value;
                return values.TryGetValue(slot.Id,out value) ? value : Setting.From(null);
            }
            internal override void Write(Slot slot,Setting value)
            {
                if (slot.Hive == User && slot.View == Native && slot.Path == Run)
                {
                    if (value.Data == null) names.Remove(slot.Name);
                    else names.Add(slot.Name);
                }
                values[slot.Id] = value;
            }
            internal override void CheckServiceAccess(string name) { throw new InvalidOperationException(name); }
        }

        private static void Check(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        private static Slot Key(string name)
        {
            return new Slot { Hive = User, View = Native, Path = Run, Name = name };
        }
        private static void Reject(string name,Setting value)
        {
            Check(value.Same(GameStartup.CurrentHelperSetting(name,value)), "Unexpected migration for " + name);
        }

        private static int Main()
        {
            string old = InstallLocation.LegacyHelper, current = InstallLocation.Helper;
            Check(!String.Equals(old,current,StringComparison.OrdinalIgnoreCase), "Run tests outside the legacy install folder");
            Check(InstallLocation.IsHelperPath(old) && InstallLocation.IsHelperPath(current), "Known paths");
            string game = "\"" + old + "\" game " + Id;
            string china = "\"" + old + "\" china \"" + Client + "\"";
            string verify = StartupAudit.Create(false,true,63000000000L).Replace(current,old);
            Check(GameStartup.Owned(Game,game) && LauncherPlan.ReadHelperTarget(china,GameStartup.China) == Client, "Legacy commands");
            var parsed = StartupAudit.Parse(verify);
            Check(parsed != null && !parsed.Ace && parsed.Restart && parsed.Boot == 63000000000L, "Legacy verification");

            string unknown = @"D:\Unrelated application\ModeLogin.exe";
            Reject(Game, Setting.From(game.Replace(old,unknown)));
            Reject(Game, Setting.From(game.Replace(old,old + @"\..\ModeLogin.exe")));
            Reject(Game, Setting.From(game.Replace("\"","")));
            Reject(Game, Setting.From(game + " --extra"));
            Reject(Game, Setting.From(game.Replace(Id,new string('b',32))));
            Reject(Game, new Setting(game,RegistryValueKind.ExpandString));
            Reject(GameStartup.China, Setting.From(china.Replace(old,unknown)));
            Reject(GameStartup.China, Setting.From(china + " /arg"));
            Reject(GameStartup.China, Setting.From(china.Replace(Client,@"..\aclos-launcher.exe")));
            Reject(StartupAudit.Name, Setting.From(verify.Replace(old,unknown)));
            Reject(StartupAudit.Name, Setting.From(verify + " extra"));
            Reject(StartupAudit.Name, Setting.From(verify.Replace(" boot "," reboot ")));

            var store = new MemoryStore();
            var initial = new Plan(store);
            initial.Set(User,Native,Run,Game,game);
            initial.Set(User,Native,Run,GameStartup.China,china);
            var backedUp = Baseline.WithBackup(store,initial);
            Engine.ApplyReadBack(store,backedUp);
            var record = backedUp.Edits.Single(Baseline.IsRecord);
            store.Write(Key(StartupAudit.Name),Setting.From(verify));
            store.Write(Key("Unrelated"),Setting.From(game));
            var approval = Key(Game);
            approval.Path = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            var disabled = Setting.From(new byte[] { 3,0,0,0,0,0,0,0,0,0,0,0 });
            store.Write(approval,disabled);

            store.Write(Key(GameStartup.China),Setting.From(china.Replace("Game Client","Other Client")));
            Check(GameStartup.LoginPathChanges(store).Issues.Count > 0, "Foreign changes must still block migration");
            store.Write(Key(GameStartup.China),Setting.From(china));
            var plan = GameStartup.LoginPathChanges(store);
            Check(plan.Issues.Count == 0 && plan.Edits.Count == 3, "Expected three owned entries");
            // Simulate another program touching the value during migration.
            var changed = plan.Edits.Last().Slot;
            store.Write(changed,Setting.From("other"));
            bool blocked = false;
            try { Engine.ApplyReadBack(store,plan); }
            catch (InvalidOperationException) { blocked = true; }
            Check(blocked && plan.Edits.All(e => e.Slot == changed ? (string)store.Read(e.Slot).Data == "other" :
                store.Read(e.Slot).Same(e.Before)), "Compare and rollback");
            store.Write(changed,plan.Edits.Last().Before);

            Engine.ApplyReadBack(store,GameStartup.LoginPathChanges(store));
            Check((string)store.Read(Key(Game)).Data == GameStartup.ExtraCommand(Game), "Game path");
            Check((string)store.Read(Key(GameStartup.China)).Data == china.Replace(old,current), "Client argument");
            Check((string)store.Read(Key(StartupAudit.Name)).Data == verify.Replace(old,current), "Verification arguments");
            Check((string)store.Read(Key("Unrelated")).Data == game && store.Read(approval).Same(disabled), "Startup preferences");
            Check(store.Read(record.Slot).Same(record.After), "Encrypted backup must be unchanged");
            Check(GameStartup.LoginPathChanges(store).Edits.Count == 0, "Repeated migration");
            var pause=new Plan(store);
            GameStartup.Transfer(store,pause,true);
            Baseline.CheckConflicts(store,pause);
            Check(pause.Issues.Count==0 && pause.Edits.Count==2,"Only approved preferences should move");
            Engine.ApplyReadBack(store,pause);
            Check(store.Read(Key(Game)).Same(Setting.From(GameStartup.ExtraCommand(Game))) &&
                store.Read(approval).Same(disabled) && store.Read(Key(GameStartup.China)).Data==null &&
                store.Read(record.Slot).Same(record.After),"Windows opt-out or backup changed");
            var repeat=new Plan(store);
            GameStartup.Transfer(store,repeat,true);
            Check(repeat.Edits.Count==0,"Daily migration repeated");
            var restore = Baseline.Restore(store);
            Check(restore.Issues.Count == 0 && restore.Edits.Count == 3, "Restore after migration");
            Engine.ApplyReadBack(store,restore);
            Check(store.Read(Key(Game)).Data == null && store.Read(Key(GameStartup.China)).Data == null &&
                !Baseline.Exists(store) && store.Read(approval).Same(disabled), "Original values");

            // A saved, originally enabled entry maps to the current executable.
            // Missing installation evidence must still prevent enabling the game.
            store.Write(Key(GameStartup.China),Setting.From(china));
            var disable = new Plan(store);
            disable.Set(User,Native,Run,GameStartup.China,null);
            Engine.ApplyReadBack(store,Baseline.WithBackup(store,disable));
            var unavailable = Baseline.Restore(store);
            Check(unavailable.Issues.Count > 0 &&
                (string)unavailable.Edits.Single(e => e.Slot.Name == GameStartup.China).After.Data == china.Replace(old,current) &&
                store.Read(Key(GameStartup.China)).Data == null, "Saved helper path and missing launcher check");
            Console.WriteLine("PASS: login path migration, ownership, backup, rollback and restore");
            return 0;
        }
    }
}
