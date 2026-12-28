using System;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

namespace KhaozEngine.Gpu.Metal.Internal.ObjC
{
    /// <summary>
    /// ONE ENTRY OF AN <c>MTLRenderPipelineDescriptor</c>'s <c>colorAttachments</c> ARRAY: one colour target's
    /// pixel format and its blend state. Reached only through
    /// <see cref="MTLRenderPipelineDescriptor.ColorAttachmentAt"/> and owned by the descriptor, so there is
    /// nothing here to release.
    ///
    /// <para><b>PER-ATTACHMENT BLENDING IS WHY THIS IS AN ARRAY RATHER THAN ONE STATE.</b> The engine's
    /// multiple-render-target model pass blends one attachment while setting another to preserve its destination
    /// (<see cref="GpuBlendAttachment.PreserveDestination"/>), so collapsing these onto one shared state would
    /// paint the normal and linear-depth targets with the colour pass's blend.</para>
    ///
    /// <para><b>THE WRITE MASK IS WRITTEN EXPLICITLY EVEN THOUGH IT IS THE DEFAULT.</b> Its default IS
    /// <see cref="MTLColorWriteMask.All"/>, so the call changes nothing today. It is made because the incumbent
    /// makes it, and this row's whole licence for reusing the committed <c>metal</c> goldens is that the two
    /// paths write the same descriptor: a value left at a default is a value that moves the day Apple changes the
    /// default, silently, on a path no test would see.</para>
    /// </summary>
    /// <param name="Handle">The Objective-C object, or <see cref="IntPtr.Zero"/> for nil.</param>
    internal readonly record struct MTLRenderPipelineColorAttachmentDescriptor(IntPtr Handle)
    {
        /// <summary>
        /// Write the whole attachment, in the incumbent's own order: the format, the enable, the write mask, then
        /// the alpha triple and the colour triple.
        /// </summary>
        /// <param name="format">The attachment's pixel format, which must match the framebuffer's texture.</param>
        /// <param name="blendingEnabled">Whether this attachment blends at all.</param>
        /// <param name="writeMask">Which channels are written.</param>
        /// <param name="alphaOperation">The alpha blend equation.</param>
        /// <param name="sourceAlpha">The alpha source factor.</param>
        /// <param name="destinationAlpha">The alpha destination factor.</param>
        /// <param name="colourOperation">The colour blend equation.</param>
        /// <param name="sourceColour">The colour source factor.</param>
        /// <param name="destinationColour">The colour destination factor.</param>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void Configure(MTLPixelFormat format, bool blendingEnabled, MTLColorWriteMask writeMask,
            MTLBlendOperation alphaOperation, MTLBlendFactor sourceAlpha, MTLBlendFactor destinationAlpha,
            MTLBlendOperation colourOperation, MTLBlendFactor sourceColour, MTLBlendFactor destinationColour)
        {
            SetNUInt("setPixelFormat:", (nuint)format);
            ObjCMsgSend.SendVoidBool(Handle, ObjCRuntime.Sel("setBlendingEnabled:"),
                blendingEnabled ? (byte)1 : (byte)0);
            SetNUInt("setWriteMask:", (nuint)writeMask);

            SetNUInt("setAlphaBlendOperation:", (nuint)alphaOperation);
            SetNUInt("setSourceAlphaBlendFactor:", (nuint)sourceAlpha);
            SetNUInt("setDestinationAlphaBlendFactor:", (nuint)destinationAlpha);

            // -setRgbBlendOperation: is spelled with a lower-case 'gb' and the two FACTOR selectors are not,
            // which is Objective-C property naming rather than a typo in either place: a property named
            // rgbBlendOperation capitalises only its first letter for the setter, and sourceRGBBlendFactor
            // already carries the upper-case run.
            SetNUInt("setRgbBlendOperation:", (nuint)colourOperation);
            SetNUInt("setSourceRGBBlendFactor:", (nuint)sourceColour);
            SetNUInt("setDestinationRGBBlendFactor:", (nuint)destinationColour);
        }

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        void SetNUInt(string selector, nuint value)
            => ObjCMsgSend.SendVoidNUInt(Handle, ObjCRuntime.Sel(selector), value);
    }
}
