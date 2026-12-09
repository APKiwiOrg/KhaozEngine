using System.Numerics;
using KhaozEngine.Physics;
using KhaozEngine.Physics.Jolt;
using KhaozEngine.Tests.Native;
using Xunit;
using Xunit.Abstractions;

namespace KhaozEngine.Tests.Physics.Jolt;

public sealed class JoltWorldCapacityTests(ITestOutputHelper output)
{
    [Fact, Trait("Category", "Native")]
    [Trait("Issue", "2102")]
    public void DefaultWorldInstallsHollowmereSizedStatics()
    {
        // The measured Hollowmere installation uses 5,880 statics per world.
        const int staticCount = 5_880;
        using JoltPhysicsWorld world = JoltPhysicsWorld.Create(JoltWorldOptions.Default);
        var box = new BoxShape(new Vector3(0.5f));
        StaticHandle last = default;
        Vector3 centre = default;
        int installed = 0;
        try
        {
            for (; installed < staticCount; installed++)
            {
                centre = new Vector3(2 * (installed % 128), 0, 2 * (installed / 128));
                last = world.AddStatic(box, Pose.At(centre));
            }
        }
        catch (PhysicsWorldException refusal)
        {
            output.WriteLine($"Static install {installed + 1} refused with {refusal.Reason}.");
            throw;
        }

        Assert.True(world.Raycast(centre + 2 * Vector3.UnitY, -Vector3.UnitY, 3, out RayHit hit,
            QueryFilter.StaticsOnly));
        Assert.Equal(last, hit.Body);
    }
}
