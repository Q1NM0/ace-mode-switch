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
            private string favourite;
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
                var item=new ComboBoxItem { Tag=size,Content=label+Suffix(size) };
                Box.Items.Add(item);
                if(size==selected) Box.SelectedItem=item;
            }
            private string Suffix(string size)
            {
                return size==favourite ? " · 常用" : size==ScreenMode.DefaultSize ? " · 默认" : "";
            }
            internal static string Remembered(DisplayPreferences prefs,string id)
            {
                for(int i=2;i+1<prefs.Devices.Length;i+=2)
                    if(String.Equals(id,prefs.Devices[i],StringComparison.OrdinalIgnoreCase)) return prefs.Devices[i+1];
                return null;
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
                        var saved=InstallLocation.IsInstalled ? Remembered(UserData.Current.ReadDisplayPreferences(),id) : null;
                        Previous=saved ?? ScreenMode.DefaultSize;
                        favourite=(Preferred==null ? null : Preferred(id)) ?? saved;
                        string wanted=favourite ?? Previous;
                        var modes=ScreenMode.Choices(id);
                        var standard=modes.FirstOrDefault(m=>m.Resolution==ScreenMode.DefaultSize);
                        Add(ScreenMode.DefaultSize,standard.Hz==0?"1568 × 1080 · 自定义拉伸":standard.Caption,wanted);
                        foreach(var m in modes.Where(x=>x.Resolution!=ScreenMode.DefaultSize))
                            Add(m.Resolution,m.Caption,wanted);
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
                selected.Content=plan.Description+(plan.IsTrial ? " · 临时试用" : Suffix(plan.TargetMode.Resolution));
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
            internal Button Confirm,SaveButton;
            internal GamePreset? Proposal()
            {
                if(!DisplayOnly || !HasPreset || (Selected && Display==null)) return null;
                string size=Selected ? Display.TargetMode.Resolution :
                    Preferred(Monitor.Id) ?? ResolutionPicker.Remembered(Preferences,Monitor.Id) ?? ScreenMode.DefaultSize;
                return new GamePreset(Game,Monitor.Id,size,Selected,Start);
            }
            internal Action Render;
            internal string[] Previous;
            internal string Description;
            internal ResolutionPicker Sizes;
            internal bool Selected;
            internal DisplayPreferences Preferences=new DisplayPreferences();
            internal string Game;
            internal bool Start,DisplayOnly,Temporary;
            internal string Title;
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
                if(!DisplayOnly && Temporary && Previous.Length==2 && Previous[0]!="switch")
                    throw new InvalidOperationException("已有游戏自启拉伸，请先关闭该联动。");
                Display.Preflight(!DisplayOnly,scale);
                scale.VerifyBeforeApply(ManualApproved);
                var record=new DisplayRecord {Monitor=Display.MonitorId,Link=Display.Link,Original=Display.OriginalMode,
                    Target=Display.TargetMode,Scale=scale.Supported && scale.Original!=1 ? scale.Original:0,
                    Enable=true,Persistent=!DisplayOnly,Scheme=DisplayRecord.Label(Title)};
                // Prepare recovery before modifying any display setting.
                record.Save();
                recovery=record;
                session=new DisplayLaunch((id,on)=>on || DisplayOnly ? MonitorDevice.Set(id,on) : MonitorDevice.DisableForRestart(id));
                session.Begin(Monitor.Id,delegate {
                    if(DisplayOnly) Display.Apply(); else Display.ApplyPersistent();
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
                if(Temporary) return;
                if(HasPreset)
                {
                    string size=Selected ? Display.TargetMode.Resolution :
                        Preferred(Monitor.Id) ?? data.Resolution(Monitor.Id);
                    data.SavePreset(Preferences,new GamePreset(Game,Monitor.Id,size,Selected,Start),DisplayOnly);
                }
                else if(!DisplayOnly && Changed) data.WriteStretch(Selected?"switch":null,Selected?Monitor.Id:null,
                    Selected?Display.TargetMode.Resolution:null);
            }
        }

        private void OfferStretch(StackPanel rows,SwitchStretch choice)
        {
            if(choice==null) return;
            choice.Sizes=new ResolutionPicker { Preferred=choice.Preferred };
            var toggle=new CheckBox {
                Name="LinkStretch", IsChecked=choice.Selected, Margin=new Thickness(0,0,0,4), Foreground=Ink,
                Content=Line(choice.DisplayOnly?"开启游戏拉伸":"切换时开启游戏拉伸",Ink,true)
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
            var note=Line(choice.DisplayOnly ? "应用拉伸将临时禁用监视器。15 秒内未确认将回滚，重启前请恢复。" :
                "将禁用所选监视器，重启后可能黑屏。15 秒内未确认画面将回滚。"+
                (linked?"将替代游戏自启拉伸，保留游戏自启。":""),Alert);
            var temporary=new CheckBox {Name="OnlyThisTime",Content="仅本次生效",Foreground=Ink,
                IsChecked=choice.Temporary, VerticalContentAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,7,0,0),ToolTip="不覆盖常用拉伸选择和分辨率。关闭工具后仍需手动恢复或切回日常模式。"};
            var hint=Line("",Muted);
            hint.Margin=new Thickness(0,4,0,0);
            box.Children.Add(picker);
            box.Children.Add(choice.Sizes.Box);
            box.Children.Add(screen);
            box.Children.Add(status);
            box.Children.Add(manual);
            box.Children.Add(note);
            box.Children.Add(temporary);
            box.Children.Add(hint);
            Action validate=delegate {
                choice.ManualApproved=manual.IsChecked==true && manual.Visibility==Visibility.Visible;
                bool ready=choice.Display!=null && choice.Scale!=null && (choice.Scale.Supported || choice.ManualApproved);
                choice.Description=ready ? choice.Display.Description : null;
                bool noGame=choice.DisplayOnly && !choice.HasPreset;
                temporary.IsEnabled=!noGame;
                choice.Temporary=noGame || temporary.IsChecked==true;
                if(noGame && temporary.IsChecked!=true) temporary.IsChecked=true;
                bool conflict=choice.Selected && !choice.DisplayOnly && linked && choice.Temporary;
                if(choice.SaveButton!=null)
                {
                    choice.SaveButton.Visibility=choice.Game==null ? Visibility.Collapsed : Visibility.Visible;
                    choice.SaveButton.IsEnabled=choice.Proposal().HasValue;
                    temporary.Visibility=choice.Selected && choice.Game!=null ? Visibility.Visible : Visibility.Collapsed;
                    temporary.Content="应用时仅本次生效";
                }
                hint.Text=conflict ? "已设置登录时拉伸。请取消「仅本次生效」或先关闭原联动。" :
                    choice.DisplayOnly ? (choice.Temporary ? (choice.Selected ? "应用拉伸不覆盖常用方案，用完请恢复显示。" : "未启用拉伸，当前画面不变。") :
                        "应用时也会记住该游戏的选择，保留自启设置。") :
                    choice.Temporary ? "不覆盖常用拉伸设置。游戏自启仍按上方选择保存。" : "";
                if(choice.DisplayOnly && choice.Game!=null && !choice.Selected)
                    hint.Text=choice.Monitor==null ? "请选择已连接的监视器，才能保存此游戏的原生显示方案。" :
                        "仅保存方案会记住原生显示，当前画面和自启设置不变。";
                hint.Visibility=hint.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
                hint.Foreground=conflict?Alert:Muted;
                if(choice.Confirm!=null)
                {
                    choice.Confirm.IsEnabled=!conflict && (choice.Selected ? ready : !choice.DisplayOnly);
                    if(choice.DisplayOnly)
                    {
                        choice.Confirm.Visibility=choice.Selected || choice.Game==null ? Visibility.Visible : Visibility.Collapsed;
                        choice.Confirm.Content=choice.Selected ? "应用拉伸" : "未开启拉伸";
                    }
                }
            };
            temporary.Checked+=delegate {validate();};
            temporary.Unchecked+=delegate {validate();};
            manual.Checked+=delegate { validate(); };
            manual.Unchecked+=delegate { validate(); };
            choice.Render=delegate {
                choice.Selected=toggle.IsChecked==true;
                choice.Display=null;
                choice.Scale=null;
                manual.IsChecked=false;
                manual.Visibility=status.Visibility=Visibility.Collapsed;
                var m=choice.Monitor;
                picker.Visibility=(choice.Selected || choice.DisplayOnly && choice.Game!=null) &&
                    (choice.Screens.Length>1 || m==null && choice.Screens.Length>0)
                    ? Visibility.Visible:Visibility.Collapsed;
                note.Visibility=choice.Selected?Visibility.Visible:Visibility.Collapsed;
                screen.Visibility=choice.Selected || (linked && !choice.DisplayOnly)?Visibility.Visible:Visibility.Collapsed;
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
                        if(display.IsTrial) throw new InvalidOperationException("此分辨率仅供临时试用，请从「更多」打开「游戏拉伸」。");
                        status.Text=display.Preflight(!choice.DisplayOnly,scale);
                        status.Foreground=scale.Supported && display.TargetMode.Hz>=display.OriginalMode.Hz ? Ink:Alert;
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
                if(choice.Monitor!=null && choice.Game!=null)
                {
                    var stored=choice.Preferences.Presets.FirstOrDefault(p=>p.Matches(choice.Game,choice.Monitor.Id));
                    if(stored.Game!=null)
                    {
                        syncing=true;
                        try { toggle.IsChecked=stored.Stretch; }
                        finally { syncing=false; }
                    }
                    choice.Sizes.Reset();
                }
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
