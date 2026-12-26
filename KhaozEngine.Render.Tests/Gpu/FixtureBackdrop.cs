using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A black block behind the view of a traced fixture, which stands on MoltenVK alone.</summary>
internal sealed class FixtureBackdrop(TemporalFixture fixture)
{
    const float Side = 10f;
    MeshHandle? _block;

    // MoltenVK leaves stale memory where a discarded fragment is a pixel's only one, with either renderer.
    internal bool Stands { get; } = SkinnedFixturePreview.Traces && OperatingSystem.IsMacOS()
        && fixture.Device.Backend == GpuBackendKind.VulkanNative;

    internal void Draw()
    {
        if (!Stands) return;
        _block ??= fixture.Scene.LoadMesh(MeshPrimitives.Box(Side));
        var camera = fixture.Scene.Camera;
        fixture.Scene.Draw(_block.Value, Matrix4x4.CreateTranslation(camera.Target + camera.Forward * 2f * Side), Color.Black);
    }
}
