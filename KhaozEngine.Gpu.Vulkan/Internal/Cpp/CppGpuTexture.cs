namespace KhaozEngine.Gpu.Vulkan.Internal.Cpp;

internal sealed class CppGpuTexture(CppGpuDevice owner, ulong handle, GpuTextureDescription description)
    : CppGpuResource(owner, handle, "texture"), IGpuTexture, INativeGpuToken
{
    ulong INativeGpuToken.NativeToken => HandleOrZero;

    public uint Width => description.Width;
    public uint Height => description.Height;
    public uint MipLevels => description.MipLevels;
    public uint SampleCount => description.SampleCount;
    public GpuPixelFormat Format => description.Format;
    internal GpuTextureUsage Usage => description.Usage;

    internal uint Layers => (description.Usage & GpuTextureUsage.Cubemap) != 0 ? checked(6u * description.ArrayLayers) : description.ArrayLayers;

    internal VulkanTransferAdmission.Side Side(uint mipLevel, uint arrayLayer)
        => new(Usage == GpuTextureUsage.Staging, MipLevels, Layers, SampleCount, mipLevel, arrayLayer);

    /// <summary>The texture as the candidate's own, refused with the control's identifiers.</summary>
    internal static CppGpuTexture RequireOperand(IGpuTexture? texture, string context)
    {
        if (texture is null)
            throw new GpuResourceOwnershipArgumentException(GpuResourceOwnershipRefusal.MissingResource,
                "The operation requires a native Vulkan texture.", nameof(texture))
            {
                ExpectedBackend = GpuBackendKind.VulkanNative,
                ExpectedType = typeof(CppGpuTexture),
                ResourceKind = "texture",
                Context = context,
            };
        return Require<CppGpuTexture>(texture, nameof(texture), context, "texture");
    }

    /// <summary>The texture as the candidate's own for a device call, refused with the control's identifiers.</summary>
    internal static CppGpuTexture RequireAccess(IGpuTexture texture)
        => Require<CppGpuTexture>(texture, nameof(texture), "texture access", "texture");

    /// <summary>The native handle for a map call, with the usage refusal ahead of a released handle's.</summary>
    internal ulong MapHandle
    {
        get
        {
            if (IsReleased) RequireStagingUsage();
            return Handle;
        }
    }

    internal void RequireStagingUsage()
    {
        if (Usage == GpuTextureUsage.Staging) return;
        throw new GpuStagingMapArgumentException(GpuStagingMapRefusal.StagingUsageRequired,
            "The texture requires staging usage.", "staging")
        {
            Backend = GpuBackendKind.VulkanNative,
            ResourceKind = "texture",
            RequiredTextureUsage = GpuTextureUsage.Staging,
        };
    }

    internal void RequireSameShape(CppGpuTexture destination)
    {
        if (Width == destination.Width && Height == destination.Height && MipLevels == destination.MipLevels
            && Layers == destination.Layers && Format == destination.Format) return;

        throw new GpuTextureTransferArgumentException(GpuTextureTransferRefusal.TextureShapeMismatch,
            "A whole-texture copy requires matching width, height, mip count, layer count and format.",
            nameof(destination))
        {
            SourceWidth = Width,
            SourceHeight = Height,
            SourceFormat = Format,
            SourceMipLevels = MipLevels,
            SourceArrayLayers = Layers,
            DestinationWidth = destination.Width,
            DestinationHeight = destination.Height,
            DestinationFormat = destination.Format,
            DestinationMipLevels = destination.MipLevels,
            DestinationArrayLayers = destination.Layers,
        };
    }
}

internal sealed class CppGpuSampler(CppGpuDevice owner, ulong handle, bool ownsSampler)
    : CppGpuResource(owner, handle, "sampler", ownsSampler), IGpuSampler;
