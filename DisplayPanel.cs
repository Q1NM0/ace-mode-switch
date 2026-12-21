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
            var dialog=Sheet("画面仍然可见吗？","监视器已临时禁用。画面异常时请等待自动恢复。",rows,"保留并继续");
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

        // Only the explicit shortcut starts a timer. No login or mode change hook.
        private Window StretchWindow(string path)
        {
            var rows=new StackPanel();
            var dialog=Sheet("4:3 拉伸","只临时禁用选中的监视器设备。分辨率、显卡缩放和游戏内填充请自行设置。",rows,null);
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
            var info=Line("",Muted);
            info.Margin=new Thickness(0,9,0,13);
            rows.Children.Add(info);
            var buttons=new WrapPanel();
            var launch=Command("拉伸并打开无畏契约",delegate {},true);
            var manual=Command(path==null?"临时禁用监视器":"仅开启拉伸",delegate {},path==null);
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
            bool working=false, selecting=false;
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
                bool canBegin=!working && !active && device!=null && device.Problem==0;
                picker.IsEnabled=refreshList.IsEnabled=!active && !working;
                launch.Visibility=path!=null && !disabled ? Visibility.Visible : Visibility.Collapsed;
                launch.IsEnabled=canBegin && ready;
                manual.Visibility=disabled ? Visibility.Collapsed : Visibility.Visible;
                manual.IsEnabled=canBegin;
                restoreButton.Visibility=disabled ? Visibility.Visible : Visibility.Collapsed;
                restoreButton.IsEnabled=!working;
                note.Text=active ? (session.Watching ?
                    "退出对局并关闭游戏后自动恢复。10 分钟内未检测到游戏也会恢复。":"使用完毕后点「恢复监视器」。")+
                    "可最小化此窗口，关闭窗口也会恢复。" :
                    disabled ? "该设备已禁用。仅在你点击恢复时重新启用。":
                    "屏幕可能闪烁。15 秒内未确认画面将自动恢复。"+
                    (path!=null && !ready ? "\n启动国服前，请先切到 ACE 模式并按提示重启。":"");
            };
            Action<string,bool> report=(message,error)=>{ info.Text=message; info.Foreground=error ? Alert : Muted; };
            Action reload=delegate {
                var previous=selectedDevice();
                selecting=true;
                picker.Items.Clear();
                try
                {
                    var items=MonitorDevice.List();
                    foreach(var item in items)
                    {
                        string suffix=items.Length>1 ? "  ·  "+item.Id.Substring(Math.Max(0,item.Id.Length-8)) : "";
                        var entry=new ComboBoxItem { Tag=item,Content=item.Name+suffix,ToolTip=item.Id };
                        picker.Items.Add(entry);
                        if(previous!=null && String.Equals(previous.Id,item.Id,StringComparison.OrdinalIgnoreCase))
                            picker.SelectedItem=entry;
                    }
                    if(previous==null && items.Length==1) picker.SelectedIndex=0;
                    report(items.Length==0 ? "没有找到已连接的监视器。":"请选择要操作的监视器。",false);
                }
                catch(Exception e) { report(e.Message,true); }
                finally { selecting=false; }
                render();
            };
            Action describe=delegate {
                var d=selectedDevice();
                if(d!=null) report(d.Problem==0 ? "监视器已启用" : d.Problem==22 ? "监视器已禁用" :
                    "设备异常，请在设备管理器中核对。",d.Problem!=0 && d.Problem!=22);
                render();
            };
            picker.SelectionChanged+=delegate { if(!selecting) describe(); };
            refreshList.Click+=delegate { reload(); describe(); };

            Func<bool,bool,Task> change=async (restore,game)=>{
                if(working) return;
                var device=selectedDevice();
                if(device==null) return;
                working=true;
                timer.Stop();
                render();
                try
                {
                    if(restore)
                    {
                        report("正在恢复监视器…",false);
                        if(session.Active) await Task.Run(()=>session.Restore());
                        else await Task.Run(()=>MonitorDevice.Set(device.Id,true));
                        reload();
                        report("监视器已恢复。",false);
                        return;
                    }
                    if(game)
                    {
                        if(!ready || ValorantRunning()) throw new InvalidOperationException("请先关闭游戏，确认 ACE 模式已就绪。");
                        await Task.Run(()=>DesktopGame.Check(path));
                    }
                    report("正在临时禁用监视器…",false);
                    await Task.Run(()=>session.Begin(device.Id));
                    bool keep=KeepDisplay(dialog,device.Name);
                    Action open=game ? new Action(()=>DesktopGame.Open(path)) : null;
                    if(session.Accept(keep,open))
                    {
                        report(game ? "监视器已临时禁用，正在等待游戏启动。":"监视器已临时禁用。",false);
                        if(game) timer.Start();
                    }
                    else { reload(); report("已取消，监视器已恢复。",false); }
                }
                catch(Exception e)
                {
                    if(!restore && session.Active && !session.Watching)
                    {
                        try { session.Restore(); }
                        catch(Exception retry) { report(retry.Message+" 请重试恢复。",true); return; }
                    }
                    if(!session.Active) reload();
                    report(e.Message,true);
                }
                finally { working=false; render(); }
            };
            launch.Click+=async delegate { await change(false,true); };
            manual.Click+=async delegate { await change(false,false); };
            restoreButton.Click+=async delegate { await change(true,false); };
            timer.Tick+=async delegate {
                if(working || !session.Watching) return;
                try
                {
                    bool running=ValorantRunning();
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
                    args.Cancel=MessageBox.Show(dialog,e.Message+"\n请在设备管理器的「监视器」中启用该设备。仍要关闭窗口吗？",
                        "无法确认恢复",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes;
                    render();
                }
            };
            reload();
            describe();
            return dialog;
        }
    }
}
