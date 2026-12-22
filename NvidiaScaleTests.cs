using System;

namespace LocalAceSwitch
{
    internal static class NvidiaScaleTests
    {
        private static void Assert(bool test) { if(!test) throw new Exception("Unexpected scaling state"); }
        private static void Refused(Action work)
        {
            try { work(); }
            catch(InvalidOperationException) { return; }
            throw new Exception("Expected refusal to restore saved scaling");
        }
        private static void SavedScaling()
        {
            int current=1,writes=0;
            Action<int,int> write=(expected,value)=>{ Assert(current==1 && expected==1); current=value; writes++; };
            Func<NvidiaScale> fresh=()=>NvidiaScale.Capture(()=>current,write);
            NvidiaScale.RestoreSavedOn(fresh(),5);
            NvidiaScale.RestoreSavedOn(fresh(),5);
            Assert(current==5 && writes==1);
            foreach(int value in new[]{0,-1,4,9,255})
            {
                current=1;
                Refused(()=>NvidiaScale.RestoreSavedOn(fresh(),value));
                current=value;
                Refused(()=>NvidiaScale.RestoreSavedOn(fresh(),5));
            }
            current=7;
            Refused(()=>NvidiaScale.RestoreSavedOn(fresh(),5));
            current=1;
            var stale=fresh();
            current=7;
            Refused(()=>NvidiaScale.RestoreSavedOn(stale,5));
            Assert(current==7 && writes==1);
            Refused(()=>NvidiaScale.RestoreSavedOn(NvidiaScale.Capture(()=>1,(expected,value)=>{}),5));
            Console.WriteLine("PASS saved scaling restored once, invalid and edited settings preserved, readback enforced (mock)");
        }
        internal static void Main(string[] args)
        {
            SavedScaling();
            int live=1,changes=0;
            var preview=NvidiaScale.Capture(()=>live,(was,wanted)=>{ ++changes; });
            preview.VerifyBeforeApply(false);
            live=3;
            Refused(()=>preview.VerifyBeforeApply(false));
            Refused(()=>preview.VerifyBeforeApply(true));
            live=0;
            preview=NvidiaScale.Capture(()=>live,(was,wanted)=>{ ++changes; });
            Refused(()=>preview.VerifyBeforeApply(false));
            preview.VerifyBeforeApply(true);
            preview.Apply();
            Assert(changes==0);
            Console.WriteLine("PASS stale scaling refused before any write, explicit manual choice required for unknown output");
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
            change.VerifyRestored();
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
            Refused(conflict.VerifyRestored);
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
