using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LocalAceSetup;

internal static class SetupResultTests
{
    private static void Need(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }
    public static int Main()
    {
        try { return Check(); }
        catch (Exception e) { Console.Error.WriteLine("FAIL " + e.Message); return 1; }
    }
    private static void CheckLogBoundary()
    {
        string temp = Path.GetTempPath();
        string folder = Path.Combine(temp,"ACE-Setup-" + Guid.NewGuid().ToString("N"));
        string name = "MSI" + Guid.NewGuid().ToString("N") + ".log";
        string path = Path.Combine(folder,name);
        string other = Path.Combine(folder,"MSIabc.log");
        string msi = Path.Combine(temp,name);
        string nested = Path.Combine(folder,"ACE-Setup-" + Guid.NewGuid().ToString("N"));
        string nestedPath = Path.Combine(nested,name);
        const string sample = "错误 1723。";
        Directory.CreateDirectory(nested);
        try
        {
            File.WriteAllText(path,sample,Encoding.Unicode);
            File.WriteAllText(other,sample,Encoding.UTF8);
            File.WriteAllText(msi,sample,Encoding.UTF8);
            File.WriteAllText(nestedPath,sample,Encoding.UTF8);
            Need(SetupResult.ReadLog(msi) == sample,"MSI default log");
            Need(SetupResult.ReadLog(path,folder) == sample,"EXE private UTF-16 log");
            Need(SetupResult.ReadLog(path) == sample,"MSI reads EXE log immediately below TEMP");
            Need(SetupResult.ReadLog(other) == "","MSI requires a private file name in EXE log folder");
            Need(SetupResult.ReadLog(nestedPath) == "","MSI rejects other folders with matching names");
            Need(SetupResult.ReadLog(nestedPath,nested) == sample,"EXE explicitly provides trusted fallback folder");
            Need(SetupResult.ReadLog(nestedPath,folder) == "","EXE rejects descendants");
            Need(SetupResult.ReadLog(msi,temp) == "","EXE requires a private folder");
            Need(SetupResult.ReadLog(other,folder) == "","EXE requires a private log name");
            Need(SetupResult.ReadLog(path,nested) == "","EXE checks expected directory");
            Need(SetupResult.ReadLog(path,null) == "","EXE requires an expected directory");
            Need(SetupResult.ReadLog(Path.Combine(folder,".",name),folder) == "","no path aliases");
            Need(SetupResult.ReadLog(path + ":extra",folder) == "","no alternate streams");
            using (var stream = File.OpenWrite(path)) stream.SetLength(4*1024*1024 + 1);
            Need(SetupResult.ReadLog(path,folder) == "","overlarge log");
        }
        finally
        {
            File.Delete(path);
            File.Delete(other);
            File.Delete(msi);
            File.Delete(nestedPath);
            Directory.Delete(nested);
            Directory.Delete(folder);
        }
    }
    private static int Check()
    {
        const string failed = "\r\nCustomAction ChooseLocations returned actual error code 1603\r\nMainEngineThread is returning 1603";
        var report=SetupResult.FailureReport(1603,@"SFXCA: Failed to create temporary directory. Error code 5. D:\Users\Secret\Doc\sample.log"+failed);
        Need(report.Contains("1603") && report.Contains("临时目录") && report.Contains("5") &&
             !report.Contains("Secret") && !report.Contains("sample.log"),"Only structured install diagnostics can be copied");
        Need(SetupResult.FailureReport(1618,"Secret").Contains("另一项安装"),"Installer code fallback");
        foreach (string pair in new [] { "SPACE 空间", "TEMP 临时目录", "ACCESS 权限", "OLD 旧版" })
        {
            string[] parts = pair.Split(' ');
            string preflight = SetupResult.FailureReport(1603,@"ACE_LOCATION_FAILED " + parts[0] + @" D:\Private\Name" + failed);
            Need(preflight.Contains(parts[1]) && !preflight.Contains("Private"),"Redacted preflight " + parts[0]);
        }
        string tempFailure = SetupResult.Explain(@"SFXCA: Failed to create temporary directory. Error code 5. C:\Users\SecretUser\Temp\MSIF12.tmp" + failed);
        Need(tempFailure.Contains("临时目录") && tempFailure.Contains("5") && tempFailure.Contains("权限"),"SFXCA error 5 before 1603");
        Need(!tempFailure.Contains("SecretUser") && !tempFailure.Contains("MSIF12"),"temporary path privacy");
        string hr = SetupResult.Explain("SFXCA: Failed to create temp directory. Error code 0x80070005" + failed);
        Need(hr.Contains("临时目录") && hr.Contains("0x80070005") && hr.Contains("权限"),"DTF 5 create temp directory");
        string getTemp = SetupResult.Explain("SFXCA: Failed to get user temp directory. Error code 0x80070003" + failed);
        Need(getTemp.Contains("临时目录") && getTemp.Contains("0x80070003") && !getTemp.Contains("拒绝访问"),"DTF 5 get temp directory");
        string cabinet = SetupResult.Explain("SFXCA: Failed to extract to temporary directory. Cabinet error code 5." + failed);
        Need(cabinet.Contains("解压") && !cabinet.Contains("权限"),"cabinet error is not Win32");
        Need(SetupResult.Explain("DTF: Failed to create temp directory." + failed).Contains("临时目录"),"DTF with no system code");
        Need(SetupResult.Explain("无法创建临时目录。系统错误 5，拒绝访问。" + failed).Contains("权限"),"localized temp denied");
        Need(SetupResult.Explain("Error 1632." + failed).Contains("临时目录"),"Windows Installer TEMP unavailable");
        Need(SetupResult.Explain("The Temp folder is either full or inaccessible." + failed).Contains("临时目录"),"TEMP unavailable without code");
        Need(SetupResult.Explain("System error 5. Access is denied." + failed).Contains("权限"),"Win32 error 5");
        string denied = SetupResult.Explain("HRESULT 0x80070005" + failed);
        Need(denied.Contains("0x80070005") && denied.Contains("权限"),"access denied HRESULT");
        Need(SetupResult.Explain("系统错误代码：5。拒绝访问。" + failed).Contains("权限"),"Chinese Win32 error 5");
        Need(SetupResult.Explain("Error 1722." + failed).Contains("程序"),"MSI custom program failure");
        Need(SetupResult.Explain("Error 1723." + failed).Contains("DLL"),"MSI custom library failure");
        Need(SetupResult.Explain("错误代码是 2203。" + failed).Contains("数据库"),"MSI database failure");
        Need(SetupResult.Explain("Error 2203. Database: C:\\private. System error 5." + failed).Contains("数据库"),"database context");
        Need(SetupResult.Explain("Error 1303.\r\nError 1722." + failed).Contains("1303"),"specific error before custom action failure");
        Need(!SetupResult.Explain(@"MSI (s): Note: 1: 2203 2: C:\Temp\MSIF12.tmp" + failed).Contains("数据库"),"benign MSI note");
        Need(!SetupResult.Explain("Error 50000." + failed).Contains("权限"),"error code must be complete");
        Need(!SetupResult.Explain("Error 1603.").Contains("权限"),"generic failure must not guess");
        Need(SetupResult.Explain("Error 1303. Other information\r\nMainEngineThread is returning 1603").Contains("1303"), "root cause before 1603");
        Need(SetupResult.Explain("错误 1925。").Contains("权限"),"Chinese error");
        Need(SetupResult.Explain("错误代码是 1307。安装成功或错误状态: 1603。").Contains("空间"),"localized log");
        Need(SetupResult.Explain("产品 -- 请在 64 位 Windows 10 或 Windows 11 上安装。").Contains("64 位"),"preflight");
        Need(SetupResult.Explain("Error 1714.").Contains("旧版"),"old version");
        Need(SetupResult.Explain("MainEngineThread is returning 1618").Contains("另一"),"busy");
        Need(SetupResult.Explain("Error 1302.").Contains("1302"),"unknown specific code");
        Need(SetupResult.Explain("ACE_LOCATION_FAILED").Contains("目录"),"folder validation");
        Need(SetupResult.Explain("Error 112.").Contains("空间"),"disk space");
        Need(!SetupResult.Explain("user file 1618, 1925, address").Contains("权限"),"no free text matching");
        Need(!SetupResult.Explain("MainEngineThread is returning 0").Contains("成功"),"unrelated success");
        Need(!SetupResult.Explain("Error 1234. D:\\private").Contains("private"),"no log details");
        Need(SetupResult.ReadLog(typeof(SetupResultTests).Assembly.Location) == "", "not an installer log");
        CheckLogBoundary();
        byte[] data = { 3, 4, 5 };
        string digest;
        using (var hash = SHA256.Create()) digest = BitConverter.ToString(hash.ComputeHash(data)).Replace("-","");
        Need(SetupResult.Matches(new MemoryStream(data),digest), "known payload");
        data[0]++;
        Need(!SetupResult.Matches(new MemoryStream(data),digest), "unexpected payload");
        Console.WriteLine("PASS setup messages, privacy, error codes, log boundary and launch digest");
        return 0;
    }
}
