using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.Terrain
{
    public class TerrainChunkBuilderTests
    {
        static TerrainField Field() => new TerrainField(TerrainPresets.Clearing());
        static TerrainChunkRegion Region() => new TerrainChunkRegion { OriginX = -30f, OriginZ = -30f, Size = 60f };

        [Fact]
        public void Surface_vertex_count_matches_the_lod_grid()
        {
            var chunk = TerrainChunkBuilder.Build(Field(), Region(), lod: 1);
            int res = TerrainLod.ResolutionFor(1);
            Assert.Equal((res + 1) * (res + 1), chunk.SurfaceVertexCount);
        }

        [Fact]
        public void Denser_lod_has_more_surface_vertices()
        {
            var near = TerrainChunkBuilder.Build(Field(), Region(), lod: 0);
            var far = TerrainChunkBuilder.Build(Field(), Region(), lod: 2);
            Assert.True(near.SurfaceVertexCount > far.SurfaceVertexCount);
        }

        [Theory]
        [InlineData(-30f, false)] // no whole number of chunk sizes, so the managed loop
        [InlineData(0f, false)]
        [InlineData(0f, true)] // a host's own feature, so the managed loop
        public void Mesh_vertex_heights_equal_the_field(float origin, bool ownFeature)
        {
            // Vertices are CHUNK-LOCAL in X/Z since the chunk-local bake, so the field is sampled at the vertex
            // plus the region origin. Y stays absolute world height.
            TerrainConfig config = TerrainPresets.Clearing();
            if (ownFeature) config.Features = [.. config.Features ?? [], new EastStep()];
            var field = new TerrainField(config);
            var region = new TerrainChunkRegion { OriginX = origin, OriginZ = origin, Size = 60f };
            var chunk = TerrainChunkBuilder.Build(field, region, lod: 1);
            Assert.True(chunk.SurfaceVertexCount > 0);
            for (int i = 0; i < chunk.SurfaceVertexCount; i++)
            {
                var v = chunk.Mesh.Vertices[i].Position;
                Assert.Equal(field.SampleHeight(v.X + region.OriginX, v.Z + region.OriginZ), v.Y, 3);
            }
        }

        [Fact]
        public void Vertices_are_chunk_local_however_far_out_the_chunk_sits()
        {
            // As an assertion on the buffer: a chunk 100 km out has vertices no larger than
            // its own size, so nothing is quantized to that magnitude's float32 lattice at bake time. The old bake
            // wrote 100 km into every vertex, where one ULP is 7.8 mm, and no camera-relative render or physics
            // rebase could recover what the buffer had already lost.
            var field = Field();
            const float far = 100_000f;
            var region = new TerrainChunkRegion { OriginX = far, OriginZ = far, Size = 60f };
            var chunk = TerrainChunkBuilder.Build(field, region, lod: 1);

            Assert.NotEmpty(chunk.Mesh.Vertices);
            foreach (var v in chunk.Mesh.Vertices)
            {
                Assert.InRange(v.Position.X, 0f, region.Size);
                Assert.InRange(v.Position.Z, 0f, region.Size);
            }
            // The bounds follow the vertices, so they are chunk-local too (offset by the region origin for a world
            // box). Y is absolute on both.
            Assert.InRange(chunk.Bounds.Min.X, 0f, region.Size);
            Assert.InRange(chunk.Bounds.Max.Z, 0f, region.Size);

            // And the geometry is EXACTLY what the same chunk shape produces at the origin: same field shape (the
            // Clearing preset is not translation-invariant, so heights differ), but the planar lattice is identical
            // rather than snapped to a coarser one.
            var atOrigin = TerrainChunkBuilder.Build(field, new TerrainChunkRegion { OriginX = 0f, OriginZ = 0f, Size = 60f }, lod: 1);
            Assert.True(chunk.SurfaceVertexCount > 0);
            for (int i = 0; i < chunk.SurfaceVertexCount; i++)
            {
                Assert.Equal(atOrigin.Mesh.Vertices[i].Position.X, chunk.Mesh.Vertices[i].Position.X);
                Assert.Equal(atOrigin.Mesh.Vertices[i].Position.Z, chunk.Mesh.Vertices[i].Position.Z);
            }
        }

        [Fact]
        public void Skirt_adds_vertices_below_the_surface()
        {
            const float skirt = 0.3f;
            var chunk = TerrainChunkBuilder.Build(Field(), Region(), lod: 1, skirtDepth: skirt);
            Assert.True(chunk.Mesh.Vertices.Length > chunk.SurfaceVertexCount);   // skirt vertices present

            // The skirt hangs skirtDepth below the chunk EDGE ring (interior vertices like the lake basin keep no
            // skirt), so compare against the edge minimum, not the global surface minimum.
            int res = TerrainLod.ResolutionFor(1), cols = res + 1;
            float edgeMinY = float.MaxValue;
            for (int iz = 0; iz <= res; iz++)
                for (int ix = 0; ix <= res; ix++)
                    if (ix == 0 || ix == res || iz == 0 || iz == res)
                        edgeMinY = MathF.Min(edgeMinY, chunk.Mesh.Vertices[iz * cols + ix].Position.Y);

            float skirtMinY = float.MaxValue;
            for (int i = chunk.SurfaceVertexCount; i < chunk.Mesh.Vertices.Length; i++)
                skirtMinY = MathF.Min(skirtMinY, chunk.Mesh.Vertices[i].Position.Y);

            Assert.Equal(edgeMinY - skirt, skirtMinY, 3);        // skirt is exactly skirtDepth below the edge
            Assert.True(chunk.Bounds.Min.Y <= skirtMinY);        // bounds reach the dropped skirt
        }

        [Fact]
        public void Bounds_enclose_every_vertex()
        {
            var chunk = TerrainChunkBuilder.Build(Field(), Region(), lod: 1);
            Assert.NotEmpty(chunk.Mesh.Vertices);
            foreach (var v in chunk.Mesh.Vertices)
                Assert.True(chunk.Bounds.Contains(v.Position));
        }

        [Fact]
        public void Splat_array_parallels_the_vertices()
        {
            var chunk = TerrainChunkBuilder.Build(Field(), Region(), lod: 2);
            Assert.NotEmpty(chunk.Mesh.Vertices);
            Assert.Equal(chunk.Mesh.Vertices.Length, chunk.Splat.Length);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void Buffers_are_sized_exactly_and_filled_completely(int lod)
        {
            // Issue #393: the builder writes into exactly-sized arrays instead of growing three lists and copying
            // each one out. That only holds if the counting formula matches what the loops actually write, and the
            // failure mode of getting it wrong is silent: an oversized buffer leaves a tail of default vertices and
            // a tail of (0,0,0) triangles, which renders as a degenerate sliver at the chunk origin rather than
            // throwing. So pin the sizes, and pin that nothing degenerate survives anywhere in the index buffer.
            var chunk = TerrainChunkBuilder.Build(Field(), Region(), lod);
            int res = TerrainLod.ResolutionFor(lod), cols = res + 1;

            Assert.Equal(cols * cols + cols * 4, chunk.Mesh.Vertices.Length);
            Assert.Equal(cols * cols + cols * 4, chunk.Splat.Length);
            Assert.Equal(res * res * 6 + res * 4 * 6, chunk.Mesh.Indices32.Length);

            uint[] idx = chunk.Mesh.Indices32;
            for (int t = 0; t < idx.Length; t += 3)
            {
                uint a = idx[t], b = idx[t + 1], c = idx[t + 2];
                Assert.True(a != b && b != c && a != c, $"degenerate triangle at index {t}: an unfilled buffer tail");
                Assert.True(a < chunk.Mesh.Vertices.Length && b < chunk.Mesh.Vertices.Length && c < chunk.Mesh.Vertices.Length);
            }
        }

        [Fact]
        public void Skirt_vertices_are_the_edge_vertices_dropped_by_the_skirt_depth()
        {
            // The four skirts are written through the same cursor as the surface, so a cursor that lost its place
            // would put an edge copy somewhere other than where its quads expect it. Walk the -Z edge and check the
            // dropped copy sits directly under its own top vertex.
            var chunk = TerrainChunkBuilder.Build(Field(), Region(), lod: 1);
            int res = TerrainLod.ResolutionFor(1), cols = res + 1;
            Assert.True(res > 0);
            int firstSkirt = cols * cols;   // the -Z edge, written first

            for (int ix = 0; ix <= res; ix++)
            {
                var top = chunk.Mesh.Vertices[ix].Position;              // iz = 0 row
                var low = chunk.Mesh.Vertices[firstSkirt + ix].Position;
                Assert.Equal(top.X, low.X, 5);
                Assert.Equal(top.Z, low.Z, 5);
                Assert.Equal(top.Y - 0.3f, low.Y, 5);                    // the default skirtDepth
                Assert.Equal(chunk.Splat[ix].Grass, chunk.Splat[firstSkirt + ix].Grass, 5);
            }
        }

        [Fact]
        public void Adjacent_chunks_share_identical_edge_heights()
        {
            // statelessness/locality at the chunk seam: the +X edge of one chunk equals the -X edge of its neighbour.
            var field = Field();
            var a = TerrainChunkBuilder.Build(field, new TerrainChunkRegion { OriginX = 0f, OriginZ = 0f, Size = 60f }, lod: 1);
            var b = TerrainChunkBuilder.Build(field, new TerrainChunkRegion { OriginX = 60f, OriginZ = 0f, Size = 60f }, lod: 1);
            int res = TerrainLod.ResolutionFor(1), cols = res + 1;
            Assert.True(res > 0);
            for (int iz = 0; iz <= res; iz++)
            {
                var pa = a.Mesh.Vertices[iz * cols + res].Position;   // a, ix = res (world x = 60, local 60)
                var pb = b.Mesh.Vertices[iz * cols + 0].Position;     // b, ix = 0   (world x = 60, local 0)
                Assert.Equal(pa.Y, pb.Y, 4);
            }
        }

        public static TheoryData<string, bool> ParityCases()
        {
            var rows = new TheoryData<string, bool>();
            foreach (string name in new[] { "tier 0", "tier 1", "tier 2", "tier 3", "tier 4", "biome border", "sculpted",
                         "snow line", "steep wall", "water level", "far from origin", "resolution 1", "odd cell size" })
            {
                rows.Add(name, false);
                rows.Add(name, true);
            }
            return rows;
        }

        [Theory]
        [MemberData(nameof(ParityCases))]
        public void The_native_chunk_is_the_managed_chunk_bit_for_bit(string name, bool withRule)
        {
            (TerrainField field, TerrainChunkRegion region, int lod, TerrainLodConfig lods, float snowLine,
                Func<TerrainChunkMesh, bool> reaches) = Parity(name);
            float skirt = lods.SkirtDepthFor(lod, region.Size);
            var managedSeen = new List<TerrainSplatContext>();
            var nativeSeen = new List<TerrainSplatContext>();

            TerrainChunkMesh managed = TerrainChunkBuilder.BuildManaged(field, region, lod, lods.ResolutionFor(lod), skirt,
                snowLine, withRule ? HostRule(managedSeen) : null);
            TerrainChunkMesh native = TerrainChunkBuilder.BuildForUpload(field, region, lod, lods, skirt, snowLine,
                withRule ? HostRule(nativeSeen) : null, splatMesh: true);

            Assert.True(reaches(managed), "the case does not reach what it is named for");
            Assert.NotNull(native.SplatMesh); // only the native route makes one
            AssertSameBits(managed, native);
            Assert.Equal(Bytes(TerrainSplatPacking.PackedMesh(managed).Vertices),
                Bytes(TerrainSplatPacking.PackedMesh(native).Vertices));
            Assert.Equal(managedSeen, nativeSeen);
        }

        sealed class EastStep : ITerrainFeature
        {
            public float Apply(float x, float z, float h) => x > 20f ? h + 3f : h;
        }

        static (TerrainField, TerrainChunkRegion, int, TerrainLodConfig, float, Func<TerrainChunkMesh, bool>) Parity(string name)
        {
            static TerrainChunkRegion At(int x, int z, float size = 60f) => ChunkGrid.RegionOf(new ChunkCoord(x, z), size);
            static bool Any(TerrainChunkMesh m, Func<TerrainSplatWeights, bool> test) => m.Splat.Any(test);

            TerrainLodConfig lods = TerrainLodConfig.Default;
            var field = Field();
            Func<TerrainChunkMesh, bool> always = static m => m.SurfaceVertexCount > 0;
            switch (name)
            {
                case "biome border":
                    return (field, At(0, 0), 1, lods, 60f,
                        m => field.SampleBiome(0f, m.Region.OriginZ) != field.SampleBiome(0f, m.Region.OriginZ + m.Region.Size));
                case "sculpted":
                    var sculpt = new TerrainSculpt(1.5f, [new TerrainSculptTile(0, 0, SculptDeltas())]);
                    return (new TerrainField(TerrainPresets.Clearing(), sculpt), At(0, 0), 0, lods, 60f,
                        m => m.Mesh.Vertices.Any(v => v.Position.Y != field.SampleHeight(v.Position.X, v.Position.Z)));
                case "snow line":
                    return (field, At(0, 0), 1, lods, 20f, m => Any(m, w => w.Snow > 0f) && Any(m, w => w.Snow == 0f));
                case "steep wall":
                    TerrainConfig walled = TerrainPresets.BoundedClearing();
                    return (new TerrainField(walled), At(0, 0), 0, lods, 60f, m => Any(m, w => w.Rock > 0f));
                case "water level":
                    return (field, At(-1, -1, 30f), 1, lods, 60f, m => Any(m, w => w.Sand > 0f));
                case "far from origin":
                    return (field, At(1667, -1667), 1, lods, 60f, always);
                case "resolution 1":
                    return (field, At(-1, 0), 0, new TerrainLodConfig(new TerrainLodTier(1, float.PositiveInfinity)), 60f, always);
                case "odd cell size":
                    return (field, At(-4, 9, 7.3f), 2, lods, 60f, always);
                default:
                    int tier = name[^1] - '0';
                    return (field, At(-1, -1), tier, lods, 60f, always);
            }
        }

        // Uneven ground with a cliff, so the sculpt changes heights, normals and the mix.
        static float[] SculptDeltas()
        {
            var deltas = new float[TerrainSculpt.TileSize * TerrainSculpt.TileSize];
            for (int i = 0; i < deltas.Length; i++)
                deltas[i] = i % 7 * 0.31f + (i % TerrainSculpt.TileSize >= 12 ? 9f : 0f);
            return deltas;
        }

        static Func<TerrainSplatContext, TerrainSplatWeights> HostRule(List<TerrainSplatContext> seen) => context =>
        {
            seen.Add(context);
            TerrainSplatWeights w = context.Default;
            if (context.Height < 3f) w.Sand += 0.25f;
            if (context.Biome == BiomeId.Mountains) w.Dirt += context.Slope01;
            w.Rock += MathF.Abs(context.WorldX - context.WorldZ) % 1f * 0.1f;
            return w.Normalized();
        };

        static void AssertSameBits(TerrainChunkMesh expected, TerrainChunkMesh actual)
        {
            Assert.Equal(Bytes(expected.Mesh.Vertices), Bytes(actual.Mesh.Vertices));
            Assert.Equal(Bytes(expected.Splat), Bytes(actual.Splat));
            Assert.Equal(expected.Mesh.Indices32, actual.Mesh.Indices32);
            Assert.Equal(Bytes([expected.Bounds]), Bytes([actual.Bounds]));
            Assert.Equal(expected.SurfaceVertexCount, actual.SurfaceVertexCount);
            Assert.Equal(expected.Lod, actual.Lod);
            Assert.Equal(expected.Region, actual.Region);
        }

        static byte[] Bytes<T>(T[] values) where T : unmanaged => MemoryMarshal.AsBytes(values.AsSpan()).ToArray();
    }
}
