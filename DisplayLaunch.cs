using System;

namespace LocalAceSwitch
{
    // Lives only while the explicit stretch window is open. Never adopt a
    // disabled device we did not change, even if another client races us.
    internal sealed class DisplayLaunch
    {
        private readonly Func<string,bool,bool> set;
        private string owned;
        private Action undoDisplay;
        internal bool Active { get { return owned!=null || undoDisplay!=null; } }
        internal bool MonitorPending { get { return owned!=null; } }
        internal bool ReEnabled { get; private set; }
        internal bool Confirmed { get; private set; }

        internal DisplayLaunch(Func<string,bool,bool> change) { set=change; }
        internal void Begin(string device,Action apply=null,Action undo=null)
        {
            if(Active || String.IsNullOrEmpty(device)) throw new InvalidOperationException("请先恢复当前监视器。");
            if((apply==null)!=(undo==null)) throw new ArgumentException("需要配对的显示设置与恢复操作。");
            ReEnabled=false;
            undoDisplay=undo;
            try
            {
                if(apply!=null) apply();
                if(!set(device,false)) throw new InvalidOperationException("监视器已经禁用，请刷新后核对。");
                owned=device;
            }
            catch { Restore(); throw; }
        }
        internal bool Accept(bool keep,Action launch)
        {
            if(Confirmed) throw new InvalidOperationException("本次拉伸已确认。");
            if(!Active) throw new InvalidOperationException("没有正在使用的拉伸设置。");
            if(!keep) { Restore(); return false; }
            if(launch!=null)
            {
                try { launch(); }
                catch { Restore(); throw; }
            }
            Confirmed=true;
            return true;
        }
        // Relinquish only after the exact undo information is safely on disk.
        internal void Retain(Action save)
        {
            if(!Confirmed || owned==null || save==null)
                throw new InvalidOperationException("尚未确认画面，不能保留拉伸。");
            save();
            owned=null;
            undoDisplay=null;
            Confirmed=false;
        }
        internal void Restore()
        {
            Confirmed=false;
            if(owned!=null)
            {
                set(owned,true);
                owned=null;
                ReEnabled=true;
            }
            if(undoDisplay!=null)
            {
                undoDisplay();
                undoDisplay=null;
            }
        }
    }
}
