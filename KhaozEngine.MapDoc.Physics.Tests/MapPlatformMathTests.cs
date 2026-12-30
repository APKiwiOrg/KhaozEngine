using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Physics;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.Terrain;
using Xunit;

namespace KhaozEngine.Tests.MapDoc.Physics;

public sealed class MapPlatformMathTests
{
    [Fact]
    public void MapAndTerrainAssemblies_UsePortableMathExceptForDeclaredMembers() => PortableMathGuard.AssertPortable(
        [typeof(MapResolver).Assembly, typeof(MapCaptureDependencies).Assembly, typeof(MapBackendPoseAdapter).Assembly,
            typeof(GroundCoverDistribution).Assembly],
        ("KhaozEngine.MapDoc.Physics", "System.Math", "Atan2"), // Portable math has no atan2 yet.
        // Snapshot camera projection is outside portable map geometry.
        ("KhaozEngine.MapDoc.Render3D", "System.Numerics.Matrix4x4", "CreatePerspectiveFieldOfView"));
}
