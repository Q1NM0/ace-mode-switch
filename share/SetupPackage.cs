using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

internal static class SetupPackage
{
    internal sealed class StagingSpaceException : IOException { }

    internal static string Command(string path, string log)
    {
        return "/i \"" + path + "\" /norestart /Liweamo! \"" + log + "\"";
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
