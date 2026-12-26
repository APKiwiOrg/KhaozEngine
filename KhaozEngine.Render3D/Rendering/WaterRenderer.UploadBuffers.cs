using System;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D.Rendering;

internal sealed partial class WaterRenderer
{
    internal IGpuBuffer? SlotBuffer => _ubo;
    internal IGpuBuffer? QuadVertexBuffer => _flatVb;
    internal IGpuBuffer? GridVertexBuffer => _vb;
    internal IGpuBuffer? ClipmapVertexBuffer => _clipVb;
    internal IGpuBuffer? ClipmapIndexBuffer => _clipIb;
    internal IGpuBuffer? BoundedTransformBuffer => _boundedTransforms;
    internal IGpuTexture BathymetryTexture => _bathymetry.Texture;
    internal IGpuTexture OceanMap => _ocean.Map;

    /// <summary>The rings a plane draws under the clipmap, for the native packet.</summary>
    internal static int ClipmapLevels(in WaterPlane plane, WaterSettings settings) => LevelsFor(in plane, settings,
        MathF.Max(settings.ClipmapCellSize, 1e-4f), WaterClipmap.ClampRingCells(settings.ClipmapRingCells));
}
