using System;
using System.Runtime.InteropServices;

namespace LocalAceSwitch
{
    // No physical display or NVIDIA driver is accessed in this suite.
    internal static class NvidiaTrialTests
    {
        private static void Require(bool ok)
        {
            if(!ok) throw new Exception("Unexpected NVIDIA preview state");
        }
        private static void Reject(Action action)
        {
            try { action(); }
            catch(InvalidOperationException) { return; }
            throw new Exception("Unsafe preview accepted");
        }

        private sealed class State
        {
            internal uint Id=73;
            internal int Sessions,Reads,Attempts,Reverts,TryResult,RevertResult,ReadResult;
            internal NvidiaTrial.Timing Now=new NvidiaTrial.Timing {X=1920,Y=1080,XTotal=2200,YTotal=1125,
                LogicalHz=60,MilliHz=60000,Clock=14850};
            internal NvidiaTrial.Timing Next;
            internal State() { Next=Now; }
            internal NvidiaTrial Probe() { return new NvidiaTrial(()=>new Fake(this),60); }
        }
        private sealed class Fake : NvidiaTrial.Driver
        {
            private readonly State state;
            private bool started,closed;
            internal Fake(State value) { state=value; state.Sessions++; }
            internal override uint Id { get { return state.Id; } }
            internal override int Get(uint display,ref NvidiaTrial.Input input,out NvidiaTrial.Timing timing)
            {
                Require(!closed && display==73 && input.Version==0x10020 && input.Interlaced==0 && input.Format==0);
                state.Reads++;
                if(input.Type==0)
                {
                    Require(input.Width==0 && input.Height==0 && input.Rate==0);
                    timing=state.Now;
                }
                else
                {
                    Require(input.Type==1 && input.Width==1568 && input.Height==1080 &&
                        input.Rate==Math.Min(60,state.Now.MilliHz/1000f) && input.Scaling==1);
                    timing=state.Next;
                }
                return state.ReadResult;
            }
            internal override int Try(ref uint display,uint count,ref NvidiaTrial.Custom mode)
            {
                Require(!closed && !started && display==73 && count==1 && mode.Version==0x10090 &&
                    mode.Width==1568 && mode.Height==1080 && mode.Depth==32 && mode.Format==21 &&
                    mode.Left==0 && mode.Top==0 && mode.ViewWidth==1 && mode.ViewHeight==1 &&
                    mode.XRatio==1 && mode.YRatio==1 && mode.HardwareOnly==0 &&
                    mode.Timing.X==state.Next.X && mode.Timing.Clock==state.Next.Clock);
                state.Attempts++;
                started=state.TryResult==0;
                return state.TryResult;
            }
            internal override int Revert(ref uint display,uint count)
            {
                Require(!closed && started && display==73 && count==1);
                state.Reverts++;
                return state.RevertResult;
            }
            public override void Dispose()
            {
                Require(!closed);
                closed=true;
                state.Sessions--;
            }
        }

        internal static void Main()
        {
            Require(Marshal.SizeOf(typeof(NvidiaTrial.Input))==32 && Marshal.SizeOf(typeof(NvidiaTrial.Timing))==96 &&
                Marshal.SizeOf(typeof(NvidiaTrial.Custom))==144 &&
                Marshal.OffsetOf(typeof(NvidiaTrial.Custom),"Timing").ToInt32()==44 &&
                Marshal.OffsetOf(typeof(NvidiaTrial.Custom),"HardwareOnly").ToInt32()==140);
            var state=new State();
            var trial=state.Probe();
            trial.Restore();
            Require(state.Reads==2 && state.Sessions==0 && state.Attempts==0 && state.Reverts==0);
            trial.Apply();
            Reject(trial.Apply);
            Require(state.Sessions==1 && state.Reads==4 && state.Attempts==1);
            state.Id=74;
            Reject(trial.Restore);
            Require(state.Sessions==1 && state.Reverts==0);
            state.Id=73;
            state.RevertResult=-1;
            Reject(trial.Restore);
            Require(state.Sessions==1 && state.Reverts==1);
            state.RevertResult=0;
            trial.Restore();
            trial.Restore();
            Require(state.Sessions==0 && state.Reverts==2);

            state.Id=75;
            Reject(trial.Apply);
            state.Id=73;
            state.Next.Clock++;
            Reject(trial.Apply);
            state.Next=state.Now;
            state.Next.MilliHz++;
            Reject(trial.Apply);
            state.Next=state.Now;
            state.Next.XTotal--;
            Reject(trial.Apply);
            state.Next=state.Now;
            state.Next.Interlaced=1;
            Reject(trial.Apply);
            state.Next=state.Now;
            state.Next.X=1024;
            Reject(trial.Apply);
            state.ReadResult=-1;
            Reject(()=>state.Probe());
            Require(state.Attempts==1 && state.Sessions==0);

            state=new State();
            state.Now.MilliHz=59940;
            state.Next=state.Now;
            state.Next.X=1568;
            state.Next.XTotal=1728;
            state.Next.Clock=11664;
            trial=state.Probe();
            state.TryResult=-5;
            Reject(trial.Apply);
            trial.Restore();
            Require(state.Attempts==1 && state.Reverts==0 && state.Sessions==0);
            state.TryResult=0;
            trial.Apply();
            trial.Restore();
            Require(state.Attempts==2 && state.Reverts==1 && state.Sessions==0);
            Console.WriteLine("PASS NVIDIA single-output temporary mode, native/target timing, refresh limits and retry rollback (mock)");
        }
    }
}
