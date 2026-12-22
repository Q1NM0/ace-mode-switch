using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace LocalAceSwitch
{
    // Build a fresh link in memory. Never load or replace another desktop file.
    internal static class RecoveryLink
    {
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLink
        {
            void GetPath(); void GetIDList(); void SetIDList(); void GetDescription();
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory();
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
            void GetArguments();
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(); void SetHotkey(); void GetShowCmd(); void SetShowCmd();
            void GetIconLocation(); void SetIconLocation(); void SetRelativePath(); void Resolve();
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
        [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistStream
        {
            void GetClassID(); void IsDirty(); void Load();
            void Save(IStream stream,[MarshalAs(UnmanagedType.Bool)] bool clear);
            void GetSizeMax();
        }
        [DllImport("ole32.dll",PreserveSig=false)]
        private static extern void CreateStreamOnHGlobal(IntPtr memory,bool own,out IStream result);

        internal static void Create(string folder,string target)
        {
            if(String.IsNullOrEmpty(folder) || !Directory.Exists(folder) ||
               !Path.IsPathRooted(target) || !File.Exists(target))
                throw new IOException("桌面或原程序不可用。");
            IStream stream=null;
            object shell=null;
            try
            {
                shell=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true));
                var link=(IShellLink)shell;
                link.SetPath(target);
                link.SetWorkingDirectory(Path.GetDirectoryName(target));
                link.SetArguments("--restore-display");
                link.SetDescription("仅恢复 ACE 模式切换保存的显示设置");
                CreateStreamOnHGlobal(IntPtr.Zero,true,out stream);
                ((IPersistStream)shell).Save(stream,true);
                System.Runtime.InteropServices.ComTypes.STATSTG stat;
                stream.Stat(out stat,1);
                if(stat.cbSize<76 || stat.cbSize>1024*1024) throw new IOException("无法生成快捷方式。");
                byte[] data=new byte[(int)stat.cbSize];
                stream.Seek(0,0,IntPtr.Zero);
                stream.Read(data,data.Length,IntPtr.Zero);
                using(var file=new FileStream(Path.Combine(folder,"恢复显示设置.lnk"),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    file.Write(data,0,data.Length);
            }
            finally
            {
                if(stream!=null) Marshal.FinalReleaseComObject(stream);
                if(shell!=null) Marshal.FinalReleaseComObject(shell);
            }
        }
    }
}
