using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Makes a queued view one that native refuses, through the feature that is planned to stay refused longest.</summary>
internal static class RefusedNativeView
{
    const NativeRendererFeature Unported = NativeRendererFeature.InteriorCut;

    internal static void Request(Scene3D scene) => scene.InteriorCut = InteriorHeightFieldBuilder.Build([new InteriorVolume
    {
        Outline = [new(0, 0), new(2, 0), new(2, 2), new(0, 2)], FloorY = -1, CeilingY = 4,
    }], new InteriorWindow(Vector2.Zero, .25f, 16), InteriorEncoding.For(-1, 4));

    /// <summary>Proves the refusal of a prepared view on native, and lets the views after it draw on both renderers.</summary>
    internal static void Refuse(IGpuDevice device, Scene3D scene, RendererKind? renderer, int width, int height)
    {
        if (renderer == RendererKind.Native) NativeRendererMotionTests.Refuse(device, scene, width, height, Unported);
        scene.InteriorCut = null;
    }
}
