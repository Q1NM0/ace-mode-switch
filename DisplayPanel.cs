using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private async Task ShowStretch()
        {
            if(busy) return;
            SetBusy(true);
            try
            {
                if(RefreshDisplayRecord())
                {
                    RecoverySheet(savedDisplay,displayProblem).ShowDialog();
                    RefreshDisplayRecord();
                    return;
                }
                var path=await Task.Run(()=>DesktopGame.Valorant());
                if(!closed) StretchWindow(path).ShowDialog();
                if(retainedExit && !closed) Window.Close();
            }
            catch(Exception e) { if(!closed) SetMessage(e.Message,true); }
            finally { if(!closed) SetBusy(false); }
        }

        private bool KeepDisplay(Window owner,string device,bool trial,bool game,bool persist=false,bool scheme=false)
        {
            var rows=new StackPanel();
            rows.Children.Add(Line(device,Ink,true));
            var countdown=Line("15 秒内未确认将自动恢复。",Alert);
            rows.Children.Add(countdown);
            var dialog=Sheet("画面仍然可见吗？",scheme ? "已临时禁用所选监视器。确认后退出工具，重启前请先恢复显示设置。" : persist ? "将保留当前拉伸和监视器禁用状态。重启后若画面异常，可能需要进入安全模式恢复。":trial ? "当前分辨率仅供临时试用，需保留窗口。":
                "已临时禁用监视器。确认后工具会退出。用完或重启前，请重新打开工具恢复。",rows,
                persist?"保留并应用 ACE 模式":trial?"保留并继续":game?"确认并启动游戏":"确认并退出");
            dialog.Owner=owner;
            dialog.Topmost=true;
            var elapsed=Stopwatch.StartNew();
            var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(200) };
            timer.Tick+=delegate {
                int left=15-(int)elapsed.Elapsed.TotalSeconds;
                if(left<=0) dialog.Close();
                else countdown.Text=left+" 秒内未确认将自动恢复。";
            };
            timer.Start();
            try { return dialog.ShowDialog()==true && elapsed.Elapsed.TotalSeconds<15; }
            finally { timer.Stop(); }
        }

        private static bool ValorantRunning()
        {
            return ClientInfo.InSession("VALORANT-Win64-Shipping","VALORANT");
        }

        private Window StretchWindow(string path)
        {
            return StretchSheet(path,null);
        }

        private Window StretchSheet(string path,LoginStretchSession signIn)
        {
            bool login=signIn!=null;
            var expiry=new DispatcherTimer { Interval=TimeSpan.FromSeconds(85) };
            var rows=new StackPanel();
            Button exit=null;
            var dialog=Sheet(login?"自启拉伸":"游戏拉伸",login?
                "将为「"+signIn.Game.Name+"」开启拉伸并临时禁用所选监视器。确认画面后启动游戏。":
                "默认 1568 × 1080。按监视器记住分辨率，匹配缩放后暂时禁用设备。",rows,null,null,b=>exit=b);
            dialog.ShowInTaskbar=true;
            dialog.ResizeMode=ResizeMode.CanMinimize;
            var session=new DisplayLaunch(MonitorDevice.Set);
            var picker=new ComboBox { MinHeight=34,Padding=new Thickness(8,5,8,5),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(picker,"选择监视器");
            var header=new DockPanel();
            var refreshList=Command("刷新",delegate {});
            refreshList.Margin=new Thickness(9,0,0,0);
            DockPanel.SetDock(refreshList,Dock.Right);
            header.Children.Add(refreshList);
            var single=Line("",Ink,true);
            single.VerticalAlignment=VerticalAlignment.Center;
            var names=new Grid();
            names.Children.Add(picker);
            names.Children.Add(single);
            header.Children.Add(names);
            rows.Children.Add(header);
            var sizes=new ResolutionPicker();
            StyleDisplayPickers(picker,sizes.Box);
            rows.Children.Add(sizes.Box);
            ScreenMode mode=null;
            NvidiaScale scale=null;
            string preflight=null;
            var summary=Line("",Accent,true);
            var scaling=Line("",Ink);
            scaling.Name="StretchPreflight";
            var approval=new CheckBox { Content="已手动设置全屏缩放",Foreground=Ink,Margin=new Thickness(0,7,0,0) };
            var details=new StackPanel { Margin=new Thickness(12,8,12,9) };
            details.Children.Add(summary);
            details.Children.Add(scaling);
            details.Children.Add(approval);
            var card=new Border { Child=details,Margin=new Thickness(0,9,0,0),CornerRadius=new CornerRadius(8),
                BorderThickness=new Thickness(1),BorderBrush=Divider };
            rows.Children.Add(card);
            var reminder=Line("NVIDIA 用户首次使用时，请核对「覆盖由游戏和程序设置的缩放模式」已勾选。",Muted);
            reminder.Margin=new Thickness(0,9,0,10);
            rows.Children.Add(reminder);
            var info=Line("",Muted);
            info.Margin=new Thickness(0,9,0,13);
            rows.Children.Add(info);
            var buttons=new WrapPanel();
            var launch=Command("拉伸并打开无畏契约",delegate {},true);
            var manual=Command(login?"拉伸并启动游戏":path==null?"一键开启拉伸":"仅开启拉伸",delegate {},path==null);
            var restoreButton=Command("恢复监视器",delegate {},true);
            launch.Margin=new Thickness(0,0,9,0);
            foreach(var b in new[]{launch,manual,restoreButton}) buttons.Children.Add(b);
            rows.Children.Add(buttons);
            NameScope.SetNameScope(dialog,new NameScope());
            dialog.RegisterName("StretchResolution",sizes.Box);
            dialog.RegisterName("StretchPreflight",scaling);
            dialog.RegisterName("StretchStart",launch);
            dialog.RegisterName("StretchManual",manual);
            dialog.RegisterName("StretchClose",exit);
            var note=Line("",Muted);
            note.Margin=new Thickness(0,13,0,0);
            rows.Children.Add(note);
            bool working=false, selecting=false, finished=false;
            bool ready=state!=null && state.Saved==Mode.Ace && state.Driver=="运行中" && !state.Waiting;
            Func<MonitorItem> selectedDevice=()=> picker.SelectedItem==null ? null : (MonitorItem)((ComboBoxItem)picker.SelectedItem).Tag;
            Action render=delegate {
                var device=selectedDevice();
                bool only=picker.Items.Count==1 && device!=null;
                picker.Visibility=only ? Visibility.Collapsed : Visibility.Visible;
                single.Visibility=only ? Visibility.Visible : Visibility.Collapsed;
                single.Text=only ? device.Name : "";
                bool active=session.Active;
                bool canKeep=session.Confirmed && mode!=null && !mode.IsTrial;
                exit.Content=canKeep?"退出并保留拉伸":active?"恢复并关闭":"关闭";
                exit.IsEnabled=!working;
                bool disabled=active || (device!=null && device.Problem==22);
                bool automatic=scale!=null && scale.Supported;
                bool canBegin=!finished && !working && !active && device!=null && device.Problem==0 && mode!=null &&
                    (automatic || approval.IsChecked==true);
                approval.Visibility=automatic || disabled ? Visibility.Collapsed : Visibility.Visible;
                approval.IsEnabled=!working;
                card.Visibility=mode!=null && !disabled ? Visibility.Visible : Visibility.Collapsed;
                reminder.Visibility=disabled ? Visibility.Collapsed : Visibility.Visible;
                if(mode!=null)
                {
                    summary.Visibility=login || mode.IsTrial || disabled ? Visibility.Visible : Visibility.Collapsed;
                    summary.Text=mode.Description+(mode.IsTrial ? "  ·  临时新增" : "");
                    scaling.Text=preflight+(automatic?"":"\n请先在显卡设置中选择全屏幕和显示器缩放。");
                    scaling.Foreground=automatic && mode.TargetMode.Hz>=mode.OriginalMode.Hz ? Ink : Alert;
                }
                refreshList.IsEnabled=!finished && !active && !working;
                picker.IsEnabled=!login && refreshList.IsEnabled;
                sizes.Box.IsEnabled=picker.IsEnabled;
                launch.Visibility=path!=null && !disabled ? Visibility.Visible : Visibility.Collapsed;
                launch.IsEnabled=canBegin && ready;
                manual.Visibility=disabled || finished ? Visibility.Collapsed : Visibility.Visible;
                manual.IsEnabled=canBegin;
                restoreButton.Visibility=disabled && (!login || active) ? Visibility.Visible : Visibility.Collapsed;
                restoreButton.IsEnabled=!working;
                restoreButton.Content=active ? (session.MonitorPending ? "恢复原显示设置" : "重试恢复显示设置") : "恢复监视器";
                note.Text=active && !session.MonitorPending ? "重试会重新核对原屏幕和显示设置，不会再次禁用监视器。" :
                    active ? (canKeep ? "确认后自动退出并保留拉伸。用完重新打开，在首页恢复。":
                    mode!=null && mode.IsTrial ? "临时试用的分辨率需要保持窗口开启。退出前请先恢复。":"请先恢复显示设置。") :
                    finished ? "请关闭窗口。可从游戏启动器手动启动。":
                    disabled ? (login?"所选监视器已经禁用，本次不会更改设备。":"该设备已禁用。仅在你点击恢复时重新启用。"):
                    "屏幕可能闪烁。15 秒内未确认画面将自动恢复。"+
                    (mode!=null && mode.IsTrial?"\n临时试用模式只在窗口开启时有效。":"")+
                    (path!=null && !ready ? "\n启动国服前，请先切到 ACE 模式并按提示重启。":"");
            };
            Action<string,bool> report=(message,error)=>{
                info.Text=message;
                info.Foreground=error ? Alert : Muted;
                info.Visibility=String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            };
            Action reload=delegate {
                var previous=selectedDevice();
                sizes.Reset();
                selecting=true;
                mode=null;
                scale=null;
                approval.IsChecked=false;
                picker.Items.Clear();
                try
                {
                    var items=MonitorDevice.List();
                    foreach(var item in items)
                    {
                        string suffix=items.Length>1 ? "  ·  "+item.Id.Substring(Math.Max(0,item.Id.Length-8)) : "";
                        var entry=new ComboBoxItem { Tag=item,Content=item.Name+suffix,ToolTip=item.Id };
                        picker.Items.Add(entry);
                        if(login ? String.Equals(signIn.Device,item.Id,StringComparison.OrdinalIgnoreCase) :
                            previous!=null && String.Equals(previous.Id,item.Id,StringComparison.OrdinalIgnoreCase))
                            picker.SelectedItem=entry;
                    }
                    if(!login && previous==null && items.Length==1) picker.SelectedIndex=0;
                    report(login ? "未找到指定监视器，已暂停本次自启。连接后请刷新。" :
                        items.Length==0 ? "没有找到已连接的监视器。":"请选择要操作的监视器。",login);
                }
                catch(Exception e) { report(e.Message,true); }
                finally { selecting=false; }
                render();
            };
            Action describe=delegate {
                var d=selectedDevice();
                mode=null;
                scale=null;
                approval.IsChecked=false;
                if(d!=null && d.Problem==0)
                {
                    try
                    {
                        mode=sizes.Resolve(d.Id,!login);
                        scale=NvidiaScale.ForDisplay(mode.DeviceName);
                        preflight=mode.Preflight(false,scale);
                        report("",false);
                    }
                    catch(Exception e) { mode=null; scale=null; report(e.Message,true); }
                }
                else sizes.Reset();
                if(d!=null && d.Problem!=0) report(d.Problem==22 ? "监视器已禁用" :
                    "设备异常，请在设备管理器中核对。",d.Problem!=22);
                render();
            };
            sizes.Changed=describe;
            Func<Exception,string> failedRestore=error=>{
                if(mode==null) return error.Message;
                var current=new DisplayRecord {Monitor=mode.MonitorId,Link=mode.Link,Original=mode.OriginalMode,
                    Scale=scale!=null && scale.NeedsRestore ? scale.Original : 0};
                return DisplayChecks(current)+"\n\n"+error.Message;
            };
            approval.Checked+=delegate { render(); };
            approval.Unchecked+=delegate { render(); };
            picker.SelectionChanged+=delegate { if(!selecting) describe(); };
            refreshList.Click+=delegate { reload(); describe(); };

            Func<bool,bool,Task> change=async (restore,game)=>{
                if(working || (!restore && finished)) return;
                var device=selectedDevice();
                if(device==null) return;
                bool dismiss=false;
                working=true;
                if(login) { expiry.Stop(); finished=true; }
                render();
                try
                {
                    if(restore)
                    {
                        report("正在恢复显示设置…",false);
                        bool restoringSession=session.Active;
                        if(restoringSession) await Task.Run(()=>session.Restore());
                        else await Task.Run(()=>MonitorDevice.Set(device.Id,true));
                        reload();
                        describe();
                        if(mode!=null) report(!restoringSession ? "监视器已启用。" : session.ReEnabled ?
                            "监视器已重新启用，原显示设置已恢复。" : "原显示设置已恢复。",false);
                        dismiss=login;
                        return;
                    }
                    if(!login && !await PrepareDisplayChange(dialog)) return;
                    if(login)
                    {
                        if(!String.Equals(device.Id,signIn.Device,StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("目标监视器已变化。");
                        await Task.Run(()=>signIn.Verify());
                    }
                    else if(game)
                    {
                        if(!ready || ValorantRunning()) throw new InvalidOperationException("请先关闭游戏，确认 ACE 模式已就绪。");
                        await Task.Run(()=>DesktopGame.Check(path));
                    }
                    var display=mode;
                    var scalingPlan=scale;
                    if(DisplayRecord.Read()!=null)
                        throw new InvalidOperationException("已保留上次拉伸，请回到首页恢复。");
                    if(display==null || scalingPlan==null || (!scalingPlan.Supported && approval.IsChecked!=true))
                        throw new InvalidOperationException("请核对分辨率及缩放设置。");
                    if(InstallLocation.IsInstalled && UserData.Current.Resolution(device.Id)!=sizes.Previous)
                        throw new InvalidOperationException("拉伸分辨率选择已变化，请刷新后重试。");
                    bool manualScale=approval.IsChecked==true;
                    report("正在应用 "+display.Description+"…",false);
                    await Task.Run(delegate {
                        if(!login) RequireIdleForScheme();
                        display.Preflight(false,scalingPlan);
                        scalingPlan.VerifyBeforeApply(manualScale);
                        session.Begin(device.Id,delegate {
                            display.Apply();
                            display.VerifyApplied();
                            scalingPlan.Apply();
                            display.VerifyApplied();
                        },delegate {
                            display.Restore();
                            if(scalingPlan.NeedsRestore)
                            {
                                display.VerifyTarget();
                                scalingPlan.Restore();
                                scalingPlan.VerifyRestored();
                            }
                        });
                    });
                    bool keep=KeepDisplay(dialog,display.Description,display.IsTrial,game);
                    Action open=game ? new Action(()=>DesktopGame.Open(path)) : null;
                    if(login && game && keep) report("请在 60 秒内完成游戏启动器授权。超时将尝试恢复画面，启动器仍可能打开。",false);
                    bool accepted=login ? await Task.Run(()=>session.Accept(keep,signIn.Open)) : session.Accept(keep,open);
                    if(accepted)
                    {
                        report(display.Description+(game ? "  ·  已请求启动游戏":"  ·  拉伸已开启"),false);
                        dismiss=!display.IsTrial;
                    }
                    else { dismiss=login; reload(); describe(); if(mode!=null) report("已取消，原显示设置已恢复。",false); }
                }
                catch(Exception e)
                {
                    if(!restore && session.Active && !session.Confirmed)
                    {
                        try { session.Restore(); }
                        catch(Exception retry) { report(failedRestore(retry)+" 请重试恢复。",true); return; }
                    }
                    if(!session.Active) { reload(); describe(); }
                    report(session.Active ? failedRestore(e) : e.Message,true);
                }
                finally
                {
                    if(login) LoginBridge.Cancel(signIn.Open);
                    working=false;
                    render();
                    if(dismiss) dialog.Close();
                }
            };
            launch.Click+=async delegate { await change(false,true); };
            manual.Click+=async delegate { await change(false,login); };
            restoreButton.Click+=async delegate { await change(true,false); };
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args) {
                if(working) { args.Cancel=true; return; }
                if(!session.Active) return;
                if(session.Confirmed)
                {
                    if(mode!=null && !mode.IsTrial)
                    {
                        try
                        {
                            var record=new DisplayRecord {
                                Monitor=mode.MonitorId, Link=mode.Link,
                                Original=mode.OriginalMode, Target=mode.TargetMode,
                                Enable=session.MonitorPending,
                                Scale=scale!=null && scale.NeedsRestore?scale.Original:0
                            };
                            if(!login && InstallLocation.IsInstalled && sizes.Previous!=mode.TargetMode.Resolution)
                            {
                                UserData.Current.RememberResolution(mode.MonitorId,mode.TargetMode.Resolution);
                                sizes.Previous=mode.TargetMode.Resolution;
                            }
                            session.Retain(record.Save);
                            retainedExit=true;
                        }
                        catch(Exception ex)
                        {
                            args.Cancel=true;
                            report("未能保存恢复记录，窗口已保留。请重试或先恢复显示设置。"+ex.Message,true);
                        }
                        return;
                    }
                    if(MessageBox.Show(dialog,"此屏幕使用临时试用分辨率，无法在退出后保留。恢复显示设置并关闭窗口吗？",
                        "当前为临时试用",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
                    {
                        args.Cancel=true;
                        return;
                    }
                }
                try { session.Restore(); }
                catch(Exception e)
                {
                    args.Cancel=MessageBox.Show(dialog,failedRestore(e)+
                        (session.MonitorPending ? "\n请核对设备管理器中的监视器、分辨率和缩放。" : "\n请核对显示分辨率和缩放。")+"仍要关闭窗口吗？",
                        "无法确认恢复",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes;
                    render();
                }
            };
            if(login)
            {
                bool first=true;
                expiry.Tick+=delegate { expiry.Stop(); if(!working && !session.Active) dialog.Close(); };
                dialog.Closed+=delegate { expiry.Stop(); LoginBridge.Cancel(signIn.Open); };
                dialog.ContentRendered+=async delegate {
                    if(!first || finished || working) return;
                    first=false;
                    if(manual.IsEnabled && scale!=null && scale.Supported) await change(false,true);
                    else expiry.Start();
                };
            }
            reload();
            describe();
            return dialog;
        }
    }
}
