using System;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Render3D.Internal;

internal static class NativeParticleRows
{
    internal static void Write(Span<byte> bytes, ReadOnlySpan<ParticleSprite> sprites)
    {
        var rows = MemoryMarshal.Cast<byte, khaoz_render_particle>(bytes);
        for (int i = 0; i < sprites.Length; i++)
        {
            ref readonly var sprite = ref sprites[i];
            var flip = sprite.Flipbook;
            var row = new khaoz_render_particle
            {
                size = sprite.Size,
                rotation = sprite.Rotation,
                stretch = sprite.Stretch,
                soft_fade_scale = sprite.SoftFadeScale,
                orientation = (int)sprite.Orientation,
                flags = sprite.Blend == BillboardBlend.Additive ? (uint)khaoz_render_particle_flags.KHAOZ_RENDER_PARTICLE_ADDITIVE : 0,
            };
            if (flip.IsActive)
            {
                row.atlas_key = NativeSceneAssets.TextureKey(flip.Texture.ListIndex);
                row.motion_key = flip.MotionTexture.IsValid ? NativeSceneAssets.TextureKey(flip.MotionTexture.ListIndex) : 0;
                row.columns = (uint)flip.Columns;
                row.rows = (uint)flip.Rows;
                row.frame = sprite.FlipbookFrame;
                row.motion_strength = flip.MotionStrength;
                if (flip.Loop) row.flags |= (uint)khaoz_render_particle_flags.KHAOZ_RENDER_PARTICLE_LOOP;
                if (flip.FlipU) row.flags |= (uint)khaoz_render_particle_flags.KHAOZ_RENDER_PARTICLE_FLIP_U;
                if (flip.FlipV) row.flags |= (uint)khaoz_render_particle_flags.KHAOZ_RENDER_PARTICLE_FLIP_V;
            }
            NativeEffectRows.WriteLanes(row.center, in sprite.Position);
            NativeEffectRows.WriteLanes(row.velocity, in sprite.Velocity);
            NativeEffectRows.WriteLanes(row.color, sprite.Color.ToVector4());
            NativeEffectRows.WriteLanes(row.shape, new Vector4((int)sprite.Shape, sprite.ShapeParam, sprite.LifeNorm, sprite.Seed));
            rows[i] = row;
        }
    }
}
