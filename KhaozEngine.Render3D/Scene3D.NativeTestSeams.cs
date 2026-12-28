using System;
using System.Collections.Generic;
using System.Numerics;
using System.Linq;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D;

public sealed partial class Scene3D
{
    internal ModelRenderer ModelForTests => ManagedOnly()._model;
    internal object BoundedWaterBufferIdentityForTests(MeshHandle mesh) => ManagedOnly()._water.DomainBufferIdentityForTests(mesh);
    internal static bool BufferMatchesIdentityForTests(IGpuBuffer buffer, object identity) => ReferenceEquals(TestObservationIdentity.For(buffer), identity);
    internal IReadOnlyList<(MeshHandle Mesh, RenderAnchor Anchor, Matrix4x4 LocalTransform, float? Opacity,
        float? SwellAmplitude, float? SwellWavelength, WaterWaveSource? WaveSource, Color? DeepColor)> BoundedWaterForTests =>
        Array.AsReadOnly(_boundedWater.Select(w => (w.Mesh, w.Anchor, w.LocalTransform, w.Look.Opacity,
            w.Look.SwellAmplitude, w.Look.SwellWavelength, w.Look.WaveSource, w.Look.DeepColor)).ToArray());
    internal IReadOnlyList<ModelRenderer.PointLightData> LightsForTests => Array.AsReadOnly(_lights.ToArray());
    internal IReadOnlyList<ModelRenderer.InstanceData> RelativeInstancesForTests => Array.AsReadOnly(ManagedOnly()._instanceDataRelative.ToArray());
    /// <summary>Has every packet ask for the visibility attachment native never draws, without a managed target for it.</summary>
    internal bool DeclareLitVisibilityForTests { get; set; }
    internal void ResetCaptureFrameIndexForTests() => _frameIndex = 0;
    internal IReadOnlyList<RenderAnchor?> FoliageAnchorsForTests => Array.AsReadOnly(_foliageBatches.Select(b => b.PreparedAnchor).ToArray());
    internal int FoliageDrawCountForTests => _foliageDraws.Count;
    internal void OmitFirstFoliageDrawForTests() => _foliageDraws.RemoveAt(0);

    /// <summary>The foliage patches managed drew in the last view, in their order.</summary>
    internal IReadOnlyList<(ulong Batch, uint Patch, bool Opaque)> FoliageDrawsForTests() => Array.AsReadOnly(_foliageDraws
        .Select(draw => (draw.Batch.PacketKey, (uint)draw.Index, _meshes[draw.Patch.Mesh.Index] is { OpaqueFoliage: true })).ToArray());
    /// <summary>The foliage patch that managed draws from these buffers, this set at slot 1 and this instance on, or null for any other draw.</summary>
    internal (ulong Batch, uint Patch, bool Solid)? FoliagePatchForTests(IGpuBuffer vertices, IGpuBuffer instances, IGpuResourceSet? second, uint first)
    {
        ManagedOnly();
        // A lamp draws anchored plants from the same buffer, with their anchor where a view binds its submission.
        foreach (var draw in _foliageDraws.Concat(_foliageShadowDraws))
            if (ReferenceEquals(draw.Batch.Buffer, instances) && draw.Patch.Start == first && !AnchorIn(draw.Batch, second)
                && _meshes[draw.Patch.Mesh.Index] is { } mesh && ReferenceEquals(mesh.Vb, vertices))
                return (draw.Batch.PacketKey, (uint)draw.Index, !mesh.CutsOutShadow);
        return null;
    }

    /// <summary>The batch and the mesh of the resting plant that managed draws into a point face, or null for any other draw.</summary>
    internal (ulong Batch, ulong Mesh)? FoliageProxyForTests(IGpuBuffer vertices, IGpuBuffer instances, IGpuResourceSet? second, uint first)
    {
        ManagedOnly();
        foreach (var (batch, stream) in _foliagePointStreams)
        {
            if (!ReferenceEquals(stream.Buffer, instances) || (batch.AnchorSet is not null && !AnchorIn(batch, second))) continue;
            foreach (ref readonly var plant in stream.Casters)
                if (plant.Slot == first && _meshes[plant.Mesh.Index] is { } mesh && ReferenceEquals(mesh.Vb, vertices))
                    return (batch.PacketKey, NativeSceneAssets.MeshKey(plant.Mesh));
        }
        return null;
    }

