using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private string loginGame;
        private Action loginTicket;

        internal void PrepareStretchLogin(string id,Action ticket)
        {
            loginGame=id;
            loginTicket=ticket;
            Window.ShowActivated=false;
            Window.ShowInTaskbar=false;
            Window.Opacity=0;
        }

        private async Task RunStretchLogin()
        {
            try
            {
                if(DisplayRecord.Read()!=null)
                    throw new InvalidOperationException("上次保留的拉伸还未恢复。请打开工具，点「恢复显示设置」后再启动游戏。");
                var session=await Task.Run(()=>LoginStretchSession.Check(loginGame,loginTicket));
                if(!closed) StretchSheet(null,session).ShowDialog();
            }
            catch(Exception e)
            {
                if(!closed) MessageBox.Show(Window,e.Message,"本次登录未开启 4:3",MessageBoxButton.OK,MessageBoxImage.Information);
            }
            finally
            {
                LoginBridge.Cancel(loginTicket);
                if(!closed) Window.Close();
            }
        }

        private void AddLoginStretch(WrapPanel filters,Window sheet,List<StartupOption> entries)
        {
            string[] saved=new string[0];
            bool corrupt=false;
            if(InstallLocation.IsInstalled)
            {
                try { saved=UserData.Current.ReadStretch(); }
                catch(Exception) { corrupt=true; }
            }
            var match=saved.Length==2 ? entries.FirstOrDefault(x=>LoginStretchSession.Key(x)==saved[0]) : null;
            bool atSwitch=saved.Length==2 && saved[0]=="switch";
            string caption=corrupt ? "需检查" : atSwitch?"切换时":match!=null ? "已开启" : saved.Length==0 ? "关闭" : "暂停";
            var button=Command("自启拉伸 · "+caption,delegate {
                try
                {
                    StartupOption game=null;
                    MonitorItem screen=null;
                    string resolution=null;
                    var settings=LoginOptions(entries,saved,(g,m,size)=>{ game=g;screen=m;resolution=size; });
                    settings.Owner=sheet;
                    if(settings.ShowDialog()!=true || closed) return;
                    Engine.WithLock(delegate {
                        if(!corrupt && !UserData.Current.ReadStretch().SequenceEqual(saved))
                            throw new InvalidOperationException("联动设置已变化，请重新确认。");
                        if(game==null)
                        {
                            if(screen!=null && atSwitch)
                            {
                                if(ScreenMode.Probe(screen.Id,resolution).IsTrial)
                                    throw new InvalidOperationException("切换时拉伸需要可保存的分辨率。");
                                UserData.Current.WriteStretch("switch",screen.Id,resolution);
                            }
                            else UserData.Current.WriteStretch(null,null);
                            return;
                        }
                        string id=LoginStretchSession.Key(game);
                        var current=GameStartup.Scan().SingleOrDefault(x=>LoginStretchSession.Key(x)==id);
                        if(id==null || current==null ||
                            !String.Equals(current.Game.Root,game.Game.Root,StringComparison.OrdinalIgnoreCase) ||
                            !String.Equals(current.Game.Launcher,game.Game.Launcher,StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("游戏或自启项已变化，请重新扫描。");
                        if(screen==null || !MonitorDevice.List().Any(x=>x.Problem==0 && x.Id==screen.Id))
                            throw new InvalidOperationException("目标监视器已变化，请重新选择。");
                        ScreenMode.Probe(screen.Id,resolution);
                        UserData.Current.WriteStretch(id,screen.Id,resolution);
                    });
                    reloadGames=true;
                    sheet.Close();
                }
                catch(Exception e)
                {
                    MessageBox.Show(sheet,e.Message,"自启拉伸未保存",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            });
            button.Name="GameStretch";
            button.Padding=new Thickness(10,4,10,4);
            button.Margin=new Thickness(8,0,0,4);
            button.IsEnabled=InstallLocation.IsInstalled;
            if(match!=null) button.Foreground=Accent;
            button.ToolTip=match!=null ? match.Title+" · 仅在这款游戏随 ACE 模式登录打开时开启 4:3" :
                "选择一款已经通过本工具开启自启的游戏，登录时联动 4:3 拉伸。";
            filters.Children.Add(button);
        }

        private Window LoginOptions(List<StartupOption> entries,string[] saved,Action<StartupOption,MonitorItem,string> capture)
        {
            var body=new StackPanel();
            var enable=new CheckBox { Content="游戏自启时开启 4:3 拉伸", IsChecked=saved.Length==2,
                Foreground=Ink,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,2,0,10) };
            body.Children.Add(enable);
            var games=new ComboBox { MinHeight=34,Padding=new Thickness(8,5,8,5),Margin=new Thickness(0,3,0,9) };
            var displays=new ComboBox { MinHeight=34,Padding=new Thickness(8,5,8,5),Margin=new Thickness(0,3,0,9) };
            body.Children.Add(Line("自启游戏",Muted));
            body.Children.Add(games);
            body.Children.Add(Line("目标监视器",Muted));
            body.Children.Add(displays);
            var sizes=new ResolutionPicker();
            StyleDisplayPickers(games,displays,sizes.Box);
            body.Children.Add(sizes.Box);
            var status=Line("",Muted);
            body.Children.Add(status);
            var note=Line("登录时请通过 Windows 授权。15 秒内未确认画面，将恢复显示设置并跳过该游戏。",Muted);
            note.Margin=new Thickness(0,9,0,0);
            body.Children.Add(note);
            var eligible=entries.Where(x=>LoginStretchSession.Key(x)!=null).ToArray();
            bool atSwitch=saved.Length==2 && saved[0]=="switch";
            if(atSwitch)
            {
                enable.Content="应用 ACE 模式时开启 4:3 拉伸";
                var standalone=new ComboBoxItem {Content="切换到 ACE 时拉伸"};
                games.Items.Add(standalone);
                games.SelectedItem=standalone;
            }
            foreach(var g in eligible)
            {
                var entry=new ComboBoxItem { Tag=g, Content=g.Title,ToolTip=g.Game.Root };
                games.Items.Add(entry);
                if(saved.Length==2 && saved[0]==LoginStretchSession.Key(g)) games.SelectedItem=entry;
            }
            if(saved.Length==0 && games.Items.Count==1) games.SelectedIndex=0;
            string error=null;
            try
            {
                var screens=MonitorDevice.List().Where(x=>x.Problem==0).ToArray();
                foreach(var m in screens)
                {
                    string suffix=screens.Length==1 ? "" : " · "+m.Id.Substring(Math.Max(0,m.Id.Length-8));
                    var entry=new ComboBoxItem { Tag=m,Content=m.Name+suffix,ToolTip=m.Id };
                    displays.Items.Add(entry);
                    if(saved.Length==2 && String.Equals(m.Id,saved[1],StringComparison.OrdinalIgnoreCase))
                        displays.SelectedItem=entry;
                }
                if(saved.Length==0 && screens.Length==1) displays.SelectedIndex=0;
            }
            catch(Exception e) { error=e.Message; }
            Button save=null;
            var dialog=Sheet("自启拉伸","仅在 ACE 模式就绪时生效。每次可关联一款已开启自启的游戏。",body,"保存",b=>save=b);
            NameScope.SetNameScope(dialog,new NameScope());
            dialog.RegisterName("LoginOptIn",enable);
            dialog.RegisterName("LoginGame",games);
            dialog.RegisterName("LoginScreen",displays);
            dialog.RegisterName("StretchResolution",sizes.Box);
            dialog.RegisterName("LoginSave",save);
            dialog.RegisterName("LoginStatus",status);
            System.Windows.Automation.AutomationProperties.SetName(games,"自启游戏");
            System.Windows.Automation.AutomationProperties.SetName(displays,"目标监视器");
            Action render=delegate {
                bool on=enable.IsChecked==true;
                string resolution=null;
                sizes.Box.Visibility=Visibility.Collapsed;
                games.IsEnabled=displays.IsEnabled=on;
                note.Text=atSwitch && games.SelectedIndex==0 ? "切换到 ACE 时才会更改画面。保存后不改变当前显示。" :
                    "登录时请通过 Windows 授权。15 秒内未确认画面，将恢复显示设置并跳过该游戏。";
                var g=games.SelectedItem==null ? null : (StartupOption)((ComboBoxItem)games.SelectedItem).Tag;
                var m=displays.SelectedItem==null ? null : (MonitorItem)((ComboBoxItem)displays.SelectedItem).Tag;
                save.IsEnabled=!on;
                status.Foreground=Muted;
                if(eligible.Length==0 && !atSwitch) status.Text="请先在「游戏自启」里为一款可独立启动的游戏开启自启。";
                else if(!on) status.Text="已关闭。保存后按原方式自启，不改变分辨率。";
                else if(g==null && !(atSwitch && games.SelectedIndex==0)) status.Text="请选择游戏。已停用、共享或重复的自启项不能联动。";
                else if(error!=null || m==null) status.Text=error??"请连接并选择对应的监视器。";
                else
                {
                    try
                    {
                        var display=sizes.Resolve(m.Id,true);
                        if(atSwitch && games.SelectedIndex==0 && display.IsTrial)
                            throw new InvalidOperationException("切换时拉伸需要可保存的分辨率。");
                        resolution=display.TargetMode.Resolution;
                        bool auto=NvidiaScale.ForDisplay(display.DeviceName).Supported;
                        status.Foreground=Accent;
                        status.Text=atSwitch && games.SelectedIndex==0 ? display.Description+"  ·  将在切换时再次确认" : display.Description+(auto?"  ·  显示器全屏缩放":"  ·  需手动核对缩放")+
                            (display.IsTrial?"\n临时试用需要保留窗口。":"\n确认后自动退出，用完重新打开工具恢复。");
                        save.IsEnabled=true;
                    }
                    catch(Exception e) { status.Text=e.Message;status.Foreground=Alert; }
                }
                if(capture!=null) capture(on?g:null,on?m:null,resolution);
            };
            sizes.Changed=render;
            enable.Checked+=delegate { render(); };
            enable.Unchecked+=delegate { render(); };
            games.SelectionChanged+=delegate { render(); };
            displays.SelectionChanged+=delegate { render(); };
            render();
            return dialog;
        }
    }
}
