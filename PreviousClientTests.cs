using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

// Exercise the original 4.31 assembly. No recompilation of its update code, disk staging,
// production entry point, button clicks, installer invocation, or changes to preferences.
internal static class PreviousClientTests
{
    private const string ClientHash = "C647A28408CA703EDC2298ABA5B9F0AC239BFE609625D986BDA55CCD64F6025B";
    private const string Endpoint = "https://ace-mode-updates.mighty-cream-5687.chatgpt.site/latest.txt";
    private const string PackageName = "ACE-Mode-Switch-4.32.0-x64.msi";
    private const int PackageLimit = 32 * 1024 * 1024;
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static byte[] ReadLocal(string path, int max)
    {
        string full = Path.GetFullPath(path);
        Require(full.Length > 3 && full[1] == ':' &&
            new DriveInfo(full.Substring(0,3)).DriveType == DriveType.Fixed, "Expected a local file.");
        using (var file = new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read))
        using (var reader = new BinaryReader(file))
        {
            Require(file.Length > 0 && file.Length <= max, "Invalid local file size.");
            var data = reader.ReadBytes((int)file.Length);
            Require(data.Length == file.Length, "Truncated input.");
            return data;
        }
    }

    private static string Digest(byte[] bytes)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","");
    }

    private static T Value<T>(object target, string field)
    {
        return (T)target.GetType().GetField(field,Instance).GetValue(target);
    }

    private static void ExpectRejection(Action operation)
    {
        try { operation(); }
        catch (TargetInvocationException error)
        {
            if (error.InnerException is InvalidDataException) return;
            throw;
        }
        throw new InvalidOperationException("The historical client accepted corrupted data.");
    }

    private static IEnumerable<string> Labels(DependencyObject node)
    {
        var label = node as TextBlock;
        if (label != null && label.IsVisible) yield return label.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            foreach (var text in Labels(VisualTreeHelper.GetChild(node,i))) yield return text;
    }

    private static void CheckPanel(Assembly client, object verified)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        Window owner = null, panel = null;
        try
        {
            var type = client.GetType("LocalAceSwitch.ModeWindow",true);
            object ui = Activator.CreateInstance(type,true);
            owner = Value<Window>(ui,"Window");
            // Create only an owner handle. Never show the main window or run its Loaded handlers.
            new WindowInteropHelper(owner).EnsureHandle();
            type.GetMethod("ShowUpdateIndicator",Instance).Invoke(ui,new object[] { verified });
            var badge = (Button)owner.FindName("Updates");
            Require((badge.Content as string) == "发现新版", "The 4.31 update indicator did not change.");
            panel = (Window)type.GetMethod("UpdatePanel",Instance).Invoke(ui,null);
            panel.ShowActivated = false;
            panel.ShowInTaskbar = false;
            panel.WindowStartupLocation = WindowStartupLocation.Manual;
            panel.Left = panel.Top = -22000;
            panel.Opacity = 0;
            panel.IsHitTestVisible = false;
            panel.Show();
            panel.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
            panel.UpdateLayout();
            var download = panel.Tag as Button;
            string visible = String.Join("\n",Labels(panel));
            Require(visible.Contains("当前版本　v4.31.0") && visible.Contains("发现新版 v4.32.0") &&
                visible.Contains("版本签名已验证") && visible.Contains(Value<string>(verified,"Notes")),
                "The original update panel did not display the verified release and notes.");
            Require(download != null && Window.GetWindow(download) == panel && download.IsVisible &&
                download.IsEnabled && (download.Content as string) == "下载更新", "Download button missing or disabled.");
            Console.WriteLine("PASS Original WPF panel: 4.31.0 -> 4.32.0, verified notes and download button (no click).");
        }
        finally
        {
            if (panel != null) panel.Close();
            if (owner != null) owner.Close();
            app.Shutdown();
        }
    }

    private static void Run(bool online, string location, string oldExe, string reference)
    {
        // Assembly.Load(byte[]) leaves Assembly.Location empty. The original
        // 4.31 rule panel resolves its installed/data folders from that path.
        string full = Path.GetFullPath(oldExe);
        Assembly assembly;
        using (var locked = new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            var bytes = ReadLocal(full,4 * 1024 * 1024);
            Require(Digest(bytes) == ClientHash, "Expected the original published 4.31 executable.");
            assembly = Assembly.LoadFile(full);
        }
        var feed = assembly.GetType("LocalAceSwitch.UpdateFeed",true);
        var client = assembly.GetType("LocalAceSwitch.UpdateClient",true);
        var current = (Version)client.GetField("Current",Static).GetValue(null);
        Require(current == new Version(4,31,0,0) && current == assembly.GetName().Version,
            "Unexpected original client version.");
        var address = (Uri)client.GetField("Address",Static).GetValue(null);
        Require(address.AbsoluteUri == Endpoint, "Unexpected historical feed address.");
        Console.WriteLine("PASS Pinned 4.31.0.0 executable and original HTTPS endpoint.");

        object release;
        if (online)
        {
            release = client.GetMethod("Check",Static).Invoke(null,new object[] { CancellationToken.None });
        }
        else
        {
            var manifest = ReadLocal(Path.Combine(location,"latest.txt"),4096);
            var key = (string)assembly.GetType("LocalAceSwitch.FeedKey",true).GetField("Xml",Static).GetRawConstantValue();
            var verify = feed.GetMethod("Verify",Static);
            release = verify.Invoke(null,new object[] { manifest, key });
            byte[] altered = (byte[])manifest.Clone();
            // Change only signed note data, leaving the signature field untouched.
            int offset = 0;
            for (int n = 0; n < 5; n++) offset = Array.IndexOf(altered,(byte)10,offset) + 1;
            altered[offset] = (byte)(altered[offset] == 'A' ? 'B' : 'A');
            ExpectRejection(delegate { verify.Invoke(null,new object[] { altered, key }); });
            Console.WriteLine("PASS 4.31 rejected modified signed release notes.");
        }
        var newer = release.GetType().GetMethod("IsNewer",Instance);
        Require(Value<Version>(release,"Version") == new Version(4,32,0) &&
            Value<string>(release,"FileName") == PackageName &&
            (bool)newer.Invoke(release,new object[] { current }) &&
            !(bool)newer.Invoke(release,new object[] { new Version(4,32,0,0) }),
            "Wrong release, filename or version comparison.");
        byte[] data = online
            ? (byte[])client.GetMethod("Download",Static).Invoke(null,new object[] { release, CancellationToken.None, null })
            : ReadLocal(Path.Combine(location,PackageName),PackageLimit);
        var verifyPackage = feed.GetMethod("VerifyPackage",Static);
        using (var input = new MemoryStream(data,false))
            verifyPackage.Invoke(null,new object[] { input, release });
        var digest = Digest(data);
        Require(data.LongLength == Value<long>(release,"Size") && digest == Value<string>(release,"Sha256"),
            "Package differs from signed metadata.");
        if (reference != null)
        {
            Require(data.SequenceEqual(ReadLocal(reference,PackageLimit)), "Release and local MSI differ.");
            Console.WriteLine("PASS Exact byte match with local MSI.");
        }
        byte[] changed = (byte[])data.Clone();
        changed[0] ^= 1;
        using (var invalid = new MemoryStream(changed,false))
            ExpectRejection(delegate { verifyPackage.Invoke(null,new object[] { invalid,release }); });
        Console.WriteLine("PASS {0}: verified signature and MSI, rejected changed bytes. Bytes={1} SHA256={2}",
            online ? "4.31 HTTPS client" : "4.31 offline client", data.Length, digest);
        CheckPanel(assembly,release);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 3 && args[0] == "--online") Run(true,null,args[2],args[1]);
            else if ((args.Length == 2 || args.Length == 3) && !args[0].StartsWith("--",StringComparison.Ordinal))
                Run(false,args[0],args[1],args.Length == 3 ? args[2] : null);
            else throw new ArgumentException("Use: PreviousClientTests.exe dist old.exe [expected.msi] OR --online expected.msi old.exe");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetBaseException());
            return 1;
        }
    }
}
