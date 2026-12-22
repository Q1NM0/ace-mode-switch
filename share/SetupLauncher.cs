using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using LocalAceSetup;

internal static class SetupLauncher
{
    [DllImport("msi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int MsiQueryProductStateW(string productCode);

    private static int Notice(string message,int code,string report=null)
    {
        if(code!=0 && code!=3010)
        {
            // Preflight messages are fixed locally and contain no file names.
            SetupResult.ShowFailure(message,report ?? ("ACE 模式切换 "+PackageInfo.Version+"　安装准备　代码 "+code+"\r\n"+message));
            return code;
        }
        MessageBox.Show(message, "ACE 模式切换 " + PackageInfo.Version + " · 安装",
            MessageBoxButtons.OK,code == 0 || code == 3010 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        return code;
    }

    private static int Install(string path)
    {
        string folder = Path.GetDirectoryName(path);
        string root = Path.GetDirectoryName(folder);
        string log = Path.Combine(folder,"MSI" + Guid.NewGuid().ToString("N") + ".log");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"msiexec.exe"),SetupPackage.Command(path,log)) {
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
        return Notice("安装未完成。Windows Installer 返回代码 " + code + "。\r\n\r\n" + reason +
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
                if (MsiQueryProductStateW(PackageInfo.ProductCode) == 5)
                    return Notice("这台电脑已经安装了 ACE 模式切换 " + PackageInfo.Version +
                        "。\r\n\r\n请从开始菜单搜索「ACE 模式切换」并打开，无需再次安装。",0);
                using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Setup.msi"))
                {
                    int result = SetupPackage.Run(resource,PackageInfo.Digest,Install);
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
