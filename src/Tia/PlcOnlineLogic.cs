using System;

namespace TiaOpennessMcp.Tia
{
    /// <summary>What plc_go_offline does for a TIA Portal online state (OnlineState name). No Openness types, so it is testable offline.</summary>
    public static class PlcOnlineLogic
    {
        public const string ActionNone = "none";
        public const string ActionWait = "wait";
        public const string ActionNotConfirmed = "not_confirmed";
        public const string ActionGoOffline = "go_offline";

        // Offline: nothing to do. Connecting/Disconnecting: wait until TIA Portal settles, never disconnect mid-transition.
        // Any other state (Online, NotReachable, Incompatible, Protected) needs confirm, because going offline from a CPU in
        // HOLD (testing with breakpoints) puts it into STOP, and Openness cannot read the CPU operating state.
        public static string GoOfflineAction(string state, bool confirm)
        {
            if (string.Equals(state, "Offline", StringComparison.Ordinal)) return ActionNone;
            if (IsTransitional(state)) return ActionWait;
            return confirm ? ActionGoOffline : ActionNotConfirmed;
        }

        public static bool IsTransitional(string state) =>
            string.Equals(state, "Connecting", StringComparison.Ordinal) || string.Equals(state, "Disconnecting", StringComparison.Ordinal);

        public const string HoldNote =
            "Going offline does not write to the CPU, but a CPU in HOLD (testing with breakpoints in TIA Portal) always goes to STOP " +
            "when TIA Portal goes offline, and its non-retentive data is lost. Openness cannot read the CPU operating state, so " +
            "check that no breakpoint test is running before passing confirm: true.";
    }
}
