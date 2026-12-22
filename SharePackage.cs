using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;

namespace LocalAceSwitch
{
    // The archive is built exclusively from authenticated public downloads.
    // The installed data folder and the user's backup files are never enumerated.
    internal static class SharePackage
    {
        internal static byte[] Download(CancellationToken token,IProgress<int> retry,
            Func<RuleChannel,RuleDocument> active,bool mirror=false,
            Func<ReleaseInfo,Func<byte[]>,CancellationToken,byte[]> cache=null)
        {
            // The explicit mirror probe must exercise GitHub only, with no cache or primary fallback.
            if(mirror)
                return Build(name=>UpdateClient.ReadDocument(name,
                    name=="latest.txt" || name=="share.txt" ? UpdateFeed.ManifestLimit : RuleDocument.Limit,
                    token,retry,true),info=>UpdateClient.DownloadWithRetry(info,token,null,retry,true),active,token);
            var release=UpdateClient.CheckWithRetry(token,retry);
            byte[] share=UpdateClient.MatchingSetup(release,(backup,cancel)=>
                UpdateClient.ReadDocument("share.txt",UpdateFeed.ManifestLimit,cancel,retry,false,backup),
                FeedKey.Xml,token,retry);
            return Build(name=>name=="latest.txt" ? release.SignedManifest : name=="share.txt" ? share :
                UpdateClient.ReadDocument(name,RuleDocument.Limit,token,retry),info=>{
                    var selected=new ReleaseInfo(info,share,release.PreferMirror,release.BothVerified,release.SyncPending);
                    Func<byte[]> get=()=>UpdateClient.DownloadWithRetry(selected,token,null,retry);
                    return cache==null ? get() : cache(selected,get,token);
                },active,token);
        }

        internal static byte[] Build(Func<string,byte[]> read,Func<ReleaseInfo,byte[]> download,
            Func<RuleChannel,RuleDocument> active,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] latest=read("latest.txt"), share=read("share.txt");
            var current=UpdateFeed.Verify(latest,FeedKey.Xml);
            var setup=UpdateFeed.VerifySetup(share,FeedKey.Xml);
            if(setup.Version!=current.Version || setup.Notes!=current.Notes ||
                setup.Version<new Version(UpdateClient.Current.ToString(3)))
                throw new InvalidDataException("分享包版本不匹配。");
            var exe=download(setup);
            using(var input=new MemoryStream(exe,false)) UpdateFeed.VerifyPackage(input,setup);
            using(var output=new MemoryStream())
            {
                using(var zip=new ZipArchive(output,ZipArchiveMode.Create,true,Encoding.UTF8))
                {
                    Add(zip,setup.FileName,exe);
                    Add(zip,"latest.txt",latest);
                    Add(zip,"share.txt",share);
                    foreach(RuleChannel channel in Enum.GetValues(typeof(RuleChannel)))
                    {
                        token.ThrowIfCancellationRequested();
                        string name=channel==RuleChannel.Profiles ? "profiles.txt" :
                            channel==RuleChannel.Launchers ? "launchers.txt" : "rules.txt";
                        var raw=read(name);
                        var rule=RuleDocument.VerifyChannel(raw,FeedKey.Xml,channel);
                        var previous=active==null ? null : active(channel);
                        if(previous!=null && (rule.Revision<previous.Revision ||
                            rule.Revision==previous.Revision && rule.Digest!=previous.Digest))
                            throw new InvalidDataException("下载的规则早于已验证版本或存在冲突。");
                        Add(zip,name,raw);
                    }
                    Add(zip,"先读我.txt",Guide(setup));
                }
                token.ThrowIfCancellationRequested();
                return output.ToArray();
            }
        }

        internal static byte[] Guide(ReleaseInfo setup)
        {
            string guide="ACE 模式切换 "+setup.Version+"   Windows x64\r\n\r\n"+
                "已装 4.30 或更高版本时，打开「检查更新」→「导入离线包」，选择本 ZIP。验证通过后可只导入规则，或在有新版时升级软件并导入规则。\r\n"+
                "首次安装或从 4.29 及更早版本升级，请完整解压，核对来源和 SHA-256 后运行 "+
                setup.FileName+"。\r\n请核对 Windows 的管理员授权提示。更新清单签名与 Windows 发布者证书分别验证。\r\n"+
                "安装完成后，打开「检查更新」。离线时可分别导入组件识别规则 rules.txt、启动器适配 launchers.txt 和专用启动器适配 profiles.txt。\r\n"+
                "不要导入其他电脑的个人设置或备份。启用拉伸前请核对本机监视器，禁用监视器后重启可能黑屏。\r\n\r\n"+
                "SHA-256  "+setup.Sha256+"\r\n"+new Uri(UpdateClient.Address,".")+"\r\n";
            return Encoding.UTF8.GetBytes("\uFEFF"+guide);
        }

        private static void Add(ZipArchive zip,string name,byte[] bytes)
        {
            using(var file=zip.CreateEntry(name,CompressionLevel.Fastest).Open())
                file.Write(bytes,0,bytes.Length);
        }

        internal static void Save(string path,byte[] bytes,CancellationToken token)
        {
            if(!String.Equals(Path.GetExtension(path),".zip",StringComparison.OrdinalIgnoreCase))
                throw new IOException("请使用 ZIP 扩展名。");
            string temp=Path.Combine(Path.GetDirectoryName(path),Guid.NewGuid().ToString("N")+".tmp");
            bool created=false;
            try
            {
                token.ThrowIfCancellationRequested();
                using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    file.Write(bytes,0,bytes.Length);
                    file.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(temp,path);
                created=false;
            }
            finally { if(created) File.Delete(temp); }
        }
    }
}
