using System;
using System.Collections.Generic;
using System.Linq;
using Mon = LocalAceSwitch.MonitorDevice;

namespace LocalAceSwitch
{
    // Never calls the production Set method, even with a command-line switch.
    internal static class MonitorDeviceTests
    {
        private const string Display=@"DISPLAY\ABC1234\5&CAFE&0&UID1";
        private static readonly Guid Monitor=new Guid("4d36e96e-e325-11ce-bfc1-08002be10318");
        private static readonly Guid Adapter=new Guid("4d36e968-e325-11ce-bfc1-08002be10318");
        private static Mon.Node Screen(int code=0)
        {
            return new Mon.Node {Class=Monitor, Present=true, Id=Display, Name="显示器", Problem=code, Instance=4};
        }
        private sealed class Fake : Mon.Backend
        {
            internal Mon.Node Target=Screen();
            internal readonly List<Mon.Node> Others=new List<Mon.Node>();
            internal readonly List<bool> Calls=new List<bool>();
            internal int Reads,Waits;
            internal Action<Fake> OnRead;
            internal Func<Fake,bool,uint> Change;
            internal override Mon.Node[] Scan()
            {
                Reads++;
                if(OnRead!=null) OnRead(this);
                return Others.Concat(new[]{Target}).Select(x=>new Mon.Node{
                    Class=x.Class, Id=x.Id, Name=x.Name, Present=x.Present, Problem=x.Problem, Instance=x.Instance
                }).ToArray();
            }
            internal override uint Request(Mon.Node n,bool enabled)
            {
                Require(n.Class==Monitor && n.Present && n.Instance==4 && n.Id==Display &&
                    (n.Problem==0 || n.Problem==22),"only the original present monitor may change");
                Calls.Add(enabled);
                if(Change!=null) return Change(this,enabled);
                Target.Problem=enabled ? 0 : 22;
                return 0;
            }
            internal override void Wait() { Waits++; }
        }
        private static void Require(bool ok,string reason)
        {
            if(!ok) throw new Exception(reason);
        }
        private static string Refused(Fake f,string id,bool enabled=false)
        {
            try { Mon.SetOn(f,id,enabled); }
            catch (InvalidOperationException ex)
            {
                Require(ex.Message.Contains("监视器"),"user-facing device error");
                return ex.Message;
            }
            throw new Exception("expected a refusal");
        }
        private static void Select()
        {
            var f=new Fake();
            var ghost=Screen();ghost.Present=false;
            var gpu=Screen();gpu.Class=Adapter;gpu.Id=@"PCI\VEN_10DE\1";
            var pci=Screen();pci.Id=@"PCI\DISPLAY\1";
            f.Others.AddRange(new[]{ghost,gpu,pci});
            var list=Mon.ListOn(f);
            Require(list.Length==1 && list[0].Id==Display && list[0].Name=="显示器" && list[0].Problem==0,"filter by class and presence");
            Require(!Mon.SetOn(f,Display,true) && f.Calls.Count==0,"enabled no-op");
            Require(Mon.SetOn(f,Display.ToLowerInvariant(),false),"disable");
            Require(!Mon.SetOn(f,Display,false) && f.Calls.Count==1,"disabled no-op");
            Require(Mon.SetOn(f,Display,true) && f.Calls.SequenceEqual(new[]{false,true}),"restore");
            Require(Mon.DisableFlags(false)==4u && Mon.DisableFlags(true)==12u,"persist only with explicit consent");
            Console.WriteLine("PASS present monitors, idempotent disable and restore (mock)");
        }
        private static void Reject()
        {
            foreach(var key in new[]{null,"",Display+" ",Display+"*",Display+"\n",@"DISPLAY\ABC1234", @"DISPLAY\..\x",
                @"\\.\DISPLAY1",@"DISPLAY\ABC1234\5&CAFE&0&UID2",@"PCI\VEN_10DE\1",@"DISPLAY\ABC1234\*"})
            {
                var f=new Fake();
                Refused(f,key);
                Require(f.Calls.Count==0,"invalid ID");
            }
            foreach(var mode in new[]{"offline","driver","gpu","duplicate","changed","vanished","identity"})
            {
                var f=new Fake();
                if(mode=="offline") f.Target.Present=false;
                if(mode=="driver") f.Target.Problem=31;
                if(mode=="gpu") f.Target.Class=Adapter;
                if(mode=="duplicate"){var copy=Screen();copy.Id=Display.ToLowerInvariant(); f.Others.Add(copy);}
                f.OnRead=x=>{
                    if(x.Reads!=2) return;
                    if(mode=="changed") x.Target.Problem=28;
                    if(mode=="vanished") x.Target.Present=false;
                    if(mode=="identity") x.Target.Instance=5;
                };
                Refused(f,Display);
                Require(f.Calls.Count==0,mode);
            }
            Console.WriteLine("PASS exact ID, wrong class, non-present, duplicates, driver problems and revalidation (mock)");
        }
        private static void Verify()
        {
            var delay=new Fake();
            delay.Change=(x,active)=>0;
            delay.OnRead=x=>{if(x.Waits>=2) x.Target.Problem=22;};
            Require(Mon.SetOn(delay,Display,false) && delay.Calls.Count==1 && delay.Waits>=2,"deferred state");
            var stuck=new Fake();
            stuck.Change=(x,active)=>0;
            Refused(stuck,Display);
            Require(stuck.Calls.Count==1 && stuck.Waits>0 && stuck.Waits<50,"timeout");
            var partial=new Fake();
            partial.Change=(x,active)=>{x.Target.Problem=active ? 0 : 22;return x.Calls.Count==1 ? 1u : 0u;};
            Refused(partial,Display);
            Require(partial.Calls.SequenceEqual(new[]{false,true}) && partial.Target.Problem==0,"undo failed disable");
            var recovered=new Fake { Target=Screen(22),Change=partial.Change };
            Require(Mon.SetOn(recovered,Display,true) && recovered.Target.Problem==0 && recovered.Waits>0 &&
                recovered.Calls.SequenceEqual(new[]{true}),"enabled despite error: verify, never disable again");
            Require(!Mon.SetOn(recovered,Display,true) && recovered.Calls.Count==1,"retry without another write");
            var unplugged=new Fake();
            unplugged.Change=(x,active)=>{x.Target.Present=false;return 0;};
            Refused(unplugged,Display);
            Require(unplugged.Calls.Count==1,"never roll back onto another device");
            var broken=new Fake();
            broken.Change=(x,active)=>{x.Target.Problem=22;return 1;};
            Require(Refused(broken,Display).Contains("手动") && broken.Calls.Count==2,"explicit unresolved recovery");
            Console.WriteLine("PASS delayed state, failed disable rollback, verified enable without inverse writes (mock)");
        }
        private static void Recovery()
        {
            var reconnect=new Fake { Target=Screen(22) };
            reconnect.OnRead=x=>{
                if(x.Calls.Count==0) return;
                x.Target.Present=x.Waits!=0;
                x.Target.Problem=x.Waits==2 ? 22 : 0;
            };
            Require(Mon.SetOn(reconnect,Display,true) && reconnect.Waits>=4 && reconnect.Waits<=15 &&
                reconnect.Calls.SequenceEqual(new[]{true}),"lost route then two consecutive enabled readings");
            foreach(string reason in new[]{"unplug","duplicate","replacement","unstable","driver","failed"})
            {
                var f=new Fake { Target=Screen(22) };
                f.OnRead=x=>{
                    if(x.Calls.Count==0) return;
                    if(reason=="unplug") x.Target.Present=false;
                    if(reason=="duplicate" && x.Others.Count==0) x.Others.Add(Screen());
                    if(reason=="replacement") x.Target.Instance=5;
                    if(reason=="unstable") x.Target.Problem=x.Waits%2==0 ? 0 : 22;
                    if(reason=="driver") x.Target.Problem=31;
                };
                if(reason=="failed") f.Change=(x,enabled)=>1;
                string error=Refused(f,Display,true);
                Require(f.Calls.SequenceEqual(new[]{true}) && f.Waits>0 && f.Waits<=15,"one enable only "+reason);
                if(reason=="failed") Require(error.Contains("0x1"),"keep Windows error when unresolved");
                f.OnRead=null;
                f.Target=Screen();
                f.Others.Clear();
                Require(!Mon.SetOn(f,Display,true) && f.Calls.Count==1,"retry after recovery "+reason);
            }
            var verify=new Fake();
            Mon.VerifyEnabledOn(verify,Display.ToLowerInvariant());
            Require(verify.Calls.Count==0 && verify.Waits>0,"read-only final confirmation");
            verify.Target.Problem=22;
            try { Mon.VerifyEnabledOn(verify,Display); throw new Exception("unverified monitor accepted"); }
            catch(InvalidOperationException) { Require(verify.Calls.Count==0,"final check cannot enable or disable"); }
            Console.WriteLine("PASS reconnect, unstable status, identity refusal, safe retry and read-only final monitor check (mock)");
        }
        internal static int Main(string[] args)
        {
            try
            {
                if(args.Length==1 && args[0]=="--list")
                {
                    var current=Mon.List();
                    Console.WriteLine("READ ONLY present={0} enabled={1} disabled={2} other={3}",current.Length,
                        current.Count(x=>x.Problem==0),current.Count(x=>x.Problem==22),
                        current.Count(x=>x.Problem!=0 && x.Problem!=22));
                    return 0;
                }
                if(args.Length!=0) return 2;
                Select(); Reject(); Verify(); Recovery();
                return 0;
            }
            catch(Exception ex){Console.Error.WriteLine(ex.Message); return 1;}
        }
    }
}
