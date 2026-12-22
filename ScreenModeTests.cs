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
            internal string ExpectedName=Name;
            internal string[] Paths={"link2"};
            internal Route[] Map={new Route{Name=@"\\.\DISPLAY1",Path="link1"},new Route{Name=Name,Path="LINK2",Left=-2560}};
            internal ModeValue Now=Value(144,2560,1440);
            internal ModeValue Saved=Value(144,2560,1440);
            internal int SavedReads,Persists;
            internal Func<Fake,ModeValue,int> OnPersist;
            internal List<ModeValue> Modes=new List<ModeValue> { Value(144,2560,1440),Value(240),Value(120),Value(144),Value(60) };
            internal List<ModeValue> Writes=new List<ModeValue>();
            internal int Tests,Waits;
            internal int TrialProbes;
            internal Display.Trial Custom;
            internal Action<Fake> OnWait;
            internal Action<Fake> OnRead;
            internal Func<Fake,ModeValue,bool,int> OnChange;
            internal override string[] Links(string id) { return StringComparer.OrdinalIgnoreCase.Equals(Id,id) ? Paths : new string[0]; }
            internal override Route[] Active() { return Map; }
            internal override ModeValue Current(string name)
            {
                Require(name==ExpectedName,"current screen");
                if(OnRead!=null) OnRead(this);
                return Now;
            }
            internal override ModeValue[] Supported(string name) { Require(name==ExpectedName,"enumerated screen");return Modes.ToArray(); }
            internal override ModeValue Stored(string name)
            {
                Require(name==ExpectedName,"saved screen");
                SavedReads++;
                return Saved;
            }
            internal override int Persist(string name,ModeValue value)
            {
                Require(name==ExpectedName && Tests>0 && Modes.Any(x=>x.Matches(value)),"persist only a tested enumerated mode");
                Persists++;
                if(OnPersist!=null) return OnPersist(this,value);
                Saved=Now=value;
                return 0;
            }
            internal override Display.Trial ProbeTrial(string name,int hz)
            {
                Require(name==Name && hz==Now.Hz,"only the selected source at the current rate");
                TrialProbes++;
                if(Custom==null) throw new InvalidOperationException("不支持试用");
                return Custom;
            }
            internal override int Change(string name,ModeValue m,bool test)
            {
                Require(name==ExpectedName && Modes.Any(x=>x.Matches(m)),"only enumerated settings on the selected device");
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
        private static void CustomPlan()
        {
            var f=new Fake();
            f.Modes.AddRange(new[]{Value(120,1440),Value(60,1440),Value(240,1440),
                Value(144,1440,1080,16),Value(120,1024,768),Value(144,1366,768,32,2)});
            var list=Display.ChoicesOn(f,Id);
            Require(list.Count(x=>x.Resolution=="1440x1080")==1 &&
                list.Single(x=>x.Resolution=="1440x1080").Hz==120 &&
                !list.Any(x=>x.X==1366) && list.Any(x=>x.X==1024),"filtered resolution list");
            Require(f.Tests==0 && f.Writes.Count==0 && f.Persists==0,"no display writes when choosing");
            Refused(()=>Display.ProbeOn(f,Id,"1600x1200"));
            Refused(()=>Display.ProbeOn(f,Id,"1440x1080\n"));
            Require(f.TrialProbes==0,"no trial for a missing custom resolution");
            var plan=Display.ProbeOn(f,Id,"1440x1080");
            plan.ApplyPersistent();
            Require(f.Now.Matches(Value(120,1440)) && f.Saved.Matches(f.Now),"exact custom dimensions");
            Display.RestorePersistentOn(f,Id,plan.Link,plan.OriginalMode,plan.TargetMode);
            Require(f.Now.Matches(plan.OriginalMode) && f.Saved.Matches(f.Now),"persistent custom restore");
            var mismatch=Display.RecoveryInfoOn(f,Id,plan.Link,plan.OriginalMode,true);
            Require(mismatch.Contains("分辨率　已恢复") && mismatch.Contains("刷新率　已恢复"),"restored details");
            f.Saved.Hz=120;
            mismatch=Display.RecoveryInfoOn(f,Id,plan.Link,plan.OriginalMode,true);
            Require(mismatch.Contains("分辨率　已恢复") && mismatch.Contains("刷新率　待核对") &&
                mismatch.Contains("120 Hz"),"separate persisted rate mismatch");
            f.Now=Value(144,1440);
            mismatch=Display.RecoveryInfoOn(f,Id,plan.Link,plan.OriginalMode,false);
            Require(mismatch.Contains("分辨率　待核对") && mismatch.Contains("刷新率　已恢复"),"active pixels mismatch");
            f.Paths=new string[0];
            Refused(()=>Display.RecoveryInfoOn(f,Id,plan.Link,plan.OriginalMode,false));
            Console.WriteLine("PASS per-screen custom mode eligibility, exact restore and component checks (mock)");
        }
        private static void DesktopStatus()
        {
            var f=new Fake { Now=Value(720,1568,1080) };
            f.Map=new[]{new Route{Name=Name,Path="link2",Preferred=()=>Value(60,1920,1080)}};
            var item=new MonitorItem { Id=Id };
            Func<Display.Status> inspect=()=>Display.InspectDesktopOn(f,()=>new[]{item});
            Require(inspect().Label=="非原生显示","no record cannot prove the desktop uses the preferred dimensions");
            f.Now=Value(720,1920);
            Require(inspect().Label=="原生显示","refresh rate alone is not a change of preferred resolution");
            item.Problem=22;
            Require(inspect().Label=="显示异常" && inspect().Reason.Contains("禁用"),"disabled primary with no retained record");
            item.Problem=31;
            Require(inspect().Label=="显示异常","Windows reports device problem");
            item.Problem=-1;
            Require(inspect().Label=="待核对","unreadable PnP status");
            item.Problem=0;
            f.Now=Value(144,1080,1920); f.Now.Orientation=1;
            Require(inspect().Label=="原生显示","portrait primary rotates preferred dimensions");
            f.Now=Value(720,1920);
            var original=f.Map[0];
            f.Map=new[]{new Route{Name=@"\\.\DISPLAY7",Path="other",Top=-1200},original};
            Require(inspect().Label=="原生显示","use desktop origin, never first enumerated output");
            f.Map[0].Top=0;
            Require(inspect().Label=="待核对","clone with two targets at desktop origin");
            f.Map=new[]{original};
            f.Paths=new string[0];
            Require(inspect().Label=="待核对","cannot prove primary device by display number alone");
            f.Paths=new[]{"LINK2"};
            original.Preferred=()=>new ModeValue();
            Require(inspect().Label=="待核对" && inspect().Current.X==1920,"unknown preferred size preserves live pixels");
            original.Preferred=()=>{throw new InvalidOperationException("SECRET");};
            Require(inspect().Label=="待核对" && !inspect().Reason.Contains("SECRET"),"never propagate driver errors");
            original.Preferred=()=>Value(60,1920);
            f.OnRead=x=>x.Map=new[]{new Route{Name=Name,Path="replaced"}};
            Require(inspect().Label=="待核对","hot-plug during check");
            Require(f.Tests==0 && f.Writes.Count==0 && f.Persists==0 && f.TrialProbes==0 && f.SavedReads==0,
                "desktop status never tests, saves or changes a mode");
            Console.WriteLine("PASS actual primary, preferred dimensions, rotation, disabled/unknown, clone and hot-plug, read only");
        }
        private static void HomeReadout()
        {
            var f=new Fake { ExpectedName=null,Now=Value(720,1920,1080) };
            f.Modes.Clear();
            Require(Display.ReadDesktopOn(f,null,null).Matches(f.Now),"primary desktop without stretch support");
            f.ExpectedName=Name;
            f.Now=Value(120);
            Require(Display.ReadDesktopOn(f,Id,"link2").Matches(f.Now),"read actual target without probing");
            Refused(()=>Display.ReadDesktopOn(f,Id,"link1"));
            f.OnRead=x=>x.Paths=new string[0];
            Refused(()=>Display.ReadDesktopOn(f,Id,"link2"));
            Refused(()=>Display.ReadDesktopOn(f,Id,"link2"));
            Require(f.Tests==0 && f.Writes.Count==0 && f.Persists==0 && f.SavedReads==0 &&
                f.TrialProbes==0,"home must be read-only");
            Console.WriteLine("PASS primary desktop, retained screen, disconnect, changed route, no trial or writes");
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
            foreach(var reason in new[]{"unsupported","switch","late","wrong rate","wrong size","exception","restore","clone","already reset","incomplete",
                "user change","rebuild","path lost","different after revert","auto-restore"})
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
                        if(reason=="incomplete" || reason=="auto-restore") return;
                        if(reason=="rebuild" || reason=="path lost") f.Paths=new string[0];
                        if(reason=="different after revert") { f.Now=Value(120);return; }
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
                    if(reason=="user change")
                    {
                        f.Now=Value(120);
                        Refused(mode.Restore);
                        Require(restored==0 && f.Now.Matches(Value(120)),"do not undo a trial over a later edit");
                        f.Now=Value();
                    }
                    if(reason=="rebuild") f.OnWait=x=>{if(x.Waits==4) x.Paths=new[]{"link2"};};
                    if(reason=="path lost" || reason=="different after revert")
                    {
                        Refused(mode.Restore);
                        Require(restored==1 && f.Writes.Count==0,"no overwrite after trial has ended");
                        f.Paths=new[]{"link2"};
                        f.Now=saved;
                    }
                    if(reason=="auto-restore")
                        f.OnChange=(x,m,test)=>{Require(test,"auto-restored trial");x.Now=saved;return 0;};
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
            foreach(var reason in new[]{"remap","replaced","mode","removed","test","race","clone","changed during test"})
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
                if(reason=="changed during test") f.OnChange=(x,m,t)=>{if(t && m.X==1568) x.Now=m;return 0;};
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
            Refused(session.Restore);
            Require(verify.Writes.Count==1 && verify.Now.Matches(Value(120)),"preserve external Hz change after clone gone");
            verify.Now=Value();
            session.Restore();
            Require(verify.Writes.Count==2,"retry after topology restored");
            Console.WriteLine("PASS preflight, changing capabilities, late clone, stale path and external mode verification (mock)");
        }
        private static void PersistedModes()
        {
            var f=new Fake();
            var plan=f.Probe();
            plan.Apply();
            plan.Restore();
            Require(f.Persists==0 && f.SavedReads==0,"ordinary stretch never uses the saved mode");
            f=new Fake();
            plan=f.Probe();
            plan.ApplyPersistent();
            Require(f.Now.Matches(Value()) && f.Saved.Matches(Value()) && f.Persists==1 && f.Writes.Count==0 &&
                f.Tests==2 && f.SavedReads>=3,"verify both live and saved modes on apply");
            plan.VerifyApplied();
            plan.Restore();
            plan.Restore();
            var original=Value(144,2560,1440);
            Require(f.Persists==2 && f.Now.Matches(original) && f.Saved.Matches(original),"manual persistent rollback");
            Require(Display.VerifiedNameOn(f,Id,"link2",original,true)==Name,"final persistent check");
            f.Saved=Value();
            Refused(()=>Display.VerifiedNameOn(f,Id,"link2",original,true));
            Require(Display.VerifiedNameOn(f,Id,"link2",original)==Name && f.Persists==2,"temporary ignores stored mode");
            foreach(bool changedDesktop in new[]{false,true})
            foreach(bool changedSaved in new[]{false,true})
            {
                var next=new Fake { Now=changedDesktop?Value():original, Saved=changedSaved?Value():original };
                Display.RestorePersistentOn(next,Id,"link2",original,Value());
                Display.RestorePersistentOn(next,Id,"link2",original,Value());
                Require(next.Now.Matches(original) && next.Saved.Matches(original) &&
                    next.Persists==(changedSaved?1:0) && next.Writes.Count==(changedDesktop&&!changedSaved?1:0),
                    "restore each combination of actual and saved modes exactly once");
            }
            f=new Fake();
            f.OnPersist=(x,m)=>{ x.Saved=m; return m.Matches(original)?0:1; };
            Refused(f.Probe().ApplyPersistent);
            Require(f.Now.Matches(original) && f.Saved.Matches(original) && f.Persists==2,"rollback after restart-required partial change");
            Console.WriteLine("PASS persistent vs temporary, both readbacks, saved/current combinations and rollback after restart-required (mock)");
        }
        private static void PersistentGuards()
        {
            var original=Value(144,2560,1440);
            var target=Value();
            foreach(string reason in new[]{"preference","during preflight","trial","rejected","clone"})
            {
                var f=new Fake();
                if(reason=="trial")
                {
                    f.Modes.RemoveAll(m=>m.X==1568);
                    f.Custom=new Display.Trial {
                        Apply=()=>{throw new Exception("unexpected trial");},
                        Restore=()=>{throw new Exception("unexpected trial rollback");}
                    };
                }
                var plan=f.Probe();
                if(reason=="preference") f.Saved=Value(120);
                f.OnChange=(x,m,test)=>{
                    Require(test,"unwanted write "+reason);
                    if(m.Matches(target))
                    {
                        if(reason=="during preflight") x.Saved=Value(120);
                        if(reason=="clone") x.Map[0].Name=Name;
                        if(reason=="rejected") return -2;
                    }
                    return 0;
                };
                Refused(plan.ApplyPersistent);
                plan.Restore();
                Require(f.Persists==0 && f.Writes.Count==0 && f.Now.Matches(original),"preflight "+reason);
            }
            foreach(string reason in new[]{"stored only","desktop only","no change","failure","external"})
            {
                var f=new Fake();
                var plan=f.Probe();
                f.OnPersist=(x,m)=>{
                    if(m.Matches(original)) { x.Saved=x.Now=m; return 0; }
                    if(reason=="stored only") x.Saved=m;
                    if(reason=="desktop only") x.Now=m;
                    if(reason=="failure") { x.Now=x.Saved=m; return -1; }
                    if(reason=="external") { x.Now=m; x.Saved=Value(120); }
                    return 0;
                };
                Refused(plan.ApplyPersistent);
                if(reason=="external")
                {
                    Require(f.Persists==1 && f.Writes.Count==0 && f.Saved.Matches(Value(120)),"preserve changed preference");
                    f.Saved=target;
                }
                plan.Restore();
                Require(f.Now.Matches(original) && f.Saved.Matches(original) && f.Persists<=2 && f.Writes.Count<=1,
                    "failed apply rollback "+reason);
            }
            foreach(string reason in new[]{"live edit","saved edit","late edit","unavailable","no confirmation"})
            {
                var f=new Fake { Now=target,Saved=target };
                if(reason=="live edit") f.Now=Value(60);
                if(reason=="saved edit") f.Saved=Value(60);
                if(reason=="late edit") f.OnChange=(x,m,test)=>{ x.Saved=Value(120); return 0; };
                if(reason=="unavailable") f.Modes.RemoveAll(m=>m.Matches(original));
                if(reason=="no confirmation") f.OnPersist=(x,m)=>{ x.Now=m; return 0; };
                Refused(()=>Display.RestorePersistentOn(f,Id,"link2",original,target));
                Require(f.Persists==(reason=="no confirmation"?1:0) && f.Writes.Count==0 && f.Waits<=15,
                    "fail safely "+reason);
                if(reason=="no confirmation")
                {
                    f.OnPersist=null;
                    Display.RestorePersistentOn(f,Id,"link2",original,target);
                    Require(f.Saved.Matches(original) && f.Persists==2,"manual retry restores missing preference");
                }
            }
            var partial=new Fake { Now=target,Saved=target };
            partial.OnPersist=(x,m)=>{ x.Saved=m;return 1; };
            Display.RestorePersistentOn(partial,Id,"link2",original,target);
            Require(partial.Persists==1 && partial.Writes.Count==1 && partial.Saved.Matches(original) &&
                partial.Now.Matches(original),"one non-persistent fallback after successful registry write");
            Console.WriteLine("PASS saved profile conflicts, unsupported trials, stale modes, partial saves, readback and retry (mock)");
        }
        private static void SavedRestore()
        {
            var desktop=Value(720,1920);
            var stretch=Value(720);
            var first=new Fake { Now=desktop };
            first.Modes.AddRange(new[]{desktop,stretch});
            var plan=first.Probe();
            plan.Apply();
            Require(plan.MonitorId==Id && plan.Link=="LINK2" && plan.OriginalMode.Matches(desktop) &&
                plan.TargetMode.Matches(stretch),"saved identity and both exact modes");
            var next=new Fake { Now=first.Now };
            next.Modes.AddRange(new[]{desktop,stretch});
            var saved=plan.OriginalMode;
            saved.Size=0; // Persistent data includes no raw driver fields.
            Display.RestoreSavedOn(next,plan.MonitorId,plan.Link,saved,plan.TargetMode);
            Require(next.Now.Matches(desktop) && next.Tests==1 && next.Writes.Count==1 &&
                next.Writes[0].Size==220 && next.TrialProbes==0,"restore only an enumerated mode in a new process");
            Display.RestoreSavedOn(next,Id,"link2",desktop,stretch);
            Require(next.Tests==1 && next.Writes.Count==1 && next.Waits>=4 &&
                Display.VerifiedNameOn(next,Id,"link2",desktop)==Name,"stable idempotent restore and scaling route");
            Console.WriteLine("PASS cross-process saved 720 Hz mode, identity, stable readback and no repeated writes (mock)");
        }
        private static void SavedGuard()
        {
            var desktop=Value(144,2560,1440);
            var stretch=Value();
            foreach(var reason in new[]{"instance","path","clone","manual","unsupported","stale","test",
                "resolution","overclock","refresh","orientation","bits","flags","zero","invalid"})
            {
                var f=new Fake { Now=stretch };
                string id=Id,link="link2";
                var original=desktop;
                var target=stretch;
                if(reason=="instance") id+="0";
                if(reason=="path") link="link1";
                if(reason=="clone") f.Map[0].Name=Name;
                if(reason=="manual") f.Now=Value(120);
                if(reason=="unsupported") f.Modes.RemoveAll(m=>m.Matches(original));
                if(reason=="stale") f.OnChange=(x,m,test)=>{ x.Map[1].Name=@"\\.\DISPLAY3"; return 0; };
                if(reason=="test") f.OnChange=(x,m,test)=>-1;
                if(reason=="resolution") target.X=1600;
                if(reason=="overclock") target.Hz=240;
                if(reason=="refresh") target.Hz=1;
                if(reason=="orientation") target.Orientation=1;
                if(reason=="bits") original.Bits=target.Bits=16;
                if(reason=="flags") original.Flags=target.Flags=2;
                if(reason=="zero") original.Y=0;
                if(reason=="invalid") original.Hz=UInt32.MaxValue;
                Refused(()=>Display.RestoreSavedOn(f,id,link,original,target));
                Require(f.Writes.Count==0 && f.Tests<=1 && f.Waits<=15 && f.TrialProbes==0,"saved guard "+reason);
            }
            var retry=new Fake { Now=stretch,Paths=new string[0] };
            retry.OnWait=x=>{
                if(x.Waits!=2) return;
                x.Paths=new[]{"link2"};
                x.ExpectedName=x.Map[1].Name=@"\\.\DISPLAY4";
            };
            Display.RestoreSavedOn(retry,Id,"link2",desktop,stretch);
            Require(retry.Writes.Count==1 && Display.VerifiedNameOn(retry,Id,"LINK2",desktop)==@"\\.\DISPLAY4",
                "find the new source only on the same physical interface");
            Refused(()=>Display.VerifiedNameOn(retry,Id,"link1",desktop));
            retry.Now=Value(120);
            Refused(()=>Display.VerifiedNameOn(retry,Id,"link2",desktop));
            retry.Now=desktop;
            retry.OnRead=x=>x.Map[1].Path=x.Paths[0]="replacement";
            Refused(()=>Display.VerifiedNameOn(retry,Id,"link2",desktop));
            Console.WriteLine("PASS reconnect, renumbered source, saved device mismatch, stale scaling path and edited modes (mock)");
        }
        private static void AutoRestore()
        {
            var original=Value(720,1920);
            var f=new Fake {Now=original};
            f.Modes.Add(original);
            f.Modes.Add(Value(720));
            var session=f.Probe();
            session.Apply();
            f.OnChange=(x,m,test)=>{
                Require(test && m.Matches(original),"no write after Windows auto-restore");
                x.Now=original;
                return 0;
            };
            session.Restore();
            Require(f.Now.Matches(original) && f.Writes.Count==1 && f.Tests==3,"auto-restore during CDS_TEST");
            Console.WriteLine("PASS Windows auto-restores 1920 x 1080 at 720 Hz during CDS_TEST without a second write (mock)");
        }
        private static void RestoreRaces()
        {
            foreach(var scenario in new[]{"failed test but restored","transition","path to original","path to target","path after write",
                "temporary original","transient mode","temporary capabilities","error but restored"})
            {
                var f=new Fake();
                var original=f.Now;
                var mode=f.Probe();
                mode.Apply();
                int tests=0;
                if(scenario=="temporary original") f.Now=original;
                if(scenario=="transient mode") f.Now=Value(60,1280,720);
                if(scenario=="temporary capabilities") f.Modes.RemoveAll(x=>x.Matches(original));
                f.OnChange=(x,m,test)=>{
                    Require(m.Matches(original),"restore only saved mode");
                    if(test)
                    {
                        tests++;
                        if(scenario=="failed test but restored") { x.Now=original;return -2; }
                        if(scenario=="transition") x.Now=Value(60,1280,720);
                        if((scenario=="path to original" || scenario=="path to target") && tests==1) x.Paths=new string[0];
                    }
                    else
                    {
                        x.Now=m;
                        if(scenario=="path after write") x.Paths=new string[0];
                        if(scenario=="error but restored") return -2;
                    }
                    return 0;
                };
                f.OnWait=x=>{
                    if(scenario=="temporary original" && x.Waits==1) x.Now=Value(120);
                    if(x.Waits!=4) return;
                    x.Paths=new[]{"link2"};
                    if(scenario=="temporary capabilities") x.Modes.Add(original);
                    if(scenario=="transition" || scenario=="path to original" ||
                        scenario=="transient mode" || scenario=="temporary original") x.Now=original;
                };
                mode.Restore(); mode.Restore();
                bool needed=scenario=="path to target" || scenario=="path after write" ||
                    scenario=="temporary capabilities" || scenario=="error but restored";
                Require(f.Now.Matches(original) && f.Writes.Count==(needed ? 2 : 1) && f.Waits<=15,scenario);
                if(scenario=="path to target") Require(tests==2,"fresh test after route rebuilt");
                if(scenario=="temporary original") Require(f.Waits>=5,"one original reading cannot confirm restoration");
            }
            Console.WriteLine("PASS transient refresh, path loss, capabilities and stable readback within one bounded restore (mock)");
        }
        private static void RefuseStaleRestore()
        {
            foreach(var reason in new[]{"unplug","mirror","replacement","remap","changed","failed test","changed while reading","unstable"})
            {
                var f=new Fake();
                var saved=f.Now;
                var mode=f.Probe();
                mode.Apply();
                f.OnChange=(x,m,test)=>{
                    Require(test,"must not write after failed preflight");
                    if(reason=="unplug") x.Paths=new string[0];
                    if(reason=="mirror") x.Map[0].Name=Name;
                    if(reason=="replacement") x.Paths[0]=x.Map[1].Path="new";
                    if(reason=="remap") x.Map[1].Name=@"\\.\DISPLAY3";
                    if(reason=="changed") x.Now=Value(120);
                    if(reason=="changed while reading") x.OnRead=y=>y.Map[0].Name=Name;
                    if(reason=="unstable")
                    {
                        x.Now=Value(60);
                        x.OnWait=y=>y.Now=y.Waits%2==0 ? saved : Value(60);
                    }
                    return reason=="failed test" ? -1 : 0;
                };
                Refused(mode.Restore);
                Require(f.Writes.Count==1 && f.Waits<=15,reason);
                f.OnWait=f.OnRead=null;
                f.OnChange=null;
                f.Map[0].Name=@"\\.\DISPLAY1";
                f.Map[1].Name=Name;
                f.Paths=new[]{"link2"};
                f.Map[1].Path="link2";
                f.Now=Value();
                mode.Restore();
                Require(f.Writes.Count==2 && f.Now.Matches(saved),"successful manual retry "+reason);
            }
            Console.WriteLine("PASS no blind write after user edit, remap, clone, unstable result or failed test; clean retry (mock)");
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
            Require(slow.Waits>5 && slow.Waits<=17 && slow.Writes.Count==2,"wait for stable re-enabled PnP path");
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
        private static void Preflight()
        {
            var f=new Fake();
            var other=new MonitorItem { Id=@"DISPLAY\ABC1234\4&122&0&UID2",Problem=22 };
            var selected=new MonitorItem { Id=Id,Problem=0 };
            Func<MonitorItem[]> list=()=>new[]{other,selected};
            int writes=0,scaling=1;
            var scale=NvidiaScale.Capture(()=>scaling,(was,wanted)=>{ ++writes; });
            var plan=f.Probe();
            string text=plan.PreflightOn(true,list,scale);
            Require(plan.Description.Contains("自定义拉伸") && !plan.Description.Contains("4:3"),"1568 x 1080 is a custom stretch");
            f.Modes.Add(Value(144,1440,1080));
            f.Modes.Add(Value(144,1280,960));
            foreach(string size in new[]{"1440x1080","1280x960"})
                Require(Display.ProbeOn(f,Id,size).Description.Contains("4:3"),"true 4:3 must be labelled");
            Require(text.Contains("预检") && text.Contains("监视器") && text.Contains("144 Hz") &&
                text.Contains("缩放已匹配"),"preflight identifies selected screen, rate and scaling");
            selected.Problem=22;
            Refused(()=>plan.PreflightOn(true,list,scale));
            selected.Problem=0;
            Refused(()=>plan.PreflightOn(false,()=>new[]{other},scale));
            Refused(()=>plan.PreflightOn(false,()=>new[]{selected,selected},scale));
            f.Saved.Hz=75;
            Require(Refused(()=>plan.PreflightOn(true,list,scale)).Contains("保存"),"persistent mismatch");
            plan.PreflightOn(false,list,scale);
            f.Saved=f.Now;
            f.Modes.RemoveAll(x=>x.Matches(Value()));
            Refused(()=>plan.PreflightOn(true,list,scale));
            plan=f.Probe();
            scaling=5;
            scale=NvidiaScale.Capture(()=>scaling,(was,wanted)=>{ ++writes; });
            text=plan.PreflightOn(true,list,scale);
            Require(text.Contains("120 Hz") && text.Contains("144") && text.Contains("将降至") && text.Contains("将切换"),
                "lower supported refresh and pending scaling disclosed");
            var manual=NvidiaScale.Capture(()=>0,(was,wanted)=>{ ++writes; });
            Require(plan.PreflightOn(false,list,manual).Contains("手动"),"unknown scaling is not verified");
            f.Paths=new string[]{"new-link"};
            Refused(()=>plan.PreflightOn(false,list,scale));
            f.Paths=new string[]{"link2"};
            f.Map[0].Left=f.Map[1].Left;
            Refused(()=>plan.PreflightOn(false,list,scale));
            Require(f.Tests==0 && f.Persists==0 && f.Writes.Count==0 && writes==0,"no mode tests or writes");
            var trial=new Fake { Custom=new Display.Trial {
                Apply=()=>{++writes;},Restore=()=>{++writes;}
            }};
            trial.Modes.RemoveAll(m=>m.X==1568);
            var temporary=trial.Probe();
            Require(Refused(()=>temporary.PreflightOn(true,list,scale)).Contains("临时"),"no persistent trial");
            Require(temporary.PreflightOn(false,list,scale).Contains("临时试用") && writes==0 &&
                trial.Tests==0 && trial.Persists==0 && trial.Writes.Count==0,"temporary preflight only");
            Console.WriteLine("PASS read-only preflight, two monitors, saved mode, exact Hz, scaling and stale selection");
        }
        // No actual ChangeDisplaySettingsEx call, including no CDS_TEST.
        private static void Inspect()
        {
            Console.WriteLine("READ ONLY primary screen "+Display.ReadDesktop(null,null));
            var devices=MonitorDevice.List();
            Console.WriteLine("READ ONLY present={0}",devices.Length);
            foreach(var d in devices)
            {
                if(d.Problem!=0) { Console.WriteLine("Skipped problem={0}",d.Problem);continue; }
                try
                {
                    var mode=Display.Probe(d.Id);
                    mode.VerifyTarget();
                    Console.WriteLine(mode.Preflight(true,NvidiaScale.ForDisplay(mode.DeviceName)));
                    Console.WriteLine("{0} {1} {2}",mode.DeviceName,mode.IsTrial ? "trial available" : "supports",mode.Description);
                }
                catch(InvalidOperationException e) { Console.WriteLine("Unavailable: "+e.Message); }
            }
        }
        private static void Replacement()
        {
            var f=new Fake();
            var original=f.Now;
            f.Now=Value(120);
            f.Modes.Add(Value(144,1440,1080));
            var choices=Display.ReplacementChoicesOn(f,Id,"link2",original,f.Now);
            Require(choices.Any(m=>m.Matches(Value(144,1440,1080))) &&
                choices.Single(m=>m.X==1568).Hz==144 && !choices.Any(m=>m.Matches(original)),
                "Replacement must match original refresh ceiling, not retained rate");
            Refused(()=>Display.ReplacementChoicesOn(f,Id,"other",original,f.Now));
            f.Now=Value(60);
            Refused(()=>Display.ReplacementChoicesOn(f,Id,"link2",original,Value(120)));
            Require(f.Tests==0 && f.Persists==0 && f.Writes.Count==0 && f.TrialProbes==0,"Read-only replacement selection");
            Console.WriteLine("PASS retained scheme list, original rate cap and exact screen identity");
        }
        private static void Reopen()
        {
            var f=new Fake();
            var before=f.Now;
            f.Now=f.Saved=Value();
            var device=new MonitorItem { Id=Id,Problem=22 };
            int readScale=1;
            Func<Display.Status> check=()=>Display.InspectRetainedOn(f,()=>new[]{device},n=>readScale,
                Id,"link2",before,Value(),true,true,3);
            Require(check().Label=="已保留","pinned to disabled target after restart");
            f.Saved=before;
            Require(check().Reason.Contains("保存"),"active and saved modes differ");
            f.Saved=f.Now=before;
            Require(check().Label=="待恢复","still disabled after driver reset");
            device.Problem=0;
            Require(check().Reason.Contains("缩放"),"original desktop alone does not prove scaling restored");
            readScale=3;
            Require(check().Label=="已恢复","all restored but record retained until explicit action");
            f.Now=f.Saved=Value();
            Require(check().Reason.Contains("已启用"),"monitor re-enabled independently");
            device.Problem=22;
            Require(check().Reason.Contains("缩放"),"scaling drift");
            readScale=0;
            Require(check().Label=="待核对","unknown scaling");
            f.Paths=new[]{"replaced"};
            Require(check().Label=="待核对" && check().Current.X==0,"never substitute the primary monitor");
            Require(f.Persists==0 && f.Writes.Count==0 && f.Tests==0,"checks never write");
            Console.WriteLine("PASS reopen retained display, desktop, stored mode, device identity and scaling without writes");
        }
        internal static int Main(string[] args)
        {
            try
            {
                if(args.Length==1 && args[0]=="--list") { Inspect();return 0; }
                if(args.Length==1 && args[0]=="--desktop")
                {
                    var status=Display.InspectDesktop();
                    Console.WriteLine("READ ONLY {0} {1} {2}",status.Label,status.Current,status.Reason);
                    return 0;
                }
                if(args.Length!=0) return 2;
                DesktopStatus();
                Replacement(); Reopen(); Preflight(); CustomPlan(); HomeReadout(); PersistedModes(); PersistentGuards(); SavedRestore(); SavedGuard(); AutoRestore(); RestoreRaces(); RefuseStaleRestore();
                Levels(); Reject(); Recheck(); Recovery(); Trial(); return 0;
            }
            catch(Exception e) { Console.Error.WriteLine(e);return 1; }
        }
    }
}
