using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private const string PreferencePath = @"Software\LocalAceSwitch\Updates";
        private CancellationTokenSource launchCheck;
        private ReleaseInfo available;
        private DateTime? lastCheck;
        private bool launchCheckRegistered;
        private static bool CheckOnLaunch()
        {
            try
            {
                if (InstallLocation.IsInstalled) return UserData.Current.CheckOnLaunch ?? true;
                using (var key = Registry.CurrentUser.OpenSubKey(PreferencePath))
                    return key == null || !Object.Equals(key.GetValue("OnLaunch"),0);
            }
            catch (Exception) { return false; }
        }

        private void RefreshTrayCaption()
        {
            if (tray == null) return;
            string version = available == null ? "" : "新版 v" + available.Version;
            if (trayUpdates != null)
                trayUpdates.Text = available == null ? "检查更新…" : "发现" + version + "…";
            string caption = "ACE 模式切换 · " + TrayStatus;
            if (available != null) caption += " · " + version;
            tray.Text = caption.Length > 63 ? caption.Substring(0,63) : caption;
        }

        private void ShowUpdateIndicator(ReleaseInfo info)
        {
            lastCheck = DateTime.Now;
            available = info.IsNewer(UpdateClient.Current) ? info : null;
            var button = Get<Button>("Updates");
            button.Content = available == null ? "检查更新" : "发现新版";
            button.ToolTip = available == null ? "检查更新并查看版本说明" : "可更新至 v" + info.Version;
            if (available != null) button.Foreground = Accent;
            else button.ClearValue(Control.ForegroundProperty);
            RefreshTrayCaption();
        }

        internal void EnableUpdateCheck()
        {
            if (launchCheckRegistered || closed) return;
            launchCheckRegistered = true;
            Window.Closed += delegate
            {
                if (launchCheck != null) launchCheck.Cancel();
                if (automaticRules != null) automaticRules.Cancel();
            };
            // Restoring the same window from the taskbar or tray is not a new launch.
            RoutedEventHandler firstLoad = null;
            firstLoad = delegate {
                Window.Loaded -= firstLoad;
                if (CheckOnLaunch()) AutoCheck();
            };
            Window.Loaded += firstLoad;
        }

        private async void AutoCheck()
        {
            if (closed || launchCheck != null) return;
            AutomaticRuleCheck();
            using (var check = new CancellationTokenSource())
            {
                launchCheck = check;
                try
                {
                    var info = await Task.Run(() => UpdateClient.Check(check.Token));
                    if (closed || check.IsCancellationRequested) return;
                    ShowUpdateIndicator(info);
                    if (available != null && tray != null && !Window.IsVisible)
                    {
                        tray.ShowBalloonTip(5000,"ACE 模式切换 · 发现新版 v" + info.Version,
                            "右键托盘图标即可查看更新说明并选择下载。",System.Windows.Forms.ToolTipIcon.Info);
                    }
                }
                catch (Exception error)
                {
                    if (!closed && !check.IsCancellationRequested)
                        Get<Button>("Updates").ToolTip = FailureText(error);
                }
                finally { launchCheck = null; }
            }
        }

        private void ShowUpdates()
        {
            if (busy || applying || closed) return;
            if (launchCheck != null) launchCheck.Cancel();
            var panel = UpdatePanel();
            EventHandler ready = null;
            ready = delegate
            {
                panel.ContentRendered -= ready;
                var check = (Button)panel.Tag;
                if (panel.IsVisible && available == null && (check.Content as string) == "检查更新")
                    check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            panel.ContentRendered += ready;
            panel.ShowDialog();
        }

        private static string FailureText(Exception error)
        {
            if(error is ReleaseSyncException) return "发布文件还在同步。请稍后重新检查，当前版本仍可使用。";
            if(error is UnauthorizedAccessException) return "无法访问更新缓存，请检查数据目录的权限。";
            var web = error as WebException;
            if (web != null && (web.Status == WebExceptionStatus.TrustFailure ||
                web.Status == WebExceptionStatus.SecureChannelFailure))
                return "无法验证更新站的安全连接，已停止更新。请检查系统时间和网络。";
            if (web != null || error is TimeoutException || error.InnerException is System.Net.Sockets.SocketException)
                return "下载连接中断或网络不可用。请检查网络后重试，也可导入离线包。";
            if (error is InvalidDataException || error is FormatException ||
                error is System.Security.Cryptography.CryptographicException || error is ArgumentException)
                return "更新清单、安装包或缓存未通过校验。已停止更新，请核对下载来源和数据目录。";
            return "未能完成更新。请重试，或从下载页手动下载安装包。";
        }

        private static byte[] GetPackage(ReleaseInfo release,Func<byte[]> download,CancellationToken token)
        {
            if(!InstallLocation.IsInstalled) return download();
            var root=InstallLocation.DataFolder;
            BackupCatalog.AtRoot(root);
            return UpdateClient.DownloadOrReuse(root,release,RegistrationArchive.CheckProtected,download,token);
        }

        private static string CacheRoot()
        {
            if(!InstallLocation.IsInstalled) throw new InvalidOperationException("请从已安装的主程序管理缓存。");
            var root=InstallLocation.DataFolder;
            BackupCatalog.AtRoot(root);
            RegistrationArchive.CheckProtected(root,true);
            return root;
        }

        private static string CacheAccount(string root)
        {
            var account=Path.Combine(root,UserData.Sid);
            RegistrationArchive.CheckProtected(account,true);
            return account;
        }

        private static bool RememberPackage(RuleBundle incoming,CancellationToken token)
        {
            if(incoming==null || incoming.Setup==null) return false;
            try
            {
                lock(AccountData.ProfileGate)
                {
                    token.ThrowIfCancellationRequested();
                    var root=CacheRoot();
                    var account=CacheAccount(root);
                    string folder=Path.Combine(root,"Updates");
                    Directory.CreateDirectory(folder);
                    return RuleBundle.Keep(Path.Combine(folder,PackageInventory.BundleName),FeedKey.Xml,account,
                        incoming,SharePackage.Guide,RegistrationArchive.CheckProtected,token);
                }
            }
            catch(OperationCanceledException) { throw; }
            catch(Exception) { return false; } // The user's completed export/import remains usable.
        }

        private static byte[] OfflineBytes(Version expected,CancellationToken token,out Version version)
        {
            lock(AccountData.ProfileGate)
            {
                token.ThrowIfCancellationRequested();
                string root=CacheRoot();
                string folder=Path.Combine(root,"Updates");
                string path=Path.Combine(folder,PackageInventory.BundleName);
                version=null;
                if(!Directory.Exists(folder)) return null;
                RegistrationArchive.CheckProtected(folder,true);
                if(!File.Exists(path)) return null;
                RegistrationArchive.CheckProtected(path,false);
                var bundle=RuleBundle.Read(path,FeedKey.Xml,token);
                if(bundle.Setup==null || expected!=null && bundle.Setup.Version!=expected)
                    throw new InvalidDataException("离线缓存已变化，请重新核对。");
                version=bundle.Setup.Version;
                return bundle.Repack(FeedKey.Xml,CacheAccount(root),null,SharePackage.Guide,token);
            }
        }

        private static string CacheSize(long bytes)
        {
            if(bytes<1024) return bytes+" B";
            return bytes<1048576 ? (bytes/1024.0).ToString("0.#")+" KB" :
                (bytes/1048576.0).ToString("0.##")+" MB";
        }

        private Window CacheSheet(Window owner)
        {
            var body=new StackPanel();
            var state=Line("正在核对本机分享包…",Ink,true);
            var detail=Line("",Muted);
            detail.Margin=new Thickness(0,5,0,10);
            var save=Command("导出已验证包",delegate {});
            save.Name="ExportVerifiedCache";
            save.HorizontalAlignment=HorizontalAlignment.Left;
            var space=Line("正在统计缓存…",Muted);
            space.Margin=new Thickness(0,20,0,9);
            var clean=Command("清理旧安装包",delegate {});
            clean.Name="CleanOlderPackages";
            clean.HorizontalAlignment=HorizontalAlignment.Left;
            body.Children.Add(state);
            body.Children.Add(detail);
            body.Children.Add(save);
            body.Children.Add(space);
            body.Children.Add(clean);
            Note(body,"仅清理旧版且签名清单与文件一致的安装包。保留当前和更高版本、离线分享包、未完成下载、设置及备份。",false);
            var result=Line("",Muted);
            result.Margin=new Thickness(0,9,0,0);
            body.Children.Add(result);
            var sheet=Sheet("离线缓存","仅读取本机文件，无需联网。缓存版本可能早于线上版本。",body,null);
            sheet.Owner=owner;
            save.IsEnabled=clean.IsEnabled=false;
            PackageInventory inventory=null;
            Version version=null;
            var stop=new CancellationTokenSource();
            var token=stop.Token;
            bool ended=false;
            sheet.Closed+=delegate { ended=true;stop.Cancel();stop.Dispose(); };
            Func<Task> refresh=async delegate {
                save.IsEnabled=clean.IsEnabled=false;
                try
                {
                    inventory=await Task.Run(()=>PackageInventory.Scan(CacheRoot(),UpdateClient.Current,FeedKey.Xml,
                        RegistrationArchive.CheckProtected));
                    if(ended) return;
                    space.Text="更新缓存　"+CacheSize(inventory.Bytes)+"　·　可清理 "+inventory.Count+
                        " 个旧安装包，"+CacheSize(inventory.Reclaim)+(inventory.Limited?"（仅统计可核对项）":"");
                    clean.IsEnabled=inventory.Count>0;
                }
                catch(Exception) { space.Text="无法核对缓存目录，请检查数据位置和权限。"; }
                if(ended) return;
                try
                {
                    version=await Task.Run(delegate {
                        Version found;
                        OfflineBytes(null,token,out found);
                        return found;
                    });
                    if(ended) return;
                    state.Text=version==null ? "还没有完整分享包" : "v"+version+"　·　离线分享包已验证";
                    detail.Text=version==null ? "先联网导出一次分享包，或导入一个完整 ZIP。" :
                        "导出时重新核对安装程序、两份发布清单和三套规则，优先使用已验证的较新规则。";
                    save.IsEnabled=version!=null;
                }
                catch(Exception)
                {
                    state.Text="暂时无法导出";
                    detail.Text="缓存或规则未通过核对，请检查数据目录并重新获取完整包。";
                }
            };
            sheet.Loaded+=async delegate { await refresh(); };
            save.Click+=async delegate {
                if(ended || version==null) return;
                var picker=new SaveFileDialog { Filter="离线分享包 (*.zip)|*.zip",DefaultExt=".zip",
                    FileName="ACE-Mode-Switch-"+version+"-x64-Setup.zip",Title="离线导出 v"+version,
                    AddExtension=true,OverwritePrompt=false,CheckPathExists=true };
                if(picker.ShowDialog(sheet)!=true || ended) return;
                var path=picker.FileName;
                if(File.Exists(path)) { result.Text="同名文件已存在，请换一个文件名。";return; }
                save.IsEnabled=clean.IsEnabled=false;
                try
                {
                    await Task.Run(delegate {
                        Version found;
                        var data=OfflineBytes(version,token,out found);
                        if(data==null) throw new FileNotFoundException();
                        SharePackage.Save(path,data,token);
                    });
                    result.Text="已离线导出 v"+version+"，可直接发给朋友。";
                }
                catch(Exception) { result.Text="未导出。请检查缓存、保存位置和可用空间后重试。"; }
                if(!ended) await refresh();
            };
            clean.Click+=async delegate {
                if(ended || inventory==null || inventory.Count==0 || MessageBox.Show(sheet,
                    "清理 "+inventory.Count+" 个已验证的旧版安装包？最多可释放 "+CacheSize(inventory.Reclaim)+"。",
                    "清理旧安装包",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                save.IsEnabled=clean.IsEnabled=false;
                try
                {
                    int removed=await Task.Run(()=>inventory.Clean(CacheRoot(),UpdateClient.Current,FeedKey.Xml,
                        RegistrationArchive.CheckProtected));
                    result.Text="已清理 "+removed+" 个旧版安装包。"+(removed<inventory.Count?"有文件变化或被占用，已跳过。":"");
                }
                catch(Exception) { result.Text="未完成清理，请检查数据位置和权限。"; }
                if(!ended) await refresh();
            };
            return sheet;
        }

        private Window UpdatePanel()
        {
            var content = new StackPanel();
            var status = Line("软件更新",Ink,true);
            var summary = Line("检查时只读取版本信息，发现新版后可自行选择下载。",Muted);
            summary.Margin = new Thickness(0,4,0,0);
            var bar = new ProgressBar { Height = 5, Foreground = Accent, Background = Divider,
                Margin = new Thickness(0,10,0,0), Visibility = Visibility.Collapsed };
            content.Children.Add(status);
            content.Children.Add(summary);
            content.Children.Add(bar);
            var checkRow = new DockPanel { Margin = new Thickness(0,12,0,0) };
            var recheck = Command("重新检查",delegate {});
            recheck.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(recheck,Dock.Right);
            var checkedAt = Line("尚未检查",Muted);
            Action updateTime = delegate {
                if(lastCheck.HasValue)
                {
                    checkedAt.Text="已检查　"+lastCheck.Value.ToString("HH:mm");
                    checkedAt.ToolTip="上次成功检查　"+lastCheck.Value.ToString("MM-dd HH:mm:ss");
                }
            };
            checkedAt.VerticalAlignment = VerticalAlignment.Center;
            updateTime();
            checkRow.Children.Add(recheck);
            checkRow.Children.Add(checkedAt);
            content.Children.Add(checkRow);
            var options = new CheckBox { Content = "仅在打开软件时自动检查软件和规则更新", IsChecked = CheckOnLaunch(),
                Foreground = Ink, Margin = new Thickness(0,18,0,0), VerticalContentAlignment = VerticalAlignment.Center };
            content.Children.Add(options);
            Note(content,"下次打开时生效。通过签名校验的规则会自动启用，安装新版软件仍需确认。不会上传本机配置或游戏清单。",false);
            var source = Line("同时核对更新站和 GitHub。支持断点续传，已下载的安装包会重新校验后复用。",Muted);
            source.Margin = new Thickness(0,10,0,0);
            var local=Command("离线缓存",delegate {});
            local.Name="ManagePackageCache";
            local.IsEnabled=InstallLocation.IsInstalled;
            local.ToolTip="无需联网，导出上次验证的完整分享包或清理旧安装包。";
            local.Margin=new Thickness(8,0,0,0);
            content.Children.Add(source);
            var panel = Sheet("检查更新","当前版本　v" + UpdateClient.Current.ToString(3) + "　·　Windows x64",content,null);
            AddRulePanel(panel,content);
            var export=Command("导出分享包",delegate {});
            export.Name="ExportShare";
            export.ToolTip="下载最新版 EXE、两份发布清单、三份规则和安装说明，不含本机配置。";
            var packageRow=new WrapPanel();
            export.Margin=new Thickness(0,0,8,0);
            packageRow.Children.Add(export);
            bool writingPackage=false;
            local.Click+=delegate {
                if(!writingPackage && !manualRules && !closed && !busy && !applying) CacheSheet(panel).ShowDialog();
            };
            var exportInfo=Line("",Muted);
            var import=ShareImport(panel,()=>writingPackage,delegate(bool retained){
                exportInfo.Foreground=retained ? Accent : Muted;
                exportInfo.Visibility=Visibility.Visible;
                exportInfo.Text=retained ? "已保留完整包，可在「离线缓存」中导出。" : "离线缓存未更新，已保留原有内容。";
            });
            packageRow.Children.Add(import);
            packageRow.Children.Add(local);
            if(panel.Width>=488)
            {
                DockPanel.SetDock(packageRow,Dock.Right);
                packageRow.Margin=new Thickness(8,0,0,0);
                checkRow.Children.Insert(0,packageRow);
            }
            else
            {
                packageRow.Margin=new Thickness(0,8,0,0);
                content.Children.Insert(4,packageRow);
            }
            checkedAt.TextWrapping=TextWrapping.Wrap;
            exportInfo.Visibility=Visibility.Collapsed;
            exportInfo.Margin=new Thickness(0,5,0,0);
            content.Children.Insert(panel.Width>=488 ? 4 : 5,exportInfo);
            var buttons = (StackPanel)((DockPanel)panel.Content).Children[1];
            var share = Command("复制下载页",delegate {},false);
            share.ToolTip = "复制固定网址，方便发给朋友";
            share.Margin = new Thickness(0,0,10,0);
            share.Click += delegate {
                try {
                    Clipboard.SetText(new Uri(UpdateClient.Address,".").AbsoluteUri);
                    share.Content = "已复制网址";
                }
                catch (Exception) { share.Content = "复制失败"; }
            };
            var action = Command("检查更新",delegate {},true);
            action.Margin = new Thickness(10,0,0,0);
            buttons.Children.Add(action);
            panel.Tag = action;
            var close = (Button)buttons.Children[0];
            buttons.Children.Insert(0,share);
            var stop = new CancellationTokenSource();
            bool done = false, running = false;
            ReleaseInfo release = null;
            byte[] verified = null;
            Action enableCache=delegate { local.IsEnabled=InstallLocation.IsInstalled && !manualRules && !writingPackage; };
            notifyRules+=enableCache;
            panel.Closed += delegate { notifyRules-=enableCache; done = true; verified = null; stop.Cancel(); if (!running) stop.Dispose(); };
            options.Click += delegate
            {
                try
                {
                    if (InstallLocation.IsInstalled) UserData.Current.CheckOnLaunch = options.IsChecked == true;
                    else
                        using (var key = Registry.CurrentUser.CreateSubKey(PreferencePath))
                            key.SetValue("OnLaunch",options.IsChecked == true ? 1 : 0,RegistryValueKind.DWord);
                    if (options.IsChecked != true && automaticRules!=null) automaticRules.Cancel();
                }
                catch (Exception)
                {
                    options.IsChecked = CheckOnLaunch();
                    MessageBox.Show(panel,"当前账户无法保存此选项。","检查更新",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            };
            Action<ReleaseInfo> display = delegate(ReleaseInfo info)
            {
                release = available;
                updateTime();
                source.Text = (info.SyncPending ? "两处版本正在同步，已选用验签通过的较新版本。" :
                    info.BothVerified ? "更新站与 GitHub 版本一致。" :
                    info.PreferMirror ? "本次通过 GitHub 核对版本。" : "本次通过更新站核对版本。") +
                    "支持续传和复用已验证的安装包。";
                status.Foreground = Accent;
                status.Text = release != null ? "发现新版 v" + info.Version :
                    (info.Version.ToString(3) == UpdateClient.Current.ToString(3) ? "已是最新版本" : "当前版本高于站点版本");
                summary.Text = "v" + info.Version + "　·　" + (info.Size / 1024.0).ToString("0.#") +
                    " KB　·　版本签名已验证\n" + info.Notes;
                action.Content = release != null ? "下载更新" : "重新检查";
                recheck.Visibility = release == null ? Visibility.Collapsed : Visibility.Visible;
            };
            if (available != null) display(available);
            export.Click+=async delegate
            {
                if(running || done || closed || busy || applying || manualRules) return;
                var picker=new SaveFileDialog { Filter="离线分享包 (*.zip)|*.zip",DefaultExt=".zip",
                    FileName="ACE-Mode-Switch-Setup.zip", Title="保存最新版分享包",AddExtension=true,
                    OverwritePrompt=false, CheckPathExists=true };
                if(picker.ShowDialog(panel)!=true || done || closed) return;
                string path=picker.FileName;
                exportInfo.Visibility=Visibility.Visible;
                if(File.Exists(path))
                {
                    exportInfo.Text="已有同名文件，请选择其他文件名。";
                    exportInfo.Foreground=Alert;
                    return;
                }
                running=writingPackage=true;
                enableCache();
                action.IsEnabled=recheck.IsEnabled=export.IsEnabled=import.IsEnabled=false;
                close.Content="取消";
                exportInfo.Foreground=Muted;
                exportInfo.Text="正在下载并核对最新版安装包及三份规则…";
                var token=stop.Token;
                try
                {
                    bool retained=await Task.Run(delegate {
                        var bytes=SharePackage.Download(token,null,RuleClient.Current,false,GetPackage);
                        SharePackage.Save(path,bytes,token);
                        try { return RememberPackage(RuleBundle.Read(new MemoryStream(bytes,false),FeedKey.Xml,token),token); }
                        catch(Exception) { return false; }
                    });
                    if(done || closed) return;
                    exportInfo.Foreground=Accent;
                    exportInfo.Text="已导出 "+Path.GetFileName(path)+(retained ? "，下次可从「离线缓存」导出。" : "。离线缓存未更新。");
                }
                catch(Exception error)
                {
                    if(done || closed) return;
                    exportInfo.Foreground=Alert;
                    exportInfo.Text="未导出。可从「离线缓存」导出已验证包。"+(error is UnauthorizedAccessException ||
                        error is IOException && !(error is InvalidDataException) && !(error is System.Net.WebException)
                        ? "请检查保存位置和可用空间，换一个文件名重试。" : FailureText(error));
                }
                finally
                {
                    running=writingPackage=false;
                    if(notifyRules!=null) notifyRules();
                    if(done) stop.Dispose();
                    else
                    {
                        action.IsEnabled=recheck.IsEnabled=export.IsEnabled=true;
                        close.Content="关闭";
                    }
                }
            };
            recheck.Click += delegate
            {
                if (running || done || closed || busy || applying || manualRules) return;
                verified = null;
                release = null;
                recheck.Visibility = Visibility.Collapsed;
                action.Content = "检查更新";
                action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            action.Click += async delegate
            {
                if (running || done || closed || busy || applying || manualRules) return;
                running = true;
                writingPackage=release!=null;
                enableCache();
                if(writingPackage) import.IsEnabled=false;
                export.IsEnabled=false;
                action.IsEnabled = false;
                recheck.IsEnabled = false;
                close.Content = "取消";
                bar.Visibility = Visibility.Visible;
                bar.IsIndeterminate = release == null;
                bar.Value = 0;
                status.Foreground = Ink;
                var token = stop.Token;
                var retry = new Progress<int>(number => {
                    if (done || closed || !running || verified != null) return;
                    if(number==UpdateClient.SyncRetry)
                    {
                        status.Text="版本正在同步，稍后自动复查…";
                        return;
                    }
                    status.Text = (release == null ? "正在重新检查" : "正在重新下载 v" + release.Version) +
                        (release==null ? "　·　正在重试连接…" :
                        (number==1)!=release.PreferMirror ? "　·　尝试 GitHub 下载…" : "　·　尝试更新站下载…");
                });
                try
                {
                    if (release == null)
                    {
                        status.Text = "正在检查更新…";
                        summary.Text = "正在核对更新站和 GitHub 的签名版本。关闭窗口可取消。";
                        var info = await Task.Run(() => UpdateClient.CheckWithRetry(token,retry));
                        if (!done && !closed)
                        {
                            ShowUpdateIndicator(info);
                            display(info);
                        }
                    }
                    else
                    {
                        if (verified == null)
                        {
                            status.Text = "正在核对缓存并获取 v" + release.Version + "…";
                            var progress = new Progress<int>(percent => {
                                if (!done && running && verified == null)
                                {
                                    bar.Value = percent;
                                    status.Text = "正在下载 v" + release.Version + "　" + percent + "%";
                                }
                            });
                            var result = await Task.Run(() => GetPackage(release,
                                ()=>UpdateClient.DownloadWithRetry(release,token,progress,retry),token));
                            if (done || closed || token.IsCancellationRequested) return;
                            verified = result;
                        }
                        if (done || closed || token.IsCancellationRequested) return;
                        status.Text = "安装包校验通过";
                        bar.Visibility = Visibility.Collapsed;
                        string prompt = "已验证更新签名和安装包 SHA-256。\n\n将关闭本工具，打开 v" +
                            release.Version + " 安装向导。升级保留设置，可分别选择程序和数据位置。\n\n现在继续吗？";
                        if (MessageBox.Show(panel,prompt,"安装更新",MessageBoxButton.YesNo,
                            MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes)
                        {
                            status.Text = "安装包已验证，暂未安装";
                            summary.Text = InstallLocation.IsInstalled ?
                                "已保存至本机更新缓存。再次下载 v"+release.Version+" 时会核对并复用此安装包。" :
                                "保持此窗口打开即可继续安装 v"+release.Version+"。";
                            action.Content = "继续安装…";
                            return;
                        }
                        if (done || closed || busy || applying || token.IsCancellationRequested) return;
                        UpdateClient.StartInstallation(release,verified,RegistrationArchive.CheckProtected);
                        panel.Close();
                        Window.Close();
                    }
                }
                catch (Exception error)
                {
                    if (done || closed) return;
                    status.Text = release == null ? "未能检查更新" : "未能完成更新";
                    status.Foreground = Alert;
                    summary.Text = FailureText(error);
                    action.Content = "重新检查";
                    verified = null;
                    recheck.Visibility = Visibility.Collapsed;
                    release = null;
                }
                finally
                {
                    running = writingPackage = false;
                    if(notifyRules!=null) notifyRules();
                    if (done) stop.Dispose();
                    else
                    {
                        close.Content = "关闭";
                        bar.Visibility = Visibility.Collapsed;
                        action.IsEnabled = true;
                        export.IsEnabled = true;
                        recheck.IsEnabled = true;
                    }
                }
            };
            return panel;
        }
    }
}
