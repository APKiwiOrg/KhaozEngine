using KhaozEngine.Native.Interop;
using System;
using System.Numerics;

namespace KhaozEngine.Terrain
{
    /// <summary>A gap cut through the rim wall along a heading (the road out): the wall is lowered to ~0 within
    /// <see cref="HalfWidth"/> of the ray from the rim centre at <see cref="AngleRadians"/>, ramping back to the
    /// full wall by <see cref="HalfWidth"/> + <see cref="Falloff"/> (perpendicular distance). The pass only opens
    /// the wall on the heading side, not the opposite wall.</summary>
    public readonly struct RimPass
    {
        public RimPass(float angleRadians, float halfWidth, float falloff)
        {
            AngleRadians = angleRadians;
            HalfWidth = MathF.Max(0f, halfWidth);
            Falloff = MathF.Max(1e-3f, falloff);
        }

        /// <summary>Heading of the corridor from the rim centre (radians; dir = (cos, sin) in (x, z)).</summary>
        public readonly float AngleRadians;
        /// <summary>Half the open corridor width (world units, perpendicular to the heading).</summary>
        public readonly float HalfWidth;
        /// <summary>Perpendicular distance over which the wall ramps from open back to full.</summary>
        public readonly float Falloff;
    }

    /// <summary>
    /// Raises terrain into an enclosing wall around a bounded region: unchanged inside <c>InnerRadius</c>, a
    /// smoothstep ramp up to <c>WallHeight</c> by <c>OuterRadius</c> and held at <c>WallHeight</c> beyond (a
    /// plateau, so you cannot see/walk past it), modulated by a coordinate-hash jagged crest (<c>Ruggedness</c>,
    /// reusing <see cref="TerrainNoise"/>) so it reads as mountains not a smooth berm. <c>Passes</c> cut corridors
    /// through the wall so a road can leave. The visual/diegetic border; the authoritative hard stop is
    /// <c>KhaozEngine.NetWorld.WorldBounds</c>, and the rim stays un-climbable because the movement step gives no
    /// footing on it (pass <see cref="TerrainCollision.GroundNormal"/> as the <c>groundNormal</c> delegate).
    /// MVP is circular: <see cref="Apply"/> is shaped around a "distance to the play-area boundary" (here the
    /// distance from <c>Center</c>) so a rect/polygon variant can swap the distance metric and reuse the ramp.
    /// Pure in (x, z) like every <see cref="ITerrainFeature"/>.
    /// </summary>
    public sealed class RimFeature : ITerrainFeature
    {
        readonly Vector2 _center;
        readonly float _inner, _outer, _wallHeight, _ruggedness, _crestFreq;
        readonly int _seed;
        readonly RimPass[] _passes;

        public RimFeature(Vector2 center, float innerRadius, float outerRadius, float wallHeight,
            float ruggedness = 0.25f, RimPass[]? passes = null, int seed = 1, float crestFrequency = 0.05f)
        {
            _center = center;
            _inner = innerRadius;
            _outer = outerRadius;
            _wallHeight = wallHeight;
            _ruggedness = ruggedness;
            _seed = seed;
            _crestFreq = crestFrequency;
            _passes = passes ?? Array.Empty<RimPass>();
        }

        public float Apply(float x, float z, float h) => TerrainFeatureInterop.Apply(Describe(0), x, z, h, _passes);

        internal ReadOnlySpan<RimPass> Passes => _passes;

        internal khaoz_terrain_feature Describe(int passOffset) => new()
        {
            kind = (uint)khaoz_terrain_feature_kind.KHAOZ_TERRAIN_RIM,
            data = new()
            {
                rim = new()
                {
                    center_x = _center.X, center_z = _center.Y, inner_radius = _inner, outer_radius = _outer,
                    wall_height = _wallHeight, ruggedness = _ruggedness, crest_frequency = _crestFreq,
                    seed = _seed, pass_offset = (uint)passOffset, pass_count = (uint)_passes.Length,
                },
            },
        };
    }
}
