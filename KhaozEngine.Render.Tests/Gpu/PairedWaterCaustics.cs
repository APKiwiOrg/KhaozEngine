using System;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Render3D.Rendering;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Compares what each frame uploads for the caustics and both of their atlases with managed, before its pixels.</summary>
internal sealed class PairedWaterCaustics(IGpuDevice device, ITestOutputHelper output, string name)
{
    internal const uint WindowOffset = WaterVolumeClusterBuilder.WindowUIntOffset * sizeof(uint);
    const int SlotBytes = (int)WaterCausticRenderer.SlotBytes, CapacityLane = 5, TexelBytes = 8;
    const int FieldSide = WaterSurfaceWindow.Cells, MapSide = (int)(WaterSurfaceWindow.ExtentMetres / WaterSurfaceWindow.MapTexelMetres);

    int _frame;

    /// <summary>Managed sizes its atlases in the preparation, so a view that is never recorded can leave it with larger ones.</summary>
    internal bool ManagedHoldsMore { get; set; }

    /// <summary>With shadowed lamps the slots of the lamps are only recorded, so the prepared lamps are left to another comparison.</summary>
    internal bool ShadowedLamps { get; set; }

    /// <summary>The layers of the native atlases after the last frame, zero before one drew them.</summary>
    internal int Layers { get; private set; }

    /// <summary>The range of the terms in the last map, over every layer and slice.</summary>
    internal (float Low, float High) Terms { get; private set; } = (1f, 1f);

