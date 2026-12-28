using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Metal.Internal;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Gpu;

internal sealed class OceanRepeatCapture(bool hasOcean) : OceanSnapshotDiagnostics
{
    internal const int SceneWidth = 1600, SceneHeight = 900;
    readonly List<OceanRepeatStage> _inputs = [];
    readonly List<OceanRepeatStage> _images = [];
    readonly List<ulong> _digests = [];
    int _frame;

    internal byte[]? LeadingSea { private get; set; }

    internal IReadOnlyList<OceanRepeatStage> Stages
    {
        get
        {
            if (LeadingSea is not { } sea) return [.. _inputs, .. _images];
            int width = PerPlaneWaterLookGpuTests.W, height = PerPlaneWaterLookGpuTests.H;
            return [new("sea-only-final", width, height, 4, OceanScalar.Byte, sea), .. _inputs, .. _images];
        }
    }
    internal IReadOnlyList<ulong> Digests => _digests;
    internal string Adapter { get; private set; } = "";

    internal override void Upload(string name, ReadOnlySpan<byte> bytes) =>
        _inputs.Add(new($"{name}-{_frame}", bytes.Length / sizeof(float), 1, 1, OceanScalar.Single, bytes.ToArray()));

    internal override void SpectrumFacts(ReadOnlySpan<float> tiles, ReadOnlySpan<float> slopes,
        ReadOnlySpan<float> meanWaveNumbers, float significantHeight) =>
        Upload("spectrum-statistics", MemoryMarshal.AsBytes(
            (ReadOnlySpan<float>)[.. tiles, .. slopes, .. meanWaveNumbers, significantHeight]));

    internal override void Submitted(Scene3D scene, int frame)
    {
        Assert.Equal(_frame, frame);
        _digests.Add(NativeRendererMotionTests.PacketDigest(scene));
        if (scene.LastFrameRenderer == RendererKind.Native && hasOcean)
        {
            var fft = PairedOceanMaps.Recorded(scene, KHAOZ_RENDER_DIAGNOSTIC_OCEAN_PARAMETERS);
            Assert.Equal(80, fft.Length);
            Upload("fft", fft);
            var slots = PairedOceanMaps.Recorded(scene, KHAOZ_RENDER_DIAGNOSTIC_WATER_SLOTS);
            Assert.NotEmpty(slots);
            Upload("water-slots", slots);
        }
        _frame++;
    }

    internal override void Delivered(Scene3D scene, IGpuDevice device, IGpuTexture target, byte[] pixels)
    {
        Assert.Equal(3, _frame);
        Assert.Equal(1, scene.RenderTargetSampleCount);
        Adapter = $"{device.Capabilities.DeviceName} ({device.GetType().Name})";
        if (scene.LastFrameRenderer == RendererKind.Native) ReadNative(scene);
        else ReadManaged(scene, device);
        int width = (int)target.Width, height = (int)target.Height;
        _images.Add(new("final", width, height, 4, OceanScalar.Byte, pixels));
        byte[] reread = GpuReadback.ToRgba(device, target, width, height);
        Assert.True(pixels.AsSpan().SequenceEqual(reread), "The delivered image changed across the retained-target reads.");
    }

    void ReadNative(Scene3D scene)
    {
        if (hasOcean)
        {
            var (size, cascades) = PairedOceanMaps.Shape(scene.Post.Water.SeaState);
            byte[] spectrum = new byte[size * size * cascades * 4 * sizeof(float)];
            Assert.True(scene.ReadNativeOceanSpectrum(spectrum));
            AddSpectrum(spectrum, size, cascades);
            ReadMaps(size, cascades, PairedOceanMaps.Recorded(scene, KHAOZ_RENDER_DIAGNOSTIC_WATER_OCEAN_MAP));
        }
        AddSceneImage("hardware-depth", OceanScalar.Single, 1,
            PairedOceanMaps.Recorded(scene, KHAOZ_RENDER_DIAGNOSTIC_SCENE_DEPTH));
        AddSceneImage("depth-colour", OceanScalar.Single, 1,
            PairedOceanMaps.Recorded(scene, KHAOZ_RENDER_DIAGNOSTIC_SCENE_DEPTH_COLOR));
        byte[] colour = PairedOceanMaps.Recorded(scene, KHAOZ_RENDER_DIAGNOSTIC_SCENE_COLOR);
        AddSceneImage("pre-tone", OceanScalar.Half, 4, colour.AsSpan(0, SceneWidth * SceneHeight * 8).ToArray());
    }

