using System;
using System.Collections.Generic;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Sdk;
using static KhaozEngine.Native.Interop.khaoz_render_image_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds the poses of the outlined skins of a native frame to the bytes that the managed renderer uploaded for its groups.</summary>
internal static class PairedOutlinePoses
{
    internal const int PaletteBytes = 8192, VertexBytes = 64;

    /// <summary>Returns the bytes of the palettes, or of the vertices of a frame that the CPU skins.</summary>
    internal static int Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList trace)
    {
        bool cpuSkinning = !managed.UseGpuSkinning;
        var (kind, other) = cpuSkinning
            ? (KHAOZ_RENDER_IMAGE_OUTLINE_VERTICES, KHAOZ_RENDER_IMAGE_OUTLINE_PALETTES)
            : (KHAOZ_RENDER_IMAGE_OUTLINE_PALETTES, KHAOZ_RENDER_IMAGE_OUTLINE_VERTICES);
        Assert.Equal(0, native.CopyNativePackedImage(other, []));
        var actual = new byte[native.CopyNativePackedImage(kind, [])];
        if (actual.Length != 0) Assert.Equal(actual.Length, native.CopyNativePackedImage(kind, actual));

        var expected = new List<byte>();
        var parts = managed.ManagedFrameUploadBuffer(KHAOZ_RENDER_IMAGE_OUTLINE_PARTS);
        for (int i = 0; i < trace.Uploads.Count; i++)
        {
            // Managed uploads the poses of a group ahead of the slots of the parts, and draws nothing in between.
            if (!ReferenceEquals(trace.Uploads[i].Buffer, parts)) continue;
            int first = i;
            while (first > 0 && trace.Uploads[first - 1].DrawsBefore == trace.Uploads[i].DrawsBefore) first--;
            for (; first < i; first++)
            {
                // A palette keeps its slot for the frame. The vertices of each group start at zero again.
                Assert.Equal(cpuSkinning ? 0 : expected.Count, (int)trace.Uploads[first].Offset);
                expected.AddRange(trace.Uploads[first].Data!);
            }
        }

        Assert.Equal(expected.Count, actual.Length);
        int same = actual.AsSpan().CommonPrefixLength(expected.ToArray());
        if (same != actual.Length)
            throw new XunitException($"{kind} byte {same} of {actual.Length}: expected {expected[same]:X2}, got {actual[same]:X2}.");
        return actual.Length;
    }
}
