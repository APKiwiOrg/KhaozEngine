using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

internal sealed class NativeSceneRenderer : IDisposable
{
    readonly NativeFramePacketWriter _writer = new();
    readonly NativeRendererHandle _renderer;
    internal NativeSceneAssets Assets { get; }
    internal ulong Token => _renderer.Token;

    internal NativeSceneRenderer(IGpuDevice device, GpuOutputDescription targetOutput, bool keepUploads)
    {
        _renderer = NativeRendererHandle.Create(device, targetOutput, keepUploads);
        try { Assets = new NativeSceneAssets(_renderer); }
        catch { _renderer.Dispose(); throw; }
    }

    (int Width, int Height) _viewport;
    bool _hasRecordedFrame, _carriesBathymetry, _carriesOcean;

    bool _packetPrepared;

    /// <summary>Hashes the current packet on demand, or returns null until that write prepares successfully.</summary>
    internal unsafe ulong? LastPacketDigest
    {
        get
        {
            if (!_packetPrepared) return null;

            var packet = _writer.Packet;
            ulong digest;
            khaoz_render_refusal refusal;
            int status;
            fixed (byte* bytes = packet)
                status = KhaozNative.khaoz_render_packet_digest(bytes, (uint)packet.Length, &digest, &refusal);
            if (status != 0) throw new NativeRenderFailure(status, refusal, _renderer.Backend).ToException();
            return digest;
        }
    }
    internal int PreparedParticles { get; private set; }
    internal (int Drawn, int Culled) PreparedSkins { get; private set; }

    internal ReadOnlySpan<byte> LastPacket => _writer.Packet;

    internal int LastRecordedSampleCount
    {
        get
        {
            if (!_hasRecordedFrame) return 1;
            Span<byte> count = stackalloc byte[sizeof(uint)];
            const uint kind = (uint)khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_SCENE_RASTER_SAMPLES;
            if (_renderer.CopyRecordedDiagnostics(kind, count) != count.Length)
                throw new InvalidOperationException("The native renderer did not return the scene raster sample count.");
            return checked((int)BinaryPrimitives.ReadUInt32LittleEndian(count));
        }
    }

    internal void RegisterPrograms() => _renderer.RegisterPrograms();

    internal void RequireOwnerThread() => _renderer.RequireOwnerThread();

    internal void RequireLiveDevice() => _renderer.RequireLiveDevice();

    internal void RequireHostObjects(IGpuCommandList commands, IGpuFramebuffer target) =>
        _renderer.RequireHostObjects(commands, target);

    internal bool ConfigureShadowLayout(int resolution, int cascadeCount) =>
        _renderer.ConfigureShadowLayout(resolution, cascadeCount);

    internal khaoz_render_point_shadow_layout BeginPointShadows(khaoz_render_point_shadow_settings settings) =>
        _renderer.BeginPointShadows(settings);

    internal int CopyPointShadowAtlas(bool transient, Span<byte> destination) =>
        _renderer.CopyPointShadowAtlas(transient, destination);

    internal void Write(in FrameView view, in NativeFrameViewInputs inputs,
        IReadOnlyList<SceneInstances.Instance> instances, NativeRigidVisibility visibility,
        in NativeFrameSettings settings, NativeFrameFeatures features, ReadOnlySpan<LineRenderer.LineVertex> lines,
        ReadOnlySpan<ModelRenderer.PointLightData> lights, in khaoz_render_point_cluster_view pointClusterView,
        NativeScreenEffects effects, NativeGroundDecals decals, NativeWater water, NativeDebugEffects debugEffects)
    {
        _packetPrepared = false;
        _writer.Write(in view, in inputs, instances, visibility, in settings, features, lines,
            lights, in pointClusterView, effects, decals, water, debugEffects);
    }

    /// <summary>Prepares the packet that was written last.</summary>
    internal void Prepare(in NativeFrameViewInputs inputs, NativeWater water, int particleCount)
    {
        var prepared = _renderer.Prepare(_writer.Packet);
        _packetPrepared = true;
        _carriesBathymetry = water.HasBathymetry;
        _carriesOcean = water.HasOcean;
        PreparedParticles = particleCount;
        PreparedSkins = ((int)prepared.drawn_skinned_count, (int)prepared.culled_skinned_count);
        _viewport = (inputs.ViewportWidth, inputs.ViewportHeight);
    }

    internal void NoteViewport(int width, int height) => _viewport = (width, height);

    internal void RequirePreparedViewport(bool prepared, int width, int height)
    {
        if (!prepared || _viewport != (width, height))
            throw _renderer.CreateRefusal(NativeRendererRefusal.FrameNotPrepared,
                "Call PrepareFrame with the recording viewport size before drawing this native view.");
    }

    internal NativeRendererException CreateLaterWaterRefusal() => _renderer.CreateRefusal(
        NativeRendererRefusal.LaterWaterView, "Draw one view with water in each Begin.", NativeRendererFeature.Water);

    internal NativeRenderFailure Record(IGpuCommandList commands, IGpuFramebuffer target, GpuRetireQueue retire, bool measureTiming)
    {
        var result = _renderer.Record(commands, target, measureTiming);
        if (result.Status == 0)
        {
            _hasRecordedFrame = true;
            Assets.CommitGradeLook(retire);
            Assets.CommitInteriorField(retire);
            if (_carriesBathymetry) Assets.CommitBathymetry(retire);
            if (_carriesOcean) Assets.CommitOceanSpectrum(retire);
            Assets.ObserveGradeFailure(retire);
        }
        return result;
    }

    internal NativeRendererException? ReadAmbientOcclusionFailure() => _renderer.ReadRecordedAmbientOcclusionFailure();

    internal NativeRendererException? ReadHistoryDetailFailure() => _renderer.ReadRecordedHistoryDetailFailure();

    internal bool TryReadTemporalCounts(out khaoz_render_temporal_counts counts) =>
        _renderer.TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_TEMPORAL_COUNTS, out counts);

    internal bool TryReadClipmapRebuilds(out uint rebuilds) =>
        _renderer.TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_WATER_CLIPMAP_REBUILDS, out rebuilds);

    internal bool TryReadWaterColumn(out khaoz_render_water_column column) =>
        _renderer.TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_WATER_COLUMN, out column);

    internal bool TryReadWaterVolumes(out khaoz_render_water_volumes volumes) =>
        _renderer.TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_WATER_VOLUMES, out volumes);

    internal bool TryReadWaterCaustics(out khaoz_render_water_caustics caustics) =>
        _renderer.TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS, out caustics);

    internal bool TryReadFoliage(out khaoz_render_foliage_stats foliage) =>
        _renderer.TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE, out foliage);

    internal bool TryReadFoliageShadow(out khaoz_render_foliage_shadow_stats shadow) =>
        _renderer.TryReadRecorded(khaoz_render_diagnostic_kind.KHAOZ_RENDER_DIAGNOSTIC_FOLIAGE_SHADOW, out shadow);

    internal int CopyPackedImage(khaoz_render_image_kind kind, Span<byte> destination) =>
        _renderer.CopyPackedImage(kind, destination);

    internal int CopyRecordedDiagnostics(uint kind, Span<byte> destination) =>
        _renderer.CopyRecordedDiagnostics(kind, destination);

    public void Dispose()
    {
        _renderer.Dispose();
        Assets.Clear();
    }
}
