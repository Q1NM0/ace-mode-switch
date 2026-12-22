using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

internal static class SetupPackage
{
    // Read the shell link as a document. Never resolve, follow, or execute the target.
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int length,IntPtr findData,uint flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory();
        [PreserveSig] int GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments,int length);
    }

    private static bool MatchesLink(string filename,string expected,string arguments)
    {
        object shell=null;
        try
        {
            using (var file=File.Open(filename,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if (file.Length<76 || file.Length>1024*1024) return false;
                shell=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true));
                ((System.Runtime.InteropServices.ComTypes.IPersistFile)shell).Load(filename,0);
                var link=(IShellLinkW)shell;
                var path=new StringBuilder(1024);
                var args=new StringBuilder(1024);
                const uint rawPath=4;
                return link.GetPath(path,path.Capacity,IntPtr.Zero,rawPath)==0 &&
                    String.Equals(path.ToString(),expected,StringComparison.OrdinalIgnoreCase) &&
                    link.GetArguments(args,args.Capacity)==0 && args.ToString()==arguments;
            }
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (COMException) { return false; }
        finally { if (shell!=null) Marshal.FinalReleaseComObject(shell); }
    }

    private static bool MatchesBinary(string filename,string digest)
    {
        try
        {
            using (var input=File.Open(filename,FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var sha=SHA256.Create())
                return input.Length<=32*1024*1024 &&
                    String.Equals(BitConverter.ToString(sha.ComputeHash(input)).Replace("-",""),digest,StringComparison.Ordinal);
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static void CheckFile(string filename)
    {
        try
        {
            if ((File.GetAttributes(filename) & (FileAttributes.Directory | FileAttributes.ReparsePoint))!=0)
                throw new IOException("安装文件不是普通文件。");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    internal static string Inspect(string program,string mainDigest,string helperDigest,string menu,string restore,string desktop)
    {
        string main=Path.Combine(program,"AceModeSwitch.exe"), helper=Path.Combine(program,"ModeLogin.exe");
        foreach (var path in new [] { main,helper,menu,restore,desktop })
            if (path!=null) CheckFile(path);
        var issues=new System.Collections.Generic.List<string>();
        if (!MatchesBinary(main,mainDigest)) issues.Add("主程序");
        if (!MatchesBinary(helper,helperDigest)) issues.Add("登录助手");
        if (!MatchesLink(menu,main,"")) issues.Add("开始菜单快捷方式");
        if (!MatchesLink(restore,main,"--restore-display")) issues.Add("恢复显示设置快捷方式");
        if (desktop!=null && !MatchesLink(desktop,main,"")) issues.Add("桌面快捷方式");
        return String.Join("、",issues);
    }

    internal sealed class StagingSpaceException : IOException { }

    internal static string Command(string path, string log, bool repair=false)
    {
        // The MSI maintenance action reuses both registered folders and the desktop choice.
        // v = use the verified source package, a = replace files, s = refresh shortcuts and icons.
        string options=repair ? " /qb REINSTALL=ALL REINSTALLMODE=vas MSIRESTARTMANAGERCONTROL=Disable" : "";
        return "/i \"" + path + "\" /norestart /Liweamo! \"" + log + "\"" + options;
    }

    private static DirectorySecurity PrivateDirectory()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true,false);
        using (var identity = WindowsIdentity.GetCurrent())
        foreach (var sid in new [] { identity.User, new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null) })
        {
            security.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
        }
        return security;
    }

    internal static int Run(Stream payload, string digest, Func<string,int> start)
    {
        return Run(payload,digest,start,drive => drive.AvailableFreeSpace);
    }

    internal static int Run(Stream payload, string digest, Func<string,int> start, Func<DriveInfo,long> free)
    {
        if (payload == null || !payload.CanSeek || payload.Length < 1 || payload.Length > 32*1024*1024)
            throw new InvalidDataException();
        string temp = null;
        try { temp = Path.GetTempPath(); }
        catch (IOException) {}
        catch (ArgumentException) {}
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string userTemp = String.IsNullOrEmpty(local) ? null : Path.Combine(local,"Temp");
        bool lowSpace = false;
        // Only staging may retry. A hash mismatch or an error after launching
        // Windows Installer must never cause a second installation.
        foreach (string root in new [] { temp, userTemp, local })
        {
            if (String.IsNullOrEmpty(root)) continue;
            bool launched = false;
            try
            {
                if (root.Length > 155 || root.Length < 3 || root[1] != ':' || root[2] != '\\' ||
                    root.IndexOf(':',2) >= 0 || !Directory.Exists(root)) continue;
                // The staging directory and any retained diagnostic log need private ACLs.
                var drive = new DriveInfo(Path.GetPathRoot(root));
                if (drive.DriveType != DriveType.Fixed ||
                    !("NTFS".Equals(drive.DriveFormat,StringComparison.OrdinalIgnoreCase) ||
                      "ReFS".Equals(drive.DriveFormat,StringComparison.OrdinalIgnoreCase))) continue;
                bool linked = false;
                for (DirectoryInfo d = new DirectoryInfo(root); d != null; d = d.Parent)
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) { linked = true; break; }
                if (linked) continue;
                if (free(drive) < payload.Length)
                {
                    lowSpace = true;
                    continue;
                }
                payload.Position = 0;
                return Stage(root,payload,digest,delegate(string path) {
                    launched = true;
                    return start(path);
                });
            }
            catch (InvalidDataException) { throw; }
            catch (IOException) { if (launched) throw; }
            catch (UnauthorizedAccessException) { if (launched) throw; }
        }
        if (lowSpace) throw new StagingSpaceException();
        throw new IOException("No writable local setup folder.");
    }

    private static int Stage(string root, Stream payload, string digest, Func<string,int> start)
    {
        string dir = Path.Combine(root,"ACE-Setup-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir,"ACE-Mode-Switch.msi");
        Directory.CreateDirectory(dir,PrivateDirectory());
        bool created = false;
        try
        {
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) throw new IOException();
            using (var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                created = true;
                payload.CopyTo(file);
            }
            // Hold the verified file open for reading until Windows Installer has exited.
            using (var locked = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using (var sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(locked)).Replace("-","");
                if (!String.Equals(actual,digest,StringComparison.Ordinal)) throw new InvalidDataException();
                return start(path);
            }
        }
        finally
        {
            // Never delete an entire tree or let a transient lock mask the installation result.
            try
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0)
                {
                    if (created) File.Delete(path);
                    Directory.Delete(dir,false);
                }
            }
            catch (IOException) {}
            catch (UnauthorizedAccessException) {}
        }
    }
}
