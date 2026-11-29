using System;

namespace KhaozEngine.Attachments;

public static class PinnedClothCostProbe
{
    [ThreadStatic] public static Func<int, int>? Switch;

    public static Region Enter(int phase)
    {
        var observer = Switch;
        return observer is null ? default : new(observer, observer(phase));
    }

    public readonly struct Region(Func<int, int> observer, int previous) : IDisposable
    {
        public void Dispose() => observer?.Invoke(previous);
    }
}
