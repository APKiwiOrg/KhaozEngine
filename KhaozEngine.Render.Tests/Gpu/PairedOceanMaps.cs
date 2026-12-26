using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Compares the spectrum, the maps and the foam of each recorded ocean with managed, before its pixels.</summary>
internal sealed class PairedOceanMaps(IGpuDevice device, ITestOutputHelper output, string name)
{
    const int TexelBytes = 8, FoamLane = 2;

    int _frame;
    ulong _baked;
    byte[] _spectrum = [];

    /// <summary>The largest foam of the last compared frame.</summary>
    internal float Foam { get; private set; }

    internal void Compare(Scene3D managed, Scene3D native)
    {
        string frame = $"{name} frame {_frame++}";
        var sea = native.Post.Water.SeaState;
        var (resolution, cascades) = Shape(sea);
        CompareSpectrum(native, sea, resolution, cascades);

        byte[] map = Recorded(native, KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_MAP);
        var texture = managed.ManagedOceanMap;
        bool mipped = native.Post.Water.GridMode == WaterGridMode.Clipmap;
        Assert.Equal(((uint)resolution, mipped ? BitOperations.Log2((uint)resolution) + 1u : 1u), (texture.Width, texture.MipLevels));
        int offset = 0;
        for (uint layer = 0; layer < 2 * cascades; layer++)
            for (uint level = 0; level < texture.MipLevels; level++)
            {
                byte[] expected = OceanReferenceMaps.ReadSubresource(device, texture, level, layer);
                Assert.True(map.Length >= offset + expected.Length, $"{frame}: native has only {map.Length} bytes of maps.");
                int first = expected.AsSpan().CommonPrefixLength(map.AsSpan(offset, expected.Length));
                Assert.True(first == expected.Length, $"{frame}: level {level} of layer {layer} differs at texel {first / TexelBytes}.");
                offset += expected.Length;
            }
        Assert.Equal(map.Length, offset);
        Foam = CompareFoam(native, map, resolution, cascades, mipped);
        output.WriteLine($"{frame}: {cascades} cascades of {resolution} points, {map.Length} equal map bytes, foam up to {Foam:F4}, " +
            $"managed waited {managed.LastWaterStats.OceanStallMs:F2} ms.");
    }

    internal static (int Resolution, int Cascades) Shape(WaterSeaState sea) =>
        (OceanFftProducer.ClampResolution(sea.CascadeResolution), Math.Clamp(sea.CascadeCount, 1, OceanSpectrum.MaxCascades));

    /// <summary>The base level of a layer of the recorded native maps, every cascade's displacement before every cascade's slope.</summary>
    internal static float[] Layer(Scene3D native, int layer)
    {
        var (resolution, _) = Shape(native.Post.Water.SeaState);
        byte[] map = Recorded(native, KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_MAP);
        int stride = LayerBytes(resolution, native.Post.Water.GridMode == WaterGridMode.Clipmap);
        return OceanReferenceMaps.ToFloats(map.AsSpan(layer * stride, resolution * resolution * TexelBytes));
    }

    internal static byte[] Recorded(Scene3D native, khaoz_render_diagnostic_kind kind)
    {
        var bytes = new byte[native.CopyNativeRecordedDiagnostics((uint)kind, [])];
        if (bytes.Length != 0) Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)kind, bytes));
        return bytes;
    }

    static int LayerBytes(int resolution, bool mipped)
    {
        int bytes = 0;
        for (int side = resolution; side > 0; side = mipped ? side / 2 : 0) bytes += side * side * TexelBytes;
        return bytes;
    }

    void CompareSpectrum(Scene3D native, WaterSeaState sea, int resolution, int cascades)
    {
        ulong key = NativeOceanBake.Of(sea).Key;
        if (key != _baked)
        {
            int texels = resolution * resolution;
            var waves = new Vector4[texels * cascades];
            for (int cascade = 0; cascade < cascades; cascade++)
                OceanSpectrum.BuildInitialSpectrum(sea, cascade, resolution, waves.AsSpan(cascade * texels, texels));
            (_baked, _spectrum) = (key, MemoryMarshal.AsBytes(waves.AsSpan()).ToArray());
        }
        var uploaded = new byte[_spectrum.Length];
        Assert.True(native.ReadNativeOceanSpectrum(uploaded));
        Assert.True(uploaded.AsSpan().SequenceEqual(_spectrum), "The uploaded spectrum is not the one this sea bakes.");
    }

    // The maps carry the foam of the frame, so the buffer it accumulates in has to round to them.
    static float CompareFoam(Scene3D native, byte[] map, int resolution, int cascades, bool mipped)
    {
        const float HalfStep = 1f / 1024f;
        var foam = MemoryMarshal.Cast<byte, float>(Recorded(native, KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_FOAM));
        int texels = resolution * resolution, stride = LayerBytes(resolution, mipped);
        Assert.Equal(texels * cascades, foam.Length);
        float largest = 0f;
        for (int cascade = 0; cascade < cascades; cascade++)
        {
            var slopes = MemoryMarshal.Cast<byte, Half>(map.AsSpan((cascades + cascade) * stride, texels * TexelBytes));
            for (int i = 0; i < texels; i++)
            {
                float value = foam[cascade * texels + i];
                Assert.InRange(value - (float)slopes[i * 4 + FoamLane], -HalfStep, HalfStep);
                largest = MathF.Max(largest, value);
            }
        }
        return largest;
    }
}
