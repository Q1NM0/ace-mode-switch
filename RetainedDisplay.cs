using System;

namespace LocalAceSwitch
{
    // The durable record remains authoritative until every step succeeds.
    // Each step checks the current device state again on a later retry.
    internal static class RetainedDisplay
    {
        internal static void Recover(Action enable,Action mode,Action scale,Action clear)
        {
            if(enable!=null) enable();
            mode();
            if(scale!=null) scale();
            clear();
        }
    }
}
