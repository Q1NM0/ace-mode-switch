using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace LocalAceSwitch
{
    // Only synthetic data in a private scratch directory. Neither UserData.Current
    // nor the real registry reader is used by this executable.
    internal static class UserDataTests
    {
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        private static void Blocked(Action operation, string message)
        {
            try { operation(); }
            catch (IOException) { return; }
            catch (InvalidDataException) { return; }
            catch (CryptographicException) { return; }
            throw new InvalidOperationException(message);
        }
        internal static byte[] Original()
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write(1);
                writer.Write(DateTime.UtcNow.Ticks);
                writer.Write(1);
                writer.Write(true);
                writer.Write(@"SOFTWARE\LocalAceSwitch");
                writer.Write("TrayCommand");
                writer.Write(false);
                writer.Write("");
                writer.Write(-1);
                writer.Write(1);
                writer.Write("sample");
                writer.Flush();
                return ProtectedData.Protect(stream.ToArray(), Encoding.ASCII.GetBytes("LocalAceSwitch.Profile.v1"),
                    DataProtectionScope.CurrentUser);
            }
        }
        private static AccountData.Record NoLegacy()
        {
            throw new InvalidOperationException("Unexpected fallback to old registry.");
        }
        private const string Game = "0123456789abcdef0123456789abcdef";
        private const string Screen = @"DISPLAY\XYZ1234\4&19FB0C&0&UID1";
        private static void Denied(Action action)
        {
            try { action(); }
            catch (UnauthorizedAccessException) { return; }
            throw new InvalidOperationException("Sign-in helper modified the display preference");
        }
        private static byte[] StretchBytes(string sid, int version, string game, string monitor, bool extra)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8))
            {
                writer.Write((byte)version);
                writer.Write(game);
                writer.Write(monitor);
                if (extra) writer.Write("unexpected");
                writer.Flush();
                return ProtectedData.Protect(stream.ToArray(), Encoding.UTF8.GetBytes("LocalAceSwitch.Stretch.v1|" + sid),
                    DataProtectionScope.CurrentUser);
            }
        }
        private static void Stretch(string root)
        {
            string sid = UserData.Sid;
            string first = Directory.CreateDirectory(Path.Combine(root, "stretch")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "moved")).FullName;
            string folder = Path.Combine(first, sid);
            string path = Path.Combine(folder, AccountData.StretchFile);
            var original = Original();
            var data = new AccountData(first, "", sid, () => new AccountData.Record {
                Backup = original, OnLaunch = true, Recent = new[] { "不变" }
            }, () => true);
            var helper = new AccountData(first, "", sid, NoLegacy, () => false);
            Check(helper.ReadStretch().Length == 0 && !Directory.Exists(folder), "Helper created initial account");
            Blocked(() => data.WriteStretch(Game, Screen), "Preference write before migration");
            data.Migrate();
            byte[] profile = File.ReadAllBytes(Path.Combine(folder, "profile.bin"));
            byte[] recent = File.ReadAllBytes(Path.Combine(folder, "recent.bin"));
            Check(data.ReadStretch().Length == 0 && !File.Exists(path), "Old profile should default to off");
            Check(data.ReadSwitch()==null,"Fresh installation should have no undo point");
            Denied(()=>helper.WriteSwitch(original));
            data.WriteSwitch(original);
            Blocked(()=>data.WriteSwitch(new byte[524289]),"Oversized undo record");
            Check(data.ReadSwitch().SequenceEqual(original),"Failed edit damaged the undo point");
            Denied(() => helper.WriteStretch(Game, Screen));
            Denied(() => helper.WriteStretch("switch", Screen));
            data.WriteStretch("switch", Screen);
            Check(helper.ReadStretch().SequenceEqual(new[]{"switch",Screen}), "Mode switch display choice lost");
            foreach (var invalid in new[] { "Switch", "switch ", "switch\n", "switch1", "desktop" })
                Blocked(() => data.WriteStretch(invalid, Screen), "Invalid mode switch choice");
            Blocked(() => data.WriteStretch("switch", @"\\.\DISPLAY1"), "Switch choice requires a monitor ID");
            Check(helper.ReadStretch().SequenceEqual(new[]{"switch",Screen}), "Bad edit changed mode switch choice");
            data.WriteStretch("china", Screen);
            Check(helper.ReadStretch().SequenceEqual(new[]{"china",Screen}), "Ordinary helper read failed");
            using (var token = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(token).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    var ordinary = new AccountData(first, "", sid, NoLegacy);
                    Check(ordinary.ReadStretch().SequenceEqual(new[]{"china",Screen}), "Unelevated read failed");
                    Denied(() => ordinary.WriteStretch(Game, Screen));
                    Denied(() => ordinary.WriteStretch(null, null));
                }
            Denied(() => helper.WriteStretch(null, null));
            Denied(() => helper.WriteStretch(Game, Screen));
            foreach (var invalid in new[] { null, "", "CHINA", "china\n", Game.ToUpperInvariant(), Game.Substring(1), Game+"a", @"..\test" })
                Blocked(() => data.WriteStretch(invalid, Screen), "Invalid game identity");
            foreach (var invalid in new[] { null, "", @"\\.\DISPLAY1", @"DISPLAY\ABC", @"DISPLAY\ABC\",
                @"DISPLAY\..\X", @"DISPLAY\ABC\..\X", @"DISPLAY\ABC\.bad", @"DISPLAY\ABC\X:ads",
                @"DISPLAY\X\Y\Z", @"PCI\DISPLAY\ABC", @"DISPLAY\X\*", Screen+"\n", Screen+new string('X',200) })
                Blocked(() => data.WriteStretch(Game, invalid), "Invalid display instance");
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Blocked(() => data.WriteStretch(Game, Screen), "Locked preference overwritten");
            Check(helper.ReadStretch().SequenceEqual(new[]{"china",Screen}) && !Directory.EnumerateFiles(folder,"*.tmp").Any(),
                "Invalid edit changed a valid preference or left temporary files");
            data.WriteStretch(Game, Screen);
            Check(helper.ReadStretch().SequenceEqual(new[]{Game,Screen}), "Second target did not replace first");
            byte[] valid = File.ReadAllBytes(path);
            const string alternate=@"DISPLAY\OTHER\009";
            Denied(()=>helper.RememberResolution(Screen,"1440x1080"));
            Blocked(()=>data.RememberResolution(Screen,"1440x1080\n"), "Invalid screen mode");
            data.RememberResolution(Screen,"1440x1080");
            data.RememberResolution(alternate,"1280x960");
            Check(helper.Resolution(Screen.ToLowerInvariant())=="1440x1080" &&
                helper.Resolution(alternate)=="1280x960" && helper.ReadStretch().SequenceEqual(new[]{Game,Screen}),
                "Per-monitor preferences or legacy game link lost");
            data.WriteStretch(null,null);
            Check(helper.Resolution(Screen)=="1440x1080" && helper.ReadStretch().Length==0,
                "Remember size even when linkage is disabled");
            data.WriteStretch(Game,Screen,"1024x768");
            Check(helper.Resolution(Screen)=="1024x768" && helper.Resolution(alternate)=="1280x960",
                "Changing one screen altered another");
            var before=data.ReadDisplayPreferences();
            var firstGame=new GamePreset("china",Screen,"1440x1080",true,true);
            Denied(()=>helper.SavePreset(before,firstGame));
            data.SavePreset(before,firstGame);
            Check(helper.ReadStretch().SequenceEqual(new[]{"switch",Screen}) &&
                helper.Resolution(Screen)=="1440x1080","Active and game-specific preferences diverged");
            var other=new GamePreset(Game,Screen,"1568x1080",false,false);
            Blocked(()=>data.SavePreset(before,other),"Stale game saved after changing the selection");
            data.SavePreset(data.ReadDisplayPreferences(),other);
            Check(helper.ReadStretch().Length==0,"Second game kept the first game's stretch");
            data.SavePreset(data.ReadDisplayPreferences(),new GamePreset("china",alternate,"1280x960",true,false));
            data.WriteStretch(Game,Screen,"1024x768");
            var prefs=helper.ReadDisplayPreferences();
            Check(prefs.Presets.Length==3 && prefs.Presets[0].Monitor==alternate &&
                prefs.Presets[1].Equals(other) && prefs.Presets[2].Equals(firstGame) &&
                helper.Resolution(Screen)=="1024x768","Games, screens or manual preferences interfered");
            Blocked(()=>data.SavePreset(prefs,new GamePreset("switch",Screen,"1568x1080",true,true)),"Invalid game saved");
            Blocked(()=>data.SavePreset(prefs,new GamePreset(Game,Screen,"99999x1",true,true)),"Invalid dimensions saved");
            Check(data.ReadDisplayPreferences().SequenceEqual(prefs),"Rejected preset mutated account");
            var visual=new GamePreset("china",Screen,"1280x960",true,false);
            Denied(()=>helper.SavePreset(prefs,visual,true));
            data.SavePreset(prefs,visual,true);
            prefs=data.ReadDisplayPreferences();
            Check(prefs.Presets[0].Size=="1280x960" && prefs.Presets[0].Start &&
                helper.ReadStretch().SequenceEqual(new[]{Game,Screen}) && helper.Resolution(Screen)=="1024x768",
                "Display-only choice modified login, preferred launch or default display");
            Console.WriteLine("PASS display-only preset preserves existing login and startup choices");
            valid=File.ReadAllBytes(path);
            foreach (var damaged in new[] { new byte[0], new byte[]{0,1,2}, new byte[4097], profile, recent,
                StretchBytes(sid,2,Game,Screen,false), StretchBytes(sid,1,"bad",Screen,false),
                StretchBytes(sid,1,Game,@"PCI\ABC\123",false), StretchBytes(sid,1,Game,Screen,true),
                StretchBytes("S-1-5-21-111-222-333-1234",1,Game,Screen,false) })
            {
                File.WriteAllBytes(path, damaged);
                Blocked(() => helper.ReadStretch(), "Corrupt or cross-account preference accepted");
                data.Migrate();
                Check(data.ReadBackup().SequenceEqual(original) && data.ReadRecent().Single()=="不变" &&
                    data.CheckOnLaunch==true && File.ReadAllBytes(path).SequenceEqual(damaged), "Optional corruption touched profile");
            }
            var copy = new AccountData(second, first, sid, NoLegacy, () => true);
            Blocked(copy.Migrate, "Corruption did not stop directory copy");
            Check(!Directory.EnumerateFileSystemEntries(second).Any(), "Broken migration published");
            data.WriteStretch(null,null);
            Check(!File.Exists(path) && helper.ReadStretch().Length==0,"Explicit clear of corrupt preference");
            File.WriteAllBytes(path, valid);
            Check(copy.ReadStretch().Length==0,"Enabled auto-start from stale location before migration");
            copy.Migrate();
            Check(copy.ReadStretch().SequenceEqual(new[]{Game,Screen}), "Location migration dropped preference");
            Check(copy.ReadDisplayPreferences().SequenceEqual(prefs),"Migration dropped game presets");
            Check(copy.ReadSwitch().SequenceEqual(original),"Location migration dropped the undo point");
            Denied(()=>helper.WriteSwitch(null));
            copy.WriteSwitch(null);
            Check(copy.ReadSwitch()==null && data.ReadSwitch().SequenceEqual(original),"Undo removal affected another path");
            Check(copy.Resolution(Screen)=="1024x768" && copy.Resolution(alternate)=="1280x960",
                "Location migration dropped display resolution");
            copy.WriteStretch(null,null);
            copy.Migrate();
            Check(copy.ReadStretch().Length==0 && data.ReadStretch().SequenceEqual(new[]{Game,Screen}),
                "Clearing new location reached old copy or resurrected");
            Check(profile.SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"profile.bin"))) &&
                recent.SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"recent.bin"))), "Independent records changed");
            var returned = new AccountData(first,second,sid,NoLegacy,()=>true);
            returned.Migrate();
            Check(returned.ReadStretch().Length==0 && returned.ReadBackup().SequenceEqual(original),
                "Reused location resurrected a cleared target");
            Check(returned.ReadSwitch()==null,"Returning to the previous folder revived a consumed undo");
            Console.WriteLine("Stretch preference validation, helper restrictions, corruption, isolation and relocation passed.");
        }
        private static void CheckFeedbackRights(AccountData data, string folder, string sid)
        {
            string feedback = Path.Combine(folder, "recent.bin");
            var original = File.GetAccessControl(feedback);
            var explicitRights = original.GetAccessRules(true, false, typeof(SecurityIdentifier))
                .Cast<FileSystemAccessRule>().Where(rule => rule.IdentityReference.Value == sid &&
                    rule.AccessControlType == AccessControlType.Allow).ToArray();
            Check(explicitRights.Any(rule => (rule.FileSystemRights & FileSystemRights.WriteData) != 0),
                "Sign-in helper write permission");
            Check(!explicitRights.Any(rule => (rule.FileSystemRights &
                (FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.WriteAttributes)) != 0),
                "Sign-in helper received excessive permissions");
            // Simulate the helper with no inherited administrator write rights.
            var restricted = File.GetAccessControl(feedback);
            restricted.SetAccessRuleProtection(true, false);
            restricted.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid),
                FileSystemRights.Read | FileSystemRights.ChangePermissions, AccessControlType.Allow));
            File.SetAccessControl(feedback, restricted);
            try
            {
                data.WriteRecent(new[] { "登录反馈" });
                Check(data.ReadRecent().Single() == "登录反馈", "Helper cannot store feedback");
            }
            finally
            {
                original.SetAccessRuleProtection(false, true);
                File.SetAccessControl(feedback, original);
            }
        }
        private static void Exercise(string root)
        {
            string sid = UserData.Sid;
            string first = Directory.CreateDirectory(Path.Combine(root, "旧 数据")).FullName;
            string second = Directory.CreateDirectory(Path.Combine(root, "新 数据")).FullName;
            string third = Directory.CreateDirectory(Path.Combine(root, "third")).FullName;
            string folder = Path.Combine(first, sid);
            byte[] original = Original();
            var legacy = new AccountData(first, "", sid, () => new AccountData.Record
                { Backup = original, OnLaunch = false, Recent = new[] { "旧记录", "旧记录 2" } });
            Check(legacy.ReadBackup().SequenceEqual(original) && !Directory.Exists(folder), "Read-only compatibility");
            Blocked(() => legacy.WriteBackup(null), "No writes before migration");
            legacy.Migrate();
            var data = new AccountData(first, "", sid, NoLegacy);
            data.Migrate();
            Check(data.ReadBackup().SequenceEqual(original) && data.CheckOnLaunch == false, "Backup and preference");
            Check(data.ReadRecent().SequenceEqual(new[] { "旧记录", "旧记录 2" }), "Recent import");
            CheckFeedbackRights(data, folder, sid);
            data.WriteRecent(Enumerable.Repeat("新记录", 31).Concat(new[] { new string('Q', 230) }).ToArray());
            Check(data.ReadRecent().Length == 30, "Recent bound");
            data.CheckOnLaunch = true;
            Blocked(() => data.WriteBackup(new byte[] { 1, 2, 3 }), "Invalid replacement accepted");
            Check(data.ReadBackup().SequenceEqual(original), "Invalid replacement damaged backup");
            string profile = Path.Combine(folder, "profile.bin");
            using (var locked = new FileStream(profile, FileMode.Open, FileAccess.Read, FileShare.Read))
                Blocked(() => data.WriteBackup(null), "Locked backup replaced");
            Check(data.ReadBackup().SequenceEqual(original) && !Directory.EnumerateFiles(folder, "*.tmp").Any(),
                "Failed write damaged backup or left temporary data");
            var moved = new AccountData(second, first, sid, NoLegacy);
            moved.Migrate();
            Check(moved.CheckOnLaunch == true && moved.ReadRecent().Length == 30 &&
                moved.ReadBackup().SequenceEqual(original), "Path migration lost data");
            moved.WriteRecent(new string[0]);
            moved.CheckOnLaunch = null;
            moved.WriteBackup(null);
            moved.Migrate();
            Check(moved.ReadBackup() == null && moved.CheckOnLaunch == null && moved.ReadRecent().Length == 0,
                "Cleared data resurrected");
            Check(data.ReadBackup().SequenceEqual(original), "Original profile modified");
            var returned = new AccountData(first, second, sid, NoLegacy);
            returned.Migrate();
            Check(returned.ReadBackup() == null && returned.ReadRecent().Length == 0, "Old target was reused");
            returned.WriteBackup(original);
            var invalid = new AccountData(third, null, sid, () => new AccountData.Record { Backup = new byte[] { 1 } });
            Blocked(invalid.Migrate, "Accepted damaged registry backup");
            Check(!Directory.EnumerateFileSystemEntries(third).Any(), "Partial migration committed");
            var missing = new AccountData(Path.Combine(root, "missing"), "", sid, NoLegacy);
            Blocked(missing.Migrate, "Missing data root re-created");
            Blocked(() => missing.ReadBackup(), "Ignored missing data root");
            var stale = new AccountData(third, Path.Combine(root, "lost"), sid, NoLegacy);
            Blocked(stale.Migrate, "Missing previous root ignored");
            var other = new AccountData(first, "", "S-1-5-21-111-222-333-1234", () => new AccountData.Record());
            other.Migrate();
            Check(other.ReadBackup() == null && other.CheckOnLaunch == null && returned.ReadBackup().SequenceEqual(original),
                "Accounts not isolated");
            File.WriteAllBytes(profile, new byte[] { 3, 4, 5 });
            Blocked(returned.Migrate, "Corrupt destination replaced");
            Blocked(() => returned.WriteBackup(null), "Corrupt backup discarded");
            Blocked(() => returned.CheckOnLaunch = true, "Preference overwrote corrupt profile");
            var fromBroken = new AccountData(third, first, sid, NoLegacy);
            Blocked(fromBroken.Migrate, "Corrupt previous account ignored");
            Check(File.ReadAllBytes(profile).SequenceEqual(new byte[] { 3, 4, 5 }), "Corrupt source was overwritten");
            File.Delete(profile);
            Blocked(returned.Migrate, "Missing profile re-imported");
        }
        private static int Main()
        {
            string name = "AceModeDataTest-" + Guid.NewGuid().ToString("N");
            string parent = Path.GetFullPath(Path.GetTempPath());
            string root = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
            try
            {
                Exercise(root);
                Stretch(root);
                Console.WriteLine("User data migration, isolation, safe writes, clear and corruption tests passed.");
                return 0;
            }
            finally
            {
                if (String.Equals(root, Path.Combine(parent, name), StringComparison.OrdinalIgnoreCase) &&
                    (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                    Directory.Delete(root, true);
            }
        }
    }
}