    internal void Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        string frame = $"{name} frame {_frame++}";
        int bodies = managed.WaterCausticDiagnostics.DrawnPlanes;
        byte[] slots = Image(KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_SLOTS), uploadedSlots = Uploaded(managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_SLOTS), 0);
        Assert.Equal(bodies * SlotBytes, slots.Length);
        // The managed buffer has spare slots behind those of the view.
        Equal(frame, "slots", uploadedSlots.AsSpan(0, slots.Length), WithManagedCapacity(slots, uploadedSlots));
        Equal(frame, "instances", Uploaded(managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_INSTANCES), 0),
            Image(KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_INSTANCES));

        byte[] window = Uploaded(managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_WATER_VOLUMES), WindowOffset);
        float[] expected = window.Length == 0 ? new float[4] : MemoryMarshal.Cast<byte, float>(window).ToArray();
        float[] received = ReceiverWindow(native);
        Assert.Equal(window.Length != 0, received[3] > 0f);
        if (ManagedHoldsMore && received[3] > 0f) Assert.True(received[3] < expected[3]);
        Assert.Equal(expected[..(ManagedHoldsMore ? 3 : 4)], received[..(ManagedHoldsMore ? 3 : 4)]);
        PairedPointLightUploads.CompareWithWater(managed, native, trace, comparePreparedLights: !ShadowedLamps);

        byte[] field = Recorded(KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_FIELD), map = Recorded(KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTIC_MAP);
        Layers = map.Length / (MapSide * MapSide * TexelBytes);
        Assert.Equal(Layers, field.Length / (FieldSide * FieldSide * TexelBytes));
        if (Layers == 0)
        {
            Assert.Equal(0, bodies);
            return;
        }
        if (!ManagedHoldsMore) Assert.Equal(managed.WaterCausticMapForTests!.Width, (uint)(Layers * MapSide));
        CompareAtlas(frame, "field", field, managed.WaterSurfaceFieldForTests!, FieldSide);
        // Another column of a wider atlas rounds the landed triangles differently, so then only the pixels compare the maps.
        if (ManagedHoldsMore) output.WriteLine($"{frame}: {Difference(map, managed.WaterCausticMapForTests!)}");
        else CompareAtlas(frame, "map", map, managed.WaterCausticMapForTests!, MapSide);
        Terms = Range(map);
        output.WriteLine($"{frame}: {bodies} bodies with {slots.Length + Image(KHAOZ_RENDER_IMAGE_WATER_CAUSTIC_INSTANCES).Length} equal upload bytes, " +
            $"{Layers} equal atlas layers, terms from {Terms.Low:F4} to {Terms.High:F4}.");

        byte[] Uploaded(IGpuBuffer? buffer, uint offset) => trace.Uploads
            .Where(upload => buffer is not null && ReferenceEquals(upload.Buffer, buffer) && upload.Offset == offset)
            .Select(upload => upload.Data!).SingleOrDefault() ?? [];

        byte[] Image(khaoz_render_image_kind kind) => NativeWaterVolumeImageTests.Image<byte>(native, kind).ToArray();

        byte[] Recorded(khaoz_render_diagnostic_kind kind)
        {
            var bytes = new byte[native.CopyNativeRecordedDiagnostics((uint)kind, [])];
            if (bytes.Length != 0) Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)kind, bytes));
            return bytes;
        }
    }

    ReadOnlySpan<byte> WithManagedCapacity(byte[] slots, byte[] managed)
    {
        if (!ManagedHoldsMore) return slots;
        byte[] changed = [.. slots];
        for (int slot = 0; slot < slots.Length; slot += SlotBytes)
            managed.AsSpan(slot + CapacityLane * sizeof(float), sizeof(float)).CopyTo(changed.AsSpan(slot + CapacityLane * sizeof(float)));
        return changed;
    }

    static float[] ReceiverWindow(Scene3D native)
    {
        khaoz_render_water_caustics counts = default;
        var bytes = MemoryMarshal.AsBytes(new Span<khaoz_render_water_caustics>(ref counts));
        if (native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS, []) != 0)
            Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)KHAOZ_RENDER_DIAGNOSTIC_WATER_CAUSTICS, bytes));
        return counts.receiver_window[..].ToArray();
    }

    void CompareAtlas(string frame, string atlas, byte[] native, IGpuTexture texture, int side)
    {
        Assert.Equal(GpuPixelFormat.R16G16B16A16Float, texture.Format);
        byte[] managed = Texels(texture);
        int nativeRow = Layers * side * TexelBytes, managedRow = (int)texture.Width * TexelBytes, compared = Math.Min(nativeRow, managedRow);
        for (int y = 0; y < side; y++)
            Equal(frame, $"{atlas} atlas row {y}", managed.AsSpan(y * managedRow, compared), native.AsSpan(y * nativeRow, compared));
    }

    string Difference(byte[] native, IGpuTexture texture)
    {
        ReadOnlySpan<Half> terms = MemoryMarshal.Cast<byte, Half>(native), others = MemoryMarshal.Cast<byte, Half>(Texels(texture));
        int nativeRow = terms.Length / MapSide, managedRow = others.Length / MapSide, compared = Math.Min(nativeRow, managedRow), changed = 0;
        float largest = 0f;
        for (int y = 0; y < MapSide; y++)
            for (int x = 0; x < compared; x++)
            {
                float difference = MathF.Abs((float)terms[y * nativeRow + x] - (float)others[y * managedRow + x]);
                if (difference != 0f) (changed, largest) = (changed + 1, MathF.Max(largest, difference));
            }
        return $"{changed} of {compared * MapSide} terms of the smaller map differ, by up to {largest:F4}";
    }

    byte[] Texels(IGpuTexture texture)
    {
        using var staging = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(texture.Width, texture.Height,
            texture.Format, GpuTextureUsage.Staging));
        using (var commands = device.Factory.CreateCommandList())
        {
            using (GpuRecording.Open(device, commands, nameof(PairedWaterCaustics))) commands.CopyTexture(texture, staging);
            device.Submit(commands);
            device.WaitForIdle();
        }
        int row = (int)texture.Width * TexelBytes;
        var texels = new byte[row * texture.Height];
        var mapped = device.Map(staging, GpuMapMode.Read);
        try
        {
            for (int y = 0; y < texture.Height; y++) Marshal.Copy(mapped.Data + (int)(y * mapped.RowPitch), texels, y * row, row);
        }
        finally { device.Unmap(staging); }
        return texels;
    }

    static (float Low, float High) Range(byte[] map)
    {
        var (low, high) = (Half.PositiveInfinity, Half.NegativeInfinity);
        foreach (var term in MemoryMarshal.Cast<byte, Half>(map))
        {
            Assert.True(Half.IsFinite(term));
            if (term < low) low = term;
            if (term > high) high = term;
        }
        return ((float)low, (float)high);
    }

    static void Equal(string frame, string image, ReadOnlySpan<byte> managed, ReadOnlySpan<byte> native)
    {
        int first = managed.CommonPrefixLength(native);
        Assert.True(first == managed.Length && first == native.Length,
            $"{frame}: the {image} differ at byte {first} of {managed.Length}, native has {native.Length}.");
    }
}
