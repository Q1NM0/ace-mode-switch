using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LocalAceSwitch
{
    // This executable has no dependency on the network, application settings,
    // production signing key, or installed program. Each run owns a fresh folder.
    internal static class RuleTests
    {
        private const string Header = "ACE-MODE-DISCOVERY-V1\n";
        private const string Rows = "name|Example Service\nprefix|Example-\nfolder|Vendor\\Product\\Guard Tools\n";
        private const string LauncherHeader = "ACE-MODE-LAUNCHERS-V1\n";
        private const string ProfileHeader = "ACE-MODE-PROFILES-V1\n";
        private const string Profile = "wuthering-cn|winforms|launcher_main.exe|launcher_main.dll|鸣潮|广州库洛科技有限公司|launcher_main.dll|launcher_main.dll|鸣潮|退出,Exit\n";
        private const string Client = "client|示例游戏|ExampleLauncher.exe|Example Launcher|Example Publisher|electron|退出启动器\n";

        private static void Check(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        private static void Reject<T>(Action action,string reason) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Accepted " + reason);
        }
        private static RSACryptoServiceProvider Signer(int bits)
        {
            return new RSACryptoServiceProvider(bits,
                new CspParameters(24) { Flags=CspProviderFlags.CreateEphemeralKey }) { PersistKeyInCsp=false };
        }
        private static byte[] Sign(RSACryptoServiceProvider rsa,string content)
        {
            var body = Encoding.UTF8.GetBytes(content);
            using (var sha = SHA256.Create())
            {
                var signature = rsa.SignHash(sha.ComputeHash(body),CryptoConfig.MapNameToOID("SHA256"));
                return body.Concat(Encoding.ASCII.GetBytes(Convert.ToBase64String(signature)+"\n")).ToArray();
            }
        }

        // Generate a fully valid, signed document exactly at the byte boundary,
        // so oversized-input tests do not accidentally pass on a syntax error.
        private static byte[] Sized(RSACryptoServiceProvider rsa,int size)
        {
            var content = new StringBuilder(Header+"1\n");
            int signedBytes = size-Convert.ToBase64String(new byte[rsa.KeySize/8]).Length-1;
            for (int n=95;n>0;n--)
            {
                int width = (signedBytes-content.Length)/n;
                string row = "folder|"+("Path"+n.ToString(CultureInfo.InvariantCulture)).PadRight(56,'a') +
                    "\\" + new string('b',52) + "\\";
                int tail = width-row.Length-1;
                Check(tail >= 3 && tail <= 64,"Incorrect boundary fixture");
                content.Append(row).Append('c',tail).Append('\n');
            }
            var raw = Sign(rsa,content.ToString());
            Check(raw.Length==size,"Incorrect signed fixture length");
            return raw;
        }

        private static void Format(RSACryptoServiceProvider rsa,string key,string folder)
        {
            var body = Header+"1\n"+Rows;
            var valid = Sign(rsa,body);
            var parsed = RuleDocument.Verify(valid,key);
            Check(parsed.Revision==1 && parsed.Rules.Count==3 &&
                parsed.Rules.Names.Single()=="Example Service" && parsed.Rules.Prefixes.Single()=="Example-" &&
                parsed.Rules.Folders.Single()==@"Vendor\Product\Guard Tools","Typed fields lost");
            using (var sha=SHA256.Create())
                Check(parsed.Digest==BitConverter.ToString(sha.ComputeHash(valid)).Replace("-",""),"Digest does not cover the signed file");
            valid[0]^=1;
            Check(parsed.Bytes[0]=='A',"Caller changed verified bytes");
            var original = parsed.Bytes;
            Action<byte[]> invalid = bytes => Reject<InvalidDataException>(()=>RuleDocument.Verify(bytes,key),"invalid rule envelope");
            invalid(null);
            invalid(new byte[0]);
            invalid(original.Take(original.Length-1).ToArray());
            invalid(original.Concat(new byte[]{10}).ToArray());
            invalid(new byte[]{239,187,191}.Concat(original).ToArray());
            invalid(Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(original).Replace("\n","\r\n")));
            invalid(Encoding.ASCII.GetBytes(body+"not*base64\n"));
            foreach (int i in new[]{0,Header.Length,body.IndexOf("Example",StringComparison.Ordinal),
                body.IndexOf("Vendor",StringComparison.Ordinal),body.Length})
            {
                var changed=(byte[])original.Clone();
                changed[i]=(byte)(changed[i]=='A' ? 'B' : 'A');
                invalid(changed);
            }
            using (var stranger=Signer(2048)) invalid(Sign(stranger,body));
            using (var weak=Signer(1024))
                Reject<InvalidDataException>(()=>RuleDocument.Verify(Sign(weak,body),weak.ToXmlString(false)),"weak key");
            invalid(Sign(rsa,"ACE-MODE-X64-V1\n1\n"+Rows));
            invalid(Sign(rsa,"ACE-MODE-DISCOVERY-V2\n1\n"+Rows));
            invalid(Sign(rsa,Header+"1\n"));
            invalid(Sign(rsa,Header+"1\n"+Rows+"\n"));
            invalid(Sign(rsa,Header+"1\nname|Example\r\n"));
            invalid(Sign(rsa,Header+"1\nname|Example\u00a0Service\n"));
            foreach (var version in new[]{"","0","-1","01","+1"," 1","1 ","1.0","2147483648","1\t"})
                invalid(Sign(rsa,Header+version+"\n"+Rows));
            foreach (var row in new[]{"name|Example Service","name|EXAMPLE SERVICE","prefix|example-",
                @"folder|vendor\product\GUARD TOOLS","Name|Other","command|Start","url|https://example.invalid",
                "regex|.*","name","name|bad|extra","name|","name|ab","prefix|abc","prefix|*","prefix|Test.*",
                "name| Test","name|Test ","name|Test.","name|Bad\u0000Name","name|"+new string('x',65),
                @"folder|..\Outside",@"folder|Folder\..\Other",@"folder|Folder\.\Other",@"folder|\Root",
                @"folder|C:\Root",@"folder|\\server\share",@"folder|Vendor\\Product",@"folder|Vendor\",
                @"folder|Vendor/Product",@"folder|Vendor\Product\Tools\Extra",@"folder|%APPDATA%\Vendor",
                @"folder|Vendor\demo.txt:stream",@"folder|CON",@"folder|NUL.txt",@"folder|Vendor\Lpt1"})
                invalid(Sign(rsa,body+row+"\n"));
            var many = Header+"42\n"+String.Concat(Enumerable.Range(1,96).Select(i=>"name|Item"+i.ToString(CultureInfo.InvariantCulture)+"\n"));
            Check(RuleDocument.Verify(Sign(rsa,many),key).Rules.Count==96,"Allowed rule count");
            invalid(Sign(rsa,many+"name|Extra\n"));
            var exact=Sized(rsa,RuleDocument.Limit);
            Check(RuleDocument.Verify(exact,key).Rules.Count==95,"Rejected maximum size");
            var larger=Sized(rsa,RuleDocument.Limit+1);
            invalid(larger);
            var local=Path.Combine(folder,"offline.txt");
            File.WriteAllBytes(local,exact);
            Check(RuleDocument.ReadSmall(local).SequenceEqual(exact),"Bounded local import");
            File.WriteAllBytes(local,larger);
            Reject<InvalidDataException>(()=>RuleDocument.ReadSmall(local),"oversized import");
            File.WriteAllBytes(local,new byte[0]);
            Reject<InvalidDataException>(()=>RuleDocument.ReadSmall(local),"empty import");
            Reject<InvalidDataException>(()=>RuleDocument.ReadSmall(folder),"directory import");
            Console.WriteLine("PASS signed format, key separation, malformed fields, duplicate and path checks, size limits");
        }

        private static void Cache(RSACryptoServiceProvider rsa,string key,string folder)
        {
            var none=CancellationToken.None;
            var first=Sign(rsa,Header+"1\n"+Rows);
            var second=Sign(rsa,Header+"2\nname|Second\n");
            var changed=Sign(rsa,Header+"2\nname|Different\n");
            var third=Sign(rsa,Header+"3\nname|Third\n");
            var broken=(byte[])third.Clone();
            broken[Header.Length]=(byte)'9';
            var cache=new RuleCache(folder,key);
            Check(cache.Highest==0 && cache.Current==null,"No initial built-in fallback");
            var unsigned=Path.Combine(folder,"ace-rules-other.txt");
            File.WriteAllText(unsigned,"unrelated");
            var unrelated=Path.Combine(folder,"account-example.bin");
            File.WriteAllText(unrelated,"preserve");
            var one=Path.Combine(folder,"ace-rules-0000000001.txt");
            var two=Path.Combine(folder,"ace-rules-0000000002.txt");
            var three=Path.Combine(folder,"ace-rules-0000000003.txt");
            using (var stop=new CancellationTokenSource())
            {
                stop.Cancel();
                Reject<OperationCanceledException>(()=>cache.Save(first,stop.Token),"cancelled first write");
                Check(!File.Exists(one) && cache.Current==null,"Cancelled write left data");
                Check(cache.Save(first,none).Revision==1 && File.ReadAllBytes(one).SequenceEqual(first),"First save");
                var otherInstance=new RuleCache(folder,key);
                Check(cache.Save(second,none).Revision==2 && cache.Highest==2,"Second save");
                Reject<OperationCanceledException>(()=>cache.Save(third,stop.Token),"cancelled later update");
                Check(!File.Exists(three) && cache.Current.Revision==2,"Cancelled update changed active file");
                Reject<InvalidDataException>(()=>otherInstance.Save(first,none),"stale process replay");
                Reject<InvalidDataException>(()=>otherInstance.Save(changed,none),"stale process revision conflict");
            }
            var saved=File.GetLastWriteTimeUtc(two);
            Check(cache.Save(second,none).Revision==2 && File.GetLastWriteTimeUtc(two)==saved,"Identical replay was not idempotent");
            Reject<InvalidDataException>(()=>cache.Save(first,none),"downgrade");
            Reject<InvalidDataException>(()=>cache.Save(changed,none),"conflicting signed document for same revision");
            Reject<InvalidDataException>(()=>cache.Save(broken,none),"unsigned update");
            Check(File.ReadAllBytes(two).SequenceEqual(second) && cache.Current.Revision==2 && !File.Exists(three),
                "Rejected write damaged valid cache");
            cache=new RuleCache(folder,key);
            Check(cache.Highest==2 && cache.Current.Bytes.SequenceEqual(second),"Restart did not recover latest verified copy");
            cache.Save(third,none);
            Check(!File.Exists(one) && File.Exists(two) && File.Exists(three),"Cache retention");
            File.WriteAllBytes(three,new byte[]{1,2,3});
            cache=new RuleCache(folder,key);
            Check(cache.Highest==3 && cache.Current.Revision==2,"Corrupt file did not preserve revision floor and fallback");
            var migrated=Path.Combine(folder,"migrated");
            Directory.CreateDirectory(migrated);
            try
            {
                var copy=new RuleCache(migrated,key);
                copy.CopyPrior(cache);
                copy=new RuleCache(migrated,key);
                Check(copy.Highest==3 && copy.Current.Revision==2,"Migration must preserve last good and floor");
                Reject<InvalidDataException>(()=>copy.Save(second,none),"downgrade after migration");
                Check(copy.Save(third,none).Revision==3,"Migrated floor must accept repair");
            }
            finally
            {
                ValidateFolder(migrated);
                foreach (string path in Directory.GetFiles(migrated))
                {
                    Check(Path.GetDirectoryName(Path.GetFullPath(path))==migrated &&
                        (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,"Invalid migration cleanup path");
                    File.Delete(path);
                }
                Directory.Delete(migrated,false);
            }
            Reject<InvalidDataException>(()=>cache.Save(second,none),"replay after latest cache file was damaged");
            File.WriteAllBytes(three,first);
            cache=new RuleCache(folder,key);
            Check(cache.Highest==3 && cache.Current.Revision==2,"Authenticated data under incorrect filename");
            File.WriteAllBytes(two,broken);
            cache=new RuleCache(folder,key);
            Check(cache.Highest==3 && cache.Current==null,"Invalid cache must fall back to built-in hints");
            Reject<InvalidDataException>(()=>cache.Save(first,none),"older release after both copies failed");
            Check(cache.Save(third,none).Revision==3 && File.ReadAllBytes(three).SequenceEqual(third),
                "Could not repair corrupted cache with signed original");
            Check(new RuleCache(folder,key).Current.Revision==3,"Restored cache lost on restart");
            Check(File.ReadAllText(unsigned)=="unrelated" && File.ReadAllText(unrelated)=="preserve" &&
                !Directory.EnumerateFiles(folder,".rules-*.tmp").Any(),"Unexpected file change or temporary file left behind");
            Reject<IOException>(()=>new RuleCache(Path.Combine(folder,"..","escape"),key),"noncanonical cache root");
            Console.WriteLine("PASS cancellation, replay, rollback, restart, retention, corrupted copies and recovery");
        }

        private static void LauncherChannel(RSACryptoServiceProvider rsa,string key,string folder)
        {
            string body=LauncherHeader+"1\n"+Client;
            var first=Sign(rsa,body);
            var second=Sign(rsa,LauncherHeader+"2\nbuiltin\n");
            var changed=Sign(rsa,LauncherHeader+"2\n"+Client);
            var third=Sign(rsa,LauncherHeader+"3\n"+Client.Replace("electron","qt"));
            var original=RuleDocument.VerifyLaunchers(first,key);
            Check(original.Rules==null && original.Revision==1 && original.Launchers.Count==1 &&
                original.Launchers.Candidate("示例游戏","ExampleLauncher.exe"),"UTF-8 launcher data lost");
            Check(RuleDocument.VerifyLaunchers(second,key).Launchers.Count==0,"Cannot withdraw a launcher rule");
            var discovery=Sign(rsa,Header+"4\n"+Rows);
            Reject<InvalidDataException>(()=>RuleDocument.Verify(first,key),"launcher list as discovery");
            Action<byte[]> bad=bytes=>Reject<InvalidDataException>(()=>RuleDocument.VerifyLaunchers(bytes,key),"invalid launcher document");
            bad(discovery);
            bad(new byte[0]);
            bad(first.Skip(1).ToArray());
            bad(first.Take(first.Length-1).ToArray());
            bad(first.Concat(new byte[]{10}).ToArray());
            bad(Sign(rsa,"\uFEFF"+body));
            bad(Sign(rsa,body.Replace("\n","\r\n")));
            bad(Sign(rsa,body.Replace("1\n","01\n")));
            bad(Sign(rsa,body.Replace("退出启动器","退出登录")));
            bad(Sign(rsa,body.Replace("ExampleLauncher.exe",@"..\ExampleLauncher.exe")));
            bad(Sign(rsa,body+"builtin\n"));
            bad(Sign(rsa,body+Client));
            bad(Sign(rsa,body+"command|example.exe\n"));
            bad(Sign(rsa,LauncherHeader+"1\n"));
            using (var stranger=Signer(2048)) bad(Sign(stranger,body));
            var mutated=(byte[])first.Clone();
            mutated[LauncherHeader.Length]=(byte)'2';
            bad(mutated);
            Reject<InvalidDataException>(()=>RuleDocument.LauncherText(new byte[]{0xc0,0x80}),"malformed UTF-8");
            Reject<InvalidDataException>(()=>RuleDocument.LauncherText(new byte[RuleDocument.Limit+1]),"oversized source");

            var token=CancellationToken.None;
            var hints=new RuleCache(folder,key);
            var adapters=new RuleCache(folder,key,RuleChannel.Launchers);
            Check(hints.Highest==3 && adapters.Highest==0,"Channels share a floor");
            Reject<InvalidDataException>(()=>adapters.CopyPrior(hints),"migration across channels");
            Reject<InvalidDataException>(()=>hints.Save(first,token),"launcher cache injection in discovery");
            Reject<InvalidDataException>(()=>adapters.Save(discovery,token),"discovery cache injection in launchers");
            var path1=Path.Combine(folder,"ace-launchers-0000000001.txt");
            var path2=Path.Combine(folder,"ace-launchers-0000000002.txt");
            adapters.Save(first,token);
            Check(new RuleCache(folder,key,RuleChannel.Launchers).Current.Digest==original.Digest,"Restart lost adaptation");
            using (var stop=new CancellationTokenSource())
            {
                stop.Cancel();
                Reject<OperationCanceledException>(()=>adapters.Save(second,stop.Token),"cancelled launcher update");
                Check(!File.Exists(path2),"Cancelled launcher created a file");
            }
            adapters.Save(second,token);
            Check(adapters.Current.Launchers.Count==0,"Replacement retained withdrawn rules");
            Reject<InvalidDataException>(()=>adapters.Save(changed,token),"signed launcher revision conflict");
            File.WriteAllBytes(path2,changed);
            adapters=new RuleCache(folder,key,RuleChannel.Launchers);
            Check(adapters.Highest==2 && adapters.Current==null,"Conflicting signed copy selected on restart");
            File.WriteAllBytes(path2,new byte[]{1,2});
            adapters=new RuleCache(folder,key,RuleChannel.Launchers);
            Check(File.Exists(path1) && adapters.Highest==2 && adapters.Current==null,
                "Corruption restored revoked capabilities");
            Reject<InvalidDataException>(()=>adapters.Save(changed,token),"conflicting repair");
            Reject<InvalidDataException>(()=>adapters.Save(first,token),"older launcher revision");
            var moved=Path.Combine(folder,"launcher-move");
            Directory.CreateDirectory(moved);
            try
            {
                var copy=new RuleCache(moved,key,RuleChannel.Launchers);
                copy.CopyPrior(adapters);
                copy=new RuleCache(moved,key,RuleChannel.Launchers);
                Check(copy.Highest==2 && copy.Current==null,"Damaged cache migration lost floor");
                Reject<InvalidDataException>(()=>copy.Save(changed,token),"conflicting migrated repair");
                Check(copy.Save(second,token).Launchers.Count==0,"Signed same-version repair failed");
                var restored=new RuleCache(moved,key,RuleChannel.Launchers);
                Check(restored.Current.Revision==2 && restored.Current.Launchers.Count==0,"Migrated cache restart");
            }
            finally
            {
                ValidateFolder(moved);
                foreach (string file in Directory.GetFiles(moved))
                {
                    Check(Path.GetDirectoryName(Path.GetFullPath(file))==moved &&
                        (File.GetAttributes(file)&FileAttributes.ReparsePoint)==0,"Unsafe migration test path");
                    File.Delete(file);
                }
                Directory.Delete(moved,false);
            }
            adapters.Save(second,token);
            adapters.Save(third,token);
            Check(adapters.Current.Revision==3 && !File.Exists(path1) && File.Exists(path2),"Launcher retention");
            File.Delete(Path.Combine(folder,"ace-launchers-0000000003.txt"));
            adapters=new RuleCache(folder,key,RuleChannel.Launchers);
            Check(adapters.Highest==3 && adapters.Current==null,"Missing launcher file silently downgraded");
            Check(adapters.Save(third,token).Revision==3,"Cannot restore a missing file");
            Check(new RuleCache(folder,key).Current.Digest==hints.Current.Digest,"Discovery file changed");
            Console.WriteLine("PASS launcher UTF-8, signature separation, withdrawal, migration, conflict, corruption and repair");
        }

        private static void ProfileChannel(RSACryptoServiceProvider rsa,string key,string folder)
        {
            const string body=ProfileHeader+"1\n"+Profile;
            var token=CancellationToken.None;
            var first=Sign(rsa,body);
            var second=Sign(rsa,ProfileHeader+"2\nnone\n");
            var conflict=Sign(rsa,ProfileHeader+"2\nbuiltin\n");
            var third=Sign(rsa,ProfileHeader+"3\n"+Profile.Replace("退出,Exit","退出,Quit"));
            var verified=RuleDocument.VerifyProfiles(first,key);
            Check(verified.Revision==1 && verified.Count==1 && verified.Rules==null &&
                verified.Launchers==null && verified.Profiles!=null,"Profile channel lost typed data");
            Check(RuleDocument.VerifyProfiles(second,key).Profiles.Count==0 &&
                RuleDocument.VerifyProfiles(conflict,key).Profiles.Count==5,"Profile reset and withdrawal");
            Action<byte[]> bad=bytes=>Reject<InvalidDataException>(
                ()=>RuleDocument.VerifyProfiles(bytes,key),"invalid signed profile");
            bad(Sign(rsa,Header+"1\n"+Rows));
            bad(Sign(rsa,LauncherHeader+"1\nbuiltin\n"));
            bad(Sign(rsa,body.Replace("退出,Exit","退出登录")));
            bad(Sign(rsa,body.Replace("launcher_main.exe",@"..\launcher_main.exe")));
            bad(Sign(rsa,body.Replace("launcher_main.dll","other.dll")));
            bad(Sign(rsa,body.Replace("广州库洛科技有限公司","其他发布者")));
            bad(Sign(rsa,body.Replace("winforms","native")));
            bad(Sign(rsa,body+Profile));
            bad(Sign(rsa,body.Replace("1\n"+Profile,"01\n"+Profile)));
            bad(Sign(rsa,body.Replace("\n","\r\n")));
            bad(Sign(rsa,"\uFEFF"+body));
            bad(first.Take(first.Length-1).ToArray());
            bad(new byte[RuleDocument.Limit+1]);
            using (var stranger=Signer(2048)) bad(Sign(stranger,body));
            var changed=(byte[])first.Clone();
            changed[ProfileHeader.Length]=(byte)'2';
            bad(changed);

            var hints=new RuleCache(folder,key);
            var launchers=new RuleCache(folder,key,RuleChannel.Launchers);
            var profiles=new RuleCache(folder,key,RuleChannel.Profiles);
            Check(profiles.Highest==0 && profiles.Current==null && hints.Highest==3 &&
                launchers.Highest==3,"Profile version floor is not independent");
            Reject<InvalidDataException>(()=>profiles.CopyPrior(launchers),"launcher to profile migration");
            Reject<InvalidDataException>(()=>launchers.Save(conflict,token),"profiles as launcher rules");
            Reject<InvalidDataException>(()=>hints.Save(first,token),"profiles as discovery hints");
            var one=Path.Combine(folder,"ace-profiles-0000000001.txt");
            var two=Path.Combine(folder,"ace-profiles-0000000002.txt");
            var three=Path.Combine(folder,"ace-profiles-0000000003.txt");
            profiles.Save(first,token);
            Check(new RuleCache(folder,key,RuleChannel.Profiles).Current.Digest==verified.Digest,"Profile restart");
            using (var cancel=new CancellationTokenSource())
            {
                cancel.Cancel();
                Reject<OperationCanceledException>(()=>profiles.Save(second,cancel.Token),"cancelled profile update");
                Check(!File.Exists(two),"Cancelled profile reached disk");
            }
            profiles.Save(second,token);
            Reject<InvalidDataException>(()=>profiles.Save(conflict,token),"profile revision conflict");
            File.WriteAllBytes(two,conflict);
            profiles=new RuleCache(folder,key,RuleChannel.Profiles);
            Check(profiles.Highest==2 && profiles.Current==null,"Replaced signed profile accepted");
            File.WriteAllBytes(two,new byte[]{1});
            profiles=new RuleCache(folder,key,RuleChannel.Profiles);
            Check(profiles.Highest==2 && profiles.Current==null,"Corrupt profile reactivated withdrawn identity");
            Reject<InvalidDataException>(()=>profiles.Save(first,token),"profile replay");
            var moved=Path.Combine(folder,"migrated-profiles");
            Directory.CreateDirectory(moved);
            try
            {
                var copy=new RuleCache(moved,key,RuleChannel.Profiles);
                copy.CopyPrior(profiles);
                copy=new RuleCache(moved,key,RuleChannel.Profiles);
                Check(copy.Highest==2 && copy.Current==null,"Migrated profile lost digest floor");
                Reject<InvalidDataException>(()=>copy.Save(conflict,token),"profile repair conflict");
                Check(copy.Save(second,token).Profiles.Count==0,"Original withdrawal repair");
            }
            finally
            {
                ValidateFolder(moved);
                foreach (var file in Directory.GetFiles(moved))
                {
                    Check(Path.GetDirectoryName(Path.GetFullPath(file))==moved &&
                        (File.GetAttributes(file)&FileAttributes.ReparsePoint)==0,"Unsafe profile cleanup path");
                    File.Delete(file);
                }
                Directory.Delete(moved,false);
            }
            profiles.Save(second,token);
            profiles.Save(third,token);
            Check(!File.Exists(one) && File.Exists(two) && File.Exists(three),"Profile retention");
            File.Delete(three);
            profiles=new RuleCache(folder,key,RuleChannel.Profiles);
            Check(profiles.Highest==3 && profiles.Current==null,"Missing profile rollback");
            Check(profiles.Save(third,token).Revision==3,"Repair deleted signed profile");
            Check(new RuleCache(folder,key).Current.Digest==hints.Current.Digest &&
                new RuleCache(folder,key,RuleChannel.Launchers).Current.Digest==launchers.Current.Digest,
                "Profile update changed another channel");
            Console.WriteLine("PASS signed profiles, channel isolation, cancellation, conflicts, withdrawal, repair and migration");
        }

        private static void WriteZip(string path,string[] names,byte[][] values)
        {
            using(var file=File.Create(path))
            using(var zip=new ZipArchive(file,ZipArchiveMode.Create,false,Encoding.UTF8))
            {
                for(int i=0;i<names.Length;i++)
                    using(var output=zip.CreateEntry(names[i]).Open())
                        output.Write(values[i],0,values[i].Length);
            }
        }

        private static byte[] Release(RSACryptoServiceProvider rsa,string version,bool setup,byte[] payload)
        {
            string digest;
            using(var sha=SHA256.Create()) digest=BitConverter.ToString(sha.ComputeHash(payload)).Replace("-","");
            return Sign(rsa,(setup?"ACE-MODE-SHARE-X64-V1":"ACE-MODE-X64-V1")+"\n"+version+
                "\nACE-Mode-Switch-"+version+(setup?"-x64.exe":"-x64.msi")+"\n"+
                payload.Length.ToString(CultureInfo.InvariantCulture)+"\n"+digest+"\n"+
                Convert.ToBase64String(Encoding.UTF8.GetBytes("独立测试"))+"\n");
        }

        private static void Offline(RSACryptoServiceProvider rsa,string key,string folder)
        {
            var path=Path.Combine(folder,"setup.zip");
            var names=new[]{"ACE-Mode-Switch-4.28-x64.exe","先读我 - 安装和升级.txt","rules.txt","launchers.txt","profiles.txt"};
            var docs=new[]{new byte[]{1},new byte[]{2},Sign(rsa,Header+"11\n"+Rows),
                Sign(rsa,LauncherHeader+"12\n"+Client),Sign(rsa,ProfileHeader+"13\n"+Profile)};
            var active=new RuleDocument[3];
            Func<RuleBundle.Result[]> import=()=>RuleBundle.Read(path,key,CancellationToken.None)
                .Import(folder,key,c=>active[(int)c],(c,d)=>active[(int)c]=d,CancellationToken.None);
            WriteZip(path,names,docs);
            var results=import();
            Check(results.Length==3 && results.All(x=>x==RuleBundle.Result.Imported) &&
                active.Select(x=>x.Revision).SequenceEqual(new[]{11,12,13}),"First offline import");
            Check(!File.Exists(Path.Combine(folder,names[0])) && !File.Exists(Path.Combine(folder,names[1])),
                "Unrelated ZIP files extracted");
            names[0]="ACE-Mode-Switch-4.31.0-x64.exe";
            names[1]="先读我.txt";
            WriteZip(path,names,docs);
            Check(import().All(x=>x==RuleBundle.Result.Identical),"Repeated offline import");
            var old=RuleBundle.Read(path,key,CancellationToken.None);
            Check(old.Setup==null,"unsigned legacy setup offered");
            Reject<InvalidOperationException>(()=>old.InstallerFor(new Version(4,25,0)),"legacy installer");
            var cancelled=new CancellationToken(true);
            Reject<OperationCanceledException>(()=>RuleBundle.Read(path,key,cancelled),"cancelled archive");
            var profile=docs[4];
            docs[2]=Sign(rsa,Header+"12\n"+Rows);
            foreach(var bad in new[]{new byte[RuleDocument.Limit+1],docs[3],profile.Take(profile.Length-2).ToArray(),
                Sign(rsa,ProfileHeader+"13\nnone\n")})
            {
                docs[4]=bad;
                WriteZip(path,names,docs);
                Reject<InvalidDataException>(()=>import(),"invalid, swapped or conflicting profile");
            }
            docs[4]=profile;
            foreach(var bad in new[]{"rules.txt","../profiles.txt", @"dir\profiles.txt","profile.txt","PROFILES.TXT"})
            {
                names[4]=bad;
                WriteZip(path,names,docs);
                Reject<InvalidDataException>(()=>import(),"wrong ZIP entry "+bad);
            }
            names[4]="profiles.txt";
            WriteZip(path,names.Take(4).ToArray(),docs);
            Reject<InvalidDataException>(()=>import(),"missing rules");
            using(var file=File.Create(path)) file.SetLength(34*1024*1024);
            Reject<InvalidDataException>(()=>import(),"oversized archive");
            Check(new RuleCache(folder,key).Current.Revision==11 && active[0].Revision==11,
                "Rejected ZIP partially applied");
            docs[3]=Sign(rsa,LauncherHeader+"11\n"+Client);
            WriteZip(path,names,docs);
            results=import();
            Check(results.SequenceEqual(new[]{RuleBundle.Result.Imported,RuleBundle.Result.Older,RuleBundle.Result.Identical}) &&
                active.Select(x=>x.Revision).SequenceEqual(new[]{12,12,13}) &&
                new RuleCache(folder,key,RuleChannel.Launchers).Current.Revision==12,
                "Mixed ZIP revisions incorrectly handled");
            Console.WriteLine("PASS both ZIP layouts, signed activation, no extraction, conflicts, invalid archives and older channels");
            names=names.Concat(new[]{"share.txt","latest.txt"}).ToArray();
            names[0]="ACE-Mode-Switch-4.32-x64.exe";
            docs=docs.Concat(new[]{Release(rsa,"4.32.0",true,docs[0]),Release(rsa,"4.32.0",false,new byte[]{5})}).ToArray();
            WriteZip(path,names,docs);
            Check(import().All(x=>x==RuleBundle.Result.Identical || x==RuleBundle.Result.Older),
                "Full offline bundle should still support independent rule updates");
            var full=RuleBundle.Read(path,key,CancellationToken.None);
            Check(full.Setup.Version==new Version(4,32,0) && full.Setup.FileName=="ACE-Mode-Switch-4.32.0-x64.exe",
                "signed canonical name required");
            Reject<InvalidOperationException>(()=>full.InstallerFor(new Version(4,32,0,0)),"same-version software install");
            Reject<InvalidOperationException>(()=>full.InstallerFor(new Version(4,33,0)),"software downgrade");
            Func<ReleaseInfo,byte[]> safeGuide=info=>Encoding.UTF8.GetBytes("Trusted guide");
            var safe=full.Repack(key,folder,null,safeGuide,CancellationToken.None);
            var roundtrip=RuleBundle.Read(new MemoryStream(safe,false),key,CancellationToken.None);
            Check(roundtrip.Setup.Version==full.Setup.Version,"Offline export lost the software version");
            using(var archive=new ZipArchive(new MemoryStream(safe,false),ZipArchiveMode.Read))
            {
                Check(archive.Entries.Count==7 && archive.GetEntry("先读我.txt").Length==13 &&
                    archive.GetEntry("launchers.txt").Length==active[1].Bytes.Length,"Sanitized guide and current rules");
                using(var sr=new StreamReader(archive.GetEntry("launchers.txt").Open()))
                    Check(sr.ReadToEnd()==Encoding.UTF8.GetString(active[1].Bytes),"Cached export leaked a stale rule");
            }
            Reject<InvalidDataException>(()=>old.Repack(key,folder,null,safeGuide,CancellationToken.None),"legacy offline export");
            Reject<OperationCanceledException>(()=>full.Repack(key,folder,null,safeGuide,cancelled),"cancelled offline export");
            var kept=Path.Combine(folder,"cached.zip");
            Action<string,bool> trusted=(file,dir)=>Check(dir ? file==folder : Path.GetDirectoryName(file)==folder,"cache boundary");
            RuleBundle.Keep(kept,key,folder,full,safeGuide,trusted,CancellationToken.None);
            RuleBundle.Keep(kept,key,folder,roundtrip,safeGuide,trusted,CancellationToken.None);
            var backup=File.ReadAllBytes(kept);
            Reject<InvalidDataException>(()=>RuleBundle.Keep(kept,key,folder,old,safeGuide,trusted,CancellationToken.None),"legacy overwrote cache");
            Reject<UnauthorizedAccessException>(()=>RuleBundle.Keep(kept,key,folder,full,safeGuide,(name,dir)=>{throw new UnauthorizedAccessException();},CancellationToken.None),"path ACL");
            Check(backup.SequenceEqual(File.ReadAllBytes(kept)),"cache changed after rejection");
            File.WriteAllBytes(kept,new byte[]{1});
            Reject<InvalidDataException>(()=>RuleBundle.Keep(kept,key,folder,full,safeGuide,trusted,CancellationToken.None),"unknown cache file replaced");
            Check(new FileInfo(kept).Length==1,"invalid shared path overwritten");
            Console.WriteLine("PASS offline re-export with fresh guide, newest verified rule and signed package");
            names[0]="ACE-Mode-Switch-4.32.0-x64.exe";
            WriteZip(path,names,docs);
            Check(RuleBundle.Read(path,key,CancellationToken.None).Setup.Version==full.Setup.Version,
                "exported three-part release file name");
            foreach(int index in new[]{0,2,3,4,5,6})
            {
                docs[index][0]^=1;
                WriteZip(path,names,docs);
                Reject<InvalidDataException>(()=>import(),"changed archive part "+index);
                docs[index][0]^=1;
            }
            docs[6]=Release(rsa,"4.33.0",false,new byte[]{5});
            WriteZip(path,names,docs);
            Reject<InvalidDataException>(()=>import(),"two different signed versions");
            var payload=full.InstallerFor(new Version(4,31,0,0));
            Check(payload.SequenceEqual(docs[0]),"ZIP changed after review");
            payload[0]^=1;
            Reject<InvalidDataException>(()=>full.InstallerFor(new Version(4,31,0)),"changed bytes before staging");
            Console.WriteLine("PASS two signed manifests, installer and rule tamper, no downgrade, legacy and complete bundles");
        }

        private static void ValidateFolder(string folder)
        {
            Check(Path.GetFullPath(folder)==folder && new DriveInfo(Path.GetPathRoot(folder)).DriveType==DriveType.Fixed,
                "Expected fixed temporary volume");
            for (var part=new DirectoryInfo(folder);part!=null;part=part.Parent)
                Check((part.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Directory))==FileAttributes.Directory,
                    "Invalid test folder");
        }
        private static void Main()
        {
            string temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\');
            ValidateFolder(temp);
            string leaf="AceRuleTest-"+Guid.NewGuid().ToString("N");
            string folder=Path.Combine(temp,leaf);
            Check(!Directory.Exists(folder) && !File.Exists(folder),"Test directory collision");
            Directory.CreateDirectory(folder);
            try
            {
                ValidateFolder(folder);
                using (var rsa=Signer(2048))
                {
                    string key=rsa.ToXmlString(false);
                    Format(rsa,key,folder);
                    Cache(rsa,key,folder);
                    LauncherChannel(rsa,key,folder);
                    ProfileChannel(rsa,key,folder);
                    Offline(rsa,key,folder);
                }
            }
            finally
            {
                ValidateFolder(folder);
                Check(Path.GetDirectoryName(folder)==temp && Path.GetFileName(folder)==leaf,"Cleanup path changed");
                foreach (var path in Directory.GetFiles(folder))
                {
                    Check(Path.GetDirectoryName(Path.GetFullPath(path))==folder &&
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint)==0,"Unsafe test file");
                    File.Delete(path);
                }
                Directory.Delete(folder,false);
            }
            Console.WriteLine("PASS rule tests and isolated temporary folder cleanup");
        }
    }
}
