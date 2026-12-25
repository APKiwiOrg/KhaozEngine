using System;
using System.Globalization;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Gpu.Vulkan.Internal.Cpp.CppGpuCall;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_gpu_reason;

namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed unsafe partial class CppGpuFactory
{
    public IGpuFramebuffer CreateFramebuffer(IGpuTexture? depth, params IGpuTexture[] colour)
    {
        ArgumentNullException.ThrowIfNull(colour);
        var colors = Array.ConvertAll(colour, texture => RequireAttachment(texture, "a native Vulkan framebuffer colour attachment"));
        var depthAttachment = depth is null ? null : RequireAttachment(depth, "a native Vulkan framebuffer depth attachment");
        var handles = Array.ConvertAll(colors, texture => texture.Handle);

        fixed (ulong* colorList = handles)
        {
            var desc = new khaoz_gpu_framebuffer_desc
            {
                size = (uint)sizeof(khaoz_gpu_framebuffer_desc),
                version = KHAOZ_GPU_DESCRIPTOR_VERSION,
                colors = colorList,
                color_count = (uint)handles.Length,
                depth = depthAttachment?.Handle ?? 0,
            };
            ulong handle;
            khaoz_gpu_refusal refusal;
            int status = khaoz_gpu_framebuffer_create(device.Handle, &desc, &handle, &refusal);
            CheckFramebuffer(in refusal, colors, depthAttachment);
            device.Check(status, in refusal, nameof(CreateFramebuffer), nameof(colour));
            var first = colors.Length == 0 ? depthAttachment! : colors[0];
            var outputs = new GpuOutputDescription(depthAttachment?.Format, Array.ConvertAll(colors, texture => texture.Format))
                .WithSampleCount((int)first.SampleCount);
            return new CppGpuFramebuffer(device, handle, outputs, first.Width, first.Height);
        }
    }

    static CppGpuTexture RequireAttachment(IGpuTexture? texture, string context)
        => texture as CppGpuTexture
            ?? throw new GpuResourceOwnershipArgumentException(texture is null ? GpuResourceOwnershipRefusal.MissingResource
                : GpuResourceOwnershipRefusal.ForeignBackend, "The attachment belongs to another backend.", nameof(texture))
            {
                ExpectedBackend = GpuBackendKind.VulkanNative,
                ActualType = texture?.GetType(),
                ExpectedType = typeof(CppGpuTexture),
                Context = context,
                ResourceKind = "texture",
            };

    static void CheckFramebuffer(in khaoz_gpu_refusal refusal, CppGpuTexture[] colour, CppGpuTexture? depth)
    {
        var reason = (khaoz_gpu_reason)refusal.reason;
        if (reason == KHAOZ_GPU_REASON_FRAMEBUFFER_EMPTY)
            throw new GpuFramebufferException(GpuFramebufferRefusal.NoAttachments,
                "A framebuffer requires an attachment.", nameof(colour))
            { ColourAttachmentCount = colour.Length, HasDepth = depth is not null };
        if (reason == KHAOZ_GPU_REASON_FRAMEBUFFER_COLOR_COUNT)
            throw new GpuFramebufferException(GpuFramebufferRefusal.ColourAttachmentCountExceeded,
                Message(nameof(CreateFramebuffer)), nameof(colour))
            { ColourAttachmentCount = (int)refusal.invalid_value, MaxColourAttachmentCount = (uint)refusal.limit };
        if (reason == KHAOZ_GPU_REASON_FRAMEBUFFER_DUPLICATE_ATTACHMENT)
            throw new GpuFramebufferException(GpuFramebufferRefusal.DuplicateAttachment,
                Message(nameof(CreateFramebuffer)), nameof(colour))
            { AttachmentIndex = refusal.binding, AttachmentToken = refusal.subject };
        if (reason == KHAOZ_GPU_REASON_FRAMEBUFFER_EXTENT)
        {
            bool depthOnly = colour.Length == 0;
            var first = depthOnly ? depth! : colour[0];
            throw new GpuFramebufferException(GpuFramebufferRefusal.ExtentExceeded,
                Message(nameof(CreateFramebuffer)), depthOnly ? nameof(depth) : nameof(colour))
            {
                Width = first.Width,
                Height = first.Height,
                MaxWidth = refusal.binding == 0 ? (uint)refusal.limit : null,
                MaxHeight = refusal.binding == 1 ? (uint)refusal.limit : null,
            };
        }
        if (reason is not (KHAOZ_GPU_REASON_FRAMEBUFFER_VIEW or KHAOZ_GPU_REASON_FRAMEBUFFER_SHAPE))
            return;

        bool depthSlot = refusal.binding == uint.MaxValue;
        var attachment = depthSlot ? depth! : colour[(int)refusal.binding];
        string name = depthSlot ? "depth attachment"
            : "colour attachment " + refusal.binding.ToString(CultureInfo.InvariantCulture);
        if (reason == KHAOZ_GPU_REASON_FRAMEBUFFER_SHAPE)
        {
            var first = colour.Length == 0 ? depth! : colour[0];
            throw new GpuFramebufferException(GpuFramebufferRefusal.AttachmentShapeMismatch,
                Message(nameof(CreateFramebuffer)), null)
            {
                Attachment = name,
                Width = attachment.Width,
                Height = attachment.Height,
                SampleCount = attachment.SampleCount,
                ExpectedWidth = first.Width,
                ExpectedHeight = first.Height,
                ExpectedSampleCount = first.SampleCount,
            };
        }

        bool staging = (attachment.Usage & GpuTextureUsage.Staging) != 0;
        throw new GpuFramebufferException(staging ? GpuFramebufferRefusal.AttachmentNotRenderable
            : GpuFramebufferRefusal.AttachmentViewMissing, Message(nameof(CreateFramebuffer)), null)
        {
            Attachment = name,
            ActualUsage = attachment.Usage,
            RequiredUsage = (GpuTextureUsage)refusal.required_usage,
            IsStaging = staging,
            NativeHandleKind = "VkImageView",
        };
    }
}

internal sealed class CppGpuFramebuffer(CppGpuDevice owner, ulong handle, GpuOutputDescription outputs, uint width, uint height)
    : CppGpuResource(owner, handle, "framebuffer"), IGpuFramebuffer, INativeGpuToken
{
    ulong INativeGpuToken.NativeToken => HandleOrZero;

    public GpuOutputDescription Outputs { get; } = outputs;
    public uint Width { get; } = width;
    public uint Height { get; } = height;

    /// <summary>The live handle of a framebuffer of this backend, otherwise zero.</summary>
    internal static ulong HandleOrNone(IGpuFramebuffer? framebuffer)
        => framebuffer is CppGpuFramebuffer or CppGpuPresentationFramebuffer ? ((INativeGpuToken)framebuffer).NativeToken : 0;

    internal static ulong RequireHandle(IGpuFramebuffer? framebuffer)
        => framebuffer switch
        {
            CppGpuFramebuffer target => target.Handle,
            CppGpuPresentationFramebuffer target => target.Handle,
            _ => throw new GpuResourceOwnershipArgumentException(framebuffer is null ? GpuResourceOwnershipRefusal.MissingResource
                : GpuResourceOwnershipRefusal.ForeignBackend, "The framebuffer belongs to another backend.", nameof(framebuffer))
            {
                ExpectedBackend = GpuBackendKind.VulkanNative,
                ActualType = framebuffer?.GetType(),
                ExpectedType = typeof(CppGpuFramebuffer),
                Context = "a native Vulkan framebuffer bind",
                ResourceKind = "framebuffer",
            },
        };
}
