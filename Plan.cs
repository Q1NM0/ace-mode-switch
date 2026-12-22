using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal enum Mode { Daily, Ace }

    internal sealed class Slot
    {
        internal RegistryHive Hive;
        internal RegistryView View;
        internal string Path, Name, Service;
        internal bool MachinePause;
        internal string Id { get { return Hive + "|" + View + "|" + Path + "|" + Name; } }
        internal string Label
        {
            get
            {
                if (Service != null) return Service == "ACE-BOOT" ? "ACE 预启动驱动" : Service;
                if (MachinePause) return "组件原启动设置";
                if (Path == @"SOFTWARE\LocalAceSwitch\Profiles") return "本机配置备份";
                if (Path == UserData.SwitchPath) return "上次切换记录";
                if (Path == @"Software\LocalAceSwitch\PausedGames")
                    return Name=="LocalAceSwitch.China" ? "无畏契约自启选择" : "游戏自启选择";
                if (Path == @"Software\LocalAceSwitch\Preferences")
                    return Name=="MinimalStartup" ? "极简启动" : "待重启记录";
                if (Name.StartsWith("LocalAceSwitch.Game.",StringComparison.Ordinal))
                    return Path.EndsWith(@"\Run", StringComparison.OrdinalIgnoreCase) && Path.IndexOf("StartupApproved") < 0
                        ? "游戏登录启动项" : "游戏自启许可";
                string display = Name;
                switch (Name)
                {
                    case "LocalAceSwitch.China": display = "无畏契约启动器"; break;
                    case "LocalAceSwitch.Verify": return "下次登录自动核对";
                    case "ACLOS": display = "厂商启动项"; break;
                    case "ACE-Tray": display = "ACE 托盘"; break;
                    case "TrayCommand": return "托盘启动命令备份";
                }
                if (Path.IndexOf("StartupApproved", StringComparison.OrdinalIgnoreCase) >= 0)
                    return display + (Name == "ACE-Tray" && Hive == RegistryHive.CurrentUser ? "用户许可" : "自启许可");
                if (Path.EndsWith(@"\Run", StringComparison.OrdinalIgnoreCase)) return display + "自启";
                return Name;
            }
        }
    }

    internal sealed class Setting
    {
        internal readonly object Data;
        internal readonly RegistryValueKind Kind;
        internal Setting(object value, RegistryValueKind kind) { Data = value; Kind = kind; }
        internal static Setting From(object value)
        {
            return new Setting(value, value == null ? RegistryValueKind.None :
                value is int ? RegistryValueKind.DWord : value is byte[] ? RegistryValueKind.Binary : RegistryValueKind.String);
        }
        internal bool Same(Setting other)
        {
            if (Kind != other.Kind) return false;
            var bytes = Data as byte[];
            return bytes != null ? other.Data is byte[] && bytes.SequenceEqual((byte[])other.Data) : Object.Equals(Data, other.Data);
        }
    }

    internal class SystemStore
    {
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenSCManager(string machine, string database, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr OpenService(IntPtr manager, string name, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ChangeServiceConfig(IntPtr service, uint type, uint start, uint error,
            string binary, string group, IntPtr tag, string dependencies, string account, string password, string display);
        [DllImport("advapi32.dll")]
        private static extern bool CloseServiceHandle(IntPtr handle);

        private static void Configure(string name, int? start)
        {
            IntPtr scm = OpenSCManager(null, null, 1);
            if (scm == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                IntPtr service = OpenService(scm, name, 2);
                if (service == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                try
                {
                    if (start.HasValue && !ChangeServiceConfig(service, UInt32.MaxValue, (uint)start.Value, UInt32.MaxValue,
                        null, null, IntPtr.Zero, null, null, null, null)) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                finally { CloseServiceHandle(service); }
            }
            finally { CloseServiceHandle(scm); }
        }
        internal virtual void CheckServiceAccess(string name) { Configure(name, null); }
        internal virtual ComponentReport ObserveComponents() { return ComponentReport.Inspect(); }
        internal virtual string[] ComponentNames()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services"))
                return key.GetSubKeyNames();
        }
        internal virtual bool TrustedComponent(string path)
        {
            for (var parent = System.IO.Directory.GetParent(path); parent != null; parent = parent.Parent)
                if ((parent.Attributes & System.IO.FileAttributes.ReparsePoint) != 0) return false;
            if ((System.IO.File.GetAttributes(path) & System.IO.FileAttributes.ReparsePoint) != 0) return false;
            using (var file = System.IO.File.Open(path,System.IO.FileMode.Open,System.IO.FileAccess.Read,
                System.IO.FileShare.Read))
            {
                var product = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductName;
                if (!String.Equals(product,"Anti-Cheat Expert",StringComparison.OrdinalIgnoreCase) &&
                    !String.Equals(product,"AntiCheatExpert",StringComparison.OrdinalIgnoreCase)) return false;
                string signer = ClientInfo.VerifiedPublisher(file);
                return signer == "ACEVILLE PTE LTD" || signer == "Tencent Technology (Shenzhen) Company Limited" ||
                    (path.EndsWith(".sys",StringComparison.OrdinalIgnoreCase) && signer == "Microsoft Windows Hardware Compatibility Publisher");
            }
        }
        internal virtual string[] Names(RegistryHive hive, RegistryView view, string path)
        {
            using (var root = RegistryKey.OpenBaseKey(hive, view))
            using (var key = root.OpenSubKey(path))
                return key == null ? new string[0] : key.GetValueNames();
        }
        internal virtual Setting Read(Slot slot)
        {
            if (slot.Path == UserData.SwitchPath)
            {
                CheckProfile(slot);
                return Setting.From(InstallLocation.IsInstalled ? UserData.Current.ReadSwitch() : null);
            }
            if (slot.Path == UserData.ProfilePath && InstallLocation.IsInstalled)
            {
                CheckProfile(slot);
                return Setting.From(UserData.Current.ReadBackup());
            }
            using (var root = RegistryKey.OpenBaseKey(slot.Hive, slot.View))
            using (var key = root.OpenSubKey(slot.Path))
            {
                object value = key == null ? null : key.GetValue(slot.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                return value == null ? Setting.From(null) : new Setting(value, key.GetValueKind(slot.Name));
            }
        }
        internal virtual void Write(Slot slot, Setting value)
        {
            if (slot.Path == UserData.SwitchPath)
            {
                CheckProfile(slot);
                if (value.Data == null ? value.Kind != RegistryValueKind.None :
                    value.Kind != RegistryValueKind.Binary || !(value.Data is byte[]))
                    throw new InvalidOperationException("上次切换记录类型异常。");
                UserData.Current.WriteSwitch((byte[])value.Data);
                return;
            }
            if (slot.Path == UserData.ProfilePath && InstallLocation.IsInstalled)
            {
                CheckProfile(slot);
                if (value.Data == null ? value.Kind != RegistryValueKind.None :
                    value.Kind != RegistryValueKind.Binary || !(value.Data is byte[]))
                    throw new InvalidOperationException("配置备份类型异常，未覆盖原备份。");
                UserData.Current.WriteBackup((byte[])value.Data);
                return;
            }
            if (slot.Service != null) { Configure(slot.Service, (int)value.Data); return; }
            using (var root = RegistryKey.OpenBaseKey(slot.Hive, slot.View))
            using (var key = value.Data == null ? root.OpenSubKey(slot.Path, true) : root.CreateSubKey(slot.Path))
            {
                if (key == null && value.Data == null) return;
                if (key == null) throw new InvalidOperationException("无法打开 " + slot.Path);
                if (value.Data == null) key.DeleteValue(slot.Name, false);
                else key.SetValue(slot.Name, value.Data, value.Kind);
            }
        }
        private static void CheckProfile(Slot slot)
        {
            if (slot.Hive != RegistryHive.LocalMachine || slot.View != RegistryView.Registry64 ||
                slot.Service != null || slot.Name != UserData.Sid)
                throw new InvalidOperationException("配置备份不属于当前账户。");
        }
    }

    internal sealed class Edit
    {
        internal Slot Slot;
        internal Setting Before, After;
        // Two separately verified writes can move one game preference without
        // changing the user's selection or its original backup.
        internal bool GameTransfer;
        internal string ValueLabel(Setting value)
        {
            if (Slot.MachinePause && Slot.Service == null) return value.Data == null ? "无" : "已暂存";
            if (Slot.Service != null)
                return new[] { "引导", "随系统启动", "自动", "按需启动", "禁用" }[(int)value.Data];
            if (Slot.Name == "TrayCommand") return value.Data == null ? "无" : "已备份";
            if (Slot.Path == @"Software\LocalAceSwitch\PausedGames") return value.Data==null ? "无" : "暂存";
            if (Slot.Path == @"Software\LocalAceSwitch\Preferences") return value.Data==null ? "无" : "已保存";
            if (Slot.Path.IndexOf("StartupApproved", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                byte[] marker = value.Data as byte[];
                if (marker == null || marker.Length != 12) return "默认";
                return marker[0] == 3 ? "禁止" : "允许";
            }
            if (Slot.Path.EndsWith(@"\Run", StringComparison.OrdinalIgnoreCase))
                return value.Data == null ? "关闭" : "开启";
            return value.Data == null ? "无" : Convert.ToString(value.Data, CultureInfo.InvariantCulture);
        }
        internal string Change
        {
            get
            {
                string from = ValueLabel(Before), to = ValueLabel(After);
                if (from == to) return Slot.Name == "TrayCommand" || Slot.MachinePause ? "更新备份" : "更新启动项";
                return from + "  →  " + to;
            }
        }
        internal string Summary() { return Slot.Label + "　" + Change; }
    }

    internal sealed class Plan
    {
        internal readonly List<Edit> Edits = new List<Edit>();
        internal readonly List<string> Issues = new List<string>();
        internal string ClientPath;
        internal string ComponentNote = "";
        internal string[] MissingFiles = new string[0], Unverified = new string[0], InactiveMissing = new string[0];
        internal string[] ResidualMissing = new string[0];
        internal string WarningDetail = "";
        internal string MissingNotice
        {
            get
            {
                if (ResidualMissing.Length == 0 && InactiveMissing.Length == 0) return null;
                var parts = new List<string>();
                if (InactiveMissing.Length != 0) parts.Add(InactiveMissing.Length + " 项已停止");
                if (ResidualMissing.Length != 0) parts.Add(ResidualMissing.Length + " 项仅剩登记，未检测到加载");
                return "文件缺失，" + String.Join("，",parts) + "。保留登记，无需处理。";
            }
        }
        internal bool CoverageWarning { get; set; }
        internal bool OpenClient { get; set; }
        internal bool Restart { get; set; }
        internal bool? ClientTrusted { get; set; }
        internal DateTime? BackupTime { get; set; }
        internal Mode? UndoMode { get; set; }
        internal Setting UndoToken { get; set; }
        private readonly SystemStore store;
        internal Plan(SystemStore store) { this.store = store; }
        internal string[] Names(RegistryHive hive, RegistryView view, string path) { return store.Names(hive, view, path); }
        internal void Check(bool success, string message) { if (!success && !Issues.Contains(message)) Issues.Add(message); }
        internal object Value(RegistryHive hive, RegistryView view, string path, string name)
        {
            return store.Read(new Slot { Hive = hive, View = view, Path = path, Name = name }).Data;
        }
        internal void Set(RegistryHive hive, RegistryView view, string path, string name, object value)
        {
            Add(new Slot { Hive = hive, View = view, Path = path, Name = name }, Setting.From(value));
        }
        internal void Service(string name, int start, bool pause = false)
        {
            var slot = new Slot { Hive = RegistryHive.LocalMachine, View = RegistryView.Registry64,
                Path = @"SYSTEM\CurrentControlSet\Services\" + name, Name = "Start", Service = name, MachinePause = pause };
            if (!Add(slot, Setting.From(start))) return;
            try { store.CheckServiceAccess(name); }
            catch (Exception e) { Check(false, name + " 无法修改启动类型：" + e.Message); }
        }
        private bool Add(Slot slot, Setting desired)
        {
            var before = store.Read(slot);
            if (before.Same(desired)) return false;
            var previous = Edits.Find(e => String.Equals(e.Slot.Id, slot.Id, StringComparison.OrdinalIgnoreCase));
            if (previous != null)
            {
                Check(previous.After.Same(desired), "启动项配置冲突：" + slot.Label);
                return false;
            }
            Edits.Add(new Edit { Slot = slot, Before = before, After = desired });
            return true;
        }
        internal bool Matches(Plan other)
        {
            if (other == null || UndoMode != other.UndoMode ||
                (UndoToken==null)!=(other.UndoToken==null) || (UndoToken!=null && !UndoToken.Same(other.UndoToken)) ||
                OpenClient != other.OpenClient || Edits.Count != other.Edits.Count || !Issues.SequenceEqual(other.Issues)
                || !String.Equals(ClientPath, other.ClientPath, StringComparison.OrdinalIgnoreCase)
                || !MissingFiles.SequenceEqual(other.MissingFiles,StringComparer.OrdinalIgnoreCase)
                || !Unverified.SequenceEqual(other.Unverified,StringComparer.OrdinalIgnoreCase)
                || !ResidualMissing.SequenceEqual(other.ResidualMissing,StringComparer.OrdinalIgnoreCase)) return false;
            for (int i = 0; i < Edits.Count; i++)
            {
                var a = Edits[i];
                var b = other.Edits[i];
                if (a.Slot.Id != b.Slot.Id || a.Slot.Service != b.Slot.Service || a.Slot.MachinePause != b.Slot.MachinePause ||
                    a.GameTransfer!=b.GameTransfer ||
                    !a.Before.Same(b.Before) || !a.After.Same(b.After)) return false;
            }
            return true;
        }
        internal void Apply(Action verify)
        {
            if (Issues.Count != 0) throw new InvalidOperationException(String.Join("\r\n", Issues));
            var written = new List<Edit>();
            string step = "回读配置";
            try
            {
                foreach (Edit edit in Edits)
                {
                    step = edit.Slot.Label;
                    if (!store.Read(edit.Slot).Same(edit.Before)) throw new InvalidOperationException("配置已被其他程序修改，请刷新。");
                    store.Write(edit.Slot, edit.After);
                    written.Add(edit);
                    if (!store.Read(edit.Slot).Same(edit.After)) throw new InvalidOperationException("Windows 回读值不一致。");
                }
                step = "复核所选模式";
                verify();
            }
            catch (Exception failure)
            {
                var issues = new List<string>();
                written.Reverse();
                foreach (var edit in written)
                {
                    // Keep the recovery record if any earlier rollback step failed.
                    if (issues.Count > 0 && (edit.GameTransfer || edit.Slot.MachinePause) &&
                        edit.Slot.Service == null && edit.After.Data != null)
                        continue;
                    try
                    {
                        var current = store.Read(edit.Slot);
                        if (current.Same(edit.Before)) continue;
                        if (!current.Same(edit.After)) throw new Exception("被其他程序修改");
                        store.Write(edit.Slot, edit.Before);
                        if (!store.Read(edit.Slot).Same(edit.Before)) throw new Exception("回读失败");
                    }
                    catch (Exception error) { issues.Add(edit.Slot.Label + "：" + error.Message); }
                }
                string message = step + "：" + failure.Message;
                if (issues.Count > 0) message += "\r\n以下设置未能还原：\r\n" + String.Join("\r\n", issues);
                else if (written.Count > 0) message += "\r\n本次已写入的设置均已还原。";
                throw new InvalidOperationException(message, failure);
            }
        }
    }
}
