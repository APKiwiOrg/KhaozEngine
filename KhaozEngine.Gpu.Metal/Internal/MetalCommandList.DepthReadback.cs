using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal;

internal sealed partial class MetalCommandList
{
    [SupportedOSPlatform("macos")]
    internal void CopySnapshotDepth(IGpuTexture src, IGpuTexture dst)
    {
        using var pool = ObjCAutoreleasePool.Enter();
        var (source, destination) = BeginTextureCopy(src, dst, "Reading snapshot depth");
        if (source.IsStaging || source.Format != GpuPixelFormat.D32FloatS8UInt || !destination.IsStaging
            || destination.Format != GpuPixelFormat.R32Float || source.Width != destination.Width
            || source.Height != destination.Height)
            throw MetalTextureCopyPolicy.ShapeMismatch(source, source.SliceCount, destination, destination.SliceCount);

        IntPtr encoder = EnsureCopyEncoder();
        if (encoder == IntPtr.Zero) return;
        RecordStagingAccess(destination, 0, 0, source.Width, source.Height);
        var region = MetalTransferPlan.ReadbackRegion(destination.Shape, 0, 0, 0, 0, source.Width, source.Height);
        const nuint DepthFromDepthStencil = 1;
        MetalSnapshotDepthBlit.Copy(encoder,
            ObjCRuntime.Sel("copyFromTexture:sourceSlice:sourceLevel:sourceOrigin:sourceSize:toBuffer:"
                + "destinationOffset:destinationBytesPerRow:destinationBytesPerImage:options:"),
            source.Handle.Handle, 0, 0, new MTLOrigin(0, 0, 0), new MTLSize(source.Width, source.Height, 1),
            destination.StagingBuffer.Handle, (nuint)region.BufferOffset, (nuint)region.BytesPerRow,
            (nuint)region.BytesPerImage, DepthFromDepthStencil);
    }
}

[SupportedOSPlatform("macos")]
internal static partial class MetalSnapshotDepthBlit
{
    [LibraryImport(ObjCRuntime.Objc, EntryPoint = "objc_msgSend")]
    internal static partial void Copy(IntPtr receiver, IntPtr selector, IntPtr source, nuint slice, nuint level,
        MTLOrigin origin, MTLSize size, IntPtr destination, nuint offset, nuint rowPitch, nuint imagePitch, nuint options);
}
