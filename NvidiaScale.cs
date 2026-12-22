using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LocalAceSwitch
{
    // Windows x64. Only use the driver installed in System32. Functions and ABI
    // are from NVIDIA's public nvapi_interface.h and nvapi.h (display control).
    internal sealed class NvSession : IDisposable
    {
        [DllImport("nvapi64.dll",CallingConvention=CallingConvention.Cdecl,ExactSpelling=true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr nvapi_QueryInterface(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int Control();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]
        private delegate int DisplayId(string name,out uint displayId);
        private Control unload;
        internal readonly uint Id;
        internal T Api<T>(uint id) where T:class
        {
            var address=nvapi_QueryInterface(id);
            if(address==IntPtr.Zero) throw new NotSupportedException("当前 NVIDIA 驱动不支持此操作。");
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
        }
        internal NvSession(string device)
        {
            var release=Api<Control>(0xd22bdd7e);
            if(Api<Control>(0x0150e828)()!=0) throw new NotSupportedException("未能连接 NVIDIA 驱动。");
            unload=release;
            try
            {
                if(Api<DisplayId>(0xae457190)(device,out Id)!=0 || Id==0)
                    throw new NotSupportedException("无法匹配 NVIDIA 显示输出。");
            }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            if(unload!=null) { unload(); unload=null; }
        }
    }

    internal sealed class NvidiaScale
    {
        private const int MonitorFullScreen=1; // NV_SCALING_MONITOR_SCALING (Balanced - Full Screen)
        internal readonly int Original;
        internal static bool ValidOriginal(int value)
        {
            return value==MonitorFullScreen || value==2 || value==3 || (value>=5 && value<=8);
        }
        internal bool Supported { get { return ValidOriginal(Original); } }
        private readonly Func<int> read;
        private readonly Action<int,int> change;
        private bool changed;
        internal bool NeedsRestore { get { return changed; } }
        private NvidiaScale(Func<int> get,Action<int,int> set)
        {
            read=get; change=set;
            try { Original=get(); }
            catch(Exception) { Original=0; }
        }
        internal static NvidiaScale Capture(Func<int> get,Action<int,int> set)
        {
            return new NvidiaScale(get,set);
        }
        internal static NvidiaScale ForDisplay(string device)
        {
            uint identity=0;
            Func<int,int,int> config=(expected,value)=>{
                using(var s=new NvSession(device))
                using(var paths=new Config())
                {
                    if(identity!=0 && s.Id!=identity) throw new InvalidOperationException("显示输出已变更，请重新选择。");
                    identity=s.Id;
                    return paths.Access(s,expected,value);
                }
            };
            return Capture(()=>config(0,0),(expected,value)=>config(expected,value));
        }
        // Keep the display ID captured by ForDisplay. A stale preview must
        // not silently pick a new scaling mode or another physical output.
        internal void VerifyBeforeApply(bool manual)
        {
            if(!Supported)
            {
                if(!manual) throw new InvalidOperationException("请先手动核对全屏缩放。");
                return;
            }
            if(read()!=Original)
                throw new InvalidOperationException("缩放已变化，请刷新后重新确认。");
        }
        internal void Apply()
        {
            if(!Supported) return;
            var before=read();
            if(before==MonitorFullScreen) return;
            if(before!=Original) throw new InvalidOperationException("缩放模式已变化，请重新打开拉伸窗口。");
            changed=true;
            change(before,MonitorFullScreen);
            if(read()!=MonitorFullScreen) throw new InvalidOperationException("显卡未确认显示器全屏缩放。");
        }
        private void RestoreFullScreen(int original)
        {
            change(MonitorFullScreen,original);
            if(read()!=original) throw new InvalidOperationException("请在 NVIDIA 应用中核对原缩放模式。");
        }
        internal static void RestoreSaved(string device,int original)
        {
            RestoreSavedOn(ForDisplay(device),original);
        }
        internal static void RestoreSavedOn(NvidiaScale display,int original)
        {
            if(!ValidOriginal(original) || !display.Supported)
                throw new InvalidOperationException("无法核对之前的 NVIDIA 缩放模式，请检查显卡设置。");
            // Capture binds the output ID. Read again before the compare-and-set
            // so a later manual edit is not overwritten during reconnection.
            var current=display.read();
            if(current==original) return;
            if(display.Original!=MonitorFullScreen || current!=MonitorFullScreen)
                throw new InvalidOperationException("缩放模式已发生变化，已保留当前设置。");
            display.RestoreFullScreen(original);
        }
        internal void Restore()
        {
            if(!changed) return;
            var current=read();
            if(current==0 || current==255) throw new InvalidOperationException("无法确认原缩放模式，请重新核对。");
            // Do not overwrite a third-party change made since the game started.
            if(current!=Original && current!=MonitorFullScreen) return;
            if(current==MonitorFullScreen && Original!=current) RestoreFullScreen(Original);
            changed=false;
        }
        internal void VerifyRestored()
        {
            if(changed) throw new InvalidOperationException("NVIDIA 缩放已被手动更改，请核对原设置后重试。");
        }

        // Query the complete current topology in three passes. Never pass a
        // partial path list to SetDisplayConfig or request persistence/reload.
        private sealed class Config : IDisposable
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int ReadConfig(ref uint count,IntPtr paths);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int SetConfig(uint count,IntPtr paths,uint flags);

            // Sizes and offsets for NV_DISPLAYCONFIG_PATH_INFO_V2 (48 bytes),
            // PATH_TARGET_INFO_V2 (24), SOURCE_MODE_INFO_V1 (32) and
            // PATH_ADVANCED_TARGET_INFO_V1 (128 including the 96-byte timing).
            private const int PathSize=48,TargetSize=24,DetailsSize=128;
            private readonly List<IntPtr> blocks=new List<IntPtr>();
            private IntPtr Allocate(int bytes)
            {
                var mem=Marshal.AllocHGlobal(bytes);
                blocks.Add(mem);
                Marshal.Copy(new byte[bytes],0,mem,bytes);
                return mem;
            }
            public void Dispose()
            {
                foreach(var b in blocks) Marshal.FreeHGlobal(b);
                blocks.Clear();
            }
            private static void Check(bool ok)
            {
                if(!ok) throw new InvalidOperationException("无法核对 NVIDIA 显示配置，请检查显示器连接和缩放设置。");
            }
            internal int Access(NvSession api,int expected,int value)
            {
                var get=api.Api<ReadConfig>(0x11abccf8);
                uint n=0;
                Check(IntPtr.Size==8 && get(ref n,IntPtr.Zero)==0 && n>0 && n<=32);
                int count=(int)n;
                var paths=Allocate(count*PathSize);
                for(int i=0;i<count;i++) Marshal.WriteInt32(paths,i*PathSize,PathSize|(2<<16));
                Check(get(ref n,paths)==0 && n==count);
                var targets=new IntPtr[count];
                var advanced=new IntPtr[count];
                var sources=new IntPtr[count];
                for(int i=0;i<count;i++)
                {
                    var path=IntPtr.Add(paths,i*PathSize);
                    // Leave mixed-vendor and cloned paths to the user's control panel.
                    Check(Marshal.ReadInt32(path,8)==1 && (Marshal.ReadInt32(path,32)&1)==0);
                    targets[i]=Allocate(TargetSize);
                    sources[i]=Allocate(32);
                    advanced[i]=Allocate(DetailsSize);
                    Marshal.WriteInt32(advanced[i],DetailsSize|(1<<16));
                    Marshal.WriteIntPtr(targets[i],8,advanced[i]);
                    Marshal.WriteIntPtr(path,16,targets[i]);
                    Marshal.WriteIntPtr(path,24,sources[i]);
                }
                Check(get(ref n,paths)==0 && n==count);
                IntPtr match=IntPtr.Zero;
                for(int i=0;i<count;i++)
                {
                    var path=IntPtr.Add(paths,i*PathSize);
                    Check(Marshal.ReadInt32(path,8)==1 && Marshal.ReadIntPtr(path,16)==targets[i] &&
                        Marshal.ReadIntPtr(path,24)==sources[i] && Marshal.ReadIntPtr(targets[i],8)==advanced[i] &&
                        (Marshal.ReadInt32(path,32)&1)==0);
                    if((uint)Marshal.ReadInt32(targets[i])==api.Id)
                    {
                        Check(match==IntPtr.Zero);
                        match=advanced[i];
                    }
                }
                Check(match!=IntPtr.Zero);
                int current=Marshal.ReadInt32(match,8);
                if(value!=0)
                {
                    Check(current==expected);
                    Marshal.WriteInt32(match,8,value);
                    var set=api.Api<SetConfig>(0x5d8cf8de);
                    if(set(n,paths,1)!=0 || set(n,paths,0)!=0)
                        throw new InvalidOperationException("NVIDIA 驱动未接受缩放设置。请核对显示模式。");
                }
                return current;
            }
        }
    }
}
