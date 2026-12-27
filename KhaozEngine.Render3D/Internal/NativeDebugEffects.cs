using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal readonly ref struct NativeDebugEffects(ReadOnlySpan<FillRenderer.FillVertex> fills,
    ReadOnlySpan<LineRenderer.LineVertex> depthLines, NativeBillboards billboards = default, ReadOnlySpan<Scene3D.BeamItem> beams = default,
    ReadOnlySpan<Scene3D.TrailItem> trails = default, ReadOnlySpan<TrailSample> trailSamples = default,
    khaoz_render_effect_settings settings = default, ReadOnlySpan<(MeshHandle Mesh, Matrix4x4 World)> overlays = default,
    ReadOnlySpan<Scene3D.TexturedBillboardItem> texturedBillboards = default,
    ReadOnlySpan<ParticleSprite> particles = default)
{
    internal ReadOnlySpan<FillRenderer.FillVertex> Fills { get; } = fills;
    internal ReadOnlySpan<LineRenderer.LineVertex> DepthLines { get; } = depthLines;
    internal NativeBillboards Billboards { get; } = billboards;
    internal ReadOnlySpan<Scene3D.BeamItem> Beams { get; } = beams;
    internal ReadOnlySpan<Scene3D.TrailItem> Trails { get; } = trails;
    internal ReadOnlySpan<TrailSample> TrailSamples { get; } = trailSamples;
    internal khaoz_render_effect_settings Settings { get; } = settings;
    internal ReadOnlySpan<(MeshHandle Mesh, Matrix4x4 World)> Overlays { get; } = overlays;
    internal ReadOnlySpan<Scene3D.TexturedBillboardItem> TexturedBillboards { get; } = texturedBillboards;
    internal ReadOnlySpan<ParticleSprite> Particles { get; } = particles;
    internal bool HasRows => Billboards.Count > 0 || !Beams.IsEmpty || !Trails.IsEmpty || !Overlays.IsEmpty
        || !TexturedBillboards.IsEmpty || !Particles.IsEmpty;
}
