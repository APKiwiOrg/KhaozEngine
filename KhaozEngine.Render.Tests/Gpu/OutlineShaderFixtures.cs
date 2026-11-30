using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Tests.Gpu;

internal static class OutlineShaderFixtures
{
    internal sealed record Route(string Id, string Variant, string Vertex, string Fragment,
        int VertexInputs, int FragmentVaryings);

    internal static GpuShaderBundle Bundle { get; } = GpuShaderBundle.FromAssembly(typeof(OutlineShaderFixtures).Assembly);

    internal static IReadOnlyList<Route> Routes { get; } =
    [
        new("outline.silhouette", "", ShaderSources.SilhouetteVert, ShaderSources.SilhouetteFrag, 2, 1),
        new("outline.silhouette", "visibility3", ShaderSources.SilhouetteVert,
            ShadowVisibilityTargets.Fragment(ShaderSources.SilhouetteFrag, motion: false, preserve: true), 2, 1),
        new("outline.silhouette-motion", "", ShaderSources.SilhouetteVert, ShaderSources.SilhouetteMotionFrag, 2, 1),
        new("outline.silhouette-motion", "visibility4", ShaderSources.SilhouetteVert,
            ShadowVisibilityTargets.Fragment(ShaderSources.SilhouetteMotionFrag, motion: true, preserve: true), 2, 1),
        new("outline.rigid-full", "", ShaderSources.TargetOutlineMaskVert, ShaderSources.TargetOutlineRigidFullMaskFrag, 4, 2),
        new("outline.rigid-visible", "", ShaderSources.TargetOutlineMaskVert, ShaderSources.TargetOutlineRigidVisibleMaskFrag, 4, 2),
        new("outline.skinned-full", "", ShaderSources.TargetOutlineSkinnedMaskVert, ShaderSources.TargetOutlineFullMaskFrag, 7, 1),
        new("outline.skinned-visible", "", ShaderSources.TargetOutlineSkinnedMaskVert, ShaderSources.TargetOutlineVisibleMaskFrag, 7, 2),
        new("outline.composite", "", ShaderSources.FullscreenVert, ShaderSources.TargetOutlineCompositeFrag, 0, 1),
    ];

    internal static Route Find(string id, string variant) =>
        Routes.Single(route => route.Id == id && route.Variant == variant);

    internal static GpuOutputDescription SilhouetteOutputs(bool motion, bool visibility)
    {
        var colours = new List<GpuPixelFormat>
        {
            GpuPixelFormat.R8G8B8A8UNorm, GpuPixelFormat.R8G8B8A8UNorm, GpuPixelFormat.R32Float,
        };
        if (motion) colours.Add(MotionMath.Format);
        if (visibility) colours.Add(ShadowVisibilityTargets.Format);
        return new GpuOutputDescription(GpuPixelFormat.D32FloatS8UInt, colours.ToArray());
    }
}
