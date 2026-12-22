using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Cache;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;

// Direct csc builds would otherwise use the .NET 4.0 protocol defaults.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace LocalAceSwitch
{
    internal static class UpdateClient
    {
        internal static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;
        internal static readonly Uri Address = UpdateFeed.ParseAddress("https://ace-mode-updates.mighty-cream-5687.chatgpt.site/latest.txt");
        internal const int RetryLimit = 2;

        internal static bool TemporaryHttpStatus(int code)
        {
            return code == 408 || code == 429 || code == 500 ||
                code == 502 || code == 503 || code == 504;
        }

        private static bool TemporaryNetworkFailure(Exception error)
        {
            for (var nested = error.InnerException; nested != null; nested = nested.InnerException)
            {
                var cause = nested as WebException;
                if (nested is System.Security.Authentication.AuthenticationException ||
                    nested is System.Security.Cryptography.CryptographicException ||
                    cause != null && (cause.Status == WebExceptionStatus.TrustFailure ||
                        cause.Status == WebExceptionStatus.SecureChannelFailure)) return false;
            }
            if (error is TimeoutException) return true;
            var web = error as WebException;
            if (web != null)
            {
                if (web.Status == WebExceptionStatus.ProtocolError)
                {
                    var response = web.Response as HttpWebResponse;
                    return response != null && TemporaryHttpStatus((int)response.StatusCode);
                }
                switch (web.Status)
                {
                    case WebExceptionStatus.Timeout:
                    case WebExceptionStatus.ConnectFailure:
                    case WebExceptionStatus.NameResolutionFailure:
                    case WebExceptionStatus.ProxyNameResolutionFailure:
                    case WebExceptionStatus.ConnectionClosed:
                    case WebExceptionStatus.KeepAliveFailure:
                    case WebExceptionStatus.SendFailure:
                    case WebExceptionStatus.ReceiveFailure:
                        return true;
                }
            }
            // A dropped connection while reading the body can surface as an IOException.
            var socket = error is IOException ? error.InnerException as SocketException : null;
            return socket != null && (socket.SocketErrorCode == SocketError.TimedOut ||
                socket.SocketErrorCode == SocketError.ConnectionAborted ||
                socket.SocketErrorCode == SocketError.ConnectionReset ||
                socket.SocketErrorCode == SocketError.NetworkReset);
        }

        // Only the GET is retried. Verified metadata fixes the size of any resumable payload.
        // Authentication, package checks, staging and installer launch remain outside.
        internal static byte[] FetchWithRetry(Func<byte[]> fetch, CancellationToken token,
            IProgress<int> retry, Action<TimeSpan> wait = null)
        {
            for (int attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    byte[] bytes = fetch();
                    token.ThrowIfCancellationRequested();
                    return bytes;
                }
                catch (Exception error)
                {
                    var web = error as WebException;
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        if (attempt >= RetryLimit || !TemporaryNetworkFailure(error)) throw;
                    }
                    finally
                    {
                        if (web != null && web.Response != null) web.Response.Close();
                    }
                }
                if (retry != null) retry.Report(attempt + 1);
                var delay = TimeSpan.FromSeconds(1 << attempt);
                if (wait == null) token.WaitHandle.WaitOne(delay);
                else wait(delay);
            }
        }

        private const string Repository="/Q1NM0/ace-mode-switch/releases/";
        private const string AssetRoot="/github-production-release-asset/1499013706/";
        internal static Uri Mirror(string name)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(name,
                @"\A(?:(?:latest|share|rules|launchers|profiles)\.txt|ACE-Mode-Switch-[0-9]+\.[0-9]+\.[0-9]+-x64\.(?:exe|msi))\z"))
                throw new InvalidDataException("未知下载文件。");
            return new Uri("https://github.com"+Repository+"latest/download/"+name);
        }
        internal static Uri Redirect(Uri from,string location)
        {
            Uri next;
            if(from.Host!="github.com" || !from.AbsolutePath.StartsWith(Repository,StringComparison.Ordinal) ||
                String.IsNullOrEmpty(location) || location.Length>8192 || !Uri.TryCreate(from,location,out next) ||
                next.Scheme!="https" || !next.IsDefaultPort || next.UserInfo!="" || next.Fragment!="")
                throw new InvalidDataException("下载地址未通过验证。");
            if(next.Host=="github.com" && next.Query=="" &&
                next.AbsolutePath.StartsWith(Repository+"download/",StringComparison.Ordinal) &&
                System.Text.RegularExpressions.Regex.IsMatch(next.AbsolutePath.Substring(Repository.Length),
                    @"\Adownload/v[0-9]+\.[0-9]+\.[0-9]+/"+
                    System.Text.RegularExpressions.Regex.Escape(Path.GetFileName(from.AbsolutePath))+@"\z")) return next;
            if(next.Host=="release-assets.githubusercontent.com" &&
                next.AbsolutePath.StartsWith(AssetRoot,StringComparison.Ordinal)) return next;
            throw new InvalidDataException("备用下载地址未通过验证。");
        }

        internal static void AcceptBody(MemoryStream buffer,Stream input,int status,string range,long length,
            int total,CancellationToken token,IProgress<int> progress)
        {
            token.ThrowIfCancellationRequested();
            if(status==206)
            {
                string expected=String.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "bytes {0}-{1}/{2}",buffer.Length,total-1,total);
                if(buffer.Length<=0 || range!=expected || length>=0 && length!=total-buffer.Length)
                    throw new InvalidDataException("续传位置或文件长度不匹配。");
            }
            else if(status==200 && String.IsNullOrEmpty(range) && (length<0 || length==total))
                buffer.SetLength(0); // This source did not honor Range.
            else throw new InvalidDataException("安装包长度不符。");
            buffer.Position=buffer.Length;
            byte[] chunk=new byte[16384];
            int read,last=-1;
            while((read=input.Read(chunk,0,chunk.Length))!=0)
            {
                token.ThrowIfCancellationRequested();
                if(read>total-buffer.Length) throw new InvalidDataException("安装包超过限定大小。");
                buffer.Write(chunk,0,read);
                int value=(int)(100L*buffer.Length/total);
                if(progress!=null && last!=value) { last=value; progress.Report(value); }
            }
            token.ThrowIfCancellationRequested();
            if(buffer.Length!=total) throw new WebException("下载中断。",WebExceptionStatus.ConnectionClosed);
        }

        // Only the fixed GitHub release endpoint can redirect to an asset. No credentials or cookies.
        private static byte[] Fetch(Uri address,int max,int seconds,CancellationToken token,
            IProgress<int> progress,MemoryStream partial=null)
        {
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(seconds*1000);
                for(int hop=0;hop<=3;hop++)
                {
                    token.ThrowIfCancellationRequested();
                    var request=(HttpWebRequest)WebRequest.Create(address);
                    request.AllowAutoRedirect=false;
                    request.UseDefaultCredentials=false;
                    request.Credentials=null;
                    request.CookieContainer=null;
                    request.UserAgent="AceModeSwitch-Update";
                    request.AutomaticDecompression=DecompressionMethods.None;
                    request.Timeout=request.ReadWriteTimeout=seconds*1000;
                    request.CachePolicy=new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
                    request.Headers[HttpRequestHeader.CacheControl]="no-cache";
                    if(partial!=null && partial.Length>0) request.AddRange(partial.Length);
                    using(deadline.Token.Register(request.Abort))
                    try
                    {
                        using(var response=(HttpWebResponse)request.GetResponse())
                        {
                            int code=(int)response.StatusCode;
                            if(response.ResponseUri!=address) throw new InvalidDataException("下载地址已变化。");
                            if(code==301 || code==302 || code==303 || code==307 || code==308)
                            {
                                address=Redirect(address,response.Headers["Location"]);
                                continue;
                            }
                            if(response.ContentLength==0 || response.ContentLength>max ||
                                !String.IsNullOrEmpty(response.ContentEncoding) && response.ContentEncoding!="identity")
                                throw new InvalidDataException("更新站没有返回预期文件。");
                            using(var body=response.GetResponseStream())
                            {
                                if(partial!=null)
                                {
                                    AcceptBody(partial,body,code,response.Headers["Content-Range"],
                                        response.ContentLength,max,deadline.Token,progress);
                                    return partial.ToArray();
                                }
                                if(code!=200) throw new InvalidDataException("更新站没有返回预期清单。");
                                using(var output=new MemoryStream())
                                {
                                    CopyBounded(body,output,max,deadline.Token,null);
                                    if(response.ContentLength>=0 && output.Length!=response.ContentLength)
                                        throw new WebException("清单下载中断。",WebExceptionStatus.ConnectionClosed);
                                    return output.ToArray();
                                }
                            }
                        }
                    }
                    catch(Exception error)
                    {
                        var web=error as WebException;
                        if(deadline.IsCancellationRequested && (error is OperationCanceledException ||
                            error is IOException && !(error is InvalidDataException) || error is ObjectDisposedException ||
                            web!=null && web.Status==WebExceptionStatus.RequestCanceled))
                            throw new TimeoutException("更新请求超时。",error);
                        throw;
                    }
                }
                throw new InvalidDataException("备用下载重定向过多。");
            }
        }

        internal static byte[] ReadDocument(string name,int limit,CancellationToken token,IProgress<int> retry,
            bool mirrorOnly=false)
        {
            var backup=Mirror(name);
            int attempt=0;
            return FetchWithRetry(()=>Fetch(mirrorOnly || attempt++==1 ? backup : new Uri(Address,name),
                limit,12,token,null),token,retry);
        }

        internal static void CopyBounded(Stream input, Stream target, int limit, CancellationToken token, IProgress<int> progress)
        {
            byte[] buffer = new byte[16384];
            int used = 0, last = -1, count;
            while ((count = input.Read(buffer,0,buffer.Length)) != 0)
            {
                token.ThrowIfCancellationRequested();
                if (count > limit-used) throw new InvalidDataException("下载文件超过限定大小。");
                target.Write(buffer,0,count);
                used += count;
                int value = (int)(100L*used/limit);
                if (progress != null && value != last) { last = value; progress.Report(value); }
            }
            token.ThrowIfCancellationRequested();
        }

        internal static byte[] FetchRules(int limit,CancellationToken token,IProgress<int> retry)
        { return ReadDocument("rules.txt",limit,token,retry); }

        internal static byte[] FetchLaunchers(int limit,CancellationToken token,IProgress<int> retry)
        { return ReadDocument("launchers.txt",limit,token,retry); }

        internal static byte[] FetchProfiles(int limit,CancellationToken token,IProgress<int> retry)
        { return ReadDocument("profiles.txt",limit,token,retry); }

        internal static ReleaseInfo Check(CancellationToken token)
        { return CheckWithRetry(token,null); }

        internal static ReleaseInfo CheckWithRetry(CancellationToken token,IProgress<int> retry)
        {
            var info=UpdateFeed.Verify(ReadDocument("latest.txt",UpdateFeed.ManifestLimit,token,retry),FeedKey.Xml);
            token.ThrowIfCancellationRequested();
            return info;
        }
        internal static byte[] Download(ReleaseInfo info,CancellationToken token,IProgress<int> progress)
        { return DownloadWithRetry(info,token,progress,null); }

        // Partial payloads are never executable or trusted. Only a fully verified payload can be staged.
        private static string ResumePath(ReleaseInfo info)
        {
            try
            {
                if(!InstallLocation.IsInstalled) return null;
                string folder=Path.Combine(InstallLocation.DataFolder,"Updates");
                for(var dir=new DirectoryInfo(folder).Parent;dir!=null;dir=dir.Parent) CheckPath(dir.FullName);
                if(Directory.Exists(folder)) CheckPath(folder);
                using(var identity=System.Security.Principal.WindowsIdentity.GetCurrent())
                    return Path.Combine(folder,"ace-"+identity.User.Value+"-"+info.Sha256+".resume");
            }
            catch(Exception) { return null; }
        }
        internal static void LoadPrefix(string path,MemoryStream buffer,int max)
        {
            if(path==null) return;
            try
            {
                if(!File.Exists(path)) return;
                CheckPath(path);
                using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    if(file.Length<=0 || file.Length>=max) return;
                    CopyBounded(file,buffer,max-1,CancellationToken.None,null);
                }
            }
            catch(Exception) { buffer.SetLength(0); }
        }
        internal static void StorePrefix(string path,MemoryStream buffer)
        {
            if(path==null) return;
            string temp=null;
            try
            {
                string parent=Path.GetDirectoryName(path);
                if(!Directory.Exists(parent))
                {
                    if(buffer==null || buffer.Length==0) return;
                    CheckPath(Path.GetDirectoryName(parent));
                    Directory.CreateDirectory(parent);
                }
                CheckPath(parent);
                if(File.Exists(path)) CheckPath(path);
                if(buffer==null || buffer.Length==0)
                {
                    if(File.Exists(path)) File.Delete(path);
                    return;
                }
                string next=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                using(var file=new FileStream(next,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    temp=next;
                    buffer.WriteTo(file);
                    file.Flush(true);
                }
                if(File.Exists(path)) File.Replace(temp,path,null);
                else File.Move(temp,path);
                temp=null;
            }
            catch(Exception) { } // A read-only cache must not stop an in-memory download.
            finally { if(temp!=null) try { File.Delete(temp); } catch(Exception) {} }
        }
        internal static byte[] DownloadWithRetry(ReleaseInfo info,CancellationToken token,
            IProgress<int> progress,IProgress<int> retry,bool mirrorOnly=false)
        {
            token.ThrowIfCancellationRequested();
            int max=checked((int)info.Size);
            var backup=Mirror(info.FileName);
            var path=ResumePath(info);
            using(var partial=new MemoryStream())
            {
                LoadPrefix(path,partial,max);
                bool pending=false;
                try
                {
                    int attempt=0;
                    var bytes=FetchWithRetry(delegate {
                        if(partial.Length==max) return partial.ToArray();
                        return Fetch(mirrorOnly || attempt++==1 ? backup : new Uri(Address,info.FileName),
                            max,60,token,progress,partial);
                    },token,retry);
                    using(var source=new MemoryStream(bytes,false)) UpdateFeed.VerifyPackage(source,info);
                    token.ThrowIfCancellationRequested();
                    return bytes;
                }
                catch(Exception e)
                {
                    pending=partial.Length>0 && partial.Length<max &&
                        (token.IsCancellationRequested || TemporaryNetworkFailure(e));
                    throw;
                }
                finally { StorePrefix(path,pending ? partial : null); }
            }
        }

        private static void CheckPath(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("更新路径包含重解析点。");
        }

        internal static string Stage(string folder, ReleaseInfo info, byte[] payload)
        {
            using (var check = new MemoryStream(payload,false)) UpdateFeed.VerifyPackage(check,info);
            CheckPath(folder);
            string cache = Path.Combine(folder,"Updates");
            Directory.CreateDirectory(cache);
            CheckPath(cache);
            string package = Path.Combine(cache,info.FileName);
            if (!File.Exists(package))
            {
                string pending = Path.Combine(cache,Guid.NewGuid().ToString("N") + ".partial");
                bool created = false;
                try
                {
                    using (var file = new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        created = true;
                        file.Write(payload,0,payload.Length);
                        file.Flush(true);
                    }
                    File.Move(pending,package);
                    created = false;
                }
                finally { if (created) File.Delete(pending); }
            }
            CheckPath(package);
            using (var read = File.OpenRead(package)) UpdateFeed.VerifyPackage(read,info);
            return package;
        }

        // Only called by the final, explicit user confirmation. Show full MSI UI.
        internal static void StartInstallation(ReleaseInfo info, byte[] payload)
        {
            if (!info.IsNewer(Current)) throw new InvalidOperationException("只能安装更高版本。");
            if (!InstallLocation.IsInstalled)
                throw new InvalidOperationException("请从开始菜单运行已安装的程序。");
            var folder = InstallLocation.DataFolder;
            for (var part = new DirectoryInfo(folder); part != null; part = part.Parent) CheckPath(part.FullName);
            string package = Stage(folder,info,payload);
            using (var locked = new FileStream(package,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                UpdateFeed.VerifyPackage(locked,info);
                using (var installer = Process.Start(new ProcessStartInfo {
                    FileName = Path.Combine(Environment.SystemDirectory,"msiexec.exe"),
                    Arguments = "/i \"" + package + "\" /norestart",
                    WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false
                }))
                    if (installer == null) throw new IOException("无法启动 Windows Installer。");
            }
        }
    }
}
