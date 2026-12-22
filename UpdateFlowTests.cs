using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

// Match the real executable's TLS defaults when loading it from this test process.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class UpdateFlowTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Require(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(delegate { frame.Continue = false; }));
        Dispatcher.PushFrame(frame);
    }

    private static void WaitFor(Func<bool> predicate, string description, int milliseconds = 25000)
    {
        var elapsed = Stopwatch.StartNew();
        for (;;)
        {
            Pump();
            if (predicate()) return;
            if (elapsed.ElapsedMilliseconds > milliseconds) throw new TimeoutException(description);
            Thread.Sleep(20);
        }
    }

    private static void ShowHidden(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -22000;
        window.Top = -22000;
        window.Opacity = 0;
        window.Show();
        Pump();
        window.UpdateLayout();
    }

    private static IEnumerable<string> VisibleText(DependencyObject node)
    {
        var text = node as TextBlock;
        if (text != null && text.IsVisible) yield return text.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (string value in VisibleText(VisualTreeHelper.GetChild(node,i))) yield return value;
    }

    private static void Capture(Window panel, string file)
    {
        Pump();
        panel.UpdateLayout();
        var content = (FrameworkElement)panel.Content;
        var area = new Rect(0,0,content.ActualWidth,content.ActualHeight);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(area.Width),(int)Math.Ceiling(area.Height),
            96,96,PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var g = visual.RenderOpen())
        {
            g.DrawRectangle(panel.Background,null,area);
            g.DrawRectangle(new VisualBrush(content) {
                Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top
            },null,area);
        }
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(file)) encoder.Save(output);
    }

    private static Button FindAction(DependencyObject node, string name)
    {
        var button = node as Button;
        if (button != null && button.Name == name) return button;
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var match=FindAction(VisualTreeHelper.GetChild(node,i),name);
            if (match!=null) return match;
        }
        return null;
    }
    private static void CheckRules(object ui, string prefix, string signedFile)
    {
        const BindingFlags stat=BindingFlags.NonPublic|BindingFlags.Static;
        var type=ui.GetType();
        var assembly=type.Assembly;
        var client=assembly.GetType("LocalAceSwitch.RuleClient",true);
        string revision="R"+File.ReadAllLines(signedFile)[1];
        string launcherFile=Path.Combine(Path.GetDirectoryName(signedFile),"launchers.txt");
        string launcherRevision="L"+File.ReadAllLines(launcherFile)[1];
        string profileFile=Path.Combine(Path.GetDirectoryName(signedFile),"profiles.txt");
        string profileRevision="P"+File.ReadAllLines(profileFile)[1];
        if ((bool)type.GetMethod("CheckOnLaunch",stat).Invoke(null,null))
        {
            type.GetMethod("AutomaticRuleCheck",Private).Invoke(ui,null);
            WaitFor(()=> type.GetField("automaticRules",Private).GetValue(ui)==null &&
                !(bool)type.GetField("refreshQueued",Private).GetValue(ui),"Automatic rule check timeout",50000);
            Require(!(bool)type.GetField("ruleWarning",Private).GetValue(ui) &&
                ((string)client.GetProperty("State",stat).GetValue(null,null)).StartsWith(revision+"　"),"Automatic rule activation failed");
            Console.WriteLine("PASS installed rule check and automatic activation");
            Require(!(bool)type.GetField("launcherWarning",Private).GetValue(ui) &&
                ((string)client.GetProperty("LauncherState",stat).GetValue(null,null)).StartsWith(launcherRevision+"　"),
                "Automatic launcher rule activation failed");
            Require(!(bool)type.GetField("profileWarning",Private).GetValue(ui) &&
                ((string)client.GetProperty("ProfileState",stat).GetValue(null,null)).StartsWith(profileRevision+"　"),
                "Automatic profile activation failed");
            Console.WriteLine("PASS automatic activation of "+revision+", "+launcherRevision+" and "+profileRevision);
        }
        var panel=(Window)type.GetMethod("UpdatePanel",Private).Invoke(ui,null);
        try
        {
            ShowHidden(panel);
            var sync=FindAction(panel,"SyncRules");
            Require(FindAction(panel,"ImportShare")!=null && FindAction(panel,"ImportShare").IsEnabled,
                "Missing ZIP import on installed client");
            Require(sync!=null && sync.IsEnabled && FindAction(panel,"ImportRules").IsEnabled &&
                (string)sync.Content=="更新规则","Wrong or disabled rule controls");
            sync.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>sync.IsEnabled,"Live rule check timeout",50000);
            var text=String.Join(" ",VisibleText(panel));
            Require(text.Contains(revision+"　") && text.Contains("签名已验证") &&
                !(bool)type.GetField("ruleWarning",Private).GetValue(ui),"Rule sync failed");
            bool changed=(bool)client.GetMethod("Update",stat).Invoke(null,new object[]{signedFile,CancellationToken.None,null});
            Require(!changed,"Importing matching data should be a no-op");
            var launchers=FindAction(panel,"SyncLaunchers");
            Require(launchers!=null && launchers.IsEnabled && FindAction(panel,"ImportLaunchers").IsEnabled,
                "Missing launcher rule controls");
            launchers.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>launchers.IsEnabled,"Live launcher sync timeout",50000);
            Require(!(bool)type.GetField("launcherWarning",Private).GetValue(ui) &&
                String.Join(" ",VisibleText(panel)).Contains(launcherRevision+"　"),"Launcher sync failed");
            Require(!(bool)client.GetMethod("UpdateLaunchers",stat).Invoke(null,
                new object[]{launcherFile,CancellationToken.None,null}),"Importing the same launcher file should be a no-op");
            var profiles=FindAction(panel,"SyncProfiles");
            var import=FindAction(panel,"ImportProfiles");
            Require(profiles!=null && import!=null && profiles.IsEnabled && import.IsEnabled,
                "Missing profile rule controls");
            profiles.BringIntoView();
            Pump();
            Require(profiles.IsVisible && import.IsVisible && Window.GetWindow(profiles)==panel &&
                Window.GetWindow(import)==panel,"Profile controls inaccessible");
            profiles.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitFor(()=>profiles.IsEnabled,"Live profile sync timeout",50000);
            Require(!(bool)type.GetField("profileWarning",Private).GetValue(ui) &&
                String.Join(" ",VisibleText(panel)).Contains(profileRevision+"　"),"Profile sync failed");
            Require(!(bool)client.GetMethod("UpdateProfiles",stat).Invoke(null,
                new object[]{profileFile,CancellationToken.None,null}),"Importing matching profiles should be a no-op");
            Require(client.GetMethod("Initialize",stat).Invoke(null,null)==null &&
                client.GetProperty("LauncherWarning",stat).GetValue(null,null)==null &&
                client.GetProperty("ProfileWarning",stat).GetValue(null,null)==null &&
                ((string)client.GetProperty("State",stat).GetValue(null,null)).StartsWith(revision+"　") &&
                ((string)client.GetProperty("LauncherState",stat).GetValue(null,null)).StartsWith(launcherRevision+"　") &&
                ((string)client.GetProperty("ProfileState",stat).GetValue(null,null)).StartsWith(profileRevision+"　"),
                "Rule caches did not reload independently");
            Console.WriteLine("PASS manual update, signed offline import and reload "+revision+", "+launcherRevision+", "+profileRevision);
            Capture(panel,prefix+"-rules.png");
        }
        finally { panel.Close(); }
    }
    private static void CheckPublished(object ui, string prefix)
    {
        Type type = ui.GetType();
        var client = type.Assembly.GetType("LocalAceSwitch.UpdateClient",true);
        var address = (Uri)client.GetField("Address",BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        Require(address.Scheme == Uri.UriSchemeHttps && address.AbsolutePath.EndsWith("/latest.txt",StringComparison.Ordinal),
            "Expected the HTTPS manifest endpoint.");
        var panel = (Window)type.GetMethod("UpdatePanel",Private).Invoke(ui,null);
        try
        {
            ShowHidden(panel);
            var action = panel.Tag as Button;
            var cached=FindAction(panel,"ManagePackageCache");
            Require(cached!=null && cached.IsVisible && (string)cached.Content=="离线缓存",
                "Missing offline cache controls");
            var export=FindAction(panel,"ExportShare");
            var import=FindAction(panel,"ImportShare");
            Require(import!=null && import.IsVisible && (string)import.Content=="导入离线包",
                "Offline ZIP import not available");
            Require(export!=null && export.IsVisible && export.IsEnabled && (string)export.Content=="导出分享包",
                "Sharing action not available");
            // Check the app version once. Never retry or click a package download.
            Require(action != null && action.IsVisible && action.IsEnabled && Window.GetWindow(action) == panel &&
                type.GetField("available",Private).GetValue(ui) == null && (action.Content as string) == "检查更新",
                "Refusing to click anything except a fresh check.");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // Allow the two retries if the manifest request times out.
            WaitFor(() => action.IsEnabled && (action.Content as string) != "检查更新",
                "Timed out waiting for the HTTPS manifest check.",50000);
            Capture(panel,prefix + "-live.png");
            string text = String.Join(" | ",VisibleText(panel));
            Require(text.Contains("当前版本　v4.32.0") && text.Contains("已是最新版本") && text.Contains("版本签名已验证") &&
                (action.Content as string) == "重新检查", "Unexpected live result: " + text);
            Console.WriteLine("PASS HTTPS manifest, signature and up-to-date view / " + address);
        }
        finally { panel.Close(); }
    }

    private static void CheckSimulated(object ui, Window main, string prefix)
    {
        Type type = ui.GetType();
        var release = type.Assembly.GetType("LocalAceSwitch.ReleaseInfo",true);
        var ctor = release.GetConstructor(Private,null,
            new[] { typeof(Version),typeof(string),typeof(long),typeof(string),typeof(string) },null);
        const string note = "模拟版本，仅用于界面测试。";
        object info = ctor.Invoke(new object[] {
            new Version(4,33,0),"ACE-Mode-Switch-4.33.0-x64.msi",131072L,new string('0',64),note
        });
        type.GetMethod("ShowUpdateIndicator",Private).Invoke(ui,new[] { info });
        var indicator = (Button)main.FindName("Updates");
        Require((indicator.Content as string) == "发现新版", "Missing new-release indicator.");
        var panel = (Window)type.GetMethod("UpdatePanel",Private).Invoke(ui,null);
        try
        {
            ShowHidden(panel);
            Capture(panel,prefix + "-simulated.png");
            string text = String.Join(" | ",VisibleText(panel));
            var download = panel.Tag as Button;
            Require(text.Contains("发现新版 v4.33.0") && text.Contains(note) && download != null &&
                download.IsVisible && download.IsEnabled && (download.Content as string) == "下载更新",
                "Unexpected simulated view: " + text);
            Console.WriteLine("PASS simulated 4.33.0 indicator and download button, no package requested");
            var review=type.GetMethod("OfflineReview",Private);
            Require(review!=null,"Missing offline upgrade confirmation");
            foreach(var manifest in new object[]{null,info})
            {
                var sheet=(Window)review.Invoke(ui,new object[]{panel,manifest});
                try
                {
                    ShowHidden(sheet);
                    var choice=sheet.Tag as CheckBox;
                    var button=FindAction(sheet,"ConfirmOffline");
                    Require(button!=null && (string)button.Content=="仅导入规则" && choice!=null &&
                        choice.IsChecked==false && choice.IsVisible==(manifest!=null),"Unexpected default offline action");
                    if(manifest!=null)
                    {
                        choice.IsChecked=true;
                        Require((string)button.Content=="升级并导入","No explicit full upgrade choice");
                        Capture(sheet,prefix+"-offline.png");
                    }
                }
                finally { sheet.Close(); }
            }
            Console.WriteLine("PASS legacy rules only, explicit software upgrade, close without import or install");
        }
        finally { panel.Close(); }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Require(args.Length == 2 || (args.Length==4 && args[2]=="--rules"),
                "Usage: UpdateFlowTests.exe AceModeSwitch.exe screenshot-prefix [--rules rules.txt]");
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            var assembly = Assembly.LoadFile(Path.GetFullPath(args[0]));
            Require(assembly.GetName().Version == new Version(4,32,0,0),"Expected the 4.32 client.");
            var type = assembly.GetType("LocalAceSwitch.ModeWindow",true);
            // Deliberately skip the production entry point, tray and background update checker.
            var ui = Activator.CreateInstance(type,true);
            var main = (Window)type.GetField("Window",Private).GetValue(ui);
            try
            {
                ShowHidden(main);
                var updates = (Button)main.FindName("Updates");
                WaitFor(() => updates.IsEnabled,"Timed out waiting for the main window.");
                CheckPublished(ui,args[1]);
                if (args.Length==4 && args[2]=="--rules") CheckRules(ui,args[1],Path.GetFullPath(args[3]));
                CheckSimulated(ui,main,args[1]);
            }
            finally { main.Close(); app.Shutdown(); }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
