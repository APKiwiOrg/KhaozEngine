using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds the last poses a native frame uploaded and the motion it wrote to the bits of the managed one.</summary>
internal static class PairedSkinMotion
{
    const int HeaderBytes = 256, PaletteBytes = 8448, VertexBytes = 64, PositionBytes = 12;

    /// <summary>Returns how many pixels moved by more than half a pixel against the still ground in the first corner.</summary>
    internal static int Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList trace, ITestOutputHelper output)
    {
        NativeRendererMotionTests.Compare(managed, native, trace);
        var motion = managed.MotionResourcesForTests;
        bool active = managed.TemporalActive;
        Assert.Equal(active, managed.MotionTargetForTests is not null);
        int palettes = ComparePoses(KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_PALETTES, motion?.SkinnedPalette.BufferForTests,
            active ? ImageBytes(KHAOZ_RENDER_IMAGE_SKINNED_HEADERS) / HeaderBytes * PaletteBytes : 0);
        int vertices = active ? ImageBytes(KHAOZ_RENDER_IMAGE_DEFORMED_VERTICES) / VertexBytes : 0;
        int positions = ComparePoses(KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS,
            vertices == 0 ? null : motion!.CpuPrevious, vertices * PositionBytes);
        if (!active)
        {
            Assert.Empty(native.ReadNativeMotionTarget().Motion);
            return 0;
        }

        var expected = managed.ReadMotionTargetForTests();
        var actual = native.ReadNativeMotionTarget();
        RequireSameBits(expected, actual);
        int moved = 0;
        float furthest = 0;
        Vector2 camera = actual.Motion[0];
        Assert.False(MotionMath.IsBackground(camera));
        for (int i = 0; i < actual.Motion.Length; i++)
        {
            if (MotionMath.IsBackground(actual.Motion[i])) continue;
            float length = ((actual.Motion[i] - camera) * new Vector2(actual.Width, actual.Height)).Length();
            furthest = MathF.Max(furthest, length);
            if (length > .5f) moved++;
        }
        output.WriteLine($"frame {native.LastTemporalDiagnostics.FrameIndex}: {palettes / PaletteBytes} last palettes and " +
            $"{positions / PositionBytes} last positions, {actual.Width}x{actual.Height} motion with 0 different half floats, " +
            $"{moved} pixels that move against the ground, at most {furthest:F3} px.");
        return moved;

        int ImageBytes(khaoz_render_image_kind kind) => native.CopyNativePackedImage(kind, []);

        int ComparePoses(khaoz_render_diagnostic_kind kind, object? buffer, int size)
        {
            var bytes = new byte[native.CopyNativeRecordedDiagnostics((uint)kind, [])];
            Assert.Equal(size, bytes.Length);
            if (size == 0) return 0;
            Assert.Equal(size, native.CopyNativeRecordedDiagnostics((uint)kind, bytes));
            // Managed uploads the whole palette buffer, and native only the slots a skin reads.
            byte[] uploaded = Assert.Single(trace.Uploads, upload => ReferenceEquals(upload.Buffer, buffer)).Data!;
            if (kind == KHAOZ_RENDER_DIAGNOSTIC_PREVIOUS_SKIN_POSITIONS) Assert.Equal(uploaded.Length, size);
            int same = bytes.AsSpan().CommonPrefixLength(uploaded);
            if (same != size)
                throw new XunitException($"{kind} byte {same} of {size}: expected {uploaded[same]:X2}, got {bytes[same]:X2}.");
            return size;
        }
    }

    internal static void RequireSameBits(MotionTargetReadback expected, MotionTargetReadback actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        // A half float widens without loss, so equal floats are equal half floats.
        var left = MemoryMarshal.Cast<Vector2, ulong>(expected.Motion);
        var right = MemoryMarshal.Cast<Vector2, ulong>(actual.Motion);
        int same = left.CommonPrefixLength(right);
        if (same == left.Length && same == right.Length) return;
        int different = 0;
        for (int i = 0; i < left.Length; i++) different += left[i] == right[i] ? 0 : 1;
        throw new XunitException($"{different} of {left.Length} motion pixels differ, first at {same % expected.Width}, " +
            $"{same / expected.Width}: expected {expected.Motion[same]}, got {actual.Motion[same]}.");
    }
}
