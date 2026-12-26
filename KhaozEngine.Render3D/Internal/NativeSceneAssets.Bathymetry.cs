using System;
using System.Runtime.CompilerServices;
using System.Threading;
using KhaozEngine.Gpu;
using KhaozEngine.Render3D.Rendering;

namespace KhaozEngine.Render3D.Internal;

/// <summary>Names one revision of one bathymetry object, alike in every scene and for both renderers.</summary>
internal static class NativeBathymetryKey
{
    static readonly ConditionalWeakTable<WaterBathymetry, StrongBox<uint>> Numbers = new();
    static uint _lastNumber;

    internal static ulong Of(WaterBathymetry field) =>
        ((ulong)Numbers.GetValue(field, static _ => new(Interlocked.Increment(ref _lastNumber))).Value << 32)
        | (uint)field.Revision;
}

internal sealed partial class NativeSceneAssets
{
    readonly StagedWaterField _bathymetry = new(renderer);
    byte[] _bathymetryTexels = [];

    // Only a view with water over a bathymetry calls this, so a field that is switched off keeps its texture.
    internal void PrepareBathymetry(WaterBathymetry field, GpuRetireQueue retire)
    {
        ulong key = NativeBathymetryKey.Of(field);
        if (!_bathymetry.Misses(key, retire)) return;

        int bytes = field.Resolution * field.Resolution * 8;
        if (_bathymetryTexels.Length != bytes) _bathymetryTexels = new byte[bytes];
        WaterBathymetryMap.Pack(field.Depths, _bathymetryTexels, field.Resolution);
        _bathymetry.Load(key, renderer.CreateWaterBathymetry(key, field.Resolution, _bathymetryTexels));
    }

    internal void CommitBathymetry(GpuRetireQueue retire) => _bathymetry.Commit(retire);

    internal bool ReadBathymetry(Span<byte> destination) => _bathymetry.Read(destination);
}
