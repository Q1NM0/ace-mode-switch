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
            Expect(s.Accept(true,open) && s.Confirmed);
            try { s.Accept(true,open); throw new Exception("double launch"); }
            catch(InvalidOperationException) { Expect(s.Confirmed); }
            s.Restore();
            s.Restore();
            Expect(!s.Active && !s.Confirmed && String.Join(" ",calls)=="disable open restore");
            s.Begin("first");
            s.Accept(true,open);
            Expect(s.Confirmed && s.Active);
            s.Restore();
            s.Begin("first");
            try { s.Accept(true,()=>{throw new ArgumentException();}); throw new Exception("failed launch"); }
            catch(ArgumentException) { Expect(!s.Active); }
            s.Begin("first");
            s.Accept(true,null);
            Expect(s.Confirmed && s.Active);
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
            foreach(bool game in new[]{false,true})
            {
                calls.Clear();
                s.Begin("first",apply,undo);
                try { s.Retain(()=>calls.Add("save")); throw new Exception("unconfirmed kept"); }
                catch(InvalidOperationException) { Expect(s.Active); }
                Expect(s.Accept(true,game?open:null));
                try { s.Retain(()=>{throw new UnauthorizedAccessException();}); throw new Exception("lost recovery"); }
                catch(UnauthorizedAccessException) { Expect(s.Active && s.MonitorPending && s.Confirmed); }
                s.Retain(()=>calls.Add("save"));
                s.Restore();
                Expect(!s.Active && !s.Confirmed);
                Expect(String.Join(" ",calls)==(game?"screen disable open save":"screen disable save"));
            }
            Console.WriteLine("PASS keep on close only after confirmation and successful save, no restore or watcher");
            Console.WriteLine("PASS resolution, monitor, cancellation, failed launch, double launch, undo order and retry");
        }
    }
}
