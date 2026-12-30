using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Owns the rows of one native producer call. They are readable until its scope ends.</summary>
internal readonly unsafe ref struct NativeProducerResult(ulong token)
{
    internal ulong Token => token;

    internal ReadOnlySpan<T> Rows<T>(T* rows, uint count) where T : unmanaged => new(rows, checked((int)count));

    public void Dispose() => KhaozNative.khaoz_producers_release(token);
}
