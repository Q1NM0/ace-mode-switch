using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Threading;

namespace LocalAceSwitch
{
    internal static class SingleInstanceTests
    {
        private static void Require(bool ok,string test)
        {
            if (!ok) throw new InvalidOperationException(test);
        }

        private static void LocalActivations()
        {
            var id = Guid.NewGuid();
            int received = 0;
            using (var signaled = new ManualResetEvent(false))
            using (var owner = new SingleInstance(id))
            {
                Require(owner.TryEnter(delegate {
                    int index = Interlocked.Increment(ref received);
                    if (index == 1) throw new InvalidOperationException("simulated dispatcher shutdown");
                    if (index == 8) signaled.Set();
                }),"Initial caller was rejected");
                using (var independent = new SingleInstance(Guid.NewGuid()))
                    Require(independent.TryEnter(delegate {}),"Independent scope was blocked");
                for (int i=0; i<8; i++)
                    using (var duplicate = new SingleInstance(id))
                        Require(!duplicate.TryEnter(delegate {}),"Duplicate on owner STA became primary");
                Require(signaled.WaitOne(5000) && received == 8,"Repeated or consecutive notifications lost");
                var close = new Thread(owner.Dispose);
                close.Start();
                Require(close.Join(4000),"Cross-thread disposal timed out");
                owner.Dispose();
            }
            using (var reopened = new SingleInstance(id))
                Require(reopened.TryEnter(delegate {}),"Cannot reopen after closing");
            Console.WriteLine("PASS same STA, independent scope, repeated activations, callback failure and reopen");
        }

        private static void ConcurrentLaunches()
        {
            const int count = 12;
            var id = Guid.NewGuid();
            var copies = new SingleInstance[count];
            var threads = new Thread[count];
            var problems = new Exception[count];
            int owners = 0, received = 0;
            using (var start = new ManualResetEvent(false))
            using (var ready = new CountdownEvent(count))
            using (var delivered = new ManualResetEvent(false))
            {
                try
                {
                    for (int i=0; i<count; i++)
                    {
                        int index = i;
                        copies[index] = new SingleInstance(id);
                        threads[index] = new Thread(new ThreadStart(delegate {
                            try
                            {
                                ready.Signal();
                                start.WaitOne();
                                if (copies[index].TryEnter(delegate {
                                    if (Interlocked.Increment(ref received) == count-1) delivered.Set();
                                })) Interlocked.Increment(ref owners);
                            }
                            catch (Exception e) { problems[index] = e; }
                        })) { IsBackground = true };
                        threads[index].Start();
                    }
                    Require(ready.Wait(5000),"Concurrent callers did not start");
                    start.Set();
                    foreach (Thread t in threads) Require(t.Join(5000),"Launch race timed out");
                    if (problems.Any(e => e != null)) throw problems.First(e => e != null);
                    Require(owners == 1,"Concurrent callers produced " + owners + " owners");
                    Require(delivered.WaitOne(5000) && received == count-1,"Startup race lost a pulse");
                }
                finally
                {
                    start.Set();
                    foreach (var copy in copies) if (copy != null) copy.Dispose();
                }
            }
        }

        private static void Peer(Guid id,string role)
        {
            // Only run the test harness itself. No installed program is launched.
            var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,role + " " + id.ToString("N"))
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var child = Process.Start(start))
            {
                Require(child.WaitForExit(10000),"Test peer did not finish");
                Require(child.ExitCode == 0,"Wrong cross-process election result: " + role + " (" + child.ExitCode + ")");
            }
        }

        private static void AcrossProcesses()
        {
            var id = Guid.NewGuid();
            using (var activated = new AutoResetEvent(false))
            using (var owner = new SingleInstance(id))
            {
                Require(owner.TryEnter(delegate { activated.Set(); }),"Parent could not own the test scope");
                for (int i=0; i<3; i++)
                {
                    Peer(id,"--notify");
                    Require(activated.WaitOne(5000),"Test child did not signal parent");
                }
            }
            Peer(id,"--open");
            // This peer exits normally without calling Dispose. All handles should
            // vanish with the process, rather than leaving a persistent lock.
            Peer(id,"--leave");
            using (var reopened = new SingleInstance(id))
                Require(reopened.TryEnter(delegate {}),"Exited child left a stale owner");
            Console.WriteLine("PASS cross-process activation, close, reopen and process-exit cleanup");
        }

        private static void RestoreRequests()
        {
            var id=Guid.NewGuid();
            using(var ordinary=new AutoResetEvent(false))
            using(var recovery=new AutoResetEvent(false))
            using(var owner=new SingleInstance(id))
            {
                Require(owner.TryEnter(()=>ordinary.Set(),()=>recovery.Set(),false),"owner");
                Peer(id,"--restore");
                Require(recovery.WaitOne(5000) && !ordinary.WaitOne(0),"separate restore notification");
                Peer(id,"--notify");
                Require(ordinary.WaitOne(5000) && !recovery.WaitOne(0),"ordinary activation cannot restore");
            }
            Console.WriteLine("PASS account-local shortcut opens recovery and normal launch stays separate");
        }

        private static void Collision()
        {
            var id = Guid.NewGuid();
            string prefix;
            using (var user = WindowsIdentity.GetCurrent())
                prefix = @"Local\LocalAceSwitch.Test." + id.ToString("N") + "." + user.User.Value;
            foreach (string suffix in new[] { ".Gate", ".Wake" })
                using (var foreign = new EventWaitHandle(false,EventResetMode.AutoReset,prefix+suffix))
                using (var copy = new SingleInstance(id))
                {
                    Require(copy.TryEnter(delegate {}),"Object name collision blocked startup");
                    Require(!foreign.WaitOne(0),"Unrelated event was signaled");
                }
            using (var foreign = new Semaphore(0,1,prefix+".Wake"))
            using (var copy = new SingleInstance(id))
            {
                Require(copy.TryEnter(delegate {}),"Orphan wake object blocked startup");
                Require(!foreign.WaitOne(0),"Unrelated semaphore was signaled");
            }
            using (var clean = new SingleInstance(id))
            using (var duplicate = new SingleInstance(id))
            {
                Require(clean.TryEnter(delegate {}),"Gate leaked after a name collision");
                Require(!duplicate.TryEnter(delegate {}),"Collision left singleton disabled");
            }
            Console.WriteLine("PASS safe fallback on conflicting and orphaned objects, with successful retry");
        }

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 0)
                {
                    Guid id;
                    if (args.Length != 2 || !Guid.TryParseExact(args[1],"N",out id)) return 2;
                    if (args[0] == "--leave") return new SingleInstance(id).TryEnter(delegate {}) ? 0 : 3;
                    if(args[0]=="--restore") using(var copy=new SingleInstance(id))
                        return copy.TryEnter(delegate {},delegate {},true) ? 5 : 0;
                    if (args[0] != "--open" && args[0] != "--notify") return 2;
                    using (var copy = new SingleInstance(id))
                        return copy.TryEnter(delegate {}) == (args[0] == "--open") ? 0 : 4;
                }
                LocalActivations();
                for (int i=0; i<5; i++) ConcurrentLaunches();
                Console.WriteLine("PASS 5 simultaneous elections with 12 callers each");
                AcrossProcesses(); RestoreRequests();
                Collision();
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
