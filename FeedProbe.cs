using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace LocalAceSwitch
{
    // Read-only online check. Never starts an installer.
    internal static class FeedProbe
    {
        private static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            catch (OperationCanceledException) { return; }
            throw new Exception("Expected a rejected operation");
        }

        internal static int Main(string[] args)
        {
            try
            {
                bool online = args.Length > 0 && args[0] == "--online";
                if (!online && args.Length != 1) throw new Exception("Pass a feed folder or --online [MSI]");
                var token = CancellationToken.None;
                var info = online ? UpdateClient.Check(token) :
                    UpdateFeed.Verify(File.ReadAllBytes(Path.Combine(args[0],"latest.txt")),FeedKey.Xml);
                if (info.IsNewer(UpdateClient.Current) || info.Version.ToString(3) != UpdateClient.Current.ToString(3)
                    || !info.IsNewer(new Version(4,30,0,0))) throw new Exception("Wrong release version");
                byte[] data = online ? UpdateClient.Download(info,token,null) :
                    File.ReadAllBytes(Path.Combine(args[0],info.FileName));
                if (online && args.Length == 2 && !File.ReadAllBytes(args[1]).SequenceEqual(data))
                    throw new Exception("Local MSI differs from downloaded MSI");
                using (var stream = new MemoryStream(data,false)) UpdateFeed.VerifyPackage(stream,info);
                Console.WriteLine("PASS {0} {1} bytes={2} SHA256={3}",online ? UpdateClient.Address.AbsoluteUri : "local",info.Version,info.Size,info.Sha256);
                Console.WriteLine(info.Notes);
                Reject(() => UpdateClient.CopyBounded(new MemoryStream(data),Stream.Null,data.Length-1,token,null));
                Reject(() => UpdateClient.CopyBounded(new MemoryStream(data),Stream.Null,data.Length,new CancellationToken(true),null));
                Reject(() => UpdateClient.Check(new CancellationToken(true)));
                Reject(() => UpdateClient.Download(info,new CancellationToken(true),null));
                if (!online)
                {
                    string test = Directory.CreateDirectory("probe-" + Guid.NewGuid().ToString("N")).FullName;
                    string msi = UpdateClient.Stage(test,info,data);
                    if (msi != UpdateClient.Stage(test,info,data)) throw new Exception("Cache mismatch");
                    File.WriteAllBytes(msi,new byte[]{ 1,2,3 });
                    Reject(() => UpdateClient.Stage(test,info,data));
                    File.Delete(msi);
                    Directory.Delete(Path.GetDirectoryName(msi));
                    data[0] ^= 1;
                    Reject(() => UpdateClient.Stage(test,info,data));
                    Directory.Delete(test);
                    Console.WriteLine("PASS staging, retry, invalid cache, tampered download");
                }
                Console.WriteLine("PASS transfer bounds and cancellation");
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
    }
}
