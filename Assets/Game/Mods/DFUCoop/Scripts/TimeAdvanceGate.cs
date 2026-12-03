// Co-op hook: lets a mod hold a time-advancing action (rest, fast travel) until it says "go".
//
// With nothing set on Intercept (single player, no co-op), TryIntercept returns false and the calling
// window runs exactly as in vanilla.

using System;

namespace DaggerfallWorkshop.Game
{
    public static class TimeAdvanceGate
    {
        public enum Kind : byte
        {
            Rest = 0,
            Travel = 1,
            RestUntilHealed = 2,
        }

        /// <summary>
        /// Set by the co-op mod. Return true to take over the request; then call proceed() when allowed, or never
        /// call it to abandon the request.
        /// destX / destY = travel destination map coordinates. For a fixed-hours rest destX = hours and destY = 1
        /// when loitering; both 0 for rest until healed.
        /// </summary>
        public static Func<Kind, int, int, Action, bool> Intercept;

        public static bool TryIntercept(Kind kind, int destX, int destY, Action proceed)
        {
            return Intercept != null && Intercept(kind, destX, destY, proceed);
        }
    }
}
