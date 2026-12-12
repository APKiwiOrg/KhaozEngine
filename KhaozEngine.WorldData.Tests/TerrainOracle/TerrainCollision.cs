using KhaozEngine.Native;
using System;
using System.Numerics;

namespace KhaozEngine.Tests.WorldData.TerrainOracle
{
    internal sealed class TerrainCollision
    {
        readonly TerrainField _field;

        public TerrainCollision(TerrainField field) => _field = field ?? throw new ArgumentNullException(nameof(field));
        public float GroundHeight(float x, float z) => _field.SampleHeight(x, z);
        public Vector3 GroundNormal(float x, float z) => _field.SampleNormal(x, z);
        public bool IsWalkable(float x, float z, float maxSlopeRadians)
        {
            float ny = Math.Clamp(_field.SampleNormal(x, z).Y, 0f, 1f);
            float slope = PortableMath.Acos(ny);
            return slope <= maxSlopeRadians;
        }
    }
}
