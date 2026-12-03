using System;

namespace CoopMod
{
    // Fired locally when another player agreed (OK or BAIL) to release this player from jail early.
    public static class JailReleaseSignal
    {
        public static event Action OnReleased;

        public static void Trigger()
        {
            OnReleased?.Invoke();
        }
    }
}
