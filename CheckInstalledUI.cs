using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class CheckInstalledUI
{
    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
    static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate { frame.Continue = false; }));
        Dispatcher.PushFrame(frame);
    }
    static void Until(Func<bool> done)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            Pump();
            if (done()) return;
            Thread.Sleep(20);
        } while (timer.ElapsedMilliseconds < 15000);
        throw new TimeoutException("UI read timeout");
    }
    private static void VerifyFooter(Window window)
    {
        window.UpdateLayout();
        foreach(string key in new[]{"QuickSwitch","Apply","Restart","DiagnoseNow"})
        {
            var button=(Button)window.FindName(key);
            if(button==null || !button.IsVisible) continue;
            var panel=(FrameworkElement)button.Parent;
            var slot=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(panel);
            var bottom=button.TranslatePoint(new Point(0,button.ActualHeight),panel).Y;
            Require(bottom<=slot.Height+0.1 && button.ActualHeight>=button.MinHeight-0.1,
                key+" clipped by footer: "+bottom+" / "+slot.Height);
        }
    }
    private static void Capture(Window window, string path, double scale)
    {
        Pump();
        window.UpdateLayout();
        VerifyFooter(window);
        var visual = (FrameworkElement)window.Content;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth * scale), (int)Math.Ceiling(visual.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        var canvas = new DrawingVisual();
        using (var g = canvas.RenderOpen())
        {
            var bounds = new Rect(0, 0, visual.ActualWidth, visual.ActualHeight);
            g.DrawRectangle(window.Background, null, bounds);
            g.DrawRectangle(new VisualBrush(visual) { Stretch = Stretch.None, AlignmentX=AlignmentX.Left, AlignmentY=AlignmentY.Top }, null, bounds);
        }
        bmp.Render(canvas);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using (var file = File.Create(path + ".png")) encoder.Save(file);
    }
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object Field(object item, string name)
    {
        Type type = item.GetType();
        var field = type.GetField(name,Private);
        if (field != null) return field.GetValue(item);
        var property = type.GetProperty(name,Private);
        Require(property != null, "Missing " + type.Name + "." + name);
        return property.GetValue(item,null);
    }
    private static void Put(object item, string name, object value)
    {
        var field = item.GetType().GetField(name,Private);
        if (field != null) field.SetValue(item,value);
        else item.GetType().GetProperty(name,Private).SetValue(item,value,null);
    }
    private static Color Tone(object ui, string brush)
    {
        var source = ui.GetType().GetField(brush,BindingFlags.NonPublic | BindingFlags.Static);
        return ((SolidColorBrush)source.GetValue(null)).Color;
    }
    private static Color TextColor(TextBlock block)
    {
        return ((SolidColorBrush)block.Foreground).Color;
    }
    private static void CheckDetails(Window window, bool expanded)
    {
        var toggle = window.FindName("DetailsToggle") as Button;
        var body = window.FindName("DetailsBody") as FrameworkElement;
        Require(toggle != null && toggle.IsVisible && toggle.IsEnabled && body != null,
            "No details disclosure on the compact page");
        Require(body.IsVisible == expanded && (expanded || body.Visibility == Visibility.Collapsed),
            "Details should be " + (expanded ? "expanded" : "collapsed"));
        foreach (string key in new[] {"Live","Preview","ComponentSummary","History","Copy"})
            Require(((FrameworkElement)window.FindName(key)).IsVisible == expanded, key + " outside disclosure");
        foreach (string key in new[] {"Saved","RunSummary","More","Refresh","Updates"})
            Require(((FrameworkElement)window.FindName(key)).IsVisible, key + " should remain visible");
        var quick=(Button)window.FindName("QuickSwitch");
        bool compact=quick.IsVisible && !expanded;
        foreach (string key in new[] {"Daily","China"})
            Require(((FrameworkElement)window.FindName(key)).IsVisible != compact,key+" mode selection visibility");
        if (compact) Require(!((FrameworkElement)window.FindName("Count")).IsVisible &&
            !((Button)window.FindName("Apply")).IsVisible && quick.IsEnabled,"Compact home must have only one switch action");
        else Require(quick.IsVisible || ((Button)window.FindName("Apply")).IsVisible ||
            ((Button)window.FindName("Restart")).IsVisible || ((Button)window.FindName("DiagnoseNow")).IsVisible ||
            ((FrameworkElement)window.FindName("Modes")).IsVisible,"Missing primary action");
        Require(!String.IsNullOrWhiteSpace(((TextBlock)window.FindName("Saved")).Text),
            "Missing saved state");
    }
    private static void CheckHomeScreen(Window window,bool minimal)
    {
        var resolution=window.FindName("HomeResolution") as TextBlock;
        var stretch=window.FindName("HomeStretch") as TextBlock;
        Require(resolution!=null && stretch!=null,"Missing desktop summary");
        Until(()=>resolution.Text!="正在读取…");
        window.UpdateLayout();
        Require(resolution.IsVisible && stretch.IsVisible && !String.IsNullOrWhiteSpace(stretch.Text) &&
            (resolution.Text.Contains(" × ") || resolution.Text=="暂不可用"),"Home screen state missing");
        var scheme=window.FindName("HomeScheme") as Button;
        Require(scheme!=null && scheme.IsVisible && ShowsText(window,"显示方案") && ShowsText(window,"运行正常") &&
            !((TextBlock)window.FindName("RunSummary")).Text.Contains("驱动"),"Technical summary on normal home");
        Require(resolution.ActualHeight<=30 && stretch.ActualHeight<=30,"Home readout wrapped unexpectedly");
        var login=window.FindName("HomeMinimal") as TextBlock;
        Require(login!=null && login.IsVisible && login.Text==(minimal?"已开启":"未开启") &&
            ShowsText(window,"极简启动") && login.ActualHeight<=30,"Minimal startup should be visible on the compact home");
        var rate=window.FindName("HomeRate") as TextBlock;
        Require(rate!=null && rate.IsVisible && ShowsText(window,"当前画面") &&
            Math.Abs(rate.TranslatePoint(new Point(),window).Y-resolution.TranslatePoint(new Point(),window).Y)<2 &&
            rate.TranslatePoint(new Point(),window).X>resolution.TranslatePoint(new Point(),window).X+resolution.ActualWidth &&
            rate.TranslatePoint(new Point(),window).X+rate.ActualWidth<window.ActualWidth-12,
            "Resolution and refresh rate must share one visible current-picture row");
        Require(scheme.TranslatePoint(new Point(),window).Y>login.TranslatePoint(new Point(),window).Y+login.ActualHeight &&
            scheme.ActualWidth>=205 && scheme.ActualHeight>=32,"Scheme needs a separate, readable row under the mode");
        Require(((ScrollViewer)window.FindName("BodyScroll")).ScrollableHeight<=0.5,"Compact home requires scrolling");
    }
    private static void ToggleDetails(Window window, bool expand)
    {
        CheckDetails(window,!expand);
        var daily = (RadioButton)window.FindName("Daily");
        var china = (RadioButton)window.FindName("China");
        var apply = (Button)window.FindName("Apply");
        var count = (TextBlock)window.FindName("Count");
        bool? beforeDaily = daily.IsChecked, beforeAce = china.IsChecked;
        bool beforeAction = apply.IsEnabled;
        string beforeCount = count.Text;
        ((Button)window.FindName("DetailsToggle")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
        window.UpdateLayout();
        CheckDetails(window,expand);
        Require(beforeDaily == daily.IsChecked && beforeAce == china.IsChecked &&
            beforeAction == apply.IsEnabled && beforeCount == count.Text,
            "Opening details altered selection, preview, or availability");
    }
    private static void CheckCoverage(object ui, Window window)
    {
        var plan = Field(Field(ui,"state"),"Daily");
        var coverage = (TextBlock)window.FindName("Coverage");
        bool warning = (bool)Field(plan,"CoverageWarning");
        int missing = ((string[])Field(plan,"InactiveMissing")).Length;
        int residue = ((string[])Field(plan,"ResidualMissing")).Length;
        bool hasNotice = warning || missing + residue != 0;
        bool expanded = ((FrameworkElement)window.FindName("DetailsBody")).IsVisible;
        Require((coverage.Visibility == Visibility.Visible) == hasNotice &&
            coverage.IsVisible == (hasNotice && expanded), "Missing or stale component notice");
        if (!hasNotice) return;
        Require(TextColor(coverage) == Tone(ui,warning ? "Alert" : "Muted"), "Incorrect component notice color");
        if (!warning && residue > 0) Require(coverage.Text.Contains(residue.ToString()) && coverage.Text.Contains("仅剩登记"),
            "Residual registrations should have a separate count");
        if (!warning && missing > 0) Require(coverage.Text.Contains(missing.ToString()) && coverage.Text.Contains("停止"),
            "Missing-file notice should say how many entries are stopped");
    }
    private static void VerifyLastRow(StackPanel list)
    {
        DependencyObject parent = list;
        while (parent != null && !(parent is ScrollViewer)) parent = VisualTreeHelper.GetParent(parent);
        var scroller = parent as ScrollViewer;
        Require(scroller != null, "Long list needs a scrollable parent");
        var last = (FrameworkElement)list.Children[list.Children.Count - 1];
        Require(last.IsVisible && last.ActualHeight > 0, "Last row not rendered");
        last.BringIntoView();
        Pump();
        scroller.UpdateLayout();
        double top = last.TranslatePoint(new Point(0,0),scroller).Y;
        double bottom = last.TranslatePoint(new Point(0,last.ActualHeight),scroller).Y;
        Require(top >= -1 && bottom > 0 && bottom <= scroller.ActualHeight + 1, "Last row is unreachable");
        scroller.ScrollToTop();
        Pump();
    }
    private static void VerifyPreview(object ui, Window window, bool daily)
    {
        object snapshot = Field(ui,"state");
        object plan = Field(snapshot,daily ? "Daily" : "Ace");
        int issues = ((IList)Field(plan,"Issues")).Count;
        int edits = ((IList)Field(plan,"Edits")).Count;
        var apply = (Button)window.FindName("Apply");
        var count = (TextBlock)window.FindName("Count");
        var preview = (StackPanel)window.FindName("Preview");
        CheckDetails(window,false);
        Require((issues==0 && edits==0 || count.IsVisible) && !String.IsNullOrWhiteSpace(count.Text),"No preview count for a pending change");
        if ((bool)Field(ui,"CanAssist"))
        {
            Require(issues == 1 && edits > 0 && apply.IsEnabled && (string)apply.Content == "协助退出…" &&
                count.Text == "等待退出","Occupied mode must offer assistance only");
            return;
        }
        Require(apply.IsEnabled == (issues == 0 && edits > 0), "Apply must match inspected plan");
        if (issues > 0) Require(count.Text == "暂不可用", "Issue flag missing");
        else if (edits == 0) Require(count.Text == "无需更改", "No-op flag missing");
        else
        {
            Require(count.Text == edits + " 项变更" && preview.Children.Count == edits + 1, "Truncated preview");
            string expected = !daily ? "应用 ACE 模式" : (bool)Field(snapshot,"LegacyDaily") ? "重新应用日常模式" : "应用日常模式";
            Require((string)apply.Content == expected, "Unexpected apply action");
        }
    }
    // Only the isolated selection sheet is clicked. No process, apply or restart handlers run.
    private static void ExitChoices(object ui, Window window, string prefix)
    {
        Type type = ui.GetType();
        Assembly asm = type.Assembly;
        var state = Field(ui,"state");
        var plan = Field(state,"Daily");
        var issues = (IList)Field(plan,"Issues");
        var previous = Field(state,"Components");
        var report = Activator.CreateInstance(previous.GetType(),true);
        var occupied = asm.GetType("LocalAceSwitch.Engine",true).GetField("Occupied",
            BindingFlags.Static|BindingFlags.NonPublic).GetRawConstantValue();
        Put(report,"GameActive",true);
        Put(report,"GameProcesses",2);
        Put(report,"Busy",true);
        Put(report,"Summary","检测到游戏相关活动");
        Put(state,"Components",report);
        var render = new Action(delegate {
            type.GetMethod("Display",Private).Invoke(ui,new[]{state});
            type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{false});
            Pump();
        });
        issues.Add(occupied);
        render();
        VerifyPreview(ui,window,true);
        Require((bool)Field(ui,"CanAssist") && !(bool)Field(ui,"CanApply"),"Assist cannot commit");
        Capture(window,prefix+"-occupied",1);
        var target = asm.GetType("LocalAceSwitch.ExitTarget",true);
        var listType = typeof(System.Collections.Generic.List<>).MakeGenericType(target);
        var options = (IList)Activator.CreateInstance(listType);
        var selected = (IList)Activator.CreateInstance(listType);
        foreach(bool game in new[]{true,false})
        {
            var item=Activator.CreateInstance(target,true);
            Put(item,"Name","示例游戏");
            Put(item,"Game",game);
            Put(item,"Tray",!game);
            Put(item,"Path",game ? @"D:\Example\Game.exe" : @"F:\Example\Launcher\无畏契约登录器.exe");
            Put(item,"Pid",game ? 100 : 101);
            options.Add(item);
        }
        var review=type.GetMethod("DisplayExitReview",Private);
        PreviewWindow((Window)review.Invoke(ui,new object[]{report,options,selected}),prefix+"-display-game",dialog=>{
            Require(FindCommand<Button>(dialog,"协助退出")==null && FindCommand<Button>(dialog,"重新检测")!=null &&
                ShowsText(dialog,"结束对局"),"Do not offer to close an active match");
        });
        var clients=(IList)Activator.CreateInstance(listType);
        clients.Add(options[1]);
        Put(report,"activePaths",new System.Collections.Generic.Dictionary<string,int>{{(string)Field(options[1],"Path"),2}});
        PreviewWindow((Window)review.Invoke(ui,new object[]{report,clients,selected}),prefix+"-display-assist",dialog=>{
            var confirmExit=FindCommand<Button>(dialog,"协助退出");
            var body=(StackPanel)((ScrollViewer)((DockPanel)dialog.Content).Children[2]).Content;
            var box=body.Children.OfType<CheckBox>().Single();
            Require(confirmExit!=null && !confirmExit.IsEnabled && box.IsChecked==false &&
                FindCommand<Button>(dialog,"重新检测")!=null,"Display exit needs explicit selection");
            box.IsChecked=true;
            Require(confirmExit.IsEnabled && selected.Count==0,"Selection alone must not make a request");
        });
        Put(report,"activePaths",null);
        Require(selected.Count==0,"A cancelled review must not grant any consent");
        foreach(bool confirm in new[]{false,true})
        {
            var dialog=(Window)type.GetMethod("ExitReview",Private).Invoke(ui,new object[]{options,selected});
            dialog.WindowStartupLocation=WindowStartupLocation.Manual;
            dialog.Top=dialog.Left=-22000;
            dialog.Opacity=0;
            dialog.ContentRendered+=delegate {
                var dock=(DockPanel)dialog.Content;
                var bar=(StackPanel)dock.Children[1];
                var body=(StackPanel)((ScrollViewer)dock.Children[2]).Content;
                var boxes=body.Children.OfType<CheckBox>().ToArray();
                var ok=(Button)bar.Children[1];
                Require(boxes.Length==2 && boxes.All(b => b.IsChecked==false) &&
                    (string)ok.Content=="仅等待退出","Game must be opt-in");
                boxes[1].IsChecked=true;
                Require((string)ok.Content=="请求退出 1 个程序" && ShowsText(dialog,"托盘启动器") &&
                    ShowsText(dialog,"托盘菜单选择"),"Selected client and tray explanation");
                if (!confirm) Capture(dialog,prefix+"-exit-assist",1);
                if (confirm) ok.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else dialog.DialogResult=false;
            };
            Require(dialog.ShowDialog()==confirm && (confirm ? selected.Count==1 && selected[0]==options[1] : selected.Count==0),
                "Approval should include only the chosen launcher");
        }
        options.RemoveAt(0);
        Put(report,"GameProcesses",7);
        Put(report,"TrayClientProcesses",7);
        Put(report,"activePaths", new System.Collections.Generic.Dictionary<string,int>(StringComparer.OrdinalIgnoreCase) {
            { (string)Field(options[0],"Path"),7 } });
        PreviewWindow((Window)type.GetMethod("ExitReview",Private).Invoke(ui,new object[]{options,selected}),
            prefix+"-tray-exit",delegate(Window dialog) {
                var dock=(DockPanel)dialog.Content;
                var body=(StackPanel)((ScrollViewer)dock.Children[2]).Content;
                var box=body.Children.OfType<CheckBox>().Single();
                var ok=(Button)((StackPanel)dock.Children[1]).Children[1];
                Require(box.IsChecked==true && (string)ok.Content=="请求退出 1 个程序","single launcher");
                box.IsChecked=false;
                Require((string)ok.Content=="仅等待退出","unchecked tray launcher");
            });
        Put(options[0],"Shared",true);
        Put(options[0],"Name","WeGame");
        Put(options[0],"Path",@"E:\WeGame\WeGame.exe");
        PreviewWindow((Window)type.GetMethod("ExitReview",Private).Invoke(ui,new object[]{options,selected}),
            prefix+"-shared-exit",delegate(Window dialog) {
                var dock=(DockPanel)dialog.Content;
                var body=(StackPanel)((ScrollViewer)dock.Children[2]).Content;
                var box=body.Children.OfType<CheckBox>().Single();
                var ok=(Button)((StackPanel)dock.Children[1]).Children[1];
                Require(box.IsChecked==false && ShowsText(dialog,"WeGame 可保留"),"opt-in shared platform");
                box.IsChecked=true;
                Require((string)ok.Content=="请求退出 1 个程序","explicit consent");
                box.IsChecked=false;
            });
        Put(report,"activePaths",null);
        Put(report,"TrayClientProcesses",0);
        issues.Add("其他核验问题");
        render();
        Require(!(bool)Field(ui,"CanAssist") && !((Button)window.FindName("Apply")).IsEnabled,"Mixed blockers");
        issues.Clear();
        Put(report,"GameActive",false);
        Put(report,"GameProcesses",0);
        Put(report,"CanPause",true);
        render();
        Require((bool)Field(ui,"CanApply") && !(bool)Field(ui,"CanAssist"),"Tray-only must not require exit");
        PreviewWindow((Window)type.GetMethod("ExitReview",Private).Invoke(ui,new object[]{options,selected}),
            prefix+"-optional-platform",delegate(Window dialog) {
                var dock=(DockPanel)dialog.Content;
                var body=(StackPanel)((ScrollViewer)dock.Children[2]).Content;
                var ok=(Button)((StackPanel)dock.Children[1]).Children[1];
                Require(body.Children.OfType<CheckBox>().Single().IsChecked==false && (string)ok.Content=="保留并继续",
                    "WeGame can be kept without waiting");
            });
        Put(state,"Components",previous);
        render();
        Console.WriteLine("PASS occupied preview, cancel, launcher-only consent, mixed blockers and tray-only confirmation");
    }
    // Modify only the in-memory snapshot after the last refresh. No apply or restart handlers are invoked.
    private static void PreviewLegacy(object ui, Window window, string prefix)
    {
        Type type = ui.GetType();
        Assembly asm = type.Assembly;
        object snapshot = Field(ui,"state");
        Put(snapshot,"LastApplied",null);
        object plan = Field(snapshot,"Daily");
        IList edits = (IList)Field(plan,"Edits");
        edits.Clear();
        ((IList)Field(plan,"Issues")).Clear();
        var from = asm.GetType("LocalAceSwitch.Setting",true).GetMethod("From",BindingFlags.Static | BindingFlags.NonPublic);
        for (int i=0;i<12;i++)
        {
            var edit = Activator.CreateInstance(asm.GetType("LocalAceSwitch.Edit",true),true);
            var slot = Activator.CreateInstance(asm.GetType("LocalAceSwitch.Slot",true),true);
            Put(slot,"Path","Test");
            Put(slot,"Name",i == 0 ? "PausedComponents" : i == 1 ? "仅用于界面测试的长组件名称，用来验证自动换行" : "模拟组件 " + i);
            Put(edit,"Slot",slot);
            Put(edit,"Before",from.Invoke(null,new object[]{0}));
            Put(edit,"After",from.Invoke(null,new object[]{1}));
            edits.Add(edit);
        }
        Put(snapshot,"LegacyDaily",true);
        Put(snapshot,"HasPause",false);
        Put(snapshot,"Audit",null);
        Put(snapshot,"LocalRestart",null);
        bool minimal=(bool)Field(snapshot,"MinimalStartup");
        Put(ui,"selected",null);
        type.GetMethod("Display",Private).Invoke(ui,new[]{snapshot});
        type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{false});
        window.UpdateLayout();
        Require(((RadioButton)window.FindName("Daily")).IsChecked == true && ((Border)window.FindName("LegacyNote")).IsVisible &&
            !((Border)window.FindName("DailyBadge")).IsVisible && !((Button)window.FindName("Restart")).IsEnabled,
            "Legacy state must offer review without claiming it has been applied");
        VerifyPreview(ui,window,true);
        ToggleDetails(window,true);
        var preview = (StackPanel)window.FindName("Preview");
        Require(ShowsText(preview,"自动保存") && ShowsText(preview,"模拟组件 11"), "Missing first or last edit");
        Require(((FrameworkElement)preview.Children[1]).ActualHeight > 42, "Long component name should wrap");
        Capture(window,prefix + "-legacy",1);
        VerifyLastRow(preview);
        Put(snapshot,"MinimalStartup",true);
        type.GetMethod("ShowPreview",Private).Invoke(ui,null);
        window.UpdateLayout();
        Require(ShowsText(preview,"打开工具核对") && !ShowsText(preview,"自动核对一次"),
            "Minimal startup must not promise a login audit");
        Put(snapshot,"MinimalStartup",minimal);
        type.GetMethod("ShowPreview",Private).Invoke(ui,null);
        ToggleDetails(window,false);
        ExitChoices(ui,window,prefix);
        var review = (Window)type.GetMethod("ApplyWindow",Private).Invoke(ui,new[]{Field(ui,"selected"),plan});
        PreviewWindow(review,prefix + "-daily-confirm",delegate(Window dialog)
        {
            var reboot=FindCommand<CheckBox>(dialog,"应用成功后重启电脑");
            Require(reboot!=null && reboot.IsChecked==false && reboot.IsVisible && reboot.IsEnabled,
                "Restart must be an explicit choice for each switch");
            Require(FindCommand<Button>(dialog,"确认应用")!=null && !ShowsText(dialog,"模拟组件 11"),
                "Compact review should keep details folded and allow a plain apply");
            reboot.IsChecked=true;
            Pump();
            Require(FindCommand<Button>(dialog,"确认应用并重启")!=null && ShowsText(dialog,"保存工作"),
                "Opt-in must clearly warn and change the confirmation button");
            reboot.IsChecked=false;
            Require(FindCommand<Button>(dialog,"确认应用")!=null,"Cancelling restart did not restore the action");
            var expand=FindCommand<Button>(dialog,"查看变更明细");
            Require(expand!=null,"Missing review details");
            expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            Require(ShowsText(dialog,"无需手动退出 ACE 托盘") && ShowsText(dialog,"重启") &&
                ShowsText(dialog,"无法确认的组件保持不变") && ShowsText(dialog,"模拟组件 11"), "Incomplete confirmation");
            var body = (ScrollViewer)((DockPanel)dialog.Content).Children[2];
            var list=(StackPanel)body.Content;
            VerifyLastRow((StackPanel)list.Children[list.Children.Count-1]);
            Capture(dialog,prefix+"-confirm-expanded",1);
        });
        Require(edits.Count == 12 && (bool)Field(snapshot,"LegacyDaily"), "Review changed the old plan");
        // Simulate a restart request only with a counter. Never call the OS restart entry point.
        var request=type.GetMethod("TrySwitchRestart",BindingFlags.NonPublic|BindingFlags.Static);
        Require(request!=null,"Missing guarded restart after save");
        int calls=0;
        Action count=delegate { calls++; };
        for(int mask=0;mask<32;mask++)
        {
            bool ran=(bool)request.Invoke(null,new object[]{ (mask&1)!=0,(mask&2)!=0,(mask&4)!=0,
                (mask&8)!=0,(mask&16)!=0,count });
            Require(ran==(mask==31) && calls==(ran?1:0),"Unsafe restart after partial or cancelled switch");
        }
        Console.WriteLine("PASS switch restart guarded by consent, commit, mode, display and game checks");
        Put(snapshot,"LegacyDaily",false);
        edits.Clear();
        type.GetMethod("Display",Private).Invoke(ui,new[]{snapshot});
        type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{false});
        VerifyPreview(ui,window,true);
        Require(((Border)window.FindName("DailyBadge")).Visibility==Visibility.Visible && !((Border)window.FindName("LegacyNote")).IsVisible &&
            !((Button)window.FindName("Apply")).IsEnabled, "Applied daily configuration should no longer prompt");
        Console.WriteLine("PASS simulated legacy review, full 12-item preview, confirmation, saved state");
        var audit = Activator.CreateInstance(asm.GetType("LocalAceSwitch.StartupAudit",true),true);
        Put(audit,"Boot",Field(snapshot,"Boot"));
        Put(audit,"Restart",true);
        Put(snapshot,"Audit",audit);
        type.GetMethod("Display",Private).Invoke(ui,new[]{snapshot});
        type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{false});
        window.UpdateLayout();
        Require(((Button)window.FindName("Restart")).IsVisible && ((Button)window.FindName("Restart")).IsEnabled &&
            !((Button)window.FindName("Apply")).IsVisible && ((TextBlock)window.FindName("Saved")).Text.Contains("待重启"),
            "Expected a single restart action after saving");
        ToggleDetails(window,true);
        ToggleDetails(window,false);
        Put(snapshot,"Audit",null);
        Put(snapshot,"MinimalStartup",true);
        Put(snapshot,"LocalRestart",audit);
        type.GetMethod("Display",Private).Invoke(ui,new[]{snapshot});
        type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{false});
        window.UpdateLayout();
        Require(((Button)window.FindName("Restart")).IsVisible && ShowsText(window,"重启后打开工具核对"),
            "Minimal startup must retain restart instructions without an audit");
        Put(snapshot,"LocalRestart",null);
        Put(snapshot,"MinimalStartup",minimal);
        type.GetMethod("Display",Private).Invoke(ui,new[]{snapshot});
        type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{false});
        Require(!((Button)window.FindName("Restart")).IsVisible, "Stale restart action");
        Console.WriteLine("PASS simulated restart prompt clears after refresh");
    }
    private static void PreviewWindow(Window sheet, string path, Action<Window> verify = null)
    {
        sheet.ShowActivated = false;
        sheet.ShowInTaskbar = false;
        sheet.WindowStartupLocation = WindowStartupLocation.Manual;
        sheet.Left = -22000;
        sheet.Top = -22000;
        sheet.Opacity = 0;
        sheet.Show();
        try
        {
            Capture(sheet,path,1);
            if (verify != null) verify(sheet);
        }
        finally { sheet.Close(); }
    }
    private static void PreviewDisplayRecovery(object ui,Window main,string prefix)
    {
        var type=ui.GetType();
        var present=type.GetMethod("PresentDisplayRecord",Private);
        var record=Activator.CreateInstance(type.Assembly.GetType("LocalAceSwitch.DisplayRecord",true),true);
        var before=Field(record,"Original");
        Put(before,"X",1920u); Put(before,"Y",1080u); Put(before,"Hz",720u);
        Put(record,"Original",before);
        Put(record,"Monitor",@"DISPLAY\NONEXISTENT\TEST"); Put(record,"Link","unavailable");
        var undo=(Button)main.FindName("UndoStretch");
        var banner=(Border)main.FindName("DisplayRecovery");
        try
        {
            present.Invoke(ui,new object[]{record,null});
            Pump();
            var stretch=(TextBlock)main.FindName("HomeStretch");
            for(int i=0;i<120 && stretch.Text=="检查中";i++) { System.Threading.Thread.Sleep(20);Pump(); }
            Require(stretch.Text=="待核对" && undo.IsVisible && undo.IsEnabled && banner.IsVisible &&
                (string)undo.Content=="恢复显示设置" && ShowsText(main,"无法核实原监视器"),"Recovery action hidden");
            Capture(main,prefix+"-retained",1);
            var daily=Enum.Parse(type.Assembly.GetType("LocalAceSwitch.Mode",true),"Daily");
            var plan=Field(Field(ui,"state"),"Daily");
            var review=type.GetMethod("ApplyWindow",Private);
            Put(record,"Enable",true); Put(record,"Scale",3);
            Put(ui,"savedDisplay",record);
            PreviewWindow((Window)review.Invoke(ui,new[]{daily,plan}),prefix+"-daily-restore",delegate(Window sheet)
            {
                Require(ShowsText(sheet,"自动启用原监视器") && ShowsText(sheet,"1920 × 1080") &&
                    ShowsText(sheet,"720 Hz 和原缩放"),"Missing daily recovery preview");
            });
            Put(ui,"savedDisplay",null);
            Put(ui,"displayProblem",null);
            PreviewWindow((Window)review.Invoke(ui,new[]{daily,plan}),prefix+"-daily-plain",delegate(Window sheet)
            {
                Require(!ShowsText(sheet,"原监视器") && !ShowsText(sheet,"原缩放"),"No record should offer no recovery");
            });
            PreviewWindow((Window)type.GetMethod("RecoverySheet",Private).Invoke(ui,new object[]{record,null}),
                prefix+"-restore-panel",delegate(Window popup)
            {
                Require(ShowsText(popup,"1920 × 1080") && ShowsText(popup,"已保留拉伸"),"Target missing");
            });
            present.Invoke(ui,new object[]{null,"Unavailable"});
            Require((string)undo.Content=="查看原因" && stretch.Text=="待核对","Unreadable record");
            present.Invoke(ui,new object[]{null,null});
            Until(()=>stretch.Text!="检查中");
            Require(!banner.IsVisible && new[]{"原生显示","非原生显示","显示异常","待核对"}.Contains(stretch.Text),"Empty recovery action visible");
        }
        finally { type.GetMethod("RefreshDisplayRecord",Private).Invoke(ui,null); }
        Console.WriteLine("PASS one-click recovery banner, details, invalid and cleared state (no display writes)");
    }
    private static void PreviewSwitchStretch(object ui,string prefix)
    {
        var type=ui.GetType();
        var option=type.GetNestedType("SwitchStretch",BindingFlags.NonPublic);
        var choice=option.GetMethod("Load",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,null);
        if(choice==null) return;
        var plan=Field(ui,"Current");
        var review=(Window)type.GetMethod("ConfirmMode",Private).Invoke(ui,new[]{Field(ui,"selected"),plan,choice});
        PreviewWindow(review,prefix+"-switch-stretch",delegate(Window sheet)
        {
            var controls=(StackPanel)((ScrollViewer)((DockPanel)sheet.Content).Children[2]).Content;
            var check=controls.Children.OfType<Border>().Select(x=>x.Child).OfType<StackPanel>()
                .SelectMany(x=>x.Children.OfType<CheckBox>()).Single(x=>x.Name=="LinkStretch");
            bool before=check.IsChecked==true;
            Require(!(bool)Field(choice,"Changed") && check.IsVisible,"Wrong initial switch option");
            check.IsChecked=!before;
            Require((bool)Field(choice,"Changed"),"Stretch choice not linked");
            if(before) check.IsChecked=true;
            var sizes=(ComboBox)Field(Field(choice,"Sizes"),"Box");
            Pump();
            Require(ShowsText(sheet,"黑屏") && (Field(choice,"Description")==null ||
                (sizes.IsVisible && sizes.SelectedItem!=null && sizes.Items.Count>0)),
                "Missing launch or monitor details");
            var reboot=FindCommand<CheckBox>(sheet,"应用成功后重启电脑");
            Require(reboot!=null && reboot.IsChecked==false,"Restart was retained from a previous switch");
            bool valid=(Field(choice,"Description")!=null);
            reboot.IsChecked=true;
            Pump();
            var ok=FindCommand<Button>(sheet,"确认应用并重启");
            Require(ok!=null && ok.IsEnabled==valid,"Reboot must not override the display checks");
            if(Field(choice,"Display")!=null)
                Require(ShowsText(sheet,"预检") && ShowsText(sheet,"缩放"),"Missing scaling preflight");
            var approval=controls.Children.OfType<Border>().Select(x=>x.Child).OfType<StackPanel>()
                .SelectMany(x=>x.Children.OfType<CheckBox>()).Single(x=>x.Name=="SwitchScaleApproval");
            if(approval.IsVisible)
            {
                Require(!ok.IsEnabled && approval.IsChecked!=true,"Unconfirmed scaling allowed");
                approval.IsChecked=true;
                Require(ok.IsEnabled,"Manual confirmation did not enable apply");
                approval.IsChecked=false;
                Require(!ok.IsEnabled,"Unchecking scaling should lock apply again");
                approval.IsChecked=true;
                check.IsChecked=false;
                check.IsChecked=true;
                Require(approval.IsChecked!=true && !ok.IsEnabled,"Scaling approval survived re-selection");
            }
            Capture(sheet,prefix+"-switch-linked",1);
            reboot.IsChecked=false;
            var game=controls.Children.OfType<CheckBox>().FirstOrDefault(x=>x.Name.StartsWith("SwitchGame"));
            if(game!=null)
            {
                bool old=game.IsChecked==true;
                game.IsChecked=!old;
                Require(check.IsChecked==true && reboot.IsChecked==false,"Game checkbox affected other choices");
                game.IsChecked=old;
            }
            check.IsChecked=before;
            Require(!(bool)Field(choice,"Changed"),"Cancelled option persisted");
        });
        Console.WriteLine("PASS ACE confirmation offers the registered game and display, no save");
    }
    private static void PreviewSignIn(object ui,object entries,string prefix)
    {
        // Use the installed scan with a fresh in-memory preference. No parent
        // save handler, no ShowDialog result and no button invocation.
        var method=ui.GetType().GetMethod("LoginOptions",Private);
        var sheet=(Window)method.Invoke(ui,new object[]{entries,new string[0],null});
        PreviewWindow(sheet,prefix+"-signin-options",delegate(Window view)
        {
            var enable=(CheckBox)view.FindName("LoginOptIn");
            var games=(ComboBox)view.FindName("LoginGame");
            var screens=(ComboBox)view.FindName("LoginScreen");
            var save=(Button)view.FindName("LoginSave");
            var status=view.FindName("LoginStatus") as TextBlock;
            Require(enable.IsVisible && enable.IsEnabled && enable.IsChecked==false &&
                !games.IsEnabled && !screens.IsEnabled && save.IsVisible && save.IsEnabled,
                "New sign-in stretch preference must be off");
            Require(ShowsText(view,"ACE 模式") && ShowsText(view,"15 秒"),"Missing sign-in confirmation notice");
            Require(games.SelectedIndex==(games.Items.Count==1 ? 0 : -1) &&
                screens.SelectedIndex==(screens.Items.Count==1 ? 0 : -1),"Ambiguous choice was preselected");
            var key=ui.GetType().Assembly.GetType("LocalAceSwitch.LoginStretchSession",true)
                .GetMethod("Key",BindingFlags.Static|BindingFlags.NonPublic);
            var eligible=((IEnumerable)entries).Cast<object>().Where(x=>key.Invoke(null,new[]{x})!=null);
            Require(games.Items.Cast<ComboBoxItem>().Select(x=>x.Tag).SequenceEqual(eligible),
                "Eligible sign-in games differ from installed startup list");
            Require(screens.Items.Cast<ComboBoxItem>().All(x=>(int)Field(x.Tag,"Problem")==0),
                "Disabled display offered in sign-in options");
            enable.IsChecked=true;
            Require(games.IsEnabled && screens.IsEnabled,"Opt-in did not enable selectors");
            if(games.Items.Count>0) games.SelectedIndex=0;
            // Prefer a usable display on multi-screen machines. A missing game,
            // monitor or supported mode must leave the option unsavable.
            for(int i=0;games.SelectedIndex>=0 && i<screens.Items.Count && !save.IsEnabled;i++) screens.SelectedIndex=i;
            Capture(view,prefix+"-signin-preview",1);
            bool pair=games.SelectedIndex>=0 && screens.SelectedIndex>=0;
            bool preview=save.IsEnabled;
            var size=view.FindName("StretchResolution") as ComboBox;
            Require(!preview || (pair && size!=null && size.IsVisible && size.SelectedItem!=null &&
                ShowsText(view,"监视器") && ShowsText(view,"缩放")),"Incomplete sign-in preview was accepted");
            Require(status!=null && status.IsVisible && !String.IsNullOrWhiteSpace(status.Text) &&
                preview==(pair && status.Text.Contains("预检") && status.Text.Contains("Hz") &&
                status.Text.Contains("恢复")),"Unexpected sign-in preview or missing reason");
            if(games.Items.Count==0) Require(!preview && ShowsText(view,"游戏自启"),"No eligible game guidance");
            int selected=games.SelectedIndex;
            games.SelectedIndex=-1;
            Require(!save.IsEnabled,"Cleared game left sign-in save enabled");
            screens.SelectedIndex=-1;
            games.SelectedIndex=selected;
            Require(!save.IsEnabled,"Cleared monitor left sign-in save enabled");
            games.SelectedIndex=-1;
            enable.IsChecked=false;
            Require(save.IsEnabled && !games.IsEnabled && !screens.IsEnabled,"Cannot disable an unavailable pairing");
            Console.WriteLine("PASS sign-in options default off, {0} eligible, {1} screens, preview {2}, no save",
                games.Items.Count,screens.Items.Count,preview ? "ready" : "unavailable");
        });
    }
    private static bool ShowsText(DependencyObject visual, string words, Color? color = null)
    {
        var text = visual as TextBlock;
        if (text != null && text.IsVisible && text.Text.Contains(words) &&
            (!color.HasValue || TextColor(text) == color.Value)) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
            if (ShowsText(VisualTreeHelper.GetChild(visual,i),words,color)) return true;
        return false;
    }
    // PreviewLegacy left a saved daily plan. Exercise only Display and the read-only
    // health panel, changing the in-memory snapshot rather than machine settings.
    private static void PreviewCoverage(object ui, Window window, string prefix)
    {
        var type = ui.GetType();
        var snapshot = Field(ui,"state");
        var daily = Field(snapshot,"Daily");
        var components = Field(snapshot,"Components");
        var saved = (TextBlock)window.FindName("Saved");
        var feedback = (TextBlock)window.FindName("Feedback");
        var dot = (System.Windows.Shapes.Ellipse)window.FindName("StatusDot");
        var signal = (System.Windows.Shapes.Ellipse)window.FindName("Signal");
        var muted = Tone(ui,"Muted");
        var alert = Tone(ui,"Alert");
        Require(alert != muted,"Alert and informational colors must differ");
        Put(snapshot,"Driver","已停止");
        Put(snapshot,"Tray","未运行");
        Put(snapshot,"Helper",true);
        Put(Field(snapshot,"Duplicates"),"Warning",false);
        ((IList)Field(Field(snapshot,"Ace"),"Issues")).Clear();
        Put(components,"Detail","模拟组件状态检查");
        var inactive = new[] {"测试登记甲","测试登记乙","测试登记丙","测试登记丁"};
        Action<bool,bool,bool,bool> render = delegate(bool missing, bool invalid, bool unknown, bool busy) {
            Put(daily,"InactiveMissing",missing ? inactive : new string[0]);
            Put(daily,"ResidualMissing",missing ? new[] { "测试残留项" } : new string[0]);
            Put(daily,"CoverageWarning",invalid);
            Put(daily,"WarningDetail",invalid ? "无法核实登记　测试登记戊" : "");
            Put(components,"Unknown",unknown);
            Put(components,"Busy",busy);
            Put(components,"Summary",unknown ? "部分状态未知" : busy ? "ACE 仍有活动项" : "已识别项未见活动");
            Put(components,"Warning",invalid || unknown || busy);
            type.GetMethod("Display",Private).Invoke(ui,new[]{snapshot});
            window.UpdateLayout();
            CheckCoverage(ui,window);
            bool warn = invalid || unknown || busy;
            Require(saved.Text.Contains("需核对") == warn && (TextColor(saved) == alert) == warn &&
                (((SolidColorBrush)dot.Fill).Color == alert) == warn &&
                (((SolidColorBrush)signal.Fill).Color == alert) == warn,
                "Saved status, indicator and health button must agree on severity");
            Require(TextColor(feedback) == (warn ? alert : muted),"Incorrect feedback color");
            string status = (string)Field(snapshot,"Status");
            Require(status.Contains("需要核对") == warn,"Tray status and main window disagree");
            Require(!((Button)window.FindName("Apply")).IsEnabled,"Coverage must not create an edit");
        };
        render(true,false,false,false);
        Require(feedback.Text.Contains("4") && feedback.Text.Contains("停止") && feedback.Text.Contains("文件"),
            "Informational feedback should explain missing files and stopped state");
        Capture(window,prefix+"-inactive",1);
        render(false,true,false,false);
        render(true,true,false,false);
        PreviewWindow((Window)type.GetMethod("ChecksWindow",Private).Invoke(ui,null),prefix+"-mixed-checks",delegate(Window dialog)
        {
                OpenTechnical(dialog);
            foreach (string name in inactive)
                Require(ShowsText(dialog,name,muted),"An inactive item lost its gray detail line");
            Require(ShowsText(dialog,"测试残留项",muted),"A residual item lost its gray detail line");
            Require(ShowsText(dialog,"测试登记戊",alert),"An unresolved item lost its warning line");
        });
        render(true,false,true,false);
        render(true,false,false,true);
        render(false,false,false,false);
        Require(!feedback.Text.Contains("登记找不到文件"),"Missing-file notice persisted after a clean refresh");
        Console.WriteLine("PASS gray inactive entries, warning-only and mixed details, unknown status, clean refresh");
    }
    private static void PreviewUpdates(object ui, Window main, string prefix, bool dark)
    {
        var entry = main.FindName("Updates") as Button;
        Require(entry != null && entry.IsVisible && entry.IsEnabled && entry.ActualWidth > 0 &&
            (ShowsText(entry,"检查更新") || System.Windows.Automation.AutomationProperties.GetName(entry) == "检查更新" ||
             Convert.ToString(entry.ToolTip).Contains("检查更新")), "Update entry missing or inaccessible");
        // Only build the offline view. Never invoke the routed click or any check/download handler.
        var factory = ui.GetType().GetMethod("UpdatePanel",Private,null,Type.EmptyTypes,null);
        Require(factory != null, "Offline update panel factory missing");
        var panel = factory.Invoke(ui,null) as Window;
        Require(panel != null && !panel.IsVisible, "Expected an unopened update panel");
        PreviewWindow(panel,prefix + (dark ? "-night-updates" : "-light-updates"),delegate(Window sheet)
        {
            Require(ShowsText(sheet,"当前版本"), "Update panel does not show current version");
            Require(ShowsText(sheet,"组件识别规则") && ShowsText(sheet,"启动器适配") && ShowsText(sheet,"导入文件") &&
                ShowsText(sheet,"更新规则"), "Missing signed rule controls");
            Require(sheet.Title.Contains("检查更新") || ShowsText(sheet,"检查更新"), "Missing update heading or action");
            var export=FindCommand<Button>(sheet,"导出分享包");
            Require(export!=null && export.IsVisible && export.Name=="ExportShare" &&
                !String.IsNullOrWhiteSpace(export.ToolTip as string) && ShowsText(sheet,"断点续传"),
                "No app-only sharing entry or download recovery notice");
            sheet.Width=Math.Min(sheet.Width,470);
            sheet.UpdateLayout();
            Require(export.ActualHeight>=export.MinHeight-1 && export.ActualWidth>85 &&
                export.TranslatePoint(new Point(export.ActualWidth,0),sheet).X<sheet.ActualWidth,
                "Narrow update panel clips the export action");
            Capture(sheet,prefix+(dark ? "-night-updates-narrow" : "-light-updates-narrow"),1);
            var surface = sheet.Background as SolidColorBrush;
            Require(surface != null && (surface.Color.G < 128) == dark, "Update panel theme mismatch");
        });
        Console.WriteLine("PASS offline update panel / " + (dark ? "dark" : "light"));
    }
    private static void PreviewChangedMode(object ui, Window main, string prefix)
    {
        var type=ui.GetType();
        var asm=type.Assembly;
        var snapshot=Field(ui,"state");
        var plan=Field(snapshot,"Daily");
        var edits=(IList)Field(plan,"Edits");
        var slot=Activator.CreateInstance(asm.GetType("LocalAceSwitch.Slot",true),true);
        var edit=Activator.CreateInstance(asm.GetType("LocalAceSwitch.Edit",true),true);
        var from=asm.GetType("LocalAceSwitch.Setting",true).GetMethod("From",BindingFlags.Static|BindingFlags.NonPublic);
        Put(slot,"Service","ACE-BOOT");
        Put(slot,"Name","Start");
        Put(edit,"Slot",slot);
        Put(edit,"Before",from.Invoke(null,new object[]{1}));
        Put(edit,"After",from.Invoke(null,new object[]{4}));
        var daily=Enum.Parse(asm.GetType("LocalAceSwitch.Mode",true),"Daily");
        Put(snapshot,"LastApplied",daily);
        edits.Add(edit);
        var display=type.GetMethod("Display",Private);
        display.Invoke(ui,new[]{snapshot});
        type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{false});
        Pump();
        Require(ShowsText(main,"上次选择的日常模式") && ShowsText(main,"1 项启动设置") &&
            !((Button)main.FindName("QuickSwitch")).IsVisible && ((Button)main.FindName("DiagnoseNow")).IsVisible,
            "A saved configuration mismatch must be actionable on the home screen");
        Capture(main,prefix+"-drift",1);
        PreviewWindow((Window)type.GetMethod("ChecksWindow",Private).Invoke(ui,null),prefix+"-drift-details",delegate(Window panel) {
            OpenTechnical(panel);
            Require(ShowsText(panel,"当前设置") && ShowsText(panel,"ACE 预启动驱动") &&
                ShowsText(panel,"随系统启动") && ShowsText(panel,"禁用"),"Incorrect comparison of the current and last mode");
        });
        Require(edits.Count==1 && edits[0]==edit,"Review should not apply or change anything");
        edits.Remove(edit);
        display.Invoke(ui,new[]{snapshot});
        Pump();
        Require(!ShowsText(main,"上次选择的日常模式"),"Review warning persisted after refresh");
        Put(snapshot,"LastApplied",null);
        Console.WriteLine("PASS last saved startup comparison, read-only details, clear on refresh");
    }
    private static System.Collections.Generic.IEnumerable<Button> VerifyActions(DependencyObject visual)
    {
        var button = visual as Button;
        if (button != null && (button.Content as string) == "校验") yield return button;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(visual); i++)
            foreach (var child in VerifyActions(VisualTreeHelper.GetChild(visual,i))) yield return child;
    }
    private static T FindCommand<T>(DependencyObject node,string caption) where T:ContentControl
    {
        var control = node as T;
        if (control != null && (control.Content as string) == caption) return control;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var found = FindCommand<T>(VisualTreeHelper.GetChild(node,i),caption);
            if (found != null) return found;
        }
        return null;
    }
    private static void OpenTechnical(Window dialog)
    {
        var show=FindCommand<Button>(dialog,"技术详情");
        Require(show!=null && show.IsVisible && FindCommand<Button>(dialog,"重新检测")!=null,
            "Expected a collapsed technical section and a direct recheck");
        var panel=show.Tag as FrameworkElement;
        Require(panel!=null && !panel.IsVisible,"Technical information expanded by default");
        show.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        dialog.UpdateLayout();
        Require(panel.IsVisible && FindCommand<Button>(dialog,"收起详情")!=null,"Cannot open technical details");
    }
    private static void CheckTemporaryTray(object ui,Window main,string prefix)
    {
        var restore = (Button)main.FindName("Restore");
        Require(restore.IsEnabled && Field(ui,"tray") == null, "Unrequested tray or inaccessible settings");
        bool clicked = false;
        Exception failed = null;
        main.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate {
            foreach (Window panel in main.OwnedWindows)
            {
                if (!panel.IsVisible || panel.Title != "设置与卸载") continue;
                try
                {
                    panel.UpdateLayout();
                    var minimal=FindCommand<CheckBox>(panel,"极简启动");
                    var save=FindCommand<Button>(panel,"保存启动设置");
                    bool selected=(bool)Field(Field(ui,"state"),"MinimalStartup");
                    Require(minimal!=null && minimal.IsVisible && minimal.IsChecked==selected &&
                        save!=null && !save.IsVisible,"Minimal startup value or save action missing");
                    if (minimal.IsEnabled)
                    {
                        minimal.IsChecked=!selected;
                        minimal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        panel.UpdateLayout();
                        Require(save.IsVisible && save.IsEnabled,"No explicit save for a pending preference");
                        minimal.IsChecked=selected;
                        minimal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        panel.UpdateLayout();
                        Require(!save.IsVisible && selected==(bool)Field(Field(ui,"state"),"MinimalStartup"),
                            "Toggling the preference saved it without confirmation");
                    }
                    var hide = FindCommand<Button>(panel,"本次收至托盘");
                    Require(hide != null && hide.IsEnabled && ShowsText(panel,"默认不在后台常驻"),"Temporary tray action missing");
                    Capture(panel,prefix+"-settings",1);
                    hide.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    clicked = true;
                }
                catch (Exception error) { failed=error; }
                finally { if (panel.IsVisible) panel.Close(); }
                break;
            }
        }));
        if(!restore.IsVisible) ((Button)main.FindName("More")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(restore.IsVisible,"Settings should be reachable from More");
        restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (failed != null) throw failed;
        Require(clicked && !main.IsVisible && Field(ui,"tray") != null,"Explicit tray action did not hide the tool");
        ui.GetType().GetMethod("ShowExisting",Private).Invoke(ui,null);
        Until(()=>main.IsVisible && !(bool)Field(ui,"busy"));
        Require(Field(ui,"tray")==null && Field(ui,"icon")==null,"Icon survived restoring the main window");
        Console.WriteLine("PASS minimal startup setting (no save), temporary tray and restore, no persistent tray icon");
    }
    private static int Run(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        string file = Path.GetFullPath(args[0]);
        string prefix = args.Length > 1 ? args[1] : "ui";
        var asm = Assembly.LoadFile(file);
        var type = asm.GetType("LocalAceSwitch.ModeWindow",true);
        var ui = Activator.CreateInstance(type, true);
        var window = (Window)type.GetField("Window",Private).GetValue(ui);
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -22000;
        window.Top = -22000;
        window.Opacity = 0;
        var daily = (RadioButton)window.FindName("Daily");
        var china = (RadioButton)window.FindName("China");
        var apply = (Button)window.FindName("Apply");
        var restart = (Button)window.FindName("Restart");
        var refresh = (Button)window.FindName("Refresh");
        var live = (StackPanel)window.FindName("Live");
        var badge = (Border)window.FindName("DailyBadge");
        var count = (TextBlock)window.FindName("Count");
        var feedback = (TextBlock)window.FindName("Feedback");
        try
        {
            Require(!apply.IsEnabled && !restart.IsEnabled, "Actions enabled during startup");
            window.Show();
            Until(() => refresh.IsEnabled);
            var quick=window.FindName("QuickSwitch") as Button;
            if ((bool)Field(ui,"AtRest"))
            {
                Require(quick!=null && quick.IsVisible && quick.IsEnabled && !feedback.IsVisible &&
                    !((FrameworkElement)window.FindName("Modes")).IsVisible &&
                    (string)quick.Content==(daily.IsChecked==true?"切换到 ACE 模式":"切换到日常模式"),"One correct next action");
                bool minimal=(bool)Field(Field(ui,"state"),"MinimalStartup");
                CheckHomeScreen(window,minimal);
                Capture(window,prefix+"-home",1);
                double width=window.Width;
                window.Width=window.MinWidth;
                Put(Field(ui,"state"),"MinimalStartup",!minimal);
                type.GetMethod("PresentHome",Private).Invoke(ui,null);
                CheckHomeScreen(window,!minimal);
                Capture(window,prefix+"-home-narrow",1);
                Put(Field(ui,"state"),"MinimalStartup",minimal);
                window.Width=width;
                type.GetMethod("PresentHome",Private).Invoke(ui,null);
                type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{true});
                Require(!quick.IsEnabled,"Cannot switch mode while the display dialog is open");
                Capture(window,prefix+"-busy",1);
                type.GetMethod("SetBusy",Private).Invoke(ui,new object[]{false});
                Require(quick.IsEnabled,"Switch did not return after the display dialog");
                Capture(window,prefix+"-home150",1.5);
                ToggleDetails(window,true);
                Require(((FrameworkElement)window.FindName("Modes")).IsVisible,"Switch options unavailable in details");
                ToggleDetails(window,false);
            }
            var more = window.FindName("More") as Button;
            Require(more!=null && more.IsVisible && !((FrameworkElement)window.FindName("Games")).IsVisible,
                "The compact home should put tools in More");
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            foreach(string key in new[]{"Stretch","Games","Backups","Inspect","Restore","ExitTool"})
                Require(((Button)window.FindName(key)).IsVisible, key+" is unreachable");
            Capture(window,prefix+"-more",1);
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Console.WriteLine("PASS compact home and all six tools open and close");
            var panelMethod=type.GetMethod("StretchWindow",Private);
            foreach (bool installed in new[]{false,true})
            {
                var panel=(Window)panelMethod.Invoke(ui,new object[]{installed ? "preview" : null});
                PreviewWindow(panel,prefix+(installed ? "-stretch" : "-manual"),delegate(Window view) {
                    var launch=(Button)view.FindName("StretchStart");
                    Require(launch!=null && launch.IsVisible==installed,"Unexpected launcher on a PC without VALORANT");
                    Require(((Button)view.FindName("StretchManual")).IsVisible,"Missing manual stretch control");
                    Require(ShowsText(view,"1568") && ShowsText(view,"覆盖"),"Missing resolution or override notice");
                    var preflight=view.FindName("StretchPreflight") as TextBlock;
                    Require(preflight!=null && (!preflight.IsVisible || String.IsNullOrEmpty(preflight.Text) ||
                        (preflight.Text.Contains("预检") && preflight.Text.Contains("缩放"))),"Incomplete manual stretch preflight");
                });
            }
            Console.WriteLine("PASS stretch view with and without the optional launcher, no device writes");
            CheckDetails(window,false);
            Require(live.Children.Count == 4, "Live data missing: " + feedback.Text);
            object initial = Field(ui,"state");
            object components = Field(initial,"Components");
            string summaryText = (string)Field(components,"Summary");
            string detail = (string)Field(components,"Detail");
            Require(!String.IsNullOrWhiteSpace(summaryText) && ((TextBlock)window.FindName("ComponentSummary")).Text == summaryText,
                "Missing live component summary");
            CheckCoverage(ui,window);
            bool legacy = (bool)Field(initial,"LegacyDaily");
            string savedMode = Convert.ToString(initial.GetType().GetProperty("Saved",Private).GetValue(initial,null));
            Require(((Border)window.FindName("LegacyNote")).IsVisible == legacy && (badge.Visibility==Visibility.Visible) == (!legacy && savedMode == "Daily"),
                "Saved configuration and legacy prompt disagree");
            Require(daily.IsChecked == (legacy || savedMode == "Daily") && china.IsChecked == (!legacy && savedMode == "Ace"),
                "Initial selection does not match saved configuration");
            Require(!legacy || !restart.IsEnabled, "Legacy configuration must not suggest restart");
            daily.IsChecked = true;
            VerifyPreview(ui,window,true);
            Capture(window,prefix + "-daily",1);
            Require(((Button)window.FindName("Inspect")).IsEnabled && ((Button)window.FindName("Restore")).IsEnabled, "Inspect / empty backup state");
            PreviewWindow((Window)type.GetMethod("ChecksWindow",Private).Invoke(ui,null),prefix + "-checks",delegate(Window dialog)
            {
                var safe=FindCommand<Button>(dialog,"复制脱敏报告");
                Require(safe!=null && safe.IsVisible && safe.IsEnabled &&
                    !String.IsNullOrWhiteSpace(safe.ToolTip as string),"Missing redacted diagnostic report");
                OpenTechnical(dialog);
                Require(ShowsText(dialog,"配置读取权限") && ShowsText(dialog,"故障诊断"),"Missing diagnostic section");
                Require(!String.IsNullOrWhiteSpace(detail) && ShowsText(dialog,detail) && ShowsText(dialog,summaryText),
                    "Environment details incomplete");
            });
            Console.WriteLine("PASS health and installation checks");
            string detected = (string)Field(components,"Discovery");
            Put(components,"Discovery","测试候选组件 · 仅供核对");
            type.GetMethod("Display",Private).Invoke(ui,new[]{initial});
            Require(((TextBlock)window.FindName("Discovery")).IsVisible,"Discovery flag not visible");
            PreviewWindow((Window)type.GetMethod("ChecksWindow",Private).Invoke(ui,null),prefix+"-discovery",delegate(Window dialog)
            {
                OpenTechnical(dialog);
                Require(ShowsText(dialog,"测试候选组件") && ShowsText(dialog,"疑似新组件"),"Missing discovery detail");
            });
            Put(components,"Discovery",detected);
            type.GetMethod("Display",Private).Invoke(ui,new[]{initial});
            Require(((TextBlock)window.FindName("Discovery")).IsVisible == !String.IsNullOrEmpty(detected),"Stale discovery");
            Require(((Button)window.FindName("Backups")).IsEnabled,"Backup center inaccessible");
            PreviewWindow((Window)type.GetMethod("BackupCenterWindow",Private).Invoke(ui,null),prefix + "-backups",delegate(Window dialog)
            {
                Require(ShowsText(dialog,"备份中心") && ShowsText(dialog,"原设置备份") &&
                    ShowsText(dialog,"历史备份") && ShowsText(dialog,"SHA-256"),"Backup overview incomplete");
                Require(ShowsText(dialog,"备份登记"),"Missing registration backup button");
                Require(ShowsText(dialog,"撤销上次切换"),"Missing last-switch undo entry");
                if (args.Length > 2 && args[2] == "--verify-catalog")
                {
                    var buttons = new System.Collections.Generic.List<Button>(VerifyActions(dialog));
                    Require(buttons.Count > 0,"Expected a backup with checksums");
                    foreach (var b in buttons)
                    {
                        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Until(() => b.IsEnabled);
                        Require((b.Content as string) == "重新校验","Backup verification did not finish");
                    }
                    Require(ShowsText(dialog,"个文件均与清单一致"),"No verified file set");
                    Capture(dialog,prefix + "-verified",1);
                    Console.WriteLine("PASS verified backup UI action for " + buttons.Count + " sets");
                    if (args.Length == 5)
                    {
                        // Installed test is read-only. Show the actual plan in a
                        // non-modal window, then close it without invoking an action.
                        const BindingFlags stat = BindingFlags.Static | BindingFlags.NonPublic;
                        var reader = asm.GetType("LocalAceSwitch.BackupCatalog",true).GetMethod("Read",stat);
                        var catalog = reader.Invoke(null,new object[] { new[]{args[3]} });
                        object original = null;
                        foreach (object entry in (IList)Field(catalog,"Items"))
                            if ((string)Field(entry,"Name")==args[4]) original = entry;
                        Require(original != null && ShowsText(dialog,"一键恢复"),"No local backup row");
                        var planner = asm.GetType("LocalAceSwitch.RegistrationRecovery",true).GetMethod("Preview",stat);
                        object plan = planner.Invoke(null,new[]{original});
                        int eligible = (int)Field(plan,"Count");
                        var previewWindow = (Window)type.GetMethod("RegistrationPreview",Private).Invoke(ui,new object[]{dialog,plan,true});
                        PreviewWindow(previewWindow,prefix+"-restore-preview",delegate(Window sheet)
                        {
                            Require(ShowsText(sheet,"恢复登记预览") && ShowsText(sheet,"官方客户端") &&
                                ShowsText(sheet,"补齐驱动文件") && ShowsText(sheet,"确认恢复")== (eligible>0),"Preview incomplete");
                        });
                        Console.WriteLine("PASS read-only installed preview, eligible " + eligible);
                        var backupPlan = planner.Invoke(null,new object[]{ null });
                        var backupWindow = (Window)type.GetMethod("RegistrationPreview",Private).Invoke(ui,new object[]{dialog,backupPlan,false});
                        PreviewWindow(backupWindow,prefix+"-capture-preview",delegate(Window sheet)
                        {
                            Require(ShowsText(sheet,"备份登记预览") && ShowsText(sheet,"不会清理登记"),"Capture preview incomplete");
                        });
                    }
                }
            });
            Console.WriteLine("PASS backup center and original settings are reachable");
            var method = asm.GetType("LocalAceSwitch.GameStartup",true).GetMethod("Scan", BindingFlags.Static | BindingFlags.NonPublic);
            var entries = method.Invoke(null,new object[] {null});
            PreviewWindow((Window)type.GetMethod("GamesWindow",Private).Invoke(ui,new[]{entries}),prefix + "-games");
            PreviewSignIn(ui,entries,prefix);
            PreviewDisplayRecovery(ui,window,prefix);
            Console.WriteLine("PASS game list renders without launching a client");
            Console.WriteLine("PASS current saved state and daily preview");
            china.IsChecked = true;
            VerifyPreview(ui,window,false);
            PreviewSwitchStretch(ui,prefix);
            Require(savedMode == "Ace" || !restart.IsEnabled, "Cannot restart for an unapplied selection");
            var summary = (string)type.GetMethod("Report",Private).Invoke(ui,null);
            Require((!apply.IsEnabled || summary.Contains("预览（尚未应用）")) && !summary.Contains(@":\") &&
                summary.Contains("ACE 预启动驱动") && summary.Contains(summaryText) && !summary.Contains(detail),"Report summary");
            Capture(window,prefix + "-china",1);
            Capture(window,prefix + "-china150",1.5);
            double originalHeight = window.Height;
            var area = SystemParameters.WorkArea;
            window.Left = area.Left + 5;
            window.Top = Math.Max(area.Top,area.Bottom - originalHeight - 5);
            Pump();
            double originalTop = window.Top;
            ToggleDetails(window,true);
            Require(window.Height >= originalHeight && (area.Height < originalHeight + 20 ||
                window.Top + window.Height <= area.Bottom + 1), "Details overflowed desktop");
            Capture(window,prefix + "-expanded",1);
            CheckCoverage(ui,window);
            var changes = (StackPanel)window.FindName("Preview");
            Require(live.Children.Count == 4 && changes.Children.Count > 0 &&
                ShowsText((DependencyObject)window.FindName("DetailsBody"),summaryText),
                "Expanded view lost runtime or change details");
            VerifyLastRow(live);
            VerifyLastRow(changes);
            ToggleDetails(window,false);
            Require(Math.Abs(window.Height-originalHeight)<1 && Math.Abs(window.Top-originalTop)<1,
                "Folding details did not restore the window");
            window.Left = window.Top = -22000;
            VerifyPreview(ui,window,false);
            Console.WriteLine("PASS compact view > details > collapse; state, actions and counts preserved");
            var theme = asm.GetType("LocalAceSwitch.Theme",true);
            var themeBinding = BindingFlags.Static | BindingFlags.NonPublic;
            theme.GetField("ForceDark",themeBinding).SetValue(null,(bool?)true);
            theme.GetMethod("Refresh",themeBinding).Invoke(null,null);
            CheckDetails(window,false);
            Capture(window,prefix + "-night",1);
            PreviewWindow((Window)type.GetMethod("GamesWindow",Private).Invoke(ui,new[]{entries}),prefix + "-night-games");
            PreviewUpdates(ui,window,prefix,true);
            theme.GetField("ForceDark",themeBinding).SetValue(null,(bool?)false);
            theme.GetMethod("Refresh",themeBinding).Invoke(null,null);
            CheckDetails(window,false);
            Capture(window,prefix + "-light",1);
            PreviewWindow((Window)type.GetMethod("GamesWindow",Private).Invoke(ui,new[]{entries}),prefix + "-light-games");
            PreviewUpdates(ui,window,prefix,false);
            CheckTemporaryTray(ui,window,prefix);
            Console.WriteLine("PASS forced theme changes in test process");
            Console.WriteLine("PASS preflight, preview, safe report, restart locked while pending");
            refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!refresh.IsEnabled && !apply.IsEnabled && !restart.IsEnabled, "No loading protection");
            Until(() => refresh.IsEnabled);
            Require(china.IsChecked == true, "Selection lost");
            VerifyPreview(ui,window,false);
            window.Width = window.MinWidth;
            window.Height = 660;
            Capture(window,prefix + "-small",1);
            window.Height = window.MinHeight;
            Pump();
            window.UpdateLayout();
            Require(apply.TranslatePoint(new Point(0,0),(UIElement)window.Content).Y + apply.ActualHeight <= ((FrameworkElement)window.Content).ActualHeight, "Cannot reach button");
            Capture(window,prefix + "-minimum",1);
            daily.IsChecked = true;
            Require(daily.IsChecked == true && china.IsChecked != true, "Reselect daily profile");
            VerifyPreview(ui,window,true);
            Console.WriteLine("PASS refresh selection, minimum window, return to daily profile");
            var state = type.GetField("state",Private).GetValue(ui);
            var dailyPlan = state.GetType().GetField("Daily",Private).GetValue(state);
            var chinaPlan = state.GetType().GetField("Ace",Private).GetValue(state);
            chinaPlan.GetType().GetProperty("BackupTime",Private).SetValue(chinaPlan,(DateTime?)DateTime.Now,null);
            PreviewWindow((Window)type.GetMethod("RecoveryWindow",Private).Invoke(ui,new[]{chinaPlan}),prefix + "-simulated-restore");
            Console.WriteLine("PASS simulated recovery preview renders without committing");
            window.Height = 700;
            PreviewLegacy(ui,window,prefix);
            PreviewCoverage(ui,window,prefix);
            PreviewChangedMode(ui,window,prefix);
            foreach (object plan in new[] { dailyPlan, chinaPlan })
                plan.GetType().GetMethod("Check",Private).Invoke(plan, new object[] {false, "模拟检查失败，启动项已由其他程序占用，请核对系统设置。" });
            type.GetMethod("Display",Private).Invoke(ui,new[]{state});
            china.IsChecked = true;
            Require(!apply.IsEnabled && !restart.IsEnabled && count.Text == "暂不可用" && !badge.IsVisible && live.Children.Count == 4, "Blocked state");
            CheckDetails(window,false);
            Require(!String.IsNullOrWhiteSpace(feedback.Text) && ((Button)window.FindName("Inspect")).IsEnabled,
                "Blocked selection needs a visible explanation and diagnostic action");
            Capture(window,prefix + "-blocked",1);
            ToggleDetails(window,true);
            Require(ShowsText((DependencyObject)window.FindName("Preview"),"模拟检查失败"),"No blocked reason in preview");
            ToggleDetails(window,false);
            Console.WriteLine("PASS blocked mixed settings preserve runtime details");
        }
        finally { window.Close(); app.Shutdown(); }
        return 0;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try { return Run(args); }
        catch (Exception problem) { for (;problem!=null; problem=problem.InnerException) { Console.Error.WriteLine(problem.GetType().FullName); Console.Error.WriteLine(problem.Message); Console.Error.WriteLine(problem.StackTrace); } return 1; }
    }
}
