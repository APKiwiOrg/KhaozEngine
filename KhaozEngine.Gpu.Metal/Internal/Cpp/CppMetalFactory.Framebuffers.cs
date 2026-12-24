using System;
using System.Globalization;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalCall;
using static KhaozEngine.Gpu.Metal.Internal.Cpp.CppMetalResource;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Metal.Internal.Cpp;

internal sealed unsafe partial class CppMetalFactory
{
    public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour)
    {
        const string command = nameof(CreateFramebuffer);
        ulong owner = device.RequireHandle();
        ArgumentNullException.ThrowIfNull(colour);
        if (colour.Length == 0 && depth is null)
            throw new GpuFramebufferException(GpuFramebufferRefusal.NoAttachments,
                "A Metal framebuffer needs at least one attachment.", nameof(colour))
            { ColourAttachmentCount = 0, HasDepth = false };

        var handles = new ulong[colour.Length];
        var formats = new GpuPixelFormat[colour.Length];
        var depthTarget = depth is null ? null : RequireResource<CppMetalTexture>(depth, nameof(depth), "texture", command);
        ulong depthHandle = depthTarget?.RequireOwner(device, command, nameof(depth)) ?? 0;
        CppMetalTexture? first = null;
        for (int i = 0; i < colour.Length; i++)
        {
            var target = RequireResource<CppMetalTexture>(colour[i], nameof(colour), "texture", command);
            first ??= target;
            handles[i] = target.RequireOwner(device, command, nameof(colour));
            formats[i] = target.Format;
            RequireAttachment(first, target, GpuTextureUsage.RenderTarget,
                "colour attachment " + i.ToString(CultureInfo.InvariantCulture));
        }
        var extent = first ?? depthTarget!;
        if (depthTarget is not null)
            RequireAttachment(extent, depthTarget, GpuTextureUsage.DepthStencil, "depth attachment");

        fixed (ulong* list = handles)
        {
            var desc = new khaoz_gpu_framebuffer_desc
            {
                size = (uint)sizeof(khaoz_gpu_framebuffer_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                colors = list,
                color_count = (uint)handles.Length,
                depth = depthHandle,
            };
            khaoz_gpu_refusal refusal;
            ulong result;
            int status = khaoz_gpu_framebuffer_create(owner, &desc, &result, &refusal);
            switch ((khaoz_gpu_reason)refusal.reason)
            {
                case KHAOZ_GPU_REASON_FRAMEBUFFER_COLOR_COUNT:
                    throw new GpuFramebufferException(GpuFramebufferRefusal.ColourAttachmentCountExceeded,
                        NativeGpuApi.Message(command), nameof(colour))
                    { ColourAttachmentCount = colour.Length, MaxColourAttachmentCount = checked((uint)refusal.limit), HasDepth = depth is not null };
                case KHAOZ_GPU_REASON_FRAMEBUFFER_DUPLICATE_ATTACHMENT:
                    throw new GpuFramebufferException(GpuFramebufferRefusal.DuplicateAttachment,
                        NativeGpuApi.Message(command), nameof(colour))
                    { AttachmentIndex = refusal.binding, AttachmentToken = refusal.subject };
            }
            device.Check(status, in refusal, command, nameof(colour), "framebuffer");
            return new CppMetalFramebuffer(device, result, extent.Width, extent.Height,
                new GpuOutputDescription(depth?.Format, formats).WithSampleCount(checked((int)extent.SampleCount)));
        }
    }

    static void RequireAttachment(CppMetalTexture first, CppMetalTexture current, GpuTextureUsage usage, string attachment)
    {
        if (first.Width != current.Width || first.Height != current.Height || first.SampleCount != current.SampleCount)
            throw new GpuFramebufferException(GpuFramebufferRefusal.AttachmentShapeMismatch,
                "Metal framebuffer attachments must have the same extent and sample count.", "attachment")
            {
                Attachment = attachment,
                Width = current.Width, Height = current.Height, SampleCount = current.SampleCount,
                ExpectedWidth = first.Width, ExpectedHeight = first.Height, ExpectedSampleCount = first.SampleCount,
            };

        if ((current.Usage & usage) == 0 || (current.Usage & GpuTextureUsage.Staging) != 0)
            throw new GpuFramebufferException(GpuFramebufferRefusal.AttachmentNotRenderable,
                "The Metal attachment is missing its render usage.", "attachment")
            {
                Attachment = attachment, ActualUsage = current.Usage, RequiredUsage = usage,
                IsStaging = (current.Usage & GpuTextureUsage.Staging) != 0,
            };
    }
}

internal class CppMetalFramebuffer(CppMetalDevice owner, ulong handle, uint width, uint height,
    GpuOutputDescription outputs) : CppMetalResource(owner, handle, "framebuffer"), IGpuFramebuffer, INativeGpuToken
{
    ulong INativeGpuToken.NativeToken => HandleOrZero;

    public virtual uint Width { get; } = width;
    public virtual uint Height { get; } = height;
    public GpuOutputDescription Outputs { get; } = outputs;
}
