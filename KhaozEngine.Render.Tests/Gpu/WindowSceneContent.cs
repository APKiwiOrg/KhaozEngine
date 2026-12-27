using System;
using System.Numerics;
using KhaozEngine.Gpu;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Gpu;

internal static class WindowSceneContent
{
    internal static readonly Color Survivor = new(1, 0, 1);
    internal const int PreviewSize = 48;

    internal static ShadowSettings Shadows() => new()
    {
        Mode = ShadowMode.ShadowMap, ShadowMapResolution = 256, ShadowCascadeCount = 2, ShadowMaxDistance = 40f,
    };

    /// <summary>A lit scene with a moving caster, resolved over its earlier frames.</summary>
    internal static Action<int> Setup(Scene3D scene)
    {
        Resolving(scene, TemporalUpscale.Native);
        scene.Post.Bloom.Enabled = true;
        scene.Post.Bloom.Threshold = .5f;
        scene.Post.Quality.Shadows.Mode = ShadowMode.ShadowMap;
        // From the side, where the camera sees the shadows.
        scene.Post.LightDirection = new(.6f, -.5f, -.3f);
        return Stage(scene);
    }

    internal static Render3DPreview OpenPreview(AppWindow window, RendererKind renderer)
    {
        var preview = new Render3DPreview(window, PreviewSize, PreviewSize, null, renderer);
        preview.Scene.Post.TransparentBackground = false;
        preview.Scene.Post.Background = BackgroundMode.Solid;
        preview.Scene.Post.BackgroundColor = new Color(.5f, .1f, .3f);
        preview.Scene.Camera.Frame(Vector3.Zero, new Vector3(1.2f));
        return preview;
    }

    internal static void Resolving(Scene3D scene, TemporalUpscale preset, bool fine = false)
    {
        scene.Post.UseSmoothPreset();
        scene.Post.Quality.AntiAliasing = AntiAliasing.Temporal;
        scene.Post.Temporal.HistoryDetail = fine ? TemporalHistoryDetail.Fine : TemporalHistoryDetail.Display;
        scene.Post.Temporal.Upscale = preset;
        // Stopping the resolve at the Native preset then keeps the internal size.
        scene.Post.RenderScale = RenderScale.MatchViewport;
        scene.Post.Supersample = 1;
        scene.Post.Background = BackgroundMode.Solid;
        scene.Post.BackgroundColor = new Color(.08f, .12f, .2f, 1f);
        scene.Post.Bloom.Enabled = false;
        scene.RenderOrigin = Vector3.Zero;
        scene.Camera.Target = Vector3.Zero;
        scene.Camera.OrthoSize = 7;
    }

    internal static Action<int> Stage(Scene3D scene)
    {
        var box = scene.LoadMesh(MeshPrimitives.Box(1.6f));
        var floor = scene.LoadMesh(MeshPrimitives.Tile(10f, .1f));
        return frame =>
        {
            if (scene.CameraOverride is FlyCamera3D fly) fly.Yaw = frame * .01f;
            else scene.Camera.Target = new Vector3(frame * .06f, 0, frame * .02f);
            scene.EffectTimeSeconds = frame / 30f;
            scene.Draw(floor, Matrix4x4.Identity, new Color(.45f, .5f, .42f));
            Box(5, new Vector3(-1.6f + frame * .22f, .9f, .2f), new Color(.85f, .35f, .2f));
            Box(6, new Vector3(1.9f, .8f, -.9f), new Color(.25f, .45f, .9f));

            void Box(ulong key, Vector3 at, Color color) => scene.Draw(new RigidInstanceDraw(box,
                Matrix4x4.CreateRotationY(.4f) * Matrix4x4.CreateTranslation(at)) { Tint = color, Motion = MotionKey.From(key) });
        };
    }
}
