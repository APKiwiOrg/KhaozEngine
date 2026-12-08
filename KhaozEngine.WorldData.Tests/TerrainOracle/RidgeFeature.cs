using KhaozEngine.Native;
using System;
using System.Numerics;

namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal sealed class RidgeFeature : ITerrainFeature
    {
        readonly Vector2 _point, _dir;
        readonly float _height, _width, _passAlong, _passWidth;

        public RidgeFeature(Vector2 point, Vector2 direction, float height, float width, float passAlong, float passWidth)
        {
            _point = point;
            _dir = direction.LengthSquared() > 1e-12f ? Vector2.Normalize(direction) : new Vector2(1f, 0f);
            _height = height; _width = MathF.Max(1e-3f, width); _passAlong = passAlong;
            _passWidth = passWidth > 0f ? MathF.Max(1e-3f, passWidth) : 0f;
        }

        public float Apply(float x, float z, float h)
        {
            Vector2 rel = new Vector2(x, z) - _point;
            float along = Vector2.Dot(rel, _dir);
            Vector2 perpVec = rel - _dir * along;
            float perp = perpVec.Length();
            float wall = _height * PortableMath.Exp(-(perp * perp) / (2f * _width * _width));
            float gate = _passWidth > 0f
                ? TerrainNoise.SmoothStep(_passWidth * 0.5f, _passWidth, MathF.Abs(along - _passAlong))
                : 1f;
            return h + wall * gate;
        }
    }
}
