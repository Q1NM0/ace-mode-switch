using System;

namespace LocalAceSwitch
{
    // Only reached from existing, validated ModeLogin entries in the interactive user session.
    internal static class StretchChoice
    {
        internal static void Open(string id,Action launch)
        {
            string[] saved;
            try { saved=UserData.Current.ReadStretch(); }
            catch(Exception)
            {
                // An unreadable optional preference must never cause a display change.
                Activity.Log("自启拉伸","未能读取选择，已跳过拉伸。");
                launch();
                return;
            }
            Dispatch(id,saved,delegate {
                if(saved.Length==2 && saved[0]==id)
                {
                    var current=UserData.Current.ReadStretch();
                    if(current.Length!=2 || current[0]!=id ||
                        !String.Equals(current[1],saved[1],StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("登录拉伸选择已变化，已取消本次启动。");
                }
                launch();
            },LoginBridge.Request);
        }
        internal static void Dispatch(string id,string[] saved,Action launch,Func<string,Action,bool> request)
        {
            // A declined/failed display request never falls through to an unconditional launch.
            if(saved!=null && saved.Length==2 && saved[0]==id) request(id,launch);
            else launch();
        }
    }
}
