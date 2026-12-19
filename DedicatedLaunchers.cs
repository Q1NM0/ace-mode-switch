using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;

namespace LocalAceSwitch
{
    internal static class DedicatedLaunchers
    {
        // These applications ship a tray executable whose OriginalFilename differs
        // from its installed name. No exception applies to a generic or online rule.
        private sealed class Profile
        {
            internal readonly string Name,File,Original,Product,Signer;
            internal readonly TrayProtocol Kind;
            internal readonly string[] Labels;
            internal Profile(string name,string file,string original,string product,string signer,
                TrayProtocol kind,params string[] labels)
            {
                Name=name; File=file; Original=original; Product=product;
                Signer=signer; Kind=kind; Labels=labels;
            }
        }
        private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        private static readonly Profile[] Known = {
            new Profile("鸣潮","launcher_main.exe","launcher_main.dll","鸣潮",
                "广州库洛科技有限公司",TrayProtocol.WinForms,"退出","Exit"),
            new Profile("Wuthering Waves","launcher_main.exe","launcher_main.dll","Wuthering Waves",
                "KURO TECHNOLOGY (HONG KONG) CO., LIMITED",TrayProtocol.WinForms,"退出","Exit"),
            new Profile("卡拉彼丘","CalabiYau.exe","LauncherGUI.exe","LauncherGUI",
                "深圳市创梦天地科技有限公司",TrayProtocol.Qt,"退出"),
            new Profile("Strinova","Strinova.exe","LauncherGUI.exe","LauncherGUI",
                "Shenzhen iDreamsky Technology Co., Ltd.",TrayProtocol.Qt,"退出","Quit"),
            new Profile("异环国际版 (NTE)","NTEGlobalGame.exe","GameLauncher.exe","NTE Launcher",
                "N2E Entertainment PTE. LTD.",TrayProtocol.Qt,"退出","Exit")
        };
        internal static readonly string[] Clients=Known.Select(p=>p.File).Distinct(Same).ToArray();
        internal static bool IsClient(string file)
        {
            return Clients.Contains(file,StringComparer.OrdinalIgnoreCase);
        }
        // Look only for these dedicated desktop clients. Process names provide
        // hints, never authority. No game scan, login entry or running state is
        // added just because a launcher lives in a separate installation folder.
        internal static IEnumerable<string> RunningPaths()
        {
            var paths=new HashSet<string>(Same);
            foreach (var file in Clients)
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
        internal static bool Companion(string path,string name)
        {
            var profile=Known.SingleOrDefault(p=>p.Name==name && Same.Equals(p.File,Path.GetFileName(path)));
            if (profile==null) return false;
            string file,product=profile.Product,original;
            if (profile.Kind==TrayProtocol.WinForms)
                file=original="launcher_main.dll";
            else if (profile.File=="NTEGlobalGame.exe")
            {
                file="NTEGlobalLauncher.exe"; original="";
            }
            else
            {
                file=original="uninst.exe";
                product=Path.GetFileNameWithoutExtension(profile.File)+" uninstaller";
            }
            var side=Path.Combine(Path.GetDirectoryName(path),file);
            if (!Same.Equals(GameCatalog.Local(side,false),side)) return false;
            using (var stream=File.Open(side,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                var info=FileVersionInfo.GetVersionInfo(side);
                return info.ProductName==product && Same.Equals(info.OriginalFilename??"",original) &&
                    ClientInfo.VerifiedPublisher(stream)==profile.Signer;
            }
        }
        internal static string Identify(string path,string product,string original,string publisher,TrayProtocol kind)
        {
            string file=Path.GetFileName(path);
            var profile=Known.SingleOrDefault(p=>Same.Equals(file,p.File) && p.Kind==kind &&
                product==p.Product && Same.Equals(original,p.Original) && publisher==p.Signer);
            return profile==null ? null : profile.Name;
        }
        internal static bool Accepts(ExitTarget target,string label)
        {
            return target.Special && !target.Game && !target.Shared && target.Tray &&
                target.Adapter==null && !target.OnlineOnly && Known.Any(p=>p.Name==target.Name &&
                Same.Equals(p.File,Path.GetFileName(target.Path)) && p.Kind==target.Protocol &&
                p.Labels.Contains(label,StringComparer.Ordinal));
        }
    }
}
