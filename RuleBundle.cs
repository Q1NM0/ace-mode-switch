using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LocalAceSwitch
{
    // A five-file legacy ZIP is rules-only. A full ZIP also needs the publisher's
    // original manifests and the exact signed setup payload. Never unpack paths.
    internal sealed class RuleBundle
    {
        internal enum Result { Imported, Identical, Older, Failed }
        private static readonly string[] Names={"rules.txt","launchers.txt","profiles.txt"};
        private static readonly string[] Labels={"组件识别规则","启动器适配","专用启动器适配"};
        private readonly RuleDocument[] items=new RuleDocument[Names.Length];
        private RuleBundle() {}
        internal ReleaseInfo Setup { get; private set; }
        private byte[] installer,latestBytes,setupBytes;

        internal byte[] InstallerFor(Version current)
        {
            if(Setup==null || !Setup.IsNewer(current))
                throw new InvalidOperationException("只能用完整的离线包升级到更高版本。");
            using(var memory=new MemoryStream(installer,false)) UpdateFeed.VerifyPackage(memory,Setup);
            return installer;
        }

        private static byte[] ReadEntry(ZipArchiveEntry entry,long maximum,CancellationToken token)
        {
            const string bad="分享包内的文件大小不正确，请重新获取。";
            if(entry.Length<1 || entry.Length>maximum) throw new InvalidDataException(bad);
            byte[] data=new byte[(int)entry.Length];
            using(var stream=entry.Open())
            {
                int read=0;
                while(read<data.Length)
                {
                    token.ThrowIfCancellationRequested();
                    int n=stream.Read(data,read,Math.Min(65536,data.Length-read));
                    if(n<=0) throw new InvalidDataException(bad);
                    read+=n;
                }
                if(stream.ReadByte()!=-1) throw new InvalidDataException(bad);
            }
            return data;
        }

        internal static RuleBundle Read(string path,string key,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!String.Equals(Path.GetExtension(path),".zip",StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(path)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                throw new InvalidDataException("请选择完整的 ZIP 分享包。");
            return Read(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read),key,token);
        }

        internal static RuleBundle Read(Stream input,string key,CancellationToken token)
        {
            var bundle=new RuleBundle();
            using(input)
            {
                token.ThrowIfCancellationRequested();
                // Match the 32 MiB setup ceiling and allow 1 MiB for metadata and rules.
                if (input.Length<1 || input.Length>33*1024*1024)
                    throw new InvalidDataException("请选择不超过 33 MB 的 ZIP 分享包。");
                using(var zip=new ZipArchive(input,ZipArchiveMode.Read,false,Encoding.UTF8))
                {
                    const string bad="分享包内容不完整或包含异常文件，请重新获取。";
                    bool complete=zip.Entries.Count==7;
                    if(!complete && zip.Entries.Count!=5) throw new InvalidDataException(bad);
                    bool guide=false;
                    ZipArchiveEntry setup=null;
                    ReleaseInfo latest=null;
                    foreach(var entry in zip.Entries)
                    {
                        token.ThrowIfCancellationRequested();
                        int i=Array.IndexOf(Names,entry.FullName);
                        if(entry.Length<1) throw new InvalidDataException(bad);
                        if(i>=0)
                        {
                            if(bundle.items[i]!=null || entry.Length>RuleDocument.Limit)
                                throw new InvalidDataException(bad);
                            byte[] raw=ReadEntry(entry,RuleDocument.Limit,token);
                            try { bundle.items[i]=RuleDocument.VerifyChannel(raw,key,(RuleChannel)i); }
                            catch(InvalidDataException) { throw new InvalidDataException(Labels[i]+"的签名或格式无效。"); }
                        }
                        else if(complete && entry.FullName=="latest.txt" && latest==null)
                        {
                            bundle.latestBytes=ReadEntry(entry,UpdateFeed.ManifestLimit,token);
                            latest=UpdateFeed.Verify(bundle.latestBytes,key);
                        }
                        else if(complete && entry.FullName=="share.txt" && bundle.Setup==null)
                        {
                            bundle.setupBytes=ReadEntry(entry,UpdateFeed.ManifestLimit,token);
                            var setupInfo=UpdateFeed.VerifySetup(bundle.setupBytes,key);
                            bundle.Setup=new ReleaseInfo(setupInfo,bundle.setupBytes,false,false,false);
                        }
                        else if(!guide && entry.Length<=65536 &&
                            (entry.FullName=="先读我.txt" || entry.FullName=="先读我 - 安装和升级.txt")) guide=true;
                        else if(setup==null && entry.Length<=32*1024*1024 &&
                            Regex.IsMatch(entry.FullName,@"\AACE-Mode-Switch-[0-9]{1,5}\.[0-9]{1,5}(?:\.[0-9]{1,5})?-x64\.exe\z")) setup=entry;
                        else throw new InvalidDataException(bad);
                    }
                    if(complete)
                    {
                        var info=bundle.Setup;
                        if(info==null || latest==null || setup==null ||
                            latest.Version!=info.Version || latest.Notes!=info.Notes ||
                            (setup.FullName!=info.FileName && (info.Version.Build!=0 ||
                                setup.FullName!="ACE-Mode-Switch-"+info.Version.ToString(2)+"-x64.exe")))
                            throw new InvalidDataException("离线包内的安装程序和发布信息不匹配。");
                        bundle.installer=ReadEntry(setup,info.Size,token);
                        using(var memory=new MemoryStream(bundle.installer,false)) UpdateFeed.VerifyPackage(memory,info);
                    }
                }
            }
            return bundle;
        }

        private static void Add(ZipArchive zip,string name,byte[] data)
        {
            using(var file=zip.CreateEntry(name,CompressionLevel.Fastest).Open())
                file.Write(data,0,data.Length);
        }

        // Never forward an imported ZIP verbatim. Its guide, ZIP metadata and arbitrary
        // trailing bytes have not been signed. Build a fresh archive from verified data.
        internal byte[] Repack(string key,string account,RuleBundle previous,
            Func<ReleaseInfo,byte[]> guide,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(Setup==null || previous!=null && previous.Setup==null)
                throw new InvalidDataException("仅完整分享包可以离线导出。");
            var latest=UpdateFeed.Verify(latestBytes,key);
            var setup=UpdateFeed.VerifySetup(setupBytes,key);
            if(latest.Version!=setup.Version || latest.Notes!=setup.Notes)
                throw new InvalidDataException("两份发布清单不匹配。");
            using(var source=new MemoryStream(installer,false)) UpdateFeed.VerifyPackage(source,setup);
            if(previous!=null && (setup.Version<previous.Setup.Version ||
                setup.Version==previous.Setup.Version && (setup.Sha256!=previous.Setup.Sha256 ||
                    setup.Notes!=previous.Setup.Notes || latest.Sha256!=UpdateFeed.Verify(previous.latestBytes,key).Sha256)))
                throw new InvalidDataException("已保留原有的已验证分享包。");
            using(var output=new MemoryStream())
            {
                using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true,Encoding.UTF8))
                {
                    Add(zip,setup.FileName,installer);
                    Add(zip,"latest.txt",latestBytes);
                    Add(zip,"share.txt",setupBytes);
                    for(int i=0;i<items.Length;i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var cache=new RuleCache(account,key,(RuleChannel)i);
                        var chosen=items[i];
                        foreach(var next in new[]{cache.Current,previous==null ? null : previous.items[i]})
                        {
                            if(next==null) continue;
                            if(next.Revision==chosen.Revision && next.Digest!=chosen.Digest)
                                throw new InvalidDataException(Labels[i]+"同版本内容不一致。");
                            if(next.Revision>chosen.Revision) chosen=next;
                        }
                        chosen=RuleDocument.VerifyChannel(chosen.Bytes,key,(RuleChannel)i);
                        cache.CheckVersion(chosen);
                        Add(zip,Names[i],chosen.Bytes);
                    }
                    Add(zip,"先读我.txt",guide(setup));
                }
                token.ThrowIfCancellationRequested();
                return output.ToArray();
            }
        }

        internal static bool Keep(string path,string key,string account,RuleBundle incoming,
            Func<ReleaseInfo,byte[]> guide,Action<string,bool> check,CancellationToken token)
        {
            // Only replace an authenticated prior archive in a protected location.
            string parent=Path.GetDirectoryName(path);
            check(parent,true);
            RuleBundle prior=null;
            if(File.Exists(path))
            {
                check(path,false);
                prior=Read(path,key,token);
                if(prior.Setup==null) throw new InvalidDataException("原离线缓存需要核对。");
            }
            byte[] data=incoming.Repack(key,account,prior,guide,token);
            string temp=Path.Combine(parent,"ace-share-"+Guid.NewGuid().ToString("N")+".zip");
            bool created=false;
            try
            {
                token.ThrowIfCancellationRequested();
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    file.Write(data,0,data.Length);
                    file.Flush(true);
                }
                check(parent,true);
                check(temp,false);
                if(Read(temp,key,token).Setup.Sha256!=incoming.Setup.Sha256)
                    throw new InvalidDataException("临时分享包校验失败。");
                token.ThrowIfCancellationRequested();
                if(prior==null) File.Move(temp,path);
                else
                {
                    check(path,false);
                    File.Replace(temp,path,null);
                }
                created=false;
                return true;
            }
            finally { if(created) File.Delete(temp); }
        }

        // Caller holds the same settings lock as a single rule update. Preflight every
        // channel before any writes, then report each independent cache commit.
        internal Result[] Import(string folder,string key,Func<RuleChannel,RuleDocument> current,
            Action<RuleChannel,RuleDocument> publish,CancellationToken token)
        {
            var caches=new RuleCache[items.Length];
            var results=new Result[items.Length];
            for(int i=0;i<items.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                var item=items[i];
                var active=current((RuleChannel)i);
                var cache=caches[i]=new RuleCache(folder,key,(RuleChannel)i);
                if(item.Revision<cache.Highest || (active!=null && item.Revision<active.Revision))
                {
                    results[i]=Result.Older;
                    continue;
                }
                if(active!=null && item.Revision==active.Revision && item.Digest!=active.Digest)
                    throw new InvalidDataException(Labels[i]+"与本机同版本内容不一致。");
                try { cache.CheckVersion(item); }
                catch(InvalidDataException error) { throw new InvalidDataException(Labels[i]+"　"+error.Message,error); }
                if(active!=null && active.Digest==item.Digest && cache.Current!=null &&
                    cache.Current.Digest==item.Digest) results[i]=Result.Identical;
            }
            token.ThrowIfCancellationRequested();
            for(int i=0;i<items.Length;i++)
            {
                if(results[i]==Result.Older) continue;
                try
                {
                    var saved=caches[i].Save(items[i].Bytes,CancellationToken.None);
                    publish((RuleChannel)i,saved);
                }
                catch(Exception) { results[i]=Result.Failed; }
            }
            return results;
        }
    }
}
