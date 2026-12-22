using System;
using System.IO;
using System.Threading;

namespace LocalAceSwitch
{
    // The login helper never fetches rules. Signed discovery records and
    // tray adapters have separate revisions, destinations and consumers.
    internal static class RuleClient
    {
        private static RuleDocument discovery, adapters, profiles;
        private static string Folder(string root) { return Path.Combine(root,UserData.Sid); }
        internal static string State
        {
            get
            {
                var rules=DiscoveryRules.Active;
                return rules.Revision==0 ? "内置规则" :
                    "R"+rules.Revision+"　·　"+rules.Count+" 条补充规则　·　签名已验证";
            }
        }

        internal static string LauncherState
        {
            get
            {
                var rules=LauncherRules.Active;
                return rules.Revision==0 ? "内置适配" :
                    "L"+rules.Revision+"　·　"+rules.Count+" 条适配规则　·　签名已验证";
            }
        }
        internal static string LauncherWarning { get; private set; }
        internal static string ProfileState
        {
            get
            {
                var rules=LauncherProfiles.Active;
                if (rules.Revision==0) return rules.Count==0 ? "专用适配已暂停" : "内置专用适配";
                return "P"+rules.Revision+"　·　"+rules.Count+" 条专用适配　·　签名已验证";
            }
        }
        internal static string ProfileWarning { get; private set; }

        internal static RuleDocument Current(RuleChannel channel)
        {
            switch (channel)
            {
                case RuleChannel.Discovery: return discovery;
                case RuleChannel.Launchers: return adapters;
                case RuleChannel.Profiles: return profiles;
                default: throw new ArgumentOutOfRangeException("channel");
            }
        }

        private static void Activate(RuleDocument doc)
        {
            if (doc.Profiles!=null)
            {
                // Rechecking the same bytes must not invalidate an open review.
                if (profiles==null || profiles.Digest!=doc.Digest ||
                    LauncherProfiles.Active.Revision!=doc.Revision)
                {
                    profiles=doc;
                    LauncherProfiles.Publish(doc.Profiles);
                }
            }
            else if (doc.Launchers!=null)
            {
                adapters=doc;
                LauncherRules.Publish(doc.Launchers);
            }
            else
            {
                discovery=doc;
                DiscoveryRules.Publish(doc.Rules);
            }
        }

        internal static string Initialize()
        {
            if (!InstallLocation.IsInstalled) { ProfileWarning=LauncherWarning=null; return null; }
            lock (AccountData.ProfileGate)
            {
                LauncherWarning=Load(RuleChannel.Launchers);
                ProfileWarning=Load(RuleChannel.Profiles);
                return Load(RuleChannel.Discovery);
            }
        }

        private static string Load(RuleChannel channel)
        {
            try
            {
                var active=Current(channel);
                string root=InstallLocation.DataFolder;
                var cache=new RuleCache(Folder(root),FeedKey.Xml,channel);
                if (cache.Current==null && cache.Highest==0)
                {
                    // Only authenticated bytes and the matching channel's revision floor migrate.
                    var previous=InstallLocation.PreviousDataFolder;
                    if (!String.IsNullOrEmpty(previous) &&
                        !String.Equals(root,previous,StringComparison.OrdinalIgnoreCase) &&
                        Directory.Exists(Folder(previous)))
                        cache.CopyPrior(new RuleCache(Folder(previous),FeedKey.Xml,channel));
                }
                if (active!=null && active.Revision>cache.Highest) cache.Save(active.Bytes,CancellationToken.None);
                var doc=cache.Current;
                if (channel==RuleChannel.Profiles && doc==null && cache.Highest>0)
                {
                    // An older built-in identity might itself have been revoked.
                    LauncherProfiles.Publish(LauncherProfiles.Disabled);
                    return "最新专用适配缓存未通过验证，已暂停。请更新或导入原签名文件。";
                }
                if (channel==RuleChannel.Launchers && doc==null && cache.Highest>0)
                {
                    if (active==null || active.Revision<cache.Highest) LauncherRules.Publish(LauncherRules.BuiltIn);
                    return "最新启动器规则缓存未通过验证。请重新更新规则。";
                }
                if (doc!=null && active!=null && doc.Revision==active.Revision && doc.Digest!=active.Digest)
                    throw new InvalidDataException("同一规则版本内容不一致。");
                if (doc!=null && (active==null || doc.Revision>active.Revision ||
                    (channel!=RuleChannel.Discovery && doc.Revision==active.Revision))) Activate(doc);
                return cache.Highest>(doc==null?0:doc.Revision) ?
                    "最新缓存未通过验证，已回退。可重新更新规则。" : null;
            }
            catch (Exception)
            {
                if (channel==RuleChannel.Discovery) return "无法读取规则缓存，已保留可用的识别规则。";
                if (channel==RuleChannel.Profiles)
                {
                    LauncherProfiles.Publish(LauncherProfiles.Disabled);
                    return "无法核对专用适配缓存，已暂停。请检查数据目录。";
                }
                LauncherRules.Publish(LauncherRules.BuiltIn);
                return "无法读取启动器规则缓存，使用内置适配。";
            }
        }

