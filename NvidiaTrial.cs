using System;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace LocalAceSwitch
{
    // ScreenMode checks the unique active monitor, the missing Windows mode and
    // the resulting desktop resolution. Only a temporary NVIDIA trial is used.
    internal sealed class NvidiaTrial
    {
        private const uint Width=1568, Height=1080;
        private readonly Func<Driver> connect;
        private readonly int hz;
        private readonly uint id;
        private readonly object gate=new object();
        private Driver active;

        // NV_TIMING_INPUT v1. NV_TIMING_FLAG is three DWORDs on Windows (an
        // anonymous union between the interlace and preferred scaling fields).
        [StructLayout(LayoutKind.Sequential)]
        internal struct Input
        {
            internal uint Version,Width,Height;
            internal float Rate;
            internal uint Interlaced,Format,Scaling,Type;
        }

        // Preserve the entire driver-produced NV_TIMING, including NV_TIMINGEXT.
        [StructLayout(LayoutKind.Explicit,Size=96)]
        internal struct Timing
        {
            [FieldOffset(0)] internal ushort X;
            [FieldOffset(8)] internal ushort XTotal;
            [FieldOffset(12)] internal ushort Y;
            [FieldOffset(20)] internal ushort YTotal;
            [FieldOffset(24)] internal ushort Interlaced;
            [FieldOffset(28)] internal uint Clock; // 10 kHz units
            [FieldOffset(36)] internal ushort LogicalHz;
            [FieldOffset(40)] internal uint MilliHz;
        }

        // NV_CUSTOM_DISPLAY v1. Source dimensions describe the Windows desktop;
        // automatic scan-out timing can still be the panel's native resolution.
        [StructLayout(LayoutKind.Sequential)]
        internal struct Custom
        {
            internal uint Version,Width,Height,Depth,Format;
            internal float Left,Top,ViewWidth,ViewHeight,XRatio,YRatio;
            internal Timing Timing;
            internal uint HardwareOnly;
        }

        internal abstract class Driver : IDisposable
        {
            internal abstract uint Id { get; }
            internal abstract int Get(uint display,ref Input input,out Timing timing);
            internal abstract int Try(ref uint display,uint count,ref Custom mode);
            internal abstract int Revert(ref uint display,uint count);
            public abstract void Dispose();
        }

        private sealed class Native : Driver
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int GetTiming(uint display,ref Input input,out Timing timing);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int TryCustomDisplay(ref uint display,uint count,ref Custom mode);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int RevertCustomDisplayTrial(ref uint display,uint count);
            private readonly NvSession session;
            private readonly GetTiming get;
            private readonly TryCustomDisplay preview;
            private readonly RevertCustomDisplayTrial revert;

            internal Native(string device)
            {
                session=new NvSession(device);
                try
                {
                    // Resolve the rollback API before starting a trial.
                    get=session.Api<GetTiming>(0x175167e9);
                    preview=session.Api<TryCustomDisplay>(0x1f7db630);
                    revert=session.Api<RevertCustomDisplayTrial>(0xcbbd40f0);
                }
                catch { session.Dispose(); throw; }
            }
            internal override uint Id { get { return session.Id; } }
            internal override int Get(uint display,ref Input input,out Timing timing)
            { return get(display,ref input,out timing); }
            internal override int Try(ref uint display,uint count,ref Custom mode)
            { return preview(ref display,count,ref mode); }
            internal override int Revert(ref uint display,uint count) { return revert(ref display,count); }
            public override void Dispose() { session.Dispose(); }
        }

        internal static NvidiaTrial Probe(string deviceName,int hz)
        {
            if(!Regex.IsMatch(deviceName??"",@"\A\\\\\.\\DISPLAY[0-9]+\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                throw new InvalidOperationException("无法确认目标监视器。");
            return new NvidiaTrial(()=>{
                try { return new Native(deviceName); }
                catch(Exception e) { throw new InvalidOperationException("当前驱动无法提供 NVIDIA 临时分辨率预览。",e); }
            },hz);
        }

        internal NvidiaTrial(Func<Driver> open,int rate)
        {
            if(rate<2 || rate>UInt16.MaxValue)
                throw new InvalidOperationException("无法确认屏幕当前刷新率。");
            connect=open;
            hz=rate;
            using(var driver=connect())
            {
                id=driver.Id;
                Prepare(driver);
            }
        }

        private static uint Version(Type type) { return (uint)Marshal.SizeOf(type)|0x10000u; }

        private void Verify(Driver driver)
        {
            if(id==0 || driver.Id!=id)
                throw new InvalidOperationException("显示输出已变化，请重新核对监视器。");
        }

        private Timing Read(Driver driver,Input request)
        {
            request.Version=Version(typeof(Input));
            Timing t;
            int result=driver.Get(id,ref request,out t);
            if(result!=0 || t.Interlaced!=0 || t.X==0 || t.Y==0 || t.XTotal<=t.X || t.YTotal<=t.Y ||
                t.Clock==0 || t.MilliHz==0 || Math.Abs((long)t.MilliHz-hz*1000L)>=1000 ||
                Math.Abs(t.LogicalHz-hz)>1)
                throw new InvalidOperationException("NVIDIA 未提供与当前 "+hz+" Hz 匹配的逐行显示时序。");
            return t;
        }

        private Custom Prepare(Driver driver)
        {
            Verify(driver);
            var current=Read(driver,new Input()); // NV_TIMING_OVERRIDE_CURRENT
            var mode=new Custom { Version=Version(typeof(Custom)),Width=Width,Height=Height,
                Depth=32,Format=21,ViewWidth=1,ViewHeight=1,XRatio=1,YRatio=1 };
            // NV_TIMING_OVERRIDE_AUTO with NV_SCALING_MONITOR_SCALING. Never
            // fabricate timings or force a custom blanking interval.
            mode.Timing=Read(driver,new Input { Width=Width,Height=Height,Type=1,Scaling=1,
                Rate=Math.Min(hz,current.MilliHz/1000f) });
            var next=mode.Timing;
            if(!((next.X==Width && next.Y==Height) || (next.X==current.X && next.Y==current.Y)) ||
                next.Clock>current.Clock || next.MilliHz>current.MilliHz ||
                (ulong)next.Clock*current.XTotal*current.YTotal>(ulong)current.Clock*next.XTotal*next.YTotal)
                throw new InvalidOperationException("驱动未提供可在原时钟和刷新率范围内使用的 1568 × 1080 时序。");
            return mode;
        }

        internal void Apply()
        {
            lock(gate)
            {
                if(active!=null) throw new InvalidOperationException("请先恢复原分辨率。");
                var driver=connect();
                try
                {
                    var mode=Prepare(driver);
                    uint display=id;
                    int result=driver.Try(ref display,1,ref mode);
                    if(result!=0)
                        throw new InvalidOperationException("NVIDIA 未能临时添加 1568 × 1080（代码 "+result+"）。");
                    active=driver;
                }
                finally { if(active==null) driver.Dispose(); }
            }
        }

        internal void Restore()
        {
            lock(gate)
            {
                if(active==null) return;
                // Keep both the original session and the retry path on failure.
                using(var now=connect()) Verify(now);
                uint display=id;
                int result=active.Revert(ref display,1);
                if(result!=0)
                    throw new InvalidOperationException("NVIDIA 未能撤销临时分辨率，请重试（代码 "+result+"）。");
                active.Dispose();
                active=null;
            }
        }
    }
}
