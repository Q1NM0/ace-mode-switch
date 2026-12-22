using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LocalAceSwitch
{
    // An in-memory account pointer replaces the registry setter in these tests.
    internal static class DataLocationTests
    {
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        private static void Rejected(Action action)
        {
            try { action(); }
            catch (IOException) { return; }
            throw new InvalidOperationException("Invalid location was accepted");
        }
        private static void CheckRights(string folder)
        {
            var acl = Directory.GetAccessControl(folder);
            var rules = acl.GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
            Check(((SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier)))
                .IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid), "Unexpected owner of data root");
            Check(acl.AreAccessRulesProtected && rules.Length == 3, "Root must have three protected identities");
            foreach (var rule in rules)
            {
                var sid = (SecurityIdentifier)rule.IdentityReference;
                Check(rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)
                    && rule.AccessControlType == AccessControlType.Allow, "Account inheritance");
                if (sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid))
                    Check((rule.FileSystemRights & ~FileSystemRights.Synchronize) == FileSystemRights.ReadAndExecute,
                        "Users have excessive rights");
                else Check((sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                    sid.IsWellKnown(WellKnownSidType.LocalSystemSid)) && rule.FileSystemRights == FileSystemRights.FullControl,
                    "Unexpected write access");
            }
        }
        private static void Exercise(string root)
        {
            string program = Directory.CreateDirectory(Path.Combine(root,"程序")).FullName;
            string active = Directory.CreateDirectory(Path.Combine(root,"原数据")).FullName;
            string previous = active;
            string sid = UserData.Sid;
            string other = "S-1-5-21-555-222-111-1234";
            byte[] backup = UserDataTests.Original();
            const string monitor = @"DISPLAY\XYZ1234\4&19FB0C&0&UID1";
            var from = new AccountData(active,"",sid,() => new AccountData.Record {
                Backup = backup, OnLaunch = false, Recent = new[] { "测试历史" }
            }, ()=>true);
            from.Migrate();
            from.WriteStretch("china",monitor);
            from.WriteSwitch(backup);
            new AccountData(active,"",other,() => new AccountData.Record()).Migrate();
            string target = DataLocation.Suggested(Directory.CreateDirectory(Path.Combine(root,"新位置")).FullName);
            Check(DataLocation.Suggested(target) == target && Path.GetFileName(target) == DataLocation.Name,
                "Parent picker and dedicated folder");
            string empty = Directory.CreateDirectory(Path.Combine(root,"已有空目录")).FullName;
            string full = Directory.CreateDirectory(Path.Combine(root,"已有内容")).FullName;
            var existing = Path.Combine(full,"test.txt");
            File.WriteAllText(existing,"keep");
            foreach (var bad in new[] { "", root, empty, full, active, program, Path.Combine(active,"inside"),
                Path.Combine(program,"inside"), @"\\server\share\invalid", @"Z:relative", Path.Combine(root,"..","escape") })
                Rejected(() => DataLocation.Move(program,active,bad,sid,path => active = path));
            Check(File.ReadAllText(existing) == "keep" && active == previous, "Existing files or path modified");
            DataLocation.Move(program,active,target,sid,delegate(string verified)
            {
                Check(verified == target && File.Exists(Path.Combine(target,sid,"profile.bin")) &&
                    File.Exists(Path.Combine(target,sid,AccountData.StretchFile)) &&
                    File.Exists(Path.Combine(target,sid,AccountData.SwitchFile)),
                    "Pointer changed before copy completed");
                active = verified;
            });
            CheckRights(target);
            var profileRights = File.GetAccessControl(Path.Combine(target,sid,"profile.bin"))
                .GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
            Check(!profileRights.Any(rule => (rule.IdentityReference.Value == sid ||
                ((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.BuiltinUsersSid)) &&
                (rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete |
                    FileSystemRights.ChangePermissions)) != 0), "Ordinary user can overwrite protected profile");
            var displayRights = File.GetAccessControl(Path.Combine(target,sid,AccountData.StretchFile))
                .GetAccessRules(true,true,typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
            Check(displayRights.Any(rule => ((SecurityIdentifier)rule.IdentityReference)
                .IsWellKnown(WellKnownSidType.BuiltinUsersSid) && rule.AccessControlType==AccessControlType.Allow &&
                (rule.FileSystemRights & FileSystemRights.Read)==FileSystemRights.Read),
                "Normal sign-in helper cannot read stretch preference");
            Check(!displayRights.Any(rule => rule.AccessControlType==AccessControlType.Allow &&
                !((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) &&
                !((SecurityIdentifier)rule.IdentityReference).IsWellKnown(WellKnownSidType.LocalSystemSid) &&
                (rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete |
                    FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)) != 0),
                "Ordinary user may edit stretch preference");
            Check(active == target && Directory.Exists(Path.Combine(previous,other)) &&
                !Directory.Exists(Path.Combine(target,other)), "Another account was moved");
            var copy = new AccountData(active,previous,sid,() => { throw new InvalidOperationException("Legacy import"); });
            copy.Migrate();
            Check(copy.ReadBackup().SequenceEqual(backup) && copy.CheckOnLaunch == false &&
                copy.ReadStretch().SequenceEqual(new[]{"china",monitor}) &&
                copy.ReadSwitch().SequenceEqual(backup) &&
                copy.ReadRecent().Single() == "测试历史", "Post-move profile mismatch");
            copy.WriteStretch(null,null);
            copy.WriteSwitch(null);
            copy.WriteBackup(null);
            copy.WriteRecent(new string[0]);
            copy.CheckOnLaunch = true;
            copy.Migrate();
            Check(copy.ReadBackup() == null && copy.ReadRecent().Length == 0 && copy.CheckOnLaunch == true &&
                copy.ReadStretch().Length==0 && copy.ReadSwitch()==null,
                "Post-move changes reverted on next start");
            Check(from.ReadBackup().SequenceEqual(backup) && from.ReadRecent().Length == 1 && from.CheckOnLaunch == false &&
                from.ReadStretch().SequenceEqual(new[]{"china",monitor}) && from.ReadSwitch().SequenceEqual(backup),
                "Changes reached original copy");
            var failed = Path.Combine(root,"提交失败");
            Rejected(() => DataLocation.Move(program,active,failed,sid,path => { throw new IOException("Simulated failure"); }));
            Check(active == target && copy.CheckOnLaunch == true && File.Exists(Path.Combine(failed,sid,"profile.bin")),
                "Failed commit changed active data or removed a published copy");
            File.Delete(Path.Combine(active,sid,"profile.bin"));
            var broken = Path.Combine(root,"未创建");
            Rejected(() => DataLocation.Move(program,active,broken,sid,path => active = path));
            Check(active == target && !Directory.Exists(broken), "Damaged source was migrated");
        }
        private static int Main()
        {
            string name = "AceMove-" + Guid.NewGuid().ToString("N");
            string parent = Path.GetFullPath(Path.GetTempPath());
            string root = Directory.CreateDirectory(Path.Combine(parent,name)).FullName;
            try
            {
                Exercise(root);
                Console.WriteLine("Account location, ACL, isolation, verification and failed commit tests passed.");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.GetType().Name + " " + e.Message);
                return 1;
            }
            finally
            {
                if (String.Equals(root,Path.Combine(parent,name),StringComparison.OrdinalIgnoreCase) &&
                    (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                    Directory.Delete(root,true);
            }
        }
    }
}
