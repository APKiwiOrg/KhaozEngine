using KhaozEngine.Native.Interop;

namespace KhaozEngine.Tests.Native;

/// <summary>The ABI the current native build reports and the one the stale fixture library reports.</summary>
public static class NativeTestAbi
{
    public const uint Current = KhaozNative.KHAOZ_NATIVE_ABI_VERSION;
    public const uint Stale = Current - 1u;
}
