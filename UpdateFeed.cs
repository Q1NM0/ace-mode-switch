using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalAceSwitch
{
    internal sealed class ReleaseInfo
    {
        internal readonly Version Version;
        internal readonly string FileName, Sha256, Notes;
        internal readonly long Size;
        // Transport hints, never part of the signed document or its format.
        internal readonly bool PreferMirror, BothVerified, SyncPending;
        internal readonly byte[] SignedManifest;

        internal ReleaseInfo(Version version, string fileName, long size, string digest, string notes)
        { Version = version; FileName = fileName; Size = size; Sha256 = digest; Notes = notes; }

        internal ReleaseInfo(ReleaseInfo verified,byte[] manifest,bool mirror,bool both,bool pending)
            : this(verified.Version,verified.FileName,verified.Size,verified.Sha256,verified.Notes)
        { SignedManifest=manifest; PreferMirror=mirror; BothVerified=both; SyncPending=pending; }

        internal bool IsNewer(Version current)
        {
            return Version > new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        }
    }

    internal static class UpdateFeed
    {
        internal const int ManifestLimit = 4096;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static void Require(bool condition)
        {
            if (!condition) throw new InvalidDataException("无法验证更新信息，已停止更新。");
        }

        internal static Uri ParseAddress(string raw)
        {
            Require(raw != null && raw.Length <= 1024 &&
                Regex.IsMatch(raw, @"\Ahttps://(?:[A-Za-z0-9-]+\.)+[A-Za-z]{2,63}(?::443)?/(?:[A-Za-z0-9._-]+/)*latest\.txt\z"));
            Require(!raw.Split('/').Any(p => p == "." || p == ".."));
            Uri address = new Uri(raw, UriKind.Absolute);
            Require(address.HostNameType == UriHostNameType.Dns && !address.IsLoopback &&
                    address.IsDefaultPort && address.UserInfo == "" && address.Query == "" && address.Fragment == "");
            return address;
        }

        private static byte[] Decode(string value)
        {
            byte[] bytes = Convert.FromBase64String(value);
            Require(bytes.Length != 0 && Convert.ToBase64String(bytes) == value);
            return bytes;
        }

        // Seven strictly LF-terminated lines. Authenticate the original bytes,
        // including the trailing LF of line six, before trusting any field.
        internal static ReleaseInfo Verify(byte[] manifest, string publicKeyXml)
        {
            return VerifyManifest(manifest,publicKeyXml,false);
        }
        internal static ReleaseInfo VerifySetup(byte[] manifest,string publicKeyXml)
        {
            return VerifyManifest(manifest,publicKeyXml,true);
        }
        private static ReleaseInfo VerifyManifest(byte[] manifest,string publicKeyXml,bool setup)
        {
            Require(manifest != null && manifest.Length > 0 && manifest.Length <= ManifestLimit);
            string[] fields = Utf8.GetString(manifest).Split('\n');
            Require(fields.Length == 8 && fields[7] == "" && !fields.Any(s => s.Contains('\r')));
            byte[] signature = Decode(fields[6]);
            int length = manifest.Length - fields[6].Length - 1;
            using (var rsa = new RSACryptoServiceProvider(new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
            using (var sha = SHA256.Create())
            {
                rsa.PersistKeyInCsp = false;
                rsa.FromXmlString(publicKeyXml);
                Require(rsa.KeySize >= 2048 && signature.Length == rsa.KeySize / 8 &&
                    rsa.VerifyHash(sha.ComputeHash(manifest,0,length),CryptoConfig.MapNameToOID("SHA256"),signature));
            }

            Version version;
            if (fields[0] != (setup ? "ACE-MODE-SHARE-X64-V1" : "ACE-MODE-X64-V1") || !Version.TryParse(fields[1],out version) ||
                version.Build < 0 || version.Revision != -1 || version.ToString(3) != fields[1] ||
                version.Major > 255 || version.Minor > 255 || version.Build > 65535)
                throw new InvalidDataException("更新版本或平台不匹配。");
            Require(fields[2] == "ACE-Mode-Switch-" + fields[1] + (setup ? "-x64.exe" : "-x64.msi"));
            long size;
            Require(long.TryParse(fields[3],NumberStyles.None,CultureInfo.InvariantCulture,out size) &&
                size >= 1 && size <= 32*1024*1024 && fields[3] == size.ToString(CultureInfo.InvariantCulture));
            Require(Regex.IsMatch(fields[4],@"\A[A-F0-9]{64}\z"));
            string notes = Utf8.GetString(Decode(fields[5]));
            Require(!String.IsNullOrWhiteSpace(notes) && notes.Length <= 400 && !notes.Any(Char.IsControl));
            return new ReleaseInfo(version,fields[2],size,fields[4],notes);
        }

        internal static void VerifyPackage(Stream stream, ReleaseInfo info)
        {
            stream.Position = 0;
            using (var sha = SHA256.Create())
                if (stream.Length != info.Size || BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","") != info.Sha256)
                    throw new InvalidDataException("安装包校验失败，已停止更新。");
        }
    }
}
