using KhaozEngine.Terrain;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.Terrain;

public sealed class PropPlatformMathTests
{
    [Fact]
    public void PropAssemblies_UsePortableMathExceptForDeclaredMembers() => PortableMathGuard.AssertPortable(
        [typeof(PropRenderer).Assembly, typeof(TileWorldView).Assembly],
        // The direction a snapshot camera looks turns no prop.
        ("KhaozEngine.TileWorld.Render3D", "System.MathF", "Atan2"),
        ("KhaozEngine.TileWorld.Render3D", "System.MathF", "Asin"));
}
