using System.Numerics;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Gpu
{
    public sealed partial class GoldenSnapshotTests(ITestOutputHelper output)
    {
        [GpuFact]
        public void Golden3D_TexturedMesh()
            => GoldenCompare.AssertOrUpdate("scene3d_textured", CaptureTexturedMesh(), W, H);

        internal byte[] CaptureTexturedMesh()
        {
            using var proof = TexturedGoldenVulkanRun.Begin(output);
            // Deterministic 64x64 checkerboard (8x8 cells) in two contrasting colours.
            const int TexN = 64, Cell = 8;
            var checker = new byte[TexN * TexN * 4];
            for (int y = 0; y < TexN; y++)
                for (int x = 0; x < TexN; x++)
                {
                    bool a = ((x / Cell) + (y / Cell)) % 2 == 0;
                    int i = (y * TexN + x) * 4;
                    checker[i + 0] = (byte)(a ? 235 : 30);
                    checker[i + 1] = (byte)(a ? 70 : 200);
                    checker[i + 2] = (byte)(a ? 40 : 220);
                    checker[i + 3] = 255;
                }

            MeshHandle plane = default;

            byte[] rgba = Capture3D(W, H,
                setup: scene =>
                {
                    // Texture API: a valid handle textures the mesh; an invalid/default handle falls back to
                    // untextured without throwing. Both asserted inline (Scene3D needs a device, so this rides the
                    // gated golden rather than a separate headless test).
                    Scene3D.TextureHandle tex = scene.LoadTexture(checker, TexN, TexN);
                    Assert.True(tex.IsValid);
                    Assert.False(Scene3D.TextureHandle.Invalid.IsValid);

                    // Invalid handle into LoadMesh => untextured fallback, no throw.
                    MeshHandle fallback = scene.LoadMesh(MeshPrimitives.Box(0.2f), Scene3D.TextureHandle.Invalid);
                    Assert.NotEqual(default, fallback);

                    plane = scene.LoadMesh(MeshPrimitives.Plane(3f, 3f), tex);
                    // Baked with outline on; pinned explicit when the engine default flipped to off.
                    scene.Post.Outline = true;
                    // Fixed top-ish framing so the checker fills the view deterministically.
                    scene.Camera.Frame(new Vector3(0f, 0f, 0f), new Vector3(2.6f, 4.2f, 2.6f));
                },
                drawFrame: scene =>
                {
                    scene.Draw(plane, Matrix4x4.Identity);
                },
                frames: 2);

            proof?.VerifyCompleted();
            return rgba;
        }
    }
}
