using KhaozEngine.Native.Interop;
using System.Numerics;

namespace KhaozEngine.Terrain
{
    /// <summary>Raises a gaussian wall along an infinite line (perpendicular falloff = <c>width</c>), optionally
    /// pierced by a pass: within <c>passWidth</c> of <c>passAlong</c> (signed distance along the line from
    /// <c>point</c>) the wall is gated to ~0 so the ridge reads as mountains with a gap, not a continuous berm.
    /// The pass is opt-in: <c>passWidth &lt;= 0</c> is the no-pass sentinel (the gate is 1 everywhere, a solid
    /// wall), so a bare ridge does not carve a dip at an arbitrary point along its own crest. A positive
    /// <c>passWidth</c>, however small, keeps the original gated behavior (floored at 1e-3 to avoid a
    /// divide-by-effectively-zero smoothstep).</summary>
    public sealed class RidgeFeature : ITerrainFeature
    {
        readonly Vector2 _point, _direction;
        readonly float _height, _width, _passAlong, _passWidth;

        public RidgeFeature(Vector2 point, Vector2 direction, float height, float width, float passAlong, float passWidth)
        {
            _point = point;
            _direction = direction;
            _height = height; _width = width; _passAlong = passAlong;
            _passWidth = passWidth;
        }

        public float Apply(float x, float z, float h) => TerrainFeatureInterop.Apply(Describe(), x, z, h);

        internal khaoz_terrain_feature Describe() => new()
        {
            kind = (uint)khaoz_terrain_feature_kind.KHAOZ_TERRAIN_RIDGE,
            data = new()
            {
                ridge = new()
                {
                    point_x = _point.X, point_z = _point.Y, direction_x = _direction.X, direction_z = _direction.Y,
                    height = _height, width = _width, pass_along = _passAlong, pass_width = _passWidth,
                },
            },
        };
    }
}
