using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private CancellationTokenSource automaticRules;
        private readonly CancellationTokenSource[] checkingRules=new CancellationTokenSource[3];
        private string ruleStatus,launcherStatus,profileStatus;
        private bool ruleWarning,launcherWarning,profileWarning,refreshQueued,manualRules;
        private Action notifyRules;

        private void LoadRuleStatus()
        {
            try { ruleStatus=RuleClient.Initialize(); }
            catch (Exception) { ruleStatus="无法打开规则缓存，保留内置规则。"; }
            ruleWarning=ruleStatus!=null;
            launcherStatus=RuleClient.LauncherWarning;
            launcherWarning=launcherStatus!=null;
            profileStatus=RuleClient.ProfileWarning;
            profileWarning=profileStatus!=null;
        }

        private static string RuleError(Exception e)
        {
            if (e is InvalidDataException) return e.Message;
            if (e is TimeoutException || e is WebException)
                return "未能从更新站取回规则，保留当前版本。可稍后重试或导入签名文件。";
            return "无法读取、校验或保存规则，已保留当前版本。请核对文件和数据目录。";
        }

        private void RuleResult(RuleChannel channel,string message,bool warning)
        {
            if (channel==RuleChannel.Profiles) { profileStatus=message; profileWarning=warning; }
            else if (channel==RuleChannel.Launchers) { launcherStatus=message; launcherWarning=warning; }
            else { ruleStatus=message; ruleWarning=warning; }
            if (notifyRules!=null) notifyRules();
        }

        private async void RefreshAfterRules()
        {
            if (refreshQueued || closed) return;
            refreshQueued=true;
            try
            {
                // Don't discard an open confirmation or mix rule sets in one scan.
                while (!closed && (busy || applying || Window.OwnedWindows.Count>0))
                    await Task.Delay(350);
                if (!closed) await RefreshView();
            }
            finally { refreshQueued=false; }
        }

        private static Task<bool> FetchRuleSet(RuleChannel channel,string file,CancellationToken token,IProgress<int> retry)
        {
            return Task.Run(()=>channel==RuleChannel.Profiles ? RuleClient.UpdateProfiles(file,token,retry) :
                channel==RuleChannel.Launchers ? RuleClient.UpdateLaunchers(file,token,retry) : RuleClient.Update(file,token,retry));
        }

        private async Task CheckRuleChannel(RuleChannel channel,CancellationToken cancel)
        {
            int slot=(int)channel;
            using (var stop=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                checkingRules[slot]=stop;
                if (notifyRules!=null) notifyRules();
                try
                {
                    bool changed=await FetchRuleSet(channel,null,stop.Token,null);
                    if (!closed && !stop.IsCancellationRequested)
                    {
                        RuleResult(channel,(changed ? "已自动更新" : "已是最新") + "　·　" + DateTime.Now.ToString("MM-dd HH:mm"),false);
                        if (changed && channel==RuleChannel.Discovery) RefreshAfterRules();
                    }
                }
                catch (Exception e)
                {
                    if (!closed && !stop.IsCancellationRequested) RuleResult(channel,RuleError(e),true);
                }
                finally
                {
                    checkingRules[slot]=null;
                    if (notifyRules!=null) notifyRules();
                }
            }
        }

        private async void AutomaticRuleCheck()
        {
            if (automaticRules!=null || manualRules || closed || !InstallLocation.IsInstalled) return;
            using (var stop=new CancellationTokenSource())
            {
                automaticRules=stop;
                try
                {
                    await Task.WhenAll(CheckRuleChannel(RuleChannel.Discovery,stop.Token),
                        CheckRuleChannel(RuleChannel.Launchers,stop.Token),CheckRuleChannel(RuleChannel.Profiles,stop.Token));
                }
                finally
                {
                    automaticRules=null;
                    if (notifyRules!=null) notifyRules();
                }
            }
        }

        private void AddRulePanel(Window panel,StackPanel content)
        {
            foreach (RuleChannel channel in Enum.GetValues(typeof(RuleChannel))) AddRuleCard(panel,content,channel);
        }

        private Window OfflineReview(Window panel,ReleaseInfo release)
        {
            var body=new StackPanel();
            bool newer=release!=null && release.IsNewer(UpdateClient.Current);
            var upgrade=new CheckBox { Name="IncludeSoftware",IsChecked=false,
                Content=newer ? "同时升级到 v"+release.Version : "",Foreground=Ink,
                Visibility=newer ? Visibility.Visible : Visibility.Collapsed,
                VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,8,0,0) };
            Note(body,"将导入组件识别、启动器和专用启动器规则。本机已有的较新版本会保留。",false);
            if(release!=null) Note(body,"确认导入后会尝试保留一份已验证的完整包，供下次离线导出。",false);
            body.Children.Add(upgrade);
            if(newer)
            {
                Note(body,release.Notes,false);
                Note(body,"选择升级后先保存规则，再退出工具并打开安装向导。保存失败将停止升级。若取消或安装失败，已保存的规则仍会保留。",true);
            }
            else Note(body,release==null ? "旧版分享包仅支持导入规则。如需升级，请先从官方渠道核对安装包。" :
                "软件已是同版或更高版本。本次仅更新规则。",false);
            string heading=release==null ? "三套规则签名已验证" :
                "v"+release.Version+"　·　发布清单、安装包和三套规则已验证";
            var dialog=Sheet("导入离线包",heading,body,"仅导入规则",delegate(Button ok) {
                ok.Name="ConfirmOffline";
                upgrade.Checked+=delegate { ok.Content="升级并导入"; };
                upgrade.Unchecked+=delegate { ok.Content="仅导入规则"; };
            });
            dialog.Owner=panel;
            dialog.Tag=upgrade;
            return dialog;
        }

        private Button ShareImport(Window panel,Func<bool> packageBusy,Action<bool> cacheNotice)
        {
            var button=Command("导入离线包",delegate {});
            button.Name="ImportShare";
            button.ToolTip="核对 ZIP 内的三套规则。完整离线包提供新版时，可选择同时升级软件。";
            bool installed=InstallLocation.IsInstalled,ended=false;
            CancellationTokenSource job=null;
            Action show=delegate { button.IsEnabled=installed && !manualRules && !packageBusy(); };
            show();
            notifyRules+=show;
            panel.Closed+=delegate {
                ended=true;
                notifyRules-=show;
                if(job!=null) job.Cancel();
            };
            button.Click+=async delegate {
                if(ended || closed || !button.IsEnabled || applying || busy || packageBusy()) return;
                var picker=new OpenFileDialog { Title="选择完整离线包或旧版规则分享包",
                    Filter="离线分享包 (*.zip)|*.zip",CheckFileExists=true,CheckPathExists=true };
                if(picker.ShowDialog(panel)!=true || ended || closed || manualRules) return;
                var path=picker.FileName;
                if(automaticRules!=null) automaticRules.Cancel();
                manualRules=true;
                job=new CancellationTokenSource();
                var token=job.Token;
                button.Content="正在校验…";
                if(notifyRules!=null) notifyRules();
                try
                {
                    var bundle=await Task.Run(()=>RuleBundle.Read(path,FeedKey.Xml,token));
                    if(ended || closed || busy || applying || token.IsCancellationRequested) return;
                    var review=OfflineReview(panel,bundle.Setup);
                    if(review.ShowDialog()!=true || ended || closed || token.IsCancellationRequested) return;
                    bool upgrade=((CheckBox)review.Tag).IsChecked==true;
                    button.Content="正在导入…";
                    var results=await Task.Run(()=>RuleClient.ImportShare(bundle,token));
                    if(closed) return;
                    for(int i=0;i<results.Length;i++)
                    {
                        var result=results[i];
                        string note=result==RuleBundle.Result.Imported ? "已从离线包导入" :
                            result==RuleBundle.Result.Older ? "已跳过，离线包版本较旧" :
                            result==RuleBundle.Result.Identical ? "已核对，与离线包一致" :
                            "未能保存，请检查数据目录并重试";
                        RuleResult((RuleChannel)i,note,result==RuleBundle.Result.Failed);
                    }
                    if(results[(int)RuleChannel.Discovery]==RuleBundle.Result.Imported) RefreshAfterRules();
                    if(bundle.Setup!=null && Array.IndexOf(results,RuleBundle.Result.Failed)<0 && !ended &&
                        !token.IsCancellationRequested)
                    {
                        bool saved=await Task.Run(()=>RememberPackage(bundle,token));
                        if(!ended && !closed && !upgrade) cacheNotice(saved);
                    }
                    if(!upgrade || ended || closed || busy || applying || token.IsCancellationRequested) return;
                    if(Array.IndexOf(results,RuleBundle.Result.Failed)>=0)
                    {
                        MessageBox.Show(panel,"部分规则未能保存，未启动升级。请核对下方结果并重试。","离线升级",
                            MessageBoxButton.OK,MessageBoxImage.Warning);
                        return;
                    }
                    try { RuleClient.StartOfflineUpgrade(bundle); }
                    catch(Exception)
                    {
                        MessageBox.Show(panel,"规则已核对，未能启动安装向导。请检查更新目录、可用空间及安装包后重试。已保存的规则仍会保留。","离线升级",
                            MessageBoxButton.OK,MessageBoxImage.Warning);
                        return;
                    }
                    panel.Close();
                    Window.Close();
                }
                catch(Exception error)
                {
                    if(!ended && !closed && !token.IsCancellationRequested)
                        MessageBox.Show(panel,"未导入规则。"+(error is InvalidDataException ?
                            error.Message : "请核对分享包和数据目录后重试。"),"导入离线包",
                            MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                finally
                {
                    job.Dispose();
                    job=null;
                    manualRules=false;
                    if(!ended) button.Content="导入离线包";
                    if(notifyRules!=null) notifyRules();
                }
            };
            return button;
        }

        private void AddRuleCard(Window panel,StackPanel content,RuleChannel channel)
        {
            int slot=(int)channel;
            bool profile=channel==RuleChannel.Profiles,launcher=channel==RuleChannel.Launchers;
            string caption=profile ? "专用启动器适配" : launcher ? "启动器适配" : "组件识别规则";
            string filename=profile ? "profiles.txt" : launcher ? "launchers.txt" : "rules.txt";
            var body=new StackPanel();
            var heading = new DockPanel();
            var actions = new WrapPanel();
            var sync=Command("更新规则",delegate {});
            sync.Name=profile ? "SyncProfiles" : launcher ? "SyncLaunchers" : "SyncRules";
            sync.ToolTip="只更新"+caption+"，无需重新安装软件";
            System.Windows.Automation.AutomationProperties.SetName(sync,"更新"+caption);
            var import=Command("导入文件",delegate {});
            import.Name=profile ? "ImportProfiles" : launcher ? "ImportLaunchers" : "ImportRules";
            import.ToolTip="选择已下载的 "+filename+"，导入前会验证签名和版本";
            System.Windows.Automation.AutomationProperties.SetName(import,"导入"+caption);
            import.Margin=new Thickness(8,0,0,0);
            actions.Children.Add(sync);
            actions.Children.Add(import);
            var title=Line(caption,Ink,true);
            title.ToolTip=profile ? "鸣潮、卡拉彼丘与异环国际版的启动器签名、配套文件和退出菜单。" : launcher ? "补充游戏启动器识别和托盘退出菜单。仍需你确认退出。" : "只补充疑似组件提示，不修改启动设置。";
            title.VerticalAlignment=VerticalAlignment.Center;
            var info=new StackPanel();
            var revision=Line("",Accent);
            revision.FontSize=12;
            revision.Margin=new Thickness(0,4,0,0);
            info.Children.Add(title);
            info.Children.Add(revision);
            if (panel.Width>=488)
            {
                DockPanel.SetDock(actions,Dock.Right);
                actions.VerticalAlignment=VerticalAlignment.Center;
                heading.Children.Add(actions);
            }
            heading.Children.Add(info);
            body.Children.Add(heading);
            if(panel.Width<488)
            {
                actions.Margin=new Thickness(0,6,0,0);
                body.Children.Add(actions);
            }
            var detail=Line("",Muted);
            detail.Margin=new Thickness(0,4,0,0);
            body.Children.Add(detail);
            var card=new Border {Child=body,BorderBrush=Divider,BorderThickness=new Thickness(0,1,0,0),
                Padding=new Thickness(0,12,0,0),Margin=new Thickness(0,12,0,0)};
            content.Children.Insert(4+slot,card);
            bool local=InstallLocation.IsInstalled;
            CancellationTokenSource operation=null;
            bool ended=false;
            Action show=delegate {
                if (ended) return;
                revision.Text=profile ? RuleClient.ProfileState : launcher ? RuleClient.LauncherState : RuleClient.State;
                import.IsEnabled=local && !manualRules;
                sync.IsEnabled=import.IsEnabled && checkingRules[slot]==null;
                if (operation!=null) return;
                bool warning=profile ? profileWarning : launcher ? launcherWarning : ruleWarning;
                var note=profile ? profileStatus : launcher ? launcherStatus : ruleStatus;
                detail.Foreground=warning ? Alert : Muted;
                detail.Text=!local ? (slot==0 ? "请用已安装的主程序保存规则。" : "") :
                    checkingRules[slot]!=null ? "正在自动检查规则…" : note;
                detail.Visibility=String.IsNullOrEmpty(detail.Text) || (local && !warning &&
                    detail.Text.StartsWith("已是最新",StringComparison.Ordinal)) ? Visibility.Collapsed : Visibility.Visible;
            };
            show();
            notifyRules+=show;
            panel.Closed+=delegate {
                ended=true;
                notifyRules-=show;
                if (operation!=null) operation.Cancel();
            };
            Func<string,Task> run=async delegate(string file) {
                if (ended || operation!=null || manualRules || !local || (file==null && checkingRules[slot]!=null)) return;
                if (file!=null && checkingRules[slot]!=null) checkingRules[slot].Cancel();
                using (var job=new CancellationTokenSource())
                {
                    operation=job;
                    manualRules=true;
                    if (notifyRules!=null) notifyRules();
                    detail.Visibility=Visibility.Visible;
                    detail.Foreground=Muted;
                    detail.Text=file==null ? "正在下载并验证规则，关闭窗口可取消…" : "正在校验规则文件…";
                    var retry=new Progress<int>(n=>{
                        if (!ended && operation==job)
                            detail.Text="网络暂时不可用，正在重试 " + n + "/" + UpdateClient.RetryLimit + "…";
                    });
                    try
                    {
                        bool changed=await FetchRuleSet(channel,file,job.Token,retry);
                        if (!closed)
                        {
                            RuleResult(channel,(changed ? (file==null ? "已更新" : "已导入") +
                                (channel!=RuleChannel.Discovery ? "，下次协助退出时生效" : "，关闭窗口后重新扫描") :
                                "已核对，当前为最新版") + "　·　" + DateTime.Now.ToString("HH:mm"),false);
                            if (changed && channel==RuleChannel.Discovery) RefreshAfterRules();
                        }
                    }
                    catch (Exception error)
                    {
                        if (!closed && !ended && !job.IsCancellationRequested) RuleResult(channel,RuleError(error),true);
                    }
                    finally { operation=null; manualRules=false; if (notifyRules!=null) notifyRules(); }
                }
            };
            sync.Click+=async delegate { if (sync.IsEnabled) await run(null); };
            import.Click+=async delegate {
                if (!import.IsEnabled) return;
                var picker = new OpenFileDialog { Title="导入"+caption+" · "+filename,Filter=caption+" ("+filename+")|"+filename+"|规则清单 (*.txt)|*.txt",
                    Multiselect=false,CheckFileExists=true,CheckPathExists=true };
                if (picker.ShowDialog(panel)==true && !ended) await run(picker.FileName);
            };
        }
    }
}
