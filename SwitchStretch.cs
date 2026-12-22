using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private void StyleDisplayPickers(params ComboBox[] boxes)
        {
            if(SystemParameters.HighContrast) return;
            foreach(var box in boxes) box.Style=(Style)Window.FindResource("DisplayPicker");
        }
        // The picker stores dimensions only. Re-evaluate rates against this
        // monitor's current capabilities every time a plan is built.
        private sealed class ResolutionPicker
        {
            internal readonly ComboBox Box=new ComboBox { Name="StretchResolution",
                MinHeight=32,Margin=new Thickness(0,5,0,6),MaxDropDownHeight=260,
                Visibility=Visibility.Collapsed,VerticalContentAlignment=VerticalAlignment.Center };
            private bool updating;
            private string screen;
            internal string Previous;
            internal Action Changed;
            internal Func<string,string> Preferred;
            internal ResolutionPicker()
            {
                System.Windows.Automation.AutomationProperties.SetName(Box,"拉伸分辨率");
                Box.ToolTip="按监视器记住分辨率。刷新率自动匹配，不高于当前设置。";
                Box.SelectionChanged+=delegate { if(!updating && Changed!=null) Changed(); };
            }
            internal void Reset() { screen=null; Box.Visibility=Visibility.Collapsed; }
            private void Add(string size,string label,string selected)
            {
                var item=new ComboBoxItem { Tag=size,Content=label };
                Box.Items.Add(item);
                if(size==selected) Box.SelectedItem=item;
            }
            internal ScreenMode Resolve(string id,bool visible)
            {
                if(screen!=id)
                {
                    Reset();
                    updating=true;
                    try
                    {
                        Box.Items.Clear();
                        Previous=InstallLocation.IsInstalled ? UserData.Current.Resolution(id) : ScreenMode.DefaultSize;
                        string wanted=(Preferred==null ? null : Preferred(id)) ?? Previous;
                        var modes=ScreenMode.Choices(id);
                        var standard=modes.FirstOrDefault(m=>m.Resolution==ScreenMode.DefaultSize);
                        Add(ScreenMode.DefaultSize,(standard.Hz==0?"1568 × 1080":standard.ToString())+"  ·  默认",wanted);
                        foreach(var m in modes.Where(x=>x.Resolution!=ScreenMode.DefaultSize))
                            Add(m.Resolution,m.ToString(),wanted);
                        if(Box.SelectedItem==null)
                            Add(wanted,wanted.Replace("x"," × ")+"  ·  暂不可用",wanted);
                        screen=id;
                    }
                    finally { updating=false; }
                }
                Box.Visibility=visible ? Visibility.Visible : Visibility.Collapsed;
                var selected=Box.SelectedItem as ComboBoxItem;
                if(selected==null) throw new InvalidOperationException("请选择分辨率。");
                var plan=ScreenMode.Probe(id,(string)selected.Tag);
                selected.Content=plan.Description+(plan.IsTrial ? "  ·  临时试用" :
                    plan.TargetMode.Resolution==ScreenMode.DefaultSize ? "  ·  默认":"");
                return plan;
            }
        }
        // A shortcut to the existing, per-account login preference. Never
        // register a game, substitute a missing monitor or start a process here.
        private sealed class SwitchStretch
        {
            internal ScreenMode Display;
            internal NvidiaScale Scale;
            internal bool ManualApproved;
            private DisplayRecord recovery;
            internal DisplayRecord ExpectedRecord { get { return recovery; } }
            private DisplayLaunch session;
            internal MonitorItem Monitor;
            internal MonitorItem[] Screens;
            internal Button Confirm;
            internal Action Render;
            internal string[] Previous;
            internal string Description;
            internal ResolutionPicker Sizes;
            internal bool Selected;
            internal DisplayPreferences Preferences=new DisplayPreferences();
            internal string Game;
            internal bool Start;
            internal Action<GamePreset> SelectPreset;
            internal bool HasPreset { get { return Game!=null && Monitor!=null; } }
            internal GamePreset Last(string game)
            {
                return Preferences.Presets.FirstOrDefault(p=>p.Game==game);
            }
            internal string Preferred(string id)
            {
                return Preferences.Presets.FirstOrDefault(p=>p.Matches(Game,id)).Size;
            }
            private bool initial;
            internal bool Changed { get { return Selected!=initial || (Selected && (Monitor==null ||
                !String.Equals(Previous[1],Monitor.Id,StringComparison.OrdinalIgnoreCase) ||
                (Display!=null && Sizes.Previous!=Display.TargetMode.Resolution))); } }
            internal void Bind(Button confirm) { Confirm=confirm; Render(); }

            internal static SwitchStretch Load()
            {
                if(!InstallLocation.IsInstalled) return null;
                try
                {
                    if(DisplayRecord.Read()!=null) return null;
                    var data=UserData.Current;
                    var preferences=data.ReadDisplayPreferences();
                    var previous=data.ReadStretch();
                    var present=MonitorDevice.List();
                    if(present.Length==0 && previous.Length==0) return null;
                    var available=present.Where(x=>x.Problem==0).ToArray();
                    var monitor=previous.Length==2 ?
                        available.SingleOrDefault(x=>String.Equals(x.Id,previous[1],StringComparison.OrdinalIgnoreCase)) :
                        available.Length==1 ? available[0] : null;
                    bool linked=previous.Length==2 && previous[0]=="switch";
                    return new SwitchStretch {Screens=available,Monitor=monitor,Previous=previous,
                        Selected=linked,initial=linked,Preferences=preferences};
                }
                // An unavailable optional feature must not block an ordinary mode switch.
                catch(Exception) { return null; }
            }

            internal void Begin()
            {
                if(!Selected || Monitor==null || Display==null || Display.IsTrial || Scale==null ||
                    !String.Equals(Monitor.Id,Display.MonitorId,StringComparison.OrdinalIgnoreCase) ||
                    UserData.Current.Resolution(Monitor.Id)!=Sizes.Previous ||
                    !UserData.Current.ReadStretch().SequenceEqual(Previous))
                    throw new InvalidOperationException("监视器或拉伸选择已变化，请重新确认。");
                var scale=Scale;
                Display.Preflight(true,scale);
                scale.VerifyBeforeApply(ManualApproved);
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
                    if(scale.NeedsRestore) { Display.VerifyTarget(); scale.Restore(); scale.VerifyRestored(); }
                });
            }

            internal void Rollback()
            {
                if(recovery==null) return;
                try
                {
                    if(session!=null) session.Restore();
                    MonitorDevice.VerifyEnabled(recovery.Monitor);
                    recovery.Delete();
                    recovery=null;
                }
                catch(Exception error)
                {
                    throw new InvalidOperationException(DisplayChecks(recovery)+"\n\n"+error.Message,error);
                }
            }

            internal void Save()
            {
                var data=UserData.Current;
                if(!data.ReadStretch().SequenceEqual(Previous))
                    throw new InvalidOperationException("拉伸选择已变化，请重试。");
                if(Selected && (recovery==null || !recovery.Matches(DisplayRecord.Read()) ||
                    data.Resolution(Monitor.Id)!=Sizes.Previous ||
                    !MonitorDevice.List().Any(x=>x.Id==Monitor.Id && x.Problem==22)))
                    throw new InvalidOperationException("无法确认目标监视器的状态，已取消切换。");
                if(HasPreset)
                {
                    string size=Selected ? Display.TargetMode.Resolution :
                        Preferred(Monitor.Id) ?? data.Resolution(Monitor.Id);
                    data.SavePreset(Preferences,new GamePreset(Game,Monitor.Id,size,Selected,Start));
                }
                else if(Changed) data.WriteStretch(Selected?"switch":null,Selected?Monitor.Id:null,
                    Selected?Display.TargetMode.Resolution:null);
            }
        }

        private void OfferStretch(StackPanel rows,SwitchStretch choice)
        {
            if(choice==null) return;
            choice.Sizes=new ResolutionPicker { Preferred=choice.Preferred };
            var toggle=new CheckBox {
                Name="LinkStretch", IsChecked=choice.Selected, Margin=new Thickness(0,0,0,4), Foreground=Ink,
                Content=Line("切换时开启 4:3 拉伸",Ink,true)
            };
            var box=new StackPanel();
            box.Children.Add(toggle);
            var picker=new ComboBox { MinHeight=32,Margin=new Thickness(0,5,0,5) };
            StyleDisplayPickers(picker,choice.Sizes.Box);
            System.Windows.Automation.AutomationProperties.SetName(picker,"目标监视器");
            foreach(var m in choice.Screens)
            {
                var entry=new ComboBoxItem { Tag=m,Content=m.Name+"  ·  "+m.Id.Substring(Math.Max(0,m.Id.Length-8)),ToolTip=m.Id };
                picker.Items.Add(entry);
                if(m==choice.Monitor) picker.SelectedItem=entry;
            }
            var screen=Line("",Muted);
            var status=Line("",Ink);
            status.Name="SwitchPreflight";
            var manual=new CheckBox { Name="SwitchScaleApproval",Content="已手动设置全屏缩放",Foreground=Ink,
                Visibility=Visibility.Collapsed, Margin=new Thickness(0,5,0,5) };
            bool linked=choice.Previous.Length==2 && choice.Previous[0]!="switch";
            var note=Line("将禁用所选监视器，重启后可能黑屏。15 秒内未确认画面将回滚。"+
                (linked?"将替代游戏自启拉伸，保留游戏自启。":""),Alert);
            box.Children.Add(picker);
            box.Children.Add(choice.Sizes.Box);
            box.Children.Add(screen);
            box.Children.Add(status);
            box.Children.Add(manual);
            box.Children.Add(note);
            Action validate=delegate {
                choice.ManualApproved=manual.IsChecked==true && manual.Visibility==Visibility.Visible;
                bool ready=choice.Display!=null && choice.Scale!=null && (choice.Scale.Supported || choice.ManualApproved);
                choice.Description=ready ? choice.Display.Description : null;
                if(choice.Confirm!=null) choice.Confirm.IsEnabled=!choice.Selected || ready;
            };
            manual.Checked+=delegate { validate(); };
            manual.Unchecked+=delegate { validate(); };
            choice.Render=delegate {
                choice.Selected=toggle.IsChecked==true;
                choice.Display=null;
                choice.Scale=null;
                manual.IsChecked=false;
                manual.Visibility=status.Visibility=Visibility.Collapsed;
                var m=choice.Monitor;
                picker.Visibility=choice.Selected && (choice.Screens.Length>1 || m==null && choice.Screens.Length>0)
                    ? Visibility.Visible:Visibility.Collapsed;
                note.Visibility=choice.Selected?Visibility.Visible:Visibility.Collapsed;
                screen.Visibility=choice.Selected || linked?Visibility.Visible:Visibility.Collapsed;
                if(!choice.Selected && linked)
                {
                    screen.Foreground=Muted;
                    screen.Text="已设置游戏自启拉伸，仍在对应游戏随登录启动时生效。";
                }
                if(!choice.Selected || m==null) choice.Sizes.Box.Visibility=Visibility.Collapsed;
                if(choice.Selected)
                {
                    screen.Foreground=Muted;
                    if(m==null) screen.Text=choice.Screens.Length==0 ?
                        "没有已启用的监视器，请先恢复设备或取消拉伸。" : "请选择已连接的监视器，或取消拉伸。";
                    else try
                    {
                        var display=choice.Sizes.Resolve(m.Id,true);
                        var scale=NvidiaScale.ForDisplay(display.DeviceName);
                        status.Text=display.Preflight(true,scale);
                        status.Foreground=scale.Supported?Ink:Alert;
                        status.Visibility=Visibility.Visible;
                        choice.Display=display;
                        choice.Scale=scale;
                        if(!scale.Supported)
                        {
                            status.Text+="\n请先在显卡设置中选择全屏幕和显示器缩放。";
                            manual.Visibility=Visibility.Visible;
                        }
                        screen.Text=(choice.Screens.Length==1 ? m.Name : "按监视器记住分辨率")+
                            (scale.Supported ? " · 请手动核对 NVIDIA 缩放覆盖选项" : "");
                    }
                    catch(Exception e) { screen.Foreground=Alert; screen.Text=e.Message; }
                }
                validate();
            };
            choice.Sizes.Changed=choice.Render;
            bool syncing=false;
            toggle.Checked+=delegate { if(!syncing) choice.Render(); };
            toggle.Unchecked+=delegate { if(!syncing) choice.Render(); };
            picker.SelectionChanged+=delegate {
                if(syncing) return;
                choice.Monitor=picker.SelectedItem==null ? null : (MonitorItem)((ComboBoxItem)picker.SelectedItem).Tag;
                choice.Render();
            };
            var originalMonitor=choice.Monitor;
            bool originalStretch=choice.Selected;
            choice.SelectPreset=delegate(GamePreset preset) {
                syncing=true;
                try
                {
                    // Never replace an absent saved monitor with another one.
                    choice.Monitor=preset.Monitor==null ? originalMonitor :
                        choice.Screens.SingleOrDefault(x=>String.Equals(x.Id,preset.Monitor,StringComparison.OrdinalIgnoreCase));
                    picker.SelectedItem=picker.Items.Cast<ComboBoxItem>().FirstOrDefault(x=>x.Tag==choice.Monitor);
                    toggle.IsChecked=choice.Game==null ? originalStretch : preset.Stretch;
                    choice.Sizes.Reset();
                }
                finally { syncing=false; }
                choice.Render();
            };
            rows.Children.Add(new Border {Child=box,Padding=new Thickness(12,8,12,8),
                Margin=new Thickness(0,10,0,6),CornerRadius=new CornerRadius(8),BorderBrush=Divider,
                BorderThickness=new Thickness(1)});
        }
    }
}
