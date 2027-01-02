using System;

namespace KhaozEngine.MapDoc.Surfaces;

/// <summary>Counts the patches encoded and the patch digests computed on one thread, for tests.</summary>
internal sealed class MapPatchDigestWork
{
    [ThreadStatic] static MapPatchDigestWork? t_current;
    internal static MapPatchDigestWork? Current => t_current;
    internal int Digests;
    internal int Encodings;

    internal IDisposable ObserveForTests() => new Observation(this);

    sealed class Observation : IDisposable
    {
        readonly MapPatchDigestWork? _previous = t_current;
        internal Observation(MapPatchDigestWork current) => t_current = current;
        public void Dispose() => t_current = _previous;
    }
}
