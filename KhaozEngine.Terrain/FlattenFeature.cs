using KhaozEngine.Native.Interop;

namespace KhaozEngine.Terrain
{
    /// <summary>Levels a hub/landmark region toward <c>targetHeight</c>: full inside <c>radius*(1-blend)</c>,
    /// smoothstep-faded to no effect by <c>radius</c>.</summary>
    public sealed class FlattenFeature : ITerrainFeature
    {
        readonly float _cx, _cz, _radius, _target, _blend;

        public FlattenFeature(float centerX, float centerZ, float radius, float targetHeight, float blend = 0.4f)
        {
            _cx = centerX; _cz = centerZ; _radius = radius; _target = targetHeight; _blend = blend;
        }

        public float Apply(float x, float z, float h) => TerrainFeatureInterop.Apply(Describe(), x, z, h);

        internal khaoz_terrain_feature Describe() => new()
        {
            kind = (uint)khaoz_terrain_feature_kind.KHAOZ_TERRAIN_FLATTEN,
            data = new()
            {
                flatten = new()
                {
                    center_x = _cx, center_z = _cz, radius = _radius, target_height = _target, blend = _blend,
                },
            },
        };
    }
}
