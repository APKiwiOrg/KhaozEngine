using System.Linq;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld;
using Xunit;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Tests.TileWorld;

/// <summary>The refusals of the tile ground door.</summary>
public sealed unsafe class TileGroundDoorTests
{
    // One drawn tile of grass, two triangles.
    const int Drawn = 6;
    const uint Untouched = 77;

    [Theory]
    [InlineData("stale lease", (int)khaoz_status_code.KHAOZ_ERROR_STALE_HANDLE)]
    [InlineData("region not loaded", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("short buffer", (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY)]
    [InlineData("short range buffer", (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY)]
    [InlineData("another world", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("another catalog", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("reserved slot field", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("slot table with a hole", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    [InlineData("jitter out of range", (int)khaoz_status_code.KHAOZ_ERROR_INVALID_ARGUMENT)]
    public void A_refusal_writes_nothing_and_a_short_buffer_only_its_counts(string fault, int expected)
    {
        var doc = new TileWorldDocument();
        doc.GetOrCreateRegion(new RegionCoord(0, 0));
        doc.SetUnderlay(3, 4, 0, TileRenderTestData.Grass);
        TileWorldCatalogs catalogs = TileRenderTestData.Catalogs;

        using TileVersionHold hold = TileNativeWorld.Of(doc).Ask(catalogs).Hold();
        ulong lease = hold.ProductLease(out khaoz_tiles_read_context context);

        // The same call without the fault goes through, so the refusal is the fault's.
        Assert.Equal((int)khaoz_status_code.KHAOZ_OK, Call(lease, context, fault: "", out var accepted));
        Assert.Equal((uint)Drawn, accepted.Result.vertex_count);

        int status = Call(fault == "stale lease" ? EndedLease() : lease, context, fault, out var refused);

        Assert.Equal(expected, status);
        Assert.All(refused.Vertices, vertex => Assert.Equal(default, vertex.Position));
        Assert.All(refused.Merged, vertex => Assert.Equal(default, vertex.Position));
        Assert.All(refused.Outlines, normal => Assert.Equal(default, normal));
        Assert.All(refused.Indices, index => Assert.Equal(Untouched, index));
        Assert.Equal(Untouched, refused.Ranges[0].first);
        bool counts = expected == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY;
        Assert.Equal(counts ? (uint)Drawn : Untouched, refused.Result.vertex_count);
        Assert.Equal(counts ? 0u : Untouched, refused.Result.merged_count);
        Assert.Equal(counts ? (uint)TileRegion.TileCount : Untouched, refused.Result.range_count);
    }

    static ulong EndedLease()
    {
        var doc = new TileWorldDocument();
        ulong lease;
        using (TileVersionHold hold = TileNativeWorld.Of(doc).Ask(TileRenderTestData.Catalogs).Hold())
            lease = hold.ProductLease(out _);
        TileNativeWorld.Of(doc).End();
        return lease;
    }

    sealed class Output
    {
        internal ModelVertex[] Vertices { get; } = new ModelVertex[Drawn];
        internal ModelVertex[] Merged { get; } = new ModelVertex[Drawn];
        internal Vector3[] Outlines { get; } = new Vector3[Drawn];
        internal uint[] Indices { get; } = Enumerable.Repeat(Untouched, Drawn).ToArray();
        internal khaoz_producers_ground_range[] Ranges { get; } =
            new khaoz_producers_ground_range[TileRegion.TileCount];
        internal khaoz_producers_tile_ground_result Result;
    }

    static int Call(ulong lease, khaoz_tiles_read_context context, string fault, out Output output)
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
        output = new Output();
        output.Ranges[0].first = Untouched;
        if (fault == "another world") context.expected_lineage++;
        if (fault == "another catalog") context.expected_binding++;
        var result = new khaoz_producers_tile_ground_result
        {
            vertex_count = Untouched,
            merged_count = Untouched,
            range_count = Untouched,
        };
        int status;
        fixed (khaoz_producers_material_slot* slotPointer = slots)
        fixed (ModelVertex* vertexPointer = output.Vertices)
        fixed (ModelVertex* mergedPointer = output.Merged)
        fixed (Vector3* outlinePointer = output.Outlines)
        fixed (uint* indexPointer = output.Indices)
        fixed (khaoz_producers_ground_range* rangePointer = output.Ranges)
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
            var buffers = new khaoz_producers_tile_ground_buffers
            {
                vertices = (khaoz_producers_model_vertex*)vertexPointer,
                merged_vertices = (khaoz_producers_model_vertex*)mergedPointer,
                outline_normals = (float*)outlinePointer,
                indices = indexPointer,
                ranges = rangePointer,
                vertex_capacity = (uint)(fault == "short buffer" ? Drawn - 1 : Drawn),
                range_capacity = (uint)(output.Ranges.Length - (fault == "short range buffer" ? 1 : 0)),
                vertex_stride = (uint)sizeof(ModelVertex),
                range_stride = (uint)sizeof(khaoz_producers_ground_range),
            };
            status = khaoz_producers_tile_ground(lease, &desc, &buffers, &result);
        }

        output.Result = result;
        return status;
    }
}
