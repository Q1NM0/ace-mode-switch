using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    // Scan and signature checks are read-only. All configuration tests use an
    // isolated store with no write-through, no launch and no service access.
    internal static class GameTests
    {
        private const RegistryHive User = RegistryHive.CurrentUser;
        private const RegistryHive Machine = RegistryHive.LocalMachine;
        private const RegistryView Native = RegistryView.Registry64;
        private const string Registration = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ACLOS";
        private const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string Run = StartupAudit.Run;
        private const string Key = GameStartup.China;
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

        private sealed class Overlay : SystemStore
        {
            private readonly Dictionary<string,Setting> values =
                new Dictionary<string,Setting>(StringComparer.OrdinalIgnoreCase);
            internal readonly List<Slot> Writes = new List<Slot>();
            internal bool MissingRegistration;

            internal override Setting Read(Slot slot)
            {
                Setting value;
                if (values.TryGetValue(slot.Id, out value)) return value;
                if (!MissingRegistration && Same.Equals(slot.Path,Registration)) return base.Read(slot);
                return Setting.From(null);
            }
            internal override string[] Names(RegistryHive hive, RegistryView view, string path)
            {
                var prefix = new Slot { Hive = hive, View = view, Path = path, Name = "" }.Id;
                return values.Where(x => x.Value.Data != null && x.Key.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Key.Substring(prefix.Length)).ToArray();
            }
            internal override void CheckServiceAccess(string name) { throw new Exception("Unexpected service access"); }
            internal override void Write(Slot slot, Setting value)
            {
                bool ownRun = slot.Hive == User && slot.View == Native && (Same.Equals(slot.Path,Run) || Same.Equals(slot.Path,Paused)) &&
                    (slot.Name == Key || GameStartup.IsExtra(slot.Name));
                bool approval = Same.Equals(slot.Path,Approval) || Same.Equals(slot.Path,Approval + "32");
                bool backup = slot.Hive == Machine && Same.Equals(slot.Path,@"SOFTWARE\LocalAceSwitch\Profiles");
                Require(slot.Service == null && (ownRun || approval || backup), "Unexpected write outside game settings");
                Writes.Add(slot);
                values[slot.Id] = value;
            }
            private static Slot At(string path,string name,RegistryHive hive,RegistryView view)
            {
                return new Slot { Hive = hive, View = view, Path = path, Name = name };
            }
            internal void Seed(string path,string name,object value,RegistryHive hive = User,RegistryView view = Native)
            {
                values[At(path,name,hive,view).Id] = Setting.From(value);
            }
            internal Setting Get(string path,string name,RegistryHive hive = User,RegistryView view = Native)
            {
                return Read(At(path,name,hive,view));
            }
        }

        private static void Require(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        private static void ExpectRejected(Overlay store,StartupOption option,string message)
        {
            int count = store.Writes.Count;
            bool rejected = false;
            try { GameStartup.Commit(store,option); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected && store.Writes.Count == count, message);
        }
        private static byte[] Marker(byte value,byte stamp = 0)
        {
            var bytes = new byte[12];
            bytes[0] = value;
            bytes[4] = stamp;
            return bytes;
        }
        private static void Restore(Overlay store)
        {
            var restore = Baseline.Restore(store);
            Require(restore.Issues.Count == 0 && restore.Edits.Any(Baseline.IsRecord), "No valid recovery plan");
            Engine.ApplyReadBack(store,restore);
            Require(!Baseline.Exists(store), "Recovery point was not consumed");
        }

        private static GameInfo Scan()
        {
            List<GameInfo> games = GameCatalog.Scan();
            var evidence = new HashSet<string>(Same);
            foreach (var game in games)
            {
                Require(!String.IsNullOrWhiteSpace(game.Name) && Directory.Exists(game.Root) &&
                    File.Exists(game.Evidence) && game.Evidence.StartsWith(game.Root + "\\",StringComparison.OrdinalIgnoreCase) &&
                    evidence.Add(game.Evidence), "Missing or duplicate catalog evidence");
                Require(GameEntry.IsId(GameEntry.Id(game)), "Unusable catalog id");
                Require(!Same.Equals(Path.GetFileName(game.Root),"AntiCheatExpert"), "Shared component listed as game");
            }
            var results = GameStartup.Scan();
            Require(results.Select(x => x.Key).Distinct(Same).Count() == results.Count, "Duplicate startup options");
            foreach (var choice in results)
                Require(choice.Change != null && (choice.Key == Key || GameStartup.IsExtra(choice.Key)) &&
                    choice.Available == (choice.Change.Issues.Count == 0 && choice.Change.Edits.Count > 0),
                    "Startup option did not match preview state");
            var valorant = games.SingleOrDefault(game => game.IsValorant);
            string installed = ClientInfo.InstalledPath();
            if (installed != null)
            {
                Require(valorant != null && Same.Equals(valorant.Launcher,installed) &&
                    results.Any(x => x.Key == Key && x.Game != null && x.Game.IsValorant), "Registered VAL installation not found");
                Require(GameEntry.Trusted(installed) && !GameEntry.Eligible(valorant), "VAL should use its dedicated launcher verifier");
            }
            Console.WriteLine("PASS read-only scan: {0} install(s), {1} startup option(s), VAL detected={2}",
                games.Count,results.Count,valorant != null);
            return installed == null ? null : valorant;
        }

        private static void CheckIdentities()
        {
            var game = new GameInfo { Root = @"C:\Games\Sample" };
            string id = GameEntry.Id(game);
            var alternate = new GameInfo { Root = @"c:/games/SAMPLE/" };
            Require(GameEntry.IsId(id) && id == GameEntry.Id(alternate), "Local identity is not canonical");
            Require(!GameEntry.IsId(null) && !GameEntry.IsId(id + "x") && !GameEntry.IsId(new string('Z',32)),
                "Malformed identity accepted");
            Require(GameEntry.Id(new GameInfo { Root = @"..\Sample" }) == "" &&
                GameEntry.Id(new GameInfo { Root = @"\\host\share\Sample" }) == "", "Unsafe local identity");
            var steam = new GameInfo { Root = game.Root, SteamId = "12345" };
            Require(GameEntry.Id(steam) == GameEntry.Id(new GameInfo { SteamId = steam.SteamId }) &&
                GameEntry.Id(steam) != id && !GameEntry.Eligible(steam), "Steam id accepted without install evidence");
            Require(GameCatalog.Local(Environment.SystemDirectory,true) == null &&
                GameCatalog.Local(@"\\host\share\Game",true) == null &&
                GameCatalog.Launcher(game.Root,game.Root + @"\SetupLauncher.exe") == null &&
                GameCatalog.Launcher(game.Root,@"C:\Games\Sample2\Launcher.exe") == null,
                "A non-game or out-of-tree entry was eligible");
            string key = GameStartup.Prefix + id;
            string command = GameStartup.ExtraCommand(key);
            Require(GameStartup.Owned(key,command) && !GameStartup.Owned(key,command + " extra") &&
                !GameStartup.IsExtra(key + ".extra") && !command.Contains(game.Root), "Opaque game command ownership");
            Console.WriteLine("PASS game identity, local evidence boundaries and exact command ownership");
        }

        private const string Paused=@"Software\LocalAceSwitch\PausedGames";
        private const string Boot=@"SYSTEM\CurrentControlSet\Services\ACE-BOOT";
        private static void CheckPausedChoice(GameInfo game)
        {
            var store=new Overlay();
            store.Seed(Boot,"Start",4,Machine);
            var choice=GameStartup.Read(store,game,Key,false);
            Require(choice.Available,"Missing daily toggle");
            GameStartup.Commit(store,choice);
            Require(store.Get(Run,Key).Data==null && GameStartup.Owned(Key,store.Get(Paused,Key).Data as string),
                "Daily selection must not schedule a sign-in helper");
            var off=GameStartup.Read(store,game,Key,false);
            Require(off.Enabled && off.ManagedOn && off.Available,"Paused choice must stay editable");
            GameStartup.Commit(store,off);
            Require(store.Get(Run,Key).Data==null && store.Get(Paused,Key).Data==null,"Daily opt out");
            GameStartup.Commit(store,GameStartup.Read(store,game,Key,false));
            var selected=store.Get(Paused,Key);
            Restore(store);
            Require(store.Get(Run,Key).Data==null && store.Get(Paused,Key).Data==null,"Restore while paused");
            store.Seed(Paused,Key,selected.Data);
            GameStartup.Commit(store,GameStartup.Read(store,game,Key,false));
            Restore(store);
            Require(store.Get(Run,Key).Data==null && store.Get(Paused,Key).Same(selected),
                "Restoring a disabled choice while staying in Daily must keep it paused");
            Console.WriteLine("PASS daily choice, edit and restoration without creating Run entries");
        }
        private static void CheckExternalSources()
        {
            const string account=@"LAB\example", sid="S-1-5-21-1-2-3-1001";
            var store=new Overlay { MissingRegistration=true };
            var game=new GameInfo { IsValorant=true, Launcher=@"D:\My Game\aclos-launcher.exe" };
            var sources=new StartupSources(account,sid);
            var item=GameStartup.Read(store,game,Key,false,true);
            int edits=item.Change.Edits.Count;
            sources.TaskEntry("one",game.Launcher,true,"Logon",true,sid,account);
            sources.TaskEntry("ONE",game.TrayLauncher,true,"Logon",true,sid,account);
            sources.Apply(item);
            Require(item.VendorTotal==1 && item.VendorNotice.Contains("登录任务") &&
                item.NoticeFor(true).Contains("重复") && !item.NoticeFor(false).Contains("重复"),
                "One logon source per task and live duplicate notice");
            Require(item.Change.Edits.Count==edits && item.VendorCount==0 && !item.NativeOn &&
                store.Writes.Count==0,"Scanning changed approval or generated edits");
            sources.TaskEntry("off",game.Launcher,false,"Logon",true,sid,account);
            sources.TaskEntry("inactive",game.Launcher,true,"Logon",false,sid,account);
            sources.TaskEntry("other",game.Launcher,true,"Logon",true,@"LAB\other",account);
            sources.TaskEntry("different",game.Launcher,true,"Boot",true,null,@"LAB\other");
            sources.TaskEntry("daily",game.Launcher,true,"Daily",true,sid,account);
            sources.TaskEntry("wrapper",@"C:\Tools\app.exe "+game.Launcher,true,"Logon",true,null,sid);
            sources.TaskEntry("same filename",@"D:\Another\aclos-launcher.exe",true,"Logon",true,null,sid);
            sources.LinkEntry("off",game.Launcher,Marker(3),null);
            sources.LinkEntry("unknown",game.Launcher,new byte[0],null);
            sources.LinkEntry("disabled for user",game.Launcher,Marker(3),Marker(2));
            sources.Apply(item);
            Require(item.VendorTotal==1,"Disabled, nonmatching or unrelated startup sources admitted");
            sources.LinkEntry("lnk",game.TrayLauncher,Marker(2),null);
            sources.TaskEntry("boot",game.Launcher,true,"Boot",true,null,"S-1-5-18");
            sources.Apply(item);
            Require(item.VendorTotal==3 && item.VendorNotice.Contains("开机任务") &&
                item.VendorNotice.Contains("启动文件夹") && item.VendorNotice.Contains("重复"),
                "Startup folder and boot task missing");
            item.Shared=true;
            Require(item.VendorNotice.Contains("共用") && !item.VendorNotice.Contains("重复"),
                "Shared launcher counted as a definite game start");
            item.Game=new GameInfo { Launcher=@"C:\Tools\ModeLogin.exe" };
            sources.TaskEntry("tool",item.Game.Launcher,true,"Logon",true,sid,sid);
            sources.Apply(item);
            Require(item.VendorTotal==0,"Tool was treated as a vendor");
            var now=new DateTimeOffset(2030,3,4,0,0,0,TimeSpan.Zero);
            Require(StartupSources.InWindow(null,null,now) &&
                StartupSources.InWindow("2020-04-12T00:00:00Z","2040-01-01T00:00:00Z",now) &&
                !StartupSources.InWindow("2032-01-01T00:00:00Z",null,now) &&
                !StartupSources.InWindow(null,"2020-04-12T00:00:00Z",now) &&
                !StartupSources.InWindow("bad-date",null,now),"Task trigger boundary handling");
            Console.WriteLine("PASS advisory boot/logon tasks, user and trigger checks, disabled links, deduplication and shared platform exclusions");
        }

        private static void CheckVendorNotices()
        {
            var store=new Overlay { MissingRegistration=true };
            var game=new GameInfo { IsValorant=true, Launcher=@"D:\My Game\aclos-launcher.exe" };
            store.Seed(Run,"Elsewhere",@"D:\Other\aclos-launcher.exe");
            store.Seed(Run,"Tray","\""+game.TrayLauncher+"\" --autostart");
            store.Seed(Run,"Primary","\""+game.Launcher+"\"",Machine,RegistryView.Registry32);
            var duplicate=GameStartup.Read(store,game,Key,false,true);
            Require(duplicate.VendorCount==2 && duplicate.VendorNotice.Contains("重复") && !duplicate.Available &&
                duplicate.Change.Edits.Count==0,"Tray and standard vendor launchers not reported together");
            Require(duplicate.Sources.Count==2 && duplicate.Sources.All(x=>x.Manager==StartupManager.Logins) &&
                duplicate.Sources.Any(x=>Same.Equals(x.Name,"Primary") && x.Type.Contains("所有用户") && x.Type.Contains("32 位")) &&
                duplicate.Sources.Any(x=>Same.Equals(x.Name,"Tray") && x.Type.Contains("当前用户")),
                "Windows startup provenance must preserve the exact user or machine source");
            store.Seed(Approval+"32","Primary",Marker(3),User);
            var advisory=GameStartup.Read(store,game,Key,false,true);
            Require(advisory.VendorCount==1 && !advisory.NativeOn && advisory.VendorNotice.Contains("日常") &&
                !advisory.Available,"Disabled machine item or unrelated same-name launcher misidentified");
            var shared=GameStartup.Read(store,game,Key,true,false);
            Require(shared.VendorCount==1 && shared.Change.Edits.Count==0 && !shared.Available,
                "Shared startup offered for modification");
            store.Seed(Approval,"Tray",Marker(3));
            Require(GameStartup.Read(store,game,Key,false,true).VendorNotice==null && store.Writes.Count==0,
                "Disabled or unrelated launcher reported active");
            Console.WriteLine("PASS separate tray login, machine Run32 opt-out, shared platform and unrelated names");
        }

        private static void CheckStartupManagers()
        {
            const string sid="S-1-5-21-1-2-3-1001";
            var store=new Overlay { MissingRegistration=true };
            var game=new GameInfo { Launcher=@"D:\Games\Sample\launch.exe" };
            store.Seed(Run,"MyGame","\""+game.Launcher+"\" --private-argument");
            var item=GameStartup.Read(store,game,Key,true,true);
            var sources=new StartupSources(@"LAB\example",sid);
            sources.TaskEntry(@"\Studio\Open Game",game.Launcher,true,"Logon",true,sid,sid);
            sources.LinkEntry(@"D:\private\Startup\Sample.lnk",game.Launcher,null,Marker(2),false);
            sources.LinkEntry(@"C:\shared\Startup\Sample.lnk",game.Launcher,null,Marker(2),true);
            sources.Apply(item);
            sources.Apply(item);
            Require(item.Sources.Count==4 && item.VendorTotal==4 && item.Change.Edits.Count==0 && store.Writes.Count==0,
                "Repeat annotation must not duplicate, omit or modify existing startup items");
            Require(item.Sources.Single(x=>x.Manager==StartupManager.Tasks).Name==@"\Studio\Open Game" &&
                item.Sources.Single(x=>x.Manager==StartupManager.PersonalFolder).Name=="Sample.lnk" &&
                item.Sources.Single(x=>x.Manager==StartupManager.CommonFolder).Name=="Sample.lnk" &&
                !item.VendorNotice.Contains("Open Game") && !item.VendorNotice.Contains("Sample.lnk") &&
                !item.VendorNotice.Contains("MyGame"),"Missing task hierarchy, missing shortcut or local details in summary");
            var unsafeName=new StartupSource(StartupManager.Tasks,"登录任务","Task\r\n\u202eName");
            Require(unsafeName.Name=="TaskName","Untrusted multiline or bidirectional label");
            string system=Environment.SystemDirectory;
            var login=StartupSource.Management(StartupManager.Logins);
            var tasks=StartupSource.Management(StartupManager.Tasks);
            var personal=StartupSource.Management(StartupManager.PersonalFolder);
            var all=StartupSource.Management(StartupManager.CommonFolder);
            Require(new[]{login,tasks,personal,all}.All(x=>!x.UseShellExecute && x.WorkingDirectory==system) &&
                login.FileName==Path.Combine(system,"Taskmgr.exe") && login.Arguments=="/startup" &&
                tasks.FileName==Path.Combine(system,"mmc.exe") && tasks.Arguments=="\""+Path.Combine(system,"taskschd.msc")+"\"" &&
                personal.FileName==Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe") &&
                personal.FileName==all.FileName && personal.Arguments=="shell:startup" && all.Arguments=="\"shell:common startup\"",
                "Unexpected startup management utility, shell delegation or argument");
            bool blocked=false;
            try { StartupSource.Management((StartupManager)99); } catch(ArgumentOutOfRangeException) { blocked=true; }
            Require(blocked,"Unknown manager not rejected");
            Console.WriteLine("PASS read-only startup source names, grouping, privacy and fixed Windows destinations without launch");
        }

        private static void CheckSwitchChoices(GameInfo game)
        {
            var store=new Overlay();
            store.Seed(Boot,"Start",4,Machine);
            Func<StartupOption> read=()=>GameStartup.Read(store,game,Key,false,true);
            var off=read();
            Require(off.Available && !off.ManagedOn && off.Change.Edits.Single().Slot.Path==Run,"Must target ACE, not current Daily");
            var choices=new GameChoices(new[]{off});
            choices.Select(off,true);
            Require(store.Writes.Count==0,"Checkbox changed configuration before confirmation");
            var first=new Plan(store);
            choices.Merge(first,new[]{read()});
            Engine.ApplyReadBack(store,Baseline.WithBackup(store,first));
            Require(GameStartup.Owned(Key,store.Get(Run,Key).Data as string) && store.Get(Paused,Key).Data==null,"Switch did not enable selected game");
            var pause=new Plan(store);
            GameStartup.Transfer(store,pause,true);
            Engine.ApplyReadBack(store,Baseline.WithBackup(store,pause));
            var selected=read();
            Require(selected.Available && selected.ManagedOn,"Paused choice not preselected");
            var games=new GameChoices(new[]{selected});
            games.Select(selected,false);
            var resume=new Plan(store);
            GameStartup.Transfer(store,resume,false);
            Require(resume.Edits.Count==2 && resume.Edits.All(games.Covers),"Unmatched game transfer");
            games.Merge(resume,new[]{read()});
            Require(resume.Edits.Single().Slot.Path==Paused && !resume.Edits.Single().GameTransfer,"Opt-out failed to replace transfer");
            bool failed=false;
            try { Baseline.WithBackup(store,resume).Apply(delegate { throw new InvalidOperationException("simulated later failure"); }); }
            catch(InvalidOperationException) { failed=true; }
            Require(failed && read().ManagedOn && store.Get(Run,Key).Data==null,"Mode failure failed to roll back selection");
            Engine.ApplyReadBack(store,Baseline.WithBackup(store,resume));
            Require(!read().ManagedOn && store.Get(Paused,Key).Data==null && store.Get(Run,Key).Data==null,"Managed opt-out left a command");
            Restore(store);
            var vendor="\""+game.Launcher+"\" --start";
            store.Seed(Run,"Vendor",vendor);
            Require(!read().Available && read().VendorCount==1,"New duplicate offered");
            bool stale=false;
            try { choices.Merge(new Plan(store),new[]{read()}); }
            catch(InvalidOperationException) { stale=true; }
            Require(stale,"New native startup ignored after confirmation");
            store.Seed(Paused,Key,"\""+LauncherPlan.LoginHelper+"\" china \""+game.Launcher+"\"");
            var duplicate=read();
            Require(duplicate.Available && duplicate.ManagedOn && duplicate.VendorCount==1,"Dual startup not reported");
            var remove=new GameChoices(new[]{duplicate});
            remove.Select(duplicate,false);
            var target=new Plan(store);
            GameStartup.Transfer(store,target,false);
            remove.Merge(target,new[]{read()});
            Engine.ApplyReadBack(store,Baseline.WithBackup(store,target));
            Require(store.Get(Run,"Vendor").Same(Setting.From(vendor)) && store.Get(Approval,"Vendor").Data==null &&
                store.Get(Paused,Key).Data==null,"Mode changed a vendor approval");
            store.Seed(Approval,"Vendor",Marker(3));
            Require(read().Available && read().VendorCount==0,"Disabled vendor reported active");
            store.Seed(Approval,Key,Marker(3));
            Require(!read().Available && read().Change.Edits.Count==0,"Windows opt-out silently reversed");
            Console.WriteLine("PASS switch checkbox preview, stale vendor detection, atomic opt-in/out, rollback and Windows approval");
        }

        private static void CheckValorant(GameInfo game)
        {
            CheckPausedChoice(game);
            var store = new Overlay();
            const string other = "OtherGame";
            const string otherCommand = "\"C:\\Other\\Launcher.exe\" --login";
            store.Seed(Run,other,otherCommand);
            var enable = GameStartup.Read(store,game,Key,false);
            Require(enable.Available && !enable.Enabled && enable.Change.ClientPath == game.Launcher &&
                store.Writes.Count == 0, "Independent VAL enable unavailable");
            GameStartup.Commit(store,enable);
            string owned = "\"" + LauncherPlan.LoginHelper + "\" china \"" + game.Launcher + "\"";
            Require(store.Get(Run,Key).Same(Setting.From(owned)) && GameStartup.Owned(Key,owned) &&
                Baseline.Exists(store), "Managed command or backup missing");
            ExpectRejected(store,enable,"Repeated enable applied the stale preview");
            var disable = GameStartup.Read(store,game,Key,false);
            Require(disable.Enabled && disable.ManagedOn && !disable.NativeOn && disable.Available, "Managed switch state");
            GameStartup.Commit(store,disable);
            Require(!GameStartup.Read(store,game,Key,false).Enabled && store.Get(Run,Key).Data == null,
                "Managed switch did not turn off");
            Restore(store);
            Require(store.Get(Run,other).Same(Setting.From(otherCommand)), "Unrelated login command changed");

            store.Seed(Run,Key,owned);
            GameStartup.Commit(store,GameStartup.Read(store,game,Key,false));
            Require(store.Get(Run,Key).Data == null, "Existing managed command was not removed");
            Restore(store);
            Require(store.Get(Run,Key).Same(Setting.From(owned)), "Original verified command not recovered");
            Console.WriteLine("PASS independent VAL enable, stale click, disable and prior managed command restore");
        }

        private static void CheckVendor(GameInfo game, RegistryHive hive,RegistryView view)
        {
            var store = new Overlay();
            const string name = "ACLOS";
            string group = view == Native ? Approval : Approval + "32";
            string original = "\"" + game.Launcher + "\" --autostart";
            store.Seed(Run,name,original,hive,view);
            store.Seed(group,name,Marker(2,7),hive);
            var disable = GameStartup.Read(store,game,Key,false);
            Require(disable.Enabled && disable.NativeOn && !disable.ManagedOn && disable.Available &&
                disable.Change.Edits.Count == 1 && Same.Equals(disable.Change.Edits[0].Slot.Path,group),
                "Native launcher was not recognized");
            // Same on/off state, different pre-image. Commit must compare the actual bytes.
            store.Seed(group,name,Marker(2,8),hive);
            ExpectRejected(store,disable,"Stale native approval overwritten");
            GameStartup.Commit(store,GameStartup.Read(store,game,Key,false));
            Require(store.Get(group,name,hive).Same(Setting.From(Marker(3))) &&
                store.Get(Run,name,hive,view).Same(Setting.From(original)), "Changed the vendor command itself");
            var enable = GameStartup.Read(store,game,Key,false);
            Require(!enable.Enabled && enable.Available, "Managed enable after native off");
            GameStartup.Commit(store,enable);
            var active = GameStartup.Read(store,game,Key,false);
            Require(active.ManagedOn && !active.NativeOn, "Duplicate launch paths left enabled");
            store.Seed(Run,name,@"C:\Other\aclos-launcher.exe",hive,view);
            Require(Baseline.Restore(store).Issues.Count > 0, "Approval restore followed a replacement launcher");
            store.Seed(Run,name,original,hive,view);
            Restore(store);
            Require(store.Get(group,name,hive).Same(Setting.From(Marker(2,8))) &&
                store.Get(Run,Key).Data == null && store.Get(Run,name,hive,view).Same(Setting.From(original)),
                "Vendor restore failed");
            Console.WriteLine("PASS vendor {0}/{1} native startup, stale bytes, selective changes and restore",hive,view);
        }

        private static void CheckBlocked(GameInfo game)
        {
            var store = new Overlay();
            var proposed = GameStartup.Read(store,game,Key,false);
            Require(proposed.Available, "Missing initial preview");
            const string unrelated = @"C:\Unrelated\Launcher.exe";
            store.Seed(Run,Key,unrelated);
            ExpectRejected(store,proposed,"Foreign same-name command overwritten after preview");
            var conflict = GameStartup.Read(store,game,Key,false);
            Require(!conflict.Available && conflict.Change.Issues.Count > 0, "Foreign command offered for editing");
            ExpectRejected(store,conflict,"Foreign command was changed");
            Require(store.Get(Run,Key).Same(Setting.From(unrelated)), "Name conflict not preserved");
            store.Seed(Run,Key,null);
            var shared = GameStartup.Read(store,game,Key,true);
            Require(!shared.Available && shared.Change.Issues.Count > 0, "Shared launcher enabled");
            ExpectRejected(store,shared,"Shared launcher commit");
            store.MissingRegistration = true;
            ExpectRejected(store,proposed,"Unregistered launcher accepted after preview");
            Require(!GameStartup.Read(store,game,Key,false).Available, "Missing installation record");
            store.MissingRegistration = false;
            var missing = new GameInfo { IsValorant = true, Name = game.Name, Root = game.Root,
                Launcher = game.Launcher, Evidence = game.Evidence + ".missing" };
            Require(!GameStartup.Read(store,missing,Key,false).Available, "Missing installation evidence");
            store.Seed(Run,"ACLOS","\"" + game.Launcher + "\"");
            store.Seed(Approval,"ACLOS",new byte[] { 99 });
            var invalid = GameStartup.Read(store,game,Key,false);
            Require(!invalid.Available && invalid.Change.Issues.Count > 0, "Unexpected approval accepted");
            ExpectRejected(store,invalid,"Malformed approval changed");
            Require(store.Writes.Count == 0, "Blocked tests wrote data");
            Console.WriteLine("PASS same-name conflict, shared launcher, missing registration/evidence and malformed state");
        }

        private static void CheckOrphan()
        {
            var store = new Overlay();
            var game = new GameInfo { Name = "Missing", Root = @"C:\GameTests\Missing" };
            string key = GameStartup.Prefix + GameEntry.Id(game);
            var blocked = GameStartup.Read(store,game,key,false);
            Require(!blocked.Available && blocked.Change.Issues.Count > 0 && !GameEntry.Eligible(game),
                "Missing independent launcher accepted");
            string owned = GameStartup.ExtraCommand(key);
            store.Seed(Run,key,owned);
            store.Seed(Run,Key,@"C:\Other\Unknown.exe");
            var cleanup = GameStartup.Cleanup(store);
            Require(cleanup.Edits.Count == 1 && cleanup.Edits[0].Slot.Name == key && cleanup.Edits[0].After.Data == null,
                "Cleanup should target only valid owned commands");
            var removed = GameStartup.Read(store,null,key,false);
            Require(removed.Enabled && removed.Available, "Orphan command cannot be removed");
            GameStartup.Commit(store,removed);
            Require(store.Get(Run,key).Data == null && store.Get(Run,Key).Data != null &&
                Baseline.Restore(store).Issues.Count > 0, "Orphan command removed incorrectly or silently re-enabled");
            Console.WriteLine("PASS missing entry, orphan cleanup and unavailable game restore protection");
        }

        private static void CheckAudit()
        {
            const long boot = 63000000000L;
            string command = StartupAudit.Create(true,true,boot);
            var pending = StartupAudit.Parse(command);
            var login = StartupAudit.Parse(StartupAudit.Create(false,false,boot));
            Require(pending != null && pending.Restart && pending.Ace && pending.Boot == boot &&
                pending.Pending(boot+3) && !pending.Pending(boot+4) && login != null && !login.Ace &&
                !login.Pending(boot) && !login.Restart, "Audit command round trip or boot boundary");
            foreach (string bad in new[] { null,"",command+" extra",command.Substring(0,command.Length-1),
                command.Replace("verify ace","verify invalid"),command.Replace(" boot "," now "),
                command.Replace("63000000000","0"),command.Replace("63000000000","-1"),
                command.Replace("ModeLogin.exe","Different.exe") })
                Require(StartupAudit.Parse(bad) == null,"Invalid audit command accepted");
            var store = new Overlay();
            var same = new Plan(store);
            var changed = new Plan(store);
            changed.Edits.Add(new Edit { Slot = new Slot { Service = "ACE-BOOT" } });
            Require(!Engine.NeedsRestart(Mode.Ace,same,"运行中",null,boot) &&
                Engine.NeedsRestart(Mode.Ace,same,"已停止",null,boot) &&
                Engine.NeedsRestart(Mode.Ace,changed,"运行中",null,boot) &&
                Engine.NeedsRestart(Mode.Ace,same,"运行中",pending,boot) &&
                !Engine.NeedsRestart(Mode.Ace,same,"运行中",pending,boot+10) &&
                !Engine.NeedsRestart(Mode.Daily,same,"运行中",pending,boot) &&
                Engine.NeedsRestart(Mode.Daily,changed,"运行中",null,boot) &&
                !Engine.NeedsRestart(Mode.Daily,changed,"已停止",null,boot), "Incorrect restart recommendation");
            Require(StartupAudit.Diagnose(true,1,"运行中",true) == null &&
                StartupAudit.Diagnose(false,3,"运行中",false) != null &&
                StartupAudit.Diagnose(false,3,"已停止",false) != null &&
                StartupAudit.Diagnose(false,4,"已停止",false) == null &&
                StartupAudit.Diagnose(false,4,"已停止",true) != null &&
                StartupAudit.Diagnose(false,4,"运行中",false) != null &&
                StartupAudit.Diagnose(true,3,"运行中",true) != null &&
                StartupAudit.Diagnose(true,1,"已停止",true) != null &&
                StartupAudit.Diagnose(true,1,"运行中",false) != null &&
                StartupAudit.Diagnose(false,3,"未知",false) != null, "Startup diagnosis");
            Console.WriteLine("PASS audit parsing, pending restart rules and startup diagnosis");
        }

        internal static int Main()
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                CheckIdentities();
                CheckVendorNotices(); CheckExternalSources(); CheckStartupManagers();
                CheckAudit();
                var game = Scan();
                if (game != null)
                {
                    CheckSwitchChoices(game);
                    CheckValorant(game);
                    CheckVendor(game,User,Native);
                    CheckVendor(game,Machine,RegistryView.Registry32);
                    CheckBlocked(game);
                }
                else Console.WriteLine("SKIP VAL integration on a host without the registered launcher");
                CheckOrphan();
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
    }
}
