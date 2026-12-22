using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace LocalAceSwitch
{
    internal static class RuleProbe
    {
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 2) throw new ArgumentException("Expected an operation and a file.");
                if(args[0]=="--verify-share" || args[0]=="--mirror-share" || args[0]=="--online-share")
                {
                    string root=Path.GetFullPath(args[1]);
                    bool mirror=args[0]=="--mirror-share";
                    bool offline=args[0]=="--verify-share";
                    var token=CancellationToken.None;
                    var bundle=offline ? SharePackage.Build(key=>File.ReadAllBytes(Path.Combine(root,key)),
                        info=>File.ReadAllBytes(Path.Combine(root,info.FileName)),null,token) :
                        SharePackage.Download(token,null,null,mirror);
                    if(mirror)
                    {
                        var info=UpdateFeed.Verify(UpdateClient.ReadDocument("latest.txt",4096,token,null,true),FeedKey.Xml);
                        var msi=UpdateClient.DownloadWithRetry(info,token,null,null,true);
                        if(!File.ReadAllBytes(Path.Combine(root,info.FileName)).SequenceEqual(msi))
                            throw new InvalidDataException("Mirror MSI mismatch");
                    }
                    using(var stream=new MemoryStream(bundle))
                    using(var zip=new System.IO.Compression.ZipArchive(stream,System.IO.Compression.ZipArchiveMode.Read))
                    {
                        var expected=UpdateFeed.VerifySetup(File.ReadAllBytes(Path.Combine(root,"share.txt")),FeedKey.Xml);
                        if(zip.Entries.Count!=7 || zip.GetEntry("先读我.txt")==null) throw new InvalidDataException("Share contents");
                        foreach(string entry in new[]{expected.FileName,"latest.txt","share.txt","rules.txt","launchers.txt","profiles.txt"})
                        using(var input=zip.GetEntry(entry).Open())
                        using(var file=new MemoryStream())
                        {
                            input.CopyTo(file);
                            if(!file.ToArray().SequenceEqual(File.ReadAllBytes(Path.Combine(root,entry))))
                                throw new InvalidDataException("Different "+entry);
                        }
                    }
                    if(offline)
                    {
                        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".zip");
                        SharePackage.Save(path,bundle,token);
                        try
                        {
                            bool denied=false;
                            try { SharePackage.Save(path,new byte[0],token); } catch(IOException) { denied=true; }
                            if(!denied || !File.ReadAllBytes(path).SequenceEqual(bundle)) throw new InvalidDataException("Unsafe overwrite");
                        }
                        finally { File.Delete(path); }
                        foreach(string bad in new[]{"latest.txt","share.txt","rules.txt","profiles.txt","launchers.txt",".exe"})
                        {
                            Func<string,byte[]> altered=delegate(string key) {
                                var data=File.ReadAllBytes(Path.Combine(root,key));
                                if(key==bad || bad==".exe" && key.EndsWith(".exe")) data[0]^=1;
                                return data;
                            };
                            try { SharePackage.Build(altered,x=>altered(x.FileName),null,token); }
                            catch(InvalidDataException) { continue; }
                            throw new Exception("Exported changed "+bad);
                        }
                        Console.WriteLine("PASS share file creation, no overwrite, rejection of altered manifests, installer and rules");
                    }
                    Console.WriteLine("PASS "+args[0]+" exact EXE, two original manifests, 3 signed rules and instructions only");
                    return 0;
                }
                RuleChannel channel;
                switch (args[0])
                {
                    case "--online": case "--verify": channel=RuleChannel.Discovery; break;
                    case "--online-launchers": case "--verify-launchers": case "--validate-launchers":
                        channel=RuleChannel.Launchers; break;
                    case "--online-profiles": case "--verify-profiles": case "--validate-profiles":
                        channel=RuleChannel.Profiles; break;
                    default: throw new ArgumentException("Use --verify or --online, optionally with -launchers or -profiles. Unsigned sources: --validate-launchers or --validate-profiles.");
                }
                var bytes = RuleDocument.ReadSmall(Path.GetFullPath(args[1]));
                if (args[0].StartsWith("--validate-",StringComparison.Ordinal))
                {
                    string text=RuleDocument.LauncherText(bytes);
                    if (text.EndsWith("\n",StringComparison.Ordinal)) text=text.Substring(0,text.Length-1);
                    if (text.IndexOf('\r')>=0) throw new InvalidDataException("Invalid source line endings.");
                    var entries=text.Split('\n');
                    int count=channel==RuleChannel.Profiles ? LauncherProfiles.Parse(1,entries).Count :
                        LauncherRules.Parse(1,entries).Count;
                    Console.WriteLine("VALID UNSIGNED {0} source entries={1} (syntax only, not activated)",channel,count);
                    return 0;
                }
                if (args[0].StartsWith("--online",StringComparison.Ordinal))
                {
                    var remote = channel==RuleChannel.Profiles ? UpdateClient.FetchProfiles(RuleDocument.Limit,CancellationToken.None,null) :
                        channel==RuleChannel.Launchers ? UpdateClient.FetchLaunchers(RuleDocument.Limit,CancellationToken.None,null) :
                        UpdateClient.FetchRules(RuleDocument.Limit,CancellationToken.None,null);
                    if (!remote.SequenceEqual(bytes)) throw new InvalidDataException("Live rules differ from the signed file.");
                    bytes=remote;
                }
                var doc = RuleDocument.VerifyChannel(bytes,FeedKey.Xml,channel);
                string name=channel==RuleChannel.Profiles ? "profiles P" : channel==RuleChannel.Launchers ? "launchers L" : "rules R";
                Console.WriteLine("PASS {0}{1} entries={2} SHA256={3}",name,doc.Revision,doc.Count,doc.Digest);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }
    }
}
