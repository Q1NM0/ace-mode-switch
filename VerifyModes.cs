using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class VerifyModes
    {
        private const RegistryHive Machine = RegistryHive.LocalMachine;
        private const RegistryHive User = RegistryHive.CurrentUser;
        private const RegistryView Native = RegistryView.Registry64;
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private static string ChinaClient;
        private const string Services = @"SYSTEM\CurrentControlSet\Services\";
        private const string Integrity = @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity";
        private const string Profiles = @"SOFTWARE\LocalAceSwitch\Profiles";
        private const string Registration = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ACLOS";
        private static readonly Slot Managed = new Slot { Hive = User, View = Native, Path = RunKey, Name = "LocalAceSwitch.China" };
        private static readonly Slot Parked = new Slot { Hive = User, View = Native, Path = @"Software\LocalAceSwitch\PausedGames", Name = "LocalAceSwitch.China" };
        private static readonly Slot VendorApproval = new Slot { Hive = User, View = Native, Path = Approved, Name = "ACLOS" };
        private static readonly Slot IntegritySlot = new Slot { Hive = Machine, View = Native, Path = Integrity, Name = "Enabled" };
        private static readonly Slot Audit = new Slot { Hive = User, View = Native, Path = RunKey, Name = "LocalAceSwitch.Verify" };

        // Deliberately independent of LauncherPlan and Run commands. A stale login command
        // must not become the expected value just because it points at an existing file.
        private static string RegisteredClient()
        {
            const string exe = "aclos-launcher.exe";
            foreach (var hive in new[] { Machine, User })
                foreach (var view in new[] { Native, RegistryView.Registry32 })
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var key = root.OpenSubKey(Registration, false))
                    {
                        if (key == null) continue;
                        string icon = key.GetValue("DisplayIcon") as string ?? "";
                        string path = Regex.Replace(icon.Trim(), @",\s*-?\d+$", "").Trim().Trim('"');
                        if (File.Exists(path) && Path.IsPathRooted(path) &&
                            String.Equals(Path.GetFileName(path), exe, StringComparison.OrdinalIgnoreCase))
                            return Path.GetFullPath(path);
                        string directory = key.GetValue("InstallLocation") as string;
                        if (String.IsNullOrWhiteSpace(directory)) continue;
                        path = Path.Combine(directory.Trim().Trim('"'), exe);
                        if (Path.IsPathRooted(path) && File.Exists(path)) return Path.GetFullPath(path);
                    }
            return null;
        }

        private sealed class Overlay : SystemStore
        {
            private readonly Dictionary<string, Setting> values =
                new Dictionary<string, Setting>(StringComparer.OrdinalIgnoreCase);
            private int writesUntilFault;
            internal int WriteCount { get; private set; }
            internal Exception Fault { get; private set; }
            internal readonly Slot NativeLauncher = new Slot { Hive = User, View = Native, Path = RunKey, Name = "ACLOS" };
            internal readonly Setting OriginalLauncher, OriginalApproval, OriginalIntegrity;
            private readonly bool noClient;
            internal bool IsolateLoginItems;
            internal int RegistrationReads { get; private set; }

            internal Overlay(bool noClient = false)
            {
                this.noClient = noClient;
                values[Audit.Id] = Setting.From(null);
                values[Managed.Id] = Setting.From(null);
                values[Parked.Id] = Setting.From(null);
                // This overlay models no additional services. Keep its restore
                // record isolated from an actual machine already in Daily mode.
                values[PausePlan.Record.Id] = Setting.From(null);
                values[Baseline.LastSwitch.Id] = Setting.From(null);
                if (noClient) values[NativeLauncher.Id] = Setting.From(null);
                OriginalLauncher = Read(NativeLauncher);
                OriginalApproval = Read(VendorApproval);
                OriginalIntegrity = Read(IntegritySlot);
            }

            internal override Setting Read(Slot slot)
            {
                Setting stored;
                if (values.TryGetValue(slot.Id, out stored)) return stored;
                if (String.Equals(slot.Path,Registration,StringComparison.OrdinalIgnoreCase))
                {
                    RegistrationReads++;
                    if (noClient) return Setting.From(null);
                }
                // A real user may already have a saved profile. Never mix it with test data.
                if (slot.Hive == User && (slot.Path.StartsWith(@"Software\LocalAceSwitch\",StringComparison.OrdinalIgnoreCase) ||
                    GameStartup.IsExtra(slot.Name))) return Setting.From(null);
                if (slot.Hive == Machine && String.Equals(slot.Path, Profiles, StringComparison.OrdinalIgnoreCase))
                    return Setting.From(null);
                return base.Read(slot);
            }

            internal override string[] Names(RegistryHive hive, RegistryView view, string path)
            {
                var source = (hive == Machine && String.Equals(path, Profiles, StringComparison.OrdinalIgnoreCase)) ||
                    (IsolateLoginItems && String.Equals(path,RunKey,StringComparison.OrdinalIgnoreCase)) ||
                    (hive == User && path==Parked.Path)
                    ? new string[0] : base.Names(hive, view, path);
                var names = new HashSet<string>(source, StringComparer.OrdinalIgnoreCase);
                var keyPrefix = new Slot { Hive = hive, View = view, Path = path, Name = "" }.Id;
                foreach (var pair in values)
                {
                    if (!pair.Key.StartsWith(keyPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string name = pair.Key.Substring(keyPrefix.Length);
                    if (pair.Value.Data == null) names.Remove(name);
                    else names.Add(name);
                }
                return names.ToArray();
            }

            internal override void CheckServiceAccess(string name) { }
            internal bool GameRunning;
            internal string ExtraService;
            internal override string[] ComponentNames() { return ExtraService==null ? new string[0] : new[]{ExtraService}; }
            internal override bool TrustedComponent(string path)
            {
                return (ExtraService!=null && path.EndsWith("\\"+ExtraService+".sys",StringComparison.Ordinal)) ||
                    base.TrustedComponent(path);
            }
            internal override ComponentReport ObserveComponents()
            {
                var report=new ComponentReport.Inventory().Report();
                if(GameRunning) { report.GameActive=true; report.CanPause=false; }
                return report;
            }

            internal override void Write(Slot slot, Setting value)
            {
                WriteCount++;
                if (writesUntilFault > 0 && --writesUntilFault == 0)
                    throw Fault;
                values[slot.Id] = value;
            }

            internal void FailOnWrite(int writeNumber)
            {
                if (writeNumber < 2) throw new ArgumentOutOfRangeException("writeNumber");
                writesUntilFault = writeNumber;
                Fault = new InvalidOperationException("Simulated write failure");
            }
        }

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        private static object Value(Overlay store, RegistryHive hive, string key, string name)
        {
            return store.Read(new Slot { Hive = hive, View = Native, Path = key, Name = name }).Data;
        }

        private static void CheckRun(Overlay store, RegistryHive hive, string name, string executable, bool active)
        {
            object value = Value(store, hive, RunKey, name);
            if (!active)
            {
                Require(value == null, name + " must be absent");
                return;
            }
            string command = value as string;
            Require(!String.IsNullOrWhiteSpace(command), name + " requires a startup command");
            string candidate = command.Trim().Trim('"');
            Require(candidate.EndsWith("\\" + executable, StringComparison.OrdinalIgnoreCase),
                name + " must start " + executable);
        }

        private static void CheckManagedLauncher(Overlay store, bool active)
        {
            var setting = store.Read(Managed);
            if (!active)
            {
                Require(setting.Data == null, "Managed launcher should be absent unless requested");
                return;
            }
            string helper = LauncherPlan.LoginHelper;
            string command = "\"" + helper + "\" china \"" + ChinaClient + "\"";
            Require(setting.Kind == RegistryValueKind.String &&
                String.Equals(setting.Data as string, command, StringComparison.OrdinalIgnoreCase) &&
                ((string)setting.Data).Contains("\" china \""),
                "The managed login entry must select China and the installed ACLOS launcher");
            object marker = Value(store, User, Approved, Managed.Name);
            if (marker != null)
            {
                var bytes = marker as byte[];
                Require(bytes != null && bytes.Length >= 4 && (BitConverter.ToInt32(bytes, 0) == 2 ||
                    BitConverter.ToInt32(bytes, 0) == 6), "The managed login entry is not approved");
            }
        }

        private static void CheckTarget(Overlay store, Mode mode)
        {
            bool ace = mode == Mode.Ace;
            Require(Object.Equals(Value(store, Machine, Services + "ACE-BOOT", "Start"), ace ? 1 : 4), "ACE-BOOT start");
            Require(store.Read(IntegritySlot).Same(store.OriginalIntegrity), "HVCI configured state was modified");
            CheckRun(store, Machine, "ACE-Tray", "ACE-Tray.exe", ace);
            Require(store.Read(store.NativeLauncher).Same(store.OriginalLauncher) &&
                store.Read(VendorApproval).Same(store.OriginalApproval), "Generic mode changed ACLOS command or approval");
        }

        private static Plan Build(Overlay store, Mode mode, bool openClient = false)
        {
            Plan plan = Engine.Build(store, mode, openClient);
            Require(plan.Issues.Count == 0, mode + " preflight: " + String.Join(" / ", plan.Issues));
            Require(plan.OpenClient == (openClient && mode == Mode.Ace), "Incorrect launcher opt-in");
            if (!plan.OpenClient)
                Require(plan.ClientPath == null && !plan.Edits.Any(e => e.Slot.Name == "ACLOS" ||
                    (e.Slot.Name==Managed.Name && e.Slot.Path!=Parked.Path && e.Slot.Path!=RunKey)),
                    "Mode switch modified launcher approval or consulted a game installation");
            return plan;
        }

        private static void CheckSettled(Overlay store, Mode mode)
        {
            CheckTarget(store, mode);
            Plan again = Build(store, mode);
            Require(again.Edits.Count == 0, mode + " replan proposed: " +
                String.Join(", ", again.Edits.Select(edit => edit.Slot.Label)));
        }

        private static void CheckRollback(Overlay store, Plan plan)
        {
            Require(plan.Edits.Count >= 2, "Need at least two writes for a partial failure");
            var before = plan.Edits.ToDictionary(edit => edit.Slot, edit => store.Read(edit.Slot));
            store.FailOnWrite(Math.Max(2, (plan.Edits.Count + 1) / 2));
            bool injected = false;
            try { plan.Apply(() => { throw new Exception("Failure injection did not fire"); }); }
            catch (InvalidOperationException e) { injected = Object.ReferenceEquals(e.InnerException, store.Fault); }
            Require(injected, "Expected simulated store failure");
            foreach (var pair in before)
                Require(store.Read(pair.Key).Same(pair.Value), "Rollback mismatch: " + pair.Key.Id);
        }

        private static void CheckPlanComparison()
        {
            Func<Plan> make = delegate
            {
                var store = new Overlay();
                var slot = new Slot { Hive = User, View = Native, Path = Approved, Name = "VirtualOnly" };
                store.Write(slot, Setting.From(new byte[] { 3, 0 }));
                var plan = new Plan(store);
                plan.Set(User, Native, Approved, slot.Name, new byte[] { 2, 0 });
                return plan;
            };
            var first = make();
            Require(first.Matches(make()), "Equal plans with separate byte arrays did not match");
            Require(!first.Matches(null), "Null preview must not match");
            var optedIn = make();
            optedIn.OpenClient = true;
            Require(!first.Matches(optedIn), "Launcher opt-in differs but preview matched");
            foreach (var mutate in new Action<Edit>[] {
                e => e.Slot.Name += ".Other",
                e => e.Slot.Hive = Machine,
                e => e.Slot.View = RegistryView.Registry32,
                e => e.Slot.Path = RunKey,
                e => e.Slot.Service = "VirtualOnly",
                e => e.Before = Setting.From(new byte[] { 3, 1 }),
                e => e.After = Setting.From(new byte[] { 2, 1 }),
                e => e.Before = new Setting(e.Before.Data, RegistryValueKind.None),
                e => e.After = new Setting(e.After.Data, RegistryValueKind.None)
            })
            {
                var changed = make();
                mutate(changed.Edits.Single());
                Require(!first.Matches(changed) && !changed.Matches(first), "Mismatched slot or value accepted");
            }
            var missing = make();
            missing.Edits.Clear();
            Require(!first.Matches(missing) && !missing.Matches(first), "Missing edit accepted");
            var blocked = make();
            blocked.Check(false, "Blocked");
            Require(!first.Matches(blocked), "New issue ignored");
            first.Check(false, "Blocked");
            Require(first.Matches(blocked), "Equal issues did not match");
            blocked.Issues[0] = "Different issue";
            Require(!first.Matches(blocked), "Changed issue ignored");
            Console.WriteLine("PASS plan identity, kinds, binary values and issues");
        }

        private static void CheckUnexpectedState()
        {
            var store = new Overlay();
            var marker = new Slot { Hive = Machine, View = Native, Path = Approved, Name = "ACE-Tray" };
            store.Write(marker, Setting.From(new byte[] { 99 }));
            int writes = store.WriteCount;
            var plan = Engine.Build(store, Mode.Daily);
            Require(plan.Issues.Count > 0, "Malformed startup approval accepted");
            bool rejected = false;
            try { plan.Apply(() => { throw new Exception("Blocked verification must never run"); }); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected && store.WriteCount == writes, "Blocked plan attempted a write");
            Console.WriteLine("PASS malformed startup state blocked before writes");
        }

        private static void CheckExternalChange(Mode source, Mode target)
        {
            var store = new Overlay();
            Build(store, source).Apply(() => CheckSettled(store, source));
            var preview = Build(store, target);
            Require(preview.Matches(Build(store, target)), "Stable preview did not match");
            // Another program performs the first edit before confirmation.
            var first = preview.Edits.First();
            store.Write(first.Slot, first.After);
            Require(!preview.Matches(Engine.Build(store, target)), "Stale preview accepted");
            int writes = store.WriteCount;
            bool rejected = false;
            try { Engine.Commit(store, target, preview); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected && store.WriteCount == writes && store.Read(first.Slot).Same(first.After),
                "Stale apply overwrote an external change");
        }

        private static void CheckVerificationFailure(Mode source, Mode target, bool concurrent)
        {
            var store = new Overlay();
            Build(store, source).Apply(() => CheckSettled(store, source));
            var plan = Build(store, target);
            var contested = plan.Edits.First();
            var otherValue = Setting.From("external change in overlay");
            var fault = new InvalidOperationException("Injected verification failure");
            bool detected = false;
            try
            {
                plan.Apply(delegate
                {
                    CheckSettled(store, target);
                    if (concurrent) store.Write(contested.Slot, otherValue);
                    throw fault;
                });
            }
            catch (InvalidOperationException error)
            {
                detected = Object.ReferenceEquals(error.InnerException, fault);
                if (concurrent) Require(error.Message.Contains(contested.Slot.Label), "Missing rollback conflict notice");
            }
            Require(detected, "Verification failure was not propagated");
            foreach (var edit in plan.Edits)
            {
                var expected = concurrent && edit == contested ? otherValue : edit.Before;
                Require(store.Read(edit.Slot).Same(expected), "Verification rollback mismatch: " + edit.Slot.Id);
            }
            if (!concurrent) CheckSettled(store, source);
        }

        private static void Exercise(Mode source, Mode target)
        {
            var store = new Overlay();
            Build(store, source).Apply(() => CheckSettled(store, source));
            Plan plan = Build(store, target);
            int changes = plan.Edits.Count;
            if (source != target)
            {
                CheckExternalChange(source, target);
                CheckVerificationFailure(source, target, false);
                CheckVerificationFailure(source, target, true);
                CheckRollback(store, plan);
                CheckSettled(store, source);
                plan = Build(store, target);
            }
            else Require(changes == 0, "Reapplying source requires zero writes");
            Engine.Commit(store, target, plan);
            CheckSettled(store, target);
            Console.WriteLine("PASS {0} -> {1}: {2} virtual edits{3}", source, target, changes,
                source == target ? "" : ", stale preview, write/verify rollback and concurrent changes verified");
        }

        private static void CheckIntegrityPreserved()
        {
            foreach (object config in new object[] { null, 0, 1 })
            {
                var store = new Overlay();
                var slot = new Slot { Hive = Machine, View = Native, Path = Integrity, Name = "Enabled" };
                store.Write(slot, Setting.From(config));
                var daily = Build(store, Mode.Daily);
                var ace = Build(store, Mode.Ace);
                Require(!daily.Edits.Concat(ace.Edits).Any(edit => edit.Slot.Path == Integrity),
                    "Neither profile should write integrity settings");
                Engine.Commit(store, Mode.Daily, daily);
                Require(store.Read(slot).Same(Setting.From(config)), "Daily changed integrity");
                Engine.Commit(store, Mode.Ace, Build(store, Mode.Ace));
                Require(store.Read(slot).Same(Setting.From(config)), "ACE changed integrity");
                if (ChinaClient != null)
                {
                    var optional = Build(store, Mode.Ace, true);
                    Require(!optional.Edits.Any(edit => edit.Slot.Path == Integrity), "Optional launch changes integrity");
                    Engine.Commit(store,Mode.Ace,optional);
                    Require(store.Read(slot).Same(Setting.From(config)), "Optional launcher changed integrity");
                }
            }
            Console.WriteLine("PASS absent, disabled and enabled integrity settings preserved");
        }

        private static void RequireRestoreBlocked(Overlay store, string reason)
        {
            int writes = store.WriteCount;
            bool refused;
            try
            {
                Plan restore = Baseline.Restore(store);
                refused = restore == null || restore.Issues.Count > 0 || restore.Edits.Count == 0;
            }
            catch (InvalidOperationException) { refused = true; }
            Require(refused && store.WriteCount == writes, "Unsafe restore: " + reason);
        }

        private static void CheckBaseline(bool multipleSwitches)
        {
            var store = new Overlay();
            Build(store, Mode.Daily).Apply(() => CheckSettled(store, Mode.Daily));
            Require(!Baseline.Exists(store), "New test profile already has a backup");
            RequireRestoreBlocked(store, "no backup");

            // The active profile alone cannot capture the original timestamp. A valid restore
            // must reproduce the exact marker, even after the same mode was applied again.
            var marker = new Slot { Hive = Machine, View = Native, Path = Approved, Name = "ACE-Tray" };
            byte[] original = new byte[12];
            original[0] = 3;
            BitConverter.GetBytes(133500000000000000L).CopyTo(original, 4);
            store.Write(marker, Setting.From(original));
            CheckSettled(store, Mode.Daily);
            var initial = new Dictionary<string, Edit>(StringComparer.OrdinalIgnoreCase);
            var targets = multipleSwitches ? new[] { Mode.Ace, Mode.Daily, Mode.Ace } : new[] { Mode.Ace };
            foreach (Mode target in targets)
            {
                var pending = Build(store, target);
                foreach (Edit edit in pending.Edits)
                    if (!initial.ContainsKey(edit.Slot.Id)) initial.Add(edit.Slot.Id, edit);
                bool existed = Baseline.Exists(store);
                int writes = store.WriteCount;
                var full = Baseline.WithBackup(store, pending);
                Require(writes == store.WriteCount && pending.Matches(Build(store, target)),
                    "Backup planning changed preview or stored values");
                CheckRollback(store, full);
                Require(Baseline.Exists(store) == existed, "Failed switch left a partial backup");
                full = Baseline.WithBackup(store, Build(store, target));
                full.Apply(() => CheckSettled(store, target));
                Require(Baseline.Exists(store), "Applied mode has no recovery point");
            }

            var stale = Baseline.Restore(store);
            var beforeConflict = store.Read(marker);
            byte[] other = new byte[12];
            other[0] = 6;
            store.Write(marker, Setting.From(other));
            RequireRestoreBlocked(store, "independent change to approval");
            bool rejected = false;
            try { stale.Apply(() => { throw new Exception("Stale restore reached verification"); }); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected && Baseline.Exists(store) && store.Read(marker).Same(Setting.From(other)),
                "Stale restore destroyed the backup or the external change");
            store.Write(marker, beforeConflict);
            CheckSettled(store, Mode.Ace);

            CheckRollback(store, Baseline.Restore(store));
            Require(Baseline.Exists(store), "Failed recovery lost the backup");
            CheckSettled(store, Mode.Ace);
            Baseline.Restore(store).Apply(delegate
            {
                CheckSettled(store, Mode.Daily);
                foreach (Edit first in initial.Values)
                    Require(store.Read(first.Slot).Same(first.Before), "Original value mismatch: " + first.Slot.Id);
                Require(store.Read(marker).Same(Setting.From(original)), "Approval timestamp was not restored");
            });
            Require(!Baseline.Exists(store), "Consumed recovery point was not removed");
            RequireRestoreBlocked(store, "already recovered");
            Console.WriteLine("PASS baseline: {0} switch(es), exact original bytes, conflict and failure rollback", targets.Length);
        }

        private static void CheckSwitchUndo()
        {
            var store=new Overlay { IsolateLoginItems=true };
            Build(store,Mode.Daily).Apply(()=>CheckSettled(store,Mode.Daily));
            Engine.ApplyReadBack(store,Engine.MinimalChanges(store,true));
            Require(Engine.UndoPreview(store).Issues.Count!=0,"New profile offered an undo");
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace),true);
            var original=Baseline.CreatedLocal(store);
            Require(original.HasValue && Baseline.LastApplied(store)==Mode.Ace,"Missing switch and baseline");
            int writes=store.WriteCount;
            var preview=Engine.UndoPreview(store);
            Require(preview.Issues.Count==0 && preview.Edits.Count>0 && preview.BackupTime.HasValue &&
                store.WriteCount==writes,"Undo preview changed settings or unexpectedly blocked: "+String.Join("/",preview.Issues));
            var token=store.Read(Baseline.LastSwitch);
            store.FailOnWrite(3);
            bool failed=false;
            try { Engine.Commit(store,Mode.Daily,Build(store,Mode.Daily),true); }
            catch(InvalidOperationException) { failed=true; }
            Require(failed && token.Same(store.Read(Baseline.LastSwitch)) && preview.Matches(Engine.UndoPreview(store)),
                "Failed switch displaced a previous successful point");
            Engine.CommitUndo(store,preview);
            CheckSettled(store,Mode.Daily);
            Require(Baseline.CreatedLocal(store)==original && Baseline.LastApplied(store)==null &&
                Engine.UndoPreview(store).Issues.Count>0 && store.Read(Audit).Data==null &&
                Engine.IsMinimal(new Plan(store)),"Undo changed original backup, queued an audit or was reusable");
            Console.WriteLine("PASS confirmed single-use switch undo preserves original profile and minimal startup");
        }
        private static void RefuseUndo(Overlay store,Plan earlier,string reason)
        {
            int writes=store.WriteCount;
            bool blocked=false;
            try { Engine.CommitUndo(store,earlier); }
            catch(InvalidOperationException) { blocked=true; }
            Require(blocked && writes==store.WriteCount,"Unsafe undo: "+reason);
        }
        private static void CheckUndoGuards()
        {
            var store=new Overlay { IsolateLoginItems=true };
            Build(store,Mode.Daily).Apply(()=>CheckSettled(store,Mode.Daily));
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace),true);
            var old=Engine.UndoPreview(store);
            store.ExtraService="ACE-CORE10001";
            var data=new Slot { Hive=Machine,View=Native,Path=Services+store.ExtraService,Name="ImagePath" };
            var kind=new Slot { Hive=Machine,View=Native,Path=data.Path,Name="Type" };
            var start=new Slot { Hive=Machine,View=Native,Path=data.Path,Name="Start" };
            store.Write(data,Setting.From(Path.Combine(Environment.SystemDirectory,@"drivers\ACE-CORE10001.sys")));
            store.Write(kind,Setting.From(1));
            store.Write(start,Setting.From(3));
            Engine.Commit(store,Mode.Daily,Build(store,Mode.Daily),true);
            RefuseUndo(store,old,"previous point superseded");
            CheckAudit(store,false);
            var preview=Engine.UndoPreview(store);
            Require(preview.Issues.Count==0 && preview.UndoMode==Mode.Ace,"Missing ACE undo");
            var point=store.Read(Baseline.LastSwitch);
            var damaged=(byte[])((byte[])point.Data).Clone();
            damaged[damaged.Length-1]^=1;
            store.Write(Baseline.LastSwitch,Setting.From(damaged));
            RefuseUndo(store,preview,"damaged protected point");
            store.Write(Baseline.LastSwitch,point);
            store.GameRunning=true;
            RefuseUndo(store,preview,"game started after preview");
            store.GameRunning=false;
            store.Write(start,Setting.From(3));
            RefuseUndo(store,preview,"component changed outside tool");
            store.Write(start,Setting.From(4));
            store.FailOnWrite(3);
            bool failed=false;
            try { Engine.CommitUndo(store,preview); }
            catch(InvalidOperationException) { failed=true; }
            Require(failed && store.Read(Baseline.LastSwitch).Same(point) &&
                Engine.UndoPreview(store).Matches(preview),"Undo failure lost the recovery point");
            CheckSettled(store,Mode.Daily);
            Engine.CommitUndo(store,preview);
            CheckSettled(store,Mode.Ace);
            CheckAudit(store,true);
            Require(store.Read(start).Same(Setting.From(3)) && store.Read(PausePlan.Record).Data==null,
                "Machine component and original startup not restored");
            RefuseUndo(store,preview,"consumed point");
            // Returning to an unrecognized setup would be misleading.
            store=new Overlay { IsolateLoginItems=true };
            Build(store,Mode.Ace).Apply(()=>CheckSettled(store,Mode.Ace));
            store.Write(new Slot { Hive=Machine,View=Native,Path=Services+"ACE-BOOT",Name="Start" },Setting.From(3));
            Engine.Commit(store,Mode.Daily,Build(store,Mode.Daily),true);
            Require(Engine.UndoPreview(store).Issues.Count!=0 && Baseline.LastApplied(store)==Mode.Daily,
                "Mixed origin should be unavailable while tracking the successful target");
            Console.WriteLine("PASS undo rejects stale, occupied, changed, damaged, mixed and consumed state; failure is retryable");
        }
        private static void CheckGameConfirmation()
        {
            // The signed launcher and installation evidence are read only. Keep
            // all login entries, mode settings and backup writes in the overlay.
            var store=new Overlay { IsolateLoginItems=true };
            store.Write(new Slot { Hive=User, View=Native, Path=Approved, Name=Managed.Name },Setting.From(null));
            Build(store,Mode.Daily).Apply(()=>CheckSettled(store,Mode.Daily));
            Engine.ApplyReadBack(store,Engine.MinimalChanges(store,true));
            var games=new GameChoices(GameStartup.SwitchOptions(store));
            var option=games.Items.Single(o=>o.Key==Managed.Name);
            Require(option.Available && !option.ManagedOn,"Clean game choice is missing");
            games.Select(option,true);
            var preview=Build(store,Mode.Ace);
            bool fail=false;
            try
            {
                Engine.Commit(store,Mode.Ace,preview,true,delegate {
                    CheckManagedLauncher(store,true);
                    Require(Baseline.Exists(store),"No mode and game backup");
                    fail=true;
                    throw new InvalidOperationException("simulated preference failure");
                },games);
            }
            catch(InvalidOperationException) { if(!fail) throw; }
            Require(fail && !Baseline.Exists(store) && Baseline.LastApplied(store)==null && preview.Matches(Build(store,Mode.Ace)) &&
                store.Read(Parked).Data==null && store.Read(Managed).Data==null,"Incomplete mode and preference rollback");
            Engine.Commit(store,Mode.Ace,preview,true,null,games);
            CheckManagedLauncher(store,true);
            Require(store.Read(Audit).Data==null,"Game opt-in changed minimal startup");
            var optedIn=Engine.UndoPreview(store);
            Engine.CommitUndo(store,optedIn);
            CheckSettled(store,Mode.Daily);
            Require(store.Read(Managed).Data==null && store.Read(Parked).Data==null,"Undo did not cancel opt-in");
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace),true,null,games);
            Engine.Commit(store,Mode.Daily,Build(store,Mode.Daily),true);
            Engine.CommitUndo(store,Engine.UndoPreview(store));
            CheckSettled(store,Mode.Ace);
            CheckManagedLauncher(store,true);
            Engine.Commit(store,Mode.Daily,Build(store,Mode.Daily),true);
            games=new GameChoices(GameStartup.SwitchOptions(store));
            option=games.Items.Single(o=>o.Key==Managed.Name);
            Require(option.ManagedOn && store.Read(Managed).Data==null,"Missing paused preference");
            games.Select(option,false);
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace),true,null,games);
            CheckSettled(store,Mode.Ace);
            Require(store.Read(Parked).Data==null && store.Read(Managed).Data==null && store.Read(Audit).Data==null,
                "Opt-out failed on ACE resume");
            Engine.CommitUndo(store,Engine.UndoPreview(store));
            CheckSettled(store,Mode.Daily);
            Require(store.Read(Parked).Data!=null && store.Read(Managed).Data==null && store.Read(Audit).Data==null,
                "Undo should re-park the game with no active login launch");
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace),true,null,games);
            Engine.ApplyReadBack(store,Baseline.Restore(store));
            CheckSettled(store,Mode.Daily);
            Console.WriteLine("PASS ACE confirmation, combined mode+game rollback, minimal startup, opt-out and original backup");
        }

        private static void CheckMinimal()
        {
            var store=new Overlay(true);
            Build(store,Mode.Daily).Apply(()=>CheckSettled(store,Mode.Daily));
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace),true);
            CheckAudit(store,true);
            var command=Setting.From("\""+LauncherPlan.LoginHelper+"\" china \"D:\\Games\\aclos-launcher.exe\"");
            var extra=GameStartup.At(RunKey,GameStartup.Prefix+"0123456789abcdef0123456789abcdef");
            var selected=Setting.From(GameStartup.ExtraCommand(extra.Name));
            var game=GameStartup.At(Parked.Path,extra.Name);
            store.Write(Managed,command);
            store.Write(extra,selected);
            Engine.ApplyReadBack(store,Engine.MinimalChanges(store,true));
            Require(Engine.IsMinimal(new Plan(store)) && store.Read(Audit).Data==null &&
                store.Read(Managed).Same(command) && store.Read(extra).Same(selected),"Minimal mode blocked ACE startup");
            var pending=Engine.LocalRestart(new Plan(store));
            Require(pending!=null && pending.Ace && pending.Restart,"Lost pending restart after removing the Run command");
            var snapshot=new Snapshot { Daily=Build(store,Mode.Daily), Ace=Build(store,Mode.Ace),
                LocalRestart=pending, MinimalStartup=true, Helper=true, Boot=pending.Boot };
            Require(snapshot.Waiting && !snapshot.Hint.Contains("自动"),"Minimal startup restart prompt");
            snapshot.Boot+=4;
            Require(!snapshot.Waiting,"Stale restart survived new boot");
            var daily=Build(store,Mode.Daily);
            CheckRollback(store,Baseline.WithBackup(store,daily));
            Engine.Commit(store,Mode.Daily,daily,true);
            Require(store.Read(Audit).Data==null && store.Read(Managed).Data==null && store.Read(extra).Data==null &&
                store.Read(Parked).Same(command) && store.Read(game).Same(selected),"Daily user startup not empty");
            CheckSettled(store,Mode.Daily);
            var repeat=Engine.MinimalChanges(store,true);
            Require(repeat.Edits.Count==0 && repeat.Issues.Count==0,"Minimal setting not idempotent");
            var conflict=Setting.From("Other.exe");
            store.Write(extra,conflict);
            Require(Engine.Build(store,Mode.Ace).Issues.Count>0 && store.Read(extra).Same(conflict),
                "Foreign replacement overwritten on resume");
            store.Write(extra,Setting.From(null));
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace),true);
            Require(store.Read(Audit).Data==null && store.Read(Managed).Same(command) && store.Read(extra).Same(selected) &&
                store.Read(game).Data==null && store.Read(Parked).Data==null,"ACE did not resume exact commands");
            Engine.ApplyReadBack(store,Engine.MinimalChanges(store,false));
            Engine.Commit(store,Mode.Daily,Build(store,Mode.Daily),true);
            CheckAudit(store,false);
            Require(!Engine.IsMinimal(new Plan(store)) && Engine.LocalRestart(new Plan(store))==null,"Stale restart marker");
            store.Write(Parked,Setting.From(null));
            store.Write(Managed,command);
            var enable=Engine.MinimalChanges(store,true);
            CheckRollback(store,enable);
            Engine.ApplyReadBack(store,enable);
            Require(store.Read(Audit).Data==null && store.Read(Parked).Same(command) && store.Read(Managed).Data==null,
                "Minimal startup must migrate an existing daily account");
            var cleanup=GameStartup.Cleanup(store);
            Engine.ApplyReadBack(store,cleanup);
            Require(!Engine.IsMinimal(new Plan(store)) && store.Read(Parked).Data==null && store.Read(game).Data==null &&
                Engine.LocalRestart(new Plan(store))==null,"Uninstall retained startup information");
            Console.WriteLine("PASS per-account minimal toggle, rollback, restart, two games, conflicts, resume, migration and cleanup");
        }

        private static void CheckGeneralModes()
        {
            var store = new Overlay(true);
            var other = new Slot { Hive = User, View = Native, Path = RunKey, Name = "AnotherGame" };
            var otherApproval = new Slot { Hive = User, View = Native, Path = Approved, Name = other.Name };
            var original = Setting.From("\"D:\\Another Game\\Launcher.exe\" --login");
            var marker = new byte[12];
            marker[0] = 2;
            var permission = Setting.From(marker);
            store.Write(other,original);
            store.Write(otherApproval,permission);
            // Simulate an old managed command left over after the optional client was removed.
            string oldCommand = "\"" + LauncherPlan.LoginHelper + "\" china \"D:\\Removed\\aclos-launcher.exe\"";
            store.Write(Managed,Setting.From(oldCommand));
            foreach (var mode in new[] { Mode.Ace, Mode.Daily, Mode.Ace })
            {
                var plan = Build(store,mode);
                Require(plan.Edits.All(e => e.Slot.Name != other.Name && e.Slot.Name != "ACLOS"),
                    "Generic mode proposed edits to an unrelated login entry");
                Engine.Commit(store,mode,plan);
                CheckSettled(store,mode);
                Require(store.Read(other).Same(original) && store.Read(otherApproval).Same(permission) &&
                    store.Read(mode==Mode.Daily ? Parked : Managed).Same(Setting.From(oldCommand)) &&
                    store.Read(mode==Mode.Daily ? Managed : Parked).Data==null,
                    "Generic switch changed a game startup setting or a previous opt-in");
            }
            Require(store.RegistrationReads == 0, "Generic switch queried optional client registration");
            int writes = store.WriteCount;
            var missing = Engine.Build(store,Mode.Ace,true);
            Require(missing.Issues.Count > 0 && missing.ClientPath == null && store.RegistrationReads > 0,
                "Missing launcher did not block the opt-in");
            Require(store.WriteCount == writes, "Preflight changed settings");
            // A same-named foreign command cannot be treated as a managed command.
            store.Write(Managed,original);
            store.Write(store.NativeLauncher,original);
            store.Write(VendorApproval,permission);
            var daily = Build(store,Mode.Daily,false);
            Require(!daily.OpenClient, "Daily unexpectedly starts an optional client");
            int optionalWrites=0;
            Engine.Commit(store,Mode.Daily,daily,false,()=>optionalWrites++);
            Require(optionalWrites==0,"Daily changed the login stretch preference");
            var acePlan=Build(store,Mode.Ace,false);
            try
            {
                Engine.Commit(store,Mode.Ace,acePlan,false,delegate {
                    optionalWrites++;
                    throw new InvalidOperationException("test preference save failure");
                });
                throw new Exception("Lost a failed login stretch option");
            }
            catch(InvalidOperationException e)
            {
                Require(e.Message.Contains("test preference save failure") && optionalWrites==1 &&
                    acePlan.Matches(Build(store,Mode.Ace,false)), "Option failure must roll back the mode switch");
            }
            Console.WriteLine("PASS login stretch opt-in rollback, daily choice preserved");
            Require(store.Read(Managed).Same(original) && store.Read(store.NativeLauncher).Same(original) &&
                store.Read(VendorApproval).Same(permission), "Foreign login names or approvals overwritten");
            store.Write(new Slot { Hive = Machine, View = Native, Path = Services + "ACE-BOOT", Name = "Start" },Setting.From(null));
            foreach (var mode in new[] { Mode.Ace, Mode.Daily })
                Require(Engine.Build(store,mode).Issues.Count > 0, "Missing driver must block mode edits");
            Console.WriteLine("PASS both generic modes without ACLOS, existing game launchers preserved, missing ACE blocked");
        }

        private static void CheckOptionalLauncher()
        {
            var store = new Overlay();
            var command = Setting.From("\"" + ChinaClient + "\" --autostart");
            var enabled = new byte[12];
            enabled[0] = 2;
            store.Write(store.NativeLauncher,command);
            store.Write(VendorApproval,Setting.From(enabled));
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace));
            CheckManagedLauncher(store,false);
            Require(store.Read(VendorApproval).Same(Setting.From(enabled)) && store.RegistrationReads == 0,
                "Default ACE mode silently changed native launcher behavior");
            var optIn = Build(store,Mode.Ace,true);
            Require(String.Equals(optIn.ClientPath,ChinaClient,StringComparison.OrdinalIgnoreCase) &&
                optIn.Edits.Any(e => e.Slot.Id == Managed.Id), "Opt-in omitted the registered launcher");
            Engine.Commit(store,Mode.Ace,optIn);
            CheckManagedLauncher(store,true);
            var restricted = store.Read(VendorApproval);
            var bytes = restricted.Data as byte[];
            Require(bytes != null && bytes.Length == 12 && BitConverter.ToInt32(bytes,0) == 3 &&
                store.Read(store.NativeLauncher).Same(command), "Duplicate vendor startup was not prevented");
            Require(Build(store,Mode.Ace,true).Edits.Count == 0, "Opt-in did not settle");
            Require(Build(store,Mode.Ace,false).Edits.Count == 0, "Default ACE plan attempted to undo an opt-in");
            foreach (Mode target in new[] { Mode.Daily, Mode.Ace })
            {
                Engine.Commit(store,target,Build(store,target,false));
                CheckManagedLauncher(store,target==Mode.Ace);
                Require((store.Read(Parked).Data!=null)==(target==Mode.Daily),"Daily opt-in retention");
                Require(store.Read(store.NativeLauncher).Same(command) && store.Read(VendorApproval).Same(restricted),
                    "Generic switch overwrote native settings after opt-in");
            }
            Console.WriteLine("PASS optional launcher toggled independently, login choice survives mode changes");
        }

        private static void CheckAudit(Overlay store, bool ace)
        {
            var saved = store.Read(Audit);
            var item = StartupAudit.Parse(saved.Data as string);
            Require(saved.Kind == RegistryValueKind.String && item != null && item.Ace == ace,
                "Missing or incorrect one-time verification command");
        }

        private static void CheckFreshInstall()
        {
            var store = new Overlay();
            var tray = new Slot { Hive = Machine, View = Native, Path = RunKey, Name = "ACE-Tray" };
            var cmd = Setting.From("\"" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                @"AntiCheatExpert\ACE-Tray.exe") + "\"");
            var trayApproval = new Slot { Hive = Machine, View = Native, Path = Approved, Name = "ACE-Tray" };
            var clientApproval = new Slot { Hive = User, View = Native, Path = Approved, Name = "ACLOS" };
            var trayBackup = new Slot { Hive = Machine, View = Native, Path = @"SOFTWARE\LocalAceSwitch", Name = "TrayCommand" };
            var stockLauncher = Setting.From("\"" + ChinaClient + "\" --autostart");
            store.Write(store.NativeLauncher,stockLauncher);
            store.Write(tray,cmd);
            store.Write(trayApproval,Setting.From(null));
            store.Write(clientApproval,Setting.From(null));
            store.Write(trayBackup,Setting.From(null));
            Engine.Commit(store,Mode.Daily,Build(store,Mode.Daily),true);
            CheckAudit(store,false);
            Require(store.Read(clientApproval).Data == null, "Daily altered the vendor approval");
            Engine.Commit(store,Mode.Ace,Build(store,Mode.Ace,true),true);
            CheckAudit(store,true);
            CheckManagedLauncher(store,true);
            var restore = Baseline.Restore(store);
            Require(restore.Issues.Count == 0 && restore.BackupTime.HasValue, "No factory restore");
            Require(!restore.Edits.Any(e => e.Slot.Id == Audit.Id && e.After.Data != null),
                "Restore should not recreate a stale verification command");
            var payload = restore.Edits.Single(Baseline.IsRecord);
            var original = payload.Before;
            var tampered = (byte[])((byte[])original.Data).Clone();
            tampered[tampered.Length-1] ^= 1;
            store.Write(payload.Slot,Setting.From(tampered));
            RequireRestoreBlocked(store,"damaged encrypted backup");
            store.Write(payload.Slot,original);
            store.Write(store.NativeLauncher,Setting.From(@"D:\Moved\aclos-launcher.exe"));
            RequireRestoreBlocked(store,"unrelated vendor replacement");
            store.Write(store.NativeLauncher,stockLauncher);
            restore = Baseline.Restore(store);
            restore.Apply(delegate {});
            Require(store.Read(store.NativeLauncher).Same(stockLauncher) && store.Read(tray).Same(cmd)
                && store.Read(clientApproval).Data == null && store.Read(trayApproval).Data == null &&
                store.Read(trayBackup).Data == null && !Baseline.Exists(store), "Factory state not restored");
            Console.WriteLine("PASS fresh profile, one-time audit, original vendor launch command and tamper detection");
        }

        private static int Main()
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                Mode[] modes = (Mode[])Enum.GetValues(typeof(Mode));
                Require(modes.SequenceEqual(new[] { Mode.Daily, Mode.Ace }), "Expected exactly Daily and Ace modes");
                CheckPlanComparison();
                CheckUnexpectedState();
                CheckMinimal();
                CheckSwitchUndo();
                CheckUndoGuards();
                CheckGeneralModes();
                ChinaClient = RegisteredClient();
                CheckIntegrityPreserved();
                CheckBaseline(false);
                CheckBaseline(true);
                if (ChinaClient != null)
                {
                    CheckGameConfirmation();
                    CheckOptionalLauncher();
                    CheckFreshInstall();
                }
                else Console.WriteLine("SKIP optional launcher integration: no registered ACLOS on this host");
                Console.WriteLine("LIVE STATUS (read only)");
                Console.WriteLine(Engine.Describe());
                foreach (Mode mode in modes)
                {
                    Console.WriteLine("LIVE PREVIEW {0} (read only)", mode);
                    try { Console.WriteLine(Engine.Preview(mode)); }
                    catch (InvalidOperationException e) { Console.WriteLine("PREFLIGHT BLOCKED: " + e.Message); }
                }
                foreach (Mode source in modes)
                    foreach (Mode target in modes)
                        Exercise(source, target);
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
    }
}
