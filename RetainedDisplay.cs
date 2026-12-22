using System;

namespace LocalAceSwitch
{
    // The durable record remains authoritative until every step succeeds.
    // Each step checks the current device state again on a later retry.
    internal static class RetainedDisplay
    {
        internal static bool IsShortcut(string[] args)
        {
            return args.Length==1 && args[0]=="--restore-display";
        }

        // The shortcut never accepts a file, device or settings from the caller.
        internal static T RestoreFromShortcut<T>(Func<T> read,Action<T> recover) where T:class
        {
            T saved=read();
            if(saved!=null) recover(saved);
            return saved;
        }

        // A display error cannot undo a successful save or imply the mode failed.
        internal static Exception Commit(bool daily,Action saveMode,Action restore)
        {
            saveMode();
            if(daily && restore!=null)
            {
                try { restore(); }
                catch(Exception e) { return e; }
            }
            return null;
        }

        internal static void Recover(Action enable,Action mode,Action scale,Action clear)
        {
            if(enable!=null) enable();
            mode();
            if(scale!=null) scale();
            clear();
        }
    }
}
