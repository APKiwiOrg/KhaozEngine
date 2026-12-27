using System;
using System.Linq;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Sets of splat layers that differ in every scalar and texel, and a chunk that blends all five.</summary>
internal static class SplatSamples
{
    const int Texels = 16;
    const float Sharpness = 6f, Specular = .25f;

    internal static Scene3D.SplatMaterialHandle LoadSet(Scene3D scene, TerrainSamplerConfig? sampler = null,
        SplatProjection projection = SplatProjection.Triplanar) =>
        scene.LoadSplatMaterial(Texels, Texels, Layers(), Sharpness, projection, Specular, sampler);

    internal static SplatParamsData Uniforms(SplatProjection projection = SplatProjection.Triplanar) =>
        SplatMaterialConfig.BuildParams(Layers(), Sharpness, projection, Specular);

    /// <summary>A layer in each corner, with the fifth one coming in towards the east.</summary>
    internal static GltfMesh Chunk(float rise) => TileGroundSamples.Patch(default, overlay: 1, rise);

    static SplatLayerImage[] Layers() =>
    [
        Layer(new Color(1f, .9f, .8f), .5f, .9f, (x, y) => [60, (byte)(130 + x * 5), 50, 255], (x, y) => [(byte)(x % 4 < 2 ? 70 : 186), 128, 225, 255]),
        Layer(new Color(.8f, 1f, .9f), .8f, .3f, (x, y) => (x / 4 + y / 4) % 2 == 0 ? [150, 100, 60, 255] : [110, 70, 40, 255], (_, _) => [128, 128, 255, 255]),
        Layer(Color.White, .35f, .6f, (x, y) => [(byte)(90 + y * 9), 100, 120, 255], (x, y) => [128, (byte)(y % 6 < 3 ? 60 : 196), 220, 255]),
        Layer(new Color(1f, 1f, .7f), 1.1f, .75f, (x, y) => x % 4 == 0 ? [230, 210, 150, 255] : [200, 180, 120, 255], (x, y) => [(byte)(100 + 4 * x), (byte)(160 - 4 * y), 235, 255]),
        Layer(new Color(.9f, .95f, 1f), .6f, .15f, (x, y) => [225, (byte)(215 + 2 * (x + y) % 40), 245, 255], (x, y) => [(byte)((x + y) % 8 < 4 ? 90 : 166), 110, 230, 255]),
    ];

    static SplatLayerImage Layer(Color tint, float tiles, float roughness, Func<int, int, byte[]> albedo, Func<int, int, byte[]> normal) => new()
    {
        AlbedoRgba = Image(albedo), NormalRgba = Image(normal), Tint = tint, TilesPerMetre = tiles, Roughness = roughness,
    };

    static byte[] Image(Func<int, int, byte[]> texel) => [.. Enumerable.Range(0, Texels * Texels).SelectMany(i => texel(i % Texels, i / Texels))];
}
