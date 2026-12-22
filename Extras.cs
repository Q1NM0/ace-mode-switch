using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private Forms.NotifyIcon tray;
        private Forms.ContextMenuStrip menu;
        private System.Drawing.Icon icon;
        private const string ProductId = "{41000FAC-0D28-4C1D-A4FE-50F30D25A1BB}";
        private Forms.ToolStripItem trayUpdates;
        private bool trayLaunch;
        private TrayTone iconTone;
        private DateTime lastTrayProbe;
        private void UpdateTrayIcon(TrayTone tone)
        {
            if (tray == null || (icon != null && iconTone == tone)) return;
            System.Drawing.Icon next = null;
            try
            {
                next = TrayArtwork.Create(tone);
                tray.Icon = next;
                var old = icon;
                icon = next;
                next = null;
                iconTone = tone;
                if (old != null) old.Dispose();
            }
            catch (Exception) { if (next != null) next.Dispose(); }
        }

        internal void EnableTray(bool visible = true)
        {
            if (closed || tray != null) return;
            try
            {
                iconTone = CurrentTone;
                icon = TrayArtwork.Create(iconTone);
                menu = new Forms.ContextMenuStrip();
                menu.Items.Add("打开 ACE 模式切换", null, delegate { ShowExisting(); });
                menu.Items.Add(new Forms.ToolStripSeparator());
                foreach (var option in new[] { Mode.Daily, Mode.Ace })
                {
                    Mode target = option;
                    menu.Items.Add("切换到" + Engine.Name(target) + "…",null,async delegate {
                        if (!BringBack()) return;
                        await RefreshView();
                        if (closed || busy || state == null) return;
                        (target == Mode.Daily ? daily : china).IsChecked = true;
                        await ApplySelected();
                    });
                }
                menu.Items.Add("游戏自启…",null,async delegate { if (BringBack()) await Games(); });
                menu.Items.Add("故障诊断…",null,async delegate { if (BringBack()) await Diagnose(); });
                menu.Items.Add("备份中心…",null,delegate { if (BringBack()) ShowBackupCenter(); });
                trayUpdates = menu.Items.Add("检查更新…",null,delegate { if (BringBack()) ShowUpdates(); });
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("退出",null,delegate { if (!busy && Window.IsEnabled && !Window.OwnedWindows.Cast<Window>().Any()) Window.Close(); });
                tray = new Forms.NotifyIcon { Icon = icon, Text = "ACE 模式切换", ContextMenuStrip = menu, Visible = visible };
                tray.DoubleClick += delegate { ShowExisting(); };
                tray.MouseMove += async delegate {
                    if (closed || busy || Window.IsVisible || Window.OwnedWindows.Count > 0 ||
                        DateTime.UtcNow - lastTrayProbe < TimeSpan.FromMinutes(1) ||
                        (state != null && DateTime.Now - state.Checked < TimeSpan.FromMinutes(1))) return;
                    lastTrayProbe = DateTime.UtcNow;
                    // Keep the menu responsive while the pointer is over the icon.
                    // A foreground operation or a newer reading always wins.
                    var previous = state;
                    Snapshot next = null;
                    Exception failure = null;
                    try { next = await Task.Run(() => Engine.Inspect()); }
                    catch (Exception e) { failure = e; }
                    if (closed || busy || Window.IsVisible || Window.OwnedWindows.Count > 0 ||
                        tray == null || state != previous) return;
                    SetBusy(true);
                    try
                    {
                        notice = null;
                        if (failure == null) Display(next); else DisplayError(failure);
                    }
                    finally { SetBusy(false); }
                };
                RefreshTrayCaption();
            }
            catch (Exception) { DisposeTray(); }
        }
        internal void PrepareTrayLaunch()
        {
            if (tray == null) return;
            trayLaunch = true;
            Window.ShowActivated = false;
            Window.ShowInTaskbar = false;
            Window.Opacity = 0;
            EventHandler firstRender = null;
            firstRender = delegate {
                Window.ContentRendered -= firstRender;
                if (!trayLaunch || closed) return;
                Window.Hide();
                ResetTrayLaunch();
            };
            Window.ContentRendered += firstRender;
        }
        private void ResetTrayLaunch()
        {
            if (!trayLaunch) return;
            trayLaunch = false;
            Window.ShowActivated = true;
            Window.ShowInTaskbar = true;
            Window.Opacity = 1;
        }
        internal async void ShowExisting()
        {
            if (BringBack() && (state == null || DateTime.Now - state.Checked > TimeSpan.FromSeconds(30)))
                await RefreshView();
        }
        private bool BringBack()
        {
            if (closed) return false;
            ResetTrayLaunch();
            if (!Window.IsVisible) Window.Show();
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            // The tray belongs to one explicit hide, never to the next minimize.
            if (tray != null) DisposeTray();
            var child = Window.OwnedWindows.Cast<Window>().LastOrDefault(d => d.IsVisible);
            if (child != null) { child.Activate(); return false; }
            Window.Activate();
            return !busy && Window.IsEnabled;
        }
        private void ToTray()
        {
            if (busy || closed) return;
            EnableTray();
            if (tray == null) { SetMessage("无法创建托盘图标，已保留主窗口。",true); return; }
            Window.Hide();
        }
        private void DisposeTray()
        {
            trayUpdates = null;
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
            if (menu != null) { menu.Dispose(); menu = null; }
            if (icon != null) { icon.Dispose(); icon = null; }
        }
        private Button Command(string text, Action action, bool primary = false)
        {
            var button = new Button { Content = text, Style = (Style)Window.FindResource(typeof(Button)), MinHeight = 33,
                Padding = new Thickness(12,6,12,6), HorizontalAlignment = HorizontalAlignment.Left };
            if (primary)
            {
                button.Background = button.BorderBrush = ColorOf("#00796F");
                button.Tag = "Primary";
                button.Foreground = Brushes.White;
            }
            button.Click += delegate { action(); };
            return button;
        }
        private TextBlock Line(string text,Brush color,bool bold = false)
        {
            return new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = color,
                FontSize = bold ? 16 : 13, LineHeight = bold ? 25 : 21,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal };
        }
        private void History()
        {
            var rows = new StackPanel();
            var items = Activity.Read();
            if (items.Length == 0) Note(rows,"还没有记录。完成切换、自启设置或登录核对后，结果会显示在这里。",false);
            foreach (var item in items)
            {
                var parts = item.Split(new[] {'　'},3);
                if (parts.Length != 3) continue;
                var block = new StackPanel { Margin = new Thickness(0,8,0,10) };
                block.Children.Add(Line(parts[0]+"    "+parts[1],Muted));
                block.Children.Add(Line(parts[2],parts[1].Contains("失败") ? Alert : Ink));
                rows.Children.Add(new Border { Child = block, BorderBrush = Divider, BorderThickness = new Thickness(0,0,0,1) });
            }
            var panel = Sheet("操作历史","只保存在本机当前账户，最多保留最近 30 条。",rows,null);
            if (items.Length > 0)
            {
                var clear = Command("清空历史…",delegate {
                    if (MessageBox.Show(panel,"清空本账户的操作历史吗？配置备份会保留。","清空历史",
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    try { Activity.Clear(); panel.Close(); }
                    catch (Exception e) { MessageBox.Show(panel,e.Message,"未能清空"); }
                });
                clear.Margin = new Thickness(0,13,0,0);
                rows.Children.Insert(0,clear);
            }
            panel.ShowDialog();
        }
        // A single-game preset proposes one login choice and its remembered
        // display options. Custom keeps the original multi-game editor available.
        private bool OfferGamePreset(StackPanel rows,GameChoices games,SwitchStretch stretch)
        {
            if(games==null || stretch==null) return false;
            var options=games.Items.Where(o=>o.PresetId!=null).ToArray();
            if(options.Length==0) return false;
            var selected=options.Where(o=>o.ManagedOn).ToArray();
            var initial=selected.Length==1 ? selected[0] : null;
            if(selected.Length==0)
            {
                var last=stretch.Preferences.Presets.FirstOrDefault();
                initial=options.FirstOrDefault(o=>o.PresetId==last.Game && !last.Start);
                if(initial==null && options.Length==1) initial=options[0];
            }
            var body=new StackPanel();
            var header=new DockPanel { LastChildFill=true };
            var caption=Line("游戏配置",Ink,true);
            caption.VerticalAlignment=VerticalAlignment.Center;
            caption.Margin=new Thickness(0,0,14,0);
            header.Children.Add(caption);
            var picker=new ComboBox { Name="SwitchProfile", MinHeight=34, MaxDropDownHeight=260,
                ToolTip="选择单款游戏，或选「自定义」保留多选。确认应用后才保存。" };
            StyleDisplayPickers(picker);
            System.Windows.Automation.AutomationProperties.SetName(picker,"游戏配置");
            picker.Items.Add(new ComboBoxItem { Content="自定义 · 多选或不启动" });
            foreach(var option in options)
                picker.Items.Add(new ComboBoxItem { Content=option.Title, Tag=option, ToolTip=option.Title });
            picker.SelectedIndex=Array.IndexOf(options,initial)+1;
            var start=new CheckBox { Name="SwitchGameSelected",Content="登录后启动", Foreground=Ink,
                VerticalAlignment=VerticalAlignment.Center, VerticalContentAlignment=VerticalAlignment.Center,
                Margin=new Thickness(12,0,0,0) };
            DockPanel.SetDock(start,Dock.Right);
            header.Children.Add(start);
            header.Children.Add(picker);
            body.Children.Add(header);
            var manual=new StackPanel();
            body.Children.Add(manual);
            var info=Line("",Muted);
            info.Margin=new Thickness(0,6,0,0);
            body.Children.Add(info);
            var native=new StackPanel();
            body.Children.Add(native);
            rows.Children.Insert(0,body);

            StartupOption active=null;
            Action chooseStartup=delegate {
                if(active==null) return;
                stretch.Start=start.IsChecked==true;
                foreach(var item in options) games.Select(item,item==active && stretch.Start);
                var removed=selected.Where(o=>o!=active).Select(o=>o.Title).ToArray();
                info.Text=removed.Length==0 ? "确认后保存登录选择，可单独临时调整拉伸。" :
                    "同时取消本工具的其他自启选择　"+String.Join("、",removed);
                info.Foreground=removed.Length==0 ? Muted : Alert;
                native.Children.Clear();
                foreach(var item in games.Items.Where(o=>o.VendorTotal!=0))
                    Note(native,item.Title+" · "+item.NoticeFor(options.Contains(item) ? item==active && stretch.Start : item.ManagedOn),true);
            };
            Action<bool> chooseGame=delegate(bool first) {
                active=picker.SelectedItem==null ? null : ((ComboBoxItem)picker.SelectedItem).Tag as StartupOption;
                stretch.Game=active==null ? null : active.PresetId;
                stretch.Title=active==null ? null : active.Title;
                manual.Children.Clear();
                native.Children.Clear();
                start.Visibility=info.Visibility=active==null ? Visibility.Collapsed : Visibility.Visible;
                var preset=stretch.Last(stretch.Game);
                if(active==null)
                {
                    foreach(var item in options) games.Select(item,item.ManagedOn);
                    OfferGames(manual,games,Mode.Ace);
                }
                else
                {
                    // Opening the dialog always respects actual startup settings.
                    // Only a deliberate profile selection can recall a previous one.
                    start.IsChecked=first ? active.ManagedOn : preset.Game!=null ? preset.Start : active.ManagedOn;
                    chooseStartup();
                }
                // Recall this screen's saved display choice independently of the
                // current login setting. Never substitute another monitor.
                if(!first || (preset.Game!=null && stretch.Screens.Any(m=>
                    String.Equals(m.Id,preset.Monitor,StringComparison.OrdinalIgnoreCase))))
                    stretch.SelectPreset(preset);
            };
            chooseGame(true);
            picker.SelectionChanged+=delegate { chooseGame(false); };
            start.Checked+=delegate { chooseStartup(); };
            start.Unchecked+=delegate { chooseStartup(); };
            return true;
        }
        private void OfferGames(StackPanel rows,GameChoices games,Mode target)
        {
            if(games==null)
            {
                Note(rows,"未能扫描游戏，保留原有自启选择。",true);
                return;
            }
            int count=0;
            StackPanel more=null;
            foreach(var item in games.Items.OrderByDescending(o=>o.VendorTotal!=0).ThenByDescending(o=>o.ManagedOn))
            {
                var option=item;
                if(target==Mode.Daily || !option.Available)
                {
                    if(option.VendorTotal!=0) Note(rows,option.Title+" · "+option.NoticeFor(target==Mode.Ace && option.ManagedOn),true);
                    continue;
                }
                var container=rows;
                if(count>=3 && !option.ManagedOn && option.VendorTotal==0)
                {
                    if(more==null)
                    {
                        more=new StackPanel();
                        rows.Children.Add(new Expander { Header="更多游戏", Content=more, Foreground=Ink,
                            Margin=new Thickness(0,6,0,0) });
                    }
                    container=more;
                }
                string caption="登录后启动"+option.Title;
                var check=new CheckBox { Name="SwitchGame"+count++, IsChecked=option.ManagedOn,
                    Content=Line(caption,Ink), Foreground=Ink, HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    VerticalContentAlignment=VerticalAlignment.Center, Margin=new Thickness(0,8,0,0),
                    ToolTip="随本次切换保存，日常模式暂停。仅更改本工具的选择。" };
                System.Windows.Automation.AutomationProperties.SetName(check,caption);
                container.Children.Add(check);
                TextBlock warning=null;
                if(option.VendorTotal!=0)
                {
                    warning=Line(option.VendorNotice,Alert);
                    warning.Margin=new Thickness(18,1,0,0);
                    container.Children.Add(warning);
                }
                RoutedEventHandler changed=delegate {
                    bool enabled=check.IsChecked==true;
                    games.Select(option,enabled);
                    if(warning!=null) warning.Text=option.NoticeFor(enabled);
                };
                check.Checked+=changed;
                check.Unchecked+=changed;
            }
        }
        private StartupOption picked;
        private bool reloadGames;
        private string gameFolder, gameSearch = "";
        private int gameFilter;
        private void ShowStartupSources(Window sheet,Panel panel,StartupOption option)
        {
            foreach(var group in option.Sources.GroupBy(x=>x.Manager))
            {
                StartupManager target=group.Key;
                string where=target==StartupManager.Tasks ? "任务计划程序" :
                    target==StartupManager.Logins ? "任务管理器的「启动应用」" :
                    target==StartupManager.CommonFolder ? "公共启动文件夹" : "个人启动文件夹";
                var row=new DockPanel { Margin=new Thickness(0,8,0,0) };
                var open=Command("前往管理",delegate {
                    try
                    {
                        using(Process process=Process.Start(StartupSource.Management(target)))
                            if(process==null) throw new InvalidOperationException();
                    }
                    catch(Exception)
                    {
                        MessageBox.Show(sheet,"请在 Windows 中手动打开"+where+"，核对列出的名称。","未能打开管理入口",
                            MessageBoxButton.OK,MessageBoxImage.Information);
                    }
                });
                open.ToolTip="打开"+where+"。请按名称核对，修改后点「重新扫描」。";
                System.Windows.Automation.AutomationProperties.SetName(open,"前往管理 · "+where);
                open.Margin=new Thickness(10,0,0,0);
                open.VerticalAlignment=VerticalAlignment.Top;
                DockPanel.SetDock(open,Dock.Right);
                row.Children.Add(open);
                var names=Line(String.Join("\n",group.Select(x=>x.Type+"　"+x.Name)),Ink);
                names.VerticalAlignment=VerticalAlignment.Center;
                row.Children.Add(names);
                panel.Children.Add(row);
            }
        }
        private Window GamesWindow(List<StartupOption> entries)
        {
            var body = new StackPanel();
            var countText = "检测到 " + entries.Count(x => x.Game != null) + " 款游戏";
            var sheet = Sheet("游戏自启",countText + "　·　通过本工具开启的游戏只在 ACE 模式下随登录打开。",body,null);
            sheet.Width = Math.Min(SystemParameters.WorkArea.Width,665);
            var controls = new StackPanel();
            var searchLine = new DockPanel();
            var tools = new WrapPanel();
            var rescan = Command("重新扫描",delegate { reloadGames = true; sheet.Close(); });
            rescan.Margin = new Thickness(0,0,8,0);
            tools.Children.Add(rescan);
            tools.Children.Add(Command("选择游戏目录…",delegate {
                using (var picker = new Forms.FolderBrowserDialog { Description = "选择要补查的游戏根目录", ShowNewFolderButton = false })
                {
                    if (picker.ShowDialog(new OwnerHandle(sheet)) != Forms.DialogResult.OK || closed) return;
                    gameFolder = picker.SelectedPath;
                    reloadGames = true;
                    sheet.Close();
                }
            }));
            if (sheet.Width >= 570)
            {
                tools.Margin = new Thickness(12,0,0,0);
                DockPanel.SetDock(tools,Dock.Right);
                searchLine.Children.Add(tools);
            }
            var query = new TextBox {
                Name = "GameSearch", Text = gameSearch, MaxLength = 260, Foreground = Ink, CaretBrush = Ink,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center, FontSize = 14, ToolTip = "按游戏名或路径搜索 (Ctrl+F)"
            };
            System.Windows.Automation.AutomationProperties.SetName(query,"按游戏名或路径搜索");
            var hint = Line("搜索游戏名或路径",Muted);
            hint.IsHitTestVisible = false;
            hint.VerticalAlignment = VerticalAlignment.Center;
            hint.Margin = new Thickness(2,0,0,0);
            var input = new Grid();
            input.Children.Add(query);
            input.Children.Add(hint);
            var searchBox = new Border {
                Child = input, Background = ColorOf("White"), BorderBrush = ColorOf("#CBD7DF"),
                CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), MinHeight = 34,
                Padding = new Thickness(9,3,9,3)
            };
            query.IsKeyboardFocusWithinChanged += delegate {
                searchBox.BorderBrush = query.IsKeyboardFocusWithin ? Accent : ColorOf("#CBD7DF");
            };
            searchLine.Children.Add(searchBox);
            controls.Children.Add(searchLine);
            if (sheet.Width < 570) { tools.Margin = new Thickness(0,8,0,0); controls.Children.Add(tools); }
            var filters = new WrapPanel { Margin = new Thickness(0,10,0,4) };
            var labels = new[] { "全部", "已开启", "待处理" };
            var names = new[] { "GameAll", "GameEnabled", "GamePending" };
            var buttons = new Button[labels.Length];
            Action update = null;
            for (int i = 0; i < buttons.Length; i++)
            {
                int index = i;
                var button = Command(labels[i],delegate { gameFilter = index; update(); });
                button.Name = names[i];
                button.Margin = new Thickness(0,0,8,4);
                button.Padding = new Thickness(12,4,12,4);
                buttons[i] = button;
                filters.Children.Add(button);
            }
            buttons[2].ToolTip = "包含旧记录、重复自启或暂时无法管理的项目";
            var clear = Command("清空筛选",delegate {
                gameFilter = 0;
                if (query.Text.Length == 0) update(); else query.Clear();
                query.Focus();
            });
            clear.Name = "GameClear";
            clear.Padding = new Thickness(10,4,10,4);
            clear.BorderBrush = Brushes.Transparent;
            filters.Children.Add(clear);
            AddLoginStretch(filters,sheet,entries);
            controls.Children.Add(filters);
            var page = (DockPanel)sheet.Content;
            var scroll = page.Children.OfType<ScrollViewer>().Single();
            if (sheet.MaxHeight >= 520 && sheet.Width >= 570)
            {
                // Keep the filters accessible while scrolling a long list.
                DockPanel.SetDock(controls,Dock.Top);
                page.Children.Insert(page.Children.IndexOf(scroll),controls);
            }
            else body.Children.Add(controls);
            var empty = Line("",Muted);
            empty.Name = "GameEmpty";
            empty.Margin = new Thickness(0,16,0,16);
            body.Children.Add(empty);
            var cards = new List<Border>();
            var pending = new List<bool>();
            foreach (var item in entries)
            {
                var option = item;
                bool needsAttention = option.Game == null || !option.Available || option.Change.Issues.Count > 0 ||
                    option.Shared || option.VendorTotal!=0;
                pending.Add(needsAttention);
                var panel = new StackPanel();
                var head = new DockPanel();
                string caption = option.Game == null ? "移除旧记录…" : option.Enabled ? "关闭自启…" : "开启自启…";
                var toggle = Command(caption,delegate {
                    if (closed || !option.Available) return;
                    var list = new StackPanel();
                    foreach (var e in option.Change.Edits) Row(list,e.Slot.Label,e.Change,Accent);
                    if (option.OtherSources.Length!=0) Note(list,option.NoticeFor(!option.Enabled)+" 此操作不会更改计划任务或启动文件夹。",true);
                    if (option.NativeOn) Note(list,"此操作会关闭原有启动器的 Windows 自启许可，保留厂商命令。",true);
                    if (option.Change.Edits.Any(e => e.Slot.Hive == RegistryHive.LocalMachine))
                        Note(list,"其中包含全机自启许可，其他 Windows 账户也会受影响。",true);
                    bool closing = option.Enabled || option.Game == null;
                    Note(list,closing ? "仅更改登录启动项，已经运行的游戏不会关闭。" :
                        "只在 ACE 模式登录时打开，经验证后通过官方入口启动。当前不会打开游戏或切换模式。",false);
                    var confirmation = Sheet(option.Title,"请核对自启变更，保存后在下次登录时生效。",list,
                        option.Game == null ? "确认移除" : closing ? "确认关闭" : "确认开启");
                    confirmation.Owner = sheet;
                    if (confirmation.ShowDialog() != true || closed) return;
                    picked = option;
                    sheet.Close();
                }, !option.Enabled && option.Available);
                toggle.IsEnabled = option.Available;
                toggle.VerticalAlignment = VerticalAlignment.Top;
                toggle.Margin = new Thickness(16,1,0,0);
                DockPanel.SetDock(toggle,Dock.Right);
                head.Children.Add(toggle);
                var titleBlock = new StackPanel();
                titleBlock.Children.Add(Line(option.Title,Ink,true));
                titleBlock.Children.Add(Line(option.OtherSources.Length!=0 && !option.Enabled && option.Game!=null && !option.Shared ?
                    "本工具未安排自启" : option.Description,needsAttention ? Alert : option.Enabled ? Accent : Muted));
                if(option.VendorNotice!=null) titleBlock.Children.Add(Line(option.VendorNotice,Alert));
                head.Children.Add(titleBlock);
                panel.Children.Add(head);
                ShowStartupSources(sheet,panel,option);
                if (option.Game != null)
                {
                    var evidence = option.Game.Evidence;
                    if (!String.IsNullOrWhiteSpace(evidence))
                    {
                        var basis = Line("识别依据　" + (String.IsNullOrEmpty(option.Game.SteamId) ? "" : "Steam  ·  ") +
                            Path.GetFileName(Path.GetDirectoryName(evidence)) + "  /  " + Path.GetFileName(evidence),Muted);
                        basis.Margin = new Thickness(0,10,0,0);
                        basis.ToolTip = evidence;
                        panel.Children.Add(basis);
                    }
                    panel.Children.Add(Line("游戏目录　" + option.Game.Root,Muted));
                    if (option.Game.SteamId != null)
                        panel.Children.Add(Line("只管理此游戏，不改变 Steam 平台本身的自启设置。",Muted));
                }
                foreach (string issue in option.Change.Issues) Note(panel,issue,true);
                var card = new Border { Background = ColorOf("#F4F7F9"), BorderBrush = ColorOf("#DCE4E9"),
                    CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(16),
                    Margin = new Thickness(0,5,0,6), Child = panel };
                cards.Add(card);
                body.Children.Add(card);
            }
            update = delegate {
                gameSearch = query.Text;
                string find = gameSearch.Trim().Replace('/','\\');
                hint.Visibility = gameSearch.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                clear.IsEnabled = gameFilter != 0 || gameSearch.Length > 0;
                var totals = new int[3];
                Func<string,bool> match = value => value != null && value.IndexOf(find,StringComparison.OrdinalIgnoreCase) >= 0;
                for (int i = 0; i < entries.Count; i++)
                {
                    StartupOption item = entries[i];
                    var game = item.Game;
                    bool hit = find.Length == 0 || match(item.Title) || (game != null &&
                        (match(game.Root) || match(game.Launcher) || match(game.Evidence)));
                    if (hit)
                    {
                        totals[0]++;
                        if (item.Enabled) totals[1]++;
                        if (pending[i]) totals[2]++;
                    }
                    bool include = gameFilter == 0 || (gameFilter == 1 ? item.Enabled : pending[i]);
                    cards[i].Visibility = hit && include ? Visibility.Visible : Visibility.Collapsed;
                }
                for (int i = 0; i < buttons.Length; i++)
                {
                    Button button = buttons[i];
                    bool selectedFilter = i == gameFilter;
                    button.Content = labels[i] + "  " + totals[i];
                    button.Tag = selectedFilter ? "Primary" : null;
                    button.Foreground = selectedFilter ? Brushes.White : Ink;
                    button.Background = selectedFilter ? ColorOf("#00796F") : ColorOf("White");
                    button.BorderBrush = selectedFilter ? ColorOf("#00796F") : ColorOf("#CBD7DF");
                    System.Windows.Automation.AutomationProperties.SetName(button,button.Content + (selectedFilter ? "，已选中" : ""));
                }
                empty.Visibility = totals[gameFilter] == 0 ? Visibility.Visible : Visibility.Collapsed;
                empty.Text = entries.Count == 0 ? "未发现带有 ACE 组件的游戏。可选择游戏根目录补查。" :
                    find.Length > 0 ? "没有匹配的项目。请更换关键词或清空筛选。" :
                    gameFilter == 1 ? "目前没有已开启自启的项目。" : "目前没有待处理的项目。";
                if (scroll.IsLoaded) scroll.ScrollToTop();
            };
            query.TextChanged += delegate { update(); };
            sheet.PreviewKeyDown += delegate(object sender, System.Windows.Input.KeyEventArgs e) {
                if (e.Key == System.Windows.Input.Key.F &&
                    System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
                { e.Handled = true; query.Focus(); query.SelectAll(); }
            };
            update();
            // Filtering should not resize the dialog around the keyboard focus.
            sheet.Loaded += delegate { sheet.MinHeight = Math.Min(sheet.ActualHeight,sheet.MaxHeight); };
            if(entries.Any(x=>x.AuditPartial)) Note(body,"部分任务或启动文件夹未能核对。请在 Windows 中查看。",false);
            Note(body,"只列出检测到 ACE 文件的游戏。按启动器路径核对登录项、开机和登录任务、启动文件夹快捷方式。任务和快捷方式只读，平台内部设置请另行核对。",false);
            Note(body,"首次修改会自动备份。日常模式保留这里的选择，厂商原有的自启项仍按其自身设置运行。",false);
            return sheet;
        }
        private async Task Games()
        {
            if (closed || busy || state == null) return;
            gameSearch = "";
            gameFilter = 0;
            gameFolder = null;
            string result = null;
            SetBusy(true);
            try
            {
                while (!closed)
                {
                    SetMessage("正在本机查找使用 ACE 的游戏及登录启动项…",false);
                    string folder = gameFolder;
                    var entries = await Task.Run(() => GameStartup.Scan(folder));
                    if (closed) return;
                    picked = null;
                    reloadGames = false;
                    GamesWindow(entries).ShowDialog();
                    if (closed) return;
                    if (reloadGames) continue;
                    if (picked == null) break;
                    var option = picked;
                    applying = true;
                    result = null;
                    try
                    {
                        // Apply rescans under the settings lock and compares the exact approved plan.
                        await Task.Run(() => GameStartup.Apply(option));
                        result = "游戏自启设置已保存，无需重启。";
                    }
                    catch (Exception e)
                    {
                        if (!closed) MessageBox.Show(Window,e.Message,"未能保存自启设置",MessageBoxButton.OK,MessageBoxImage.Warning);
                    }
                    finally { applying = false; }
                }
            }
            catch (Exception e) { if (!closed) MessageBox.Show(Window,e.Message,"未能检查游戏"); }
            finally { picked = null; gameSearch = ""; gameFolder = null; gameFilter = 0; }
            if (!closed) await RefreshView(result);
        }
        private sealed class OwnerHandle : Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            internal OwnerHandle(Window w) { Handle = new System.Windows.Interop.WindowInteropHelper(w).Handle; }
        }

        private Window DataFolderPage(Window owner, TextBlock location)
        {
            string current = InstallLocation.DataFolder;
            var rows = new StackPanel();
            var page = Sheet("更改数据位置","只迁移当前 Windows 账户的配置备份、自动更新选项和操作历史。",rows,null);
            page.Owner = owner;
            rows.Children.Add(Line("当前数据目录",Ink,true));
            var active = Line(current,Muted);
            active.Margin = new Thickness(0,5,0,16);
            rows.Children.Add(active);
            rows.Children.Add(Line("新数据目录",Ink,true));
            var line = new DockPanel { Margin = new Thickness(0,6,1,0) };
            var target = new TextBox { Name = "DataTarget", Text = current, Padding = new Thickness(8,6,8,6),
                VerticalContentAlignment = VerticalAlignment.Center, Foreground = Ink, Background = ColorOf("White"),
                BorderBrush = ColorOf("#B6C6CD"), CaretBrush = Ink };
            var browse = Command("浏览…",delegate {
                using (var picker = new Forms.FolderBrowserDialog {
                    Description = "选择磁盘或父文件夹，将在其中创建 " + DataLocation.Name + "。确认前可以修改完整路径。",
                    ShowNewFolderButton = true })
                {
                    if (picker.ShowDialog(new OwnerHandle(page)) != Forms.DialogResult.OK) return;
                    target.Text = DataLocation.Suggested(picker.SelectedPath);
                    target.CaretIndex = target.Text.Length;
                }
            });
            browse.Margin = new Thickness(8,0,0,0);
            DockPanel.SetDock(browse,Dock.Right);
            line.Children.Add(browse);
            line.Children.Add(target);
            rows.Children.Add(line);
            Note(rows,"浏览时选择磁盘或父文件夹，程序会填入专属子目录。也可以输入完整路径，最多 155 个字符。",false);
            Note(rows,"请选择本机 NTFS 固定磁盘上尚不存在的新目录。校验通过后立即切换，原数据保留。程序、快捷方式及其他账户不受影响。",false);
            bool moving = false;
            var apply = Command("迁移并切换",delegate {},true);
            apply.Margin = new Thickness(0,14,0,0);
            rows.Children.Add(apply);
            var status = Line("",Muted);
            status.Margin = new Thickness(0,8,0,0);
            rows.Children.Add(status);
            Action refresh = delegate {
                target.IsEnabled = browse.IsEnabled = !moving;
                apply.IsEnabled = !moving && !String.IsNullOrWhiteSpace(target.Text) &&
                    !String.Equals(target.Text.Trim().TrimEnd('\\'),current,StringComparison.OrdinalIgnoreCase);
            };
            target.TextChanged += delegate { status.Text = ""; refresh(); };
            page.Closing += delegate(object sender,System.ComponentModel.CancelEventArgs args) {
                if (moving) args.Cancel = true;
            };
            apply.Click += async delegate {
                if (moving || !apply.IsEnabled) return;
                try
                {
                    string next = DataLocation.Validate(InstallLocation.Folder,current,target.Text);
                    if (MessageBox.Show(page,"将复制当前账户的数据并切换到新目录。\n\n原目录\n" + current +
                        "\n\n新目录\n" + next + "\n\n原目录会保留一份副本。确认迁移吗？","确认更改数据位置",
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    moving = true;
                    applying = true;
                    refresh();
                    status.Foreground = Muted;
                    status.Text = "正在复制并核对配置备份、更新选项及历史记录，请保持磁盘连接。";
                    await Task.Run(() => DataLocation.Change(current,next));
                    LoadRuleStatus();
                    string before = current;
                    current = active.Text = target.Text = next;
                    location.Text = "程序位置　" + InstallLocation.Folder + "\n数据位置　" + current;
                    status.Foreground = ColorOf("#00776B");
                    status.Text = "已切换到新位置。原数据保留在 " + before + "。";
                }
                catch (Exception error)
                {
                    status.Foreground = Alert;
                    status.Text = error.Message;
                }
                finally { if (moving) applying = false; moving = false; refresh(); }
            };
            refresh();
            return page;
        }

        private void AddSupportCopy(StackPanel list)
        {
            string report=Diagnostics.SupportReport(state,savedDisplay!=null,displayProblem!=null)+"\r\n"+DisplayHealthSummary;
            var row=new DockPanel { Margin=new Thickness(0,0,0,12) };
            var status=Line("仅复制状态与原因，排除路径和账户信息。",Muted);
            var copyReport=Command("复制脱敏报告",delegate {
                try
                {
                    Clipboard.SetText(report);
                    status.Foreground=Accent;
                    status.Text="已复制，可粘贴给协助排查的人。";
                }
                catch(Exception) { status.Foreground=Alert; status.Text="剪贴板暂时不可用，请重试。"; }
            });
            copyReport.Name="CopySafeReport";
            copyReport.ToolTip=report;
            copyReport.Margin=new Thickness(0,0,12,0);
            DockPanel.SetDock(copyReport,Dock.Left);
            row.Children.Add(copyReport); row.Children.Add(status); list.Children.Add(row);
        }
        private async Task Maintenance()
        {
            if (busy || state == null) return;
            var items = new StackPanel();
            var has = state.HasBackup;
            var action = "";
            var panel = Sheet("设置与卸载","ACE 模式切换 4.32　·　升级时可分别选择程序和数据的位置。",items,null);
            var minimal=new CheckBox { Name="MinimalStartup", Content="极简启动",
                IsChecked=state.MinimalStartup, IsEnabled=InstallLocation.IsInstalled,
                Foreground=Ink, FontWeight=FontWeights.SemiBold, FontSize=16 };
            items.Children.Add(minimal);
            Note(items,"开启后，切换模式不再安排登录核对，日常模式下工具不随登录启动。重启后请自行打开工具核对。ACE 模式仍按选择启动游戏。",false);
            var saveStartup=Command("保存启动设置",delegate { action="startup"; panel.Close(); });
            saveStartup.Margin=new Thickness(0,8,0,0);
            saveStartup.Visibility=Visibility.Collapsed;
            minimal.Click+=delegate {
                saveStartup.Visibility=minimal.IsChecked==state.MinimalStartup ? Visibility.Collapsed : Visibility.Visible;
            };
            items.Children.Add(saveStartup);
            items.Children.Add(new Border { Height=1, Background=Divider, Margin=new Thickness(0,16,0,14) });
            items.Children.Add(Line("默认不在后台常驻",Ink,true));
            Note(items,"点 × 或「退出工具」会完全退出，已保存的模式继续生效。最小化会留在任务栏。",false);
            var hide = Command("本次收至托盘",delegate { action = "tray"; panel.Close(); });
            hide.ToolTip = "临时保留工具进程。重新打开窗口后，托盘图标会消失。";
            hide.Margin = new Thickness(0,8,0,16);
            items.Children.Add(hide);
            var shortcut=Command("创建桌面恢复快捷方式",delegate {
                if(!InstallLocation.IsInstalled) return;
                try
                {
                    RecoveryLink.Create(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                        System.IO.Path.Combine(InstallLocation.Folder,"AceModeSwitch.exe"));
                    MessageBox.Show(panel,"桌面已添加「恢复显示设置」。仅用于恢复原显示，不切换模式。可直接删除快捷方式。","显示恢复");
                }
                catch(Exception)
                {
                    MessageBox.Show(panel,"未创建快捷方式。请检查桌面是否已有同名文件或没有写入权限。仍可在开始菜单搜索「恢复显示设置」。","显示恢复");
                }
            });
            shortcut.Name="DesktopRecovery";
            shortcut.IsEnabled=InstallLocation.IsInstalled;
            shortcut.Margin=new Thickness(0,0,0,14);
            shortcut.ToolTip="将「恢复显示设置」添加到当前账户的桌面。不会覆盖已有文件。";
            items.Children.Add(shortcut);
            string dataFolder;
            try { dataFolder = InstallLocation.DataFolder; }
            catch (Exception error) { dataFolder = "暂时无法读取。" + error.Message; }
            var location = Line("程序位置　" + InstallLocation.Folder + "\n数据位置　" + dataFolder,Ink);
            location.Margin = new Thickness(0,0,0,10);
            items.Children.Add(location);
            if (InstallLocation.IsInstalled)
            {
                var move = Command("更改数据位置…",delegate { if(CanMoveDisplayData(panel)) DataFolderPage(panel,location).ShowDialog(); });
                move.Margin = new Thickness(0,0,0,14);
                items.Children.Add(move);
            }
            DateTime? created = null;
            try { created = Baseline.CreatedLocal(new SystemStore()); }
            catch (Exception e) { Note(items,e.Message,true); }
            Row(items,"原设置备份",created.HasValue ? created.Value.ToString("yyyy-MM-dd HH:mm") : has ? "无法读取" : "尚未创建",Ink);
            var catalog = Command("查看备份中心…",delegate { ShowBackupCenterFrom(panel); });
            catalog.Margin = new Thickness(0,8,0,0);
            items.Children.Add(catalog);
            Note(items,"修改模式或游戏自启前会自动加密备份。恢复只影响本工具改过的项目。",false);
            var choices = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,15,0,16) };
            var recover = Command("恢复原设置…",delegate { action = "restore"; panel.Close(); },has);
            recover.IsEnabled = created.HasValue;
            choices.Children.Add(recover);
            if (created.HasValue)
            {
                var discard = Command("放弃旧备份…",delegate { action = "discard"; panel.Close(); });
                discard.Margin = new Thickness(10,0,0,0);
                choices.Children.Add(discard);
            }
            items.Children.Add(choices);
            items.Children.Add(Line("卸载本工具",Ink,true));
            if (state.HasPause && !has) Note(items,PauseBeforeRemoval,true);
            else Note(items,"先核对并恢复设置，再打开 Windows 卸载确认。不会卸载游戏、ACE 驱动或其他客户端。",false);
            var uninstall = Command(has ? "恢复并卸载…" : "卸载本工具…",delegate { action = "remove"; panel.Close(); });
            uninstall.Margin = new Thickness(0,14,0,0);
            items.Children.Add(uninstall);
            panel.ShowDialog();
            if (action == "") return;
            if (action == "startup")
            {
                bool enabled=minimal.IsChecked==true;
                applying=true;
                SetBusy(true);
                string result;
                try
                {
                    await Task.Run(()=>Engine.SetMinimalStartup(enabled));
                    result=enabled ? "已开启极简启动。切换后请自行打开工具核对。" :
                        "已关闭极简启动。下次切换后会随登录核对。";
                }
                catch(Exception e)
                {
                    result="未能保存启动设置。"+e.Message;
                    if(!closed) MessageBox.Show(Window,result,"极简启动",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                finally { applying=false; }
                if(!closed) await RefreshView(result);
                return;
            }
            if (action == "tray") { ToTray(); return; }
            if (action == "restore") { await RestoreOriginal(); return; }
            if (action == "discard")
            {
                try
                {
                    var drop = Engine.Recovery(new SystemStore(),true);
                    if (MessageBox.Show(Window,"确认仅删除此账户的原设置备份吗？现有模式和自启设置保持不变。删除后无法恢复这份备份。",
                        "放弃旧备份",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No) != MessageBoxResult.Yes) return;
                    SetBusy(true);
                    applying = true;
                    await Task.Run(() => Engine.Restore(drop,true));
                }
                catch (Exception error) { MessageBox.Show(Window,error.Message,"未能清除备份"); }
                finally { applying = false; }
                await RefreshView();
                return;
            }
            if (action == "remove" && CanMoveDisplayData(Window)) await RemoveTool();
        }

        private const string PauseBeforeRemoval = "这台电脑仍有暂停的 ACE 启动项。请先退出游戏和启动器，在主窗口应用 ACE 模式，恢复启动设置后再卸载。";

        private async Task RemoveTool()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + ProductId))
            {
                if (key == null || !Object.Equals(key.GetValue("DisplayName"),"ACE 模式切换"))
                {
                    MessageBox.Show(Window,"未找到当前版本的 Windows 安装记录，请在系统的「已安装的应用」中核对。","卸载检查");
                    return;
                }
            }
            if (state.HasBackup)
            {
                await RestoreOriginal();
                if (closed || state == null || state.HasBackup) return;
            }
            if (state.HasPause && !state.HasBackup)
            {
                MessageBox.Show(Window,PauseBeforeRemoval,"请先恢复 ACE 启动设置",MessageBoxButton.OK,MessageBoxImage.Warning);
                return;
            }
            try
            {
                var cleanup = GameStartup.Cleanup(new SystemStore());
                string question = cleanup.Edits.Count == 0 ? "本工具将关闭，并打开 Windows 卸载确认。" :
                    "将移除 " + cleanup.Edits.Count + " 条本工具的登录命令，再打开 Windows 卸载确认。取消系统卸载不会撤销登录清理。";
                if (MessageBox.Show(Window,question + "\n\n继续吗？","卸载 ACE 模式切换",MessageBoxButton.YesNo,
                    MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
                Engine.WithLock(delegate {
                    var store = new SystemStore();
                    var current = GameStartup.Cleanup(store);
                    if (store.Read(PausePlan.Record).Data != null) throw new InvalidOperationException(PauseBeforeRemoval);
                    if (Baseline.Exists(store) || !cleanup.Matches(current)) throw new InvalidOperationException("配置已变化，请刷新后再试。");
                    Engine.ApplyReadBack(store,current);
                });
                using (var op = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),
                    "/x " + ProductId + " REBOOT=ReallySuppress") { UseShellExecute = true })) { }
                Window.Close();
            }
            catch (Exception e) { MessageBox.Show(Window,e.Message,"无法开始卸载"); }
        }
    }
}
