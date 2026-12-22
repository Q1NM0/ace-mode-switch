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
        private byte[] installer;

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
            var bundle=new RuleBundle();
            using(var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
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
                            latest=UpdateFeed.Verify(ReadEntry(entry,UpdateFeed.ManifestLimit,token),key);
                        else if(complete && entry.FullName=="share.txt" && bundle.Setup==null)
                            bundle.Setup=UpdateFeed.VerifySetup(ReadEntry(entry,UpdateFeed.ManifestLimit,token),key);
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
