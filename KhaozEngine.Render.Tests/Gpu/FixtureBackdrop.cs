using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A black block behind the view of a traced fixture, which stands on MoltenVK alone.</summary>
internal sealed class FixtureBackdrop(IGpuDevice device, Scene3D scene)
{
    const float Side = 10f;
    MeshHandle? _block;

    // MoltenVK leaves stale memory where a discarded fragment is a pixel's only one, with either renderer.
    internal bool Stands { get; } = SkinnedFixturePreview.Traces && OperatingSystem.IsMacOS()
        && device.Backend == GpuBackendKind.VulkanNative;

    internal void Draw() => Draw(scene.Camera.Target, scene.Camera.Forward);

    /// <summary>Draws it behind a point that the view looks at, before what has the holes.</summary>
    internal void Draw(Vector3 target, Vector3 forward)
    {
        if (!Stands) return;
        _block ??= scene.LoadMesh(MeshPrimitives.Box(Side));
        scene.Draw(_block.Value, Matrix4x4.CreateTranslation(target + forward * 2f * Side), Color.Black);
    }
}
