using System;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

namespace KhaozEngine.Gpu.Metal.Internal.ObjC
{
    /// <summary>
    /// An <c>MTLTexture</c> handle.
    /// <para>
    /// EVERY TEXTURE THIS BACKEND CREATES IS <see cref="MTLStorageMode.Private"/> (M-M2), reproducing the
    /// incumbent, so there is no <c>contents()</c> here and no CPU pointer of any kind. A staging texture is not
    /// one of these at all: it is a <see cref="MTLStorageMode.Shared"/> <see cref="MTLBuffer"/> with the software
    /// subresource layout of M-C5, which is the highest-risk parity surface in the backend and lives in
    /// <c>MetalStagingLayout</c>.
    /// </para>
    /// <para>
    /// IT ARRIVES AT +1 from <c>-newTextureWithDescriptor:</c> and the owner releases it exactly once.
    /// </para>
    /// <para>
    /// <b>THERE IS NO <c>-newTextureViewWithPixelFormat:textureType:levels:slices:</c> HERE, AND ITS ABSENCE IS
    /// DECISION M-M10 IN ITS STRONGEST FORM.</b> The design asks that no view factory be reachable from the
    /// recording type, so that a draw-time view is a compile error. On this backend nothing can reach one because
    /// the package declares none at all: the GPU seam has no texture-view type, so a bind names an
    /// <see cref="IGpuTexture"/> and can never narrow it by mip, layer or format, which is precisely the
    /// condition under which <c>Veldrid.MTL.MTLTextureView</c> takes its <c>else</c> branch and uses the target's
    /// own <c>DeviceTexture</c>. The incumbent still allocated a MANAGED wrapper for that on the draw path, lazily
    /// and per bind (<c>Util.GetTextureView</c> from <c>MTLCommandList</c>'s bind path), which is the shape
    /// https://github.com/APKiwiOrg/KhaozEngine/issues/423 recorded 25 <c>DEVICE_REMOVED</c> stacks inside. Here
    /// the bindable handle IS the texture, decided at creation. <c>MetalViewPolicy</c> is where that is decided
    /// and <c>MetalEagerViewArchitectureTests</c> is what stops the selector coming back without the argument
    /// being re-made.
    /// </para>
    /// </summary>
    /// <param name="Handle">The Objective-C object, or <see cref="IntPtr.Zero"/> for nil.</param>
    internal readonly record struct MTLTexture(IntPtr Handle)
    {
        /// <summary>True when there is no texture, which is what a device answers for a descriptor it cannot
        /// satisfy.</summary>
        internal bool IsNull => Handle == IntPtr.Zero;

        /// <summary><c>-isFramebufferOnly</c>: true when the texture can only be a render attachment and never a
        /// blit or sampling source. A drawable's texture reports the layer's <c>framebufferOnly</c> as it was when
        /// that drawable was made.</summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal bool IsFramebufferOnly() => ObjCMsgSend.SendBool(Handle, ObjCRuntime.Sel("isFramebufferOnly")) != 0;

        /// <summary>Release this texture. Only ever called on a handle that arrived at +1.</summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void Release()
        {
            if (Handle != IntPtr.Zero) ObjCRuntime.ObjcRelease(Handle);
        }
    }
}
