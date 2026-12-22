using System;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace LocalAceSwitch
{
    // Both kernel objects are confined to this logon session and account.
    // Only distinct activation and recovery prompts are sent. There is no message payload.
    internal sealed class SingleInstance : IDisposable
    {
        private readonly string scope;
        private readonly object lifecycle = new object();
        private Mutex gate;
        private Semaphore wake, recovery;
        private ManualResetEvent stop;
        private Thread listener;
        private bool attempted;
        private volatile bool disposed;

        internal SingleInstance() { scope = "Desktop"; }

        // Tests cannot accidentally signal a running copy of the application.
        internal SingleInstance(Guid testId) { scope = "Test." + testId.ToString("N"); }

        private static bool EnterGate(Mutex mutex)
        {
            try { return mutex.WaitOne(2000); }
            catch (AbandonedMutexException) { return true; }
        }

        private static bool PrivateTo(NativeObjectSecurity acl, SecurityIdentifier user)
        {
            if (!user.Equals(acl.GetOwner(typeof(SecurityIdentifier)))) return false;
            foreach (AccessRule rule in acl.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !user.Equals(rule.IdentityReference))
                    return false;
            return true;
        }

        internal bool TryEnter(Action activate) { return TryEnter(activate,activate,false); }
        internal bool TryEnter(Action activate,Action promptRecovery,bool requestRecovery)
        {
            if(promptRecovery==null) throw new ArgumentNullException("promptRecovery");
            if (activate == null) throw new ArgumentNullException("activate");
            lock (lifecycle)
            {
                if (disposed) throw new ObjectDisposedException("SingleInstance");
                if (attempted) throw new InvalidOperationException("已完成启动检查。");
                attempted = true;
                bool held = false, primary = false;
                try
                {
                    SecurityIdentifier user;
                    using (var self = WindowsIdentity.GetCurrent()) user = self.User;
                    string prefix = @"Local\LocalAceSwitch." + scope + "." + user.Value;
                    var gateAcl = new MutexSecurity();
                    gateAcl.SetOwner(user);
                    gateAcl.SetAccessRuleProtection(true,false);
                    gateAcl.AddAccessRule(new MutexAccessRule(user,MutexRights.FullControl,AccessControlType.Allow));
                    var wakeAcl = new SemaphoreSecurity();
                    wakeAcl.SetOwner(user);
                    wakeAcl.SetAccessRuleProtection(true,false);
                    wakeAcl.AddAccessRule(new SemaphoreAccessRule(user,SemaphoreRights.FullControl,AccessControlType.Allow));

                    // Creating an initially owned mutex serializes first launch with
                    // publication of the listener. Keep this handle, not ownership,
                    // until shutdown, so Dispose may run on any thread.
                    bool freshGate;
                    gate = new Mutex(true,prefix + ".Gate",out freshGate,gateAcl);
                    held = freshGate;
                    if (!freshGate)
                    {
                        if (!PrivateTo(gate.GetAccessControl(),user)) return true;
                        held = EnterGate(gate);
                        if (!held) return true;
                    }
                    bool created;
                    wake = new Semaphore(0,64,prefix + ".Wake",out created,wakeAcl);
                    if (!created)
                    {
                        // A wake object without the matching gate is unrelated.
                        if (freshGate || !PrivateTo(wake.GetAccessControl(),user)) return true;
                        Semaphore signal=wake;
                        if(requestRecovery)
                        {
                            try
                            {
                                recovery=Semaphore.OpenExisting(prefix+".Recovery",SemaphoreRights.ReadPermissions|SemaphoreRights.Modify);
                                if(PrivateTo(recovery.GetAccessControl(),user)) signal=recovery;
                            }
                            catch(Exception) { } // A pre-4.30 owner can only show the window.
                        }
                        try { signal.Release(); }
                        catch (SemaphoreFullException) { } // Activation is already queued.
                        return false;
                    }
                    bool newSignal;
                    recovery=new Semaphore(0,1,prefix+".Recovery",out newSignal,wakeAcl);
                    if(!newSignal) { recovery.Dispose(); recovery=null; }
                    stop = new ManualResetEvent(false);
                    listener = new Thread(new ThreadStart(delegate { Listen(activate,promptRecovery); }))
                    {
                        IsBackground = true, Name = "ACE window activation"
                    };
                    listener.Start();
                    primary = true;
                    return true;
                }
                catch (Exception)
                {
                    // A name collision, access failure or missing OS capability
                    // must not strand the user without a usable window.
                    return true;
                }
                finally
                {
                    if (!primary)
                    {
                        if (recovery!=null) recovery.Dispose();
                        if (wake != null) wake.Dispose();
                        if (stop != null) stop.Dispose();
                        listener = null;
                    }
                    if (held) gate.ReleaseMutex();
                    if (!primary && gate != null) gate.Dispose();
                }
            }
        }

        private void Listen(Action activate,Action promptRecovery)
        {
            var handles = recovery==null ? new WaitHandle[] { stop,wake } : new WaitHandle[] { stop,wake,recovery };
            try
            {
                while (!disposed)
                {
                    int index=WaitHandle.WaitAny(handles);
                    if(index==0 || disposed) return;
                    try { if(index==2) promptRecovery(); else activate(); }
                    catch (Exception) { } // A closing dispatcher must not terminate the process.
                }
            }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            lock (lifecycle)
            {
                if (disposed) return;
                disposed = true;
                if (listener == null) return;
            }
            bool held = false;
            try
            {
                held = EnterGate(gate);
                stop.Set();
                if (listener != Thread.CurrentThread) listener.Join(1000);
            }
            finally
            {
                if(recovery!=null) recovery.Dispose();
                wake.Dispose();
                stop.Dispose();
                if (held) gate.ReleaseMutex();
                gate.Dispose();
            }
        }
    }
}
