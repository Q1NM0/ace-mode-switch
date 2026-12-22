using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace LocalAceSwitch
{
    internal static class ModeProgram
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Action ticket=null;
            bool restoreOnly=RetainedDisplay.IsShortcut(args);
            if(!restoreOnly && args.Contains("--restore-display")) return;
            try
            {
                if(args.Length>0 && args[0]=="--login-stretch")
                {
                    if(!LoginBridge.Valid(args)) return;
                    ticket=LoginBridge.Connect(args);
                    if(ticket==null) return;
                }
                var app = new Application();
                using (var instance = new SingleInstance())
                {
                    ModeWindow ui = null;
                    if (!instance.TryEnter(delegate {
                        if (!app.Dispatcher.HasShutdownStarted)
                            app.Dispatcher.BeginInvoke(new Action(delegate { if (ui != null) ui.ShowExisting(); }));
                    },delegate {
                        if(!app.Dispatcher.HasShutdownStarted)
                            app.Dispatcher.BeginInvoke(new Action(delegate { if(ui!=null) ui.OpenDisplayRecovery(); }));
                    },restoreOnly))
                    {
                        if(ticket!=null)
                        {
                            LoginBridge.Cancel(ticket);
                            MessageBox.Show("主窗口已打开，本次已跳过游戏自启。需要时请从「更多」打开「游戏拉伸」。",
                                "自启拉伸",MessageBoxButton.OK,MessageBoxImage.Information);
                        }
                        return;
                    }
                    if(restoreOnly)
                    {
                        ModeWindow.RestoreFromShortcut();
                        return;
                    }
                    if (InstallLocation.IsInstalled)
                    {
                        try
                        {
                            UserData.Migrate();
                            InstallLocation.RememberAccount();
                            GameStartup.MigrateLoginPaths();
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show("请检查数据目录和登录设置后重试。\n\n" + ex.Message,
                                "ACE 模式切换",MessageBoxButton.OK,MessageBoxImage.Error);
                            return;
                        }
                    }
                    ui = new ModeWindow();
                    if(ticket!=null) ui.PrepareStretchLogin(args[1],ticket);
                    else ui.EnableUpdateCheck();
                    if (args.Length == 1 && args[0] == "--tray")
                    {
                        ui.EnableTray();
                        ui.PrepareTrayLaunch();
                    }
                    app.Run(ui.Window);
                }
            }
            catch (Exception error)
            {
                MessageBox.Show("无法打开模式切换工具。\n\n" + error.GetBaseException().Message,
                    "ACE 模式切换", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { if(ticket!=null) LoginBridge.Cancel(ticket); }
        }
    }

    internal sealed partial class ModeWindow
    {
        internal readonly Window Window;
        private readonly RadioButton daily, china;
        private readonly Button apply, refresh, restart, copy, inspect, restore;
        private readonly StackPanel live, preview;
        private readonly TextBlock title, count, saved, time, feedback, componentSummary;
        private static readonly Brush Ink = ColorOf("#233E50"), Muted = ColorOf("#526879");
        private static readonly Brush Accent = ColorOf("#00776B"), Alert = ColorOf("#A5500A");
        private static readonly Brush Divider = ColorOf("#E8EFF2"), Quiet = ColorOf("#9AADB9");
        private Snapshot state;
        private Diagnostics diagnostic;
        private string readError;
        private TrayTone CurrentTone { get { return diagnostic != null ? diagnostic.Tone :
            readError != null ? TrayTone.Warning : TrayTone.Loading; } }
        private string TrayStatus
        {
            get
            {
                if (state == null) return readError == null ? "正在检查" : "读取失败，请打开故障诊断";
                if (CurrentTone == TrayTone.Warning && !state.Waiting)
                    return state.SavedName + "，需要核对";
                return state.Status;
            }
        }
        private Mode? selected;
        private bool busy, applying, closed;
        private string notice;

        internal ModeWindow()
        {
            using (Stream markup = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                Window = Theme.Load(markup);
            Rect area = SystemParameters.WorkArea;
            Window.MinWidth = Math.Min(Window.MinWidth, area.Width);
            Window.MinHeight = Math.Min(Window.MinHeight, area.Height);
            Window.Width = Math.Min(Window.Width, area.Width);
            Window.Height = Math.Min(Window.Height, area.Height);
            daily = Get<RadioButton>("Daily");
            china = Get<RadioButton>("China");
            apply = Get<Button>("Apply");
            refresh = Get<Button>("Refresh");
            copy = Get<Button>("Copy");
            restore = Get<Button>("Restore");
            inspect = Get<Button>("Inspect");
            restart = Get<Button>("Restart");
            live = Get<StackPanel>("Live");
            preview = Get<StackPanel>("Preview");
            title = Get<TextBlock>("PreviewTitle");
            count = Get<TextBlock>("Count");
            saved = Get<TextBlock>("Saved");
            time = Get<TextBlock>("Time");
            feedback = Get<TextBlock>("Feedback");
            componentSummary = Get<TextBlock>("ComponentSummary");
            LoadRuleStatus();

            SetBusy(true);
            daily.Checked += delegate { Select(Mode.Daily); };
            china.Checked += delegate { Select(Mode.Ace); };
            apply.Click += async delegate { await ApplySelected(); };
            Get<Button>("QuickSwitch").Click += async delegate {
                if (busy || !AtRest) return;
                var other = selected==Mode.Daily ? china : daily;
                other.IsChecked = true;
                if (CanApply || CanAssist) await ApplySelected();
            };
            Get<Button>("DiagnoseNow").Click += async delegate { await Diagnose(); };
            Get<Button>("More").Click += delegate { ToggleTools(); };
            Get<Border>("ToolRow").AddHandler(Button.ClickEvent,new RoutedEventHandler(delegate {
                if (ToolsOpen) ToggleTools();
            }),true);
            refresh.Click += async delegate { if (!busy) await RefreshView(); };
            copy.Click += delegate { CopyReport(); };
            restore.Click += async delegate { await Maintenance(); };
            Get<Button>("Games").Click += async delegate { await Games(); };
            Get<Button>("Stretch").Click += async delegate { await ShowStretch(); };
            Get<Button>("UndoStretch").Click += async delegate { await RestoreHome(); };
            Get<Button>("HomeScheme").Click+=async delegate { if(!busy && !closed) await ChooseDisplayScheme(); };
            Get<Button>("History").Click += delegate { if (!busy) History(); };
            Get<Button>("Updates").Click += delegate { ShowUpdates(); };
            Get<Button>("ExitTool").Click += delegate { Window.Close(); };
            Get<Button>("DetailsToggle").Click += delegate { ToggleDetails(); };
            inspect.Click += async delegate { await Diagnose(); };
            Get<Button>("Backups").Click += delegate { if (!busy) ShowBackupCenter(); };
            restart.Click += async delegate { await RestartComputer(); };
            Window.Loaded += async delegate {
                if(loginTicket==null) await RefreshView();
                else await RunStretchLogin();
            };
            Window.Activated += delegate {
                if(!busy && !closed && state!=null) RefreshScreenSummary(savedDisplay,displayProblem);
            };
            Window.PreviewKeyDown += async delegate(object sender, KeyEventArgs e)
            {
                if (busy) return;
                if (e.Key==Key.Escape && ToolsOpen) { e.Handled=true; ToggleTools(); Get<Button>("More").Focus(); }
                if (e.Key == Key.F5) { e.Handled = true; await RefreshView(); }
                if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
                { e.Handled = true; CopyReport(); }
            };
            Window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (applying)
                {
                    e.Cancel = true;
                    SetMessage("正在保存配置，完成后即可关闭窗口。", false);
                }
            };
            Window.Closed += delegate { closed = true; if (exitWait != null) exitWait.Cancel(); DisposeTray(); };
        }

        private T Get<T>(string name) where T : class { return (T)Window.FindName(name); }
        private static Brush ColorOf(string html)
        {
            return Theme.ColorOf(html);
        }
        private bool ToolsOpen { get { return Get<Border>("ToolRow").Visibility==Visibility.Visible; } }
        private int screenRead;
        // Diagnostic output deliberately omits game names, device paths and driver text.
        private string displayHealthSummary="显示状态　待核对";
        private string DisplayHealthSummary { get { return displayHealthSummary; } }
        private bool displayNeedsReview;
        private Task screenCheck=Task.FromResult(false);
        private void RefreshScreenSummary(DisplayRecord record,string problem)
        {
            screenCheck=ReadScreenSummary(record,problem);
        }
        private async Task ReadScreenSummary(DisplayRecord record,string problem)
        {
            // A restore may finish while the previous screen is being queried.
            int request=++screenRead;
            var screen=Get<TextBlock>("HomeResolution");
            var rate=Get<TextBlock>("HomeRate");
            var stretch=Get<TextBlock>("HomeStretch");
            var picker=Get<Button>("HomeScheme");
            bool targeted=record!=null && record.Monitor!=null && record.Link!=null;
            bool invalid=problem!=null || (record!=null && !targeted);
            stretch.Text=invalid ? "待核对" : "检查中";
            stretch.Foreground=invalid ? Alert : Ink;
            picker.ToolTip=invalid ? "无法核实上次拉伸记录，请查看原因。" : "正在核对屏幕和当前画面。";
            displayNeedsReview=invalid;
            displayHealthSummary="显示状态　"+stretch.Text;
            string scheme="游戏拉伸";
            var status=await Task.Run(delegate {
                if(!targeted)
                {
                    var desktop=ScreenMode.InspectDesktop();
                    return invalid ? new ScreenMode.Status(desktop.Current,"待核对","无法核实上次拉伸记录，请查看原因。") : desktop;
                }
                var retained=ScreenMode.InspectRetained(record.Monitor,record.Link,record.Original,record.Target,
                    record.Persistent,record.Enable,record.Scale);
                if(retained.Label=="已保留")
                {
                    try { scheme=DisplaySchemeCaption(record); } catch(Exception) { }
                }
                return retained;
            });
            if(closed || request!=screenRead) return;
            var current=status.Current;
            screen.Text=current.X==0 || current.Y==0 ? "暂不可用" :
                current.X+" × "+current.Y;
            rate.Text=current.Hz<2 ? "暂不可用" : current.Hz+" Hz";
            screen.ToolTip=targeted ? "拉伸屏幕的当前分辨率和刷新率" : "主屏当前分辨率和刷新率";
            bool warn=status.Label=="待核对" || status.Label=="待恢复" || status.Label=="显示异常";
            bool retainedStretch=status.Label=="已保留";
            stretch.Text=retainedStretch ? scheme : status.Label;
            picker.ToolTip=stretch.Text+"　·　"+status.Reason+"\n选择显示方案，不切换模式。";
            displayNeedsReview=warn;
            stretch.Foreground=warn ? Alert : retainedStretch ? ColorOf("#2475CC") :
                status.Label=="非原生显示" ? Muted : Accent;
            displayHealthSummary="显示状态　"+(retainedStretch ? "游戏拉伸中" : status.Label)+
                (current.X==0 || current.Y==0 ? "" : "　"+screen.Text+(current.Hz<2 ? "" : " · "+rate.Text));
            if(!targeted) return;
            var banner=Get<TextBlock>("RetainedSummary");
            banner.Text=status.Reason+"　·　原设置 "+record.Original;
            banner.Foreground=warn ? Alert : Muted;
            SizeHome();
        }
        private bool AtRest
        {
            get { return state!=null && selected.HasValue && selected==state.Saved && Current!=null &&
                Current.Issues.Count==0 && Current.Edits.Count==0 && !state.LegacyDaily &&
                !CanRestart && !state.Waiting && state.Audit==null && diagnostic!=null && !diagnostic.Warning &&
                Get<TextBlock>("Discovery").Visibility!=Visibility.Visible; }
        }
        private void ToggleTools()
        {
            bool open=!ToolsOpen;
            Get<Border>("ToolRow").Visibility=open ? Visibility.Visible : Visibility.Collapsed;
            Get<System.Windows.Shapes.Path>("MoreGear").Stroke=open ? Accent : Muted;
            if(open) Get<ScrollViewer>("BodyScroll").ScrollToTop();
            SizeHome();
        }
        private double preferredHeight=322;
        private void SizeHome()
        {
            if(Window.WindowState!=WindowState.Normal || Get<Border>("DetailsBody").Visibility==Visibility.Visible) return;
            var area=SystemParameters.WorkArea;
            double target=Math.Min(area.Height, (AtRest ? 322 : 465)+(ToolsOpen ? 48 : 0)+
                (Get<Border>("DisplayRecovery").Visibility==Visibility.Visible ? 58 : 0));
            // Respect manual window sizing. Content stays scrollable on small screens.
            if(Math.Abs(Window.Height-preferredHeight)<1)
            {
                Window.Height=target;
                if(area.Contains(new Point(Window.Left,Window.Top)) && Window.Top+target>area.Bottom)
                    Window.Top=Math.Max(area.Top,area.Bottom-target);
            }
            preferredHeight=target;
        }
        private void PresentHome()
        {
            bool quiet=AtRest;
            bool expanded=Get<Border>("DetailsBody").Visibility==Visibility.Visible;
            bool warning=state==null || (diagnostic!=null && diagnostic.Warning) ||
                (Current!=null && Current.Issues.Count>0 && !CanAssist);
            bool ace=state!=null && state.Saved==Mode.Ace;
            Get<Border>("HomeDisplay").Visibility=quiet ? Visibility.Visible : Visibility.Collapsed;
            time.Visibility=quiet && !expanded ? Visibility.Collapsed : Visibility.Visible;
            if(state!=null)
            {
                var minimal=Get<TextBlock>("HomeMinimal");
                minimal.Text=state.MinimalStartup ? "已开启" : "未开启";
                minimal.Foreground=state.MinimalStartup ? Accent : Muted;
                saved.Text = (state.LegacyDaily && diagnostic.Differences.Length>0 ? "按需启动配置" : state.SavedName) +
                    (state.Waiting ? "已保存 · 待重启" :
                    diagnostic.Warning ? " · 需核对" : state.Audit != null ? " · 待登录核对" :
                    !quiet && state.Saved.HasValue ? "已生效" : "");
                var status=Get<TextBlock>("RunSummary");
                status.Text=quiet ? "运行正常" : diagnostic.DifferenceSummary ??
                    ("预启动驱动"+state.Driver+"　·　ACE 托盘"+state.Tray);
                status.Foreground=quiet ? Accent : diagnostic.Differences.Length>0 ? Alert : Muted;
            }
            Get<FrameworkElement>("Modes").Visibility=quiet && !expanded ? Visibility.Collapsed : Visibility.Visible;
            bool pending=Current!=null && (Current.Issues.Count!=0 || Current.Edits.Count!=0 || state.Waiting);
            Get<FrameworkElement>("PlanLine").Visibility=pending ? Visibility.Visible : Visibility.Collapsed;
            Get<FrameworkElement>("Hero").Margin=quiet ? new Thickness(0,14,0,4) : new Thickness(0,19,0,0);
            var button=Get<Button>("QuickSwitch");
            button.Visibility=quiet ? Visibility.Visible : Visibility.Collapsed;
            button.Content=ace ? "切换到日常模式" : "切换到 ACE 模式";
            button.IsEnabled=quiet && !busy;
            Get<Button>("DiagnoseNow").Visibility=warning && !CanRestart ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("DiagnoseNow").IsEnabled=!busy;
            if(quiet || CanRestart && !CanApply) apply.Visibility=Visibility.Collapsed;
            else apply.Visibility=CanApply || CanAssist || exitWait!=null ? Visibility.Visible : Visibility.Collapsed;
            if (quiet && !busy && String.IsNullOrEmpty(notice)) feedback.Visibility=Visibility.Collapsed;
            bool attention=state==null || diagnostic.Warning;
            var emblem=Get<Border>("Emblem");
            var glyph=Get<System.Windows.Shapes.Path>("ModeGlyph");
            emblem.Background=ColorOf(attention ? "#FEEDD6" : ace ? "#DBEAFF" : "#D4F1E9");
            glyph.Stroke=attention ? Alert : ace ? ColorOf("#2475CC") : Accent;
            glyph.Data=Geometry.Parse(attention ? "M12,2 A10,10 0 1 0 12.01,2 M12,7 V13 M12,17 h0.01" :
                ace ? "M7,5.5 H17 C21,5.5 22,10 23,17 Q23.5,22 19.7,20 L16,16.5 H8 L4.3,20 Q0.5,22 1,17 C2,10 3,5.5 7,5.5 Z M5,11 H10 M7.5,8.5 V13.5 M15.8,12 h0.7 M18.6,9.6 h0.7" :
                "M12,6.3 A5.7,5.7 0 1 0 12.01,6.3 M12,1 V3.2 M12,20.8 V23 M1,12 H3.2 M20.8,12 H23 M4.3,4.3 L5.9,5.9 M18.1,18.1 L19.7,19.7 M4.3,19.7 L5.9,18.1 M18.1,5.9 L19.7,4.3");
            SizeHome();
        }
        private double foldedHeight, expandedHeight, foldedTop, expandedTop;
        private void ToggleDetails()
        {
            var body = Get<Border>("DetailsBody");
            bool expand = body.Visibility != Visibility.Visible;
            body.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            string label = expand ? "收起详情" : "查看详情";
            Get<TextBlock>("DetailsLabel").Text = label;
            System.Windows.Automation.AutomationProperties.SetName(Get<Button>("DetailsToggle"),label);
            Get<System.Windows.Shapes.Path>("DetailsArrow").RenderTransform = new RotateTransform(expand ? 180 : 0);
            var scroll = Get<ScrollViewer>("BodyScroll");
            if (expand) PresentHome();
            if (expand)
            {
                expandedHeight = 0;
                var area = SystemParameters.WorkArea;
                if (Window.WindowState == WindowState.Normal && area.Contains(new Point(Window.Left,Window.Top)))
                {
                    foldedHeight = Window.Height;
                    foldedTop = Window.Top;
                    scroll.UpdateLayout();
                    double needed = foldedHeight + Math.Ceiling(scroll.ScrollableHeight) + 4;
                    expandedHeight = Math.Max(foldedHeight,Math.Min(needed,Math.Min(890,area.Height - 20)));
                    expandedTop = Math.Max(area.Top,Math.Min(foldedTop,area.Bottom - expandedHeight));
                    Window.Top = expandedTop;
                    Window.Height = expandedHeight;
                }
                scroll.UpdateLayout();
                scroll.ScrollToTop();
            }
            else
            {
                if (Window.WindowState == WindowState.Normal && expandedHeight > 0 &&
                    Math.Abs(Window.Height-expandedHeight)<1)
                {
                    Window.Height = foldedHeight;
                    if (Math.Abs(Window.Top-expandedTop)<1) Window.Top = foldedTop;
                }
                scroll.ScrollToTop();
                PresentHome();
            }
        }

        private Plan Current { get { return state == null || !selected.HasValue ? null : state.For(selected.Value); } }
        private bool CanRestart { get { return state != null && !state.LegacyDaily && state.Saved.HasValue && state.Saved == selected && (state.Waiting || (state.Saved == Mode.Ace && state.Driver == "已停止")); } }
        private bool CanApply { get { return Current != null && Current.Issues.Count == 0 && Current.Edits.Count > 0; } }

        private void SetBusy(bool value)
        {
            busy = value;
            bool ready = !busy && state != null;
            Window.Cursor = busy ? Cursors.Wait : null;
            daily.IsEnabled = china.IsEnabled = copy.IsEnabled = ready;
            inspect.IsEnabled = !busy;
            Get<Button>("Backups").IsEnabled = !busy;
            Get<Button>("Stretch").IsEnabled = !busy;
            Get<Button>("UndoStretch").IsEnabled = !busy;
            Get<Button>("HomeScheme").IsEnabled = !busy;
            restore.IsEnabled = ready;
            Get<Button>("Games").IsEnabled = Get<Button>("History").IsEnabled = ready;
            Get<Button>("Updates").IsEnabled = !busy;
            restore.ToolTip = "临时收至托盘、更改数据位置、查看备份或卸载";
            refresh.IsEnabled = !busy;
            apply.IsEnabled = ready && (CanApply || CanAssist);
            restart.IsEnabled = ready && CanRestart;
            restart.Visibility = CanRestart ? Visibility.Visible : Visibility.Collapsed;
            Get<Button>("More").IsEnabled=!busy;
            PresentHome();
            restart.ToolTip = CanRestart ? "再次确认后重启电脑" : (state != null && state.Saved == selected ? "没有需要重启的更改" : "请先应用所选模式，或选回已保存的模式。");
        }

        private void SetMessage(string message, bool warn)
        {
            feedback.Foreground = warn ? Alert : Muted;
            feedback.Text = message;
            feedback.Visibility=String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Select(Mode mode)
        {
            if (busy || state == null) return;
            selected = mode;
            notice = null;
            ShowPreview();
            SetBusy(false);
        }

        private static void Row(StackPanel parent, string label, string value, Brush text, Brush dot = null, bool compact = false)
        {
            var grid = new Grid { MinHeight = compact ? 31 : 40 };
            int pad = compact ? 3 : 6;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(49,GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(51,GridUnitType.Star) });
            grid.Children.Add(new TextBlock {
                Text = label, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0,pad,8,pad), TextWrapping = TextWrapping.Wrap
            });
            var rhs = new DockPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0,pad,0,pad) };
            if (dot != null)
                rhs.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = dot, Margin = new Thickness(0,1,8,0) });
            rhs.Children.Add(new TextBlock { Text = value, Foreground = text, FontWeight = FontWeights.Medium,
                TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(rhs, 1);
            grid.Children.Add(rhs);
            parent.Children.Add(new Border {
                Child = grid, BorderBrush = Divider, BorderThickness = new Thickness(0, parent.Children.Count > 0 ? 1 : 0,0,0)
            });
        }

        private static void LiveRow(StackPanel panel, string name, string value)
        {
            bool unknown = value == "未知" || value == "不可用" || value == "正在切换";
            bool active = value == "运行中" || value == "代理运行中" || value == "已开启";
            Brush brush = unknown ? Alert : (active ? Accent : Muted);
            Row(panel, name, value, brush, unknown || active ? brush : Quiet);
        }
        private void Detail(string text, Brush color)
        {
            preview.Children.Add(new TextBlock {
                Text = text, Foreground = color, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0,7,0,4), LineHeight = 22
            });
        }

        private void Display(Snapshot fresh)
        {
            state = fresh;
            readError = null;
            diagnostic = Diagnostics.Review(fresh,Diagnostics.Elevated());
            if (!selected.HasValue) selected = fresh.LegacyDaily ? Mode.Daily : fresh.Saved;
            daily.IsChecked = selected == Mode.Daily;
            china.IsChecked = selected == Mode.Ace;
            var legacy=Get<Border>("LegacyNote");
            legacy.Visibility = state.LegacyDaily ? Visibility.Visible : Visibility.Collapsed;
            ((TextBlock)legacy.Child).Text=diagnostic.Differences.Length>0 ?
                "预启动驱动当前为按需启动。请核对差异后再选择模式。" :
                "仍在使用旧版日常配置。可预览并重新应用日常模式。";
            Get<Border>("DailyBadge").Visibility = !state.LegacyDaily && state.Saved == Mode.Daily ? Visibility.Visible : Visibility.Collapsed;
            Get<Border>("ChinaBadge").Visibility = state.Saved == Mode.Ace ? Visibility.Visible : Visibility.Collapsed;
            bool occupied = Diagnostics.OnlyOccupied(state.Daily);
            Get<Border>("DailyIssue").Visibility = state.Daily.Issues.Count > 0 && !occupied ? Visibility.Visible : Visibility.Collapsed;
            Get<Border>("DailyBusy").Visibility = occupied ? Visibility.Visible : Visibility.Collapsed;
            Get<Border>("ChinaIssue").Visibility = state.Ace.Issues.Count > 0 && !Diagnostics.OnlyOccupied(state.Ace) ? Visibility.Visible : Visibility.Collapsed;
            Get<Border>("ChinaBusy").Visibility = Diagnostics.OnlyOccupied(state.Ace) ? Visibility.Visible : Visibility.Collapsed;
            bool attention = diagnostic.Warning;
            Brush modeColor = attention ? Alert : CurrentTone == TrayTone.Ace ? ColorOf("#2475CC") : Accent;
            Get<Ellipse>("Signal").Fill = modeColor;
            saved.Foreground = attention ? Alert : Ink;
            Get<Ellipse>("StatusDot").Fill = modeColor;
            componentSummary.Text = state.Components == null ? "暂时无法确认 ACE 组件状态" : state.Components.Summary;
            componentSummary.Foreground = state.ActivityWarning ? Alert : Muted;
            var coverage = Get<TextBlock>("Coverage");
            int inactive = state.Daily.InactiveMissing.Length;
            int residue = state.Daily.ResidualMissing.Length;
            coverage.Visibility = state.Daily.CoverageWarning || inactive + residue > 0 ? Visibility.Visible : Visibility.Collapsed;
            coverage.Foreground = state.Daily.CoverageWarning ? Alert : Muted;
            coverage.Text = state.Daily.CoverageWarning ? "有待核对项" :
                residue > 0 ? (inactive > 0 ? inactive + " 项已停止 · " : "") + residue + " 项仅剩登记" :
                inactive > 0 ? "文件缺失 · " + inactive + " 项已停止" : "";
            coverage.ToolTip = state.Daily.CoverageWarning ? "打开「故障诊断」查看原因" : state.Daily.MissingNotice;
            var discovery = Get<TextBlock>("Discovery");
            discovery.ToolTip = state.Components == null ? null : state.Components.Discovery;
            discovery.Visibility = String.IsNullOrEmpty(discovery.ToolTip as string) ? Visibility.Collapsed : Visibility.Visible;
            UpdateTrayIcon(CurrentTone);
            RefreshTrayCaption();
            time.Text = state.Checked.ToString("HH:mm") + " 更新";
            live.Children.Clear();
            LiveRow(live, "ACE 预启动驱动", state.Driver);
            LiveRow(live, "ACE 托盘", state.Tray);
            Row(live, "ACE 安装检查", state.Duplicates.Summary, state.Duplicates.Warning ? Alert : Accent);
            LiveRow(live, "内存完整性", state.Integrity);
            ShowPreview();
        }

        private static string ChangeLabel(Edit edit)
        {
            return edit.Slot.Name == "PausedComponents" ? "组件原启动设置" : edit.Slot.Label;
        }
        private static string ChangeText(Edit edit)
        {
            if (edit.Slot.Name != "PausedComponents") return edit.Change;
            return edit.After.Data == null ? "恢复原值" : "自动保存";
        }
        private static void ChangeRow(StackPanel panel, Edit edit, bool compact = false)
        {
            Row(panel, ChangeLabel(edit), ChangeText(edit), Accent, null, compact);
        }

        private void ShowPreview()
        {
            Plan plan = Current;
            title.Text = "变更预览";
            var hint = Get<TextBlock>("ActionHint");
            hint.Text = "";
            count.Text = "";
            count.Foreground = Accent;
            preview.Children.Clear();
            apply.Content = "应用所选模式";
            if (plan == null)
            {
                count.Text = "请选择模式";
                if (state.Daily.Issues.Count > 0 && state.Ace.Issues.Count > 0)
                {
                    string problem = Diagnostics.Detail(state,state.Daily.Issues[0]);
                    Detail(problem, Alert);
                    Detail("点击「故障诊断」查看详情。", Muted);
                    SetMessage(problem, true);
                }
                else
                {
                    Detail("选择上方的模式，查看需要调整的启动项。首次应用时会自动备份。", Muted);
                    SetMessage(diagnostic.Differences.Length>0 ? "请在「故障诊断」中核对差异，或选择模式预览变更。" :
                        state.Hint ?? "请选择要使用的模式。", true);
                }
            }
            else if (CanAssist)
            {
                count.Text = "等待退出";
                count.Foreground = Muted;
                apply.Content = "协助退出…";
                hint.Text = "退出后自动复查";
                Detail(ExitAssist.Remaining(state.Components,selected.Value),Ink);
                Detail("ACE 托盘可以保留。不会强制停止程序、驱动或服务。",Muted);
                SetMessage(state.Components.GameActive ? "可选择要正常关闭的游戏和启动器，退出后再确认切换。" :
                    "组件尚未释放。可点「协助退出」等待并自动复查。",false);
            }
            else if (plan.Issues.Count != 0)
            {
                count.Text = "暂不可用";
                count.Foreground = Alert;
                bool occupied = Diagnostics.OnlyOccupied(plan);
                if (occupied) count.Foreground = Muted;
                foreach (string issue in plan.Issues) Detail(Diagnostics.Detail(state,issue), occupied ? Muted : Alert);
                hint.Text = occupied ? "有程序正在使用" : "请查看故障诊断";
                SetMessage(Diagnostics.Detail(state,plan.Issues[0]), !occupied);
            }
            else if (plan.Edits.Count == 0)
            {
                bool game = selected == Mode.Ace;
                title.Text = "下次启动配置";
                count.Text = "无需更改";
                Row(preview, "ACE 预启动驱动", state.Driver == "不可用" ? "未检测到" : game ? "随系统启动" : "暂停启动", Ink);
                Row(preview, "其他已核实组件", game ? "按原设置启动" : "暂停启动", Ink);
                Row(preview, "ACE 托盘", game ? "登录时启动" : "不自动启动", Ink);
                Row(preview, "游戏自启", game ? "按单项设置" : "暂停，保留选择", Ink);
                Row(preview, "内存完整性", "保留系统设置", Ink);
                apply.Content = "已应用";
                if (state.Waiting) hint.Text = state.Audit==null ? "重启后打开工具核对" : "重启后核对";
                SetMessage(diagnostic.Problems.Count != 0 ?
                    (diagnostic.Problems[0]==diagnostic.DifferenceSummary ? "" : diagnostic.Problems[0]+"。")+"请打开「故障诊断」查看建议。" :
                    state.Hint ?? "选择另一种模式可预览变更。", diagnostic.Warning);
            }
            else
            {
                count.Text = plan.Edits.Count + " 项变更";
                hint.Text = plan.Restart ? "应用后需要重启" : state.MinimalStartup ? "下次打开工具核对" : "下次登录时核对";
                bool compact = plan.Edits.Count > 4;
                foreach (Edit edit in plan.Edits) ChangeRow(preview, edit,compact);
                if(state.MinimalStartup)
                    Row(preview, "极简启动", "打开工具核对", Muted,null,compact);
                else Row(preview, "自动核对一次", plan.Restart ? "重启登录后" : "下次登录", Muted,null,compact);
                apply.Content = state.LegacyDaily && selected == Mode.Daily ? "重新应用日常模式" :
                    (selected == Mode.Ace ? "应用 " : "应用") + Engine.Name(selected.Value);
                SetMessage("无需手动退出 ACE 托盘。" + (state.HasBackup ? "原备份会保留。" : "应用前会自动备份。"), false);
            }
            if (!String.IsNullOrEmpty(notice)) SetMessage(notice, false);
            PresentHome();
        }

        private async Task RefreshView(string result = null)
        {
            SetBusy(true);
            notice = result;
            RefreshDisplayRecord();
            SetMessage("正在读取启动配置并核对 ACE 组件…", false);
            try
            {
                Snapshot fresh = await Task.Run(() => Engine.Inspect());
                if (closed) return;
                Display(fresh);
            }
            catch (Exception e)
            {
                if (closed) return;
                DisplayError(e);
            }
            finally { if (!closed) SetBusy(false); }
        }

        private void DisplayError(Exception e)
        {
            state = null;
            diagnostic = null;
            readError = Diagnostics.ReadFailure(e);
            UpdateTrayIcon(CurrentTone);
            RefreshTrayCaption();
            live.Children.Clear();
            preview.Children.Clear();
            saved.Text = "暂时无法读取配置";
            Get<TextBlock>("RunSummary").Text = "当前状态未知";
            Get<TextBlock>("ActionHint").Text = "";
            componentSummary.Text = "暂时无法确认 ACE 组件状态";
            Get<TextBlock>("Coverage").Visibility = Visibility.Collapsed;
            Get<TextBlock>("Discovery").Visibility = Visibility.Collapsed;
            componentSummary.Foreground = saved.Foreground = Alert;
            Get<Ellipse>("StatusDot").Fill = Alert;
            Get<Border>("LegacyNote").Visibility = Visibility.Collapsed;
            time.Text = "";
            count.Text = "";
            Get<Border>("DailyBadge").Visibility = Get<Border>("ChinaBadge").Visibility = Visibility.Collapsed;
            Get<Border>("DailyIssue").Visibility = Get<Border>("ChinaIssue").Visibility = Visibility.Collapsed;
            Get<Border>("DailyBusy").Visibility = Visibility.Collapsed;
            Get<Border>("ChinaBusy").Visibility = Visibility.Collapsed;
            Get<Ellipse>("Signal").Fill = Alert;
            apply.Content = "应用所选模式";
            Detail(readError, Alert);
            SetMessage(readError, true);
        }

        private Window ApplyWindow(Mode target, Plan plan)
        {
            return ConfirmMode(target,plan,null);
        }
        private sealed class SwitchOptions
        {
            internal bool Restart;
            internal GameChoices Games;
        }
        private Window ConfirmMode(Mode target,Plan plan,SwitchStretch choice)
        {
            return ReviewSwitch(target,plan,choice,new SwitchOptions { Games=GameChoices.Load() });
        }
        private Window ReviewSwitch(Mode target,Plan plan,SwitchStretch choice,SwitchOptions options)
        {
            bool pause=target==Mode.Daily;
            var rows=new StackPanel();
            if(!pause)
            {
                OfferStretch(rows,choice);
                if(savedDisplay!=null)
                    Note(rows,"已保留拉伸。监视器可能保持禁用，重启后有黑屏风险。",true);
            }
            else if(savedDisplay!=null)
                Note(rows,"保存后自动"+(savedDisplay.Enable?"启用原监视器，":"")+"恢复 "+savedDisplay.Original+
                    (savedDisplay.Scale!=0?" 和原缩放。":"。"),false);
            if(displayProblem!=null)
                Note(rows,"无法读取上次拉伸记录。请在首页核对显示设置，暂不自动重启。",true);
            if(plan.CoverageWarning) Note(rows,"已跳过无法核实的项目，可在「故障诊断」查看。",true);

            if(pause || !OfferGamePreset(rows,options.Games,choice))
                OfferGames(rows,options.Games,target);
            var reboot=new CheckBox { Name="RestartAfterApply",Content="应用成功后重启电脑",
                Foreground=Ink, IsChecked=false, IsEnabled=displayProblem==null && (pause || savedDisplay==null || savedDisplay.Persistent),
                Margin=new Thickness(1,12,0,5),VerticalContentAlignment=VerticalAlignment.Center };
            rows.Children.Add(reboot);
            var summary=Line("",Muted);
            rows.Children.Add(summary);
            var details=new StackPanel { Visibility=Visibility.Collapsed };
            Button expand=null;
            expand=Command("查看变更明细",delegate {
                bool open=details.Visibility!=Visibility.Visible;
                details.Visibility=open ? Visibility.Visible : Visibility.Collapsed;
                expand.Content=open ? "收起变更明细" : "查看变更明细";
            });
            expand.Margin=new Thickness(0,13,0,0);
            rows.Children.Add(expand);
            rows.Children.Add(details);
            Note(details,"无需手动退出 ACE 托盘。无法确认的组件保持不变，已运行的组件不会被强制停止。",false);
            if(plan.MissingNotice!=null) Note(details,plan.MissingNotice,false);
            foreach(Edit edit in plan.Edits)
                if(!edit.GameTransfer || pause || options.Games==null || !options.Games.Covers(edit))
                    ChangeRow(details,edit,true);
            Note(details,state.HasBackup ? "已保留原设置备份。" : "应用前会自动备份原设置。",false);
            return Sheet(pause ? "切换到日常模式" : "切换到 ACE 模式",
                pause ? "暂停 ACE 和本工具的游戏自启，保留你的选择。" : "恢复 ACE 启动设置。请先结束对局。",rows,"确认应用",
                delegate(Button ok) {
                    if(!pause && choice!=null) choice.Bind(ok);
                    Action sync=delegate {
                        options.Restart=reboot.IsEnabled && reboot.IsChecked==true;
                        ok.Content=options.Restart ? "确认应用并重启" : "确认应用";
                        summary.Foreground=options.Restart ? Alert : Muted;
                        summary.Text=options.Restart ? "请先保存工作，核对成功后将立即重启。"+(state.MinimalStartup ? "极简启动已开启。":"")
                            : (plan.Restart ? "保存后需手动重启。":"")+
                              (state.MinimalStartup ? "极简启动已开启，登录后可打开工具核对。" : "下次登录时自动核对一次。");
                    };
                    reboot.Checked+=delegate { sync(); };
                    reboot.Unchecked+=delegate { sync(); };
                    sync();
                });
        }

        private async Task ApplySelected()
        {
            if (exitWait != null)
            {
                exitWait.Cancel();
                apply.IsEnabled = false;
                SetMessage("正在停止等待，模式未更改。",false);
                return;
            }
            if (busy || (!CanApply && !CanAssist)) return;
            Mode target = selected.Value;
            if (!await PrepareSwitch(target) || closed || !CanApply || selected != target) return;
            Plan approved = Current;
            SwitchStretch choice=null;
            var options=new SwitchOptions();
            SetBusy(true);
            try
            {
                await Task.Run(delegate {
                    options.Games=GameChoices.Load();
                    if(target==Mode.Ace) choice=SwitchStretch.Load();
                });
            }
            finally { if(!closed) SetBusy(false); }
            if(closed || selected!=target || approved!=Current || !CanApply) return;
            RefreshDisplayRecord();
            // Use exactly the restore point described in the confirmation.
            var retained=target==Mode.Ace ? savedDisplay : null;
            var restore=target==Mode.Daily ? savedDisplay : null;
            string restoreError=target==Mode.Daily ? displayProblem : null;
            if (ReviewSwitch(target,approved,choice,options).ShowDialog()!=true || closed) return;
            applying = true;
            SetBusy(true);
            string result=null;
            bool stretch=choice!=null && choice.Selected;
            bool committed=false;
            try
            {
                if(stretch)
                {
                    SetMessage("正在保存原显示设置并应用拉伸…",false);
                    await Task.Run(()=>choice.Begin());
                    if(!KeepDisplay(Window,choice.Description,false,false,true))
                        result="已取消切换，原显示设置已恢复。";
                }
                if(result==null)
                {
                    SetMessage(restore==null ? "正在复核预览、备份并保存启动配置…" : "正在保存日常模式并恢复显示设置…",false);
                    Action saveOption=choice!=null && (stretch || choice.Changed || choice.HasPreset) ? new Action(choice.Save) : null;
                    Action recover=restore==null ? null : new Action(()=>RecoverDisplay(restore));
                    var issue=await Task.Run(()=>RetainedDisplay.Commit(target==Mode.Daily,
                        ()=>Engine.Apply(target,approved,saveOption,options.Games),recover));
                    committed=true;
                    if(issue!=null) restoreError=issue.Message;
                    if(restoreError!=null) result="日常模式已保存，显示设置尚未确认恢复。请在首页核对后重试。";
                    else if(restore!=null) result="日常模式已保存，显示设置已恢复　"+restore.Original;
                    else if(stretch) result="已开启拉伸。切回日常模式时自动恢复，也可在首页提前恢复。";
                }
            }
            catch (Exception e)
            {
                result="未能应用模式。"+e.Message;
            }
            if(!committed && stretch)
            {
                try { await Task.Run(()=>choice.Rollback()); }
                catch(Exception e) { result="未确认显示设置已恢复，请在首页重试。"+e.Message; }
            }
            string restartError=null;
            if(committed && options.Restart && restoreError==null && !closed)
            {
                try
                {
                    SetMessage("正在核对模式与显示设置…",false);
                    var now=await Task.Run(()=>Engine.Inspect());
                    var expected=stretch ? choice.ExpectedRecord : retained;
                    var actual=DisplayRecord.Read();
                    bool displayOk=expected==null ? actual==null && !stretch :
                        expected.Persistent && expected.Enable && expected.Matches(actual) &&
                        MonitorDevice.List().Count(m=>m.Id==expected.Monitor && m.Problem==22)==1;
                    bool modeOk=now.Saved==target && !now.LegacyDaily && (!approved.Restart || now.Waiting ||
                        (target==Mode.Ace && now.Driver=="已停止"));
                    bool idle=!now.Components.GameActive && !now.Components.GameUncertain;
                    if(!closed && TrySwitchRestart(options.Restart,committed,modeOk,displayOk,idle,RequestRestart))
                        result="已向 Windows 提交重启请求。";
                    else restartError=!displayOk ? "监视器或恢复记录已变化，请先核对画面。" :
                        !idle ? "仍有游戏运行或状态未知，请先核对游戏状态。" : "启动配置已变化，请刷新后核对。";
                }
                catch(Exception e) { restartError=e.Message; }
                if(restartError!=null) result="模式已保存，未重启电脑。"+restartError;
            }
            applying=false;
            if(!closed)
            {
                if(!committed && result!=null && !result.StartsWith("已取消",StringComparison.Ordinal))
                    MessageBox.Show(Window,result,"未能应用模式",MessageBoxButton.OK,MessageBoxImage.Warning);
                await RefreshView(result);
                if(!closed && restartError!=null)
                    MessageBox.Show(Window,result,"已取消重启",MessageBoxButton.OK,MessageBoxImage.Warning);
                if(!closed && committed && restoreError!=null)
                {
                    SetMessage(result,true);
                    MessageBox.Show(Window,result+"\n\n"+restoreError,"请核对显示设置",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
            }
        }

        private void Note(StackPanel panel, string text, bool warning)
        {
            panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap,
                Foreground = warning ? Alert : Muted, Margin = new Thickness(0,10,0,0), LineHeight = 21 });
        }
        private Window Sheet(string heading, string subheading, StackPanel body, string confirm, Action<Button> setup = null,Action<Button> closeButton=null)
        {
            var area = SystemParameters.WorkArea;
            var dialog = new Window {
                Owner = Window, Title = heading, Width = Math.Min(area.Width,530), MaxHeight = Math.Max(300,Math.Min(area.Height-30,710)),
                SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = Window.FontFamily, FontSize = 14,
                Foreground = Ink, Background = ColorOf("White"), UseLayoutRounding = true
            };
            var page = new DockPanel { Margin = new Thickness(23,19,23,19) };
            var introduction = new StackPanel { Margin = new Thickness(0,0,0,12) };
            introduction.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.Bold, FontSize = 19 });
            Note(introduction,subheading,false);
            DockPanel.SetDock(introduction,Dock.Top);
            page.Children.Add(introduction);
            var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0,20,0,0) };
            var cancel = new Button { Name="SheetClose", Content = confirm == null ? "关闭" : "取消", IsCancel = true,
                MinWidth = 88, Style = (Style)Window.FindResource(typeof(Button)) };
            bottom.Children.Add(cancel);
            if(closeButton!=null) closeButton(cancel);
            if (confirm != null)
            {
                var ok = new Button { Content = confirm, MinWidth = 110, Background = ColorOf("#00796F"), BorderBrush = ColorOf("#00796F"),
                    Foreground = Brushes.White, Tag = "Primary", Margin = new Thickness(10,0,0,0),
                    Style = (Style)Window.FindResource(typeof(Button)) };
                if (setup != null) setup(ok);
                ok.Click += delegate { dialog.DialogResult = true; };
                bottom.Children.Add(ok);
            }
            DockPanel.SetDock(bottom,Dock.Bottom);
            page.Children.Add(bottom);
            page.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            dialog.Content = page;
            Theme.Apply(dialog);
            dialog.Loaded += delegate { cancel.Focus(); };
            return dialog;
        }
        private void FileResult(StackPanel list, string name, string file, bool found)
        {
            bool unreadable = state.UnreadableFiles.Contains(file);
            Row(list,name,found ? "已找到" : unreadable ? "无法读取" : "未找到",found ? Accent : Alert,null,true);
        }
        private void DifferenceRow(StackPanel list,string name,string current,string expected,bool header)
        {
            var row=new Grid { Margin=new Thickness(0,5,0,5) };
            var cells=new[]{name,current,expected};
            for(int index=0;index<cells.Length;index++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition {
                    Width=new GridLength(index==0 ? 46 : 27, GridUnitType.Star) });
                var cell=Line(cells[index],header ? Muted : index==1 ? Alert : Ink);
                if(index>0) cell.TextAlignment=TextAlignment.Right;
                cell.VerticalAlignment=VerticalAlignment.Center;
                Grid.SetColumn(cell,index);
                row.Children.Add(cell);
            }
            list.Children.Add(new Border { Child=row, BorderBrush=Divider, BorderThickness=new Thickness(0,0,0,1) });
        }
        private Window ChecksWindow()
        {
            var list = new StackPanel();
            var page=new StackPanel();
            Window view=null;
            var actions=new WrapPanel { Margin=new Thickness(0,2,0,12) };
            var again=Command("重新检测",delegate { view.DialogResult=true; });
            actions.Children.Add(again);
            if (state == null)
            {
                list.Children.Add(Line("未能完成检查",Alert,true));
                Note(list,readError ?? "请稍后刷新状态。",false);
                list.Children.Add(actions);
                AddSupportCopy(list);
                view=Sheet("故障诊断","本次检查没有更改设置。",list,null);
                return view;
            }
            var summaryBox = new StackPanel();
            bool blocked=state.Components!=null && (state.Components.GameActive || state.Components.GameUncertain);
            bool explain=diagnostic.Problems.Count>0;
            bool needsReview=diagnostic.Warning || displayNeedsReview;
            string headline=explain ? diagnostic.Problems[0] : displayNeedsReview ? "显示设置需要核对" :
                blocked ? "切换显示方案前需要核对占用" : diagnostic.Heading;
            summaryBox.Children.Add(Line(headline,needsReview ? Alert : Ink,true));
            if(displayNeedsReview)
                Note(summaryBox,savedDisplay!=null || displayProblem!=null ? "请在首页查看恢复提示，确认原显示器已连接。" :
                    "请核对主屏连接、设备管理器中的监视器状态和 Windows 显示设置。",false);
            if(explain || state.Waiting)
                Note(summaryBox,diagnostic.Advice.FirstOrDefault() ?? "请展开技术详情核对，再重新检测。",false);
            if(blocked)
            {
                bool unknown=state.Components.GameUncertain;
                Note(summaryBox,unknown ? "暂时无法核实游戏状态。请退出游戏和启动器后重新检测。" :
                    "游戏或启动器仍在运行。请先结束对局，再核对可退出的启动器。",false);
                if(!unknown)
                {
                    var assist=Command("协助退出",delegate { view.Tag="assist"; view.DialogResult=true; });
                    assist.Margin=new Thickness(10,0,0,0);
                    actions.Children.Add(assist);
                }
            }
            else if(!explain && !state.Waiting && !displayNeedsReview)
                Note(summaryBox,state.Audit!=null ? "下次登录时会自动核对。" : "启动配置与"+state.SavedName+"一致。",false);
            if(diagnostic.Problems.Count>1) Note(summaryBox,"另有 "+(diagnostic.Problems.Count-1)+" 项，请展开技术详情。",false);
            page.Children.Add(new Border { Child=summaryBox,Padding=new Thickness(14,10,14,12),
                CornerRadius=new CornerRadius(9), Margin=new Thickness(0,0,0,12),
                Background=ColorOf(needsReview ? "#FEEDD6" : "#ECF9F6") });
            page.Children.Add(Line(DisplayHealthSummary,Muted));
            actions.Margin=new Thickness(0,12,0,14);
            page.Children.Add(actions);
            AddSupportCopy(page);
            Button toggle=null;
            toggle=Command("技术详情",delegate {
                bool show=list.Visibility!=Visibility.Visible;
                list.Visibility=show?Visibility.Visible:Visibility.Collapsed;
                toggle.Content=show?"收起详情":"技术详情";
            });
            list.Visibility=Visibility.Collapsed;
            list.Margin=new Thickness(0,12,0,0);
            toggle.Tag=list;
            toggle.HorizontalAlignment=HorizontalAlignment.Left;
            page.Children.Add(toggle);
            page.Children.Add(list);
            summaryBox = new StackPanel();
            summaryBox.Children.Add(Line(diagnostic.Heading,diagnostic.Warning ? Alert : Accent,true));
            foreach (var problem in diagnostic.Problems) Note(summaryBox,"•  " + problem,true);
            if (diagnostic.Advice.Count > 0)
            {
                var adviceTitle = Line("处理建议",Ink,true);
                adviceTitle.Margin = new Thickness(0,12,0,0);
                summaryBox.Children.Add(adviceTitle);
                foreach (var advice in diagnostic.Advice) Note(summaryBox,advice,false);
            }
            else if (state.Audit != null) Note(summaryBox,"下次登录时会自动核对并记录结果。",false);
            else Note(summaryBox,"启动配置与" + state.SavedName + "一致。",false);
            list.Children.Add(new Border { Child = summaryBox, Padding = new Thickness(14,10,14,12),
                CornerRadius = new CornerRadius(9), Margin = new Thickness(0,0,0,14),
                Background = ColorOf(diagnostic.Warning ? "#FEEDD6" : "#ECF9F6") });
            if(diagnostic.Differences.Length>0)
            {
                list.Children.Add(Line("启动设置差异",Ink,true));
                DifferenceRow(list,"启动项","当前设置",Engine.Name(state.LastApplied.Value),true);
                foreach(var edit in diagnostic.Differences)
                    DifferenceRow(list,edit.Slot.Label,edit.ValueLabel(edit.Before),edit.ValueLabel(edit.After),false);
                list.Children.Add(new Border { Height=14 });
            }
            if (state.Components != null && !String.IsNullOrEmpty(state.Components.Discovery))
            {
                list.Children.Add(Line("疑似新组件 · 仅供核对",ColorOf("#2475CC"),true));
                var info = Line(state.Components.Discovery,Muted);
                info.Margin = new Thickness(0,5,0,12);
                list.Children.Add(info);
            }
            if (state.Daily.InactiveMissing.Length > 0)
            {
                var message = Line("文件缺失且已停止（" + state.Daily.InactiveMissing.Length + " 项）\n" +
                    String.Join("、",state.Daily.InactiveMissing) + "\n保留了这些登记，无需处理。",Muted);
                message.Margin = new Thickness(0,0,0,14);
                list.Children.Add(message);
            }
            if (state.Daily.ResidualMissing.Length > 0)
            {
                var message = Line("仅剩登记（" + state.Daily.ResidualMissing.Length + " 项）\n" +
                    String.Join("、",state.Daily.ResidualMissing) +
                    "\nWindows 未找到对应服务，驱动文件缺失，未检测到加载。保留登记，无需清理。",Muted);
                message.Margin = new Thickness(0,0,0,14);
                list.Children.Add(message);
            }
            foreach (var problem in state.Daily.Issues.Concat(state.Ace.Issues).Distinct())
                Note(list,Diagnostics.Detail(state,problem),problem != Engine.Occupied);
            var fileTitle = Line("文件与权限",Ink,true);
            if (state.Daily.Issues.Count + state.Ace.Issues.Count > 0) fileTitle.Margin = new Thickness(0,12,0,0);
            list.Children.Add(fileTitle);
            Row(list,"配置读取权限", diagnostic.PermissionIssue ? "需核对" : "未发现权限错误",
                diagnostic.PermissionIssue ? Alert : Accent,null,true);
            FileResult(list,"登录检查助手","ModeLogin.exe",state.Helper);
            FileResult(list,"ACE 驱动文件","ACE-BOOT.sys",state.DriverFile);
            FileResult(list,"ACE 托盘程序","ACE-Tray.exe",state.TrayFile);
            list.Children.Add(new Border { Height = 14 });
            list.Children.Add(Line("ACE 组件运行情况", Ink, true));
            if (state.Components != null)
                Note(list,"本次扫描使用" + (state.Components.RuleRevision==0 ? "内置规则" :
                    "签名规则 R" + state.Components.RuleRevision) + "。可在「检查更新」中更新或导入。",false);
            Note(list,componentSummary.Text, state.ActivityWarning);
            if (state.Daily.CoverageWarning) Note(list,state.Daily.WarningDetail,true);
            if (state.Components != null && !String.IsNullOrWhiteSpace(state.Components.Detail))
                Note(list,state.Components.Detail,false);
            Note(list,"已保存的模式决定后续启动，当前状态以本次检查为准。不同版本的组件可能不同，无法核实的组件保持原样。",false);
            if (state.LegacyDaily && diagnostic.Differences.Length==0)
                Note(list,"当前仍沿用旧版日常配置。可在主窗口重新应用日常模式。",true);
            Row(list,"ACE 重复安装检查", state.Duplicates.Summary, state.Duplicates.Warning ? Alert : Accent);
            Note(list,state.Duplicates.Detail,state.Duplicates.Warning);
            foreach (var evidence in state.Duplicates.Evidence) Note(list,evidence,false);
            if (state.Duplicates.Warning) Note(list,"本工具只核对安装信息，不会删除文件或卸载组件。",false);
            Row(list, "内存完整性", state.Integrity + "（保持原值）", Ink);
            Row(list, "此账户的原设置备份", state.HasBackup ? "已保存" : "首次切换时创建", Ink);
            Note(list,"可在「游戏自启」查找支持的游戏。切换模式不会修改内存完整性，也不要求安装某款游戏。",false);
            string summary = "日常模式" + (state.Daily.Issues.Count == 0 ? "可用" :
                Diagnostics.OnlyOccupied(state.Daily) ? "暂有占用" : "需检查") + "　·　ACE 模式" +
                (state.Ace.Issues.Count == 0 ? "可用" : Diagnostics.OnlyOccupied(state.Ace) ? "暂有占用" : "需检查") + "　·　" + state.Checked.ToString("HH:mm:ss");
            view=Sheet("故障诊断", summary, page, null);
            return view;
        }
        private async Task Diagnose()
        {
            if (busy || closed) return;
            while(!closed)
            {
                await RefreshView();
                if(closed || busy) return;
                if(!screenCheck.IsCompleted)
                {
                    SetBusy(true);
                    try { await screenCheck; }
                    finally { if(!closed) SetBusy(false); }
                }
                if(closed) return;
                var view=ChecksWindow();
                if(view.ShowDialog()!=true || closed) return;
                if((string)view.Tag=="assist")
                {
                    SetBusy(true);
                    try { await PrepareDisplayChange(Window); }
                    catch(Exception) { if(!closed) MessageBox.Show(Window,"退出未完成，请手动退出后重新检测。","故障诊断"); }
                    finally { if(!closed) SetBusy(false); }
                }
            }
        }
        private Window RecoveryWindow(Plan original)
        {
            var rows = new StackPanel();
            if (original.Issues.Count > 0)
            {
                foreach (string issue in original.Issues) Note(rows, issue,true);
                return Sheet("暂时无法恢复", "原备份与当前配置已保留。",rows,null);
            }
            var changes = original.Edits.Where(e => !Baseline.IsRecord(e)).ToArray();
            foreach (var edit in changes) ChangeRow(rows,edit);
            bool same = changes.Length == 0;
            if (same) Note(rows,"当前设置与备份已一致。可以结束本次备份，下次切换将重新创建。",false);
            else Note(rows,"请先退出使用 ACE 的游戏和启动器。只恢复本工具改动过的项目，恢复成功后会清除这份备份。" +
                (changes.Any(e => e.Slot.Service != null) ? "请在重启后核对组件状态。" : "自启项在下次登录时生效。"),false);
            return Sheet("恢复原设置", "本机首次备份时间　" + original.BackupTime.Value.ToString("yyyy-MM-dd HH:mm:ss"),
                rows, same ? "结束备份" : "确认恢复");
        }

        private async Task RestoreOriginal()
        {
            if (busy || state == null || !state.HasBackup) return;
            string result = null;
            SetBusy(true);
            SetMessage("正在核对备份与当前配置…",false);
            try
            {
                Plan original = await Task.Run(() => Engine.Recovery(new SystemStore(),false));
                if (closed) return;
                if (RecoveryWindow(original).ShowDialog() == true && original.Issues.Count == 0)
                {
                    applying = true;
                    SetMessage("正在恢复原设置…",false);
                    await Task.Run(() => Engine.Restore(original));
                    result = original.Edits.Count == 1 ? "已结束备份。当前配置保持不变。" :
                        original.Edits.Any(e => e.Slot.Service != null) ? "已恢复原设置，请在重启后核对驱动。" : "已恢复原设置，自启项在下次登录时生效。";
                    selected = null;
                }
            }
            catch (Exception error)
            {
                if (!closed) MessageBox.Show(Window,error.Message,"未能恢复",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
            finally { applying = false; }
            if (!closed) await RefreshView(result);
        }

        private string Report()
        {
            string info = state.ReportWithStatus(TrayStatus);
            if(diagnostic.DifferenceSummary!=null) info+="\r\n"+diagnostic.DifferenceSummary;
            if (!selected.HasValue) return info;
            info += "\r\n所选模式　" + Engine.Name(selected.Value);
            if (Current.Issues.Count > 0) return info + "\r\n检查未通过，共 " + Current.Issues.Count + " 项。";
            if (Current.Edits.Count == 0) return info + "\r\n无需更改。";
            return info + "\r\n预览（尚未应用）\r\n" + String.Join("\r\n",
                Current.Edits.Select(e => ChangeLabel(e) + "　" + ChangeText(e)));
        }

        private void CopyReport()
        {
            if (busy || state == null) return;
            try
            {
                Clipboard.SetText(Report());
                SetMessage("已复制运行状态和配置摘要。", false);
            }
            catch (Exception) { SetMessage("剪贴板暂时不可用，请稍后再试。", true); }
        }

        internal static bool TrySwitchRestart(bool requested,bool committed,bool modeOk,bool displayOk,bool idle,Action restartNow)
        {
            if(!requested || !committed || !modeOk || !displayOk || !idle) return false;
            restartNow();
            return true;
        }
        private static void RequestRestart()
        {
            string utility = System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            using (Process request = Process.Start(new ProcessStartInfo(utility, "/r /t 0")
                { UseShellExecute = false, CreateNoWindow = true }))
            {
                request.WaitForExit();
                if (request.ExitCode != 0)
                    throw new InvalidOperationException("Windows 未接受重启请求，返回码 " + request.ExitCode + "。");
            }
        }
        private async Task RestartComputer()
        {
            if (busy || !CanRestart) return;
            if(RefreshDisplayRecord() && (state.Saved!=Mode.Ace || savedDisplay==null || !savedDisplay.Persistent))
            {
                if(MessageBox.Show(Window,"上次拉伸仍有恢复记录。为避免带着禁用的监视器重启，先恢复显示设置吗？恢复后会再请你确认重启。",
                    "重启前恢复画面",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                await RestoreHome();
                if(closed || RefreshDisplayRecord() || busy || !CanRestart) return;
            }
            Mode mode = state.Saved.Value;
            string question = "电脑将按已保存的「" + Engine.Name(mode) + "」重新启动。\n\n请先保存所有工作。现在重启吗？";
            if(savedDisplay!=null && savedDisplay.Persistent)
                question="将保留拉伸，监视器重启后仍会禁用，存在黑屏风险。可取消后在首页恢复显示设置。\n\n"+question;
            if (MessageBox.Show(Window, question, "确认重启", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            SetBusy(true);
            SetMessage("正在核对已保存的配置…", false);
            try
            {
                Snapshot now = await Task.Run(() => Engine.Inspect());
                if (closed) return;
                if (now.Saved != mode || !(now.Waiting || (now.Saved == Mode.Ace && now.Driver == "已停止")))
                {
                    notice = null;
                    Display(now);
                    SetMessage("启动配置发生了变化，已取消重启。请重新核对。", true);
                    return;
                }
                RequestRestart();
                SetMessage("已向 Windows 提交重启请求。", false);
            }
            catch (Exception e)
            {
                if (!closed) MessageBox.Show(Window, e.Message, "无法重启", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { if (!closed) SetBusy(false); }
        }
    }
}
