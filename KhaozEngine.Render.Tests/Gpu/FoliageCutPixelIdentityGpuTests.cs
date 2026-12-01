using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Render3D.Internal;
using Xunit;

namespace KhaozEngine.Tests.Gpu;

public sealed class FoliageCutPixelIdentityGpuTests
{
    const int Width = 128, Height = 96;

    // The rigid model layout: 18 bindings, then the material tail (#1776) the no-map foliage material strips. The
    // generic baseline binds the default set's tail, so its sampled normal, roughness and emissive stay the defaults.
    const int RigidLayoutLength = 23, MaterialTailStart = 18;

    public static IEnumerable<object[]> Cases()
    {
        for (int kind = 0; kind < 4; kind++) yield return [kind, null!];
        // Private consumer exports can join the same exact oracle without becoming public engine assets.
        string? root = Environment.GetEnvironmentVariable("KE_FOLIAGE_IDENTITY_MODELS");
        if (root is not null)
            foreach (string file in Directory.GetFiles(root, "*.glb").Order(StringComparer.Ordinal))
                yield return [0, file];
    }

    [GpuTheory]
    [MemberData(nameof(Cases))]
    public void OpaqueMaterialCutPreservesAttachmentsAndHistory(int materialKind, string? model)
    {
        using var context = GpuDeviceContext.CreateHeadless();
        bool restored = false;
        var baselineRoutes = new HashSet<(string Id, string Variant)>();
        var liveRoutes = new HashSet<(string Id, string Variant)>();
        GpuResourceLayoutDescription? genericLayout = null;
        IGpuBindableResource[]? defaults = null;
        var foliageLayouts = new HashSet<IGpuResourceLayout>(ReferenceEqualityComparer.Instance);
        using var baseline = new ShaderOverrideGpuDevice(context.GpuDevice, static source => source, layout =>
        {
            if (layout.Elements.Length == RigidLayoutLength && layout.Elements[0].Name == "U") genericLayout = layout;
            return IsFoliageLayout(layout) ? genericLayout!.Value : layout;
        }, set =>
        {
            if (set.Resources.Length == RigidLayoutLength) defaults = set.Resources;
            // By layout, not by count: the skinned fragment set has as many resources as a no-map foliage set.
            return foliageLayouts.Contains(set.Layout) && defaults is not null
                ? new GpuResourceSetDescription(set.Layout,
                    [.. set.Resources[..3], .. defaults[3..7], .. set.Resources[3..10], defaults[14], .. set.Resources[10..],
                        .. defaults[MaterialTailStart..]])
                : set;
        }, layoutCreated: (requested, created) =>
        {
            if (IsFoliageLayout(requested)) foliageLayouts.Add(created);
        }, programRewrite: program =>
        {
            RecordColourRoute(baselineRoutes, program);
            if (program.Id is not ("foliage.opaque" or "foliage.opaque-motion")) return program;
            restored = true;
            return Render3DShaderBundle.Get(program.Id == "foliage.opaque" ? "foliage.lit" : "foliage.lit-motion",
                program.Variant);
        });
        using var live = new ShaderOverrideGpuDevice(context.GpuDevice, static source => source, programRewrite: program =>
        {
            RecordColourRoute(liveRoutes, program);
            return program;
        });
        byte[][] expected = Render(baseline, materialKind: materialKind, model: model);
        byte[][] actual = Render(live, materialKind: materialKind, model: model);
        byte[][] control = Render(context.GpuDevice, changeColor: true, materialKind: materialKind, model: model);
        Assert.Equal(materialKind == 0, restored);
        Assert.NotEmpty(liveRoutes);
        Assert.Equal(baselineRoutes.Order(), liveRoutes.Order());
        Assert.All(liveRoutes, route => Assert.Contains(route.Id,
            new[] { "foliage.lit", "foliage.lit-motion", "foliage.opaque", "foliage.opaque-motion" }));
        Assert.Equal(materialKind == 0, liveRoutes.Any(route => route.Id is "foliage.opaque" or "foliage.opaque-motion"));
        Assert.Equal(4 * 11, expected.Length);
        GBufferByteIdentity.AssertAll(expected, actual, imagesPerFrame: 11);
        Assert.False(actual[11].SequenceEqual(control[11]), "Foliage must contribute HDR pixels.");
    }

    static bool IsFoliageLayout(GpuResourceLayoutDescription layout) =>
        layout.Elements.Length == 13 && layout.Elements[3].Name == "ShadowMap";

    static void RecordColourRoute(HashSet<(string Id, string Variant)> routes, GpuShaderProgram program)
    {
        if (program.Id.StartsWith("foliage.", StringComparison.Ordinal)
            && !BundledFragmentDerivativeTests.FoliageCasterIds.Contains(program.Id))
            routes.Add((program.Id, program.Variant));
    }

