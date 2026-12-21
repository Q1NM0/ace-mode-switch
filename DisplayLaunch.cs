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
        private DateTime waitUntil;
        private bool seen;
        private int missing;
        internal bool Active { get { return owned!=null || undoDisplay!=null; } }
        internal bool MonitorPending { get { return owned!=null; } }
        internal bool ReEnabled { get; private set; }
        internal bool Watching { get; private set; }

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
            if(!Active) throw new InvalidOperationException("没有正在使用的拉伸设置。");
            if(!keep) { Restore(); return false; }
            if(launch!=null)
            {
                try { launch(); }
                catch { Restore(); throw; }
                seen=false;
                missing=0;
                waitUntil=DateTime.UtcNow.AddMinutes(10);
                Watching=true;
            }
            return true;
        }
        internal bool Due(DateTime now,bool game)
        {
            if(!Watching) return false;
            if(game) { seen=true; missing=0; return false; }
            return seen ? ++missing>=2 : now>=waitUntil;
        }
        internal void Restore()
        {
            Watching=false;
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
