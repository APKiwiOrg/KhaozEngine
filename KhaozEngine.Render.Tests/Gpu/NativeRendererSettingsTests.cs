using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;
using static KhaozEngine.Tests.Gpu.NativeRendererAtmosphereTests;

namespace KhaozEngine.Tests.Gpu;

[Collection("GraphicsBackendGlobalState")]
[Trait("NativeRendererGpu", "Required")]
[Trait("GpuCandidate", "Required")]
public sealed class NativeRendererSettingsTests(ITestOutputHelper output)
{
    public static IEnumerable<object[]> Settings()
    {
        for (int row = 0; row < PairwiseRenderSettings.Cases.Count; row++)
            yield return [row];
    }

    [NativeRendererCandidateTheory]
    [MemberData(nameof(Settings))]
    public void SettingsDrawNativelyWithinThePairedPixelBar(int row)
    {
        using var gpu = OpenCandidate();
        var settings = PairwiseRenderSettings.Cases[row];
        output.WriteLine(settings.Label);
        try
        {
            PairedRendererParity.Run(gpu.GpuDevice, $"settings_{row}", PairwiseRenderSettings.Width,
                PairwiseRenderSettings.Height, scene =>
                {
                    settings.Configure(scene);
                    scene.Camera.Frame(new Vector3(0f, .4f, 0f), new Vector3(4f, 2f, 4f));
                    var floor = scene.LoadMesh(MeshPrimitives.Plane(10f, 10f));
                    var box = scene.LoadMesh(MeshPrimitives.Box());
                    return frame =>
                    {
                        var center = new Vector3(frame * .12f, .6f, 0f);
                        scene.Draw(floor, Matrix4x4.Identity, new Color(.5f, .55f, .6f));
                        scene.Draw(new RigidInstanceDraw(box, Matrix4x4.CreateTranslation(center))
                        {
                            Motion = MotionKey.From(1),
                            Material = Material.Glowing(new Color(1f, .55f, .2f)),
                        });
                        scene.AddShadowBlob(new ShadowBlob(center, 0f, .65f));
                        scene.AddLight(new Vector3(1f, 2f, 2f), Color.White, 5f, 2f, LightShadow.Dynamic);
                    };
                }, output, compareGolden: false, shadows: settings.MakeShadows(), frames: 2, compareEveryFrame: true);
        }
        catch (NativeRendererException refusal)
        {
            throw new XunitException($"Renderer refused settings {settings.Label}. {refusal}");
        }
        CheckValidation(gpu.GpuDevice);
    }
}
