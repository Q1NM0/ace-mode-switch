using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace LocalAceSwitch
{
    // The non-elevated helper owns the launch callback. Its elevated child
    // receives only the selected game's opaque ID and a one-use rendezvous ID.
    internal static class LoginBridge
    {
        private const string Switch="--login-stretch";
        private const string Prefix="LocalAceSwitch.Login.";
        private const int Handshake=3000, Approval=120000, Receipt=60000;
        private static readonly byte[] Ready={1}, Start={2}, Done={3}, Failed={4}, Ack={5};
        private static readonly string MainPath=Path.Combine(InstallLocation.Folder,"AceModeSwitch.exe");

        private static bool Hex(string value)
        {
            if(value==null || value.Length!=32) return false;
            foreach(char c in value) if(!((c>='0' && c<='9') || (c>='a' && c<='f'))) return false;
            return true;
        }
        private static bool Game(string id) { return id=="china" || Hex(id); }
        internal static bool Valid(string[] args)
        {
            return args!=null && args.Length==3 && args[0]==Switch && Game(args[1]) && Hex(args[2]);
        }
        internal static string Nonce()
        {
            byte[] bytes=new byte[16];
            using(var random=RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
        }
        private static byte[] Hello(string id,string nonce)
        {
            return Encoding.ASCII.GetBytes("V1:"+id+":"+nonce);
        }
        private static InvalidOperationException Rejected()
        {
            return new InvalidOperationException("无法确认本次登录助手的身份或请求，已暂停启动。");
        }

        // Only fixed-size messages are exchanged. No filenames, commands,
        // serialized objects, error strings or peer-provided sizes are consumed.
        internal abstract class Wire : IDisposable
        {
            internal abstract void Send(byte[] frame);
            internal abstract void Expect(byte[] frame,int timeout);
            internal abstract void CheckAlive();
            public abstract void Dispose();
        }

        internal static void Serve(Wire io,string id,string nonce,Action launch)
        {
            io.Expect(Hello(id,nonce),Handshake);
            io.Send(Ready);
            io.Expect(Start,Approval);
            io.CheckAlive();
            try { launch(); }
            catch
            {
                try { io.Send(Failed); } catch(Exception) { }
                throw;
            }
            io.Send(Done);
            // Keep the helper alive until its final receipt has been consumed.
            try { io.Expect(Ack,Handshake); } catch(Exception) { }
        }

        private sealed class Ticket
        {
            private Wire pending;
            private readonly Stopwatch elapsed=Stopwatch.StartNew();
            internal Ticket(Wire io) { pending=io; }
            internal void CheckPending()
            {
                var io=Volatile.Read(ref pending);
                // Leave room for the display transition and the full 15 s confirmation.
                if(io==null || elapsed.ElapsedMilliseconds>Approval-30000)
                    throw new InvalidOperationException("登录请求已过期，本次未开启拉伸。");
                io.CheckAlive();
            }
            internal void Confirm()
            {
                using(var io=Interlocked.Exchange(ref pending,null))
                {
                    if(io==null) throw new InvalidOperationException("本次登录请求已取消或已处理。");
                    try
                    {
                        io.CheckAlive();
                        io.Send(Start);
                        io.Expect(Done,Receipt);
                        // Once Done arrived, an already exited helper cannot
                        // turn its successful launch into a failed one.
                        try { io.Send(Ack); } catch(Exception) { }
                    }
                    catch(Exception e)
                    {
                        throw new InvalidOperationException("登录助手未确认游戏启动成功，请恢复画面后再试。",e);
                    }
                }
            }
            internal void Close()
            {
                var io=Interlocked.Exchange(ref pending,null);
                if(io!=null) io.Dispose();
            }
        }

        internal static void CheckPending(Action confirmation)
        {
            var ticket=confirmation==null ? null : confirmation.Target as Ticket;
            if(ticket==null) throw Rejected();
            ticket.CheckPending();
        }

        internal static void Cancel(Action confirmation)
        {
            var ticket=confirmation==null ? null : confirmation.Target as Ticket;
            if(ticket!=null) ticket.Close();
        }
        internal static Action Authorize(Wire io,string id,string nonce)
        {
            try
            {
                io.Send(Hello(id,nonce));
                io.Expect(Ready,Handshake);
                return new Ticket(io).Confirm;
            }
            catch { io.Dispose(); throw; }
        }

        internal static bool Request(string id,Action launch)
        {
            if(!Game(id) || launch==null) throw Rejected();
            string nonce=Nonce();
            using(var self=Process.GetCurrentProcess())
            using(var identity=WindowsIdentity.GetCurrent())
            {
                if(!InstallLocation.IsInstalled || !Matches(self.Handle,InstallLocation.Helper) ||
                    Elevated(identity.Token) || self.SessionId==0 || identity.User==null) throw Rejected();
                var acl=new PipeSecurity();
                acl.SetAccessRuleProtection(true,false);
                acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
                    PipeAccessRights.FullControl,AccessControlType.Deny));
                acl.AddAccessRule(new PipeAccessRule(identity.User,PipeAccessRights.FullControl,AccessControlType.Allow));
                using(var pipe=new NamedPipeServerStream(Prefix+nonce,PipeDirection.InOut,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous,256,256,acl))
                {
                    Process child;
                    try
                    {
                        using(var file=new FileStream(MainPath,FileMode.Open,FileAccess.Read,FileShare.Read))
                        {
                            if((File.GetAttributes(MainPath)&FileAttributes.ReparsePoint)!=0) throw Rejected();
                            child=Process.Start(new ProcessStartInfo(MainPath,Switch+" "+id+" "+nonce) {
                                UseShellExecute=true,Verb="runas",WorkingDirectory=InstallLocation.Folder });
                        }
                    }
                    catch(Win32Exception e) { if(e.NativeErrorCode==1223) return false; throw; }
                    if(child==null) return false;
                    using(child)
                    using(var io=new PipeWire(pipe,child.Handle))
                    {
                        try
                        {
                            io.Wait(pipe.WaitForConnectionAsync(),15000);
                            uint pid,session;
                            if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid) || pid!=child.Id ||
                                !ProcessIdToSessionId(pid,out session) || session!=self.SessionId) throw Rejected();
                            Serve(io,id,nonce,launch);
                            return true;
                        }
                        catch(Disconnected) { return false; }
                    }
                }
            }
        }

        internal static Action Connect(string[] args)
        {
            if(!Valid(args)) return null;
            using(var self=Process.GetCurrentProcess())
            using(var identity=WindowsIdentity.GetCurrent())
            {
                if(!InstallLocation.IsInstalled || !Matches(self.Handle,MainPath) || !Elevated(identity.Token) ||
                    self.SessionId==0 || identity.User==null) throw Rejected();
                // An elevated client must never lend an impersonation token to the server.
                var pipe=new NamedPipeClientStream(".",Prefix+args[2],PipeDirection.InOut,
                    PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
                IntPtr helper=IntPtr.Zero;
                try
                {
                    pipe.Connect(1200);
                    uint pid,session;
                    if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid) || pid==0 ||
                        !ProcessIdToSessionId(pid,out session) || session!=self.SessionId) throw Rejected();
                    helper=OpenProcess(0x101000,false,pid); // SYNCHRONIZE | QUERY_LIMITED_INFORMATION
                    IntPtr token;
                    if(helper==IntPtr.Zero || !Matches(helper,InstallLocation.Helper) ||
                        !OpenProcessToken(helper,8,out token)) throw Rejected();
                    try
                    {
                        using(var parent=new WindowsIdentity(token))
                            if(!identity.User.Equals(parent.User) || Elevated(token)) throw Rejected();
                    }
                    finally { CloseHandle(token); }
                    var io=new PipeWire(pipe,helper,true);
                    helper=IntPtr.Zero; // ownership transfers to the ticket, including on handshake failure
                    return Authorize(io,args[1],args[2]);
                }
                catch(Exception e)
                {
                    pipe.Dispose();
                    if(helper!=IntPtr.Zero) CloseHandle(helper);
                    throw new InvalidOperationException("登录助手已退出或身份核验失败，本次不启动游戏。",e);
                }
            }
        }

        private sealed class Disconnected : Exception
        {
            internal Disconnected() : base("登录确认已超时或对方已退出。") { }
        }
        private sealed class PipeWire : Wire
        {
            private readonly PipeStream pipe;
            private readonly bool owned;
            private IntPtr peer;
            internal PipeWire(PipeStream stream,IntPtr process,bool own=false)
            {
                pipe=stream; peer=process; owned=own;
            }
            internal override void CheckAlive()
            {
                if(peer==IntPtr.Zero || WaitForSingleObject(peer,0)!=258) throw new Disconnected();
            }
            internal void Wait(Task task,int timeout)
            {
                var watch=Stopwatch.StartNew();
                try
                {
                    while(!task.IsCompleted)
                    {
                        CheckAlive();
                        long remaining=timeout-watch.ElapsedMilliseconds;
                        if(remaining<=0) throw new Disconnected();
                        task.Wait((int)Math.Min(remaining,100));
                    }
                    task.GetAwaiter().GetResult();
                }
                catch(AggregateException) { throw new Disconnected(); }
                catch(IOException) { throw new Disconnected(); }
            }
            internal override void Expect(byte[] frame,int timeout)
            {
                var watch=Stopwatch.StartNew();
                var bytes=new byte[frame.Length];
                for(int i=0;i<bytes.Length;)
                {
                    if(watch.ElapsedMilliseconds>=timeout) throw new Disconnected();
                    var read=pipe.ReadAsync(bytes,i,bytes.Length-i);
                    Wait(read,timeout-(int)watch.ElapsedMilliseconds);
                    if(read.Result==0) throw new Disconnected();
                    i+=read.Result;
                }
                if(watch.ElapsedMilliseconds>=timeout) throw new Disconnected();
                for(int i=0;i<bytes.Length;i++) if(bytes[i]!=frame[i]) throw Rejected();
            }
            internal override void Send(byte[] frame)
            {
                CheckAlive();
                Wait(pipe.WriteAsync(frame,0,frame.Length),Handshake);
            }
            public override void Dispose()
            {
                var handle=Interlocked.Exchange(ref peer,IntPtr.Zero);
                try { pipe.Dispose(); }
                finally { if(owned && handle!=IntPtr.Zero) CloseHandle(handle); }
            }
        }

        private static bool Matches(IntPtr process,string expected)
        {
            var image=new StringBuilder(1024);
            int length=image.Capacity;
            return QueryFullProcessImageName(process,0,image,ref length) &&
                String.Equals(image.ToString(),expected,StringComparison.OrdinalIgnoreCase);
        }
        private static bool Elevated(IntPtr token)
        {
            int elevation,size;
            if(!GetTokenInformation(token,20,out elevation,sizeof(int),out size) || size!=sizeof(int)) throw Rejected();
            return elevation!=0;
        }
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out uint id);
        [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint id);
        [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint pid,out uint id);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access,bool inherit,uint pid);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle,uint timeout);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process,int flags,StringBuilder name,ref int size);
        [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(IntPtr process,int rights,out IntPtr token);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(IntPtr token,int kind,out int value,int size,out int returned);
    }
}
