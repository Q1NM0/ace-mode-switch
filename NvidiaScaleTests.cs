using System;

namespace LocalAceSwitch
{
    internal static class NvidiaScaleTests
    {
        private static void Assert(bool test) { if(!test) throw new Exception("Unexpected scaling state"); }
        internal static void Main(string[] args)
        {
            int current=1, calls=0;
            Action<int,int> write=(expected,value)=>{ Assert(current==expected); current=value; calls++; };
            var same=NvidiaScale.Capture(()=>current,write);
            same.Apply(); same.Restore();
            Assert(calls==0 && same.Supported);
            current=5;
            var change=NvidiaScale.Capture(()=>current,write);
            change.Apply();
            Assert(current==1 && calls==1);
            change.Restore();
            change.Restore();
            Assert(current==5 && calls==2);
            current=0;
            var manual=NvidiaScale.Capture(()=>current,write);
            Assert(!manual.Supported);
            manual.Apply(); manual.Restore();
            Assert(calls==2);
            current=2;
            var fail=NvidiaScale.Capture(()=>current,(before,after)=>{});
            try { fail.Apply(); throw new Exception("Unverified scaling"); }
            catch(InvalidOperationException) { fail.Restore(); }
            var conflict=NvidiaScale.Capture(()=>current,write);
            conflict.Apply();
            current=7;
            conflict.Restore();
            Assert(current==7);
            Console.WriteLine("PASS NVIDIA display scaling, no-op, readback, rollback, external changes and manual fallback");
            if(args.Length==1 && args[0]=="--list")
            {
                var mode=NvidiaScale.ForDisplay(@"\\.\DISPLAY1");
                Console.WriteLine("Read-only NVIDIA scale = {0}, supported = {1}",mode.Original,mode.Supported);
            }
        }
    }
}
