using System;
using System.Collections.Generic;

namespace LocalAceSwitch
{
    internal static class DisplayLaunchTests
    {
        private static void Expect(bool ok) { if(!ok) throw new Exception("stretch check failed"); }
        private static void Main()
        {
            var calls=new List<string>();
            bool changed=true, restoreFailure=false;
            var s=new DisplayLaunch((id,enable)=>{
                Expect(id=="first");
                calls.Add(enable?"restore":"disable");
                if(enable && restoreFailure) throw new InvalidOperationException();
                return changed;
            });
            Action open=()=>calls.Add("open");
            var now=DateTime.UtcNow;
            s.Begin("first");
            Expect(s.Active && !s.Accept(false,open) && !s.Active);
            Expect(String.Join(" ",calls)=="disable restore");
            calls.Clear();
            changed=false;
            try { s.Begin("first"); throw new Exception("existing state claimed"); }
            catch(InvalidOperationException) { Expect(!s.Active && calls.Count==1); }
            changed=true;
            calls.Clear();
            s.Begin("first");
            Expect(s.Accept(true,open) && s.Watching);
            Expect(!s.Due(now,false) && !s.Due(now,true) && !s.Due(now,false));
            Expect(!s.Due(now,true) && !s.Due(now,false) && s.Due(now,false));
            s.Restore();
            s.Restore();
            Expect(!s.Active && !s.Watching && String.Join(" ",calls)=="disable open restore");
            s.Begin("first");
            s.Accept(true,open);
            Expect(s.Due(DateTime.UtcNow.AddMinutes(11),false));
            s.Restore();
            s.Begin("first");
            try { s.Accept(true,()=>{throw new ArgumentException();}); throw new Exception("failed launch"); }
            catch(ArgumentException) { Expect(!s.Active); }
            s.Begin("first");
            s.Accept(true,null);
            Expect(!s.Watching && !s.Due(now.AddMinutes(12),false));
            try { s.Begin("second"); throw new Exception("second monitor"); }
            catch(InvalidOperationException) { Expect(s.Active); }
            restoreFailure=true;
            try { s.Restore(); throw new Exception("ignored restore failure"); }
            catch(InvalidOperationException) { Expect(s.Active); }
            restoreFailure=false;
            s.Restore();
            Expect(!s.Active);
            calls.Clear();
            Action apply=()=>calls.Add("screen");
            Action undo=()=>calls.Add("reset");
            s.Begin("first",apply,undo);
            s.Accept(false,null);
            Expect(String.Join(" ",calls)=="screen disable restore reset");
            calls.Clear();
            changed=false;
            try { s.Begin("first",apply,undo); throw new Exception("race"); }
            catch(InvalidOperationException) { Expect(!s.Active && String.Join(" ",calls)=="screen disable reset"); }
            changed=true;
            calls.Clear();
            try { s.Begin("first",()=>{throw new ArgumentException();},undo); throw new Exception("failed resolution"); }
            catch(ArgumentException) { Expect(!s.Active && String.Join(" ",calls)=="reset"); }
            bool failUndo=true;
            calls.Clear();
            s.Begin("first",apply,()=>{if(failUndo) throw new InvalidOperationException();undo();});
            try { s.Restore(); throw new Exception("ignored pending rollback"); }
            catch(InvalidOperationException) { Expect(s.Active && s.ReEnabled && !s.MonitorPending); }
            failUndo=false;
            s.Restore();
            Expect(!s.Active && String.Join(" ",calls)=="screen disable restore reset");
            s.Begin("first",apply,undo);
            Expect(!s.ReEnabled && s.MonitorPending);
            restoreFailure=true;
            try { s.Restore(); throw new Exception("ignored disabled device"); }
            catch(InvalidOperationException) { Expect(!s.ReEnabled && s.MonitorPending); }
            restoreFailure=false;
            s.Restore();
            Expect(s.ReEnabled && !s.MonitorPending && !s.Active);
            Console.WriteLine("PASS resolution, monitor, cancellation, failed launch, game exit, undo order and retry");
        }
    }
}
