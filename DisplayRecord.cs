using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using DisplayMode=LocalAceSwitch.ScreenMode.Mode;

namespace LocalAceSwitch
{
    // A single restore point, separate from preferences. No monitor API
    // is invoked when reading, saving or removing this record.
    internal sealed class DisplayRecord
    {
        internal const string FileName="display-restore.bin";
        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        private Guid stamp;
        internal string Monitor,Link;
        // Optional UI label in the encrypted restore record. It never identifies a
        // device or an executable and older records require no migration.
        internal string Scheme;
        internal static string Label(string title)
        {
            if(String.IsNullOrWhiteSpace(title) || title.Length>64 ||
                title.Any(c=>Char.IsControl(c) || Char.IsSurrogate(c) ||
                    Char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)) return null;
            return title.Trim();
        }
        internal DisplayMode Original,Target;
        internal int Scale;
        internal bool Enable,Persistent;

        private static Storage Current()
        {
            if(!InstallLocation.IsInstalled) throw new IOException("请从已安装的程序管理拉伸恢复记录。");
            return new Storage(InstallLocation.DataFolder,UserData.Sid,RegistrationArchive.CheckProtected);
        }
        internal static DisplayRecord Read()
        {
            lock(AccountData.ProfileGate) return InstallLocation.IsInstalled ? Current().Read() : null;
        }
        internal void Save() { lock(AccountData.ProfileGate) Current().Save(this); }
        internal void Delete() { lock(AccountData.ProfileGate) Current().Delete(this); }
        internal static void ForgetInvalid() { lock(AccountData.ProfileGate) Current().ForgetInvalid(); }

