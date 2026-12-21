using System;
using System.Reflection;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class TrayFlowTests
{
    private const BindingFlags Members = BindingFlags.NonPublic | BindingFlags.Instance;
    private static void Assert(bool valid, string what) { if (!valid) throw new InvalidOperationException(what); }
    private static bool HasCheckBox(DependencyObject node, string label)
    {
        var box = node as CheckBox;
        if (box != null && label.Equals(box.Content)) return true;
        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject && HasCheckBox((DependencyObject)child,label)) return true;
        return false;
    }
    private static void Wait(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue=false));
            Dispatcher.PushFrame(frame);
            if (condition()) return;
            Thread.Sleep(25);
        } while (timer.ElapsedMilliseconds < 8000);
        throw new TimeoutException("Tray workflow did not settle");
    }
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            var program = Assembly.LoadFile(Path.GetFullPath(args[0]));
            var type = program.GetType("LocalAceSwitch.ModeWindow",true);
            var ui = Activator.CreateInstance(type,true);
            Func<string,object> field = key => type.GetField(key,Members).GetValue(ui);
            Action<string,object[]> call = (key,values) => type.GetMethod(key,Members).Invoke(ui,values);
            var main = (Window)field("Window");
            main.WindowStartupLocation = WindowStartupLocation.Manual;
            main.Left = main.Top = -20000;
            new System.Windows.Interop.WindowInteropHelper(main).EnsureHandle();
            var settings = (Window)type.GetMethod("UpdatePanel",Members).Invoke(ui,null);
            try {
                Assert(HasCheckBox(settings,"仅在打开软件时自动检查软件和规则更新"),
                    "Update options still promise scheduled background checks");
            } finally { settings.Close(); }
            Console.WriteLine("PASS launch-only software and rule update preference");
            call("EnableTray",new object[]{false});
            call("PrepareTrayLaunch",null);
            main.Show();
            Wait(() => !main.IsVisible && !(bool)field("busy") && !(bool)field("trayLaunch"));
            var state = field("state");
            Assert(state != null && field("iconTone").ToString() != "Loading","Status icon did not initialise");
            var helper = state.GetType().GetField("Helper",Members);
            object saved = helper.GetValue(state);
            var normal = field("iconTone");
            helper.SetValue(state,false);
            call("Display",new[]{state});
            Assert(field("iconTone").ToString() == "Warning","No warning icon for missing helper");
            var notify = field("tray");
            Assert(((string)notify.GetType().GetProperty("Text").GetValue(notify,null)).Contains("核对"),"Warning tooltip missing");
            helper.SetValue(state,saved);
            call("Display",new[]{state});
            Assert(normal.Equals(field("iconTone")), "Stale warning after successful refresh");
            Console.WriteLine("PASS live status icon, warning tooltip and refresh");
            Assert(main.ShowInTaskbar && main.Opacity == 1d, "Tray launch did not release its startup state");
            main.ShowActivated = false;
            main.Opacity = 0;

            // Simulate an incoming check without outbound calls or preference writes.
            var release = program.GetType("LocalAceSwitch.ReleaseInfo",true);
            var info = Activator.CreateInstance(release, Members, null,
                new object[]{new Version(4,20,0),"ACE-Mode-Switch-4.20.0-x64.msi",1L,new string('0',64),"模拟更新"},null);
            call("ShowUpdateIndicator",new[]{info});
            foreach(string key in new[]{"tray","trayUpdates"})
            {
                var target = field(key);
                var caption = (string)target.GetType().GetProperty("Text").GetValue(target,null);
                Assert(caption.Contains("4.20.0"),"Missing update in " + key);
            }
            var panel = (Window)type.GetMethod("UpdatePanel",Members).Invoke(ui,null);
            Assert((string)((Button)panel.Tag).Content == "下载更新", "Download action unavailable");
            panel.Close();
            Console.WriteLine("PASS tray tooltip, menu and manual download action");

            call("ShowExisting",null);
            Wait(() => main.IsVisible && main.WindowState == WindowState.Normal && !(bool)field("busy"));
            main.WindowState = WindowState.Minimized;
            Wait(() => main.WindowState == WindowState.Minimized);
            Assert(main.IsVisible && main.ShowInTaskbar, "Ordinary minimize hid the tool in the tray");
            Assert(field("tray") == null && field("icon") == null, "Tray opt-in persisted after restoring");
            main.WindowState = WindowState.Normal;
            Console.WriteLine("PASS restore releases tray, ordinary minimize stays on taskbar");
            // Hook after Loaded so no network check is started.
            call("EnableUpdateCheck",null);
            var exit = main.FindName("ExitTool") as Button;
            Assert(exit != null && (string)exit.Content == "退出工具" && exit.IsEnabled, "Exit button unavailable");
            exit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert(!main.IsVisible && (bool)field("closed"),"Exit did not close the main window");
            Assert(field("tray") == null && field("icon") == null, "Resources retained after close");
            Console.WriteLine("PASS tray cleanup on exit");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { app.Shutdown(); }
    }
}
