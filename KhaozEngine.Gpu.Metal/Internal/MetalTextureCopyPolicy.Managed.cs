namespace KhaozEngine.Gpu.Metal.Internal;

internal static partial class MetalTextureCopyPolicy
{
    internal static void RequireNativeFormats(MetalTexture source, MetalTexture destination)
    {
        if (source.IsStaging && destination.IsStaging) return;
        if (MetalStagingLayout.BytesPerTexel(source.Format) != MetalStagingLayout.BytesPerTexel(destination.Format)
            || (!source.IsStaging && !destination.IsStaging
                && MetalFormats.ToPixelFormat(source.Format, source.Plan.DepthStencil)
                != MetalFormats.ToPixelFormat(destination.Format, destination.Plan.DepthStencil)))
            throw ShapeMismatch(source, source.SliceCount, destination, destination.SliceCount);
    }
}
