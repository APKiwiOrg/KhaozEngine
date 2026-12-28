using System;
using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

/// <summary>What the baked spectrum of a sea depends on. Everything else of a sea is a value of the frame.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct NativeOceanBake(float WindSpeed, float WindDirection, float Fetch, float Depth,
    float Spread, float Swell, float SwellDirection, float Cutoff, int Seed, int Cascades, float Tile, float Ratio,
    int Resolution)
{
    internal static NativeOceanBake Of(WaterSeaState sea) => new(sea.WindSpeed, sea.WindDirectionDegrees,
        sea.FetchKilometres, sea.DepthMetres, sea.DirectionalSpread, sea.SwellAmount, sea.SwellDirectionDegrees,
        sea.SmallWaveCutoffMetres, sea.Seed, Math.Clamp(sea.CascadeCount, 1, OceanSpectrum.MaxCascades),
        sea.CascadeTileMetres, sea.CascadeTileRatio, OceanFftProducer.ClampResolution(sea.CascadeResolution));

    /// <summary>Names equal seas alike in every scene and for both renderers. Never zero.</summary>
    internal ulong Key
    {
        get
        {
            var self = this;
            ulong hash = 14695981039346656037UL;
            foreach (byte value in MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref self, 1)))
                hash = unchecked((hash ^ value) * 1099511628211UL);
            return hash == 0 ? 1 : hash;
        }
    }
}

internal sealed partial class NativeSceneAssets
{
    readonly StagedWaterField _spectrum = new(renderer);

    // Only a view with an ocean calls this, so a sea that is out of use keeps its spectrum.
    internal void PrepareOceanSpectrum(WaterSeaState sea, GpuRetireQueue retire)
    {
        var bake = NativeOceanBake.Of(sea);
        ulong key = bake.Key;
        if (!_spectrum.Misses(key, retire)) return;

        int texels = bake.Resolution * bake.Resolution, total = texels * bake.Cascades;
        var waves = ArrayPool<Vector4>.Shared.Rent(total);
        try
        {
            var desc = new khaoz_assets_water_spectrum_desc
            {
                caller_key = key, resolution = (uint)bake.Resolution, cascade_count = (uint)bake.Cascades,
            };
            float heightVariance = 0f;
            for (int cascade = 0; cascade < bake.Cascades; cascade++)
            {
                var baked = OceanSpectrum.BuildInitialSpectrum(sea, cascade, bake.Resolution,
                    waves.AsSpan(cascade * texels, texels));
                desc.tile_metres[cascade] = OceanSpectrum.TileMetres(cascade, bake.Tile, bake.Ratio);
                desc.slope_variance[cascade] = baked.SlopeVariance;
                desc.mean_wave_number[cascade] = baked.MeanWavenumber;
                heightVariance += baked.HeightVariance;
            }
            desc.significant_height = WaterShoaling.SignificantHeight(heightVariance);
            _spectrum.Load(key, renderer.CreateWaterSpectrum(desc, waves.AsSpan(0, total)));
            OceanSnapshotDiagnostics.Current?.SpectrumFacts(
                MemoryMarshal.CreateReadOnlySpan(ref desc.tile_metres[0], OceanSpectrum.MaxCascades),
                MemoryMarshal.CreateReadOnlySpan(ref desc.slope_variance[0], OceanSpectrum.MaxCascades),
                MemoryMarshal.CreateReadOnlySpan(ref desc.mean_wave_number[0], OceanSpectrum.MaxCascades),
                desc.significant_height);
        }
        finally
        {
            ArrayPool<Vector4>.Shared.Return(waves);
        }
    }

    internal void CommitOceanSpectrum(GpuRetireQueue retire) => _spectrum.Commit(retire);

    internal bool ReadOceanSpectrum(Span<byte> destination) => _spectrum.Read(destination);
}
