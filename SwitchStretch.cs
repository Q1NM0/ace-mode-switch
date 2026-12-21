using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        // A shortcut to the existing, per-account login preference. Never
        // register a game, substitute a missing monitor or start a process here.
        private sealed class SwitchStretch
        {
            internal ScreenMode Display;
            private DisplayRecord recovery;
            private DisplayLaunch session;
            internal MonitorItem Monitor;
            internal MonitorItem[] Screens;
            internal Button Confirm;
            internal Action Render;
            internal string[] Previous;
            internal string Description;
            internal bool Selected;
            private bool initial;
            internal bool Changed { get { return Selected!=initial || (Selected && (Monitor==null ||
                !String.Equals(Previous[1],Monitor.Id,StringComparison.OrdinalIgnoreCase))); } }
            internal void Bind(Button confirm) { Confirm=confirm; Render(); }

            internal static SwitchStretch Load()
            {
                if(!InstallLocation.IsInstalled) return null;
                try
                {
                    if(DisplayRecord.Read()!=null) return null;
                    var previous=UserData.Current.ReadStretch();
                    var available=MonitorDevice.List().Where(x=>x.Problem==0).ToArray();
                    if(available.Length==0 && previous.Length==0) return null;
                    var monitor=previous.Length==2 ?
                        available.SingleOrDefault(x=>String.Equals(x.Id,previous[1],StringComparison.OrdinalIgnoreCase)) :
                        available.Length==1 ? available[0] : null;
                    bool linked=previous.Length==2 && previous[0]=="switch";
                    return new SwitchStretch {Screens=available,Monitor=monitor,Previous=previous,
                        Selected=linked,initial=linked};
                }
                // An unavailable optional feature must not block an ordinary mode switch.
                catch(Exception) { return null; }
            }

            internal void Begin()
            {
                if(!Selected || Monitor==null || Display==null || Display.IsTrial ||
                    !MonitorDevice.List().Any(x=>x.Id==Monitor.Id && x.Problem==0) ||
                    !UserData.Current.ReadStretch().SequenceEqual(Previous))
                    throw new InvalidOperationException("监视器或拉伸选择已变化，请重新确认。");
                var scale=NvidiaScale.ForDisplay(Display.DeviceName);
                var record=new DisplayRecord {Monitor=Display.MonitorId,Link=Display.Link,Original=Display.OriginalMode,
                    Target=Display.TargetMode,Scale=scale.Supported && scale.Original!=1 ? scale.Original:0,
                    Enable=true,Persistent=true};
                // Make a recoverable record before either persistent change.
                record.Save();
                recovery=record;
                session=new DisplayLaunch((id,on)=>on?MonitorDevice.Set(id,true):MonitorDevice.DisableForRestart(id));
                session.Begin(Monitor.Id,delegate {
                    Display.ApplyPersistent();
                    Display.VerifyApplied();
                    scale.Apply();
                    Display.VerifyApplied();
                },delegate {
                    Display.Restore();
                    if(scale.NeedsRestore) { Display.VerifyTarget(); scale.Restore(); }
                });
            }

            internal void Rollback()
            {
                if(recovery==null) return;
                if(session!=null) session.Restore();
                if(!MonitorDevice.List().Any(x=>x.Id==recovery.Monitor && x.Problem==0))
                    throw new InvalidOperationException("未确认原监视器已启用，已保留恢复记录。");
                recovery.Delete();
                recovery=null;
            }

            internal void Save()
            {
                var data=UserData.Current;
                if(!data.ReadStretch().SequenceEqual(Previous))
                    throw new InvalidOperationException("拉伸选择已变化，请重试。");
                if(Selected && (recovery==null || !recovery.Matches(DisplayRecord.Read()) ||
                    !MonitorDevice.List().Any(x=>x.Id==Monitor.Id && x.Problem==22)))
                    throw new InvalidOperationException("无法确认目标监视器的状态，已取消切换。");
                if(Changed) data.WriteStretch(Selected?"switch":null,Selected?Monitor.Id:null);
            }
        }

        private void OfferStretch(StackPanel rows,SwitchStretch choice)
        {
            if(choice==null) return;
            var toggle=new CheckBox {
                Name="LinkStretch", IsChecked=choice.Selected, Margin=new Thickness(0,0,0,4), Foreground=Ink,
                Content=Line("应用 ACE 模式时开启 4:3 拉伸",Ink,true)
            };
            var box=new StackPanel();
            box.Children.Add(toggle);
            var picker=new ComboBox { MinHeight=32,Margin=new Thickness(0,5,0,5) };
            System.Windows.Automation.AutomationProperties.SetName(picker,"目标监视器");
            foreach(var m in choice.Screens)
            {
                var entry=new ComboBoxItem { Tag=m,Content=m.Name+"  ·  "+m.Id.Substring(Math.Max(0,m.Id.Length-8)),ToolTip=m.Id };
                picker.Items.Add(entry);
                if(m==choice.Monitor) picker.SelectedItem=entry;
            }
            var screen=Line("",Muted);
            var note=Line("现在禁用所选监视器，重启后仍保持禁用，可能黑屏。15 秒内未确认将回滚。"+
                (choice.Previous.Length==2 && choice.Previous[0]!="switch"?"将替代游戏自启拉伸，保留游戏自启。":"记住选择，登录后不再重复拉伸。"),Alert);
            box.Children.Add(picker);
            box.Children.Add(screen);
            box.Children.Add(note);
            choice.Render=delegate {
                choice.Selected=toggle.IsChecked==true;
                var m=choice.Monitor;
                picker.Visibility=choice.Selected && (choice.Screens.Length>1 || m==null && choice.Screens.Length>0)
                    ? Visibility.Visible:Visibility.Collapsed;
                screen.Visibility=note.Visibility=choice.Selected?Visibility.Visible:Visibility.Collapsed;
                choice.Description=null;
                choice.Display=null;
                if(choice.Selected)
                {
                    screen.Foreground=Muted;
                    if(m==null) screen.Text="请选择已连接的监视器，或取消拉伸。";
                    else try
                    {
                        var display=ScreenMode.Probe(m.Id);
                        if(display.IsTrial) throw new InvalidOperationException("请先在显卡设置中添加 1568 × 1080。临时试用无法跨重启保留。");
                        choice.Display=display;
                        choice.Description=display.Description;
                        screen.Text=(choice.Screens.Length==1 ? m.Name+"  ·  ":"")+display.Description;
                    }
                    catch(Exception e) { screen.Foreground=Alert; screen.Text=e.Message; }
                }
                if(choice.Confirm!=null) choice.Confirm.IsEnabled=!choice.Selected || choice.Description!=null;
            };
            toggle.Checked+=delegate { choice.Render(); };
            toggle.Unchecked+=delegate { choice.Render(); };
            picker.SelectionChanged+=delegate {
                choice.Monitor=picker.SelectedItem==null ? null : (MonitorItem)((ComboBoxItem)picker.SelectedItem).Tag;
                choice.Render();
            };
            rows.Children.Add(new Border {Child=box,Padding=new Thickness(12,8,12,8),
                Margin=new Thickness(0,10,0,6),CornerRadius=new CornerRadius(8),BorderBrush=Divider,
                BorderThickness=new Thickness(1)});
        }
    }
}