    void ReadManaged(Scene3D scene, IGpuDevice device)
    {
        if (hasOcean)
        {
            var (size, cascades) = PairedOceanMaps.Shape(scene.Post.Water.SeaState);
            var spectrum = GpuReadback.ReadBuffer<byte>(device, scene.ManagedSnapshotSpectrum!,
                size * size * cascades * 4 * sizeof(float));
            AddSpectrum(spectrum, size, cascades);
            var map = scene.ManagedOceanMap;
            Assert.Equal(((uint)size, (uint)size, 1u), (map.Width, map.Height, map.MipLevels));
            for (uint layer = 0; layer < 2 * cascades; layer++)
                _images.Add(new($"ocean-map-{layer}", size, size, 4, OceanScalar.Half,
                    OceanReferenceMaps.ReadSubresource(device, map, 0, layer)));
        }
        AddSceneImage("hardware-depth", OceanScalar.Single, 1,
            ReadTexture(device, scene.ManagedSnapshotDepth, GpuPixelFormat.R32Float, sizeof(float), depth: true));
        AddSceneImage("depth-colour", OceanScalar.Single, 1,
            ReadTexture(device, scene.ResolvedDepthTarget, GpuPixelFormat.R32Float, sizeof(float)));
        AddSceneImage("pre-tone", OceanScalar.Half, 4,
            ReadTexture(device, scene.ColorTargetsForTests.ColorTex, GpuPixelFormat.R16G16B16A16Float, 8));
    }

    void AddSpectrum(byte[] bytes, int side, int cascades) =>
        _inputs.Insert(0, new("h0", side, side * cascades, 4, OceanScalar.Single, bytes));

    void ReadMaps(int side, int cascades, byte[] bytes)
    {
        int layerBytes = side * side * 8;
        Assert.Equal(2 * cascades * layerBytes, bytes.Length);
        for (int layer = 0; layer < 2 * cascades; layer++)
            _images.Add(new($"ocean-map-{layer}", side, side, 4, OceanScalar.Half,
                bytes.AsSpan(layer * layerBytes, layerBytes).ToArray()));
    }

    void AddSceneImage(string name, OceanScalar scalar, int channels, byte[] bytes) =>
        _images.Add(new(name, SceneWidth, SceneHeight, channels, scalar, bytes));

    static byte[] ReadTexture(IGpuDevice device, IGpuTexture texture, GpuPixelFormat format, int texelBytes, bool depth = false)
    {
        Assert.Equal(((uint)SceneWidth, (uint)SceneHeight), (texture.Width, texture.Height));
        using var staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(
            texture.Width, texture.Height, format, GpuTextureUsage.Staging));
        using var commands = device.Factory.CreateCommandList();
        using (GpuRecording.Open(device, commands, nameof(OceanRepeatCapture)))
        {
            if (depth && OperatingSystem.IsMacOS() && commands is MetalCommandList control)
                control.CopySnapshotDepth(texture, staging);
            else
                commands.CopyTextureSubresource(texture, 0, 0, staging, texture.Width, texture.Height);
        }
        device.Submit(commands);
        device.WaitForIdle();
        int rowBytes = SceneWidth * texelBytes;
        byte[] bytes = new byte[rowBytes * SceneHeight];
        MappedData map = device.Map(staging, GpuMapMode.Read);
        try
        {
            Assert.True(map.RowPitch >= rowBytes);
            for (int y = 0; y < SceneHeight; y++)
                Marshal.Copy(map.Data + (int)(y * map.RowPitch), bytes, y * rowBytes, rowBytes);
        }
        finally { device.Unmap(staging); }
        return bytes;
    }
}
