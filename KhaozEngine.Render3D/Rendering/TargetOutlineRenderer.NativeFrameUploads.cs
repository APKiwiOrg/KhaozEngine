using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class TargetOutlineRenderer
{
    internal IGpuBuffer? PartUploadBuffer => _drawUbo;

    internal ReadOnlySpan<IGpuBuffer> CompositeUploadBuffers => CollectionsMarshal.AsSpan(_compositeUbos);

    internal IGpuTexture? VisibleDepthForTests => _targets?.VisibleDepth;
}
