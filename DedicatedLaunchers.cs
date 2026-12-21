using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;

namespace LocalAceSwitch
{
    internal static class DedicatedLaunchers
    {
        private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        // Look only for these dedicated desktop clients. Process names provide
        // hints, never authority. No game scan, login entry or running state is
        // added just because a launcher lives in a separate installation folder.
        internal static IEnumerable<string> RunningPaths()
        {
            var paths=new HashSet<string>(Same);
            foreach (var file in LauncherProfiles.Active.Clients)
            {
                Process[] matches;
                try { matches=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(file)); }
                catch (Exception) { continue; }
                foreach(var process in matches)
                using(process)
                {
                    try
                    {
                        string path=process.MainModule.FileName;
                        if (Same.Equals(file,Path.GetFileName(path))) paths.Add(path);
                    }
                    catch (Exception) { /* Unavailable or already closed. */ }
                }
            }
            return paths;
        }
        // A second, independently signed file binds a running tray process to its
        // vendor's layout, including when game data lives on a different drive.
        // Read metadata only. In particular an uninstaller is never invoked.
        internal static bool Companion(string path,LauncherProfiles.Entry profile)
        {
            if (!LauncherProfiles.Active.Contains(profile) || !Same.Equals(profile.File,Path.GetFileName(path))) return false;
            var side=Path.Combine(Path.GetDirectoryName(path),profile.Side);
            if (!Same.Equals(GameCatalog.Local(side,false),side)) return false;
            using (var stream=File.Open(side,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var info=FileVersionInfo.GetVersionInfo(side);
                return profile.MatchesSide(info.ProductName,info.OriginalFilename,ClientInfo.VerifiedPublisher(stream))
                    && LauncherProfiles.Active.Contains(profile);
            }
        }
        internal static bool Current(ExitTarget target)
        {
            var profile=target.Profile;
            return target.Special && !target.Game && !target.Shared && target.Tray && target.Adapter==null &&
                !target.OnlineOnly && LauncherProfiles.Active.Contains(profile) && profile.Name==target.Name &&
                Same.Equals(profile.File,Path.GetFileName(target.Path)) && Same.Equals(profile.Protocol,target.Protocol.ToString());
        }
        internal static bool Accepts(ExitTarget target,string label)
        {
            return Current(target) && target.Profile.Allows(label);
        }
    }
}
