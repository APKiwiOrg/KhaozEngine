using System;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Tests.Gpu;

[SupportedOSPlatform("macos")]
internal sealed class MetalCompletionHold : IDisposable
{
    readonly MetalRingAllocator _rings;
    readonly MetalSharedEvent _event;
    bool _released;

    internal MetalCompletionHold(MetalGpuDevice device)
    {
        using ObjCAutoreleasePool pool = ObjCAutoreleasePool.Enter();
        _event = new MetalSharedEvent(device.Handle.Handle);
        _rings = device.Rings;
        _rings.BeforeSegmentWaitForTests = Release;
    }

    internal void EncodeWait(IntPtr commandBuffer)
    {
        using ObjCAutoreleasePool pool = ObjCAutoreleasePool.Enter();
        ObjCMsgSend.SendVoidPtrULong(commandBuffer, ObjCRuntime.Sel("encodeWaitForEvent:value:"), _event.Handle, 1);
    }

    internal void Release()
    {
        if (_released) return;

        using ObjCAutoreleasePool pool = ObjCAutoreleasePool.Enter();
        ObjCMsgSend.SendVoidNUInt(_event.Handle, ObjCRuntime.Sel("setSignaledValue:"), 1);
        _released = true;
    }

    public void Dispose()
    {
        _rings.BeforeSegmentWaitForTests = null;
        Release();
        _event.Dispose();
    }
}
