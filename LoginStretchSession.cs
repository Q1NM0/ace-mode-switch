using System;
using System.Linq;

namespace LocalAceSwitch
{
    // The elevated process only changes the chosen monitor. No executable path,
    // command or other launch instruction is accepted from the sign-in helper.
    internal sealed class LoginStretchSession
    {
        internal readonly string Id,Device;
        internal readonly GameInfo Game;
        internal readonly Action Open;
        internal bool Watchable { get { return Game.IsValorant || !String.IsNullOrEmpty(Game.SteamId); } }
        private LoginStretchSession(string id,string device,GameInfo game,Action open)
        { Id=id; Device=device; Game=game; Open=open; }

        internal static bool Ready(Mode? saved,bool pending,string driver)
        {
            return saved==Mode.Ace && !pending && driver=="运行中";
        }
        internal static bool Matches(string[] saved,string id,string monitor)
        {
            return saved!=null && saved.Length==2 && saved[0]==id && !String.IsNullOrEmpty(monitor) &&
                String.Equals(saved[1],monitor,StringComparison.OrdinalIgnoreCase);
        }
        internal static string Key(StartupOption option)
        {
            if(option==null || option.Game==null || !option.ManagedOn || !option.Enabled ||
                option.Shared || option.NativeOn || !option.Available) return null;
            if(option.Game.IsValorant) return option.Key==GameStartup.China ? "china" : null;
            string id=GameEntry.Id(option.Game);
            return GameEntry.IsId(id) && option.Key==GameStartup.Prefix+id ? id : null;
        }
        internal static LoginStretchSession Check(string id,Action open)
        {
            if(!InstallLocation.IsInstalled || (id!="china" && !GameEntry.IsId(id)) || open==null)
                throw new InvalidOperationException("无效的登录拉伸请求。");
            var saved=UserData.Current.ReadStretch();
            if(saved.Length!=2 || saved[0]!=id || !GameEntry.Ready())
                throw new InvalidOperationException("本次登录未启用拉伸。");
            var option=GameStartup.Scan().SingleOrDefault(x=>Key(x)==id);
            if(option==null) throw new InvalidOperationException("自启游戏已变更，请在「游戏自启」中重新核对。");
            var snapshot=Engine.Inspect();
            if(!Ready(snapshot.Saved,snapshot.Waiting,snapshot.Driver))
                throw new InvalidOperationException("本次登录 ACE 模式尚未就绪。");
            return new LoginStretchSession(id,saved[1],option.Game,open);
        }
        internal void Verify()
        {
            if(!Matches(UserData.Current.ReadStretch(),Id,Device) || !GameEntry.Ready() || Running())
                throw new InvalidOperationException("游戏已运行或自启设置已变化，已停止本次拉伸。");
            LoginBridge.CheckPending(Open);
        }
        internal bool Running()
        {
            if(Game.IsValorant) return ClientInfo.InSession("VALORANT-Win64-Shipping","VALORANT");
            return !String.IsNullOrEmpty(Game.SteamId) && GameEntry.AlreadyRunning(Game,null);
        }
    }
}
