using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Sets of ground layers, and patches that name their slots so that every ground program is needed.</summary>
internal static class TileGroundSamples
{
    internal const int Texels = 16;
    const int Cells = 6;
    const float Side = 2.4f;

    internal static Scene3D.TileGroundMaterialHandle LoadPlainSet(Scene3D scene, Color tint, float specular) =>
        scene.LoadTileGroundMaterial(Texels, Texels, PlainLayers(tint), specular);

    internal static Scene3D.TileGroundMaterialHandle LoadReliefSet(Scene3D scene) => scene.LoadTileGroundMaterial(Texels, Texels,
        ReliefLayers(), Texels / 2, Texels, .2f, new TerrainSamplerConfig(GpuSamplerFilter.MinLinearMagLinearMipLinear, 1, 0));

    /// <summary>Ground of the relief set that names no layer with relief, and so draws with the plain program.</summary>
    internal static GltfMesh PlainPatch() => Patch(new(0, 1, 1, 0), overlay: 0, rise: .15f);
    internal static GltfMesh ReliefPatch() => Patch(new(0, 2, 3, 6), overlay: 4, rise: 1.3f);
    internal static GltfMesh HexPatch() => Patch(new(4, 5, 2, 0), overlay: 3, rise: .4f);

    internal static TileGroundLayerImage[] PlainLayers(Color tint) =>
    [
        new() { AlbedoRgba = Image((x, y) => [60, (byte)(130 + x * 5), 50, 255]), Tint = tint },
        new() { AlbedoRgba = Image((x, y) => (x / 4 + y / 4) % 2 == 0 ? [150, 100, 60, 255] : [110, 70, 40, 255]), TilesPerMetre = 1f, Tint = tint },
        new() { AlbedoRgba = Image((x, y) => [(byte)(100 + y * 8), (byte)(100 + y * 8), 120, 255]), Tint = tint },
        new()
        {
            AlbedoRgba = Image((x, y) => x % 4 == 0 ? [230, 210, 150, 255] : [200, 180, 120, 255]), Tint = tint,
            Steep = new TileGroundSteepLayer { CompanionSlot = 2, FromDegrees = 20f, ToDegrees = 50f },
        },
    ];

    /// <summary>Two layers without relief, height and surface maps, a breakup, both kinds of hex tiling, and a steep companion.</summary>
    internal static TileGroundLayerImage[] ReliefLayers() =>
    [
        new() { AlbedoRgba = Image((x, y) => [70, (byte)(150 - y * 4), 60, 255]) },
        new() { AlbedoRgba = Image((x, y) => (x + y) % 8 < 4 ? [170, 150, 110, 255] : [130, 110, 80, 255]), TilesPerMetre = 1.5f },
        new()
        {
            AlbedoRgba = Image((x, y) => [(byte)(90 + x * 6), 90, 95, (byte)(y * 16)]), HeightMapped = true,
            SurfaceRgba = Surface((x, y) => [(byte)(x % 4 < 2 ? 60 : 196), 128, 220, (byte)(40 + y * 12)]), NormalMapped = true, RoughnessMapped = true,
        },
        new() { AlbedoRgba = Image((x, y) => y % 8 < 2 ? [190, 180, 170, 255] : [120, 110, 105, 255]), FeatherBreakup = .8f },
        new() { AlbedoRgba = Image((x, y) => [(byte)(x * 16), (byte)(y * 16), 40, 255]), AntiTiling = TileGroundAntiTiling.Rotate },
        new()
        {
            AlbedoRgba = Image((x, y) => [40, (byte)(x * 16), (byte)(y * 16), 255]), AntiTiling = TileGroundAntiTiling.Offset,
            SurfaceRgba = Surface((x, y) => [128, (byte)(y % 6 < 3 ? 70 : 186), 225, 128]), NormalMapped = true,
        },
        new()
        {
            AlbedoRgba = Image((x, y) => [90, 160, 70, 255]),
            Steep = new TileGroundSteepLayer { CompanionSlot = 2, FromDegrees = 25f, ToDegrees = 55f },
        },
    ];

    static byte[] Image(Func<int, int, byte[]> texel) => Image(Texels, texel);
    static byte[] Surface(Func<int, int, byte[]> texel) => Image(Texels / 2, texel);
    static byte[] Image(int width, Func<int, int, byte[]> texel) =>
        [.. Enumerable.Range(0, width * Texels).SelectMany(i => texel(i % width, i / width))];

    // A slope across the middle rows, steep where the rise is, with one slot in each corner and an overlay over the east.
    internal static GltfMesh Patch(Vector4 slots, int overlay, float rise)
    {
        const int row = Cells + 1;
        var vertices = new ModelVertex[row * row];
        for (int i = 0; i < vertices.Length; i++)
        {
            float u = (float)(i % row) / Cells, v = (float)(i / row) / Cells, t = Math.Clamp((v - .3f) * 2.5f, 0f, 1f);
            float over = overlay == 0 ? 0f : Math.Clamp((u - .5f) * 2f, 0f, 1f);
            var normal = Vector3.Normalize(new Vector3(0f, 1f, rise * 6f * t * (1f - t) * 2.5f / Side));
            vertices[i] = new ModelVertex(new Vector3((u - .5f) * Side, rise * t * t * (3f - 2f * t), (.5f - v) * Side), normal,
                new Vector4((1f - u) * (1f - v), u * (1f - v), u * v, (1f - u) * v) * (1f - over), new Vector2(slots.X, slots.Y),
                new Vector4(slots.Z, slots.W, .9f + .05f * (i % 5), overlay));
        }
        return new GltfMesh(vertices, Triangles(row));
    }

    internal static GltfMesh Sheet()
    {
        var patch = Patch(default, 0, 0f);
        return new GltfMesh([.. patch.Vertices.Select(vertex => new ModelVertex(vertex.Position, vertex.Normal, Vector4.One))], patch.Indices32);
    }

    static uint[] Triangles(int row) =>
    [
        .. from cell in Enumerable.Range(0, Cells * Cells)
           let corner = (uint)(cell / Cells * row + cell % Cells)
           from index in new[] { corner, corner + 1, corner + (uint)row + 1, corner, corner + (uint)row + 1, corner + (uint)row }
           select index,
    ];
}
