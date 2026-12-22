using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private static string DisplaySchemeCaption(DisplayRecord record)
        {
            if(record==null) return "原生显示";
            var aspect=record.Target.Aspect;
            return String.IsNullOrEmpty(record.Scheme) ? aspect :
                record.Scheme+" · "+(aspect=="自定义拉伸" ? "自定义" : aspect);
        }

        private static StartupOption[] SchemeGames(GameChoices games)
        {
            return games==null ? new StartupOption[0] : games.Items.Where(o=>o.PresetId!=null).ToArray();
        }

        private ComboBox SchemePicker(StartupOption[] games)
        {
            var picker=new ComboBox {Name="SchemePicker",MinHeight=34,MaxDropDownHeight=260};
            StyleDisplayPickers(picker);
            System.Windows.Automation.AutomationProperties.SetName(picker,"显示方案");
            foreach(var item in games)
                picker.Items.Add(new ComboBoxItem { Content=item.Title, Tag=item, ToolTip=item.Title });
            picker.Items.Add(new ComboBoxItem { Content="自定义拉伸" });
            return picker;
        }

        // A saved proposal is never an application request. The secondary button
        // closes the sheet with a negative result, before any exit or recovery.
        private Button PresetButton(Button cancel,DisplayPreferences preferences,DisplayRecord expected,
            Func<GamePreset?> selection)
        {
            Button save=null;
            save=Command("仅保存方案",delegate {
                var preset=selection();
                if(!preset.HasValue || !save.IsEnabled) return;
                var sheet=System.Windows.Window.GetWindow(save);
                try
                {
                    var record=DisplayRecord.Read();
                    if(expected==null ? record!=null : !expected.Matches(record))
                        throw new InvalidOperationException("显示恢复记录已变化，请重新选择。");
                    UserData.Current.SavePreset(preferences,preset.Value,true);
                    notice="已保存方案，当前画面和游戏自启不变。";
                    SetMessage(notice,false);
                    sheet.DialogResult=false;
                }
                catch(Exception error)
                {
                    MessageBox.Show(sheet,error.Message,"无法保存显示方案",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            });
            save.Name="SaveDisplayPreset";
            save.ToolTip="仅记住这款游戏在所选屏幕上的显示方案。不会切换画面或更改游戏自启。";
            save.Margin=new Thickness(10,0,0,0);
            ((StackPanel)cancel.Parent).Children.Add(save);
            return save;
        }

        // Only the original screen can be replaced in one step. The preview
        // never changes it. All capabilities are read again after restoration.
        private sealed class SchemeChange
        {
            internal DisplayPreferences Preferences=new DisplayPreferences();
            internal string[] Previous=new string[0];
            internal string Size=ScreenMode.DefaultSize;
            internal ScreenMode.Mode[] Modes=new ScreenMode.Mode[0];
            internal bool Automatic;
            internal string Error;
            internal SwitchStretch Next;
            internal ScreenMode.Mode Target;

            internal static SchemeChange Preview(DisplayRecord record)
            {
                var plan=new SchemeChange();
                try
                {
                    var data=UserData.Current;
                    plan.Preferences=data.ReadDisplayPreferences();
                    plan.Previous=data.ReadStretch();
                    plan.Size=data.Resolution(record.Monitor);
                    plan.Automatic=record.Scale!=0;
                    try
                    {
                        plan.Modes=ScreenMode.ReplacementChoices(record.Monitor,record.Link,record.Original,record.Target);
                        if(!plan.Automatic)
                            plan.Automatic=NvidiaScale.ForDisplay(ScreenMode.RecoveryOutput(record.Monitor,record.Link)).Supported;
                    }
                    catch(InvalidOperationException)
                    {
                        // A disabled monitor may have no active Windows route.
                        // The fallback sizes are proposals, never driver modes.
                    }
                }
                catch(Exception) { plan.Error="无法核对常用设置，可先恢复显示。"; }
                return plan;
            }

            internal void BindRestoredScreen(DisplayRecord record)
            {
                var current=SwitchStretch.Load();
                if(current==null || !current.Preferences.SequenceEqual(Preferences) ||
                    !current.Previous.SequenceEqual(Previous))
                    throw new InvalidOperationException("常用方案或监视器已变化，请重新选择。");
                var monitor=current.Screens.SingleOrDefault(x=>String.Equals(x.Id,record.Monitor,StringComparison.OrdinalIgnoreCase));
                if(monitor==null) throw new InvalidOperationException("原监视器未就绪，请刷新后重试。");
                var display=ScreenMode.Probe(monitor.Id,Target.Resolution);
                if(display.IsTrial || !String.Equals(display.Link,record.Link,StringComparison.OrdinalIgnoreCase) ||
                    !display.OriginalMode.Matches(record.Original) || !display.TargetMode.Matches(Target))
                    throw new InvalidOperationException("新方案的分辨率、刷新率或屏幕连接有变化，请重新选择。");
                Next.Monitor=monitor;
                Next.Display=display;
                Next.Scale=NvidiaScale.ForDisplay(display.DeviceName);
                if(!Next.Scale.Supported && !Next.ManualApproved)
                    throw new InvalidOperationException("无法核对缩放，请手动确认后重试。");
            }
        }

        private Window RestoreSchemeWindow(DisplayRecord record,GameChoices games,SchemeChange change)
        {
            var rows=new StackPanel();
            var picker=SchemePicker(SchemeGames(games));
            picker.Items.Insert(0,new ComboBoxItem {Content="原生显示　"+record.Original.Caption});
            picker.SelectedIndex=0;
            rows.Children.Add(picker);
            var link=new CheckBox {Name="LinkStretch", Content="开启游戏拉伸", IsChecked=true,
                Foreground=Ink, Margin=new Thickness(0,10,0,4)};
            rows.Children.Add(link);
            Button save=null;
            GamePreset? proposal=null;
            var sizes=new ResolutionPicker { Previous=change.Size };
            StyleDisplayPickers(sizes.Box);
            rows.Children.Add(sizes.Box);
            var warning=Line("",Alert);
            warning.Name="RateWarning";
            rows.Children.Add(warning);
            var temporary=new CheckBox {Name="OnlyThisTime",Content="应用时仅本次生效",IsChecked=true,Foreground=Ink,Margin=new Thickness(0,8,0,0)};
            var manual=new CheckBox {Name="SwitchScaleApproval",Content="已手动设置全屏缩放",Foreground=Ink,Margin=new Thickness(0,8,0,0)};
            rows.Children.Add(temporary);
            rows.Children.Add(manual);
            var hint=Line("",Muted);
            hint.Margin=new Thickness(0,10,0,0);
            rows.Children.Add(hint);
            var note=Line("切换拉伸将临时禁用监视器。15 秒内未确认将回滚，重启前请恢复。",Alert);
            rows.Children.Add(note);
            return Sheet("显示方案","上次方案　"+DisplaySchemeCaption(record)+"　·　"+record.Target,rows,"恢复显示",
                delegate(Button ok) {
                    bool selecting=false;
                    Action render=delegate {
                        if(selecting) return;
                        var game=(picker.SelectedItem as ComboBoxItem).Tag as StartupOption;
                        bool replace=picker.SelectedIndex>0 && (game==null || link.IsChecked==true);
                        link.Visibility=save.Visibility=game!=null ? Visibility.Visible : Visibility.Collapsed;
                        save.IsEnabled=game!=null && change.Error==null && !String.IsNullOrEmpty(record.Monitor);
                        proposal=null;
                        ok.Content=replace ? "切换拉伸" : "恢复显示";
                        ok.IsEnabled=!replace;
                        change.Next=null;
                        sizes.Box.Visibility=note.Visibility=replace ? Visibility.Visible : Visibility.Collapsed;
                        temporary.Visibility=replace && game!=null ? Visibility.Visible : Visibility.Collapsed;
                        manual.Visibility=replace && !change.Automatic ? Visibility.Visible : Visibility.Collapsed;
                        warning.Visibility=Visibility.Collapsed;
                        hint.Text="恢复原监视器、分辨率、刷新率和工具改过的缩放。保留游戏配置。";
                        if(!replace)
                        {
                            if(save.IsEnabled)
                            {
                                string size=change.Preferences.Presets.FirstOrDefault(p=>p.Matches(game.PresetId,record.Monitor)).Size;
                                proposal=new GamePreset(game.PresetId,record.Monitor,size ?? change.Size,false,game.ManagedOn);
                                hint.Text="仅保存方案会记住原生显示，当前拉伸保持不变。点「恢复显示」才会恢复画面。";
                            }
                            return;
                        }
                        var item=sizes.Box.SelectedItem as ComboBoxItem;
                        if(item==null || change.Error!=null)
                        {
                            save.IsEnabled=false;
                            hint.Text=change.Error ?? "请为原监视器选择可用分辨率，或先恢复显示。";
                            return;
                        }
                        change.Target=(ScreenMode.Mode)item.Tag;
                        if(save.IsEnabled)
                            proposal=new GamePreset(game.PresetId,record.Monitor,change.Target.Resolution,true,game.ManagedOn);
                        bool lower=change.Target.Hz<record.Original.Hz;
                        warning.Visibility=lower || change.Modes.Length==0 ? Visibility.Visible : Visibility.Collapsed;
                        warning.Text=lower ? "刷新率将从 "+record.Original.Hz+" Hz 降至 "+change.Target.Hz+" Hz。" :
                            "当前无法枚举屏幕模式。恢复后仅在分辨率和刷新率完全匹配时应用。";
                        change.Next=new SwitchStretch { Selected=true,DisplayOnly=true,Temporary=game==null || temporary.IsChecked==true,
                            Game=game==null?null:game.PresetId,Title=game==null?null:game.Title,Start=game!=null && game.ManagedOn,
                            ManualApproved=!change.Automatic && manual.IsChecked==true,Preferences=change.Preferences,
                            Previous=change.Previous,Sizes=sizes };
                        ok.IsEnabled=change.Automatic || change.Next.ManualApproved;
                        hint.Text=(game==null ? "" : "仅保存不改画面。")+"切换时先恢复原屏幕，再核对并应用。"+
                            (change.Automatic?"请核对 NVIDIA 缩放覆盖选项。":"请先手动核对显示器全屏缩放。");
                    };
                    Action choose=delegate {
                        selecting=true;
                        try
                        {
                            manual.IsChecked=false;
                            temporary.IsChecked=true;
                            sizes.Box.Items.Clear();
                            if(picker.SelectedIndex>0)
                            {
                                var game=(picker.SelectedItem as ComboBoxItem).Tag as StartupOption;
                                var preset=game==null ? new GamePreset() : change.Preferences.Presets
                                    .FirstOrDefault(p=>p.Matches(game.PresetId,record.Monitor));
                                link.IsChecked=preset.Game==null || preset.Stretch;
                                var saved=preset.Size;
                                string favourite=saved ?? ResolutionPicker.Remembered(change.Preferences,record.Monitor);
                                string wanted=favourite ?? change.Size;
                                var modes=change.Modes;
                                if(modes.Length==0)
                                {
                                    modes=new[]{wanted,ScreenMode.DefaultSize,"1440x1080","1280x960",record.Target.Resolution}
                                        .Distinct().Where(s=>s!=record.Original.Resolution || s==ScreenMode.DefaultSize)
                                        .Select(s=>{
                                            var m=record.Original;
                                            var parts=s.Split('x');
                                            m.X=UInt32.Parse(parts[0]); m.Y=UInt32.Parse(parts[1]);
                                            return m;
                                        }).ToArray();
                                }
                                foreach(var mode in modes)
                                {
                                    var item=new ComboBoxItem {Tag=mode,Content=mode.Caption+(mode.Resolution==favourite ? " · 常用" :
                                        mode.Resolution==ScreenMode.DefaultSize ? " · 默认" : "")};
                                    sizes.Box.Items.Add(item);
                                    if(mode.Resolution==wanted) sizes.Box.SelectedItem=item;
                                }
                            }
                        }
                        finally { selecting=false; }
                        render();
                    };
                    picker.SelectionChanged+=delegate { choose(); };
                    sizes.Changed=render;
                    foreach(var flag in new[]{temporary,manual,link})
                    {
                        flag.Checked+=delegate { render(); };
                        flag.Unchecked+=delegate { render(); };
                    }
                    choose();
                },cancel=>save=PresetButton(cancel,change.Preferences,record,()=>proposal));
        }

        private static void RequireIdleForScheme()
        {
            var report=ComponentReport.Inspect();
            if(report.GameActive || report.GameUncertain)
                throw new InvalidOperationException("请先退出游戏和启动器，确认没有正在进行的对局。");
        }

        // Display-only selection has no access to the mode commit operation,
        // launch handlers, game startup editor or restart action.
        private Window SchemeWindow(SwitchStretch choice,GameChoices games)
        {
            var rows=new StackPanel();
            choice.DisplayOnly=true;
            choice.Temporary=true;
            choice.Selected=true;
            var options=SchemeGames(games);
            var picker=SchemePicker(options);
            var id=choice.Preferences.Presets.FirstOrDefault().Game;
            int first=Array.FindIndex(options,o=>o.PresetId==id);
            if(first<0) first=Array.FindIndex(options,o=>o.ManagedOn);
            if(first<0) first=0;
            picker.SelectedIndex=first;
            rows.Children.Add(picker);
            OfferStretch(rows,choice);
            Action select=delegate {
                var game=(picker.SelectedItem as ComboBoxItem).Tag as StartupOption;
                choice.Game=game==null?null:game.PresetId;
                choice.Title=game==null?null:game.Title;
                choice.Start=game!=null && game.ManagedOn;
                choice.SelectPreset(choice.Last(choice.Game));
            };
            picker.SelectionChanged+=delegate { select(); };
            select();
            return Sheet("显示方案","仅保存方案不改变画面。应用拉伸也不会切换模式或启动游戏。",rows,"应用拉伸",
                delegate(Button ok) {ok.Name="ApplyScheme"; choice.Bind(ok);},
                cancel=>choice.SaveButton=PresetButton(cancel,choice.Preferences,null,choice.Proposal));
        }

        private async Task ChooseDisplayScheme()
        {
            if(busy || closed || applying) return;
            SetBusy(true);
            bool exit=false;
            try
            {
                RefreshDisplayRecord();
                if(displayProblem!=null)
                {
                    RecoverySheet(null,displayProblem).ShowDialog();
                    return;
                }
                var games=await Task.Run(()=>GameChoices.Load());
                if(closed) return;
                SwitchStretch choice;
                SchemeChange replacement=null;
                var record=savedDisplay;
                if(record!=null)
                {
                    replacement=await Task.Run(()=>SchemeChange.Preview(record));
                    if(closed || RestoreSchemeWindow(record,games,replacement).ShowDialog()!=true) return;
                    choice=replacement.Next;
                    if(choice!=null && !await PrepareDisplayChange(Window)) return;
                    applying=true;
                    await Task.Run(delegate {
                        if(choice!=null) RequireIdleForScheme();
                        RecoverDisplay(record);
                    });
                    DisplayRecovered(record);
                    if(choice==null || RefreshDisplayRecord()) return;
                }
                else
                {
                    choice=await Task.Run(()=>SwitchStretch.Load());
                    if(closed) return;
                    if(choice==null)
                        throw new InvalidOperationException("请在已安装的工具中核对监视器和上次恢复记录。");
                    if(SchemeWindow(choice,games).ShowDialog()!=true) return;
                }
                applying=true;
                if(!choice.Selected)
                {
                    if(choice.HasPreset && !choice.Temporary)
                    {
                        await Task.Run(()=>choice.Save());
                        notice="已记住此游戏使用原生显示。";
                        SetMessage(notice,false);
                    }
                    return;
                }
                if(replacement==null && !await PrepareDisplayChange(Window)) return;
                SetMessage("正在核对显示方案…",false);
                Exception failure=null;
                try
                {
                    await Task.Run(delegate {
                        if(replacement!=null) replacement.BindRestoredScreen(record);
                        RequireIdleForScheme();
                        choice.Begin();
                    });
                    if(KeepDisplay(Window,choice.Description,false,false,false,true))
                    {
                        await Task.Run(()=>choice.Save());
                        exit=true;
                    }
                }
                catch(Exception e) { failure=e; }
                if(!exit)
                {
                    await Task.Run(()=>choice.Rollback());
                    SetMessage(record==null ? "已取消应用显示方案。" : "未应用新方案，已恢复原显示设置。",false);
                    if(failure!=null) throw failure;
                }
            }
            catch(Exception error)
            {
                if(!closed) MessageBox.Show(Window,error.Message,"请核对显示方案",
                    MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally
            {
                applying=false;
                if(!closed)
                {
                    RefreshDisplayRecord();
                    SetBusy(false);
                    if(exit) Window.Close();
                }
            }
        }
    }
}
