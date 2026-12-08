using KhaozEngine.Native.Interop;

namespace KhaozEngine.Terrain
{
    /// <summary>Carves a basin toward the water by subtracting up to <c>depth</c> at the centre, smoothstep-faded
    /// to zero by <c>radius*outerFraction</c> (the greybox clearing's lake trick).</summary>
    public sealed class LakeFeature : ITerrainFeature
    {
        readonly float _cx, _cz, _radius, _depth, _inner, _outer;

        public LakeFeature(float centerX, float centerZ, float radius, float depth, float innerFraction = 0.45f, float outerFraction = 1.30f)
        {
            _cx = centerX; _cz = centerZ; _radius = radius; _depth = depth; _inner = innerFraction; _outer = outerFraction;
        }

        public float Apply(float x, float z, float h) => TerrainFeatureInterop.Apply(Describe(), x, z, h);

        internal khaoz_terrain_feature Describe() => new()
        {
            kind = (uint)khaoz_terrain_feature_kind.KHAOZ_TERRAIN_LAKE,
            data = new()
            {
                lake = new()
                {
                    center_x = _cx, center_z = _cz, radius = _radius, depth = _depth,
                    inner_fraction = _inner, outer_fraction = _outer,
                },
            },
        };
    }
}
