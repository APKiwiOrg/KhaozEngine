using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Vulkan.Internal.Cpp;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using static KhaozEngine.Tests.Gpu.ManyPointLightsScene.LightQueue;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativePointLightTests(ITestOutputHelper output)
{
    [NativeRendererCandidateTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void SmallQueuesMatchManagedLightingAndClearOnBegin(bool hdr)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var shots = new List<byte[]>();
        Compare(gpu.GpuDevice, $"small_points_hdr_{hdr}", PointLightGpuTests.W, PointLightGpuTests.H, scene =>
        {
            PointLightGpuTests.DarkenGlobals(scene);
            scene.Post.Hdr.Enabled = hdr;
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            scene.Camera.Frame(Vector3.Zero, new Vector3(2));
            MeshHandle box = scene.LoadMesh(MeshPrimitives.Box(1.4f));
            return frame =>
            {
                scene.Draw(box, Matrix4x4.Identity);
                scene.Post.Quality.Shadows.PointShadows.Enabled = frame % 2 == 0;
                Vector3 position = new(2, 2, 2);
                switch (frame)
                {
                    case 1:
                        scene.AddLight(position, Color.White, 8f, 4f);
                        break;
                    case 2:
                        scene.AddLight(position, new Color(1f, 0, 0, 1f), 8f, 4f);
                        break;
                    case 3:
                        for (int i = 0; i < Scene3D.MaxPointLights + 12; i++)
                            scene.AddLight(position, Color.White, 8f, 1f);
                        break;
                }
            };
        }, frames: 5, shots.Add);

        Assert.True(PointLightGpuTests.CentreBrightness(shots[1]) > PointLightGpuTests.CentreBrightness(shots[0]) * 3);
        var (red, green, blue) = PointLightGpuTests.CentreChannels(shots[2]);
        Assert.True(red > green * 3 && red > blue * 3);
        Assert.True(PointLightGpuTests.CentreBrightness(shots[3]) > PointLightGpuTests.CentreBrightness(shots[0]));
        Assert.Equal(shots[0], shots[4]);
    }

    [NativeRendererCandidateTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void RigidClustersMatchAcrossGrowthOrbitOverflowAndFallback(bool hdr)
    {
        var steps = new (ManyPointLightsScene.LightQueue Queue, bool Perspective, float Azimuth, float Distance)[]
        {
            (RelevantOnly, false, -.55f, 8f),
            (RelevantLast, false, -.55f, 8f),
            (RelevantFirst, false, .65f, 8f),
            (RelevantAfter300, false, -.55f, 8f),
            (InViewCrowdRelevantLast, false, -.55f, 8f),
            (ClusterOverflow, false, -.55f, 8f),
            (InvalidGeometryAlongsideRelevant, false, -.55f, 8f),
            (ClusterOverflowWithInvalidGeometry, true, -.55f, 8f),
            (InViewCrowdRelevantLast, true, .65f, 4f),
            (RelevantLast, true, -.55f, 4f),
            (RelevantFirst, true, .65f, 8f),
            (RelevantOnly, false, -.55f, 8f),
            (None, false, -.55f, 8f),
        };
        using var gpu = NativeRendererParityTests.OpenCandidate();
        Scene3D? native = null;
        var shots = new List<(byte[] Pixels, int Brightness, PointLightClusterDiagnostics Clusters)>();
        Compare(gpu.GpuDevice, $"rigid_points_hdr_{hdr}", ManyPointLightsScene.Width, ManyPointLightsScene.Height, scene =>
        {
            native = scene;
            ManyPointLightsScene.Setup(scene);
            scene.Post.Hdr.Enabled = hdr;
            var floor = scene.LoadMesh(MeshPrimitives.Plane(8f, 8f));
            return frame =>
            {
                var (queue, perspective, azimuth, distance) = steps[frame];
                ManyPointLightsScene.ConfigureCamera(scene, azimuth, perspective, distance);
                if (frame == steps.Length - 2)
                    scene.CameraOverride = new InvalidClusterCamera(scene.Camera);
                scene.Draw(floor, Matrix4x4.Identity, Color.White, Material.None);
                ManyPointLightsScene.QueueLights(scene, queue);
            };
        }, steps.Length, pixels =>
        {
            var scene = Assert.IsType<Scene3D>(native);
            shots.Add((pixels, ManyPointLightsScene.ReceiverBrightness(scene, pixels), scene.PointLightClusters));
        });

        Assert.Equal(shots[0].Pixels, shots[3].Pixels);
        Assert.Equal(shots[0].Pixels, shots[4].Pixels);
        Assert.True(shots[3].Clusters.SubmittedLightCount > 256);
        Assert.True(shots[4].Clusters.LightReferenceCount > shots[0].Clusters.LightReferenceCount);
        Assert.True(shots[5].Clusters.OverflowedClusterCount > 0);
        Assert.Equal(1, shots[6].Clusters.SubmittedLightCount);
        Assert.True(shots[7].Clusters.OverflowedClusterCount > 0);
        Assert.Equal(PointLightClusterProjection.Perspective, shots[8].Clusters.Projection);
        Assert.True(shots[^2].Clusters.UsesFullFallback);
        Assert.Equal(shots[0].Pixels, shots[^2].Pixels);
        Assert.Equal(0, shots[^1].Clusters.SubmittedLightCount);
        Assert.True(shots[^1].Brightness < shots[0].Brightness / 3);
    }

    [NativeRendererCandidateTheory]
    [InlineData(1f, 2f)]
    public void APointLightAtAPerspectiveSplitMatchesTheManagedUpload(float near, float far)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        Compare(gpu.GpuDevice, "point_split_boundary", 96, 96, scene =>
        {
            PointLightGpuTests.DarkenGlobals(scene);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            scene.CameraOverride = new SplitBoundaryCamera(near, far);
            var mesh = scene.LoadMesh(MeshPrimitives.Box(.14f));
            return _ =>
            {
                scene.Draw(mesh, Matrix4x4.CreateTranslation(0, 0, -1.55f));
                scene.AddLight(new Vector3(0, 0, -1.4243559837341309f), Color.White, .01f, 1f);
            };
        }, frames: 2);
    }

    [NativeRendererCandidateTheory]
    [InlineData(16777216)]
    public void AnchoredLocalLightsMatchTheManagedUploadAtLargeOrigins(int coordinate)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        Vector3 origin = new(coordinate, 0, coordinate);
        Compare(gpu.GpuDevice, "anchored_points", 128, 128, scene =>
        {
            PointLightGpuTests.DarkenGlobals(scene);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Off;
            scene.Post.Quality.Shadows.Mode = ShadowMode.Off;
            scene.Post.Quality.Shadows.PointShadows.Enabled = false;
            scene.RenderOrigin = origin;
            scene.Camera.Frame(origin, new Vector3(8f));
            var mesh = scene.LoadMesh(MeshPrimitives.Box(1.4f));
            var draw = new RigidInstanceDraw(mesh, Matrix4x4.Identity);
            return frame =>
            {
                scene.DrawAnchored(in draw, new RenderAnchor(coordinate, 0, coordinate));
                scene.AddLightAnchored(new Vector3(.25f, 2f, -.375f), new RenderAnchor(coordinate + 1, 0, coordinate + 3),
                    new Color(.5f, .75f, 1f), 8f, 4f, LightShadow.Static(42, .25f).WithExclusionBox(-Vector3.One, Vector3.One));
                scene.AddLight(new Vector3(coordinate, 4, coordinate + frame * 2), Color.White, 5f, .5f);
            };
        }, frames: 3);
    }

    [NativeRendererCandidateTheory]
    [InlineData(2)]
    public void ClusteredLightsMatchWithSupersampleDownscale(int factor)
    {
        using var gpu = NativeRendererParityTests.OpenCandidate();
        var device = gpu.GpuDevice;
        if (device is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);

        const int width = ManyPointLightsScene.Width, height = ManyPointLightsScene.Height;
        PairedRendererParity.Run(device, "point_supersample", width, height, scene =>
        {
            ManyPointLightsScene.Setup(scene);
            scene.Post.Quality.AntiAliasing = AntiAliasing.Ssaa(factor);
            var floor = scene.LoadMesh(MeshPrimitives.Plane(8f, 8f));
            return frame =>
            {
                ManyPointLightsScene.ConfigureCamera(scene, -.55f + frame * .6f, perspective: false, cameraDistance: 8f);
                scene.Draw(floor, Matrix4x4.Identity, Color.White, Material.None);
                ManyPointLightsScene.QueueLights(scene, InViewCrowdRelevantLast);
            };
        }, output, compareGolden: false, frames: 2, compareEveryFrame: true,
            compareUploads: (managed, native, trace) =>
            {
                Assert.Equal((factor * width, factor * height), (managed.RenderTargetWidth, managed.RenderTargetHeight));
                Assert.Equal(1, native.RenderTargetSampleCount);
                var clusters = native.PointLightClusters;
                Assert.True(clusters.SubmittedLightCount > 16);
                Assert.True(clusters.LightReferenceCount > 0);
                Assert.False(clusters.HasFallbackClusters);
                PairedPointLightUploads.Compare(managed, native, trace);
                output.WriteLine($"point_supersample recorded {clusters.SubmittedLightCount} lights in " +
                    $"{clusters.ClusterCount} clusters with {clusters.LightReferenceCount} references.");
            });

        if (device is CppGpuDevice validated) Assert.Equal(0u, validated.ValidationState.Errors);
    }

    void Compare(IGpuDevice device, string name, int width, int height, Func<Scene3D, Action<int>> setup,
        int frames, Action<byte[]>? capture = null)
    {
        if (device is CppGpuDevice vulkan) Assert.True(vulkan.ValidationState.Armed);
        PairedRendererParity.Run(device, name, width, height, setup, output, compareGolden: false, frames: frames,
            compareUploads: PairedPointLightUploads.Compare, compareEveryFrame: true, captureComparison: capture);
        if (device is CppGpuDevice checkedVulkan) Assert.Equal(0u, checkedVulkan.ValidationState.Errors);
    }

    internal sealed class InvalidClusterCamera(IIsoCamera3D camera) : IIsoCamera3D
    {
        public Matrix4x4 View => camera.View;
        public Matrix4x4 Projection => camera.Projection;
        public Matrix4x4 ViewProjection => camera.ViewProjection;
        public Vector3 Eye => camera.Eye;
        public Vector3 Forward => Vector3.Zero;
        public bool WorldToScreen(Vector3 world, int viewportWidth, int viewportHeight, out Vector2 screenPixel)
            => camera.WorldToScreen(world, viewportWidth, viewportHeight, out screenPixel);
    }

    sealed class SplitBoundaryCamera(float near, float far) : IIsoCamera3D
    {
        public Matrix4x4 View => Matrix4x4.Identity;
        public Matrix4x4 Projection => Matrix4x4.CreatePerspectiveOffCenter(-near, near, -near, near, near, far);
        public Matrix4x4 ViewProjection => Projection;
        public Vector3 Eye => Vector3.Zero;
        public Vector3 Forward => -Vector3.UnitZ;
        public bool WorldToScreen(Vector3 world, int viewportWidth, int viewportHeight, out Vector2 screenPixel)
        {
            var clip = Vector4.Transform(new Vector4(world, 1), Projection);
            screenPixel = new((clip.X / clip.W + 1f) * .5f * viewportWidth, (1f - clip.Y / clip.W) * .5f * viewportHeight);
            return clip.W > 0 && clip.Z >= 0 && clip.Z <= clip.W;
        }
    }
}
