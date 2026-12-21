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

        // Only the GET is retried. Every attempt gets a fresh request and buffer.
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

        // Runs on a worker thread. Abort covers both connection setup and body reads.
        private static byte[] Fetch(Uri address, int max, int seconds, CancellationToken token,
            IProgress<int> progress, bool exactSize = false)
        {
            token.ThrowIfCancellationRequested();
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.AllowAutoRedirect = false;
            request.UseDefaultCredentials = false;
            request.Credentials = null;
            request.CookieContainer = null;
            request.UserAgent = "AceModeSwitch-Update";
            request.AutomaticDecompression = DecompressionMethods.None;
            request.Timeout = request.ReadWriteTimeout = seconds * 1000;
            request.CachePolicy = new RequestCachePolicy(RequestCacheLevel.NoCacheNoStore);
            request.Headers[HttpRequestHeader.CacheControl] = "no-cache";
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (deadline.Token.Register(request.Abort))
            {
                deadline.CancelAfter(seconds * 1000);
                try
                {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if (response.StatusCode != HttpStatusCode.OK || response.ResponseUri != address ||
                            response.ContentLength == 0 || response.ContentLength > max ||
                            exactSize && response.ContentLength >= 0 && response.ContentLength != max ||
                            !String.IsNullOrEmpty(response.ContentEncoding) && response.ContentEncoding != "identity")
                            throw new InvalidDataException("更新站没有返回预期文件。");
                        using (var body = response.GetResponseStream())
                        using (var output = new MemoryStream())
                        {
                            CopyBounded(body,output,max,deadline.Token,progress);
                            if (response.ContentLength >= 0 && output.Length != response.ContentLength)
                                throw new InvalidDataException("下载不完整。");
                            return output.ToArray();
                        }
                    }
                }
                catch (Exception error)
                {
                    // Don't reclassify a bad response or TLS failure when a timer races it.
                    var web = error as WebException;
                    if (deadline.IsCancellationRequested && (error is OperationCanceledException ||
                        error is IOException || error is ObjectDisposedException ||
                        web != null && web.Status == WebExceptionStatus.RequestCanceled))
                        throw new TimeoutException("更新请求超时。",error);
                    throw;
                }
            }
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

        internal static byte[] FetchRules(int limit, CancellationToken token, IProgress<int> retry)
        {
            var address = new Uri(Address,"rules.txt");
            return FetchWithRetry(() => Fetch(address,limit,12,token,null),token,retry);
        }

        internal static byte[] FetchLaunchers(int limit, CancellationToken token, IProgress<int> retry)
        {
            var address = new Uri(Address,"launchers.txt");
            return FetchWithRetry(() => Fetch(address,limit,12,token,null),token,retry);
        }

        internal static byte[] FetchProfiles(int limit, CancellationToken token, IProgress<int> retry)
        {
            var address = new Uri(Address,"profiles.txt");
            return FetchWithRetry(() => Fetch(address,limit,12,token,null),token,retry);
        }

        internal static ReleaseInfo Check(CancellationToken token)
        {
            return CheckWithRetry(token,null);
        }

        internal static ReleaseInfo CheckWithRetry(CancellationToken token, IProgress<int> retry)
        {
            byte[] bytes = FetchWithRetry(() => Fetch(Address,UpdateFeed.ManifestLimit,12,token,null),token,retry);
            var info = UpdateFeed.Verify(bytes,FeedKey.Xml);
            token.ThrowIfCancellationRequested();
            return info;
        }

        internal static byte[] Download(ReleaseInfo info, CancellationToken token, IProgress<int> progress)
        {
            return DownloadWithRetry(info,token,progress,null);
        }

        internal static byte[] DownloadWithRetry(ReleaseInfo info, CancellationToken token,
            IProgress<int> progress, IProgress<int> retry)
        {
            // The signed file name follows a closed format and cannot specify a URL.
            var address = new Uri(Address,info.FileName);
            byte[] bytes = FetchWithRetry(() => Fetch(address,checked((int)info.Size),60,token,progress,true),token,retry);
            using (var source = new MemoryStream(bytes,false)) UpdateFeed.VerifyPackage(source,info);
            token.ThrowIfCancellationRequested();
            return bytes;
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
