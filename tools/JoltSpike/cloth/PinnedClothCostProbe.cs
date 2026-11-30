using System;

namespace KhaozEngine.Attachments;

public static class PinnedClothCostProbe
{
    [ThreadStatic] private static Func<int, int>? _switch;

    public static Observer Observe(Func<int, int>? observer)
    {
        var previous = _switch;
        _switch = observer;
        return new(previous);
    }

    public static Region Enter(int phase)
    {
        var observer = _switch;
        return observer is null ? default : new(observer, observer(phase));
    }

    public readonly struct Region(Func<int, int> observer, int previous) : IDisposable
    {
        public void Dispose() => observer?.Invoke(previous);
    }

    public readonly struct Observer(Func<int, int>? previous) : IDisposable
    {
        public void Dispose() => _switch = previous;
    }
}
