using System;
using System.Runtime.InteropServices;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.MapDoc.Interop;

/// <summary>Owns one token of the native map reader.</summary>
internal abstract class MapReaderHandle : SafeHandle
{
    protected MapReaderHandle(ulong token) : base(IntPtr.Zero, ownsHandle: true) => SetHandle(unchecked((nint)token));

    internal void Receive(ulong token) => SetHandle(unchecked((nint)token));

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected ulong Token => unchecked((ulong)(nuint)handle);

    internal T Use<T>(Func<ulong, T> call)
    {
        bool held = false;
        try
        {
            DangerousAddRef(ref held);
            return call(Token);
        }
        finally
        {
            if (held) DangerousRelease();
        }
    }
}

internal sealed class MapDocumentHandle(ulong token) : MapReaderHandle(token)
{
    protected override bool ReleaseHandle() => khaoz_map_close(Token) == 0;
}

internal sealed class MapLeaseHandle(ulong token) : MapReaderHandle(token)
{
    protected override bool ReleaseHandle() => khaoz_map_release_lease(Token) == 0;
}

internal sealed class MapRefusalHandle(ulong token) : MapReaderHandle(token)
{
    internal static MapRefusalHandle Adopt(ulong token)
    {
        try { return new MapRefusalHandle(token); }
        catch
        {
            if (token != 0) khaoz_map_release_refusal(token);
            throw;
        }
    }

    protected override bool ReleaseHandle() => khaoz_map_release_refusal(Token) == 0;
}
