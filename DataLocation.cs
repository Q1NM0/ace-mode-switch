using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using LocalAceSetup;

namespace LocalAceSwitch
{
    internal static class DataLocation
    {
        internal const string Name = "Local ACE Mode Switch Data";
        private static bool Same(string a, string b) { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        internal static string Suggested(string parent)
        {
            return Same(Path.GetFileName(parent.TrimEnd('\\')), Name) ? parent : Path.Combine(parent, Name);
        }
        private static void RequireNew(string path)
        {
            try { File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            throw new IOException("这个位置已存在。请指定全新的专属数据目录，已有空文件夹也不能使用。");
        }
        internal static string Validate(string program, string current, string requested)
        {
            string target = (requested ?? "").Trim().TrimEnd('\\');
            LocationRules.Check(program, target);
            target = Path.GetFullPath(target);
            string from = Path.GetFullPath(current).TrimEnd('\\') + "\\";
            if ((target + "\\").StartsWith(from, StringComparison.OrdinalIgnoreCase) ||
                from.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase))
                throw new IOException("新位置不能与当前数据目录相同或互相包含。");
            RequireNew(target);
            return target;
        }
        private static DirectorySecurity ProtectedRoot()
        {
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            var admin = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            acl.SetOwner(admin);
            const InheritanceFlags inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            acl.AddAccessRule(new FileSystemAccessRule(admin, FileSystemRights.FullControl, inherit,
                PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit,
                PropagationFlags.None, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, inherit,
                PropagationFlags.None, AccessControlType.Allow));
            return acl;
        }
        private static AccountData.Record NoLegacy()
        {
            throw new IOException("当前账户数据不完整，无法迁移。请重新打开主程序检查。");
        }
        private static void ConfirmCopy(AccountData original, AccountData copied)
        {
            if (original.CheckOnLaunch != copied.CheckOnLaunch ||
                !original.ReadDisplayPreferences().SequenceEqual(copied.ReadDisplayPreferences()) ||
                !(original.ReadBackup() ?? new byte[0]).SequenceEqual(copied.ReadBackup() ?? new byte[0]) ||
                !(original.ReadSwitch() ?? new byte[0]).SequenceEqual(copied.ReadSwitch() ?? new byte[0]) ||
                !original.ReadRecent().SequenceEqual(copied.ReadRecent()))
                throw new IOException("数据校验失败，未切换位置。");
        }
        internal static void Change(string current, string requested)
        {
            if (!InstallLocation.IsInstalled) throw new InvalidOperationException("请从已安装的程序更改数据位置。");
            Move(InstallLocation.Folder, current, requested, UserData.Sid, delegate(string path)
            {
                if (!Same(InstallLocation.DataFolder, current))
                    throw new IOException("其他操作更改了数据目录，请重新打开程序核对。");
                InstallLocation.SetAccountFolder(path);
            });
        }
        // Caller commits the new account pointer only after independent read-back.
        // The original SID directory and all other accounts remain untouched.
        internal static void Move(string program, string current, string requested, string sid, Action<string> commit)
        {
            using (var recent = new Mutex(false, @"Local\LocalAceSwitch.Recent"))
            {
                try
                {
                    if (!recent.WaitOne(3000)) throw new IOException("登录助手正在保存记录，请稍后再试。");
                }
                catch (AbandonedMutexException) { }
                try
                {
                    lock (AccountData.ProfileGate)
                    {
                        string target = Validate(program, current, requested);
                        var original = new AccountData(current, "", sid, NoLegacy);
                        original.ReadBackup();
                        original.ReadRecent();
                        original.ReadStretch();
                        string stage = Path.Combine(Path.GetDirectoryName(target), ".ace-" + Path.GetRandomFileName());
                        RequireNew(stage);
                        Directory.CreateDirectory(stage, ProtectedRoot());
                        try
                        {
                            if (!Directory.GetAccessControl(stage).AreAccessRulesProtected)
                                throw new IOException("目标磁盘无法保护账户数据，请更换位置。");
                            var copied = new AccountData(stage, current, sid, NoLegacy);
                            copied.Migrate();
                            ConfirmCopy(original, copied);
                            // Rename within the same volume. An existing destination,
                            // even an empty one created during this move, is rejected.
                            Directory.Move(stage, target);
                        }
                        catch
                        {
                            string account = Path.Combine(stage, new SecurityIdentifier(sid).Value);
                            if (Directory.Exists(account))
                            {
                                File.Delete(Path.Combine(account, "profile.bin"));
                                File.Delete(Path.Combine(account, "recent.bin"));
                                File.Delete(Path.Combine(account, AccountData.StretchFile));
                                File.Delete(Path.Combine(account, AccountData.SwitchFile));
                                Directory.Delete(account);
                            }
                            Directory.Delete(stage);
                            throw;
                        }
                        try
                        {
                            ConfirmCopy(original, new AccountData(target, "", sid, NoLegacy));
                            commit(target);
                        }
                        catch (Exception e)
                        {
                            // Never delete a published directory. A registry failure
                            // could occur after the underlying write succeeded.
                            throw new IOException("未能确认新位置。请重新打开程序核对，副本保留在 " +
                                target + "。\n" + e.Message, e);
                        }
                    }
                }
                finally { recent.ReleaseMutex(); }
            }
        }
    }
}
