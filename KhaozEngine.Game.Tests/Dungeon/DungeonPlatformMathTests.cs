using KhaozEngine.Dungeon;
using Xunit;

namespace KhaozEngine.Tests.Dungeon;

public sealed class DungeonPlatformMathTests
{
    [Fact]
    public void DungeonAssembly_UsesPortableMathExceptForDeclaredMembers() => PortableMathGuard.AssertPortable(
        [typeof(DungeonStamp).Assembly],
        // The plot places a cell and names a direction with these. The turn of a static is portable.
        ("KhaozEngine.Dungeon", "System.MathF", "Sin"),
        ("KhaozEngine.Dungeon", "System.MathF", "Cos"),
        ("KhaozEngine.Dungeon", "System.MathF", "Atan2"));
}
