using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // The protected record holds only settings actually touched by this account.
    // It is part of the same checked write/rollback sequence as the mode edits.
    internal static class Baseline
    {
        private const string Location = @"SOFTWARE\LocalAceSwitch\Profiles";
        private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string Ace = @"SYSTEM\CurrentControlSet\Services\ACE-BOOT";
        private static readonly byte[] Purpose = Encoding.ASCII.GetBytes("LocalAceSwitch.Profile.v1");
        private const RegistryHive Machine = RegistryHive.LocalMachine;
        private const RegistryHive User = RegistryHive.CurrentUser;
        private const RegistryView Native = RegistryView.Registry64;
        private static readonly Slot Record = GetSlot();
        private static Slot GetSlot()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new Slot { Hive = Machine, View = Native, Path = Location, Name = identity.User.Value };
        }

        internal static bool IsRecord(Edit e) { return e.Slot.Id == Record.Id; }
        internal static bool Exists(SystemStore store) { return store.Read(Record).Data != null; }
        internal static DateTime? CreatedLocal(SystemStore store)
        {
            Setting record = store.Read(Record);
            if (record.Data == null) return null;
            return Load(record).Created.ToLocalTime();
        }

        // This is a preview only. Its Before value binds confirmation to the exact
        // authenticated blob, so a newer backup cannot be discarded by a stale plan.
        internal static Plan Discard(SystemStore store)
        {
            var plan = new Plan(store);
            Setting record = store.Read(Record);
            if (record.Data == null)
            {
                plan.Check(false, "此账户没有可放弃的配置备份。");
                return plan;
            }
            plan.BackupTime = Load(record).Created.ToLocalTime();
            plan.Edits.Add(new Edit { Slot = Record, Before = record, After = Setting.From(null) });
            return plan;
        }

        private sealed class Item
        {
            internal Slot Slot;
            internal Setting Original, Latest;
            internal string Context;
        }
        private sealed class History
        {
            internal DateTime Created = DateTime.UtcNow;
            internal readonly List<Item> Items = new List<Item>();
        }
        private static void Ensure(bool ok)
        {
            if (!ok) throw new InvalidDataException("配置备份格式不受支持，未写入设置。");
        }
        private static bool Equal(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        private static void CheckSlot(Slot s)
        {
            Ensure((s.Hive == Machine || s.Hive == User) && s.View == Native && !String.IsNullOrEmpty(s.Name));
            if (s.Service != null)
                Ensure(s.Service == "ACE-BOOT" && s.Hive == Machine && s.Name == "Start" && s.Path == Ace);
            else if (Equal(s.Path, Run))
                Ensure(s.Hive == Machine ? s.Name == "ACE-Tray" : s.Name == "LocalAceSwitch.China" || GameStartup.IsExtra(s.Name));
            else if (s.Path == @"SOFTWARE\LocalAceSwitch")
                Ensure(s.Hive == Machine && s.Name == "TrayCommand");
            else Ensure(Equal(s.Path, Approval) || (s.Hive == Machine && Equal(s.Path, Approval + "32")));
        }

        private static void WriteSetting(BinaryWriter w, Setting x)
        {
            w.Write((int)x.Kind);
            if (x.Data == null) { Ensure(x.Kind == RegistryValueKind.None); return; }
            switch (x.Kind)
            {
                case RegistryValueKind.DWord: w.Write((int)x.Data); break;
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString: w.Write((string)x.Data); break;
                case RegistryValueKind.Binary:
                    var b = (byte[])x.Data;
                    Ensure(b.Length == 12);
                    w.Write(b);
                    break;
                default: throw new InvalidDataException("无法完整备份异常类型的设置，已取消操作。");
            }
        }
        private static Setting ReadSetting(BinaryReader r)
        {
            var kind = (RegistryValueKind)r.ReadInt32();
            switch (kind)
            {
                case RegistryValueKind.None: return Setting.From(null);
                case RegistryValueKind.DWord: return Setting.From(r.ReadInt32());
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString: return new Setting(r.ReadString(), kind);
                case RegistryValueKind.Binary:
                    byte[] b = r.ReadBytes(12);
                    Ensure(b.Length == 12);
                    return Setting.From(b);
                default: throw new InvalidDataException("无效的备份值。");
            }
        }
        private static byte[] Save(History h)
        {
            using (var stream = new MemoryStream())
            using (var w = new BinaryWriter(stream, Encoding.UTF8))
            {
                Ensure(h.Items.Count > 0 && h.Items.Count <= 128);
                w.Write(1);
                w.Write(h.Created.Ticks);
                w.Write(h.Items.Count);
                foreach (var item in h.Items)
                {
                    var s = item.Slot;
                    CheckSlot(s);
                    w.Write(s.Hive == Machine);
                    w.Write(s.Path);
                    w.Write(s.Name);
                    w.Write(s.Service != null);
                    w.Write(item.Context ?? "");
                    WriteSetting(w, item.Original);
                    WriteSetting(w, item.Latest);
                }
                w.Flush();
                Ensure(stream.Length < 250000);
                return ProtectedData.Protect(stream.ToArray(), Purpose, DataProtectionScope.CurrentUser);
            }
        }
        // A drive change changes the helper path, not the saved game preference.
        // Project only recognized commands in memory. Keep the DPAPI blob intact
        // until a real setting edit, and retain raw values for compare-and-write.
        private static Setting InstalledValue(Slot slot, Setting value)
        {
            return slot.Hive == User && Equal(slot.Path,Run)
                ? GameStartup.CurrentHelperSetting(slot.Name,value) : value;
        }

        private static History Load(Setting value)
        {
            if (value.Data == null) return new History();
            try
            {
                byte[] bytes = value.Data as byte[];
                Ensure(value.Kind == RegistryValueKind.Binary && bytes != null && bytes.Length > 0 && bytes.Length < 262144);
                using (var stream = new MemoryStream(ProtectedData.Unprotect(bytes, Purpose, DataProtectionScope.CurrentUser)))
                using (var r = new BinaryReader(stream, new UTF8Encoding(false,true)))
                {
                    Ensure(r.ReadInt32() == 1);
                    var h = new History { Created = new DateTime(r.ReadInt64(), DateTimeKind.Utc) };
                    int n = r.ReadInt32();
                    Ensure(n > 0 && n <= 128);
                    for (int i=0; i<n; i++)
                    {
                        var s = new Slot { Hive = r.ReadBoolean() ? Machine : User, View = Native, Path = r.ReadString(),
                            Name = r.ReadString(), Service = r.ReadBoolean() ? "ACE-BOOT" : null };
                        CheckSlot(s);
                        Ensure(!h.Items.Any(x => Equal(x.Slot.Id, s.Id)));
                        h.Items.Add(new Item { Slot = s, Context = r.ReadString(),
                            Original = InstalledValue(s,ReadSetting(r)), Latest = InstalledValue(s,ReadSetting(r)) });
                    }
                    Ensure(stream.Position == stream.Length);
                    return h;
                }
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("无法验证此账户的配置备份。原备份已保留，未写入设置。", e);
            }
        }
        private static string Context(SystemStore store, Slot s)
        {
            if (!s.Path.StartsWith(Approval, StringComparison.OrdinalIgnoreCase) ||
                Equal(s.Name,"ACE-Tray") || Equal(s.Name,"LocalAceSwitch.China") || GameStartup.IsExtra(s.Name)) return "";
            var command = store.Read(new Slot { Hive = s.Hive, View = Equal(s.Path, Approval + "32") ?
                RegistryView.Registry32 : Native, Path = Run, Name = s.Name }).Data as string;
            var executable = ClientInfo.CommandPath(command);
            return ClientInfo.Normalize(executable) ?? executable ?? "";
        }

        private const string ResolveConflict =
            "请先核对当前设置。若要保留当前值作为新的起点，请选择“放弃旧备份”，再重新应用模式。";

        // Keep the existing v1 backup format and compare the same logical game
        // selection, whether it is active in Run or paused for this account.
        private static Slot Logical(Slot slot)
        {
            return slot.Hive==User && slot.View==Native && Equal(slot.Path,GameStartup.Paused) ?
                GameStartup.At(Run,slot.Name) : slot;
        }
        private static Slot Physical(SystemStore store,Slot slot,Plan plan)
        {
            if(slot.Hive!=User || !Equal(slot.Path,Run)) return slot;
            var parked=GameStartup.At(GameStartup.Paused,slot.Name);
            var saved=store.Read(parked);
            if(saved.Data==null) return slot;
            plan.Check(store.Read(slot).Data==null && saved.Kind==RegistryValueKind.String &&
                GameStartup.Owned(slot.Name,saved.Data as string),"游戏自启记录冲突，未覆盖当前设置。");
            return parked;
        }
        private static bool RestoresDaily(History history,Plan plan)
        {
            var boot=history.Items.FirstOrDefault(i=>i.Slot.Service=="ACE-BOOT");
            return boot==null ? GameStartup.Daily(plan) : Object.Equals(boot.Original.Data,4);
        }
        private static void CheckChanges(SystemStore store, Plan pending, Plan result, History h)
        {
            bool conflict = false;
            foreach (var edit in pending.Edits)
            {
                // Additional components have their own machine-wide restore record.
                if (edit.Slot.MachinePause) continue;
                var slot=Logical(edit.Slot);
                CheckSlot(slot);
                // Compare the source against the existing preference just once.
                if(edit.GameTransfer && edit.Before.Data==null) continue;
                Item item = h.Items.Find(x => Equal(x.Slot.Id,slot.Id));
                if (item == null) continue;
                if (!store.Read(edit.Slot).Same(edit.Before))
                {
                    result.Check(false, edit.Slot.Label + " 在预览后发生了变化，请刷新后重试。");
                    continue;
                }
                // A user may have reverted an item to its original value. Any other
                // unrecognized before-image would be lost if Latest were replaced.
                var comparison = InstalledValue(slot,edit.Before);
                if (!item.Latest.Same(comparison) && !item.Original.Same(comparison))
                {
                    conflict = true;
                    result.Check(false, edit.Slot.Label + " 已被其他程序更改，旧备份不包含这个值。");
                }
                else if (!Equal(item.Context, Context(store, edit.Slot)))
                {
                    conflict = true;
                    result.Check(false, edit.Slot.Label + " 对应的程序已更换，旧备份不再适用。");
                }
            }
            if (conflict) result.Check(false, ResolveConflict);
        }

        // Preview never encrypts, changes the saved record or appends an internal
        // edit. The commit path below repeats the same checks under the lock.
        internal static void CheckConflicts(SystemStore store, Plan pending)
        {
            if (pending.Issues.Count > 0 || pending.Edits.Count == 0) return;
            Setting record = store.Read(Record);
            if (record.Data == null) return;
            History h;
            try { h = Load(record); }
            catch (InvalidOperationException error) { pending.Check(false, error.Message); return; }
            pending.BackupTime = h.Created.ToLocalTime();
            CheckChanges(store, pending, pending, h);
        }

        internal static Plan WithBackup(SystemStore store, Plan pending)
        {
            if (pending.Issues.Count > 0 || pending.Edits.Count == 0) return pending;
            var previous = store.Read(Record);
            var h = Load(previous);
            var plan = new Plan(store) { ClientPath = pending.ClientPath, OpenClient = pending.OpenClient,
                ClientTrusted = pending.ClientTrusted, Restart = pending.Restart, BackupTime = h.Created.ToLocalTime() };
            CheckChanges(store, pending, plan, h);
            if (plan.Issues.Count > 0) return plan;
            foreach (var change in pending.Edits)
            {
                if (change.Slot.MachinePause || change.GameTransfer) continue;
                var slot=Logical(change.Slot);
                var item = h.Items.Find(x => Equal(x.Slot.Id,slot.Id));
                if (item == null)
                {
                    item = new Item { Slot = slot, Original = change.Before, Context = Context(store,slot) };
                    h.Items.Add(item);
                }
                item.Latest = change.After;
            }
            if (pending.Edits.Any(e => !e.Slot.MachinePause && !e.GameTransfer))
                plan.Edits.Add(new Edit { Slot = Record, Before = previous, After = Setting.From(Save(h)) });
            plan.Edits.AddRange(pending.Edits);
            return plan;
        }

        private static void CheckRestoreTarget(SystemStore store, Plan plan, Item item)
        {
            Slot s = item.Slot;
            string install = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (s.Service != null)
            {
                object image = plan.Value(Machine, Native, Ace, "ImagePath");
                string file = Environment.ExpandEnvironmentVariables((image as string ?? "").Trim().Trim('"'));
                if (file.StartsWith(@"\??\",StringComparison.Ordinal)) file = file.Substring(4);
                Ensure(item.Original.Data is int && (int)item.Original.Data >= 1 && (int)item.Original.Data <= 4);
                plan.Check(Equal(file, Path.Combine(install,@"AntiCheatExpert\ACE-BOOT.sys")) && File.Exists(file)
                    && Object.Equals(plan.Value(Machine, Native, Ace, "Type"), 1), "ACE 驱动安装已变化，无法恢复启动类型。");
                store.CheckServiceAccess(s.Service);
            }
            else if (Equal(s.Path,Run) && item.Original.Data != null)
            {
                var command = item.Original.Data as string;
                if (s.Hive == Machine)
                {
                    var file = Path.Combine(install,@"AntiCheatExpert\ACE-Tray.exe");
                    plan.Check((Equal(file,command) || Equal("\""+file+"\"",command)) && File.Exists(file), "托盘程序已变化，无法还原。");
                }
                else if (GameStartup.IsExtra(s.Name))
                {
                    plan.Check(command == GameStartup.ExtraCommand(s.Name) && File.Exists(LauncherPlan.LoginHelper) &&
                        GameCatalog.Scan().Any(g => GameStartup.Prefix + GameEntry.Id(g) == s.Name && GameEntry.Eligible(g)),
                        "原游戏入口已不存在或无法验证，未恢复自启。");
                }
                else
                {
                    var file = ClientInfo.InstalledPath(plan.Value);
                    var expected = "\"" + LauncherPlan.LoginHelper + "\" china \"" + file + "\"";
                    plan.Check(Equal(expected,command) && File.Exists(LauncherPlan.LoginHelper) &&
                        ClientInfo.VerifyPublisher(file), "无法确认原有国服启动器的安装或签名。");
                }
            }
            else if (s.Path.StartsWith(Approval,StringComparison.OrdinalIgnoreCase))
            {
                if (Equal(s.Name,"ACE-Tray"))
                {
                    var tray = plan.Value(Machine,Native,Run,"ACE-Tray");
                    var file = Path.Combine(install,@"AntiCheatExpert\ACE-Tray.exe");
                    plan.Check((tray == null || Equal(file,tray as string) || Equal("\"" + file + "\"",tray as string)) &&
                        plan.Value(User,Native,Run,"ACE-Tray") == null, "ACE 托盘启动项已更换，未恢复许可。");
                }
                else if (Equal(s.Name,"LocalAceSwitch.China"))
                {
                    object active = store.Read(Physical(store,GameStartup.At(Run,s.Name),plan)).Data;
                    var expected = "\"" + LauncherPlan.LoginHelper + "\" china \"" + ClientInfo.InstalledPath(plan.Value) + "\"";
                    plan.Check(active == null || Equal(active as string,expected), "国服登录项已更换，未恢复许可。");
                }
                else if (GameStartup.IsExtra(s.Name))
                {
                    object active = store.Read(Physical(store,GameStartup.At(Run,s.Name),plan)).Data;
                    plan.Check(active == null || (active as string) == GameStartup.ExtraCommand(s.Name),"游戏登录项已更换，未恢复许可。");
                }
                else
                {
                    var target = Context(store,s);
                    plan.Check(item.Context.Length > 0 && Equal(item.Context,target) &&
                        ((Equal(target,ClientInfo.InstalledPath(plan.Value)) && ClientInfo.VerifyPublisher(target)) ||
                        GameCatalog.Scan().Any(g => Equal(g.Launcher,target) && GameEntry.Eligible(g))),
                        s.Label + " 对应的程序已变化，未恢复许可。");
                }
            }
        }
        internal static Plan Restore(SystemStore store)
        {
            var plan = new Plan(store);
            Setting record = store.Read(Record);
            if (record.Data == null)
            {
                plan.Check(false, "此账户尚无可恢复的配置备份。");
                return plan;
            }
            var h = Load(record);
            plan.BackupTime = h.Created.ToLocalTime();
            foreach (Item item in h.Items)
            {
                // A round trip already undid this edit. A later change belongs to
                // the user or another app and must not block unrelated restoration.
                if (item.Original.Same(item.Latest)) continue;
                var physical=Physical(store,item.Slot,plan);
                var current = store.Read(physical);
                if (current.Same(item.Original)) continue;
                if (!current.Same(item.Latest))
                {
                    plan.Check(false, item.Slot.Label + " 已被其他程序更改，未覆盖当前设置。");
                    continue;
                }
                CheckRestoreTarget(store,plan,item);
                if(current.Data==null && item.Slot.Hive==User && Equal(item.Slot.Path,Run) &&
                    RestoresDaily(h,plan))
                    physical=GameStartup.At(GameStartup.Paused,item.Slot.Name);
                plan.Edits.Add(new Edit { Slot = physical, Before = current, After = item.Original });
            }
            if (plan.Issues.Count == 0)
                plan.Edits.Add(new Edit { Slot = Record, Before = record, After = Setting.From(null) });
            else plan.Check(false, ResolveConflict);
            return plan;
        }
    }
}
