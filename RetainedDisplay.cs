using System;

namespace LocalAceSwitch
{
    // The durable record remains authoritative until every step succeeds.
    // Each step checks the current device state again on a later retry.
    internal static class RetainedDisplay
    {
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
