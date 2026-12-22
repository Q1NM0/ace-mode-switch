using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace LocalAceSwitch
{
    // Uses one temporary resume fixture. Addresses are parsed only. Neither private key is
    // persisted, and no fixture is an actual Windows Installer package.
    internal static class UpdateTests
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly byte[] Package = Utf8.GetBytes("Simulated MSI payload\n" + new string('x', 8192));
        private const string Notes = "修复启动检查，保留用户配置。";
        private const string Current = "4.1.0";
        private const int MaxSize = 32 * 1024 * 1024;
        private static int assertions;

        private static void Require(bool valid, string test)
        {
            if (!valid) throw new InvalidOperationException("FAILED: " + test);
            assertions++;
        }

        private static void Reject(Action action, string test)
        {
            try { action(); }
            catch (Exception) { assertions++; return; }
            throw new InvalidOperationException("Accepted invalid input: " + test);
        }

        private static RSACryptoServiceProvider NewKey()
        {
            // PROV_RSA_AES supports SHA-256 on .NET Framework 4.8.
            var parameters = new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey };
            return new RSACryptoServiceProvider(2048, parameters) { PersistKeyInCsp = false };
        }

        private static string Digest(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        private static string FileFor(string version)
        {
            return "ACE-Mode-Switch-" + version + "-x64.msi";
        }

        private static string[] Fields(string version = Current, string notes = Notes)
        {
            return new[] {
                "ACE-MODE-X64-V1", version, FileFor(version),
                Package.Length.ToString(CultureInfo.InvariantCulture), Digest(Package),
                Convert.ToBase64String(Utf8.GetBytes(notes))
            };
        }

        private static byte[] Sign(RSACryptoServiceProvider key, string[] fields, string newline = "\n")
        {
            string body = String.Join(newline, fields) + newline;
            byte[] signature = key.SignData(Utf8.GetBytes(body), CryptoConfig.MapNameToOID("SHA256"));
            return Utf8.GetBytes(body + Convert.ToBase64String(signature) + newline);
        }

        private static void Addresses()
        {
            foreach (string text in new[] {
                "https://raw.githubusercontent.com/example/ace-switch/main/stable/latest.txt",
                "https://updates.example.com:443/channel_1/v4.1-x64/latest.txt"
            })
            {
                Uri parsed = UpdateFeed.ParseAddress(text);
                Require(parsed != null && parsed.IsAbsoluteUri && parsed.Scheme == "https" &&
                    parsed.Port == 443 && parsed.AbsoluteUri == new Uri(text).AbsoluteUri,
                    "Valid public HTTPS feed was changed");
            }
            foreach (string text in new[] {
                null, "", " ", "latest.txt", "//updates.example.com/v/latest.txt",
                "http://updates.example.com/v/latest.txt", "ftp://updates.example.com/v/latest.txt",
                "file:///C:/Updates/latest.txt", "https://updates.example.com:8443/v/latest.txt",
                "https://someone:password@updates.example.com/v/latest.txt",
                "https://updates.example.com@other.example.com/v/latest.txt",
                "https://updates.example.com/v/latest.txt?query=1", "https://updates.example.com/v/latest.txt#frag",
                "https://localhost/v/latest.txt", "https://server/v/latest.txt",
                "https://127.0.0.1/v/latest.txt", "https://10.0.0.1/v/latest.txt",
                "https://8.8.8.8/v/latest.txt", "https://[::1]/v/latest.txt", "https://2130706433/v/latest.txt",
                "https://updates.example.com/v/other.txt", "https://updates.example.com/v/latest.txt/other",
                "https://updates.example.com/v/./latest.txt", "https://updates.example.com/v/../latest.txt",
                "https://updates.example.com/v/%2e%2e/latest.txt", "https://updates.example.com/v%2flatest.txt",
                @"https://updates.example.com/v\latest.txt", "https://updates.example.com/release candidate/latest.txt",
                "https://updates.example.com/版本/latest.txt", "https://updates.example.com/v;new/latest.txt"
            })
                Reject(() => UpdateFeed.ParseAddress(text), "unsafe feed URI " + text);
            Console.WriteLine("PASS public address allowlist, private hosts and URI normalization");
        }

        private static void VerifyGood(RSACryptoServiceProvider key, string publicKey)
        {
            var info = UpdateFeed.Verify(Sign(key,Fields()), publicKey);
            Require(info.Version.Equals(new Version(4,1,0)) && info.FileName == FileFor(Current) &&
                info.Size == Package.Length && info.Sha256 == Digest(Package) && info.Notes == Notes,
                "Signed manifest fields did not round-trip");
            Require(info.IsNewer(new Version(4,0,65535,100)) &&
                !info.IsNewer(new Version(4,1,0)) && !info.IsNewer(new Version(4,1,0,0)) &&
                !info.IsNewer(new Version(4,1,0,99)) && !info.IsNewer(new Version(4,1,1,0)),
                "Only the first three version fields may affect availability");
            var patch = UpdateFeed.Verify(Sign(key,Fields("4.1.10","新")),publicKey);
            Require(patch.IsNewer(new Version(4,1,9,999)) && !patch.IsNewer(new Version(4,2,0)),
                "Patch numbers must be compared numerically");
            var release = UpdateFeed.Verify(Sign(key,Fields("4.32.0","升级")),publicKey);
            Require(release.FileName == "ACE-Mode-Switch-4.32.0-x64.msi" && release.IsNewer(new Version(4,31,0,0)) &&
                !release.IsNewer(new Version(4,32,0,0)) && !release.IsNewer(new Version(4,33,0,0)),
                "Offer 4.32 to the previous client only, not to installed or newer clients");
            var upper = Fields("255.255.65535",new string('测',400));
            upper[3] = MaxSize.ToString(CultureInfo.InvariantCulture);
            var max = UpdateFeed.Verify(Sign(key,upper),publicKey);
            Require(max.Size == MaxSize && max.Notes.Length == 400, "Valid size and UTF-8 text boundaries");
            Console.WriteLine("PASS signed metadata, numeric version comparison and inclusive upper boundaries");
        }

        private static void VerifyEnvelope(RSACryptoServiceProvider key, string publicKey)
        {
            byte[] signed = Sign(key,Fields());
            string text = Utf8.GetString(signed);
            string[] lines = text.Split('\n');
            Require(lines.Length == 8 && lines[7] == "", "Test fixture requires seven LF-terminated lines");
            Reject(() => UpdateFeed.Verify(null,publicKey),"null manifest");
            Reject(() => UpdateFeed.Verify(new byte[0],publicKey),"empty manifest");
            Reject(() => UpdateFeed.Verify(signed,"<RSAKeyValue/>"),"empty verification key");
            using (var second = NewKey())
            {
                string wrongKey = second.ToXmlString(false);
                Reject(() => UpdateFeed.Verify(signed,wrongKey),"different RSA public key");
            }
            // Each modified body remains valid-looking. Only the signature proves
            // which bytes the publisher actually authorized.
            string[] altered = (string[])lines.Clone();
            altered[1] = "4.9.0";
            altered[2] = FileFor(altered[1]);
            Reject(() => UpdateFeed.Verify(Utf8.GetBytes(String.Join("\n",altered)),publicKey),"unsigned version and name");
            foreach (int field in new[] { 3,4,5,6 })
            {
                altered = (string[])lines.Clone();
                if (field == 3) altered[field] = "123";
                else if (field == 4) altered[field] = new string('A',64);
                else if (field == 5) altered[field] = Convert.ToBase64String(Utf8.GetBytes("替换说明"));
                else
                {
                    byte[] signature = Convert.FromBase64String(altered[field]);
                    signature[0] ^= 1;
                    altered[field] = Convert.ToBase64String(signature);
                }
                byte[] tampered = Utf8.GetBytes(String.Join("\n",altered));
                Reject(() => UpdateFeed.Verify(tampered,publicKey),"modified field " + field);
            }
            foreach (string malformed in new[] {
                "\uFEFF" + text, text.TrimEnd('\n'), text + "\n", text + "unexpected\n",
                text.Replace("\n","\r\n"), text.Replace(lines[6],"not a signature"),
                text.Replace(lines[6],lines[6].Insert(8," ")), "<html>Service unavailable</html>\n"
            })
            {
                byte[] data = Utf8.GetBytes(malformed);
                Reject(() => UpdateFeed.Verify(data,publicKey),"malformed signed envelope");
            }
            byte[] signedCrLf = Sign(key,Fields(),"\r\n");
            Reject(() => UpdateFeed.Verify(signedCrLf,publicKey),"correctly signed but noncanonical CRLF envelope");
            Console.WriteLine("PASS key mismatch, payload tampering, framing and signature encoding");
        }

        private static void VerifyBadFields(RSACryptoServiceProvider key,string publicKey)
        {
            // Sign the intentionally invalid metadata to exercise validation behind
            // the signature check, not just rejection of unauthenticated data.
            Action<int,string> invalid = delegate(int slot,string input)
            {
                var rows = Fields();
                rows[slot] = input;
                byte[] bytes = Sign(key,rows);
                Reject(() => UpdateFeed.Verify(bytes,publicKey),"signed field " + slot + " (" + input.Length + " chars)");
            };
            invalid(0,"ACE-MODE-X86-V1");
            invalid(0,"ACE-MODE-X64-V2");
            foreach (string version in new[] { "4", "4.1", "4.1.0.5", "04.1.0", "4.01.0", "4.1.00",
                "4.1.-1", "4.1.+1", "4.1.0-beta", "4.1.0 ", "256.0.0", "4.256.0", "4.1.65536" })
            {
                byte[] bytes = Sign(key,Fields(version));
                Reject(() => UpdateFeed.Verify(bytes,publicKey),"MSI version " + version);
            }
            string name = FileFor(Current);
            foreach (string filename in new[] { "../" + name, @"..\" + name, "https://example.com/" + name,
                FileFor("4.1.1"), name + ".exe", name + " /quiet", name.Replace("x64","arm64"), " " + name })
                invalid(2,filename);
            foreach (string size in new[] { "", "0", "-1", "1.5", "1e5", "33554433", "18446744073709551616" })
                invalid(3,size);
            foreach (string hash in new[] { new string('A',63), new string('A',65), new string('Z',64), new string('a',64) })
                invalid(4,hash);
            foreach (string note in new[] { "", new string('文',401), "A\u0000B", "A\nB", "A\rB", "A\tB", "A\u007fB" })
                invalid(5,Convert.ToBase64String(Utf8.GetBytes(note)));
            invalid(5,Convert.ToBase64String(new byte[] { 0xC3,0x28 }));
            invalid(5,"not*base64");
            invalid(5,"Y Q==");
            invalid(5,"YR==");
            Console.WriteLine("PASS correctly signed invalid product, version, file name, size, hash and UTF-8 notes");
        }

        private static void PackageChecks(RSACryptoServiceProvider key,string publicKey)
        {
            var info = UpdateFeed.Verify(Sign(key,Fields()),publicKey);
            using (var valid = new MemoryStream(Package,false))
                UpdateFeed.VerifyPackage(valid,info);
            var changed = (byte[])Package.Clone();
            changed[changed.Length / 2] ^= 1;
            var shortData = new byte[Package.Length-1];
            Array.Copy(Package,shortData,shortData.Length);
            var longData = new byte[Package.Length+1];
            Array.Copy(Package,longData,Package.Length);
            foreach (byte[] bytes in new[] { changed,shortData,longData,new byte[0] })
                using (var stream = new MemoryStream(bytes,false))
                    Reject(() => UpdateFeed.VerifyPackage(stream,info),"package length or hash");
            // A valid signature and a matching hash cannot compensate for a false size.
            string[] wrongLength = Fields();
            wrongLength[3] = (Package.Length + 1).ToString(CultureInfo.InvariantCulture);
            var inconsistent = UpdateFeed.Verify(Sign(key,wrongLength),publicKey);
            using (var stream = new MemoryStream(Package,false))
                Reject(() => UpdateFeed.VerifyPackage(stream,inconsistent),"hash matched but declared size differed");
            Console.WriteLine("PASS original, changed, truncated, oversized and length-inconsistent package streams");
        }

        private sealed class RetryLog : IProgress<int>
        {
            internal int Count;
            public void Report(int number)
            {
                Require(number == ++Count && Count <= 2,"unexpected retry notice");
            }
        }

        private static void RetryChecks()
        {
            foreach (int code in new[] { 408,429,500,502,503,504 })
                Require(UpdateClient.TemporaryHttpStatus(code),"temporary HTTP status " + code);
            foreach (int code in new[] { 200,301,302,307,308,400,401,403,404,407,410,413,501,505 })
                Require(!UpdateClient.TemporaryHttpStatus(code),"permanent HTTP status " + code);

            int calls = 0, waits = 0;
            var log = new RetryLog();
            var result = UpdateClient.FetchWithRetry(delegate {
                if (++calls == 1) throw new TimeoutException();
                if (calls == 2) throw new IOException("test",new SocketException((int)SocketError.ConnectionReset));
                return Package;
            },CancellationToken.None,log,delay => {
                Require(delay == TimeSpan.FromSeconds(++waits),"incorrect retry delay");
            });
            Require(calls == 3 && waits == 2 && log.Count == 2 && result == Package,"failed to recover on third GET");

            calls = waits = 0;
            var failure = new WebException("test",WebExceptionStatus.ConnectFailure);
            try
            {
                UpdateClient.FetchWithRetry(delegate { calls++; throw failure; },
                    CancellationToken.None,null,delegate { waits++; });
                throw new InvalidOperationException("network failure was ignored");
            }
            catch (WebException error)
            {
                Require(error == failure && calls == 3 && waits == 2,"retry bound or last error lost");
            }

            foreach (var error in new Exception[] {
                new WebException("test",WebExceptionStatus.TrustFailure),
                new WebException("test",WebExceptionStatus.SecureChannelFailure),
                new WebException("test",WebExceptionStatus.ProtocolError),
                new WebException("test",WebExceptionStatus.RequestCanceled),
                new WebException("test",new System.Security.Authentication.AuthenticationException(),
                    WebExceptionStatus.ReceiveFailure,null),
                new InvalidDataException(),new FormatException(),new CryptographicException(),
                new IOException(),new UnauthorizedAccessException()
            })
            {
                calls = waits = 0;
                Reject(() => UpdateClient.FetchWithRetry(delegate { calls++; throw error; },
                    CancellationToken.None,null,delegate { waits++; }),"permanent error");
                Require(calls == 1 && waits == 0,"retry on permanent error " + error.GetType().Name);
            }
            Console.WriteLine("PASS temporary failures, 1/2 second backoff, retry notices, limits and TLS rejection");
        }

        private static void CancelChecks()
        {
            for (int stage = 0; stage <= 2; stage++)
            using (var stop = new CancellationTokenSource())
            {
                int calls = 0, waits = 0;
                if (stage == 0) stop.Cancel();
                try
                {
                    UpdateClient.FetchWithRetry(delegate {
                        calls++;
                        if (stage == 1) stop.Cancel();
                        throw new TimeoutException();
                    },stop.Token,null,delegate { waits++; stop.Cancel(); });
                    throw new InvalidOperationException("cancellation was ignored");
                }
                catch (OperationCanceledException)
                {
                    Require(calls == (stage == 0 ? 0 : 1) && waits == (stage == 2 ? 1 : 0),
                        "cancelled operation started another request");
                }
            }
            Console.WriteLine("PASS cancellation before GET, during transport and during backoff");
        }

        private static void VerificationStops(RSACryptoServiceProvider key,string publicKey)
        {
            byte[] manifest = Sign(key,Fields());
            var info = UpdateFeed.Verify(manifest,publicKey);
            manifest[0] ^= 1;
            var changed = (byte[])Package.Clone();
            changed[0] ^= 1;
            foreach (byte[] input in new[] { manifest,changed,new byte[Package.Length-1],new byte[Package.Length+1] })
            {
                int calls = 0, waits = 0;
                Reject(() => UpdateClient.FetchWithRetry(delegate {
                    calls++;
                    if (input == manifest) UpdateFeed.Verify(input,publicKey);
                    else using (var stream = new MemoryStream(input,false)) UpdateFeed.VerifyPackage(stream,info);
                    return input;
                },CancellationToken.None,null,delegate { waits++; }),"bad signature, hash or size accepted");
                Require(calls == 1 && waits == 0,"tried to recover from an integrity error");
            }
            Console.WriteLine("PASS verification failures never trigger automatic retry");
        }

        private static void ResumeChecks()
        {
            var token=CancellationToken.None;
            byte[] six={1,2,3,4,5,6};
            var partial=new MemoryStream();
            partial.Write(six,0,2);
            UpdateClient.AcceptBody(partial,new MemoryStream(six,2,4),206,"bytes 2-5/6",4,6,token,null);
            Require(Digest(partial.ToArray())==Digest(six),"resume offset and total");
            partial.SetLength(2);
            Reject(()=>UpdateClient.AcceptBody(partial,new MemoryStream(six),206,"bytes 1-5/6",5,6,token,null),"wrong offset");
            Reject(()=>UpdateClient.AcceptBody(partial,new MemoryStream(six),206,"bytes 2-6/7",5,6,token,null),"wrong total");
            Require(partial.Length==2,"invalid response modified prefix");
            Reject(()=>UpdateClient.AcceptBody(partial,new MemoryStream(six,0,1),200,null,6,6,token,null),
                "incomplete full restart");
            Require(partial.Length==2 && partial.ToArray()[1]==2,"a shorter failed full restart lost the longer prefix");
            UpdateClient.AcceptBody(partial,new MemoryStream(six),200,null,6,6,token,null);
            Require(Digest(partial.ToArray())==Digest(six),"ignored Range must restart");
            var folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            var cache=Path.Combine(folder,"Updates","fixture.resume");
            Directory.CreateDirectory(folder);
            try
            {
                partial.SetLength(2);
                UpdateClient.StorePrefix(cache,partial);
                var reloaded=new MemoryStream();
                UpdateClient.LoadPrefix(cache,reloaded,six.Length);
                Require(reloaded.Length==2,"retained prefix in new update folder");
                UpdateClient.AcceptBody(reloaded,new MemoryStream(six,2,4),206,"bytes 2-5/6",4,6,token,null);
                Require(Digest(reloaded.ToArray())==Digest(six),"disk cache resume");
                UpdateClient.StorePrefix(cache,null);
                Require(!File.Exists(cache),"prefix cleanup");
            }
            finally
            {
                if(File.Exists(cache)) File.Delete(cache);
                if(Directory.Exists(Path.GetDirectoryName(cache))) Directory.Delete(Path.GetDirectoryName(cache));
                Directory.Delete(folder);
            }
            Reject(()=>UpdateClient.AcceptBody(partial,new MemoryStream(six),200,null,6,5,token,null),"oversize response");
            var mirror=UpdateClient.Mirror("latest.txt");
            Require(mirror.Host=="github.com" && mirror.AbsolutePath.EndsWith("/releases/latest/download/latest.txt"),"wrong mirror");
            var link=UpdateClient.Redirect(mirror,"https://github.com/Q1NM0/ace-mode-switch/releases/download/v4.32.0/latest.txt");
            Reject(()=>UpdateClient.Redirect(link,"http://release-assets.githubusercontent.com/github-production-release-asset/1499013706/asset"),"downgrade");
            Reject(()=>UpdateClient.Redirect(link,"https://github.com/other/repo/releases/download/v4.32.0/latest.txt"),"foreign release");
            Reject(()=>UpdateClient.Redirect(link,"https://release-assets.githubusercontent.com/github-production-release-asset/45/asset"),"foreign asset");
            Reject(()=>UpdateClient.Redirect(UpdateClient.Address,link.AbsoluteUri),"primary redirect");
            Reject(()=>UpdateClient.Mirror("../other.zip"),"path escape");
            Console.WriteLine("PASS exact range, no range, oversize, restricted fallback and redirect targets");
        }
        private static void CheckPublishLag(RSACryptoServiceProvider key,string publicKey)
        {
            var older=Sign(key,Fields("4.31.0"));
            var newer=Sign(key,Fields("4.32.0"));
            int primary=0,mirror=0;
            var info=UpdateClient.ResolveRelease((backup,token)=>{
                if(backup) { Interlocked.Increment(ref mirror); return newer; }
                Interlocked.Increment(ref primary); return older;
            },publicKey,new Version(4,31,0),CancellationToken.None,null,delegate {});
            Require(primary==2 && mirror==2 && info.Version==new Version(4,32,0) &&
                info.PreferMirror && info.SyncPending,"Prefer newer signed release after one synchronization retry");
            int waits=0;
            var installed=new Version(4,31,0);
            var no=CancellationToken.None;
            var synced=UpdateClient.ResolveRelease((backup,token)=>backup || waits==1 ? newer : older,
                publicKey,installed,no,null,d=>{ waits++; Require(d==TimeSpan.FromSeconds(1),"sync delay"); });
            Require(waits==1 && synced.BothVerified && !synced.SyncPending && !synced.PreferMirror &&
                synced.SignedManifest==newer,"sync resolved to primary");
            waits=0;
            foreach(bool unreachable in new[]{true,false})
            {
                var single=UpdateClient.ResolveRelease((backup,token)=>{
                    if(backup==unreachable) throw new WebException("test",WebExceptionStatus.ConnectFailure);
                    return newer;
                },publicKey,installed,no,null,d=>waits++);
                Require(!single.BothVerified && single.PreferMirror!=unreachable &&
                    waits==0 && !single.SyncPending && single.Version==new Version(4,32,0),"one reachable source");
            }
            var primaryOnly=UpdateClient.ResolveRelease((backup,token)=>{
                if(!backup) return newer;
                if(!token.WaitHandle.WaitOne(5000)) throw new InvalidOperationException("mirror deadline absent");
                token.ThrowIfCancellationRequested();
                return older;
            },publicKey,installed,no,null,d=>waits++);
            Require(!primaryOnly.BothVerified && !primaryOnly.PreferMirror && waits==0,
                "blocked mirror must not delay a verified site for the full network timeout");
            var primaryAhead=UpdateClient.ResolveRelease((backup,token)=>backup ? older : newer,
                publicKey,installed,no,null,delegate {});
            Require(!primaryAhead.PreferMirror && primaryAhead.SyncPending && primaryAhead.Version==new Version(4,32,0),
                "newer primary wins over lagging backup");
            int attempts=0;
            try {
                UpdateClient.ResolveRelease((backup,token)=>{
                    Interlocked.Increment(ref attempts);
                    throw new TimeoutException();
                },publicKey,installed,no,null,delegate {});
                throw new Exception("outage was not reported");
            } catch(TimeoutException) { Require(attempts==4,"network outage retry limit"); }
            Reject(()=>UpdateClient.ResolveRelease((backup,token)=>{
                if(backup) throw new WebException("trust",WebExceptionStatus.TrustFailure);
                return newer;
            },publicKey,installed,no,null,d=>waits++),"TLS rejection");
            var conflict=Sign(key,Fields("4.32.0","other"));
            foreach(byte[] bad in new[]{conflict,new byte[]{0}})
                Reject(()=>UpdateClient.ResolveRelease((backup,token)=>backup ? bad : newer,publicKey,installed,no,
                    null,d=>waits++),"signed version conflict or invalid manifest");
            Require(waits==0,"integrity errors must stop without retry");
            try {
                UpdateClient.ResolveRelease((backup,token)=>older,publicKey,new Version(4,32,0),no,null,d=>waits++);
                throw new Exception("stale releases");
            } catch(ReleaseSyncException) { Require(waits==1,"both sites stale, one bounded retry"); }
            using(var stop=new CancellationTokenSource())
            {
                try {
                    UpdateClient.ResolveRelease((backup,token)=>backup ? older : newer,publicKey,installed,
                        stop.Token,null,d=>stop.Cancel());
                    throw new Exception("cancellation ignored during sync wait");
                } catch(OperationCanceledException) { Require(stop.IsCancellationRequested,"cancel sync"); }
            }
            var shell=Fields("4.32.0");
            shell[0]="ACE-MODE-SHARE-X64-V1";
            shell[2]=Path.ChangeExtension(shell[2],".exe");
            var setup=Sign(key,shell);
            shell[1]="4.31.0";
            shell[2]=Path.ChangeExtension(FileFor(shell[1]),".exe");
            var lateSetup=Sign(key,shell);
            waits=0;
            Require(UpdateClient.MatchingSetup(info,(backup,token)=>backup ? lateSetup : setup,
                publicKey,no,null,d=>waits++)==setup && waits==1,"matching signed EXE on second source");
            waits=0;
            try {
                UpdateClient.MatchingSetup(info,(backup,token)=>lateSetup,publicKey,no,null,d=>waits++);
                throw new Exception("stale setup");
            } catch(ReleaseSyncException) { Require(waits==1,"stale setup bounded retry"); }
            Reject(()=>UpdateClient.MatchingSetup(info,(backup,token)=>older,publicKey,no,null,d=>waits++),
                "invalid setup must stop");
            Require(waits==1,"no retry on verification failure");
            Console.WriteLine("PASS two-source signed release check, staggered publication, lag, outages, conflict and cancel");
        }
        private static void PackageReuse(RSACryptoServiceProvider key,string publicKey)
        {
            var info=UpdateFeed.Verify(Sign(key,Fields("4.32.0")),publicKey);
            var folder=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))).FullName;
            string cache=Path.Combine(folder,"Updates");
            string path=Path.Combine(cache,info.FileName);
            int network=0;
            var token=CancellationToken.None;
            Func<byte[]> get=()=>{ network++; return Package; };
            Action<string,bool> check=(name,dir)=>Require((dir && (name==folder || name==cache)) ||
                (!dir && name==path),"unexpected cache access");
            try
            {
                var escaped=new ReleaseInfo(info.Version,@"..\bad.msi",info.Size,info.Sha256,info.Notes);
                Reject(()=>UpdateClient.DownloadOrReuse(folder,escaped,check,get,token),"cache path escape");
                Reject(()=>UpdateClient.DownloadOrReuse(folder,info,check,get,new CancellationToken(true)),"cancel cache first");
                var first=UpdateClient.DownloadOrReuse(folder,info,check,get,token);
                var second=UpdateClient.DownloadOrReuse(folder,info,check,get,token);
                Require(network==1 && Digest(first)==Digest(Package) && Digest(second)==Digest(Package),
                    "matching cache requires one download across update checks");
                Reject(()=>UpdateClient.DownloadOrReuse(folder,info,(name,dir)=>{ throw new UnauthorizedAccessException(); },
                    get,token),"untrusted cache ACL");
                var tampered=(byte[])Package.Clone();
                tampered[8]^=1;
                File.WriteAllBytes(path,tampered);
                Reject(()=>UpdateClient.DownloadOrReuse(folder,info,check,get,token),"tampered cache");
                Require(network==1 && Digest(File.ReadAllBytes(path))==Digest(tampered),"untrusted files must not be replaced");
                File.Delete(path);
                Reject(()=>UpdateClient.DownloadOrReuse(folder,info,check,()=>tampered,token),"invalid download");
                Require(!File.Exists(path),"invalid download must not be cached");
            }
            finally
            {
                if(File.Exists(path)) File.Delete(path);
                if(Directory.Exists(cache)) Directory.Delete(cache);
                Directory.Delete(folder);
            }
            Console.WriteLine("PASS verified package reuse across checks, cache content and ACL rejection");
            var signed=Sign(key,Fields("4.31.0"));
            var old=new ReleaseInfo(UpdateFeed.Verify(signed,publicKey),signed,false,false,false);
            Directory.CreateDirectory(folder);
            string package=UpdateClient.Stage(folder,old,Package);
            Require(File.Exists(package+".verified"),"Signed receipt for cleanup missing");
            var current=new Version(4,32,0,0);
            Action<string,bool> secure=(where,directory)=>Require(where==folder || where==cache ||
                Path.GetDirectoryName(where)==cache,"cleanup escaped Updates");
            var unknown=Path.Combine(cache,"ACE-Mode-Switch-4.29.0-x64.exe");
            var recent=UpdateClient.Stage(folder,new ReleaseInfo(info,Sign(key,Fields("4.32.0")),false,false,false),Package);
            var futureSigned=Sign(key,Fields("4.33.0"));
            var future=UpdateClient.Stage(folder,new ReleaseInfo(UpdateFeed.Verify(futureSigned,publicKey),futureSigned,false,false,false),Package);
            var zip=Path.Combine(cache,PackageInventory.BundleName);
            File.WriteAllBytes(unknown,Package);
            File.WriteAllBytes(zip,new byte[]{1,2,3});
            File.WriteAllBytes(Path.Combine(folder,"settings"),new byte[]{4});
            try
            {
                var scan=PackageInventory.Scan(folder,current,publicKey,secure);
                Require(scan.Count==1 && scan.Reclaim==signed.Length+Package.Length &&
                    scan.Bytes>scan.Reclaim,"cleanup candidates and bytes");
                File.WriteAllBytes(package,new byte[]{2});
                Require(scan.Clean(folder,current,publicKey,secure)==0 && File.Exists(package),"changed file kept");
                File.WriteAllBytes(package,Package);
                File.WriteAllBytes(package+".verified",futureSigned);
                Require(scan.Clean(folder,current,publicKey,secure)==0 && File.Exists(package),"wrong receipt kept");
                File.WriteAllBytes(package+".verified",signed);
                Require(scan.Clean(folder,current,publicKey,secure)==1 && !File.Exists(package) &&
                    !File.Exists(package+".verified") && File.Exists(unknown) && File.Exists(zip) &&
                    File.Exists(recent) && File.Exists(future) && File.Exists(Path.Combine(folder,"settings")),
                    "current, future, unknown and settings must survive");
                Console.WriteLine("PASS cache summary and signed stale package cleanup with tamper protection");
            }
            finally
            {
                foreach(var name in new[]{package,package+".verified",unknown,recent,recent+".verified",future,future+".verified",
                    zip,Path.Combine(folder,"settings")}) File.Delete(name);
                Directory.Delete(cache);
                Directory.Delete(folder);
            }
        }
        internal static int Main()
        {
            try
            {
                Addresses();
                ResumeChecks();
                RetryChecks();
                CancelChecks();
                using (var key = NewKey())
                {
                    string publicKey = key.ToXmlString(false);
                    VerifyGood(key,publicKey);
                    CheckPublishLag(key,publicKey);
                    PackageReuse(key,publicKey);
                    var exe=Fields();
                    exe[0]="ACE-MODE-SHARE-X64-V1";
                    exe[2]=Path.ChangeExtension(exe[2],".exe");
                    var doc=Sign(key,exe);
                    var share=UpdateFeed.VerifySetup(doc,publicKey);
                    Require(share.Sha256==Digest(Package) && share.FileName==exe[2],"signed sharing EXE");
                    Reject(()=>UpdateFeed.Verify(doc,publicKey),"sharing document accepted for MSI");
                    Reject(()=>UpdateFeed.VerifySetup(Sign(key,Fields()),publicKey),"MSI accepted as sharing EXE");
                    exe[2]="other.exe";
                    Reject(()=>UpdateFeed.VerifySetup(Sign(key,exe),publicKey),"foreign setup name");
                    doc[1]^=1;
                    Reject(()=>UpdateFeed.VerifySetup(doc,publicKey),"changed setup metadata");
                    VerifyEnvelope(key,publicKey);
                    VerifyBadFields(key,publicKey);
                    PackageChecks(key,publicKey);
                    VerificationStops(key,publicKey);
                }
                Console.WriteLine("PASS {0} checks plus original in-memory package verification",assertions);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
