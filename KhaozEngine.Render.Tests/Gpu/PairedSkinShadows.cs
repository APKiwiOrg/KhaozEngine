using System;
using System.Linq;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Native.Interop.khaoz_render_diagnostic_kind;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Holds the slots of a native frame's skinned casters and its cascade atlas to the managed ones.</summary>
internal static class PairedSkinShadows
{
    const int SlotBytes = 256, SolidBytes = 64, DissolvingBytes = 160;

    internal static void Compare(Scene3D managed, Scene3D native, RecordingGpuCommandList recording, ITestOutputHelper output)
    {
        var shadow = native.LastShadowPassDiagnostics;
        int kept = native.CopyNativePackedImage(khaoz_render_image_kind.KHAOZ_RENDER_IMAGE_SKINNED_HEADERS, []) / SlotBytes;
        int casters = shadow.SkinnedDrawCalls == 0 ? 0 : shadow.SkinnedCasterCount;
        int cascadeSlots = CompareSlots(KHAOZ_RENDER_DIAGNOSTIC_CASCADE_SKIN_SLOTS, casters == 0 ? 0 : kept * shadow.CascadeCount);
        Assert.Equal(kept == 0 ? 0 : casters * shadow.CascadeCount, cascadeSlots);
        bool points = shadow.PointDynamicSkinnedDrawCalls + shadow.PointStaticTransientSkinnedDrawCalls
            + shadow.PointStaticFallbackSkinnedDrawCalls > 0;
        int pointSlots = CompareSlots(KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS, points ? kept : 0);
        Assert.Equal(points && kept != 0, pointSlots != 0);

        int texels = CompareAtlas(managed, native);
        output.WriteLine($"{cascadeSlots} cascade slots, {pointSlots} point slots and {texels} atlas texels are equal.");

        // Managed keeps old bytes in the slots nothing reads and behind the matrix of a solid caster.
        int CompareSlots(khaoz_render_diagnostic_kind kind, int count)
        {
            var actual = new byte[native.CopyNativeRecordedDiagnostics((uint)kind, [])];
            Assert.Equal(count * SlotBytes, actual.Length);
            if (count == 0) return 0;
            Assert.Equal(actual.Length, native.CopyNativeRecordedDiagnostics((uint)kind, actual));
            int used = 0;
            for (int slot = 0; slot < count; slot++)
                if (Payload(actual, slot).Length != 0) used++;
            Assert.Contains(recording.Uploads, upload => upload.Data is { } data && Holds(data, actual));
            return used;

            bool Holds(byte[] uploaded, byte[] slots)
            {
                if (uploaded.Length < slots.Length) return false;
                for (int slot = 0; slot < count; slot++)
                    if (!uploaded.AsSpan(slot * SlotBytes).StartsWith(Payload(slots, slot))) return false;
                return true;
            }

            ReadOnlySpan<byte> Payload(byte[] slots, int slot)
            {
                var bytes = slots.AsSpan(slot * SlotBytes, SlotBytes);
                if (!bytes.ContainsAnyExcept((byte)0)) return [];
                if (kind == KHAOZ_RENDER_DIAGNOSTIC_POINT_SKIN_SLOTS) return bytes;
                return bytes[..(bytes[SolidBytes..].ContainsAnyExcept((byte)0) ? DissolvingBytes : SolidBytes)];
            }
        }
    }

    /// <summary>Holds every texel of the cascade atlas to the managed one, and returns how many a frame with cascades has.</summary>
    internal static int CompareAtlas(Scene3D managed, Scene3D native)
    {
        if (!native.LastShadowPassDiagnostics.Active) return 0;
        float[] expected = managed.DebugReadShadowMap(out _, out _), actual = native.ReadNativeShadowMap();
        Assert.Equal(expected.Length, actual.Length);
        var differing = Enumerable.Range(0, expected.Length)
            .Where(i => BitConverter.SingleToInt32Bits(expected[i]) != BitConverter.SingleToInt32Bits(actual[i])).ToArray();
        Assert.True(differing.Length == 0, $"{differing.Length} of {expected.Length} cascade atlas texels differ, "
            + string.Join(", ", differing.Take(4).Select(i => $"{expected[i]} and {actual[i]} at {i}")));
        return expected.Length;
    }
}
