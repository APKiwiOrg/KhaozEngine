using KhaozEngine.Gpu;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Makes a queued view one that native refuses, through the attachment it never draws.</summary>
internal static class RefusedNativeView
{
    const NativeRendererFeature Unported = NativeRendererFeature.LitVisibility;

    internal static void Request(Scene3D scene) => scene.DeclareLitVisibilityForTests = true;

    /// <summary>Proves the refusal of a prepared view on native, and lets the views after it draw on both renderers.</summary>
    internal static void Refuse(IGpuDevice device, Scene3D scene, RendererKind? renderer, int width, int height)
    {
        if (renderer == RendererKind.Native) NativeRendererMotionTests.Refuse(device, scene, width, height, Unported);
        scene.DeclareLitVisibilityForTests = false;
    }
}
