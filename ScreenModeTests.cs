using System;
using System.Collections.Generic;
using System.Linq;
using Display=LocalAceSwitch.ScreenMode;
using ModeValue=LocalAceSwitch.ScreenMode.Mode;
using Route=LocalAceSwitch.ScreenMode.Route;

namespace LocalAceSwitch
{
    internal static class ScreenModeTests
    {
        private const string Id=@"DISPLAY\ABC1234\4&122&0&UID1", Name=@"\\.\DISPLAY2";
        private static ModeValue Value(uint hz=144,uint width=1568,uint height=1080,uint bits=32,uint flags=0)
        {
            return new ModeValue {Size=220,X=width,Y=height,Hz=hz,Bits=bits,Flags=flags};
        }
        private sealed class Fake : Display.Backend
        {
            internal string[] Paths={"link2"};
            internal Route[] Map={new Route{Name=@"\\.\DISPLAY1",Path="link1"},new Route{Name=Name,Path="LINK2",Left=-2560}};
            internal ModeValue Now=Value(144,2560,1440);
            internal List<ModeValue> Modes=new List<ModeValue> { Value(144,2560,1440),Value(240),Value(120),Value(144),Value(60) };
            internal List<ModeValue> Writes=new List<ModeValue>();
            internal int Tests,Waits;
            internal int TrialProbes;
            internal Display.Trial Custom;
            internal Action<Fake> OnWait;
            internal Func<Fake,ModeValue,bool,int> OnChange;
            internal override string[] Links(string id) { return StringComparer.OrdinalIgnoreCase.Equals(Id,id) ? Paths : new string[0]; }
            internal override Route[] Active() { return Map; }
            internal override ModeValue Current(string name) { Require(name==Name,"current screen");return Now; }
            internal override ModeValue[] Supported(string name) { Require(name==Name,"enumerated screen");return Modes.ToArray(); }
            internal override Display.Trial ProbeTrial(string name,int hz)
            {
                Require(name==Name && hz==Now.Hz,"only the selected source at the current rate");
                TrialProbes++;
                if(Custom==null) throw new InvalidOperationException("不支持试用");
                return Custom;
            }
            internal override int Change(string name,ModeValue m,bool test)
            {
                Require(name==Name && Modes.Any(x=>x.Matches(m)),"only enumerated settings on the selected device");
                if(test) Tests++;
                else Writes.Add(m);
                if(OnChange!=null) return OnChange(this,m,test);
                if(!test) Now=m;
                return 0;
            }
            internal override void Wait() { Waits++;if(OnWait!=null) OnWait(this); }
            internal Display Probe() { return Display.ProbeOn(this,Id); }
        }
        private static void Require(bool ok,string why)
        {
            if(!ok) throw new Exception(why);
        }
        private static string Refused(Action action)
        {
            try { action(); }
            catch(InvalidOperationException e) { return e.Message; }
            throw new Exception("expected refusal");
        }
        private static void Levels()
        {
            var f=new Fake();
            var mode=Display.ProbeOn(f,Id.ToLowerInvariant());
            mode.VerifyTarget();
            Refused(mode.VerifyApplied);
            Require(f.Tests==0 && f.Writes.Count==0 && mode.DeviceName==Name && mode.Description.Contains("144 Hz")
                && !mode.IsTrial && f.TrialProbes==0,"read-only probe");
            mode.Apply(); mode.VerifyApplied();
            Refused(mode.Apply);
            Require(f.Now.Matches(Value()) && f.Tests==2,"prefer current Hz");
            mode.Restore(); mode.Restore();
            Require(f.Now.Matches(Value(144,2560,1440)) && f.Writes.Count==2 && f.Tests==3,"idempotent exact restore");
            f=new Fake();
            f.Modes.RemoveAll(x=>x.Matches(Value()));
            mode=f.Probe();
            mode.Apply();
            Require(f.Now.Matches(Value(120)) && mode.Description.Contains("120 Hz"),"highest permissible fallback");
            mode.Restore();
            f=new Fake {Now=Value()};
            mode=f.Probe();mode.Apply();mode.VerifyApplied();mode.Restore();
            Require(f.Writes.Count==0 && f.Tests==0,"no-op for matching current mode");
            foreach(uint rate in new uint[]{59,60,75,165,240,360,720})
            {
                f=new Fake {Now=Value(rate,1920)};
                f.Modes.Add(f.Now);
                f.Modes.Add(Value(rate));
                mode=f.Probe();mode.Apply();
                Require(f.Now.Matches(Value(rate)),"select supported native rate for the actual device");
                mode.Restore();
            }
            Console.WriteLine("PASS exact 1568 x 1080, per-monitor Hz, temporary apply/restore and matching mode (mock)");
        }
        private static void Reject()
        {
            foreach(var id in new[]{null,"",Name,Id+"*",Id+"0",Id+"\n",@"DISPLAY\ABC1234",@"PCI\AAA\bbb"})
            {
                var f=new Fake();
                Refused(()=>Display.ProbeOn(f,id));
                Require(f.Writes.Count==0,"wrong or incomplete PnP identity");
            }
            foreach(var reason in new[]{"mirror","origin","duplicate","unplugged","multiple","missing","wrong","frequency","unsafe","portrait","no original"})
            {
                var f=new Fake();
                if(reason=="mirror") f.Map[0].Name=Name.ToLowerInvariant();
                if(reason=="origin") f.Map[1].Left=0;
                if(reason=="duplicate") f.Map[0].Path="link2";
                if(reason=="unplugged") f.Paths=new string[0];
                if(reason=="multiple") f.Paths=new[]{"link1","link2"};
                if(reason=="missing") f.Paths=new[]{"link3"};
                if(reason=="wrong") f.Map[1].Name="DISPLAY2";
                if(reason=="frequency") f.Now=Value(1,2560);
                if(reason=="portrait") f.Now.Orientation=1;
                if(reason=="no original") f.Modes.RemoveAll(x=>x.Matches(f.Now));
                if(reason=="unsafe")
                    f.Modes=new List<ModeValue>{ f.Now,Value(720),Value(165),Value(1),Value(0),Value(120,1280,720),
                        Value(144,1568,1080,16),Value(144,1568,1080,32,2),Value(144,1440) };
                Refused(()=>f.Probe());
                Require(f.Tests==0 && f.Writes.Count==0 && f.TrialProbes==0,reason);
            }
            Console.WriteLine("PASS strict instance matching, clone rejection and unsupported modes fail closed (mock)");
        }
        private static void Trial()
        {
            foreach(var reason in new[]{"unsupported","switch","late","wrong rate","wrong size","exception","restore","clone","already reset","incomplete"})
            {
                var f=new Fake();
                f.Modes.RemoveAll(x=>x.X==1568);
                var saved=f.Now;
                int applied=0,restored=0;
                if(reason=="unsupported")
                {
                    Refused(()=>f.Probe());
                    Require(f.TrialProbes==1 && f.Writes.Count==0 && f.Tests==0,"unsupported trial");
                    continue;
                }
                f.Custom=new Display.Trial {
                    Apply=delegate {
                        applied++;
                        f.Now=reason=="wrong rate" ? Value(240) : reason=="wrong size" ? Value(144,1440) : Value();
                        if(reason=="exception") throw new InvalidOperationException("驱动失败");
                    },
                    Restore=delegate {
                        restored++;
                        if(reason=="restore" && restored==1) throw new InvalidOperationException("撤销失败");
                        if(reason=="incomplete") return;
                        f.Now=saved;
                    }
                };
                var mode=f.Probe();
                Require(mode.IsTrial && f.TrialProbes==1 && applied==0 && restored==0 && f.Tests==0,"trial availability read only");
                if(reason=="late")
                {
                    f.Modes.Add(Value(60));
                    Refused(mode.Apply);
                    Require(applied==0 && restored==0,"do not start trial if Windows capability changed");
                    continue;
                }
                if(reason=="wrong rate" || reason=="wrong size" || reason=="exception") Refused(mode.Apply);
                else
                {
                    mode.Apply(); mode.VerifyApplied();
                    if(reason=="already reset") f.Now=saved;
                    if(reason=="restore") Refused(mode.Restore);
                    if(reason=="clone")
                    {
                        f.Map[0].Name=Name;
                        Refused(mode.Restore);
                        Require(restored==0,"never end trial on ambiguous route");
                        f.Map[0].Name=@"\\.\DISPLAY1";
                    }
                    mode.Restore();
                }
                mode.Restore();
                Require(applied==1 && restored==(reason=="restore" ? 2 : 1) &&
                    f.Writes.Count==(reason=="incomplete" ? 1 : 0) && f.Now.Matches(saved),reason);
            }
            var limited=new Fake {Now=Value(60,1280,720)};
            limited.Modes=new List<ModeValue>{limited.Now,Value(120,1920)};
            Refused(()=>limited.Probe());
            Require(limited.TrialProbes==0,"do not infer usable dimensions from a different frequency");
            Console.WriteLine("PASS absent Windows mode only, NVIDIA trial, strict readback, remap, rollback and retry (mock)");
        }
        private static void Recheck()
        {
            foreach(var reason in new[]{"remap","replaced","mode","removed","test","race","clone"})
            {
                var f=new Fake();
                var mode=f.Probe();
                if(reason=="remap") f.Map[1].Name=@"\\.\DISPLAY3";
                if(reason=="replaced") f.Paths[0]=f.Map[1].Path="new";
                if(reason=="mode") f.Now=Value(60);
                if(reason=="removed") f.Modes.RemoveAll(x=>x.Matches(Value()));
                if(reason=="clone") f.Map[0].Name=Name;
                if(reason=="test") f.OnChange=(x,m,t)=>m.X==1568 ? -2 : 0;
                if(reason=="race") f.OnChange=(x,m,t)=>{if(t && m.X==1568) x.Map[0].Name=Name;return 0;};
                Refused(mode.Apply);
                mode.Restore();
                Require(f.Writes.Count==0,reason);
            }
            var verify=new Fake();
            var session=verify.Probe();
            session.Apply();
            verify.Now=Value(120);
            session.VerifyTarget();
            Refused(session.VerifyApplied);
            verify.Map[0].Name=Name;
            Refused(session.VerifyTarget);
            Refused(session.VerifyApplied);
            Refused(session.Restore);
            Require(verify.Writes.Count==1 && verify.Waits<40,"no rollback onto clone");
            verify.Map[0].Name=@"\\.\DISPLAY1";
            session.Restore();
            Require(verify.Writes.Count==2,"retry after topology restored");
            Console.WriteLine("PASS preflight, changing capabilities, late clone, stale path and external mode verification (mock)");
        }
        private static void Recovery()
        {
            var slow=new Fake();
            slow.OnChange=(x,m,t)=>{ if(!t && m.X!=1568) x.Now=m; return 0; };
            slow.OnWait=x=>{ if(x.Waits==2) x.Now=Value(); if(x.Waits==5) x.Paths=new[]{"link2"}; };
            var mode=slow.Probe();
            mode.Apply();
            slow.Paths=new string[0];
            mode.Restore();
            Require(slow.Waits==5 && slow.Writes.Count==2,"wait for display and re-enabled PnP path");
            foreach(var reason in new[]{"error","wrong","silent","rejected","retry"})
            {
                var f=new Fake();
                mode=f.Probe();
                f.OnChange=(x,m,t)=>{
                    if(t) return 0;
                    if(m.X!=1568) { if(reason=="retry") return -1; x.Now=m;return 0; }
                    if(reason=="silent") return 0;
                    if(reason=="rejected") return -2;
                    x.Now=reason=="wrong" ? Value(120) : m;
                    return reason=="wrong" ? 0 : -1;
                };
                string message=Refused(mode.Apply);
                if(reason=="retry")
                {
                    Require(message.Contains("恢复") && f.Now.Matches(Value()),"failed recovery needs manual retry");
                    f.OnChange=null;
                }
                mode.Restore();
                Require(f.Now.Matches(Value(144,2560,1440)) && f.Waits<40,reason);
            }
            Console.WriteLine("PASS delayed activation, wrong Hz, silent failure, partial rollback and retry (mock)");
        }
        // No actual ChangeDisplaySettingsEx call, including no CDS_TEST.
        private static void Inspect()
        {
            var devices=MonitorDevice.List();
            Console.WriteLine("READ ONLY present={0}",devices.Length);
            foreach(var d in devices)
            {
                if(d.Problem!=0) { Console.WriteLine("Skipped problem={0}",d.Problem);continue; }
                try
                {
                    var mode=Display.Probe(d.Id);
                    mode.VerifyTarget();
                    Console.WriteLine("{0} {1} {2}",mode.DeviceName,mode.IsTrial ? "trial available" : "supports",mode.Description);
                }
                catch(InvalidOperationException e) { Console.WriteLine("Unavailable: "+e.Message); }
            }
        }
        internal static int Main(string[] args)
        {
            try
            {
                if(args.Length==1 && args[0]=="--list") { Inspect();return 0; }
                if(args.Length!=0) return 2;
                Levels(); Reject(); Recheck(); Recovery(); Trial(); return 0;
            }
            catch(Exception e) { Console.Error.WriteLine(e);return 1; }
        }
    }
}
