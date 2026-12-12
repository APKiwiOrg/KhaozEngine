using KhaozEngine.Native;
using System;
using System.Numerics;

namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal readonly struct RimPass
    {
        public RimPass(float angleRadians, float halfWidth, float falloff)
        {
            AngleRadians = angleRadians;
            HalfWidth = MathF.Max(0f, halfWidth);
            Falloff = MathF.Max(1e-3f, falloff);
        }
        public readonly float AngleRadians;
        public readonly float HalfWidth;
        public readonly float Falloff;
    }
    internal sealed class RimFeature : ITerrainFeature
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
            _outer = MathF.Max(innerRadius + 1e-3f, outerRadius);
            _wallHeight = wallHeight;
            _ruggedness = Math.Clamp(ruggedness, 0f, 1f);
            _seed = seed;
            _crestFreq = crestFrequency;
            _passes = passes ?? Array.Empty<RimPass>();
        }

        public float Apply(float x, float z, float h)
        {
            float dx = x - _center.X, dz = z - _center.Y;
            float d = MathF.Sqrt(dx * dx + dz * dz);

            float t = TerrainNoise.SmoothStep(_inner, _outer, d);
            if (t <= 0f) return h;
            float crest = 1f;
            if (_ruggedness > 0f)
                crest = 1f + _ruggedness * TerrainNoise.Fbm(x * _crestFreq, z * _crestFreq, _seed);

            float gate = PassGate(dx, dz);
            return h + _wallHeight * t * crest * gate;
        }
        float PassGate(float dx, float dz)
        {
            float gate = 1f;
            for (int i = 0; i < _passes.Length; i++)
            {
                RimPass p = _passes[i];
                Vector2 dir = new(PortableMath.Cos(p.AngleRadians), PortableMath.Sin(p.AngleRadians));
                Vector2 rel = new(dx, dz);
                float along = Vector2.Dot(rel, dir);
                if (along <= 0f) continue;
                float perp = (rel - dir * along).Length();
                float g = TerrainNoise.SmoothStep(p.HalfWidth, p.HalfWidth + p.Falloff, perp);
                if (g < gate) gate = g;
            }
            return gate;
        }
    }
}
