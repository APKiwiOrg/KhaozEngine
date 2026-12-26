using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal readonly ref struct NativeScreenEffects
{
    internal readonly ReadOnlySpan<DistortionSprite> Sprites;
    internal readonly khaoz_render_distortion_settings Distortion;
    internal readonly khaoz_render_transition_settings Transition;
    internal readonly bool HasTransition;

    internal NativeScreenEffects(ReadOnlySpan<DistortionSprite> sprites, Matrix4x4 viewProjection, Vector3 forward,
        float softFade, DistortionQuality quality, in khaoz_render_transition_settings? transition)
    {
        Sprites = sprites;
        if (!sprites.IsEmpty)
        {
            Matrix4x4.Invert(viewProjection, out var inverse);
            BillboardGeometry.CameraBasis(forward, out var right, out var up);
            Distortion = new() { soft_fade = softFade, divisor = quality == DistortionQuality.Full ? 2u : 4u };
            WriteFloats(Distortion.inverse_view_projection, inverse);
            WriteFloats(Distortion.camera_right, right);
            WriteFloats(Distortion.camera_up, up);
        }
        HasTransition = transition.HasValue;
        Transition = transition.GetValueOrDefault();
    }

    internal static khaoz_render_transition_settings? Ask(IScreenTransition? transition, uint resetGeneration)
    {
        if (transition is null) return null;
        var answer = new khaoz_render_transition_settings
        {
            active = transition.IsActive ? 1u : 0u,
            style = (uint)transition.Style,
            cover = transition.Cover,
            reset_generation = resetGeneration,
        };
        WriteFloats(answer.color, transition.Color.ToVector4());
        return answer;
    }

    internal void WriteSprites(Span<byte> payload)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_distortion_sprite>(payload);
        for (int i = 0; i < Sprites.Length; ++i)
        {
            ref readonly var sprite = ref Sprites[i];
            ref var row = ref rows[i];
            row = new()
            {
                size = sprite.Size,
                shape = (uint)sprite.Shape,
                shape_param = sprite.ShapeParam,
                life_norm = sprite.LifeNorm,
                seed = sprite.Seed,
                strength = sprite.Strength,
                rotation = sprite.Rotation,
                orientation = (uint)sprite.Orientation,
                soft_fade_scale = sprite.SoftFadeScale,
            };
            WriteFloats(row.position, sprite.Position);
        }
    }

    private static void WriteFloats<T>(Span<float> destination, in T value) where T : unmanaged =>
        MemoryMarshal.Write(MemoryMarshal.AsBytes(destination), in value);
}
