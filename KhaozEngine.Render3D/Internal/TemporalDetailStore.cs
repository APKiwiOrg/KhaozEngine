using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Diagnostics;
using static KhaozEngine.Render3D.Internal.FragmentPassResources;

namespace KhaozEngine.Render3D.Internal;

/// <summary>The fine colour pair at twice the display size on each axis, owned and indexed by TemporalHistory.</summary>
internal sealed class TemporalDetailStore(IGpuDevice gd)
{
    readonly IGpuTexture?[] _color = new IGpuTexture?[2];
    TemporalDetailPass? _resolve;

    // The GPU seam has no portable creation refusal type. A managed allocation failure still propagates.
    internal static bool CanFallbackFromCreationFailure(Exception failure) => failure is not OutOfMemoryException;

    internal void BindResolve(TemporalHistory history, IGpuResourceLayout layout, IGpuResourceLayout fineLayout,
        Func<string, string>? fragmentSourceForTests = null, bool writesStores = false) =>
        _resolve ??= new TemporalDetailPass(gd, history, this, layout, fineLayout, fragmentSourceForTests, writesStores);

    /// <summary>Whether the bound validity pass also writes previous depth and the visibility history.</summary>
    internal bool WritesStores => _resolve!.WritesStores;

    internal IGpuFramebuffer CreateStoringTarget(IGpuTexture previousDepth, IGpuTexture visibility) =>
        _resolve!.CreateStoringTarget(previousDepth, visibility);

    /// <summary>Borrowed live resolve transport for the path-count parity test. Never dispose or mutate.</summary>
    internal IGpuTexture TransportForTests => _resolve!.TransportForTests;

    /// <summary>Borrowed live validity classification for the exactness oracle. Never dispose or mutate.</summary>
    internal IGpuTexture ClassificationForTests => _resolve!.ClassificationForTests;

    /// <summary>Borrowed live resolve child target for the exactness oracle. Never dispose or mutate.</summary>
    internal IGpuTexture ChildForTests(int child) => _resolve!.ChildForTests(child);

    internal IGpuResourceSet ReadSet(int write) => _resolve!.ReadSet(write);

    internal void Resolve(IGpuCommandList cl, IGpuResourceSet inputs, int write, RenderPassProfiling? profiling,
        IGpuFramebuffer? storingTarget = null) =>
        _resolve!.Resolve(cl, inputs, write, profiling, storingTarget);

    internal void Update(IGpuCommandList cl, int write) => _resolve!.Update(cl, write);

    internal IGpuTexture Color(int index) => _color[index] ?? throw new InvalidOperationException(
        "The detail store has no colour targets. Allocate it together with temporal history.");

    internal void Allocate(int displayWidth, int displayHeight)
    {
        var size = TemporalDetailMath.Extent(displayWidth, displayHeight, gd.Capabilities.MaxRenderTexture2DDimension)
            ?? throw new InvalidOperationException("The detail history extent exceeds the device limit.");
        IGpuResourceFactory f = gd.Factory;
        const GpuTextureUsage usage = GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled;
        for (int i = 0; i < _color.Length; i++)
            _color[i] = f.CreateTexture(GpuTextureDescription.Texture2D((uint)size.Width, (uint)size.Height,
                TemporalFormats.HistoryColor, usage));
    }

    /// <summary>Releases the pass before the colour textures it borrows.</summary>
    internal void Release(GpuRetireQueue? retired)
    {
        _resolve?.Release(retired);
        _resolve = null;
        for (int i = 0; i < _color.Length; i++)
            Free(ref _color[i], retired);
    }
}
