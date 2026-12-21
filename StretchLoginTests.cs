using System;

namespace LocalAceSwitch
{
    internal static class StretchLoginTests
    {
        private static void Expect(bool ok) { if(!ok) throw new Exception("Login stretch gate failed"); }
        private static void Main()
        {
            const string display=@"DISPLAY\TEST\1234";
            string extra=new string('a',32);
            int direct=0, requests=0;
            Action original=()=>direct++;
            Func<string,Action,bool> accept=(id,launch)=>{ requests++; launch(); return true; };
            StretchChoice.Dispatch("china",new string[0],original,accept);
            StretchChoice.Dispatch("china",new[]{extra,display},original,accept);
            Expect(direct==2 && requests==0);
            StretchChoice.Dispatch("china",new[]{"china",display},original,accept);
            StretchChoice.Dispatch(extra,new[]{extra,display},original,accept);
            Expect(direct==4 && requests==2);
            StretchChoice.Dispatch("china",new[]{"china",display},original,(k,run)=>false);
            Expect(direct==4);
            Expect(!LoginStretchSession.Ready(Mode.Daily,false,"运行中"));
            Expect(!LoginStretchSession.Ready(Mode.Ace,true,"运行中"));
            Expect(!LoginStretchSession.Ready(null,false,"运行中"));
            Expect(!LoginStretchSession.Ready(Mode.Ace,false,"已停止"));
            Expect(LoginStretchSession.Ready(Mode.Ace,false,"运行中"));
            var option=new StartupOption { Key=GameStartup.China,Game=new GameInfo {IsValorant=true},ManagedOn=true,
                Available=true,Enabled=true };
            Expect(LoginStretchSession.Key(option)=="china");
            option.NativeOn=true;
            Expect(LoginStretchSession.Key(option)==null);
            option.NativeOn=false; option.ManagedOn=false;
            Expect(LoginStretchSession.Key(option)==null);
            option.ManagedOn=true;option.Shared=true;
            Expect(LoginStretchSession.Key(option)==null);
            option.Shared=false;option.Game=null;
            Expect(LoginStretchSession.Key(option)==null);
            option.Game=new GameInfo {Root=@"D:\Games\Other"};
            option.Key=GameStartup.Prefix+GameEntry.Id(option.Game);
            Expect(LoginStretchSession.Key(option)==GameEntry.Id(option.Game));
            option.Key=GameStartup.Prefix+extra;
            Expect(LoginStretchSession.Key(option)==null);
            Expect(!LoginStretchSession.Matches(new[]{"china",display},"china",display+"A"));
            Expect(!LoginStretchSession.Matches(new[]{extra,display},"china",display));
            Expect(LoginStretchSession.Matches(new[]{"china",display},"china",display));
            int later=0;
            StretchChoice.Dispatch("china",new[]{"switch",display},()=>later++,delegate {throw new Exception("double stretch");});
            Expect(later==1);
            Console.WriteLine("PASS opt-in per account, game and monitor; cancellation, mode, disabled, shared and stale startup gates (mock)");
        }
    }
}
