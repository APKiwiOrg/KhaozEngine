namespace KhaozEngine.Gpu;

/// <summary>Why GpuTextureTransfer refused an operation.</summary>
public enum GpuTextureTransferRefusal
{
    /// <summary>Refuses mip generation without a real texture and multiple mip levels.</summary>
    MipChainRequired,
    /// <summary>Refuses a multisample resolve whose source or destination is not a compatible attachment.</summary>
    ResolveShapeMismatch,
    /// <summary>Refuses a copied subresource index outside the selected source or destination texture.</summary>
    SubresourceOutOfRange,
    /// <summary>Refuses a copy between incompatible shapes or pixel formats.</summary>
    TextureShapeMismatch,
    /// <summary>A staging transfer requires a single-sample image.</summary>
    MultisampledTransferImage,
}
