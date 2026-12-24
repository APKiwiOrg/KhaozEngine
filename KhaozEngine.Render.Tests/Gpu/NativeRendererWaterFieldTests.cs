using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererWaterFieldTests(ITestOutputHelper output)
{
    const int Width = 176, Height = 120;

    internal enum Bed { None, Lattice, Facets }

    // The bed of the displaced sea and of the still pond. A third plane never has one.
    readonly record struct Waters(Bed Sea, Bed Pond, bool Lit = false, bool Shore = false,
        WaterGridMode Grid = WaterGridMode.Clipmap);

    static readonly Waters[] Frames =
    [
        new(Bed.Lattice, Bed.Facets),
        new(Bed.Lattice, Bed.Facets, Lit: true),
        new(Bed.Lattice, Bed.Lattice, Shore: true),
        new(Bed.Facets, Bed.Lattice, Lit: true, Shore: true),
        new(Bed.None, Bed.None, Shore: true),
        new(Bed.None, Bed.None, Lit: true, Shore: true),
        new(Bed.Facets, Bed.Facets, Lit: true, Grid: WaterGridMode.CameraFocused),
        new(Bed.Lattice, Bed.None, Grid: WaterGridMode.CameraFocused),
        new(Bed.Facets, Bed.None),
    ];

    [NativeRendererCandidateTheory]
    [InlineData("hdr_bloom")]
    [InlineData("ldr")]
    [InlineData("hdr_msaa")]
    [InlineData("temporal")]
    [InlineData("orthographic")]
    [InlineData("far_origin")]
    [InlineData("combined")]
    public void BoundFieldsMatchManagedOnEveryRoute(string route)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        var at = NativeRendererWaterColumnTests.Centre(route);
        var shore = Shore(24, at, 0f);
        List<WaterOpticsHandle[]> beds = [];
        int recorded = 0;
        PairedRendererParity.Run(device, "water_field_" + route, Width, Height, scene =>
        {
            WaterOpticsHandle[] fields = [default, scene.LoadWaterOpticsField(Lattice()), scene.LoadWaterOpticsTriangles(Facets())];
            beds.Add(fields);
            var draw = Arrange(scene, route);
            return frame =>
            {
                scene.Post.Water.Bathymetry = Frames[frame].Shore ? shore : null;
                draw(frame, Frames[frame], fields);
            };
        }, output, compareGolden: false, frames: Frames.Length, compareEveryFrame: true, compareUploads: (managed, native, trace) =>
        {
            int frame = recorded++;
            NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
            CompareEnvironmentUploads(managed, native, trace);
            if (route == "temporal") PairedResolveState.Compare(managed, native, trace);
            if (Frames[frame].Shore) CompareShore(device, managed, native);
            if (frame != 0) return;
            for (int bed = 1; bed < beds[0].Length; bed++)
                CompareBed(device, managed, beds[0][bed], native, beds[1][bed]);
        });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("dropped")]
    [InlineData("refused")]
    public void FieldsFollowLoadsEditsAndSwitchesPastAViewThatNeverDraws(string unrecorded)
    {
        using var gpu = OpenCandidate();
        var device = gpu.GpuDevice;
        const int Loaded = 0, Reloaded = 1, Edited = 2, Replaced = 3, Resized = 4, Off = 5, On = 6, Faceted = 7;
        WaterBathymetry first = Shore(24, default, 0f), second = Shore(24, default, .7f), third = Shore(40, default, 1.4f),
            never = Shore(24, default, 2.1f);
        bool edited = false;
        List<Func<WaterOpticsHandle>> beds = [];
        int recorded = 0;
        PairedRendererParity.Run(device, "water_field_path_" + unrecorded, Width, Height, scene =>
        {
            var water = scene.Post.Water;
            var draw = Arrange(scene, "hdr_bloom");
            WaterOpticsHandle bed = default;
            beds.Add(() => bed);
            return step =>
            {
                if (step > 0)
                {
                    var renderer = scene.LastFrameRenderer;
                    var unread = scene.LoadWaterOpticsTriangles(Facets());
                    scene.Begin();
                    water.Bathymetry = never;
                    water.UnderwaterSunlight = unrecorded == "refused";
                    draw(step, new(Bed.Facets, Bed.Lattice, Shore: true), [default, bed, unread]);
                    scene.PrepareFrame(Width, Height);
                    if (unrecorded == "refused" && renderer == RendererKind.Native)
                        NativeRendererMotionTests.Refuse(device, scene, Width, Height, NativeRendererFeature.Water);
                    water.UnderwaterSunlight = false;
                    scene.UnloadWaterOpticsField(unread);
                    scene.Begin();
                }
                if (step is Loaded or Reloaded or Faceted)
                {
                    // The last recorded frame still reads the field that leaves here.
                    var last = bed;
                    scene.UnloadWaterOpticsField(last);
                    bed = step == Faceted ? scene.LoadWaterOpticsTriangles(Facets()) : scene.LoadWaterOpticsField(Lattice(7 + 4 * step));
                    if (step == Reloaded) Assert.Equal((last.Index, last.Generation + 1), (bed.Index, bed.Generation));
                }
                if (step == Edited && !edited)
                {
                    // Both scenes read this one object.
                    edited = true;
                    first.FillFromGround((x, z) => .3f * MathF.Cos(x + z) - 1f, 0f);
                }
                water.Bathymetry = step switch { Replaced => second, Resized or On or Faceted => third, Off => null, _ => first };
                var kind = step == Faceted ? Bed.Facets : Bed.Lattice;
                draw(step, new(kind, kind, Shore: true), [default, bed, bed]);
            };
        }, output, compareGolden: false, frames: Faceted + 1, compareEveryFrame: true, repeatRender: step => step > 0,
            compareUploads: (managed, native, trace) =>
            {
                NativeRendererWaterTests.CompareWaterUploads(managed, native, trace);
                CompareBed(device, managed, beds[0](), native, beds[1]());
                if (recorded++ != Off) CompareShore(device, managed, native);
            });
        CheckValidation(device);
    }

    [NativeRendererCandidateTheory]
    [InlineData("affine control")]
    [InlineData("aged scene")]
    [InlineData("mixed kinds")]
    public void TheTriangleFieldFixtureHoldsOnNativePixels(string fact)
    {
        Action run = () =>
        {
            using var scene = new WaterOpticsTriangleFullRenderScene();
            var fixture = new WaterOpticsTriangleFullRenderGpuTests(scene, output);
            if (fact == "affine control") fixture.FullSceneMode2MatchesAffineControlAndLiteralWetDryCoverage();
            else if (fact == "aged scene") fixture.AgedMode2FullSceneMatchesFreshScene();
            else fixture.AlternatingKindsOnFocusedAndClipmapMatchIndependentControlInBothQueueOrders();
        };
        var managed = SkinnedFixturePreview.Trace(RendererKind.Managed, run);
        var native = SkinnedFixturePreview.Trace(RendererKind.Native, run);
        Assert.NotEmpty(native);
        Assert.Equal(managed.Select(shot => shot.Stats), native.Select(shot => shot.Stats));
        for (int i = 0; i < native.Count; i++)
            PairedPixelComparison.AssertWithinBar(managed[i].Digest, native[i].Digest, managed[i].Pixels, native[i].Pixels,
                native[i].Width, native[i].Height, $"water_field_{fact.Replace(' ', '_')}_{i}", native[i].Backend, GoldenCompare.EvidenceDir(), output);
    }

    static void CompareBed(IGpuDevice device, Scene3D managed, WaterOpticsHandle expected, Scene3D native, WaterOpticsHandle actual)
    {
        byte[] uploaded = OutlineShaderParityReadback.Read(device, managed.ManagedWaterOptics(expected), sizeof(float));
        var texels = new byte[uploaded.Length];
        native.ReadNativeWaterOptics(actual, texels);
        Assert.Equal(uploaded, texels);
    }

    static void CompareShore(IGpuDevice device, Scene3D managed, Scene3D native)
    {
        byte[] uploaded = OutlineShaderParityReadback.Read(device, managed.ManagedBathymetry, 4 * sizeof(ushort));
        var texels = new byte[uploaded.Length];
        Assert.True(native.ReadNativeBathymetry(texels));
        Assert.Equal(uploaded, texels);
    }

    static Action<int, Waters, WaterOpticsHandle[]> Arrange(Scene3D scene, string route)
    {
        var at = NativeRendererWaterColumnTests.Centre(route);
        var ground = NativeRendererWaterColumnTests.Ground(scene, route);
        scene.Post.LightDirection = new Vector3(-.4f, -.7f, .6f);
        var water = scene.Post.Water;
        water.ShoalingStrength = .8f;
        water.SurfStrength = .7f;
        var pond = new WaterLook { SwellAmplitude = 0f, Clarity = .9f, WaterColor = new Color(.3f, .26f, .14f), FoamStrength = 1.4f };
        var plain = new WaterLook { WaterColumnLight = false, SwellAmplitude = 0f, DeepColor = new Color(.05f, .3f, .12f, 1f), Opacity = .85f };
        return (frame, waters, beds) =>
        {
            water.GridMode = waters.Grid;
            water.WaterColumnLight = waters.Lit;
            ground(frame);
            Water(0f, 0f, 3f, 6f, null, waters.Sea);
            Water(-2f, .3f, 4.6f, 1.3f, pond, waters.Pond);
            Water(2.9f, .2f, 1.2f, 1.2f, plain, Bed.None);
            if (waters.Shore) Water(0f, 0f, -40f, 2f, pond, waters.Sea);

            // An empty body reaches no lit receiver, and native still refuses a volume record that does.
            void Water(float x, float y, float z, float halfExtent, WaterLook? look, Bed bed)
            {
                var centre = at + new Vector3(x, y, z);
                scene.DrawWater(new WaterPlane(centre.X, centre.Y, centre.Z, halfExtent, halfExtent * .8f, look: look,
                    optics: bed == Bed.None ? default : Bind(beds[(int)bed], bed, centre), floorY: centre.Y));
            }
        };
    }

    static readonly Vector2 LatticeSize = new(13.5f, 10.5f), FacetSize = new(14f, 12f);

    internal static WaterOpticsBinding Bind(WaterOpticsHandle field, Bed bed, Vector3 centre)
    {
        var size = bed == Bed.Lattice ? LatticeSize : FacetSize;
        return new(field, centre + new Vector3(-.5f * size.X, .1f, -.5f * size.Y), size);
    }

    static float Depth(float x, float z) => .7f + .9f * MathF.Sin(1.1f * x) * MathF.Cos(.8f * z) + .1f * x;

    internal static WaterOpticsField Lattice(int columns = 9, int rows = 8)
    {
        var depths = new float[columns * rows];
        for (int i = 0; i < depths.Length; i++) depths[i] = Depth(i % columns, i / columns);
        return new(columns, rows, depths);
    }

    internal static WaterOpticsTriangleField Facets(int bins = 4)
    {
        const int Side = 4;
        var cell = FacetSize / Side;
        List<WaterOpticsTriangle> facets = [];
        for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                facets.Add(new(At(x, z), At(x + 1, z), At(x + 1, z + 1)));
                facets.Add(new(At(x, z), At(x + 1, z + 1), At(x, z + 1)));
            }
        return new(FacetSize, bins, bins, facets.ToArray(), [new(new Vector2(.5f), FacetSize - new Vector2(.5f))]);

        Vector3 At(int x, int z) => new(x * cell.X, Depth(z, x), z * cell.Y);
    }

    internal static WaterBathymetry Shore(int resolution, Vector3 at, float phase)
    {
        var shore = new WaterBathymetry(resolution, at.X, at.Z + 3f, 8f, 6f);
        shore.FillFromGround((x, z) => .5f * MathF.Sin(x - at.X + phase) - .2f * (z - at.Z), 0f);
        return shore;
    }
}
