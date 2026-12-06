using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace KhaozEngine.Gpu.Metal.Internal.ObjC;

internal static partial class ObjCMsgSend
{
    [SupportedOSPlatform("macos")]
    internal static MTLSize SendMTLSize(IntPtr receiver, IntPtr selector)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return SendMTLSizeDirect(receiver, selector);

        SendMTLSizeIndirect(out MTLSize size, receiver, selector);
        return size;
    }

    [LibraryImport(ObjCRuntime.Objc, EntryPoint = "objc_msgSend")]
    private static partial MTLSize SendMTLSizeDirect(IntPtr receiver, IntPtr selector);

    [LibraryImport(ObjCRuntime.Objc, EntryPoint = "objc_msgSend_stret")]
    private static partial void SendMTLSizeIndirect(out MTLSize size, IntPtr receiver, IntPtr selector);
}
