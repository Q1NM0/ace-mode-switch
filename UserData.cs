using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class UserData
    {
        internal const string ProfilePath = @"SOFTWARE\LocalAceSwitch\Profiles";
        internal const string SwitchPath = @"SOFTWARE\LocalAceSwitch\LastSwitch";
        internal static string Sid
        {
            get { using (var account = WindowsIdentity.GetCurrent()) return account.User.Value; }
        }
        internal static AccountData Current
        {
            get
            {
                if (!InstallLocation.IsInstalled) throw new InvalidOperationException("尚未安装软件。");
                return new AccountData(InstallLocation.DataFolder, InstallLocation.PreviousDataFolder,
                    Sid, ReadRegistry);
            }
        }
        internal static void Migrate()
        {
            if (!InstallLocation.IsInstalled) return;
            try { Current.Migrate(); }
            catch (Exception e)
            {
                throw new InvalidOperationException("无法打开或迁移此账户的数据。请检查数据盘、原数据目录及访问权限。"
                    + "\n已保留原始数据。\n" + e.Message, e);
            }
        }
        // The 4.2 values remain available for rollback. Never write to them after migration.
        private static AccountData.Record ReadRegistry()
        {
            var result = new AccountData.Record();
            using (var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = machine.OpenSubKey(ProfilePath))
            {
                string sid = Sid;
                if (key != null && key.GetValueNames().Contains(sid, StringComparer.OrdinalIgnoreCase))
                {
                    result.Backup = key.GetValue(sid, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as byte[];
                    if (result.Backup == null || key.GetValueKind(sid) != RegistryValueKind.Binary)
                        throw new InvalidDataException("原配置备份的类型异常。");
                }
            }
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\LocalAceSwitch\Updates"))
            {
                object flag = key == null ? null : key.GetValue("OnLaunch");
                if (flag != null)
                {
                    if (!Object.Equals(flag, 0) && !Object.Equals(flag, 1))
                        throw new InvalidDataException("原自动更新选项异常。");
                    result.OnLaunch = (int)flag == 1;
                }
            }
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\LocalAceSwitch\Activity"))
            {
                object rows = key == null ? null : key.GetValue("Recent");
                if (rows != null && !(rows is string[])) throw new InvalidDataException("原历史记录格式异常。");
                if (rows != null) result.Recent = (string[])rows;
            }
            return result;
        }
    }

    // Presets contain opaque catalog IDs and display preferences only. Each
    // selection is a proposal for review, never a command for the login helper.
    internal struct GamePreset
    {
        internal readonly string Game,Monitor,Size;
        internal readonly bool Stretch,Start;
        internal GamePreset(string game,string monitor,string size,bool stretch,bool start)
        {
            Game=game; Monitor=monitor; Size=size; Stretch=stretch; Start=start;
        }
        internal bool Matches(string game,string monitor)
        {
            return Game==game && String.Equals(Monitor,monitor,StringComparison.OrdinalIgnoreCase);
        }
    }
    internal sealed class DisplayPreferences
    {
        internal string[] Devices=new string[0];
        internal GamePreset[] Presets=new GamePreset[0];
        internal bool SequenceEqual(DisplayPreferences other)
        {
            return Devices.SequenceEqual(other.Devices) && Presets.SequenceEqual(other.Presets);
        }
    }

    // The installed data root and account directory are writable only by administrators.
    // Only recent.bin accepts writes from a non-elevated sign-in helper for this SID.
    internal sealed class AccountData
    {
        internal sealed class Record
        {
            internal byte[] Backup;
            internal bool? OnLaunch;
            internal string[] Recent = new string[0];
            internal string Source;
        }
        // Preference changes and asynchronous switch/rollback writes share one file.
        internal static readonly object ProfileGate = new object();
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly byte[] BackupPurpose = Encoding.ASCII.GetBytes("LocalAceSwitch.Profile.v1");
        private const string Profile = "profile.bin", Recent = "recent.bin";
        internal const string StretchFile = "stretch.bin";
        internal const string SwitchFile = "last-switch.bin";
        private readonly string root, previous, sid;
        private readonly Func<Record> legacy;
        private readonly Func<bool> mayWriteStretch;
        private readonly byte[] profilePurpose, recentPurpose, stretchPurpose;
        private string Folder { get { return Path.Combine(root, sid); } }
        private string PreviousFolder { get { return previous.Length == 0 ? null : FindFolder(previous); } }

        internal AccountData(string folder, string oldFolder, string account, Func<Record> readLegacy,
            Func<bool> canManageDisplay = null)
        {
            root = Normalize(folder);
            previous = String.IsNullOrEmpty(oldFolder) ? "" : Normalize(oldFolder);
            if (String.Equals(root, previous, StringComparison.OrdinalIgnoreCase)) previous = "";
            sid = new SecurityIdentifier(account).Value;
            legacy = readLegacy;
            mayWriteStretch = canManageDisplay ?? Elevated;
            profilePurpose = Utf8.GetBytes("LocalAceSwitch.Account.v1|" + sid);
            recentPurpose = Utf8.GetBytes("LocalAceSwitch.Recent.v1|" + sid);
            stretchPurpose = Utf8.GetBytes("LocalAceSwitch.Stretch.v1|" + sid);
        }
        private static bool Elevated()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        private static string Normalize(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Length < 4 || path[1] != ':' || path[2] != '\\')
                throw new InvalidDataException("必须指定本机数据目录。");
            string full = Path.GetFullPath(path).TrimEnd('\\');
            if (full.Length < 4) throw new InvalidDataException("不能将盘符根目录用作数据目录。");
            return full;
        }
        private static void CheckPath(string path, bool directory)
        {
            var flags = File.GetAttributes(path);
            if ((flags & FileAttributes.ReparsePoint) != 0 || ((flags & FileAttributes.Directory) != 0) != directory)
                throw new IOException("数据目录或文件类型异常，请检查存储位置。");
        }
        // Missing root, inaccessible volume and a damaged existing account must never
        // look like a new account. Only absence of the SID directory means first use.
        private string FindFolder(string path)
        {
            for (var part = new DirectoryInfo(path); part != null; part = part.Parent)
                CheckPath(part.FullName, true);
            string folder = Path.Combine(path, sid);
            try { CheckPath(folder, true); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { CheckPath(path, true); return null; }
            return folder;
        }
        private static void CheckBackup(byte[] blob)
        {
            if (blob == null) return;
            if (blob.Length > 0 && blob.Length < 262144)
            {
                byte[] plain = ProtectedData.Unprotect(blob, BackupPurpose, DataProtectionScope.CurrentUser);
                if (plain.Length > 16 && plain.Length < 250000 && BitConverter.ToInt32(plain, 0) == 1 &&
                    BitConverter.ToInt64(plain, 4) >= 0 && BitConverter.ToInt64(plain, 4) <= DateTime.MaxValue.Ticks &&
                    BitConverter.ToInt32(plain, 12) > 0 && BitConverter.ToInt32(plain, 12) <= 128) return;
            }
            throw new InvalidDataException("配置备份校验失败，已停止写入。");
        }
        // Opaque, machine- and account-protected bytes. The switch engine alone
        // interprets them. Moving data never imports or executes a setting.
        private static byte[] LoadSwitch(string folder)
        {
            if(folder==null) return null;
            string path=Path.Combine(folder,SwitchFile);
            try { CheckPath(path,false); }
            catch(FileNotFoundException) { CheckPath(folder,true); return null; }
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            using(var reader=new BinaryReader(file))
            {
                if(file.Length<=0 || file.Length>524288) throw new InvalidDataException("上次切换记录大小异常。");
                var bytes=reader.ReadBytes((int)file.Length);
                if(bytes.Length!=file.Length) throw new IOException("上次切换记录读取不完整。");
                return bytes;
            }
        }
        private static void SaveSwitch(string folder,byte[] bytes)
        {
            bool exists=LoadSwitch(folder)!=null;
            if(bytes==null)
            {
                if(exists) File.Delete(Path.Combine(folder,SwitchFile));
                return;
            }
            if(bytes.Length==0 || bytes.Length>524288) throw new InvalidDataException("上次切换记录大小异常。");
            Publish(folder,SwitchFile,bytes,exists);
        }
        internal byte[] ReadSwitch()
        {
            lock(ProfileGate) return LoadSwitch(FindFolder(root) ?? PreviousFolder);
        }
        internal void WriteSwitch(byte[] bytes)
        {
            if(!mayWriteStretch()) throw new UnauthorizedAccessException("请从主程序管理上次切换记录。");
            lock(ProfileGate)
            {
                Writable();
                SaveSwitch(Folder,bytes);
            }
        }
        private static BinaryReader Open(string path, byte[] purpose, int limit)
        {
            CheckPath(path, false);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var reader = new BinaryReader(file))
            {
                if (file.Length <= 0 || file.Length > limit) throw new InvalidDataException("账户数据大小异常。");
                byte[] data = ProtectedData.Unprotect(reader.ReadBytes((int)file.Length), purpose, DataProtectionScope.CurrentUser);
                return new BinaryReader(new MemoryStream(data), Utf8);
            }
        }
        private Record Load(string folder)
        {
            using (var r = Open(Path.Combine(folder, Profile), profilePurpose, 300000))
            {
                var record = new Record { Source = r.ReadString() };
                byte flag = r.ReadByte();
                int length = r.ReadInt32();
                if (flag > 2 || length < 0 || length >= 262144 || r.BaseStream.Length - r.BaseStream.Position != length)
                    throw new InvalidDataException("账户配置格式异常。");
                if (flag != 2) record.OnLaunch = flag == 1;
                if (length > 0) record.Backup = r.ReadBytes(length);
                CheckBackup(record.Backup);
                return record;
            }
        }
        private void Save(string folder, Record record, bool replace)
        {
            CheckBackup(record.Backup);
            byte[] bytes;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8))
            {
                writer.Write(record.Source);
                writer.Write((byte)(record.OnLaunch.HasValue ? record.OnLaunch.Value ? 1 : 0 : 2));
                writer.Write(record.Backup == null ? 0 : record.Backup.Length);
                if (record.Backup != null) writer.Write(record.Backup);
                writer.Flush();
                bytes = ProtectedData.Protect(stream.ToArray(), profilePurpose, DataProtectionScope.CurrentUser);
            }
            Publish(folder, Profile, bytes, replace);
        }
        private static void Publish(string folder, string name, byte[] bytes, bool replace)
        {
            string path = Path.Combine(folder, name);
            string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (replace) { CheckPath(path, false); File.Replace(temp, path, null); }
                else File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        // A single optional, SID-bound record, separate from profile.bin and
        // the helper-writable feedback file. Old installations default to off.
        private static void ValidateStretch(string game, string monitor)
        {
            if (game == null || game.Length > 32 ||
                !Regex.IsMatch(game, @"\A(?:china|switch|[0-9a-f]{32})\z", RegexOptions.CultureInvariant) ||
                monitor == null || monitor.Length >= 200 || monitor.Contains("..") ||
                monitor.Contains(@"\.") || monitor.Contains(@".\") || monitor.EndsWith(".", StringComparison.Ordinal) ||
                !Regex.IsMatch(monitor, @"\ADISPLAY\\[A-Za-z0-9_&.-]+\\[A-Za-z0-9_&.-]+\z", RegexOptions.CultureInvariant))
                throw new InvalidDataException("游戏或监视器标识无效，请重新选择拉伸联动。");
        }
        private static bool HasStretch(string folder)
        {
            try { CheckPath(Path.Combine(folder, StretchFile), false); return true; }
            catch (FileNotFoundException) { CheckPath(folder, true); return false; }
        }
        // v1 contains just the active game/device pair. v2 stores an optional
        // pair and up to 16 independent device/size pairs in one atomic write.
        // No coordinates, device numbers or refresh rates survive a reconnect.
        private static void ValidateSize(string monitor,string size)
        {
            ValidateStretch("switch",monitor);
            if(size==null || !Regex.IsMatch(size,@"\A[1-9][0-9]{0,4}x[1-9][0-9]{0,4}\z",RegexOptions.CultureInvariant))
                throw new InvalidDataException("拉伸分辨率格式异常。");
            var parts=size.Split('x');
            if(Int32.Parse(parts[0])>UInt16.MaxValue || Int32.Parse(parts[1])>Int32.Parse(parts[0]))
                throw new InvalidDataException("拉伸分辨率超出范围。");
        }
        private static string[] ActivePair(string[] data)
        {
            return data.Length==0 || data[0]=="" ? new string[0] : new[]{data[0],data[1]};
        }
        private static string[] WithSize(string[] pair,string[] old,string monitor,string size)
        {
            var result=new System.Collections.Generic.List<string>(pair.Length==0 ? new[]{"",""} : pair);
            if(size!=null)
            {
                ValidateSize(monitor,size);
                if(size!="1568x1080") { result.Add(monitor); result.Add(size); }
            }
            for(int i=2;i<old.Length && result.Count<34;i+=2)
                if(size==null || !String.Equals(monitor,old[i],StringComparison.OrdinalIgnoreCase))
                { result.Add(old[i]); result.Add(old[i+1]); }
            return result.Count==2 ? pair : result.ToArray();
        }
        // Version 3 appends the most recent 64 game/device pairs. Keep them
        // together with the active display link for atomic commit and migration.
        private static void CheckPreset(GamePreset preset)
        {
            ValidateStretch(preset.Game,preset.Monitor);
            if(preset.Game=="switch") throw new InvalidDataException("游戏配置标识无效。");
            ValidateSize(preset.Monitor,preset.Size);
        }
        private DisplayPreferences LoadStretch(string folder)
        {
            var result=new DisplayPreferences();
            if (folder == null || !HasStretch(folder)) return result;
            using (var reader = Open(Path.Combine(folder, StretchFile), stretchPurpose, 32768))
            {
                int version=reader.ReadByte();
                if (version!=1 && version!=2 && version!=3) throw new InvalidDataException("拉伸联动配置版本不受支持。");
                string game = reader.ReadString(), monitor = reader.ReadString();
                if(version==1 || game!="" || monitor!="") ValidateStretch(game,monitor);
                int count=version==1 ? 0 : reader.ReadByte();
                if(count>16 || (version==2 && count==0)) throw new InvalidDataException("拉伸配置数量异常。");
                var data=new string[2+count*2];
                data[0]=game;
                data[1]=monitor;
                for(int i=2;i<data.Length;i+=2)
                {
                    data[i]=reader.ReadString();
                    data[i+1]=reader.ReadString();
                    ValidateSize(data[i],data[i+1]);
                    for(int j=2;j<i;j+=2)
                        if(String.Equals(data[i],data[j],StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("拉伸配置存在重复的监视器。");
                }
                if(version==3)
                {
                    int number=reader.ReadByte();
                    if(number<1 || number>64) throw new InvalidDataException("游戏配置数量异常。");
                    var presets=new GamePreset[number];
                    for(int i=0;i<number;i++)
                    {
                        int flags=reader.ReadByte();
                        var preset=new GamePreset(reader.ReadString(),reader.ReadString(),reader.ReadString(),
                            (flags&1)!=0,(flags&2)!=0);
                        CheckPreset(preset);
                        if(flags>3 || presets.Take(i).Any(p=>p.Matches(preset.Game,preset.Monitor)))
                            throw new InvalidDataException("游戏配置重复或无效。");
                        presets[i]=preset;
                    }
                    result.Presets=presets;
                }
                if (reader.BaseStream.Position != reader.BaseStream.Length)
                    throw new InvalidDataException("拉伸联动配置格式异常。");
                if(count!=0 || game!="") result.Devices=data;
                return result;
            }
        }
        private void SaveStretch(string folder, DisplayPreferences preferences)
        {
            var pair=preferences.Devices;
            bool hasPresets=preferences.Presets.Length!=0;
            if(hasPresets && pair.Length==0) pair=new[]{"",""};
            bool exists = HasStretch(folder);
            if (!exists && pair.Length == 0) return;
            if (!mayWriteStretch()) throw new UnauthorizedAccessException("请在主程序中修改拉伸联动。");
            if (pair.Length == 0)
            {
                File.Delete(Path.Combine(folder, StretchFile));
                return;
            }
            if(pair[0]!="" || pair[1]!="") ValidateStretch(pair[0], pair[1]);
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8))
            {
                writer.Write((byte)(hasPresets ? 3 : pair.Length==2 ? 1 : 2));
                writer.Write(pair[0]);
                writer.Write(pair[1]);
                if(pair.Length>2 || hasPresets)
                {
                    writer.Write((byte)((pair.Length-2)/2));
                    for(int i=2;i<pair.Length;i++) writer.Write(pair[i]);
                }
                if(hasPresets)
                {
                    writer.Write((byte)preferences.Presets.Length);
                    foreach(var p in preferences.Presets)
                    {
                        writer.Write((byte)((p.Stretch ? 1 : 0) | (p.Start ? 2 : 0)));
                        writer.Write(p.Game);
                        writer.Write(p.Monitor);
                        writer.Write(p.Size);
                    }
                }
                writer.Flush();
                Publish(folder, StretchFile, ProtectedData.Protect(stream.ToArray(), stretchPurpose,
                    DataProtectionScope.CurrentUser), exists);
            }
        }
        internal string[] ReadStretch()
        {
            // A helper must never re-enable an old choice from a previous path.
            return ActivePair(ReadDisplayPreferences().Devices);
        }
        internal DisplayPreferences ReadDisplayPreferences()
        {
            lock (ProfileGate) return LoadStretch(FindFolder(root));
        }
        internal string Resolution(string monitor)
        {
            var data=ReadDisplayPreferences().Devices;
            for(int i=2;i<data.Length;i+=2)
                if(String.Equals(data[i],monitor,StringComparison.OrdinalIgnoreCase)) return data[i+1];
            return "1568x1080";
        }
        internal void RememberResolution(string monitor,string size)
        {
            lock(ProfileGate)
            {
                if(!mayWriteStretch()) throw new UnauthorizedAccessException("请在主程序中修改拉伸分辨率。");
                var folder=FindFolder(root);
                if(folder==null) throw new IOException("请先打开主程序迁移账户数据。");
                CheckPath(Path.Combine(folder, Profile), false);
                var old=LoadStretch(folder);
                var next=WithSize(ActivePair(old.Devices),old.Devices,monitor,size);
                if(!old.Devices.SequenceEqual(next))
                {
                    old.Devices=next;
                    SaveStretch(folder,old);
                }
            }
        }
        internal void WriteStretch(string gameId, string monitorId,string size=null)
        {
            lock (ProfileGate)
            {
                var folder = FindFolder(root);
                if (folder == null) throw new IOException("请先打开主程序迁移账户数据。");
                CheckPath(Path.Combine(folder, Profile), false);
                bool clear=gameId==null && monitorId==null;
                var old=new DisplayPreferences();
                try { old=LoadStretch(folder); }
                catch(CryptographicException) { if(!clear) throw; }
                catch(InvalidDataException) { if(!clear) throw; }
                catch(EndOfStreamException) { if(!clear) throw; }
                if(!clear) ValidateStretch(gameId,monitorId);
                old.Devices=WithSize(clear ? new string[0] : new[]{ gameId,monitorId },old.Devices,monitorId,size);
                SaveStretch(folder,old);
            }
        }
        internal void SavePreset(DisplayPreferences expected,GamePreset preset,bool displayOnly=false)
        {
            lock(ProfileGate)
            {
                if(!mayWriteStretch()) throw new UnauthorizedAccessException("请在主程序中修改游戏配置。");
                CheckPreset(preset);
                var folder=FindFolder(root);
                if(folder==null) throw new IOException("请先打开主程序迁移账户数据。");
                CheckPath(Path.Combine(folder,Profile),false);
                var state=LoadStretch(folder);
                if(!state.SequenceEqual(expected)) throw new IOException("游戏配置已变化，请重新确认。");
                if(displayOnly)
                {
                    // Display shortcuts never supersede a sign-in or mode-switch link.
                    var old=state.Presets.FirstOrDefault(p=>p.Matches(preset.Game,preset.Monitor));
                    if(old.Game!=null)
                        preset=new GamePreset(preset.Game,preset.Monitor,preset.Size,preset.Stretch,old.Start);
                }
                else
                {
                    var active=ActivePair(state.Devices);
                    if(preset.Stretch) active=new[]{"switch",preset.Monitor};
                    else if(active.Length==2 && active[0]=="switch") active=new string[0];
                    state.Devices=WithSize(active,state.Devices,preset.Monitor,preset.Stretch?preset.Size:null);
                }
                state.Presets=new[]{preset}.Concat(state.Presets.Where(p=>!p.Matches(preset.Game,preset.Monitor))).Take(64).ToArray();
                if(!state.SequenceEqual(expected)) SaveStretch(folder,state);
            }
        }
        private static string[] Filter(string[] rows)
        {
            return rows.Where(row => !String.IsNullOrEmpty(row) && row.Length < 220).Take(30).ToArray();
        }
        private string[] LoadRecent(string folder)
        {
            using (var r = Open(Path.Combine(folder, Recent), recentPurpose, 32768))
            {
                int count = r.ReadInt32();
                if (count < 0 || count > 30) throw new InvalidDataException("历史记录数量异常。");
                string[] rows = new string[count];
                for (int i = 0; i < count; i++) rows[i] = r.ReadString();
                if (r.BaseStream.Position != r.BaseStream.Length) throw new InvalidDataException("历史记录格式异常。");
                return Filter(rows);
            }
        }
        private void SaveRecent(string folder, string[] rows, bool create)
        {
            string file = Path.Combine(folder, Recent);
            rows = Filter(rows);
            byte[] bytes;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Utf8))
            {
                writer.Write(rows.Length);
                foreach (string row in rows) writer.Write(row);
                writer.Flush();
                bytes = ProtectedData.Protect(stream.ToArray(), recentPurpose, DataProtectionScope.CurrentUser);
            }
            if (!create) CheckPath(file, false);
            using (var output = new FileStream(file, create ? FileMode.CreateNew : FileMode.Open,
                FileSystemRights.WriteData, FileShare.None, 4096, FileOptions.None))
            {
                output.Write(bytes, 0, bytes.Length);
                output.SetLength(bytes.Length);
                output.Flush(true);
            }
            if (create)
            {
                var acl = File.GetAccessControl(file);
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.WriteData,
                    AccessControlType.Allow));
                File.SetAccessControl(file, acl);
            }
        }
        private Record Source(string folder)
        {
            if (folder == null)
            {
                Record record = legacy();
                CheckBackup(record.Backup);
                return record;
            }
            return ReadPrevious(folder);
        }
        private Record ReadPrevious(string folder)
        {
            var saved = Load(folder);
            saved.Recent = LoadRecent(folder);
            return saved;
        }
        internal void Migrate()
        {
            string existing = FindFolder(root);
            if (existing != null)
            {
                var current = Load(existing);
                // The account override can survive multiple software upgrades. Once
                // imported, the old directory is never consulted for that move again.
                if (String.Equals(current.Source, previous, StringComparison.OrdinalIgnoreCase))
                    return;
                string old = PreviousFolder;
                if (old != null)
                {
                    current = ReadPrevious(old);
                    SaveStretch(existing, LoadStretch(old));
                    SaveSwitch(existing, LoadSwitch(old));
                    SaveRecent(existing, current.Recent, false);
                }
                current.Source = previous;
                Save(existing, current, true);
                return;
            }
            // Stage and verify all files before publishing the account directory.
            // Its presence is the durable migration marker, even after a clear.
            string prior = PreviousFolder;
            var initial = Source(prior);
            var stretch = LoadStretch(prior);
            var undo = LoadSwitch(prior);
            initial.Source = previous;
            string stage = Path.Combine(root, "." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                Save(stage, initial, false);
                SaveRecent(stage, initial.Recent, true);
                SaveStretch(stage, stretch);
                SaveSwitch(stage,undo);
                var saved = Load(stage);
                if (saved.OnLaunch != initial.OnLaunch ||
                    !LoadStretch(stage).SequenceEqual(stretch) ||
                    !(LoadSwitch(stage) ?? new byte[0]).SequenceEqual(undo ?? new byte[0]) ||
                    !(saved.Backup ?? new byte[0]).SequenceEqual(initial.Backup ?? new byte[0]) ||
                    !LoadRecent(stage).SequenceEqual(Filter(initial.Recent)))
                    throw new IOException("新账户数据校验失败。");
                Directory.Move(stage, Folder);
            }
            catch
            {
                File.Delete(Path.Combine(stage, Profile));
                File.Delete(Path.Combine(stage, Recent));
                File.Delete(Path.Combine(stage, StretchFile));
                File.Delete(Path.Combine(stage, SwitchFile));
                Directory.Delete(stage);
                throw;
            }
        }
        private Record Read()
        {
            string folder = FindFolder(root);
            return folder == null ? Source(PreviousFolder) : Load(folder);
        }
        private Record Writable()
        {
            string folder = FindFolder(root);
            if (folder == null) throw new IOException("请先打开主程序迁移账户数据。");
            return Load(folder);
        }
        internal byte[] ReadBackup() { return Read().Backup; }
        internal void WriteBackup(byte[] bytes)
        {
            lock (ProfileGate)
            {
                var record = Writable();
                record.Backup = bytes;
                Save(Folder, record, true);
            }
        }
        internal bool? CheckOnLaunch
        {
            get { return Read().OnLaunch; }
            set
            {
                lock (ProfileGate)
                {
                    var record = Writable();
                    record.OnLaunch = value;
                    Save(Folder, record, true);
                }
            }
        }
        internal string[] ReadRecent()
        {
            string folder = FindFolder(root);
            return folder == null ? Filter(Source(PreviousFolder).Recent) : LoadRecent(folder);
        }
        internal void WriteRecent(string[] rows)
        {
            string folder = FindFolder(root);
            if (folder == null) throw new IOException("请先打开主程序迁移账户数据。");
            SaveRecent(folder, rows, false);
        }
    }
}
