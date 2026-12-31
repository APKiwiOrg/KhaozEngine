using System;

namespace KhaozEngine.Physics;

internal sealed class WeakMeshArray<T>(Func<T[]> build)
{
    readonly WeakReference<T[]> _cache = new(null!);

    internal T[] Value
    {
        get
        {
            if (_cache.TryGetTarget(out var array)) return array;
            lock (_cache)
            {
                if (_cache.TryGetTarget(out array)) return array;
                array = build();
                _cache.SetTarget(array);
                return array;
            }
        }
    }
}
