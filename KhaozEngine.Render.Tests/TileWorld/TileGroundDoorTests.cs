using System;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The refusals of the tile ground door.</summary>
public sealed unsafe class TileGroundDoorTests
{
    // One drawn tile of grass, two triangles.
    const int Drawn = 6;
    const byte Untouched = 77;

    [Theory]
    [InlineData("stale lease", (int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE)]
    [InlineData("region not loaded", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("another world", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("another catalog", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("reserved slot field", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("slot table with a hole", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("jitter out of range", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    public void A_refusal_writes_nothing_and_hands_out_no_token(string fault, int expected)
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(new RegionCoord(0, 0));
        doc.SetUnderlay(3, 4, 0, TileRenderTestData.Grass);
        TileWorldCatalogs catalogs = TileRenderTestData.Catalogs;

        using TileVersionHold hold = TileNativeWorld.Of(doc).Ask(catalogs).Hold();
        ulong lease = hold.ProductLease(out khaoz_tiles_read_context context);

        // The same call without the fault goes through, so the refusal is the fault's.
        Assert.Equal((int)khaoz_status_code.KHAOZ_OK, Call(lease, context, fault: "", out var accepted));
        using (new NativeProducerResult(accepted.token)) Assert.Equal((uint)Drawn, accepted.vertex_count);

        int status = Call(fault == "stale lease" ? EndedLease() : lease, context, fault, out var refused);

        Assert.Equal(expected, status);
        Assert.False(BytesOf(ref refused).ContainsAnyExcept(Untouched));
    }

    static Span<byte> BytesOf(ref khaoz_producers_tile_ground_result result) =>
        MemoryMarshal.AsBytes(new Span<khaoz_producers_tile_ground_result>(ref result));

    static ulong EndedLease()
    {
        var doc = new TileWorldDocument();
        ulong lease;
        using (TileVersionHold hold = TileNativeWorld.Of(doc).Ask(TileRenderTestData.Catalogs).Hold())
            lease = hold.ProductLease(out _);
        TileNativeWorld.Of(doc).End();
        return lease;
    }

    static int Call(ulong lease, khaoz_tiles_read_context context, string fault,
        out khaoz_producers_tile_ground_result result)
    {
        var slots = new[]
        {
            new khaoz_producers_material_slot { material = 0, slot = 0 },
            new khaoz_producers_material_slot
            {
                material = TileRenderTestData.Grass,
                slot = 1,
                reserved0 = (ushort)(fault == "reserved slot field" ? 1 : 0),
            },
        };
        if (fault == "another world") context.expected_lineage++;
        if (fault == "another catalog") context.expected_binding++;
        result = default;
        BytesOf(ref result).Fill(Untouched);
        fixed (khaoz_producers_material_slot* slotPointer = slots)
        fixed (khaoz_producers_tile_ground_result* resultPointer = &result)
        {
            var desc = new khaoz_producers_tile_ground_desc
            {
                byte_size = (uint)sizeof(khaoz_producers_tile_ground_desc),
                abi_version = khaoz_native_abi_version(),
                context = context,
                rx = fault == "region not loaded" ? 5 : 0,
                jitter_amplitude = fault == "jitter out of range" ? 1f : 0f,
                feather_width_metres = 0.2f,
                slots = slotPointer,
                slot_count = fault == "slot table with a hole" ? 1u : 2u,
            };
            return khaoz_producers_tile_ground(lease, &desc, resultPointer);
        }
    }
}
