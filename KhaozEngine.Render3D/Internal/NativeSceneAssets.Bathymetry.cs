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
    readonly record struct Bathymetry(ulong Key, ulong Token);

    Bathymetry _recordedBathymetry, _preparedBathymetry;
    byte[] _bathymetryTexels = [];

    // Only a view with water over a bathymetry calls this, so a field that is switched off keeps its texture.
    internal void PrepareBathymetry(WaterBathymetry field, GpuRetireQueue retire)
    {
        ulong key = NativeBathymetryKey.Of(field);
        if (key == _preparedBathymetry.Key) return;
        var unrecorded = _preparedBathymetry;
        _preparedBathymetry = _recordedBathymetry;
        if (unrecorded.Token != _recordedBathymetry.Token) RetireBathymetry(unrecorded.Token, retire);
        if (key == _recordedBathymetry.Key) return;

        int bytes = field.Resolution * field.Resolution * 8;
        if (_bathymetryTexels.Length != bytes) _bathymetryTexels = new byte[bytes];
        WaterBathymetryMap.Pack(field.Depths, _bathymetryTexels, field.Resolution);
        _preparedBathymetry = new(key, renderer.CreateWaterBathymetry(key, field.Resolution, _bathymetryTexels));
    }

    /// <summary>Call after a view that carried the prepared bathymetry has recorded.</summary>
    internal void CommitBathymetry(GpuRetireQueue retire)
    {
        var replaced = _recordedBathymetry;
        _recordedBathymetry = _preparedBathymetry;
        if (replaced.Token != _recordedBathymetry.Token) RetireBathymetry(replaced.Token, retire);
    }

    void RetireBathymetry(ulong token, GpuRetireQueue retire)
    {
        if (token == 0) return;
        renderer.UnpublishWaterField(token);
        retire.Retire(new AssetRetirement(renderer, token));
    }

    internal bool ReadBathymetry(Span<byte> destination)
    {
        if (_preparedBathymetry.Token == 0) return false;
        renderer.ReadWaterField(_preparedBathymetry.Token, destination);
        return true;
    }
}
