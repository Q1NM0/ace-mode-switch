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
            return String.IsNullOrEmpty(record.Scheme) ? "游戏拉伸" : record.Scheme+" 4:3";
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

        // Restoring is an explicit, independent step. Only after it succeeds may
        // a fresh preflight be run against the re-enabled original display.
        private Window RestoreSchemeWindow(DisplayRecord record,GameChoices games,Action<string> next)
        {
            var rows=new StackPanel();
            var picker=SchemePicker(SchemeGames(games));
            picker.Items.Insert(0,new ComboBoxItem {Content="原生显示　"+record.Original});
            picker.SelectedIndex=0;
            rows.Children.Add(picker);
            var hint=Line("",Muted);
            hint.Margin=new Thickness(0,10,0,0);
            rows.Children.Add(hint);
            return Sheet("显示方案","上次方案　"+DisplaySchemeCaption(record)+"　·　"+record.Target,rows,"恢复显示",
                delegate(Button ok) {
                    Action changed=delegate {
                        var option=(picker.SelectedItem as ComboBoxItem).Tag as StartupOption;
                        bool more=picker.SelectedIndex>0;
                        next(!more?null:option==null ? "" : option.PresetId);
                        ok.Content=more ? "恢复并继续" : "恢复显示";
                        hint.Text=more ?
                            "先恢复原屏幕，随后核对新方案。取消下一步时将保留恢复后的画面。" :
                            "恢复原监视器、分辨率、刷新率和工具改过的缩放。保留游戏配置。";
                    };
                    picker.SelectionChanged+=delegate { changed(); };
                    changed();
                });
        }

        // Display-only selection has no access to the mode commit operation,
        // launch handlers, game startup editor or restart action.
        private Window SchemeWindow(SwitchStretch choice,GameChoices games,string requested=null)
        {
            var rows=new StackPanel();
            choice.DisplayOnly=true;
            choice.Temporary=true;
            choice.Selected=true;
            var options=SchemeGames(games);
            var picker=SchemePicker(options);
            var id=requested ?? choice.Preferences.Presets.FirstOrDefault().Game;
            int first=Array.FindIndex(options,o=>o.PresetId==id);
            if(first<0 && requested==null) first=Array.FindIndex(options,o=>o.ManagedOn);
            if(first<0) first=requested==null && options.Length>0 ? 0 : options.Length;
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
            return Sheet("显示方案","仅调整画面。不会切换模式、启动游戏或重启电脑。",rows,"应用拉伸",
                delegate(Button ok) {ok.Name="ApplyScheme"; choice.Bind(ok);});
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
                string requested=null;
                var record=savedDisplay;
                if(record!=null)
                {
                    if(RestoreSchemeWindow(record,games,x=>requested=x).ShowDialog()!=true) return;
                    applying=true;
                    await Task.Run(()=>RecoverDisplay(record));
                    DisplayRecovered(record);
                    applying=false;
                    if(requested==null || RefreshDisplayRecord()) return;
                }
                var choice=await Task.Run(()=>SwitchStretch.Load());
                if(closed) return;
                if(choice==null)
                    throw new InvalidOperationException("请在已安装的工具中核对监视器和上次恢复记录。");
                if(SchemeWindow(choice,games,requested).ShowDialog()!=true) return;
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
                SetMessage("正在核对显示方案…",false);
                Exception failure=null;
                try
                {
                    await Task.Run(delegate {
                        var report=ComponentReport.Inspect();
                        if(report.GameActive || report.GameUncertain)
                            throw new InvalidOperationException("请先退出游戏和启动器，确认没有正在进行的对局。");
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
                    SetMessage("已取消应用显示方案。",false);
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
