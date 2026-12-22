using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;

namespace LocalAceSwitch
{
    // Two generations of signed data in the current account's protected directory.
    // Versioned filenames retain the revision floor even if a file is truncated.
    internal sealed class RuleCache
    {
        private readonly RuleChannel channel;
        private readonly bool pinDigest;
        private readonly string stem, floorFile;
        private readonly Regex fileName;
        private int floorRevision;
        private string floorDigest;
        private readonly string folder, key;
        internal int Highest { get; private set; }
        internal RuleDocument Current { get; private set; }
        private readonly List<int> good = new List<int>();

        private static void CheckFolder(string folder)
        {
            if (String.IsNullOrEmpty(folder) || folder.Length<4 || folder[1]!=':' || folder[2]!='\\' ||
                !String.Equals(folder,Path.GetFullPath(folder),StringComparison.OrdinalIgnoreCase) ||
                new DriveInfo(folder.Substring(0,3)).DriveType != DriveType.Fixed)
                throw new IOException("规则缓存必须在本机的账户数据目录内。");
            var chain = new Stack<string>();
            for (var part = new DirectoryInfo(folder);part != null; part=part.Parent) chain.Push(part.FullName);
            foreach (string next in chain)
            {
                var flags=File.GetAttributes(next);
                if ((flags & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                    throw new IOException("规则目录存在异常链接，已停止写入。");
            }
        }
        private string PathFor(int revision)
        {
            return Path.Combine(folder,stem+revision.ToString("D10",CultureInfo.InvariantCulture)+".txt");
        }
        internal RuleCache(string directory,string publicKey,RuleChannel selected=RuleChannel.Discovery)
        {
            folder=directory; key=publicKey;
            channel=selected;
            pinDigest=channel!=RuleChannel.Discovery;
            string name;
            switch (channel)
            {
                case RuleChannel.Discovery: name="ace-rules"; break;
                case RuleChannel.Launchers: name="ace-launchers"; break;
                case RuleChannel.Profiles: name="ace-profiles"; break;
                default: throw new ArgumentOutOfRangeException("selected");
            }
            floorFile=Path.Combine(folder,name+".floor");
            stem=name+"-";
            fileName=new Regex(@"\A"+Regex.Escape(stem)+@"([0-9]{10})\.txt\z",RegexOptions.CultureInvariant);
            Reload();
        }
        private RuleDocument Verify(byte[] bytes)
        {
            return RuleDocument.VerifyChannel(bytes,key,channel);
        }

        // Launchers affect eligibility for user-approved exit requests. A damaged
        // latest revision must never re-enable a rule withdrawn in a newer release.
        // Keep the digest outside the payload so repairs cannot change a revision.
        private void RememberDigest(int revision,string digest)
        {
            if (!pinDigest || revision<1 || revision<=floorRevision) return;
            CheckFolder(folder);
            string temp=Path.Combine(folder,".rules-"+Guid.NewGuid().ToString("N")+".tmp");
            bool created=false;
            try
            {
                using (var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    byte[] version=BitConverter.GetBytes(revision);
                    stream.Write(version,0,version.Length);
                    // No trusted digest after an incomplete migration: only a newer revision can recover.
                    byte[] hash=System.Text.Encoding.ASCII.GetBytes(digest ?? new string('0',64));
                    stream.Write(hash,0,hash.Length);
                    stream.Flush(true);
                }
                CheckFolder(folder);
                if (File.Exists(floorFile))
                {
                    if ((File.GetAttributes(floorFile)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                        throw new IOException("启动器规则版本记录异常。");
                    File.Replace(temp,floorFile,null);
                }
                else File.Move(temp,floorFile);
                created=false;
                Reload();
                if (floorRevision!=revision || (digest!=null && floorDigest!=digest))
                    throw new IOException("启动器规则版本记录回读失败。");
            }
            finally { if (created) try { File.Delete(temp); } catch (IOException) { } }
        }
        private void Reload()
        {
            CheckFolder(folder);
            good.Clear();
            Highest=floorRevision=0;
            floorDigest=null;
            Current=null;
            try
            {
                byte[] floor=RuleDocument.ReadSmall(floorFile);
                if (floor.Length!=(pinDigest?68:4) || BitConverter.ToInt32(floor,0)<1)
                    throw new InvalidDataException("规则迁移记录有误。");
                Highest=floorRevision=BitConverter.ToInt32(floor,0);
                if (pinDigest)
                {
                    floorDigest=System.Text.Encoding.ASCII.GetString(floor,4,64);
                    if (!Regex.IsMatch(floorDigest,@"\A[A-F0-9]{64}\z"))
                        throw new InvalidDataException("启动器规则版本记录有误。");
                }
            }
            catch (FileNotFoundException) { }
            int scanned=0;
            foreach (var file in Directory.EnumerateFiles(folder,stem+"*.txt",SearchOption.TopDirectoryOnly))
            {
                if (++scanned>64) throw new IOException("规则缓存文件过多，请检查数据目录。");
                var match=fileName.Match(Path.GetFileName(file));
                int n;
                if (!match.Success || !Int32.TryParse(match.Groups[1].Value,NumberStyles.None,
                    CultureInfo.InvariantCulture,out n) || n<1) continue;
                Highest=Math.Max(n,Highest);
                try
                {
                    var doc=Verify(RuleDocument.ReadSmall(file));
                    if (doc.Revision!=n || (pinDigest && n==floorRevision && doc.Digest!=floorDigest)) continue;
                    good.Add(n);
                    if (Current==null || n>Current.Revision) Current=doc;
                }
                catch (Exception) { /* Never interpret an unauthenticated cache file. */ }
            }
            if (pinDigest && Current!=null && Current.Revision!=Highest) Current=null;
        }
        // A new account folder inherits both usable copies, never the damaged
        // bytes. Preserve the revision floor when the newest copy was corrupt.
        internal void CopyPrior(RuleCache old)
        {
            if (channel!=old.channel) throw new InvalidDataException("不能混用不同类型的规则目录记录。");
            if (Highest!=0) return;
            if (pinDigest)
            {
                if (old.Current!=null) Save(old.Current.Bytes,CancellationToken.None);
                else RememberDigest(old.Highest,old.Highest==old.floorRevision ? old.floorDigest : null);
                return;
            }
            foreach (int n in old.good.OrderByDescending(x=>x).Take(2).Reverse())
            {
                byte[] bytes=RuleDocument.ReadSmall(old.PathFor(n));
                if (Verify(bytes).Revision!=n) throw new InvalidDataException();
                Save(bytes,CancellationToken.None);
            }
            if (old.Highest>Highest)
            {
                CheckFolder(folder);
                using (var stream=new FileStream(floorFile,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    byte[] floor=BitConverter.GetBytes(old.Highest);
                    stream.Write(floor,0,floor.Length);
                    stream.Flush(true);
                }
                Reload();
            }
        }
        internal void CheckVersion(RuleDocument doc)
        {
            if (doc.Revision<Highest) throw new InvalidDataException("规则版本倒退，已保留本机版本。");
            if (pinDigest && doc.Revision==Highest && Current==null &&
                (doc.Revision!=floorRevision || doc.Digest!=floorDigest))
                throw new InvalidDataException("启动器规则与原记录不符，请使用原签名文件或更新版本。");
            if (Current!=null && doc.Revision==Current.Revision && doc.Digest!=Current.Digest)
                throw new InvalidDataException("同一规则版本内容不一致，已保留原文件。");
        }
        internal RuleDocument Save(byte[] bytes,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var doc=Verify(bytes);
            Reload();
            CheckVersion(doc);
            if (Current!=null && doc.Revision==Current.Revision)
            {
                RememberDigest(doc.Revision,doc.Digest);
                return Current;
            }
            string target=PathFor(doc.Revision);
            string temp=Path.Combine(folder,".rules-"+Guid.NewGuid().ToString("N")+".tmp");
            bool created=false;
            try
            {
                using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    stream.Write(doc.Bytes,0,doc.Bytes.Length);
                    stream.Flush(true);
                }
                if (Verify(RuleDocument.ReadSmall(temp)).Digest!=doc.Digest)
                    throw new IOException("新规则写入校验失败，已保留原文件。");
                CheckFolder(folder);
                cancel.ThrowIfCancellationRequested();
                if (doc.Revision==Highest && File.Exists(target))
                {
                    // Only repair a broken copy of this same revision, never a valid list.
                    if ((File.GetAttributes(target) & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                        throw new IOException("当前规则文件类型异常。");
                    File.Replace(temp,target,null);
                }
                else File.Move(temp,target);
                created=false;
                Reload();
                if (Current==null || Current.Digest!=doc.Digest) throw new IOException("规则回读失败。");
                RememberDigest(doc.Revision,doc.Digest);
                if (Current==null || Current.Digest!=doc.Digest) throw new IOException("启动器规则回读失败。");
                // Confined to older signed copies with matching canonical names.
                foreach (int n in good.OrderByDescending(x=>x).Skip(2))
                {
                    try
                    {
                        string old=PathFor(n);
                        CheckFolder(folder);
                        if (Verify(RuleDocument.ReadSmall(old)).Revision==n) File.Delete(old);
                    }
                    catch (Exception) { /* Retention never invalidates a newly verified file. */ }
                }
                return Current;
            }
            finally { if (created) try { File.Delete(temp); } catch (IOException) { } }
        }
    }
}
