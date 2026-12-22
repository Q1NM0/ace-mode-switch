using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;
using LocalAceSetup;

internal static class SetupLauncher
{
    [DllImport("msi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiQueryProductStateW(string productCode);

    [DllImport("msi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiGetProductInfoExW(string productCode,string userSid,int context,
        string property,StringBuilder value,ref int length);

    // Don't repair an independent build with the same ProductCode, or a per-user registration.
    private static bool SamePackage()
    {
        const int machine=4;
        var code=new StringBuilder(64);
        int size=code.Capacity;
        return MsiGetProductInfoExW(PackageInfo.ProductCode,null,machine,"PackageCode",code,ref size)==0 &&
            String.Equals(code.ToString(),PackageInfo.PackageCode,StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Installed
    {
        private readonly string app, data, desktop;

        internal Installed()
        {
            // The first-time setup wizard can suggest defaults or previous locations.
            // Repair requires the actual MSI registration, including the current data path.
            using (var key=Registry.LocalMachine.OpenSubKey(@"SOFTWARE\LocalAceSwitch\Install"))
            {
                if (key==null) throw new InvalidOperationException();
                app=PathValue(key,"ProgramPath");
                data=PathValue(key,"DataPath");
                object setting=key.GetValue("DesktopShortcut",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (setting!=null && !Object.Equals(setting,"1")) throw new InvalidOperationException();
                desktop=setting==null ? "" : "1";
            }
        }
        private static string PathValue(RegistryKey key,string name)
        {
            if (key.GetValueKind(name)!=RegistryValueKind.String) throw new InvalidOperationException();
            return ((string)key.GetValue(name)).TrimEnd('\\');
        }
        internal string Inspect()
        {
            var now=new Installed();
            if (!SamePackage() || !LocationRules.Same(app,now.app) ||
                !LocationRules.Same(data,now.data) || desktop!=now.desktop) throw new InvalidOperationException();
            LocationRules.Check(app,data);
            string menu=CommonFolder(Environment.SpecialFolder.CommonPrograms);
            string link=desktop=="1" ? Path.Combine(CommonFolder(Environment.SpecialFolder.CommonDesktopDirectory),
                "ACE 模式切换.lnk") : null;
            return SetupPackage.Inspect(app,PackageInfo.MainDigest,PackageInfo.HelperDigest,
                Path.Combine(menu,"ACE 模式切换.lnk"),Path.Combine(menu,"恢复显示设置.lnk"),link);
        }
        private static string CommonFolder(Environment.SpecialFolder name)
        {
            string folder=Environment.GetFolderPath(name);
            if (String.IsNullOrEmpty(folder) || !Directory.Exists(folder) ||
                new DriveInfo(Path.GetPathRoot(folder)).DriveType!=DriveType.Fixed) throw new IOException();
            for (var d=new DirectoryInfo(folder); d!=null; d=d.Parent)
                if ((d.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException();
            return folder;
        }
    }

    private static int Repair()
    {
        Installed current;
        string issue;
        try
        {
            current=new Installed();
            issue=current.Inspect();
        }
        catch (Exception)
        {
            return Notice("无法核对原安装包或安装位置，未执行修复。请确认原磁盘已连接、目录可访问，并使用原版本的同一份安装包。",1605);
        }
        if (issue.Length==0)
            return Notice("已安装 ACE 模式切换 "+PackageInfo.Version+"。主程序、登录助手和快捷方式检查通过。\r\n\r\n"+
                "请从开始菜单打开「ACE 模式切换」。",0);
        if (MessageBox.Show("以下项目缺失或与安装包不一致\r\n\r\n"+issue+
            "\r\n\r\n请先退出工具。修复将重新安装程序文件和原有快捷方式，保留安装位置、设置和备份。是否修复安装？",
            "ACE 模式切换 "+PackageInfo.Version+" · 修复安装",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2)!=DialogResult.Yes) return 1602;
        int result;
        using (var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("Setup.msi"))
        {
            result=SetupPackage.Run(resource,PackageInfo.Digest,delegate(string path) {
                try
                {
                    if (issue!=current.Inspect()) throw new InvalidOperationException();
                }
                catch (Exception)
                {
                    return Notice("安装状态已变化或无法核实，已停止修复。请重新运行安装包检查。",1605);
                }
                return Install(path,true);
            });
        }
        if (result==3010)
            return Notice("修复尚需重启。请保存工作后自行重启，再打开安装包复查。",result);
        if (result==1602) return Notice("已取消修复。可再次打开安装包检查。",result);
        if (result!=0) return result;
        try
        {
            string remaining=current.Inspect();
            if (remaining.Length!=0)
                return Notice("修复后仍有项目未通过检查。请先退出工具再重试。\r\n\r\n"+remaining,1603);
        }
        catch (Exception)
        {
            return Notice("Windows Installer 已结束，但未能确认修复结果。请核对原安装位置，再打开安装包复查。",1603);
        }
        return Notice("修复完成。主程序、登录助手和快捷方式检查通过。\r\n\r\n请从开始菜单打开「ACE 模式切换」。",0);
    }

    private static int Notice(string message,int code,string report=null)
    {
        if(code!=0 && code!=3010 && code!=1602)
        {
            // Preflight messages are fixed locally and contain no file names.
            SetupResult.ShowFailure(message,report ?? ("ACE 模式切换 "+PackageInfo.Version+"　安装准备　代码 "+code+"\r\n"+message));
            return code;
        }
        MessageBox.Show(message, "ACE 模式切换 " + PackageInfo.Version + " · 安装",
            MessageBoxButtons.OK,MessageBoxIcon.Information);
        return code;
    }

    private static int Install(string path,bool repair)
    {
        string folder = Path.GetDirectoryName(path);
        string root = Path.GetDirectoryName(folder);
        string log = Path.Combine(folder,"MSI" + Guid.NewGuid().ToString("N") + ".log");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),SetupPackage.Command(path,log,repair)) {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false
        };
        // Keep the chosen temporary root local to this installation process.
        start.EnvironmentVariables["TEMP"] = root;
        start.EnvironmentVariables["TMP"] = root;
        int code;
        using (var installer = Process.Start(start))
        {
            installer.WaitForExit();
            code = installer.ExitCode;
        }
        if (code == 0 || code == 1602 || code == 3010)
        {
            try { File.Delete(log); }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
            return code;
        }
        // This path also works when the MSI dialog action itself failed to load.
        string details = SetupResult.ReadLog(log,folder);
        string reason = SetupResult.Explain(code == 1603 && details.Length != 0 ? details : "Error " + code);
        return Notice((repair ? "修复未完成。" : "安装未完成。") + "Windows Installer 返回代码 " + code + "。\r\n\r\n" + reason +
            (details.Length == 0 ? "" : "\r\n\r\n本机日志（可能含个人路径，请勿直接公开）\r\n" + log),code,
            SetupResult.FailureReport(code,details));
    }

    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        try
        {
            // Some Windows configurations do not offer an elevation prompt.
            using (var identity = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    return Notice("当前没有管理员权限，尚未开始安装。请让电脑管理员运行完整 EXE 安装包。",1925);
            bool first;
            using (var gate = new Mutex(false,@"Local\AceModeSetup-" + PackageInfo.ProductCode,out first))
            {
                if (!first) return Notice("安装向导已经打开，请先完成当前安装。",1618);
                if (MsiQueryProductStateW(PackageInfo.ProductCode) == 5) return Repair();
                using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Setup.msi"))
                {
                    int result = SetupPackage.Run(resource,PackageInfo.Digest,path=>Install(path,false));
                    if (result == 3010) return Notice("安装成功。Windows 提示需要重启，请保存工作后自行重启。",result);
                    return result;
                }
            }
        }
        catch (InvalidDataException) { return Notice("安装包校验失败，请从更新站重新下载完整的 EXE 文件。",1620); }
        catch (SetupPackage.StagingSpaceException) { return Notice("临时目录可用空间不足，未能解压安装包。请检查临时目录和本地用户目录的剩余空间及写入权限。",112); }
        catch (Win32Exception e) { return Notice("无法启动 Windows Installer。系统错误 " + e.NativeErrorCode + "。",e.NativeErrorCode); }
        catch (Exception) { return Notice("无法准备安装文件。请检查临时目录及当前用户本地目录的可用空间和读写权限。",1603); }
    }
}