    static bool AnchorIn(FoliageBatch batch, IGpuResourceSet? set) => batch.AnchorSet is { } anchor && ReferenceEquals(anchor, set);

    internal bool HoldsFoliageProxiesForTests(IGpuBuffer buffer) =>
        ManagedOnly()._foliagePointStreams.Values.Any(stream => ReferenceEquals(stream.Buffer, buffer));
    internal bool HoldsFoliageAnchorForTests(IGpuBuffer buffer) => ManagedOnly()._foliageBatches.Any(batch => ReferenceEquals(batch.AnchorBuffer, buffer));

    internal IReadOnlyList<int> FoliageCacheCountsForTests => Array.AsReadOnly(new[]
    {
        ManagedOnly()._foliagePointSources.Count, _foliagePointPending.Count, _foliagePointSourceOrder.Count,
        _foliagePointFaceRuns.Count, _foliageDraws.Count, _foliageShadowDraws.Count,
    });
    internal int TileGroundMaterialSlotsForTests => _tileGroundMaterials.Count;
    internal object? TileGroundMaterialIdentityForTests(int index) => ManagedOnly()._tileGroundMaterials[index] is { } value ? TestObservationIdentity.For(value) : null;
    internal IGpuTexture TileGroundArrayForTests(TileGroundMaterialHandle material, bool surface)
    {
        var entry = ManagedOnly()._tileGroundMaterials[material.ListIndex]!;
        return surface ? entry.SurfaceArray! : entry.AlbedoArray;
    }
    internal IGpuTexture SplatArrayForTests(SplatMaterialHandle material, bool normals)
    {
        var entry = ManagedOnly()._splatMaterials[material.ListIndex]!;
        return normals ? entry.NormalArray : entry.AlbedoArray;
    }
    internal void ReadNativeMesh(MeshHandle mesh, khaoz_assets_stream stream, Span<byte> destination) =>
        _nativeRenderer!.Assets.ReadMesh(mesh, stream, destination);
    internal void ReadNativeTexture(TextureHandle texture, Span<byte> destination) =>
        _nativeRenderer!.Assets.ReadTexture(texture.ListIndex, destination);
    internal void ReadNativeGround(GroundSlot material, NativeSceneAssets.GroundPart part, Span<byte> destination) =>
        _nativeRenderer!.Assets.ReadGround(material, part, destination);

    /// <summary>The ground runs managed draws in the prepared frame, in their order. Splat ground has no program of a tile.</summary>
    internal IReadOnlyList<(ulong Mesh, ulong Material, TileGroundProgram? Program, int Instances)> GroundDrawsForTests()
    {
        ManagedOnly();
        var draws = new List<(ulong, ulong, TileGroundProgram?, int)>();
        foreach (bool splat in new[] { true, false })
            foreach (var run in _runs)
            {
                if (!_slots.IsValid(run.Mesh.Index, run.Mesh.Generation) || _meshes[run.Mesh.Index] is not { } mesh) continue;
                var slot = new GroundSlot(splat ? mesh.SplatMaterial : mesh.TileGroundMaterial, splat);
                if (slot.Index < 0 || (splat ? _splatMaterials[slot.Index] is null : _tileGroundMaterials[slot.Index] is null)) continue;
                int visible = Enumerable.Range((int)run.Start, (int)run.Count).Count(instance => _instanceVisible[instance]);
                if (visible > 0)
                    draws.Add((NativeSceneAssets.MeshKey(run.Mesh), slot.Key, splat ? null : TileGroundProgramOf(run.Mesh), visible));
            }
        return draws;
    }
}
