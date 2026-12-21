using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace LocalAceSwitch
{
    internal sealed class MonitorItem
    {
        internal string Id,Name;
        internal int Problem;
    }

    // A monitor devnode is not a display adapter, a logical display number
    // or a power switch. Only the selected present monitor can be addressed.
    internal static class MonitorDevice
    {
        private static readonly Guid MonitorClass=new Guid("4d36e96e-e325-11ce-bfc1-08002be10318");
        private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        private static readonly object Gate=new object();
        private static readonly Regex FullId=new Regex(
            @"\ADISPLAY\\[A-Z0-9_&.-]+\\[A-Z0-9_&.-]+\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        private const int Disabled=22;
        private const int Tries=16;
        internal sealed class Node
        {
            internal Guid Class;
            internal bool Present;
            internal string Id,Name;
            internal uint Instance;
            internal int Problem;
        }
        internal abstract class Backend
        {
            internal abstract Node[] Scan();
            internal abstract uint Request(Node node,bool enabled);
            internal abstract void Wait();
        }
        private static bool ValidId(string id)
        {
            return id!=null && id.Length<200 && FullId.IsMatch(id) && !id.Contains("..") && !id.Contains(@"\.");
        }
        private static bool Allowed(Node node)
        {
            return node!=null && node.Present && node.Class==MonitorClass && ValidId(node.Id);
        }
        private static Node[] Present(Backend backend)
        {
            var items=backend.Scan().Where(Allowed).ToArray();
            var seen=new HashSet<string>(Same);
            if (items.Any(x=>!seen.Add(x.Id)))
                throw new InvalidOperationException("发现重复的监视器实例，无法确定目标。请刷新后重试。");
            return items;
        }
        internal static MonitorItem[] List()
        {
            lock (Gate) return ListOn(new Windows());
        }
        internal static MonitorItem[] ListOn(Backend backend)
        {
            return Present(backend).Select(n=>new MonitorItem {
                Id=n.Id, Name=String.IsNullOrWhiteSpace(n.Name) ? "监视器" : n.Name, Problem=n.Problem
            }).OrderBy(x=>x.Name,Same).ThenBy(x=>x.Id,Same).ToArray();
        }
        private static Node Find(Backend backend,string id,Node expected)
        {
            var item=Present(backend).SingleOrDefault(n=>Same.Equals(n.Id,id));
            if (item==null || (expected!=null && item.Instance!=expected.Instance))
                throw new InvalidOperationException("监视器未连接或设备已更换。请重新选择。");
            if (item.Problem!=0 && item.Problem!=Disabled)
                throw new InvalidOperationException("监视器状态异常，请先在设备管理器中检查。");
            return item;
        }
        private static bool Confirm(Backend backend,Node before,int expected)
        {
            // Re-enumerate, never infer success from the API return code.
            int consecutive=0;
            for(int i=0;i<Tries;i++)
            {
                if (i!=0) backend.Wait();
                try
                {
                    var node=Find(backend,before.Id,before);
                    consecutive=node.Problem==expected ? consecutive+1 : 0;
                    if(consecutive>=(expected==0 ? 2 : 1)) return true;
                }
                catch(InvalidOperationException)
                {
                    if(expected!=0) throw;
                    // An enabled monitor may briefly disappear while Windows
                    // rebuilds the desktop. Only re-read the original instance.
                    consecutive=0;
                }
            }
            return false;
        }
        private static bool UndoDisable(Backend backend,Node before)
        {
            try
            {
                var current=Find(backend,before.Id,before);
                if(current.Problem==Disabled) backend.Request(current,true);
                return Confirm(backend,before,0);
            }
            catch(Exception) { return false; }
        }
        private static void RequireEnabled(Backend backend,Node before,uint result)
        {
            if(Confirm(backend,before,0)) return;
            string code=result==0 ? "" : "（Windows 代码 0x"+result.ToString("X")+"）";
            throw new InvalidOperationException("未能确认原监视器已启用"+code+"。请重新连接后重试，或在设备管理器中手动检查。");
        }
        internal static void VerifyEnabled(string id)
        {
            lock(Gate) VerifyEnabledOn(new Windows(),id);
        }
        internal static void VerifyEnabledOn(Backend backend,string id)
        {
            if(!ValidId(id)) throw new InvalidOperationException("请选择列表中的监视器。");
            RequireEnabled(backend,Find(backend,id,null),0);
        }
        internal static bool Set(string id,bool enabled)
        {
            lock(Gate) return SetOn(new Windows(),id,enabled);
        }
        internal static bool DisableForRestart(string id)
        {
            lock(Gate) return SetOn(new Windows(true),id,false);
        }
        internal static uint DisableFlags(bool persist)
        {
            const uint NoDisableUI=0x4, Persist=0x8; // cfgmgr32.h, never force or disable hardware.
            return NoDisableUI | (persist?Persist:0u);
        }
        internal static bool SetOn(Backend backend,string id,bool enabled)
        {
            if (!ValidId(id)) throw new InvalidOperationException("请选择列表中的监视器。");
            var before=Find(backend,id,null);
            if(enabled)
            {
                // Enabling is itself recovery. Even a failing API call may
                // have succeeded, so never issue a compensating disable.
                var current=before.Problem==Disabled ? Find(backend,id,before) : before;
                bool requested=current.Problem==Disabled;
                RequireEnabled(backend,before,requested ? backend.Request(current,true) : 0u);
                return requested;
            }
            if (before.Problem==Disabled) return false;
            var now=Find(backend,id,before);
            if (now.Problem==Disabled) return false;
            // Request validates the live node once more. A preflight exception
            // must not trigger an inverse write for somebody else's change.
            uint result=backend.Request(now,false);
            if (result==0)
            {
                try { if (Confirm(backend,before,Disabled)) return true; }
                catch (InvalidOperationException) { /* Check identity again before restoring. */ }
            }
            string reason=result==0 ? "无法确认监视器状态。" :
                "Windows 未完成监视器切换（代码 0x"+result.ToString("X")+"）。";
            throw new InvalidOperationException(reason+(UndoDisable(backend,before) ?
                "已确认监视器处于原状态。" : "无法确认是否恢复，请在设备管理器中手动检查该监视器。"));
        }

        private sealed class Windows : Backend
        {
            private const uint PresentOnly=2; // DIGCF_PRESENT, never DIGCF_ALLCLASSES
            private const uint HasProblem=0x400;
            private readonly bool persist;
            internal Windows(bool keepDisabled=false) { persist=keepDisabled; }
            private const int NoMoreItems=259;
            private const uint FriendlyName=12,Description=0;
            [StructLayout(LayoutKind.Sequential)]
            private struct DeviceData
            {
                internal uint Size;
                internal Guid Class;
                internal uint Instance;
                internal UIntPtr Reserved;
            }
            [DllImport("setupapi.dll", ExactSpelling=true, SetLastError=true)]
            private static extern IntPtr SetupDiGetClassDevsW(ref Guid cls,IntPtr enumerator,IntPtr parent,uint flags);
            [DllImport("setupapi.dll", ExactSpelling=true, SetLastError=true)]
            private static extern bool SetupDiEnumDeviceInfo(IntPtr set,uint index,ref DeviceData data);
            [DllImport("setupapi.dll", ExactSpelling=true, SetLastError=true)]
            private static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set,ref DeviceData data,
                uint property,out uint type,[Out] byte[] buffer,uint size,out uint required);
            [DllImport("setupapi.dll", ExactSpelling=true)]
            private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
            [DllImport("cfgmgr32.dll", ExactSpelling=true, CharSet=CharSet.Unicode)]
            private static extern uint CM_Get_Device_IDW(uint instance,StringBuilder id,uint length,uint flags);
            [DllImport("cfgmgr32.dll", ExactSpelling=true)]
            private static extern uint CM_Get_DevNode_Status(out uint status,out uint problem,uint instance,uint flags);
            [DllImport("cfgmgr32.dll", ExactSpelling=true)]
            private static extern uint CM_Disable_DevNode(uint instance,uint flags);
            [DllImport("cfgmgr32.dll", ExactSpelling=true)]
            private static extern uint CM_Enable_DevNode(uint instance,uint flags);

            private static string Text(IntPtr set,ref DeviceData data,uint property)
            {
                uint kind,length;
                var buffer=new byte[2048];
                if (!SetupDiGetDeviceRegistryPropertyW(set,ref data,property,out kind,buffer,(uint)buffer.Length,out length)
                    || kind!=1 || length<2 || length>buffer.Length || (length&1)!=0) return null;
                var name=Encoding.Unicode.GetString(buffer,0,(int)length).TrimEnd('\0').Trim();
                return name.Length==0 || name.Length>200 || name.Any(Char.IsControl) ? null : name;
            }
            private static string ReadId(uint instance)
            {
                var id=new StringBuilder(200);
                if(CM_Get_Device_IDW(instance,id,(uint)id.Capacity,0)!=0)
                    throw new InvalidOperationException("无法核对监视器实例，请刷新后重试。");
                return id.ToString();
            }
            private static int Status(uint instance)
            {
                uint status,problem;
                if(CM_Get_DevNode_Status(out status,out problem,instance,0)!=0) return -1;
                if((status & HasProblem)==0) return 0;
                return problem>0 && problem<=Int32.MaxValue ? (int)problem : -1;
            }
            internal override Node[] Scan()
            {
                var cls=MonitorClass;
                var set=SetupDiGetClassDevsW(ref cls,IntPtr.Zero,IntPtr.Zero,PresentOnly);
                if(set==IntPtr.Zero || set==new IntPtr(-1)) throw new InvalidOperationException("无法读取在场监视器。");
                try
                {
                    var nodes=new List<Node>();
                    for(uint i=0;;i++)
                    {
                        var data=new DeviceData{Size=(uint)Marshal.SizeOf(typeof(DeviceData))};
                        if(!SetupDiEnumDeviceInfo(set,i,ref data))
                        {
                            if(Marshal.GetLastWin32Error()==NoMoreItems) break;
                            throw new InvalidOperationException("无法完整枚举监视器。请刷新后重试。");
                        }
                        if(data.Class!=MonitorClass) continue;
                        string id=ReadId(data.Instance);
                        if(!ValidId(id)) continue;
                        nodes.Add(new Node{Present=true,Class=data.Class,Instance=data.Instance,Id=id,
                            Name=Text(set,ref data,FriendlyName) ?? Text(set,ref data,Description),
                            Problem=Status(data.Instance)});
                    }
                    return nodes.ToArray();
                }
                finally { SetupDiDestroyDeviceInfoList(set); }
            }
            internal override uint Request(Node node,bool enabled)
            {
                if (!Allowed(node) || node.Problem!=(enabled ? Disabled : 0) ||
                    !Same.Equals(node.Id,ReadId(node.Instance)) || node.Problem!=Status(node.Instance))
                    throw new InvalidOperationException("监视器状态已发生变化，请刷新后重试。");
                return enabled ? CM_Enable_DevNode(node.Instance,0) : CM_Disable_DevNode(node.Instance,DisableFlags(persist));
            }
            internal override void Wait() { Thread.Sleep(125); }
        }
    }
}
