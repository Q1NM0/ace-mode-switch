using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

using System.ServiceProcess;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class ModeLogin
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                if (!InstallLocation.IsInstalled) return;
                if (args.Length == 5 && args[0] == "verify")
                {
                    try
                    {
                        var message = StartupAudit.VerifyAtLogin(args);
                        if (message != null)
                            MessageBox.Show(message, "ACE 模式切换 · 启动检查", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    catch (Exception) { Activity.Log("启动检查", "无法完成核对，请打开主程序查看。"); }
                    return;
                }
                if (InstallLocation.PausePending) return;
                if (args.Length == 2 && args[0] == "game")
                {
                    using (var svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ACE-BOOT"))
                        if (svc == null || !Object.Equals(svc.GetValue("Start"),1)) return;
                    GameEntry.Launch(args[1]);
                    return;
                }
                if (args.Length != 2 || args[0] != "china")
                    throw new InvalidOperationException("请打开「ACE 模式切换」选择模式。");
                string path = args[1];
                if (!Names.Equals(ClientInfo.Normalize(path), path))
                    throw new InvalidOperationException("启动器路径有误，请重新应用所选模式。");
                using (var gate = new Mutex(false, @"Local\LocalAceSwitchSignIn"))
                {
                    bool acquired;
                    try { acquired = gate.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) return;
                    try { Launch(path); }
                    finally { gate.ReleaseMutex(); }
                }
            }
            catch (Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) Notify(ex.Message);
                else Notify("已取消启动器的 Windows 权限提示。需要时可从其官方快捷方式打开。");
            }
            catch (Exception ex) { Notify(ex.Message); }
        }

        private static void Notify(string detail)
        {
            MessageBox.Show("本次登录已暂停打开游戏客户端。\n\n" + detail,
                "ACE 模式切换", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static bool IsSelected(string path)
        {
            string desired = "\"" + Application.ExecutablePath + "\" china \"" + path + "\"";
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            using (var key = root.OpenSubKey(RunKey))
            {
                return key != null && Names.Equals(desired, key.GetValue("LocalAceSwitch.China") as string);
            }
        }

        private static void Launch(string path)
        {
            if (!IsSelected(path)) return; // Explorer can queue a Run command before a mode change.
            using (var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\ACE-BOOT"))
                if (service == null || !Object.Equals(service.GetValue("Start"),1)) return;
            if (!File.Exists(path)) throw new FileNotFoundException("找不到已登记的游戏启动器，请修复安装并重新应用模式。", path);
            if (!Names.Equals(path, ClientInfo.InstalledPath()))
                throw new InvalidOperationException("国服启动器路径与本机安装记录不符，请修复国服启动器并重新应用模式。");
            // Hold the very file verified until ShellExecute/CreateProcess has finished opening it.
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!ClientInfo.VerifyPublisher(file))
                    throw new InvalidOperationException("启动器的厂商数字签名未通过 Windows 验证，请通过官方渠道修复客户端。");
                if (!IsSelected(path)) return;
                if (ServiceState("ACE-BOOT") != ServiceControllerStatus.Running)
                    throw new InvalidOperationException("ACE-BOOT 驱动尚未运行。请打开「ACE 模式切换」核对状态并重启电脑。");
                if (ClientInfo.InSession("aclos-launcher", "无畏契约登录器", "AclosGameProxy") || !IsSelected(path) || InstallLocation.PausePending) return;
                StretchChoice.Open("china",delegate {
                    if(!IsSelected(path) || !Names.Equals(path,ClientInfo.InstalledPath()) || !GameEntry.Ready() ||
                        ClientInfo.InSession("aclos-launcher","无畏契约登录器","AclosGameProxy","VALORANT","VALORANT-Win64-Shipping"))
                        throw new InvalidOperationException("登录器已启动或自启配置已变化。");
                    using (Process started = Process.Start(new ProcessStartInfo(path)
                    {
                        // ACLOS has a vendor requireAdministrator manifest. Windows handles consent.
                        UseShellExecute = true,
                        WorkingDirectory = Path.GetDirectoryName(path)
                    })) { }
                });
            }
        }

        private static ServiceControllerStatus? ServiceState(string name)
        {
            try { using (var service = new ServiceController(name)) return service.Status; }
            catch (InvalidOperationException ex)
            {
                var cause = ex.InnerException as Win32Exception;
                if (cause != null && cause.NativeErrorCode == 1060) return null;
                throw;
            }
        }

    }
}
