using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace LocalAceSwitch
{
    internal static class LoginBridgeTests
    {
        private const string Id="0123456789abcdeffedcba9876543210";
        private const string Nonce="abcdef0123456789abcdef0123456789";
        private static readonly byte[] Hello=Encoding.ASCII.GetBytes("V1:"+Id+":"+Nonce);
        private static void Check(bool ok)
        {
            if(!ok) throw new Exception("Login handoff assertion failed");
        }
        private static void Reject(Action action)
        {
            try { action(); }
            catch(InvalidOperationException) { return; }
            catch(IOException) { return; }
            throw new Exception("Unsafe request accepted");
        }

        // Script both endpoints in memory. No processes, pipes, UI or elevation.
        private sealed class Mock : LoginBridge.Wire
        {
            private readonly Queue<byte[]> frames;
            internal readonly List<byte[]> Sent=new List<byte[]>();
            internal bool Exited,Disposed;
            internal Mock(params byte[][] input) { frames=new Queue<byte[]>(input); }
            internal override void CheckAlive() { if(Exited || Disposed) throw new IOException(); }
            internal override void Send(byte[] frame)
            {
                CheckAlive();
                Sent.Add((byte[])frame.Clone());
            }
            internal override void Expect(byte[] frame,int timeout)
            {
                Check(!Disposed && timeout>0 && timeout<=120000);
                if(frames.Count==0 || !frames.Dequeue().SequenceEqual(frame)) throw new IOException();
            }
            public override void Dispose() { Check(!Disposed); Disposed=true; }
        }
        private static byte[] Frame(byte value) { return new[]{value}; }

        internal static void Main()
        {
            const string flag="--login-stretch";
            string nonce=LoginBridge.Nonce();
            Check(nonce!=LoginBridge.Nonce() && LoginBridge.Valid(new[]{flag,"china",nonce}));
            Check(LoginBridge.Valid(new[]{flag,Id,Nonce}));
            foreach(string invalid in new[] { null,""," ",Id.ToUpperInvariant(),Id.Substring(1),Id+"0",
                "China","china ","china\r\n","--help","..\\app.exe","a\" --other","a\0",new string('ａ',32) })
            {
                Check(!LoginBridge.Valid(new[]{flag,invalid,Nonce}));
                Check(!LoginBridge.Valid(new[]{flag,Id,invalid}));
            }
            Check(!LoginBridge.Valid(null) && !LoginBridge.Valid(new[]{flag,Id}) &&
                !LoginBridge.Valid(new[]{flag,Id,Nonce,"extra"}) && !LoginBridge.Valid(new[]{"other",Id,Nonce}));

            int calls=0;
            var helper=new Mock(Hello,Frame(2),Frame(5));
            LoginBridge.Serve(helper,Id,Nonce,()=>calls++);
            Check(calls==1 && helper.Sent.Count==2 && helper.Sent[0][0]==1 && helper.Sent[1][0]==3);
            var client=new Mock(helper.Sent.ToArray());
            var ticket=LoginBridge.Authorize(client,Id,Nonce);
            LoginBridge.CheckPending(ticket);
            Reject(()=>LoginBridge.CheckPending(()=>calls++));
            Check(client.Sent.Count==1 && client.Sent[0].SequenceEqual(Hello) && !client.Disposed);
            ticket();
            Check(client.Disposed && client.Sent.Count==3 && client.Sent[1][0]==2 && client.Sent[2][0]==5);
            Reject(ticket);
            Reject(()=>LoginBridge.CheckPending(ticket));
            LoginBridge.Cancel(ticket);
            LoginBridge.Cancel(null);

            var cancel=new Mock(Frame(1));
            var expired=LoginBridge.Authorize(cancel,Id,Nonce);
            cancel.Exited=true;
            Reject(()=>LoginBridge.CheckPending(expired));
            LoginBridge.Cancel(expired);
            Reject(()=>LoginBridge.CheckPending(expired));
            LoginBridge.Cancel(expired);
            Reject(expired);
            Check(cancel.Disposed && cancel.Sent.Count==1);
            var bad=new Mock(Frame(3));
            Reject(()=>LoginBridge.Authorize(bad,Id,Nonce));
            Check(bad.Disposed);
            var exited=new Mock(Frame(1));
            var lost=LoginBridge.Authorize(exited,Id,Nonce);
            exited.Exited=true;
            Reject(lost);
            Check(exited.Disposed && exited.Sent.Count==1);
            foreach(var invalid in new[]{new Mock(),new Mock(Hello),new Mock(Hello,Frame(4)),
                new Mock(Hello,Frame(2)){Exited=true},new Mock(Encoding.ASCII.GetBytes("V1:china:"+Nonce)),
                new Mock(Encoding.ASCII.GetBytes("V1:"+Id+":"+Id))})
                Reject(()=>LoginBridge.Serve(invalid,Id,Nonce,()=>calls++));
            Check(calls==1);

            var failure=new Mock(Hello,Frame(2));
            Reject(()=>LoginBridge.Serve(failure,Id,Nonce,()=>{ calls++; throw new InvalidOperationException(); }));
            Check(calls==2 && failure.Sent.Count==2 && failure.Sent[1][0]==4);
            foreach(var failed in new[]{new Mock(Frame(1),Frame(4)),new Mock(Frame(1))})
            {
                var confirm=LoginBridge.Authorize(failed,Id,Nonce);
                Reject(confirm);
                Reject(confirm);
                Check(failed.Disposed && failed.Sent.Count==2);
            }
            Console.WriteLine("PASS login bridge IDs, nonce, consent, single launch, cancellation, peer exit, timeout and receipt (mock)");
        }
    }
}
