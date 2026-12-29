using System;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Locomotion.Contacts.ContactScenario;
using static KhaozEngine.Tests.Locomotion.Contacts.FootSupportScenes;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public class CliffToeContactScenarioTests
{
    // A 60 degree face rises to +X from its toe at x 0 out of a floor at 0, both 24 m across. A walker starting 1 short
    // of the toe walks into it, and along it at 45 degrees, for 3 s. Steep ground above the feet is a wall to a footed
    // body, so every tick stays footed on the floor: footing never alternates. The walk into the face reaches the toe
    // within one tick's travel, or for a prop the point where its foot disc touches the face. The walk along it keeps
    // at least half of its free travel along the face.
    [Theory]
    [MemberData(nameof(ContactScenarioTests.Rates), MemberType = typeof(ContactScenarioTests))]
    public void CliffToeNeverFlipsFooting(string ground, int hz)
    {
        float grade = MathF.Tan(Radians(60));
        Vector3 normal = RisingNormal(grade);
        using Ground g = Make(ground, v => RisingFace(v, 60, 0, 4, 12),
            (x, _) => x < 0 ? 0 : grade * x, (x, _) => x < 0 ? Vector3.UnitY : normal);
        float dt = 1f / hz;
        float stop = (g.IsTerrain ? 0 : -FootRadius) - Tuning.WalkSpeed * dt;
        foreach (Vector2 direction in new[] { Vector2.UnitX, Vector2.Normalize(Vector2.One) })
        {
            var start = new Vector3(-1, 0, -10);
            MoveState s = Standing(start);
            for (int tick = 0; tick < 3 * hz; tick++)
            {
                s = g.Step(s, direction, false, false, dt, Tuning);
                if (!(s.Grounded && s.SupportGranted))
                    Assert.Fail($"footing flipped, direction {direction}, tick {tick}: {Show(s)}");
                if (!(Math.Abs(Feet(s).Y) <= HalfSkin))
                    Assert.Fail($"left the floor, direction {direction}, tick {tick}: {Show(s)}");
                if (!(Feet(s).X <= HalfSkin))
                    Assert.Fail($"passed the toe, direction {direction}, tick {tick}: {Show(s)}");
            }
            if (!(Feet(s).X >= stop)) Assert.Fail($"direction {direction}: stalled short of the toe: {Show(s)}");
            if (direction.Y == 0) continue;
            double free = Tuning.WalkSpeed * direction.Y * dt * 3 * hz;
            if (!(Feet(s).Z - start.Z >= free / 2))
                Assert.Fail($"direction {direction}: lost the along-face travel: {Show(s)}");
        }
    }
}
