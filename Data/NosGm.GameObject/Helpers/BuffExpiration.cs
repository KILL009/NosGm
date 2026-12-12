using System;

namespace NosGm.GameObject.Helpers
{
    internal static class BuffExpiration
    {
        // The server supplies its existing Rx timer; tests supply a manual
        // scheduler. Units and callback ordering remain unchanged.
        internal static IDisposable Schedule(int duration, Func<TimeSpan, Action, IDisposable> schedule, Action expire) =>
            schedule(TimeSpan.FromMilliseconds(duration * 100), expire);

        internal static void Execute(short cardId, int amuletMaxDurability, Action remove, Action followup)
        {
            if (cardId == 0 || amuletMaxDurability != 0) return;
            remove();
            followup();
        }
    }
}