        internal bool Matches(DisplayRecord other)
        {
            return other!=null && stamp==other.stamp && Scheme==other.Scheme && Monitor==other.Monitor && Link==other.Link &&
                Original.Matches(other.Original) && Target.Matches(other.Target) && Scale==other.Scale &&
                Enable==other.Enable && Persistent==other.Persistent;
        }
        private void Validate()
        {
            const string suffix=@"#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";
            if(Scheme!=Label(Scheme) || Monitor==null || Monitor.Length>=200 || Monitor.Contains("..") || Monitor.Contains(@"\.") ||
                !Regex.IsMatch(Monitor,@"\ADISPLAY\\[A-Z0-9_&.-]+\\[A-Z0-9_&.-]+\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) ||
                Link==null || Link.Length>=128 ||
                !String.Equals(Link,@"\\?\"+Monitor.Replace('\\','#')+suffix,StringComparison.OrdinalIgnoreCase) ||
                !ScreenMode.ValidSaved(Original,Target) || (Scale!=0 && !NvidiaScale.ValidOriginal(Scale)))
                throw new InvalidDataException("拉伸恢复记录的显示设备或参数无效。");
        }

        // Persist only the fields used to match an enumerated mode. Never
        // serialize a driver structure, a command, a filename or a callback.
        private static void WriteMode(BinaryWriter w,DisplayMode mode)
        {
            w.Write(mode.X); w.Write(mode.Y); w.Write(mode.Hz);
            w.Write(mode.Bits); w.Write(mode.Flags); w.Write(mode.Orientation);
        }
        private static DisplayMode ReadMode(BinaryReader r)
        {
            return new DisplayMode { Size=220, X=r.ReadUInt32(),Y=r.ReadUInt32(),Hz=r.ReadUInt32(),
                Bits=r.ReadUInt32(),Flags=r.ReadUInt32(),Orientation=r.ReadUInt32() };
        }
        private byte[] Encode(byte[] purpose,Guid generation)
        {
            Validate();
            using(var stream=new MemoryStream())
            using(var w=new BinaryWriter(stream,Utf8))
            {
                w.Write(generation.ToByteArray());
                w.Write(Monitor); w.Write(Link);
                WriteMode(w,Original); WriteMode(w,Target);
                w.Write(Scale); w.Write(Enable); w.Write(Persistent);
                if(Scheme!=null) w.Write(Scheme);
                w.Flush();
                var local=ProtectedData.Protect(stream.ToArray(),purpose,DataProtectionScope.LocalMachine);
                return ProtectedData.Protect(local,purpose,DataProtectionScope.CurrentUser);
            }
        }
        private static DisplayRecord Decode(byte[] bytes,byte[] purpose)
        {
            byte[] local=ProtectedData.Unprotect(bytes,purpose,DataProtectionScope.CurrentUser);
            byte[] plain=ProtectedData.Unprotect(local,purpose,DataProtectionScope.LocalMachine);
            using(var r=new BinaryReader(new MemoryStream(plain,false),Utf8))
            {
                var record=new DisplayRecord { stamp=new Guid(r.ReadBytes(16)), Monitor=r.ReadString(),Link=r.ReadString(),
                    Original=ReadMode(r), Target=ReadMode(r), Scale=r.ReadInt32() };
                byte flag=r.ReadByte(), persistent=r.ReadByte();
                if(r.BaseStream.Position<r.BaseStream.Length) record.Scheme=r.ReadString();
                if(record.stamp==Guid.Empty || flag>1 || persistent>1 || r.BaseStream.Position!=r.BaseStream.Length)
                    throw new InvalidDataException("拉伸恢复记录格式异常。");
                record.Enable=flag==1;
                record.Persistent=persistent==1;
                record.Validate();
                return record;
            }
        }

        internal sealed class Storage
        {
            private static readonly byte[] Header=Encoding.ASCII.GetBytes("LocalAceSwitch.Display.v1\n");
            private const int Limit=8192;
            private readonly string root,folder,path;
            private readonly byte[] purpose;
            private readonly Action<string,bool> check;

            internal Storage(string data,string sid,Action<string,bool> verify)
            {
                root=data;
                folder=Path.Combine(root,new SecurityIdentifier(sid).Value);
                path=Path.Combine(folder,FileName);
                purpose=Utf8.GetBytes("LocalAceSwitch.Display.v1|"+sid);
                check=verify;
            }
            private void CheckFolder()
            {
                BackupCatalog.AtRoot(root); // local fixed drive, no reparse points in ancestors
                check(root,true);
                check(folder,true);
            }
            private static byte[] Digest(byte[] bytes)
            {
                using(var hash=SHA256.Create()) return hash.ComputeHash(bytes);
            }
            // The outer checksum distinguishes damaged bytes from transient
            // DPAPI errors. Only the two nested DPAPI checks authorize restore.
            private DisplayRecord Parse(Stream input,bool forget)
            {
                if(input.Length<Header.Length+32 || input.Length>Limit)
                    throw new InvalidDataException("拉伸恢复记录大小异常。");
                using(var reader=new BinaryReader(input,Utf8,true))
                {
                    if(!Header.SequenceEqual(reader.ReadBytes(Header.Length)))
                        throw new InvalidDataException("无法识别此拉伸恢复记录的版本。");
                    var digest=reader.ReadBytes(32);
                    var bytes=reader.ReadBytes((int)(input.Length-input.Position));
                    if(!digest.SequenceEqual(Digest(bytes)))
                    {
                        if(forget) return null;
                        throw new InvalidDataException("拉伸恢复记录已损坏。");
                    }
                    if(forget) throw new InvalidDataException("未确认记录已损坏，已保留原文件。");
                    return Decode(bytes,purpose);
                }
            }
            internal DisplayRecord Read()
            {
                CheckFolder();
                try { check(path,false); }
                catch(FileNotFoundException) { CheckFolder(); return null; }
                using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                    return Parse(input,false);
            }
            internal void Save(DisplayRecord record)
            {
                CheckFolder();
                if(Read()!=null) throw new IOException("请先恢复上次保留的拉伸。");
                var generation=Guid.NewGuid();
                var bytes=record.Encode(purpose,generation);
                if(bytes.Length+Header.Length+32>Limit) throw new IOException("拉伸恢复记录过大。");
                string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
                bool created=false;
                try
                {
                    using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        created=true;
                        stream.Write(Header,0,Header.Length);
                        stream.Write(Digest(bytes),0,32);
                        stream.Write(bytes,0,bytes.Length);
                        stream.Flush(true);
                    }
                    check(temp,false);
                    File.Move(temp,path); // same directory, never overwrite another session
                    created=false;
                    record.stamp=generation;
                    if(!record.Matches(Read())) throw new IOException("拉伸恢复记录写入后未通过核对。");
                }
                finally { if(created) File.Delete(temp); }
            }

            // Delete the verified handle, not a path re-opened after checking.
            [DllImport("kernel32.dll",SetLastError=true)]
            private static extern bool SetFileInformationByHandle(SafeFileHandle file,int kind,ref byte disposition,uint size);
            private void Remove(DisplayRecord expected,bool forget)
            {
                CheckFolder();
                check(path,false);
                using(var input=new FileStream(path,FileMode.Open,FileSystemRights.Read|FileSystemRights.Delete,
                    FileShare.None,4096,FileOptions.None))
                {
                    var saved=Parse(input,forget);
                    if(!forget && !saved.Matches(expected))
                        throw new IOException("拉伸恢复记录已变化，请重新打开工具核对。");
                    byte remove=1;
                    if(!SetFileInformationByHandle(input.SafeFileHandle,4,ref remove,1)) // FileDispositionInfo
                        throw new IOException("无法清除拉伸恢复记录，请检查目录权限。");
                }
            }
            internal void Delete(DisplayRecord record) { Remove(record,false); }
            internal void ForgetInvalid() { Remove(null,true); }
        }
    }
}
