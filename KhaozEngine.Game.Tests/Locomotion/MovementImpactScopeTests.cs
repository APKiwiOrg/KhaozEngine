using KhaozEngine.Tests.Physics;
using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Physics;
using KhaozEngine.Primitives;
using KhaozEngine.Tests.Locomotion.Fixtures;
using Xunit;

namespace KhaozEngine.Tests.Locomotion;

public class MovementImpactScopeTests
{
    [Fact]
    public void RoundedInwardScopeAdditionCannotAuthorizeAnImpactQuery()
    {
        using var world = PhysicsBackendWorlds.CreateDefault(Vector3.Zero);
        using var view = world.CreateQueryViewExcludingStatics([]);
        var room = new MovementSpaceKey("world", "room");
        var body = new MovementBodyQuery(new(1, 0.75f, 0), 0.3f, 0.75f, room, null);
        float margin = 0.002f;
        float boundary = body.Centre.X + body.Radius + (margin + 0.001f);
        Assert.True((double)body.Centre.X + body.Radius + margin + 0.001f > boundary);
        var scope = new MovementQueryScope(new(-4), new(boundary, 4, 4), 0, 0, room,
            new("closure", 1, "scope"), new(WorldFrame.Origin, Vector3.Zero, 1));
        var environment = new EnvironmentAcquisitionFixture(view, scope);
        var acquired = environment.Acquire();
        Assert.Equal(MovementAvailability.Known, acquired.Status);
        using var lease = Assert.IsType<MovementQueryLease>(acquired.Lease);
        var sentinel = new CapsuleContact(Vector3.UnitX, 91, false, 92, 93, 94);
        CapsuleContact[] buffer = [sentinel];
        Assert.Equal(MovementAvailability.Unresolved, lease.QuerySolidContacts(body, margin, buffer, out CapsuleContactResult result));
        Assert.Equal(default, result);
        Assert.Equal(sentinel, buffer[0]);
    }
}
