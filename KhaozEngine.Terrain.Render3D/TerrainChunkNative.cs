using System;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Render3D;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Terrain
{
    /// <summary>Meshes a chunk in one native call over one version of the field.</summary>
    internal static unsafe class TerrainChunkNative
    {
        private static readonly khaoz_producers_terrain_chunk_desc Look = DescribeLook();

        /// <summary>The chunk, or null when the native producer cannot answer this field or region.</summary>
        internal static TerrainChunkMesh? TryBuild(TerrainField field, TerrainChunkRegion region, int lod, int res,
            float skirtDepth, float snowLine, Func<TerrainSplatContext, TerrainSplatWeights>? splatRule, bool splatMesh)
        {
            // Both refusals are known before any work: a region off the cell lattice and a field with managed sampling.
            if (!TryCell(region.OriginX, region.Size, out int cellX) || !TryCell(region.OriginZ, region.Size, out int cellZ))
                return null;
            if (!field.View.TryAcquireRendererLease(out var lease, out _))
                return null;

            try
            {
                var desc = Look;
                desc.cell_x = cellX;
                desc.cell_z = cellZ;
                desc.metres_per_cell = region.Size;
                desc.resolution = (uint)res;
                desc.skirt_depth = skirtDepth;
                desc.snow_line = snowLine;
                return Build(lease.Token, desc, region, lod, splatRule, splatMesh);
            }
            finally
            {
                lease.Dispose();
            }
        }

        // The native sample grid starts at cell * size in float32, so any other origin would move the chunk.
        private static bool TryCell(float origin, float size, out int cell)
        {
            cell = 0;
            float nearest = MathF.Round(origin / size);
            if (!(size > 0f) || !float.IsFinite(origin + size) || !(MathF.Abs(nearest) < int.MaxValue))
                return false;

            cell = (int)nearest;
            return cell * size == origin;
        }

        private static TerrainChunkMesh Build(ulong lease, khaoz_producers_terrain_chunk_desc desc, TerrainChunkRegion region,
            int lod, Func<TerrainSplatContext, TerrainSplatWeights>? splatRule, bool splatMesh)
        {
            int res = (int)desc.resolution, cols = res + 1, surface = cols * cols;
            var verts = new ModelVertex[surface + cols * 4];
            var splat = new TerrainSplatWeights[verts.Length];
            var indices = new uint[res * res * 6 + res * 4 * 6];
            ModelVertex[]? packed = splatMesh ? new ModelVertex[verts.Length] : null;
            byte[]? biomes = splatRule is null ? null : new byte[surface];

            khaoz_producers_terrain_chunk_result result;
            fixed (ModelVertex* vertexPointer = verts)
            fixed (ModelVertex* packedPointer = packed)
            fixed (TerrainSplatWeights* splatPointer = splat)
            fixed (byte* biomePointer = biomes)
            fixed (uint* indexPointer = indices)
            {
                var buffers = new khaoz_producers_terrain_chunk_buffers
                {
                    vertices = (khaoz_producers_model_vertex*)vertexPointer,
                    packed_vertices = (khaoz_producers_model_vertex*)packedPointer,
                    weights = (khaoz_producers_splat_weights*)splatPointer,
                    biomes = biomePointer,
                    indices = indexPointer,
                    vertex_capacity = (uint)verts.Length,
                    biome_capacity = (uint)(biomes?.Length ?? 0),
                    index_capacity = (uint)indices.Length,
                    vertex_stride = (uint)sizeof(ModelVertex),
                    weight_stride = (uint)sizeof(TerrainSplatWeights),
                };
                TerrainNativeView.Check(khaoz_producers_terrain_chunk(lease, &desc, &buffers, &result));
            }

            if (splatRule is not null)
                ApplyRule(splatRule, region, cols, biomes!, verts, packed, splat);

            var bounds = new TerrainChunkBounds(
                new Vector3(result.bounds_min[0], result.bounds_min[1], result.bounds_min[2]),
                new Vector3(result.bounds_max[0], result.bounds_max[1], result.bounds_max[2]));
            return new TerrainChunkMesh(new GltfMesh(verts, indices), splat, bounds, lod, region, surface)
            {
                SplatMesh = packed is null ? null : new GltfMesh(packed, indices),
            };
        }

        // The host's rule stays managed: once per surface vertex in row order, then onto the skirt copies.
        private static void ApplyRule(Func<TerrainSplatContext, TerrainSplatWeights> rule, TerrainChunkRegion region, int cols,
            byte[] biomes, ModelVertex[] verts, ModelVertex[]? packed, TerrainSplatWeights[] splat)
        {
            for (int i = 0; i < biomes.Length; i++)
            {
                ModelVertex v = verts[i];
                TerrainSplatWeights w = rule(new TerrainSplatContext(v.Position.Y, 1f - v.Normal.Y, (BiomeId)biomes[i],
                    region.OriginX + v.Position.X, region.OriginZ + v.Position.Z, splat[i]));
                splat[i] = w;
                verts[i].Color = TerrainRamp.Of(w);
                if (packed is not null) packed[i].Color = TerrainSplatPacking.Pack(w);
            }

            // The skirts hold the -Z, +Z, -X and +X edges in that order.
            int skirt = cols * cols, last = cols - 1;
            for (int k = 0; k < cols; k++)
            {
                Repaint(k, skirt + k);
                Repaint(last * cols + k, skirt + cols + k);
                Repaint(k * cols, skirt + 2 * cols + k);
                Repaint(k * cols + last, skirt + 3 * cols + k);
            }

            void Repaint(int top, int copy)
            {
                splat[copy] = splat[top];
                verts[copy].Color = verts[top].Color;
                if (packed is not null) packed[copy].Color = packed[top].Color;
            }
        }

        private static khaoz_producers_terrain_chunk_desc DescribeLook()
        {
            var look = new khaoz_producers_terrain_chunk_desc
            {
                byte_size = (uint)sizeof(khaoz_producers_terrain_chunk_desc),
                abi_version = KHAOZ_NATIVE_ABI_VERSION,
            };
            look.ramp[0] = Rgb(TerrainRamp.Grass);
            look.ramp[1] = Rgb(TerrainRamp.Dirt);
            look.ramp[2] = Rgb(TerrainRamp.Rock);
            look.ramp[3] = Rgb(TerrainRamp.Sand);
            look.ramp[4] = Rgb(TerrainRamp.Snow);
            for (int biome = 0; biome < KHAOZ_PRODUCERS_BIOMES; biome++)
            {
                BiomeSplatBias bias = BiomeSplatBias.For((BiomeId)biome);
                look.biome_bias[biome] = new() { dirt = bias.Dirt, rock = bias.Rock, sand = bias.Sand, snow = bias.Snow };
            }
            return look;

            static khaoz_producers_rgb Rgb(KhaozEngine.Primitives.Color color) => new() { r = color.R, g = color.G, b = color.B };
        }
    }
}
