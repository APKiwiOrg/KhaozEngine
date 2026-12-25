using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    NativeFoliage? _foliagePacket, _packetFoliage;
    // Managed drops what a view culled from the submissions of the frame, so a later view of it starts without them.
    FoliageCull? _recordedFoliageCull;
    ulong _foliageKeys;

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
}
