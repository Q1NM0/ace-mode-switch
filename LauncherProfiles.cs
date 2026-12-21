using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace LocalAceSwitch
{
    // P rules replace the whole dedicated list. They cannot define a new game,
    // publisher family, tray protocol, operation or command. Both local files
    // must also pass the normal Windows trust check under the exact same signer.
    internal sealed class LauncherProfiles
    {
        internal sealed class Entry
        {
            internal readonly string Name,Protocol,File,Original,Product,Signer,Side,SideOriginal,SideProduct;
            internal readonly string Identity;
            internal readonly int Revision;
            private readonly string[] labels;
            internal Entry(int revision,string name,string line,string[] fields)
            {
                Revision=revision;
                Name=name; Identity=line;
                Protocol=fields[1]; File=fields[2]; Original=fields[3]; Product=fields[4]; Signer=fields[5];
                Side=fields[6]; SideOriginal=fields[7]=="-" ? "" : fields[7]; SideProduct=fields[8];
                labels=fields[9].Split(',');
            }
            internal bool Allows(string label) { return labels.Contains(label,StringComparer.Ordinal); }
            internal bool MatchesSide(string product,string original,string publisher)
            {
                return SideProduct==product && Same.Equals(SideOriginal,original??"") && Signer==publisher;
            }
        }

        private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        private static readonly string[] Defaults={
            "wuthering-cn|winforms|launcher_main.exe|launcher_main.dll|鸣潮|广州库洛科技有限公司|launcher_main.dll|launcher_main.dll|鸣潮|退出,Exit",
            "wuthering-global|winforms|launcher_main.exe|launcher_main.dll|Wuthering Waves|KURO TECHNOLOGY (HONG KONG) CO., LIMITED|launcher_main.dll|launcher_main.dll|Wuthering Waves|退出,Exit",
            "calabiyau|qt|CalabiYau.exe|LauncherGUI.exe|LauncherGUI|深圳市创梦天地科技有限公司|uninst.exe|uninst.exe|CalabiYau uninstaller|退出",
            "strinova|qt|Strinova.exe|LauncherGUI.exe|LauncherGUI|Shenzhen iDreamsky Technology Co., Ltd.|uninst.exe|uninst.exe|Strinova uninstaller|退出,Quit",
            "nte-global|qt|NTEGlobalGame.exe|GameLauncher.exe|NTE Launcher|N2E Entertainment PTE. LTD.|NTEGlobalLauncher.exe|-|NTE Launcher|退出,Exit"
        };
        private static readonly string[] Titles={"鸣潮","Wuthering Waves","卡拉彼丘","Strinova","异环国际版 (NTE)"};
        private static readonly string[] Brands={
            "(?:鸣潮|MingChao|WuWa|Wuthering[ ._-]?Waves)",
            "(?:Wuthering[ ._-]?Waves|WuWa)",
            "(?:CalabiYau|卡拉彼丘)",
            "Strinova",
            "(?:NTEGlobal|NTE|NevernessToEverness)"
        };
        private const string Suffix=@"(?:[-_. ]?(?:CN|Global|x64|x86|Win64|Win32|v?[0-9]{1,4})){0,3}";
        private const string Role=@"(?:Launcher|Starter|启动器|登录器)";
        private static string Specific(int i)
        {
            return Brands[i]+@"(?:[ ._-]?"+Role+@")?(?:[ ._-]?(?:Main|GUI))?";
        }
        private static string Client(int i)
        {
            // Keep each observed exact client family, but a new label such as
            // WuWa.exe alone is not enough to distinguish a launcher from a game.
            string renamed=Brands[i]+@"[ ._-]?"+Role+@"(?:[ ._-]?(?:Main|GUI))?";
            if (i<=1) return @"(?:launcher[._-]main|"+renamed+")";
            if (i==4) return "(?:NTEGlobalGame|"+renamed+")";
            return "(?:"+(i==2 ? "CalabiYau" : "Strinova")+"|"+renamed+")";
        }
        // A withdrawn dedicated identity must not become a generic launcher
        // just because its updated filename happens to end in "Launcher.exe".
        private static readonly Regex[] ReservedNames=Enumerable.Range(0,Brands.Length).Select(i=>
            new Regex(@"\A"+Client(i)+Suffix+@"\.exe\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)).ToArray();
        internal static bool Reserved(string file)
        {
            return !String.IsNullOrEmpty(file) && ReservedNames.Any(r=>r.IsMatch(file));
        }

        internal static readonly LauncherProfiles BuiltIn=Read(0,Defaults);
        internal static readonly LauncherProfiles Disabled=new LauncherProfiles(0,new Entry[0]);
        private static LauncherProfiles active=BuiltIn;
        private readonly Entry[] items;
        internal readonly int Revision;
        internal int Count { get { return items.Length; } }
        internal static LauncherProfiles Active { get { return Volatile.Read(ref active); } }
        internal static void Publish(LauncherProfiles next)
        {
            if (next==null) throw new ArgumentNullException("next");
            Interlocked.Exchange(ref active,next);
        }
        private LauncherProfiles(int revision,Entry[] entries)
        {
            Revision=revision; items=entries;
        }
        internal IEnumerable<string> Clients { get { return items.Select(p=>p.File).Distinct(Same); } }
        internal Entry ForName(string name) { return items.SingleOrDefault(p=>p.Name==name); }
        internal Entry Match(string file,string product,string original,string publisher,string protocol)
        {
            return items.SingleOrDefault(p=>Same.Equals(p.File,file) && Same.Equals(p.Protocol,protocol) &&
                Same.Equals(p.Original,original) && p.Product==product && p.Signer==publisher);
        }
        internal bool Contains(Entry entry)
        {
            return entry!=null && entry.Revision==Revision && items.Any(p=>p.Identity==entry.Identity);
        }

        private static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("专用启动器规则格式不受支持，已保留现有规则。");
        }
        private static bool Fits(string text,string pattern)
        {
            return Regex.IsMatch(text,@"\A(?:"+pattern+@")\z",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
        }
        // Permit spelling and legal suffix changes within the same company.
        // This equivalence never replaces the exact Authenticode display-name match.
        private static string Company(string text)
        {
            return Regex.Replace(text.ToUpperInvariant(),@"[ .(),]","")
                .Replace("COMPANY","CO").Replace("LIMITED","LTD");
        }
        private static bool Publisher(string actual,string expected)
        {
            if (actual==expected) return true;
            return Fits(actual,@"[A-Za-z0-9][A-Za-z0-9 .(),]+") && Company(actual)==Company(expected);
        }
        private static void ValidateIdentity(int i,string[] fields)
        {
            string brand=Brands[i];
            string original=Client(i),product=Specific(i);
            if (i==2 || i==3) original=product="(?:LauncherGUI|"+product+")";
            if (i==4) original="(?:GameLauncher|"+product+")";
            Require(ReservedNames[i].IsMatch(fields[2]) &&
                Fits(fields[3],original+Suffix+(i<=1 ? @"\.(?:exe|dll)" : @"\.exe")) &&
                Fits(fields[4],product+Suffix) && !Same.Equals(fields[2],fields[6]));
            if (i<=1)
            {
                Require(Fits(fields[6],Client(i)+Suffix+@"\.dll") && Fits(fields[7],original+Suffix+@"\.dll") &&
                    Fits(fields[8],product+Suffix));
            }
            else if (i==2 || i==3)
            {
                const string uninst=@"(?:uninst|uninstall|uninstaller)";
                string file="(?:"+brand+@"[._ -]?)?"+uninst+Suffix+@"\.exe";
                Require(Fits(fields[6],file) && Fits(fields[7],file) &&
                    Fits(fields[8],brand+@"[ ._-]"+uninst+Suffix));
            }
            else
            {
                string file=brand+@"[ ._-]?"+Role+Suffix+@"\.exe";
                Require(Fits(fields[6],file) && (fields[7]=="-" || Fits(fields[7],file)) &&
                    Fits(fields[8],product+Suffix));
            }
        }
        private static bool ExitLabel(string title,string label)
        {
            return label=="退出" || label=="Exit" || label=="Quit" || label=="退出启动器" ||
                label=="退出程序" || label=="退出客户端" || label=="退出登录器" ||
                label=="Exit Launcher" || label=="Quit Launcher" ||
                label=="退出"+title+"启动器" || label=="退出 "+title+" 启动器" ||
                label=="Exit "+title+" Launcher" || label=="Quit "+title+" Launcher";
        }
        private static LauncherProfiles Read(int revision,string[] lines)
        {
            var result=new List<Entry>();
            var keys=new HashSet<string>(StringComparer.Ordinal);
            foreach(string line in lines)
            {
                Require(!String.IsNullOrEmpty(line) && line.Length<=768);
                string[] fields=line.Split('|');
                Require(fields.Length==10 && fields.All(x=>x.Length>0 && x.Length<=128 &&
                    x==x.Trim() && !x.Contains("..") && !x.Contains("  ")) && keys.Add(fields[0]));
                int i=Array.FindIndex(Defaults,row=>row.StartsWith(fields[0]+"|",StringComparison.Ordinal));
                Require(i>=0);
                string[] baseline=Defaults[i].Split('|');
                Require(fields[1]==baseline[1] && Publisher(fields[5],baseline[5]));
                ValidateIdentity(i,fields);
                string[] labels=fields[9].Split(',');
                Require(labels.Length<=4 && labels.Distinct(Same).Count()==labels.Length &&
                    labels.All(x=>ExitLabel(Titles[i],x)));
                Require(!result.Any(p=>Same.Equals(p.File,fields[2]) && Same.Equals(p.Signer,fields[5])));
                result.Add(new Entry(revision,Titles[i],line,fields));
            }
            return new LauncherProfiles(revision,result.ToArray());
        }
        internal static LauncherProfiles Parse(int revision,string[] entries)
        {
            Require(revision>0 && entries!=null && entries.Length>=1 && entries.Length<=Defaults.Length);
            if (entries.Length==1 && entries[0]=="none") return new LauncherProfiles(revision,new Entry[0]);
            if (entries.Length==1 && entries[0]=="builtin") entries=Defaults;
            return Read(revision,entries);
        }
    }
}
