using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalAceSwitch
{
    internal enum RuleChannel { Discovery, Launchers, Profiles }

    internal sealed class RuleDocument
    {
        internal const int Limit = 16384;
        internal const string Header = "ACE-MODE-DISCOVERY-V1";
        internal const string LauncherHeader = "ACE-MODE-LAUNCHERS-V1";
        internal const string ProfileHeader = "ACE-MODE-PROFILES-V1";
        internal readonly DiscoveryRules Rules;
        internal readonly LauncherRules Launchers;
        internal readonly LauncherProfiles Profiles;
        internal readonly byte[] Bytes;
        internal readonly string Digest;
        internal int Revision { get { return Profiles!=null ? Profiles.Revision : Launchers!=null ? Launchers.Revision : Rules.Revision; } }
        internal int Count { get { return Profiles!=null ? Profiles.Count : Launchers!=null ? Launchers.Count : Rules.Count; } }

        private RuleDocument(DiscoveryRules rules,LauncherRules launchers,LauncherProfiles profiles,byte[] raw)
        {
            Rules = rules;
            Launchers = launchers;
            Profiles = profiles;
            Bytes = raw;
            using (var sha = SHA256.Create()) Digest = BitConverter.ToString(sha.ComputeHash(raw)).Replace("-","");
        }
        private static void Require(bool ok)
        {
            if (!ok) throw new InvalidDataException("规则签名或格式无效，保留当前规则。");
        }
        private static bool ValidToken(string value)
        {
            return Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9 ._-]{2,63}\z",RegexOptions.CultureInvariant) &&
                !value.EndsWith(".",StringComparison.Ordinal) && value.TrimEnd() == value && !value.Contains("..") &&
                !Regex.IsMatch(value,@"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|\z)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }

        // Domain separation from the MSI manifest is part of the signed bytes.
        // Reject noncanonical encodings before interpreting any data as rules.
        internal static RuleDocument Verify(byte[] raw,string key)
        {
            return VerifyChannel(raw,key,RuleChannel.Discovery);
        }

        internal static RuleDocument VerifyLaunchers(byte[] raw,string key)
        {
            return VerifyChannel(raw,key,RuleChannel.Launchers);
        }

        internal static RuleDocument VerifyProfiles(byte[] raw,string key)
        {
            return VerifyChannel(raw,key,RuleChannel.Profiles);
        }

        internal static string LauncherText(byte[] raw)
        {
            Require(raw!=null && raw.Length>0 && raw.Length<=Limit);
            try
            {
                string text=new UTF8Encoding(false,true).GetString(raw);
                Require(text.IndexOf('\uFEFF')<0);
                return text;
            }
            catch (DecoderFallbackException) { throw new InvalidDataException("启动器规则须为有效的 UTF-8。"); }
        }

        internal static RuleDocument VerifyChannel(byte[] raw,string key,RuleChannel channel)
        {
            string header;
            switch(channel)
            {
                case RuleChannel.Discovery: header=Header; break;
                case RuleChannel.Launchers: header=LauncherHeader; break;
                case RuleChannel.Profiles: header=ProfileHeader; break;
                default: throw new ArgumentOutOfRangeException("channel");
            }
            bool utf8=channel!=RuleChannel.Discovery;
            Require(raw != null && raw.Length > 0 && raw.Length <= Limit);
            raw = (byte[])raw.Clone();
            Require(raw.All(b => b == 10 || (b >= 32 && b != 127 && (utf8 || b <= 126))));
            var lines = (utf8 ? LauncherText(raw) : Encoding.ASCII.GetString(raw)).Split('\n');
            Require(lines.Length >= 5 && lines.Length <= 100 && lines[lines.Length-1] == "" &&
                lines[0] == header);
            string encoded = lines[lines.Length-2];
            byte[] signature;
            try { signature = Convert.FromBase64String(encoded); }
            catch (FormatException) { throw new InvalidDataException("无法读取识别规则签名。"); }
            Require(encoded.Length > 0 && Convert.ToBase64String(signature)==encoded);
            using (var rsa = new RSACryptoServiceProvider(new CspParameters(24) { Flags=CspProviderFlags.CreateEphemeralKey }))
            using (var sha = SHA256.Create())
            {
                rsa.PersistKeyInCsp=false;
                rsa.FromXmlString(key);
                Require(rsa.KeySize>=2048 && signature.Length==rsa.KeySize/8 &&
                    rsa.VerifyHash(sha.ComputeHash(raw,0,raw.Length-encoded.Length-1),CryptoConfig.MapNameToOID("SHA256"),signature));
            }
            int rev;
            Require(Int32.TryParse(lines[1],NumberStyles.None,CultureInfo.InvariantCulture,out rev) && rev>0 &&
                rev.ToString(CultureInfo.InvariantCulture)==lines[1]);
            if (channel==RuleChannel.Profiles)
                return new RuleDocument(null,null,LauncherProfiles.Parse(rev,lines.Skip(2).Take(lines.Length-4).ToArray()),raw);
            if (channel==RuleChannel.Launchers)
                return new RuleDocument(null,LauncherRules.Parse(rev,lines.Skip(2).Take(lines.Length-4).ToArray()),null,raw);
            var names=new List<string>();
            var prefixes=new List<string>();
            var folders=new List<string>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=2;i<lines.Length-2;i++)
            {
                var pair = lines[i].Split('|');
                Require(pair.Length==2 && seen.Add(lines[i]));
                string value = pair[1];
                switch(pair[0])
                {
                    case "name":
                        Require(ValidToken(value)); names.Add(value); break;
                    case "prefix":
                        Require(value.Length>=4 && ValidToken(value)); prefixes.Add(value); break;
                    case "folder":
                        var parts=value.Split('\\');
                        Require(parts.Length<=3 && parts.All(ValidToken)); folders.Add(value); break;
                    default:
                        throw new InvalidDataException("当前软件不支持这类识别规则，请检查软件更新。");
                }
            }
            return new RuleDocument(new DiscoveryRules(rev,names.ToArray(),prefixes.ToArray(),folders.ToArray()),null,null,raw);
        }
        internal static byte[] ReadSmall(string path)
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory|FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException("请选择普通的规则文件。");
            using (var input = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                if (input.Length < 1 || input.Length > Limit) throw new InvalidDataException("规则文件大小异常。");
                byte[] raw = new byte[(int)input.Length];
                int position=0;
                while(position<raw.Length)
                {
                    int count=input.Read(raw,position,raw.Length-position);
                    if (count<=0) throw new EndOfStreamException();
                    position+=count;
                }
                if (input.ReadByte()!=-1) throw new InvalidDataException("规则文件已发生变化。");
                return raw;
            }
        }
    }
}
