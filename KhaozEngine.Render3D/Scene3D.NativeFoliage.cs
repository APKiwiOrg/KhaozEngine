using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using static KhaozEngine.Render3D.NativeRendererFeature;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    NativeFoliage? _foliagePacket, _packetFoliage;
    // Managed drops what a view culled from the submissions of the frame, so a later view of it starts without them.
    FoliageCull? _recordedFoliageCull;
    ulong _foliageKeys;

    void AddFoliageFeatures(ref NativeFrameFeatures features)
    {
        AddFoliageFeatures(ref features, _foliageDraws);
        AddFoliageFeatures(ref features, _foliageShadowDraws);
    }

    void AddFoliageFeatures(ref NativeFrameFeatures features, List<FoliageDraw> draws)
    {
        foreach (var draw in draws)
        {
            if (!FoliageDrawValid(draw)) continue;
            features.Add(Foliage);
            features.AddResourceGap(NativeResource(draw.Patch.Mesh).Gap);
        }
    }

    NativeFoliage? CapturePacketFoliage()
    {
        DropUndrawnFoliage();
        PrepareFoliageShadowDraws();
        if (_foliageDraws.Count == 0 && _foliageShadowDraws.Count == 0) return _packetFoliage = null;

        var foliage = _foliagePacket ??= new();
        float metresPerPixel = ModelRenderer.FoliageUniforms.MetresPerPixel(_currentFrameView.Projection, _currentFrameView.Height);
        bool motion = TemporalActive;
        var scale = StageFoliageScale(metresPerPixel);
        var slots = foliage.Begin(_foliageUniforms, motion ? scale : null,
            FrustumCulling ? new FoliageCull(_currentFrameView.AbsoluteViewProjection, _foliageDraws.Count) : null);
        if (!motion) ModelRenderer.FoliageUniforms.ApplyPixelScale(slots, metresPerPixel);
        else if (_foliageDrawnWithoutMotion) RepeatFoliage(slots, metresPerPixel);
        else ModelRenderer.FoliageUniforms.ApplyPixelScale(slots, metresPerPixel, scale.HasPrevious ? scale.Previous : metresPerPixel);
        foreach (var draw in _foliageDraws)
            foliage.AddDraw(draw.Batch, draw.Index, draw.Count, draw.UniformSlot, draw.Bounds, draw.CullRadius);
        foreach (var draw in _foliageShadowDraws)
            foliage.AddCaster(draw.Batch, draw.Index, draw.Count, draw.UniformSlot, draw.Bounds, draw.CullRadius);
        return _packetFoliage = foliage;
    }

    // A mesh or batch that is gone never returns, so both renderers can drop its rows before they render.
    void DropUndrawnFoliage()
    {
        var recorded = _recordedFoliageCull.GetValueOrDefault();
        var frustum = FrustumPlanes.Extract(recorded.ViewProjection);
        _recordedFoliageCull = null;
        int kept = 0;
        for (int i = 0; i < _foliageDraws.Count; i++)
        {
            var draw = _foliageDraws[i];
            if (!FoliageDrawValid(draw)) continue;
            if (i < recorded.Draws && !frustum.IntersectsSphere(draw.Bounds.Center, draw.CullRadius)) continue;
            _foliageDraws[kept++] = draw;
        }
        _foliageDraws.RemoveRange(kept, _foliageDraws.Count - kept);
    }

    // What managed rolls when it renders foliage with motion, once in a frame.
    FoliagePixelScale StageFoliageScale(float metresPerPixel) => _foliageScaleFrame == _frameIndex
        ? new(_foliageScale, _foliagePreviousScale, _foliagePreviousScaleValid)
        : new(metresPerPixel, _foliageScale, _foliageScaleFrame == _frameIndex - 1);

    static void RepeatFoliage(Span<ModelRenderer.FoliageUniforms> slots, float metresPerPixel)
    {
        foreach (ref var slot in slots) slot = slot.WithPrevious(slot);
        ModelRenderer.FoliageUniforms.ApplyPixelScale(slots, metresPerPixel, metresPerPixel);
    }

    static void PrepareNativeFoliage(NativeSceneRenderer native, NativeFoliage? foliage)
    {
        if (foliage is null) return;
        foreach (var batch in foliage.Unloaded) native.Assets.LoadFoliage(batch);
        foliage.Unloaded.Clear();
    }

    void PublishNativeFoliageShadows(NativeSceneRenderer native)
    {
        native.TryReadFoliageShadow(out var stats);
        _frameStats.Instances += (int)stats.cascade_instance_count;
        _frameStats.Triangles += (long)stats.cascade_triangle_count;
        _frameStats.AddInstanceUpload((long)stats.point_upload_bytes);
        FoliageShadowDrawCalls = 0;
        foreach (uint draws in (ReadOnlySpan<uint>)stats.cascade_draw_counts) FoliageShadowDrawCalls += (int)draws;
        FoliagePointShadowDrawCalls = (int)stats.point_draw_count;
    }

    void PublishNativeFoliage(NativeSceneRenderer native)
    {
        bool drawn = native.TryReadFoliage(out khaoz_render_foliage_stats stats);
        _frameStats.Instances += (int)stats.instance_count;
        _frameStats.Triangles += (long)stats.triangle_count;
        _frameStats.AddInstanceUpload((long)stats.instance_upload_bytes);
        LastFoliageStats = new(_foliagePatchTests, (int)stats.patch_count, (int)stats.instance_count,
            (long)stats.instance_upload_bytes, stats.uniform_upload_bytes);
        PublishNativeFoliageShadows(native);
        if (_packetFoliage is not { } foliage) return;
        _recordedFoliageCull = foliage.Cull;
        if (!drawn) return;
        foliage.Slots.CopyTo(CollectionsMarshal.AsSpan(_foliageUniforms));
        if (foliage.Scale is not { } scale) return;
        (_foliageScale, _foliagePreviousScale, _foliagePreviousScaleValid) = (scale.Current, scale.Previous, scale.HasPrevious);
        _foliageScaleFrame = _frameIndex;
        if (stats.reads_history == 0)
            foreach (ref var slot in CollectionsMarshal.AsSpan(_foliageUniforms)[..foliage.Slots.Length])
            {
                slot = slot.WithPrevious(slot);
                slot.WindFade.Z = slot.WindFade.Y;
            }
    }
}
