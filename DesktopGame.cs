using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace LocalAceSwitch
{
    // The stretch shortcut can only open the registered, signed mainland VALORANT launcher.
    internal static class DesktopGame
    {
        private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

        internal static string Valorant()
        {
            try
            {
                string path = ClientInfo.InstalledPath();
                Check(path);
                return path;
            }
            catch (Exception) { return null; }
        }

        internal static void Check(string target)
        {
            RequestOpen(target, null);
        }

        internal static void Open(string target)
        {
            RequestOpen(target, (path, directory) =>
                WithDesktop(shell => shell.ShellExecute(path, "", directory, "open", 1)));
        }

        internal static void RequestOpen(string target, Action<string, string> send)
        {
            if (String.IsNullOrEmpty(target) || target.Length > 255 || target.IndexOf('%') >= 0 ||
                !Same.Equals(target, ClientInfo.Normalize(target)) || !Same.Equals(target, ClientInfo.InstalledPath()) ||
                !Same.Equals(target, GameCatalog.Local(target, false)))
                throw new InvalidOperationException("未找到已登记的无畏契约国服登录器，请检查游戏安装。");

            // Recheck the opened file on every request and prevent replacement until dispatch.
            using (var file = new FileStream(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var resolved = new StringBuilder(512);
                uint length = GetFinalPathNameByHandle(file.SafeFileHandle, resolved, resolved.Capacity, 0);
                if (length == 0 || length >= resolved.Capacity || !Same.Equals(resolved.ToString(), @"\\?\" + target) ||
                    !ClientInfo.VerifyPublisher(file) ||
                    !Same.Equals(FileVersionInfo.GetVersionInfo(target).OriginalFilename, ClientInfo.ChinaExe))
                    throw new InvalidOperationException("无法核实无畏契约国服登录器的文件或腾讯签名。");
                if (send == null) return;
                try { send(target, Path.GetDirectoryName(target)); }
                catch (Exception e)
                {
                    throw new InvalidOperationException("无法通过当前用户的普通权限桌面启动，请手动打开无畏契约。", e);
                }
            }
        }

        // Use the desktop's IShellFolderViewDual.Application, never Shell.Application
        // created in this process and never Process.Start as a fallback.
        // https://devblogs.microsoft.com/oldnewthing/20131118-00/?p=2643
        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IShellWindows
        {
            [DispId(1610743816)]
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW(ref object location, ref object root, int windowClass, out int hwnd, int options);
        }

        [ComImport, Guid("D30C1661-CDAF-11D0-8A3E-00C04FC9E26E"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IWebBrowser2 { [DispId(203)] object Document { get; } }

        [ComImport, Guid("E7A1AF80-4D96-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IShellFolderViewDual { [DispId(1610743808)] object Application { get; } }

        [ComImport, Guid("A4C6892C-3BA9-11D2-9DEA-00C04FB16162"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IShellDispatch2
        {
            [DispId(1610809345)]
            void ShellExecute(string file, object arguments, object directory, object operation, object show);
        }

        internal static void InspectDesktop() { WithDesktop(null); }

        private static void WithDesktop(Action<IShellDispatch2> send)
        {
            IntPtr desktop = GetShellWindow();
            uint pid;
            if (desktop == IntPtr.Zero || GetWindowThreadProcessId(desktop, out pid) == 0 || pid == 0)
                throw new InvalidOperationException("未找到桌面。");
            IntPtr process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
            if (process == IntPtr.Zero) throw new InvalidOperationException("无法读取桌面身份。");
            IShellWindows windows = null;
            object browser = null, folder = null, application = null;
            try
            {
                VerifyExplorer(process, pid);
                var clsid = new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
                var iid = typeof(IShellWindows).GUID;
                Marshal.ThrowExceptionForHR(CoCreateInstance(ref clsid, IntPtr.Zero, 4, ref iid, out windows));
                object location = 0, root = null; // CSIDL_DESKTOP
                int hwnd;
                browser = windows.FindWindowSW(ref location, ref root, 8, out hwnd, 1); // SWC_DESKTOP, SWFO_NEEDDISPATCH
                uint owner;
                if (browser == null || hwnd == 0 || GetWindowThreadProcessId(new IntPtr(hwnd), out owner) == 0 || owner != pid)
                    throw new InvalidOperationException("无法确认桌面窗口。");
                folder = ((IWebBrowser2)browser).Document;
                application = ((IShellFolderViewDual)folder).Application;
                var shell = application as IShellDispatch2;
                if (shell == null || desktop != GetShellWindow() ||
                    GetWindowThreadProcessId(desktop, out owner) == 0 || owner != pid)
                    throw new InvalidOperationException("桌面会话已变化。");
                if (send != null) send(shell);
            }
            finally
            {
                CloseHandle(process);
                if (application != null) Marshal.ReleaseComObject(application);
                if (folder != null) Marshal.ReleaseComObject(folder);
                if (browser != null) Marshal.ReleaseComObject(browser);
                if (windows != null) Marshal.ReleaseComObject(windows);
            }
        }

        private static void VerifyExplorer(IntPtr process, uint pid)
        {
            var image = new StringBuilder(512);
            int length = image.Capacity;
            uint session;
            IntPtr token;
            using (var self = Process.GetCurrentProcess())
                if (!ProcessIdToSessionId(pid, out session) || session == 0 || session != self.SessionId ||
                    !QueryFullProcessImageName(process, 0, image, ref length) || !Same.Equals(image.ToString(),
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) ||
                    !OpenProcessToken(process, 8, out token)) throw new InvalidOperationException("无法核对桌面进程。");
            try
            {
                int elevated, returned;
                using (var current = WindowsIdentity.GetCurrent())
                using (var shell = new WindowsIdentity(token))
                    if (current.User == null || !current.User.Equals(shell.User) ||
                        !GetTokenInformation(token, 20, out elevated, sizeof(int), out returned) ||
                        returned != sizeof(int) || elevated != 0)
                        throw new InvalidOperationException("需要同一用户的普通权限桌面。");
            }
            finally { CloseHandle(token); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, int length, int flags);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid, out uint session);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int length);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int length, out int returned);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("ole32.dll")]
        private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, int context, ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IShellWindows windows);
    }
}