    internal static byte[][] Render(IGpuDevice device, bool changeColor = false, int materialKind = 0, string? model = null,
        bool requireCoverage = true)
    {
        using var display = device.Factory.CreateTexture(GpuTextureDescription.Texture2D(Width, Height,
            GpuPixelFormat.R8G8B8A8UNorm, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        using var target = device.Factory.CreateFramebuffer(null, display);
        using var scene = new Scene3D(device, target.Outputs,
            new ShadowSettings { ShadowMapResolution = 256, ShadowCascadeCount = 2 }, requestLitVisibility: true);
        scene.ForceTemporalForTests = true;
        scene.TemporalResolveEntryForTests = TemporalResolveEntry.Split;
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Temporal.HistoryDetail = TemporalHistoryDetail.Display;
        scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        scene.Post.Hdr.Enabled = true;
        scene.Post.Starfield = false;
        scene.Post.Sky.Enabled = false;
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.Outline = false;
        scene.Post.CelBands = 0;
        scene.Post.AmbientColor = new Color(.3f, .3f, .3f, 1f);
        scene.Post.FillLightColor = Color.Black;
        scene.Post.LightDirection = Vector3.Normalize(new Vector3(.3f, -1f, .4f));
        scene.Post.LightColor = Color.White;
        scene.Post.Quality.Shadows.PointShadows.FaceResolution = 64;
        scene.Post.Quality.Shadows.PointShadows.MaxShadowedLights = 1;
        scene.Post.Quality.Shadows.PointShadows.MaxDynamicLightsPerFrame = 1;
        scene.Camera.Azimuth = .3f;
        scene.Camera.Elevation = .95f;
        scene.Camera.AspectRatio = (float)Width / Height;
        scene.Camera.OrthoSize = 6f;
        GltfMesh[] meshes = model is null ? [FoliageShadowGpuScene.ShrubMesh()]
            : GltfLoader.LoadPartsWithMaterials(model).Select(part => part.Mesh).ToArray();
        Assert.NotEmpty(meshes);
        var instances = new List<FoliageInstance>();
        foreach (GltfMesh mesh in meshes)
        {
            foreach (ref ModelVertex vertex in mesh.Vertices.AsSpan())
            {
                if (model is null) vertex.Tangent = materialKind == 3 ? new Vector4(1, 0, 0, 1) : Vector4.Zero;
                else Assert.Equal(Vector4.Zero, vertex.Tangent);
                vertex.Color *= changeColor ? .5f : 1f;
            }
            Scene3D.TextureHandle albedo = materialKind is 1 or 2
                ? scene.LoadTexture([90, 150, 30, 255], 1, 1) : default;
            MeshHandle shrub = scene.LoadMesh(mesh, new Scene3D.SurfaceMaps(albedo,
                alphaCutoff: materialKind == 2 ? .5f : 0f));
            instances.Add(new(shrub, Matrix4x4.CreateTranslation(-1f, 0f, 0f), .1f,
                new FoliageMotionProfile(.3f, .15f, .4f, .035f), CastsShadows: true));
            instances.Add(new(shrub, Matrix4x4.CreateTranslation(1f, 0f, 0f), .8f));
        }
        using FoliageBatch batch = scene.CreateFoliageBatch(instances.ToArray());
        using var commands = device.Factory.CreateCommandList();
        var frames = new List<byte[]>();
        for (int frame = 0; frame < 4; frame++)
        {
            scene.Begin();
            scene.EffectTimeSeconds = frame * .17f;
            if (frame == 3) scene.CameraCut();
            scene.Post.LightColor = frame == 0 ? Color.Black : Color.White;
            scene.Post.AmbientColor = frame == 0 ? Color.Black : new Color(.3f, .3f, .3f);
            if (frame > 0) scene.AddLight(new Vector3(0, 2, 1), new Color(.4f, .3f, .2f), 6, 1, LightShadow.Dynamic);
            scene.Camera.Target = new Vector3(frame * .03f, .5f, 0f);
            scene.RenderOrigin = frame >= 2 ? new Vector3(1024, 0, 1024) : Vector3.Zero;
            scene.Post.Quality.Shadows.Mode = frame % 2 == 0 ? ShadowMode.Off : ShadowMode.ShadowMap;
            scene.Post.Atmosphere.Enabled = frame >= 2;
            var settings = new FoliageRenderSettings
            {
                DrawRadius = 10,
                DistantDensity = 1,
                WindStrength = .2f,
                WindFadeBladePixels = 3,
            };
            scene.DrawFoliage(batch, Vector3.Zero, settings,
                [new FoliageInteractor(new Vector3(-.8f + .1f * frame, 0, 0), 1.5f, .8f, Agitation: 1f)]);
            scene.PrepareFrame(Width, Height);
            using (GpuRecording.Open(device, commands, nameof(FoliageCutPixelIdentityGpuTests)))
                scene.RenderInternal(commands, Width, Height, target);
            device.Submit(commands);
            device.WaitForIdle();
            TemporalHistory history = scene.TemporalHistory;
            frames.AddRange(new[]
            {
                scene.TemporalPostTargetsForTests!.OpaqueColor, scene.ResolvedNormalTarget, scene.ResolvedDepthTarget,
                scene.MotionTargetForTests!, scene.ResolvedVisibilityTarget!, display,
                history.Color(history.WriteIndex), history.Confidence(history.WriteIndex),
                history.PreviousDepth(history.WriteIndex),
            }.Select(texture => PointShadowZeroNdlGpuTests.Read(device, texture)));
            float[] shadow = scene.DebugReadShadowMap(out _, out _);
            frames.Add(System.Runtime.InteropServices.MemoryMarshal.AsBytes(shadow.AsSpan()).ToArray());
            float[] pointShadow = scene.DebugReadPointShadowAtlas(out _, out _);
            frames.Add(System.Runtime.InteropServices.MemoryMarshal.AsBytes(pointShadow.AsSpan()).ToArray());
        }
        if (requireCoverage)
            Assert.Contains(Enumerable.Range(0, Width * Height), pixel => BitConverter.ToSingle(frames[2], pixel * 4) < 1f);
        return frames.ToArray();
    }
}