        internal static RuleBundle.Result[] ImportShare(RuleBundle bundle,CancellationToken token)
        {
            if (!InstallLocation.IsInstalled) throw new InvalidOperationException("请从已安装的主程序导入。");
            RuleBundle.Result[] results=null;
            Engine.WithLock(delegate {
                lock(AccountData.ProfileGate)
                {
                    results=bundle.Import(Folder(InstallLocation.DataFolder),FeedKey.Xml,Current,Publish,token);
                }
            });
            return results;
        }

        // Called only after explicit consent and successful rule cache updates.
        // Validate the protected update folder before staging. Re-read and hold
        // the actual file until Windows opens it. No ZIP paths reach Process.Start.
        internal static void StartOfflineUpgrade(RuleBundle bundle)
        {
            if(!InstallLocation.IsInstalled) throw new InvalidOperationException("请打开已安装的主程序。");
            var bytes=bundle.InstallerFor(UpdateClient.Current);
            string root=InstallLocation.DataFolder;
            BackupCatalog.AtRoot(root);
            RegistrationArchive.CheckProtected(root,true);
            string cache=Path.Combine(root,"Updates");
            Directory.CreateDirectory(cache);
            RegistrationArchive.CheckProtected(cache,true);
            string path=UpdateClient.Stage(root,bundle.Setup,bytes);
            RegistrationArchive.CheckProtected(path,false);
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                UpdateFeed.VerifyPackage(file,bundle.Setup);
                using(var installer=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                    FileName=path, WorkingDirectory=Environment.SystemDirectory, UseShellExecute=false
                }))
                    if(installer==null) throw new IOException("无法启动离线安装程序。");
            }
        }

        private static void Publish(RuleChannel channel,RuleDocument saved)
        {
            Activate(saved);
            if (channel==RuleChannel.Launchers) LauncherWarning=null;
            if (channel==RuleChannel.Profiles) ProfileWarning=null;
        }

        internal static bool Update(string localFile,CancellationToken token,IProgress<int> retry)
        {
            return UpdateChannel(localFile,token,retry,RuleChannel.Discovery);
        }
        internal static bool UpdateLaunchers(string localFile,CancellationToken token,IProgress<int> retry)
        {
            return UpdateChannel(localFile,token,retry,RuleChannel.Launchers);
        }
        internal static bool UpdateProfiles(string localFile,CancellationToken token,IProgress<int> retry)
        {
            return UpdateChannel(localFile,token,retry,RuleChannel.Profiles);
        }
        private static bool UpdateChannel(string localFile,CancellationToken token,IProgress<int> retry,RuleChannel channel)
        {
            if (!InstallLocation.IsInstalled) throw new InvalidOperationException("请从已安装的主程序更新规则。");
            token.ThrowIfCancellationRequested();
            byte[] bytes=localFile!=null ? RuleDocument.ReadSmall(localFile) :
                channel==RuleChannel.Profiles ? UpdateClient.FetchProfiles(RuleDocument.Limit,token,retry) :
                channel==RuleChannel.Launchers ? UpdateClient.FetchLaunchers(RuleDocument.Limit,token,retry) :
                    UpdateClient.FetchRules(RuleDocument.Limit,token,retry);
            var checkedDoc=RuleDocument.VerifyChannel(bytes,FeedKey.Xml,channel);
            token.ThrowIfCancellationRequested();
            bool changed=false;
            // Do not hold the settings mutex during a network or file transfer.
            Engine.WithLock(delegate {
                lock (AccountData.ProfileGate)
                {
                    token.ThrowIfCancellationRequested();
                    var active=Current(channel);
                    if (active!=null && (checkedDoc.Revision<active.Revision ||
                        (checkedDoc.Revision==active.Revision && checkedDoc.Digest!=active.Digest)))
                        throw new InvalidDataException("规则版本过旧或同版本内容不一致，保留当前规则。");
                    var cache=new RuleCache(Folder(InstallLocation.DataFolder),FeedKey.Xml,channel);
                    var saved=cache.Save(checkedDoc.Bytes,token);
                    changed=active==null || active.Digest!=saved.Digest ||
                        (channel==RuleChannel.Launchers && LauncherRules.Active.Revision!=saved.Revision) ||
                        (channel==RuleChannel.Profiles && LauncherProfiles.Active.Revision!=saved.Revision);
                    Publish(channel,saved);
                }
            });
            return changed;
        }
    }
}
