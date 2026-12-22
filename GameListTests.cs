using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

// Offline WPF checks. No game scan, mode switch, startup toggle, folder picker or updater.
internal static class GameListTests
{
    private const BindingFlags Members = BindingFlags.NonPublic | BindingFlags.Instance;
    private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;
    private static Assembly program;

    private static void Check(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static Type Model(string name) { return program.GetType("LocalAceSwitch." + name,true); }
    private static void Set(object target,string field,object value)
    {
        target.GetType().GetField(field,Members).SetValue(target,value);
    }
    private static object Entry(string name,string path,bool enabled,bool blocked)
    {
        var option = Activator.CreateInstance(Model("StartupOption"),true);
        if (name != null)
        {
            var game = Activator.CreateInstance(Model("GameInfo"),true);
            Set(game,"Name",name);
            Set(game,"Root",path);
            Set(game,"Evidence",path + @"\AntiCheatExpert\ACE-Setup64.exe");
            Set(option,"Game",game);
        }
        var plan = Model("Plan").GetConstructor(Members,null,new[]{Model("SystemStore")},null)
            .Invoke(new object[]{null});
        if (blocked) Model("Plan").GetMethod("Check",Members).Invoke(plan,new object[]{false,"模拟状态异常"});
        Set(option,"Change",plan);
        Set(option,"Enabled",enabled);
        Set(option,"ManagedOn",enabled);
        Set(option,"Available",!blocked);
        Set(option,"Description",enabled ? "已开启" : "已关闭");
        return option;
    }
    private static IEnumerable<FrameworkElement> Elements(DependencyObject parent)
    {
        var node = parent as FrameworkElement;
        if (node != null) yield return node;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in Elements(VisualTreeHelper.GetChild(parent,i))) yield return child;
    }
    private static T Find<T>(Window panel,string id) where T : FrameworkElement
    {
        return Elements(panel).OfType<T>().Single(x => x.Name == id);
    }
    private static void Layout(Window panel)
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(delegate { frame.Continue = false; }));
        Dispatcher.PushFrame(frame);
        panel.UpdateLayout();
    }
    private static void Click(Window panel,string id)
    {
        Check(new[] { "GameAll","GameEnabled","GamePending","GameClear" }.Contains(id),"Unsafe test action");
        var button = Find<Button>(panel,id);
        Check(button.IsVisible && button.IsEnabled,id + " is unavailable");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(panel);
    }
    private static bool Visible(Window panel,string text)
    {
        return Elements(panel).OfType<TextBlock>().Any(x => x.IsVisible && x.Text == text);
    }
    private static void Totals(Window panel,int all,int enabled,int pending)
    {
        Layout(panel);
        var stretch = Find<Button>(panel,"GameStretch");
        bool installed = (bool)Model("InstallLocation").GetProperty("IsInstalled",Static).GetValue(null,null);
        Check(stretch.IsVisible && stretch.ActualWidth>0 && stretch.IsEnabled==installed &&
            ((string)stretch.Content).Contains("自启拉伸"),"Sign-in stretch entry missing or available before install");
        var expected = new[] { all,enabled,pending };
        var ids = new[] { "GameAll","GameEnabled","GamePending" };
        for (int i = 0; i < ids.Length; i++)
        {
            var caption = (string)Find<Button>(panel,ids[i]).Content;
            Check(caption.EndsWith(" " + expected[i],StringComparison.Ordinal), "Unexpected count " + caption);
        }
    }
    private static Window Open(object ui,IList entries)
    {
        var panel = (Window)Model("ModeWindow").GetMethod("GamesWindow",Members).Invoke(ui,new object[]{entries});
        panel.ShowInTaskbar = false;
        panel.ShowActivated = false;
        panel.Opacity = 0;
        panel.WindowStartupLocation = WindowStartupLocation.Manual;
        panel.Left = -22000;
        panel.Top = -22000;
        panel.Show();
        Layout(panel);
        return panel;
    }
    private static void CheckChoices(object ui,IList items)
    {
        Set(items[0],"Key","First");
        Set(items[1],"Key","Second");
        Set(items[0],"VendorCount",1);
        var choices=Activator.CreateInstance(Model("GameChoices"),Members,null,new object[]{items},null);
        var offer=Model("ModeWindow").GetMethod("OfferGames",Members);
        var body=new StackPanel();
        offer.Invoke(ui,new object[]{body,choices,Enum.Parse(Model("Mode"),"Daily")});
        Check(!body.Children.OfType<CheckBox>().Any() && body.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("Blue Moon")),
            "Daily should only show the native launcher notice");
        body.Children.Clear();
        offer.Invoke(ui,new object[]{body,choices,Enum.Parse(Model("Mode"),"Ace")});
        var boxes=body.Children.OfType<CheckBox>().ToArray();
        Check(boxes.Length==2 && boxes[0].IsChecked==true && boxes[1].IsChecked==false,
            "ACE choice count or initial state did not reflect the managed preferences");
        Check(body.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("重复")),"Missing duplicate warning");
        boxes[0].IsChecked=false;
        Check(!body.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("重复")),"Stale duplicate warning after opt-out");
        boxes[1].IsChecked=true;
        Check((bool)Model("StartupOption").GetField("ManagedOn",Members).GetValue(items[0]) &&
            !(bool)Model("StartupOption").GetField("ManagedOn",Members).GetValue(items[1]),"Preview mutated settings");
        var panel=Open(ui,items);
        try { Totals(panel,4,1,3); }
        finally { panel.Close(); }
        Set(items[0],"VendorCount",0);
        Set(items[0],"OtherSources",new[]{"登录任务"});
        Set(items[0],"AuditPartial",true);
        body.Children.Clear();
        offer.Invoke(ui,new object[]{body,choices,Enum.Parse(Model("Mode"),"Ace")});
        Check(body.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("登录任务") && t.Text.Contains("重复")),
            "Logon task missing from confirmation");
        body.Children.OfType<CheckBox>().First().IsChecked=false;
        Check(!body.Children.OfType<TextBlock>().Any(t=>t.Text.Contains("重复")),"Stale task warning");
        panel=Open(ui,items);
        try
        {
            Totals(panel,4,1,3);
            Check(Elements(panel).OfType<TextBlock>().Any(x=>x.Text.Contains("登录任务") && x.Text.Contains("重复")) &&
                Elements(panel).OfType<TextBlock>().Any(x=>x.Text.Contains("未能核对")),"Task source or incomplete scan not shown");
        }
        finally { panel.Close(); }
        Set(items[0],"OtherSources",new string[0]);
        Set(items[0],"AuditPartial",false);
        Console.WriteLine("PASS ACE checkboxes, daily vendor notice, live duplicate warning and unchanged preferences");
    }
    private static void CheckPresets(object ui,IList items)
    {
        const string other="0123456789abcdef0123456789abcdef";
        Set(items[0],"Key","LocalAceSwitch.China");
        Set(items[1],"Key","LocalAceSwitch.Game."+other);
        var choices=Activator.CreateInstance(Model("GameChoices"),Members,null,new object[]{items},null);
        var option=Model("ModeWindow").GetNestedType("SwitchStretch",BindingFlags.NonPublic);
        var choice=Activator.CreateInstance(option,true);
        Set(choice,"Screens",Array.CreateInstance(Model("MonitorItem"),0));
        Set(choice,"Previous",new string[0]);
        // An unavailable saved monitor must never cause substitution or bypass preflight.
        var presetType=Model("GamePreset");
        var saved=Activator.CreateInstance(presetType,Members,null,
            new object[]{"china",@"DISPLAY\FAKE\123","1440x1080",true,false},null);
        var profiles=Array.CreateInstance(presetType,1);
        profiles.SetValue(saved,0);
        Set(option.GetField("Preferences",Members).GetValue(choice),"Presets",profiles);
        var settings=Model("ModeWindow").GetNestedType("SwitchOptions",BindingFlags.NonPublic);
        var options=Activator.CreateInstance(settings,true);
        Set(options,"Games",choices);
        var plan=Model("StartupOption").GetField("Change",Members).GetValue(items[0]);
        Set(ui,"state",Activator.CreateInstance(Model("Snapshot"),true));
        var dialog=(Window)Model("ModeWindow").GetMethod("ReviewSwitch",Members).Invoke(ui,
            new object[]{Enum.Parse(Model("Mode"),"Ace"),plan,choice,options});
        dialog.ShowInTaskbar=false;
        dialog.ShowActivated=false;
        dialog.Opacity=0;
        dialog.WindowStartupLocation=WindowStartupLocation.Manual;
        dialog.Left=dialog.Top=-22000;
        dialog.Show();
        try
        {
            Layout(dialog);
            var picker=Find<ComboBox>(dialog,"SwitchProfile");
            var start=Find<CheckBox>(dialog,"SwitchGameSelected");
            var stretch=Find<CheckBox>(dialog,"LinkStretch");
            var reboot=Find<CheckBox>(dialog,"RestartAfterApply");
            Check(picker.Items.Count==3 && picker.SelectedIndex==1 && start.IsChecked==true &&
                stretch.IsChecked==false && reboot.IsChecked==false,"Initial profile changed prior choices");
            var temporary=Find<CheckBox>(dialog,"OnlyThisTime");
            Check(temporary.IsChecked==false,"Mode confirmation must retain default memory");
            temporary.IsChecked=true;
            Check((bool)option.GetField("Temporary",Members).GetValue(choice),"Temporary mode choice not bound");
            stretch.IsChecked=true;
            picker.SelectedIndex=2;
            Check(stretch.IsChecked==false && reboot.IsChecked==false,"New game inherited another game's stretch");
            start.IsChecked=false;
            picker.SelectedIndex=1;
            var ok=Elements(dialog).OfType<Button>().Single(x=>(string)x.Content=="确认应用");
            Check(stretch.IsChecked==true && start.IsChecked==false && !ok.IsEnabled,
                "Saved profile not recalled or a missing screen allowed confirmation");
            stretch.IsChecked=false;
            Check(ok.IsEnabled,"Optional stretch blocked normal switching");
            picker.SelectedIndex=0;
            Layout(dialog);
            Check(!start.IsVisible && Find<CheckBox>(dialog,"SwitchGame0").IsChecked==true &&
                Find<CheckBox>(dialog,"SwitchGame1").IsChecked==false,"Multi-select no longer preserves choices");
            Check(!(bool)Model("GameChoices").GetProperty("Changed",Members).GetValue(choices,null),
                "Returning to the original selection left pending startup changes");
            Console.WriteLine("PASS compact game picker, independent stretch, custom settings and no startup writes");
        }
        finally { dialog.Close(); }
    }
    private static void NativePreset(object ui,IList items)
    {
        var games=Activator.CreateInstance(Model("GameChoices"),Members,null,new object[]{items},null);
        var type=Model("ModeWindow").GetNestedType("SwitchStretch",BindingFlags.NonPublic);
        var choice=Activator.CreateInstance(type,true);
        var monitor=Activator.CreateInstance(Model("MonitorItem"),true);
        const string id=@"DISPLAY\FAKE\123";
        Set(monitor,"Id",id);
        Set(monitor,"Name","虚拟屏幕");
        var screens=Array.CreateInstance(Model("MonitorItem"),1);
        screens.SetValue(monitor,0);
        Set(choice,"Screens",screens);
        Set(choice,"Monitor",monitor);
        Set(choice,"Selected",true);
        Set(choice,"Previous",new[]{"switch",id});
        var profiles=Array.CreateInstance(Model("GamePreset"),1);
        profiles.SetValue(Activator.CreateInstance(Model("GamePreset"),Members,null,
            new object[]{"china",id,"1440x1080",false,false},null),0);
        Set(type.GetField("Preferences",Members).GetValue(choice),"Presets",profiles);
        var options=Activator.CreateInstance(Model("ModeWindow").GetNestedType("SwitchOptions",BindingFlags.NonPublic),true);
        Set(options,"Games",games);
        var plan=Model("StartupOption").GetField("Change",Members).GetValue(items[0]);
        var view=(Window)Model("ModeWindow").GetMethod("ReviewSwitch",Members).Invoke(ui,
            new object[]{Enum.Parse(Model("Mode"),"Ace"),plan,choice,options});
        view.ShowInTaskbar=view.ShowActivated=false;
        view.Opacity=0;
        view.WindowStartupLocation=WindowStartupLocation.Manual;
        view.Left=view.Top=-22000;
        view.Show();
        try
        {
            Layout(view);
            Check(Find<CheckBox>(view,"SwitchGameSelected").IsChecked==true &&
                Find<CheckBox>(view,"LinkStretch").IsChecked==false &&
                !(bool)Model("GameChoices").GetProperty("Changed",Members).GetValue(games,null),
                "Initial game should recall its native preset without changing actual startup choices");
            Console.WriteLine("PASS initial game recalls native screen setting and preserves real login choice");
        }
        finally {view.Close();}
    }
    private static void Scheme(object ui,IList items)
    {
        var games=Activator.CreateInstance(Model("GameChoices"),Members,null,new object[]{items},null);
        var type=Model("ModeWindow").GetNestedType("SwitchStretch",BindingFlags.NonPublic);
        var choice=Activator.CreateInstance(type,true);
        Set(choice,"Screens",Array.CreateInstance(Model("MonitorItem"),0));
        Set(choice,"Previous",new string[0]);
        var view=(Window)Model("ModeWindow").GetMethod("SchemeWindow",Members).Invoke(ui,new object[]{choice,games});
        view.ShowInTaskbar=false;
        view.ShowActivated=false;
        view.Opacity=0;
        view.WindowStartupLocation=WindowStartupLocation.Manual;
        view.Left=view.Top=-22000;
        view.Show();
        try
        {
            Layout(view);
            var picker=Find<ComboBox>(view,"SchemePicker");
            var temporary=Find<CheckBox>(view,"OnlyThisTime");
            var stretch=Find<CheckBox>(view,"LinkStretch");
            Check(picker.Items.Count==3 && temporary.IsChecked==true,"Display-only default must be temporary");
            int index=picker.SelectedIndex;
            picker.SelectedIndex=index==1 ? 2 : 1;
            Check(!stretch.IsChecked.Value && !Elements(view).OfType<CheckBox>().Any(c=>c.Name=="SwitchGameSelected" ||
                c.Name=="RestartAfterApply"),"Display-only page must not change game startup or request a reboot");
            stretch.IsChecked=true;
            var ok=Find<Button>(view,"ApplyScheme");
            Check(!ok.IsEnabled,"Missing monitor should prevent stretch");
            picker.SelectedIndex=0;
            var save=Find<Button>(view,"SaveDisplayPreset");
            Check(save.IsVisible && !save.IsEnabled && Object.Equals(save.Content,"仅保存方案"),
                "A game can only be saved when its screen is known");
            Check(!(bool)Model("GameChoices").GetProperty("Changed",Members).GetValue(games,null),
                "Changed game startup in a display-only dialog");
            Console.WriteLine("PASS temporary scheme, independent game selection, no mode/startup/reboot changes");
        }
        finally {view.Close();}
    }
    private static void RestoreScheme(object ui,IList items)
    {
        var games=Activator.CreateInstance(Model("GameChoices"),Members,null,new object[]{items},null);
        var record=Activator.CreateInstance(Model("DisplayRecord"),true);
        var original=record.GetType().GetField("Original",Members).GetValue(record);
        Set(original,"X",1920u);Set(original,"Y",1080u);Set(original,"Hz",144u);
        Set(record,"Original",original);
        Set(record,"Monitor",@"DISPLAY\FAKE\123");
        var target=record.GetType().GetField("Target",Members).GetValue(record);
        Set(target,"X",1568u);Set(target,"Y",1080u);Set(target,"Hz",144u);
        Set(record,"Target",target);
        var caption=Model("ModeWindow").GetMethod("DisplaySchemeCaption",Static);
        Check((string)caption.Invoke(null,new object[]{null})=="原生显示" &&
            (string)caption.Invoke(null,new[]{record})=="自定义拉伸","Empty or legacy scheme label");
        Set(record,"Scheme","星河");
        Check((string)caption.Invoke(null,new[]{record})=="星河 · 自定义","1568x1080 is not standard 4:3");
        Set(target,"X",1440u);Set(record,"Target",target);
        Check((string)caption.Invoke(null,new[]{record})=="星河 · 4:3","1440x1080 must be labelled 4:3");
        var change=Activator.CreateInstance(Model("ModeWindow").GetNestedType("SchemeChange",BindingFlags.NonPublic),true);
        var modes=Array.CreateInstance(original.GetType(),2);
        modes.SetValue(target,0);
        Set(target,"X",1568u);Set(target,"Hz",120u);
        modes.SetValue(target,1);
        Set(change,"Modes",modes);
        Func<object> next=()=>change.GetType().GetField("Next",Members).GetValue(change);
        Func<string> game=()=>(string)next().GetType().GetField("Game",Members).GetValue(next());
        var view=(Window)Model("ModeWindow").GetMethod("RestoreSchemeWindow",Members).Invoke(ui,
            new object[]{record,games,change});
        view.ShowInTaskbar=view.ShowActivated=false;
        view.Opacity=0;
        view.WindowStartupLocation=WindowStartupLocation.Manual;
        view.Left=view.Top=-22000;
        view.Show();
        try
        {
            Layout(view);
            var picker=Find<ComboBox>(view,"SchemePicker");
            Check(picker.SelectedIndex==0 && picker.Items.Count==4 && next()==null &&
                ((ComboBoxItem)picker.SelectedItem).Content.ToString().Contains("1920 × 1080"),
                "No native restoration preview");
            picker.SelectedIndex=1;
            Check(Elements(view).OfType<Button>().Any(b=>Object.Equals(b.Content,"切换拉伸")) &&
                Elements(view).OfType<ComboBox>().Any(c=>c.Name=="StretchResolution"),
                "Should choose replacement resolution and confirm on one sheet");
            var apply=Elements(view).OfType<Button>().Single(b=>Object.Equals(b.Content,"切换拉伸"));
            var save=Find<Button>(view,"SaveDisplayPreset");
            Check(save.IsVisible && save.IsEnabled,"Should allow saving before applying or acknowledging scaling");
            var link=Find<CheckBox>(view,"LinkStretch");
            link.IsChecked=false;
            Check(save.IsEnabled && next()==null && apply.IsEnabled && Object.Equals(apply.Content,"恢复显示") &&
                !Find<ComboBox>(view,"StretchResolution").IsVisible,"Cannot prepare a native preset without restoring");
            link.IsChecked=true;
            Check(game()=="china" && !apply.IsEnabled && Find<CheckBox>(view,"OnlyThisTime").IsChecked==true &&
                Find<TextBlock>(view,"RateWarning").Text.Contains("降至 120 Hz"),"Manual scaling or lower-rate warning omitted");
            Find<CheckBox>(view,"SwitchScaleApproval").IsChecked=true;
            Check(apply.IsEnabled,"Manual scaling acknowledgement");
            Find<ComboBox>(view,"StretchResolution").SelectedIndex=0;
            Check(Find<TextBlock>(view,"RateWarning").Visibility==Visibility.Collapsed,"Stale refresh warning");
            picker.SelectedIndex=3;
            Check(game()==null && !apply.IsEnabled && !save.IsVisible,"Custom selection must reset manual confirmation");
            picker.SelectedIndex=0;
            Check(next()==null && apply.IsEnabled,"Return to original selection");
            Console.WriteLine("PASS single-confirmation scheme change, native restoration, scaling consent and refresh warning");
        }
        finally {view.Close();}
    }
    private static void Test(object ui,IList items)
    {
        var panel = Open(ui,items);
        try
        {
            Totals(panel,4,1,2);
            var search = Find<TextBox>(panel,"GameSearch");
            search.Text = "  BLUE  ";
            Totals(panel,1,1,0);
            Check(Visible(panel,"Blue Moon") && !Visible(panel,"星河"),"Name filter");
            search.Text = "d:/GAMES/中文";
            Totals(panel,1,0,0);
            Check(Visible(panel,"星河"),"Path filter");
            Click(panel,"GameEnabled");
            Check(Find<TextBlock>(panel,"GameEmpty").IsVisible,"Missing empty state");
            Click(panel,"GameClear");
            Totals(panel,4,1,2);
            Check(search.Text.Length == 0 && !Find<TextBlock>(panel,"GameEmpty").IsVisible,"Reset filter");
            Click(panel,"GameEnabled");
            Check(Visible(panel,"Blue Moon") && !Visible(panel,"星河"),"Enabled filter");
            Click(panel,"GamePending");
            Check(Visible(panel,"异常示例") && Visible(panel,"已移除游戏的自启项") && !Visible(panel,"Blue Moon"),
                "Problem and stale entry classification");
            search.Text = "异常";
            Totals(panel,1,0,1);
        }
        finally { panel.Close(); }
        var theme = Model("Theme");
        theme.GetField("ForceDark",Static).SetValue(null,(bool?)true);
        theme.GetMethod("Refresh",Static).Invoke(null,null);
        panel = Open(ui,items);
        try
        {
            Check(Find<TextBox>(panel,"GameSearch").Text == "异常" &&
                (string)Find<Button>(panel,"GamePending").Tag == "Primary","Filter lost on rebuild");
            panel.Width = 410;
            Layout(panel);
            Check(Find<TextBox>(panel,"GameSearch").ActualWidth > 48,"Narrow search box unusable");
            Click(panel,"GameClear");
            Totals(panel,4,1,2);
            Check(((SolidColorBrush)panel.Background).Color.G < 128,"Dark theme");
        }
        finally { panel.Close(); }
        items.Clear();
        panel = Open(ui,items);
        try
        {
            Totals(panel,0,0,0);
            Check(Find<TextBlock>(panel,"GameEmpty").IsVisible,"No installed games message");
        }
        finally { panel.Close(); }
    }
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            program = Assembly.LoadFile(Path.GetFullPath(args[0]));
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var ui = Activator.CreateInstance(Model("ModeWindow"),true);
            var main = (Window)Model("ModeWindow").GetField("Window",Members).GetValue(ui);
            try
            {
                // Give the sheet an owner without showing the main window or starting its Loaded workflow.
                new WindowInteropHelper(main).EnsureHandle();
                var items = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(Model("StartupOption")));
                items.Add(Entry("Blue Moon",@"D:\Games\Blue",true,false));
                items.Add(Entry("星河",@"D:\Games\中文目录",false,false));
                items.Add(Entry("异常示例",@"D:\Other",false,true));
                items.Add(Entry(null,null,false,false));
                CheckChoices(ui,items);
                CheckPresets(ui,items);
                NativePreset(ui,items);
                Scheme(ui,items);
                RestoreScheme(ui,items);
                Test(ui,items);
                Console.WriteLine("PASS game filters, sign-in stretch entry, counts, no matches, reset, refresh, dark and narrow views");
            }
            finally { main.Close(); app.Shutdown(); }
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
