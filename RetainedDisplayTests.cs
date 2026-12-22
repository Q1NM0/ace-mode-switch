using System;
using System.Collections.Generic;

namespace LocalAceSwitch
{
    internal static class RetainedDisplayTests
    {
        private static void Assert(bool condition) { if(!condition) throw new Exception("Display recovery sequence"); }
        private static void Main()
        {
            Assert(RetainedDisplay.IsShortcut(new[]{"--restore-display"}));
            Assert(!RetainedDisplay.IsShortcut(new string[0]) &&
                !RetainedDisplay.IsShortcut(new[]{"--restore-display","some-file"}) &&
                !RetainedDisplay.IsShortcut(new[]{"--tray"}));
            int attempts=0;
            Assert(RetainedDisplay.RestoreFromShortcut<string>(()=>null,x=>attempts++)==null && attempts==0);
            Assert(RetainedDisplay.RestoreFromShortcut(()=>"original",x=>attempts++)=="original" && attempts==1);
            try { RetainedDisplay.RestoreFromShortcut(()=>"original",x=>{throw new InvalidOperationException();}); Assert(false); }
            catch(InvalidOperationException) {}
            int saved=0,recovered=0;
            Action commit=()=>saved++;
            Action recover=()=>{ Assert(saved==3); recovered++; };
            Assert(RetainedDisplay.Commit(false,commit,recover)==null && recovered==0);
            Assert(RetainedDisplay.Commit(true,commit,null)==null && recovered==0);
            var faultOnSave=new InvalidOperationException("mode");
            try { RetainedDisplay.Commit(true,()=>{throw faultOnSave;},recover); Assert(false); }
            catch(InvalidOperationException e) { Assert(e==faultOnSave && recovered==0); }
            Assert(RetainedDisplay.Commit(true,commit,recover)==null && recovered==1);
            var faultOnRestore=new InvalidOperationException("display");
            Assert(RetainedDisplay.Commit(true,commit,()=>{throw faultOnRestore;})==faultOnRestore && saved==4);
            Console.WriteLine("PASS daily only, after commit, optional record, mode and display failures distinguished");
            foreach(var fault in new[]{"none","monitor","display","scale","delete"})
            {
                bool failed=false;
                var calls=new List<string>();
                Action<string> step=x=>{calls.Add(x); if(!failed && fault==x) { failed=true; throw new InvalidOperationException(); }};
                Action restore=()=>RetainedDisplay.Recover(()=>step("monitor"),()=>step("display"),()=>step("scale"),()=>step("delete"));
                try { restore(); Assert(fault=="none"); }
                catch(InvalidOperationException)
                {
                    Assert(fault!="none" && calls[calls.Count-1]==fault);
                    Assert(fault=="delete" || !calls.Contains("delete"));
                    calls.Clear();
                    restore();
                }
                Assert(String.Join(" ",calls)=="monitor display scale delete");
            }
            Console.WriteLine("PASS recovery order, every partial failure keeps a retry, clear only on success");
            int reads=0;
            Func<string> display=()=>{reads++;return "分辨率　已恢复\n刷新率　待核对";};
            Func<bool> scale=()=>{reads++;return false;};
            var missing=RetainedDisplay.Checks(()=>{throw new InvalidOperationException();},display,scale);
            Assert(missing.Contains("监视器　待核对") && missing.Contains("刷新率　未核实") &&
                missing.Contains("缩放　未核实") && reads==0);
            var partial=RetainedDisplay.Checks(()=>{},display,scale);
            Assert(partial.Contains("监视器　已启用") && partial.Contains("分辨率　已恢复") &&
                partial.Contains("刷新率　待核对") && partial.Contains("缩放　待核对") && reads==2);
            var manual=RetainedDisplay.Checks(()=>{},()=>{throw new Exception();},null);
            Assert(manual.Contains("分辨率　未核实") && manual.Contains("缩放　未改动"));
            var conflict=RetainedDisplay.Checks(()=>{},display,()=>{throw new Exception();});
            Assert(conflict.Contains("缩放　未核实"));
            Console.WriteLine("PASS independent display recovery checks and unavailable monitor guard");
        }
    }
}
