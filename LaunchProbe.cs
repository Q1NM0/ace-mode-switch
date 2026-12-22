using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

// Only the isolated test harness has an old version. No installer or tray is started.
[assembly: AssemblyVersion("4.29.0.0")]

namespace LocalAceSwitch
{
    internal static class LaunchProbe
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
            var ui = new ModeWindow();
            var window = ui.Window;
            window.Left = -22000; window.Top = -22000;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.ShowInTaskbar = false; window.ShowActivated = false; window.Opacity = 0;
            ui.EnableUpdateCheck();
            try
            {
                window.Show();
                var indicator = (Button)window.FindName("Updates");
                // Allow three 12-second checks plus retry delays and WPF initialization.
                var deadline = DateTime.UtcNow.AddSeconds(50);
                while ((string)indicator.Content != "发现新版" || !indicator.IsEnabled)
                {
                    if (DateTime.UtcNow > deadline) throw new Exception("No startup notification. " + indicator.ToolTip);
                    var frame = new DispatcherFrame();
                    app.Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(() => frame.Continue=false));
                    Dispatcher.PushFrame(frame);
                    Thread.Sleep(20);
                }
                var info = (ReleaseInfo)typeof(ModeWindow).GetField("available",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ui);
                if (!info.IsNewer(UpdateClient.Current) || info.Version != new Version(4,30,0))
                    throw new Exception("Invalid version");
                Console.WriteLine("PASS launch check, earlier test version {0} to live {1}",UpdateClient.Current,info.Version);
                bool ready = false;
                deadline = DateTime.UtcNow.AddSeconds(8);
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                timer.Tick += delegate {
                    var panel = window.OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible);
                    if (panel != null)
                    {
                        var action = panel.Tag as Button;
                        ready = action != null && action.IsEnabled && (string)action.Content == "下载更新";
                        timer.Stop();
                        panel.Close();
                    }
                    if (DateTime.UtcNow > deadline) { timer.Stop(); window.Close(); }
                };
                timer.Start();
                indicator.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                timer.Stop();
                if (!ready) throw new Exception("New release action unavailable");
                Console.WriteLine("PASS new version panel, download offered, closed without installing");
                byte[] bytes = UpdateClient.Download(info,CancellationToken.None,null);
                if (!bytes.SequenceEqual(File.ReadAllBytes(args[0]))) throw new Exception("Unexpected download");
                Console.WriteLine("PASS signed update downloaded into memory, matches released MSI");
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
            finally { window.Close(); app.Shutdown(); }
        }
    }
}
