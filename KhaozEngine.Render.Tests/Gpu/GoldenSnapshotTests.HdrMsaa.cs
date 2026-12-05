using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;

namespace KhaozEngine.Tests.Gpu
{
    public sealed partial class GoldenSnapshotTests
    {
        // The pixel tolerance can admit a fallback to single-sample rendering.
        [GpuFact]
        public void Golden3D_HdrMsaa()
        {
            Scene3D? rendered = null;
            Render3DCapture image = default;
            int samples = 0;
            MeshHandle cube = default, sphere = default;

            Render3DSnapshot.CaptureSequence(W, H,
                setup: scene =>
                {
                    rendered = scene;
                    cube = scene.LoadMesh(MeshPrimitives.Box(1.0f));
                    sphere = scene.LoadMesh(MeshPrimitives.Sphere(0.6f));
                    scene.Post.Starfield = false;
                    scene.Post.BackgroundColor = new Color(0.03f, 0.04f, 0.06f, 1f);
                    scene.Post.Quality.AntiAliasing = AntiAliasing.Msaa(4);
                    scene.Camera.Frame(new Vector3(0f, 0.3f, 0f), new Vector3(4.5f, 3.5f, 4.5f));
                    scene.EffectTimeSeconds = 0f;
                },
                drawFrame: (scene, _) =>
                {
                    scene.Draw(cube, Matrix4x4.CreateRotationY(0.5f) * Matrix4x4.CreateTranslation(-1.1f, 0.5f, 0f),
                        new Color(0.35f, 0.6f, 0.85f, 1f));
                    scene.Draw(sphere, Matrix4x4.CreateTranslation(1.2f, 0.6f, 0.2f), Color.Black,
                        Material.Glowing(new Color(3f, 1.6f, 0.6f, 1f)));
                },
                frames: 2,
                warmupFrames: 1,
                onFrame: (_, capture) =>
                {
                    image = capture;
                    samples = rendered!.RenderTargetSampleCount;
                });

            output.WriteLine($"KE_METAL_CONTRACT {{\"kind\":\"sample-profile\",\"requested\":4,\"samples\":{samples}}}");
            Assert.Equal(4, samples);
            GoldenCompare.AssertOrUpdate("scene3d_hdr_msaa", image.Rgba, W, H);
        }
    }
}
