using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace LocalAceSwitch
{
    internal enum TrayProtocol { None, Electron, Qt, Native, WinForms }

    internal static class LauncherTray
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct IconKey
        {
            public int Size;
            public IntPtr Owner;
            public uint Id;
            public Guid Guid;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        private delegate bool Visit(IntPtr window,IntPtr param);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Visit visit,IntPtr param);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr window,StringBuilder name,int size);
        [DllImport("shell32.dll",ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int Shell_NotifyIconGetRect(ref IconKey icon,out Rect bounds);

        private static string ClassName(IntPtr window)
        {
            var s = new StringBuilder(256);
            return GetClassName(window,s,s.Capacity) == 0 ? "" : s.ToString();
        }
        private static List<IntPtr> Windows(int pid)
        {
            var handles = new List<IntPtr>();
            bool ok = EnumWindows(delegate(IntPtr w,IntPtr unused) {
                int owner;
                if (GetWindowThreadProcessId(w,out owner) != 0 && owner == pid) handles.Add(w);
                return true;
            },IntPtr.Zero);
            if (!ok) handles.Clear();
            return handles;
        }
        private static bool Icon(IntPtr window,uint id,out Rect bounds)
        {
            var key = new IconKey { Size=Marshal.SizeOf(typeof(IconKey)), Owner=window, Id=id };
            return Shell_NotifyIconGetRect(ref key,out bounds)==0;
        }

        private const string HostClass = "Electron_NotifyIconHostWindow";
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool PostMessage(IntPtr window,uint message,UIntPtr id,IntPtr notification);

        internal static TrayProtocol Protocol(string name)
        {
            if (name==HostClass) return TrayProtocol.Electron;
            if (Regex.IsMatch(name,@"^Qt[56][A-Za-z0-9_]*TrayIconMessageWindowClass$")) return TrayProtocol.Qt;
            if (Regex.IsMatch(name,@"\AWindowsForms10\.Window\.0\.app\.0\.[0-9a-fA-F]+_r[0-9]+_ad[0-9]+\z",
                RegexOptions.CultureInvariant)) return TrayProtocol.WinForms;
            return TrayProtocol.Native;
        }

        internal static IntPtr Host(int pid,out uint icon,out TrayProtocol protocol,out bool ambiguous)
        {
            icon=0;
            ambiguous=false;
            protocol=TrayProtocol.None;
            IntPtr found=IntPtr.Zero;
            var windows=Windows(pid);
            if (windows.Count>64) { ambiguous=true; return IntPtr.Zero; }
            foreach (IntPtr window in windows)
            {
                var kind=Protocol(ClassName(window));
                // Notification icons may also be owned by the main window.
                // Query the shell only for this verified process, never guess at callback IDs.
                Rect bounds;
                for(uint id=0;id<=16;++id)
                {
                    if (!Icon(window,id,out bounds)) continue;
                    if (kind==TrayProtocol.Native && IsWindowVisible(window)) continue;
                    if (found!=IntPtr.Zero || ((kind==TrayProtocol.Electron || kind==TrayProtocol.WinForms) && id==0) ||
                        (kind==TrayProtocol.Qt && id!=0) || (kind!=TrayProtocol.Native && IsWindowVisible(window)))
                    { ambiguous=true; return IntPtr.Zero; }
                    found=window;
                    icon=id;
                    protocol=kind;
                }
            }
            return found;
        }

        internal static bool Matches(int pid,IntPtr host,uint icon,TrayProtocol protocol)
        {
            uint live;
            bool ambiguous;
            TrayProtocol kind;
            return pid>0 && host!=IntPtr.Zero && protocol!=TrayProtocol.None &&
                Host(pid,out live,out kind,out ambiguous)==host && !ambiguous && live==icon && protocol==kind;
        }

        private static bool ExitItem(AutomationElement item, ExitTarget target)
        {
            var info = item.Current;
            if (info.ProcessId!=target.Pid || !info.IsEnabled || info.IsOffscreen ||
                info.ControlType!=ControlType.MenuItem || !Accepts(target,info.Name)) return false;
            object expand;
            return !item.TryGetCurrentPattern(ExpandCollapsePattern.Pattern,out expand) ||
                ((ExpandCollapsePattern)expand).Current.ExpandCollapseState==ExpandCollapseState.LeafNode;
        }

        internal static bool Accepts(ExitTarget target,string label)
        {
            if (target.Game || !target.Tray) return false;
            if (target.Protocol==TrayProtocol.WinForms && !FormsClient(target)) return false;
            if (target.Special) return !target.Shared && DedicatedLaunchers.Accepts(target,label);
            var adapter=target.Adapter;
            bool builtin=!target.OnlineOnly && (IsExitName(label,target.Shared) ||
                (!target.Shared && label=="退出无畏契约登录器" && target.Name=="无畏契约" &&
                    System.IO.Path.GetFileName(target.Path)=="无畏契约登录器.exe"));
            if (adapter==null) return builtin;
            if (!LauncherRules.Active.Contains(adapter) || target.Shared!=adapter.Shared ||
                !String.Equals(adapter.Game,target.Name,StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(adapter.File,System.IO.Path.GetFileName(target.Path),StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(adapter.Protocol,target.Protocol.ToString(),StringComparison.OrdinalIgnoreCase)) return false;
            return label==adapter.Label || builtin;
        }

        internal static bool IsExitName(string name,bool shared=false)
        {
            if (name=="退出" || name=="退出程序" || name=="退出客户端" || name=="Exit" || name=="Quit") return true;
            if (shared) return name=="退出WeGame" || name=="退出 WeGame" || name=="退出平台" || name=="Exit WeGame";
            return name=="退出登录器" || name=="退出启动器" ||
                name=="Exit Launcher" || name=="Quit Launcher";
        }

        private static bool FormsClient(ExitTarget target)
        {
            return target.Special && target.Tray && !target.Game && !target.Shared && target.Adapter==null &&
                String.Equals(System.IO.Path.GetFileName(target.Path),"launcher_main.exe",StringComparison.OrdinalIgnoreCase);
        }

        private static bool MenuWindow(IntPtr hwnd,ExitTarget target)
        {
            int owner;
            if (!IsWindowVisible(hwnd)) return false;
            uint thread=GetWindowThreadProcessId(hwnd,out owner);
            if (thread==0 || owner!=target.Pid) return false;
            string cls=ClassName(hwnd);
            if (target.Protocol==TrayProtocol.WinForms)
            {
                // NotifyIcon.ShowContextMenu sets the hidden host to the foreground.
                // Match only that UI thread's ContextMenuStrip (with/without CS_DROPSHADOW).
                if (!FormsClient(target) || GetForegroundWindow()!=target.Window ||
                    GetWindowThreadProcessId(target.Window,out owner)!=thread || owner!=target.Pid) return false;
                string host=ClassName(target.Window);
                return Protocol(host)==TrayProtocol.WinForms &&
                    (cls==host.Replace(".Window.0.",".Window.20808.") || cls==host.Replace(".Window.0.",".Window.808."));
            }
            if (target.Special && (target.Protocol!=TrayProtocol.Qt ||
                GetWindowThreadProcessId(target.Window,out owner)!=thread || owner!=target.Pid)) return false;
            if ((target.Special || cls=="#32768") &&
                (GetWindowThreadProcessId(GetForegroundWindow(),out owner)==0 || owner!=target.Pid)) return false;
            return cls=="#32768" || (!target.Special && cls=="Chrome_WidgetWin_2") ||
                Regex.IsMatch(cls,@"^Qt[56][A-Za-z0-9_]*QWindowPopup(?:DropShadow)?(?:SaveBits)?(?:OwnDC)?(?:Icon)?$");
        }

        private static List<AutomationElement> ExitItems(IntPtr menu,ExitTarget target)
        {
            var root = AutomationElement.FromHandle(menu);
            if (root.Current.ProcessId != target.Pid) throw new InvalidOperationException();
            var items = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.MenuItem));
            return items.Cast<AutomationElement>().Where(x => ExitItem(x,target)).ToList();
        }

        // The framework-specific callbacks come from Electron notify_icon_host.cc,
        // Qt qwindowssystemtrayicon.cpp and .NET 8 NotifyIcon.cs. For other hosts only request the
        // standard Windows context menu. Never send menu IDs, key presses or clicks.
        private static bool OpenMenu(ExitTarget target)
        {
            int owner;
            Rect box;
            var hwnd=target.Window;
            if (!Icon(hwnd,target.Icon,out box) || GetWindowThreadProcessId(hwnd,out owner)==0 ||
                owner!=target.Pid || Protocol(ClassName(hwnd))!=target.Protocol) return false;
            if (target.Protocol==TrayProtocol.WinForms && (!FormsClient(target) || target.Icon==0)) return false;
            if (target.Special && (target.Shared || target.OnlineOnly || target.Adapter!=null ||
                (target.Protocol!=TrayProtocol.WinForms && target.Protocol!=TrayProtocol.Qt))) return false;
            // Only the selected client may bring its own popup or confirmation to the front.
            AllowSetForegroundWindow(target.Pid);
            if (target.Protocol==TrayProtocol.WinForms)
                return PostMessage(hwnd,0x0800,new UIntPtr(target.Icon),new IntPtr(0x0205));
            if (target.Protocol==TrayProtocol.Electron)
                return PostMessage(hwnd,0x8001,new UIntPtr(target.Icon),new IntPtr(0x0204));
            int x=box.Left+(box.Right-box.Left)/2,y=box.Top+(box.Bottom-box.Top)/2;
            if (x<Int16.MinValue || x>Int16.MaxValue || y<Int16.MinValue || y>Int16.MaxValue) return false;
            uint point=unchecked((uint)((x&65535)|(y<<16)));
            if (target.Protocol==TrayProtocol.Qt)
                return PostMessage(hwnd,0x8065,new UIntPtr(point),new IntPtr(0x007B));
            return target.Protocol==TrayProtocol.Native && !IsWindowVisible(hwnd) &&
                PostMessage(hwnd,0x007B,new UIntPtr(unchecked((ulong)hwnd.ToInt64())),new IntPtr(unchecked((int)point)));
        }

        internal static bool Exit(ExitTarget target,CancellationToken stop,Func<bool> verify)
        {
            int pid = target.Pid;
            if (target.Game || !target.Tray || stop.IsCancellationRequested ||
                !Matches(pid,target.Window,target.Icon,target.Protocol)) return false;
            var all = Windows(pid);
            if (!all.Contains(target.Window)) return false;
            var before = new HashSet<IntPtr>(all.Where(IsWindowVisible));
            if (stop.IsCancellationRequested || !OpenMenu(target)) return false;
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < 3000 && !stop.WaitHandle.WaitOne(120))
            {
                var menus = Windows(pid).Where(w => !before.Contains(w) && MenuWindow(w,target)).ToList();
                if (menus.Count == 0) continue;
                if (menus.Count != 1) return false;
                IntPtr menu = menus[0];
                var exits = ExitItems(menu,target);
                if (exits.Count == 0) continue;
                if (exits.Count!=1) return false;
                string expected=exits[0].Current.Name;
                if (!Accepts(target,expected) || stop.IsCancellationRequested || !verify() ||
                    stop.IsCancellationRequested || timer.ElapsedMilliseconds >= 5000 ||
                    !Windows(pid).Where(w => !before.Contains(w) && MenuWindow(w,target)).SequenceEqual(new[]{menu})) return false;
                var live = ExitItems(menu,target);
                object action;
                if (live.Count != 1 || !Automation.Compare(exits[0],live[0]) ||
                    !live[0].TryGetCurrentPattern(InvokePattern.Pattern,out action) ||
                    !MenuWindow(menu,target) || !ExitItem(live[0],target) || live[0].Current.Name!=expected ||
                    timer.ElapsedMilliseconds >= 5000 || stop.IsCancellationRequested) return false;
                ((InvokePattern)action).Invoke();
                return true;
            }
            return false;
        }
    }
}
