using System;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Navigation;

/// <summary>Turns a failed native navigation call into an exception that no caller input can cause.</summary>
internal static class NavNativeStatus
{
    internal static void ThrowIfFailed(int status, string what)
    {
        if (status == (int)khaoz_status_code.KHAOZ_OK) return;
        if (status == (int)khaoz_status_code.KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        throw new InvalidOperationException(
            $"The native navigation {what} call failed with {(khaoz_status_code)status}.");
    }
}
