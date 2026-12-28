using System;
using System.Runtime.InteropServices;
using System.Threading;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal.Animation;

/// <summary>Owns one native animation token.</summary>
internal sealed unsafe class NativeAnimationToken : SafeHandle
{
    static long _stamps;

    internal NativeAnimationToken() : base(IntPtr.Zero, ownsHandle: true) { }

    public override bool IsInvalid => handle == IntPtr.Zero;
    internal ulong Value => unchecked((ulong)handle);

    internal void Own(ulong token) => SetHandle(unchecked((nint)token));

    /// <summary>A number no earlier content had, for the caches that compare what a pose was made from.</summary>
    internal static long NextStamp() => Interlocked.Increment(ref _stamps);

    protected override bool ReleaseHandle()
    {
        khaoz_animation_refusal refusal;
        return KhaozNative.khaoz_animation_release(unchecked((ulong)handle), &refusal) == (int)khaoz_status_code.KHAOZ_OK;
    }
}
