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
                var path=await Task.Run(()=>DesktopGame.Valorant());
                if(!closed) StretchWindow(path).ShowDialog();
            }
            catch(Exception e) { if(!closed) SetMessage(e.Message,true); }
            finally { if(!closed) SetBusy(false); }
        }

        private bool KeepDisplay(Window owner,string device)
        {
            var rows=new StackPanel();
            rows.Children.Add(Line(device,Ink,true));
            var countdown=Line("15 秒内未确认将自动恢复。",Alert);
            rows.Children.Add(countdown);
            var dialog=Sheet("画面仍然可见吗？","已调整分辨率并临时禁用监视器。画面异常时请等待自动恢复。",rows,"保留并继续");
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
            bool watch=!login || signIn.Watchable;
            var expiry=new DispatcherTimer { Interval=TimeSpan.FromSeconds(85) };
            var rows=new StackPanel();
            var dialog=Sheet(login?"自启拉伸":"4:3 拉伸",login?
                "将为「"+signIn.Game.Name+"」开启拉伸并临时禁用所选监视器。确认画面后启动游戏。":
                "按需切到 1568 × 1080，匹配缩放后临时禁用所选监视器。",rows,null);
            dialog.ShowInTaskbar=true;
            dialog.ResizeMode=ResizeMode.CanMinimize;
            var session=new DisplayLaunch(MonitorDevice.Set);
            var timer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(4) };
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
            ScreenMode mode=null;
            NvidiaScale scale=null;
            var summary=Line("",Accent,true);
            var scaling=Line("",Ink);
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
            dialog.RegisterName("StretchStart",launch);
            dialog.RegisterName("StretchManual",manual);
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
                    summary.Text=mode.Description+(mode.IsTrial ? "  ·  临时新增" : "");
                    scaling.Text=automatic ? "全屏幕  ·  显示器缩放"+(scale.Original==1?"  ·  已匹配":"  ·  自动切换") :
                        "无法自动核对缩放，请先在显卡设置中选择全屏幕和显示器缩放。";
                }
                refreshList.IsEnabled=!finished && !active && !working;
                picker.IsEnabled=!login && refreshList.IsEnabled;
                launch.Visibility=path!=null && !disabled ? Visibility.Visible : Visibility.Collapsed;
                launch.IsEnabled=canBegin && ready;
                manual.Visibility=disabled || finished ? Visibility.Collapsed : Visibility.Visible;
                manual.IsEnabled=canBegin;
                restoreButton.Visibility=disabled && (!login || active) ? Visibility.Visible : Visibility.Collapsed;
                restoreButton.IsEnabled=!working;
                restoreButton.Content=active ? (session.MonitorPending ? "恢复原显示设置" : "重试恢复显示设置") : "恢复监视器";
                note.Text=active && !session.MonitorPending ? "重试会重新核对原屏幕和显示设置，不会再次禁用监视器。" :
                    active ? (session.Watching && watch ?
                    "退出游戏后自动恢复。10 分钟内未检测到游戏也会恢复。":"使用完毕后点「恢复原显示设置」。")+
                    "可最小化此窗口，关闭窗口也会恢复。" :
                    finished ? "请关闭窗口。可从游戏启动器手动启动。":
                    disabled ? (login?"所选监视器已经禁用，本次不会更改设备。":"该设备已禁用。仅在你点击恢复时重新启用。"):
                    "屏幕可能闪烁。15 秒内未确认画面将自动恢复。"+
                    (path!=null && !ready ? "\n启动国服前，请先切到 ACE 模式并按提示重启。":"");
            };
            Action<string,bool> report=(message,error)=>{
                info.Text=message;
                info.Foreground=error ? Alert : Muted;
                info.Visibility=String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
            };
            Action reload=delegate {
                var previous=selectedDevice();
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
                        mode=ScreenMode.Probe(d.Id);
                        scale=NvidiaScale.ForDisplay(mode.DeviceName);
                        report("",false);
                    }
                    catch(Exception e) { mode=null; report(e.Message,true); }
                }
                else if(d!=null) report(d.Problem==22 ? "监视器已禁用" :
                    "设备异常，请在设备管理器中核对。",d.Problem!=22);
                render();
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
                timer.Stop();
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
                    if(display==null || scalingPlan==null || (!scalingPlan.Supported && approval.IsChecked!=true))
                        throw new InvalidOperationException("请核对分辨率及缩放设置。");
                    report("正在应用 "+display.Description+"…",false);
                    await Task.Run(()=>session.Begin(device.Id,delegate {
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
                        }
                    }));
                    bool keep=KeepDisplay(dialog,display.Description);
                    Action open=game ? new Action(()=>DesktopGame.Open(path)) : null;
                    if(login && keep) report("请在 60 秒内完成游戏启动器授权。超时将尝试恢复画面，启动器仍可能打开。",false);
                    bool accepted=login ? await Task.Run(()=>session.Accept(keep,signIn.Open)) : session.Accept(keep,open);
                    if(accepted)
                    {
                        report(display.Description+(game && watch ? "  ·  等待游戏启动":"  ·  拉伸已开启"),false);
                        if(game && watch) timer.Start();
                    }
                    else { dismiss=login; reload(); describe(); if(mode!=null) report("已取消，原显示设置已恢复。",false); }
                }
                catch(Exception e)
                {
                    if(!restore && session.Active && !session.Watching)
                    {
                        try { session.Restore(); }
                        catch(Exception retry) { report(retry.Message+" 请重试恢复。",true); return; }
                    }
                    if(!session.Active) { reload(); describe(); }
                    var prefix=session.Active && session.ReEnabled ? "监视器已重新启用。" :
                        session.MonitorPending ? "尚未确认监视器已重新启用。" : "";
                    report(prefix+e.Message,true);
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
            timer.Tick+=async delegate {
                if(working || !session.Watching) return;
                try
                {
                    bool running=login ? signIn.Running() : ValorantRunning();
                    if(running) report("游戏正在运行，退出游戏后自动恢复。",false);
                    if(session.Due(DateTime.UtcNow,running)) await change(true,false);
                }
                catch(Exception) { report("无法确认游戏状态，用完后请手动恢复。",true); }
            };
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args) {
                if(working) { args.Cancel=true; return; }
                timer.Stop();
                if(!session.Active) return;
                try { session.Restore(); }
                catch(Exception e)
                {
                    args.Cancel=MessageBox.Show(dialog,(session.ReEnabled ? "监视器已重新启用。" : "")+e.Message+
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
