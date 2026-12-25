using System;
using System.Linq;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.Render3D;

namespace KhaozEngine.Tests.Gpu;

/// <summary>A meadow and a thicket that cast, with the lights and the company a row adds to them.</summary>
internal sealed class FoliageShadowStage
{
    /// <summary>The frame in which the far origin moves while the plants stand.</summary>
    internal const int OriginMoves = 3;
    internal const int CastingPlants = FoliageStage.CastingPlants + 4 * HedgePlants;
    const int HedgePlants = 5;

    readonly Scene3D _scene;
    readonly string _row;
    readonly Vector3 _at;
    readonly FoliageStage _plants;
    readonly FoliageBatch _hedges;
    readonly SkinnedGltfMesh _tube = SkinnedMeshBuilder.BuildTube(.3f, 1.7f, 8, 8, 4, Axis.Y);
    readonly SkinnedMeshHandle? _skin;
    readonly Scene3D.PropHandle _prop;

    internal FoliageShadowStage(Scene3D scene, string row, InteriorHeightField? cut)
    {
        (_scene, _row, _at) = (scene, row, FoliageStage.Centre(row));
        _plants = new FoliageStage(scene, row, casts: true);
        scene.InteriorCut = cut;
        // Only the wider cascades reach the hedge ahead, and none the one far behind the camera. The camera never sees the
        // third beside it, nor the last, which hangs towards the sun before the near plane of the first cascade.
        Vector3[] hedges = [new(-2f, 0f, 52f), new(-2f, 0f, -160f), new(-11.5f, 0f, -6f), new(17.4f, 35.2f, -5.7f)];
        var bush = scene.LoadMesh(MeshPrimitives.Cone(.5f, 1.4f, 7));
        _hedges = scene.CreateFoliageBatch([.. Enumerable.Range(0, hedges.Length * HedgePlants).Select(plant => new FoliageInstance(bush,
            Matrix4x4.CreateTranslation(_at + hedges[plant / HedgePlants] + new Vector3(1.1f * (plant % HedgePlants), 0f, 0f)),
            .05f * plant, new(.3f, .15f, .4f, .035f), true))]);
        if (!row.StartsWith("company", StringComparison.Ordinal)) return;
        scene.UseGpuSkinning = row == "company";
        _skin = scene.LoadSkinnedMesh(_tube);
        _prop = scene.LoadProp(PropStage.Parts());
    }

    internal static bool HasNearLamps(string row) => row is "lamps" or "combined";

    internal void Draw(int frame)
    {
        // An origin counts from the next Begin on.
        if (_row == "origin" && frame == OriginMoves - 1) _scene.RenderOrigin = _at + new Vector3(256f, 0f, -256f);
        _plants.Draw(frame);
        _scene.DrawFoliage(_hedges, _at, new FoliageRenderSettings { DrawRadius = 400f, DistantDensity = 1f, WindStrength = .4f });
        if (HasNearLamps(_row))
        {
            _scene.AddLight(_at + new Vector3(-1.2f, .5f, -1.9f), new Color(.6f, 1f, .6f), 5f, 1.1f, LightShadow.Static(2, .8f));
            _scene.AddLight(_at + new Vector3(.9f, .7f, -.9f), new Color(1f, .6f, .8f), 5f, 1f, LightShadow.Static(3)
                .WithExclusionBox(_at + new Vector3(.2f, -.5f, -1.7f), _at + new Vector3(1.6f, 1.2f, -.1f)));
        }
        if (_skin is not { } skin) return;
        _scene.DrawSkinned(new SkinnedInstanceDraw(skin, Matrix4x4.CreateTranslation(-1.5f, 0f, -2.4f)) { Tint = new Color(.8f, .6f, .3f) },
            MotionTestScene.Bent(_tube, .2f + .07f * frame));
        _scene.Draw(_prop, Matrix4x4.CreateTranslation(.9f, 0f, -2.6f), new Color(.9f, .85f, .8f));
    }
}
