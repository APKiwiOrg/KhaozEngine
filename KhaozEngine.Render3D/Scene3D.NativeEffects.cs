using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    readonly List<BillboardItem> _billboardAdditiveItems = new();
    Vector3? _preparedBillboardForward;

    void QueueAdditiveBillboard(Vector3 position, float size, Color color)
    {
        if (!_billboardBasisValid)
        {
            BillboardGeometry.CameraBasis(ActiveCamera.Forward, out _billboardRight, out _billboardUp);
            _billboardBasisValid = true;
        }
        _billboardAdditiveItems.Add(new BillboardItem { Center = position, Size = size, Color = color });
    }

    NativeDebugEffects CaptureNativeEffects()
    {
        var settings = new khaoz_render_effect_settings();
        var particles = CollectionsMarshal.AsSpan(_particleSprites);
        if (!particles.IsEmpty)
        {
            BillboardGeometry.CameraBasis(_packetForward, out var right, out var up);
            Matrix4x4.Invert(_currentFrameView.JitteredViewProjection, out var inverse);
            NativeEffectRows.WriteLanes(settings.particle_right, new Vector4(right, 0f));
            NativeEffectRows.WriteLanes(settings.particle_up, new Vector4(up, 0f));
            NativeEffectRows.WriteLanes(settings.particle_inverse_raster, in inverse);
            settings.particle_soft_fade = ParticleSoftFade;
            settings.particle_full_quality = ParticleQuality == Render3D.ParticleQuality.Full ? 1u : 0u;
        }
        if (_billboardAlphaItems.Count > 0 || _beamItems.Count > 0 || _trailItems.Count > 0 || _overlayMeshDraws.Count > 0 || _texBillboardItems.Count > 0 || !particles.IsEmpty)
            NativeEffectRows.WriteLanes(settings.camera_forward, in _packetForward);
        if (_billboardBasisValid && (_billboardAlphaItems.Count > 0 || _billboardAdditiveItems.Count > 0))
        {
            settings.billboard_basis_valid = 1;
            NativeEffectRows.WriteLanes(settings.billboard_right, in _billboardRight);
            NativeEffectRows.WriteLanes(settings.billboard_up, in _billboardUp);
        }

        if (_nativeRenderer is not null)
            _preparedBillboardForward = !_billboardBasisValid && _billboardAlphaItems.Count > 0 ? _packetForward : null;

        return new NativeDebugEffects(CollectionsMarshal.AsSpan(_fillVerts), CollectionsMarshal.AsSpan(_depthLineVerts),
            new NativeBillboards(CollectionsMarshal.AsSpan(_billboardAdditiveItems), CollectionsMarshal.AsSpan(_billboardAlphaItems)),
            CollectionsMarshal.AsSpan(_beamItems), CollectionsMarshal.AsSpan(_trailItems),
            CollectionsMarshal.AsSpan(_trailSamples), settings, overlays: CollectionsMarshal.AsSpan(_overlayMeshDraws),
            texturedBillboards: CollectionsMarshal.AsSpan(_texBillboardItems), particles: particles);
    }

    internal ReadOnlySpan<TexturedBillboardRun> RecordedManagedBillboardRuns =>
        ManagedOnly()._texBillboardItems.Count > 0 ? CollectionsMarshal.AsSpan(_texBillboardRuns) : [];

    internal ReadOnlySpan<ParticleSprite> RecordedManagedParticles => CollectionsMarshal.AsSpan(ManagedOnly()._particleSorted);

    void PublishNativeBillboardBasis()
    {
        if (_billboardBasisValid || _preparedBillboardForward is not { } forward) return;
        BillboardGeometry.CameraBasis(forward, out _billboardRight, out _billboardUp);
        _billboardBasisValid = true;
    }
}
