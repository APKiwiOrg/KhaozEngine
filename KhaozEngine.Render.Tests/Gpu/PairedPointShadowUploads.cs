using System;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Gpu;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using Xunit;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

internal static class PairedPointShadowUploads
{
    internal static void Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList trace, bool compareAtlas)
    {
        var faces = Upload(managed.ManagedPointFaceUploadBuffer);
        AssertBytes("point shadow face ring", faces, Recorded(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_FACES));

        var lights = Upload(managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_POINT_LIGHTS));
        var activeLights = Recorded(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_LIGHTS);
        AssertBytes("point shadow light records", lights,
            activeLights.Length == 0 ? Prepared(KHAOZ_RENDER_IMAGE_POINT_LIGHTS) : activeLights);

        var frame = Upload(managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_MODEL_FRAME));
        var receiver = Recorded(KHAOZ_RENDER_DIAGNOSTIC_POINT_SHADOW_RECEIVERS);
        var actualTail = receiver.Length == 0
            ? Prepared(KHAOZ_RENDER_IMAGE_MODEL_FRAME).AsSpan(1008, 304)
            : receiver.AsSpan();
        AssertBytes("point shadow receiver lanes", frame.AsSpan(1008, 304), actualTail);

        if (compareAtlas)
        {
            var resolved = native.ResolvedPointShadows;
            CompareAtlas(false, resolved.MaxShadowedLights);
            if (resolved.TransientAtlasRows != 0)
                CompareAtlas(true, resolved.TransientAtlasRows);
        }

        void CompareAtlas(bool transient, int rows)
        {
            var expected = managed.DebugReadPointShadowAtlas(out int width, out int height, transient);
            var actual = native.ReadNativePointShadowAtlas(transient);
            int face = native.ResolvedPointShadows.FaceResolution;
            Assert.Equal((width, height), (face * 6, face * rows));
            AssertBytes(transient ? "raw transient R32Float rows" : "raw base R32Float rows",
                MemoryMarshal.AsBytes(expected.AsSpan()), MemoryMarshal.AsBytes(actual.AsSpan()));
        }

        byte[] Upload(IGpuBuffer? buffer)
        {
            var matches = trace.Uploads.Where(upload => ReferenceEquals(upload.Buffer, buffer)).ToArray();
            if (matches.Length == 0) return [];
            var write = Assert.Single(matches);
            Assert.Equal(0u, write.Offset);
            return Assert.IsType<byte[]>(write.Data);
        }

        byte[] Prepared(khaoz_render_image_kind kind)
        {
            byte[] bytes = new byte[native.CopyNativePackedImage(kind, [])];
            if (bytes.Length != 0) Assert.Equal(bytes.Length, native.CopyNativePackedImage(kind, bytes));
            return bytes;
        }

        byte[] Recorded(khaoz_render_diagnostic_kind kind)
        {
            byte[] bytes = new byte[native.CopyNativeRecordedDiagnostics((uint)kind, [])];
            if (bytes.Length != 0) Assert.Equal(bytes.Length, native.CopyNativeRecordedDiagnostics((uint)kind, bytes));
            return bytes;
        }
    }

    static void AssertBytes(string image, ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        int prefix = expected.CommonPrefixLength(actual);
        Assert.True(prefix == expected.Length, $"{image} differs at byte {prefix} of {expected.Length}.");
    }
}
