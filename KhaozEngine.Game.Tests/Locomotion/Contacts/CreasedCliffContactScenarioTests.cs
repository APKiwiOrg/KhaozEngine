using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using Xunit;
using static KhaozEngine.Tests.Locomotion.Contacts.ContactScenario;
using static KhaozEngine.Tests.Locomotion.Contacts.FootSupportScenes;

namespace KhaozEngine.Tests.Locomotion.Contacts;

public class CreasedCliffContactScenarioTests
{
    // The legacy normal for the creased cliff: a central difference over a 5 m stencil, wider than the 4 m creases, so
    // it never matches the plane under the feet.
    static Vector3 SmoothedCreaseNormal(float x, float z)
    {
        const float Stencil = 5;
        float dx = (CreasedCliffHeight(x + Stencil, z) - CreasedCliffHeight(x - Stencil, z)) / (2 * Stencil);
        float dz = (CreasedCliffHeight(x, z + Stencil) - CreasedCliffHeight(x, z - Stencil)) / (2 * Stencil);
        return Vector3.Normalize(new Vector3(-dx, 1, -dz));
    }

    public static IEnumerable<object[]> CreaseRows() =>
        from ground in new[] { "terrain", "smoothed", "mesh" }
        from hz in new[] { 30, 60 }
        select new object[] { ground, hz };

    // Every cell is a plane of 68.6 to 77.1 degrees whose fall lines lie within 24 degrees of each other, so there is
    // no footing and no wedge anywhere. Terrain seeds at rest on the face at (2, 2) with each cell's own normal, or
    // with the legacy smoothed normal. The mesh is the same planes, so its body seeds a radius and a skin out along
    // the plane's normal, where the shell clears it, and falls along the face. Holding a run and the jump along each
    // of 24 headings for 10 s, no tick is footed or launched and every tick descends, which is stronger than
    // invariant 5's bound on a footless rise. The peak feet between one crease crossing and the next never rise above
    // the previous peak, over at least two crossings.
    [Theory]
    [MemberData(nameof(CreaseRows))]
    public void CreasedCliffNeverRatchets(string ground, int hz)
    {
        using Ground g = ground switch
        {
            "mesh" => new Ground(CreasedCliff(), Abyss),
            "smoothed" => new Ground(null, CreasedCliffHeight, SmoothedCreaseNormal),
            _ => new Ground(null, CreasedCliffHeight, CreasedCliffNormal),
        };
        float dt = 1f / hz;
        // The seed cell's plane: x gradient 0.5, z gradient -4.1.
        Vector3 plane = Vector3.Normalize(new Vector3(-0.5f, 1, 4.1f));
        var surface = new Vector3(2, CreasedCliffHeight(2, 2), 2);
        Vector3 seed = g.IsTerrain ? surface : surface + (Tuning.CapsuleRadius + ShellMotion.ContactSkin) * plane;
        static (int, int) Cell(Vector3 feet) =>
            ((int)MathF.Floor(feet.X / CreaseSpacing), (int)MathF.Floor(feet.Z / CreaseSpacing));

        for (int degrees = 0; degrees < 360; degrees += 15)
        {
            float heading = Radians(degrees);
            var direction = new Vector2(MathF.Cos(heading), MathF.Sin(heading));
            MoveState s = Falling(seed);
            (int, int) cell = Cell(seed);
            double peak = seed.Y, previousPeak = double.PositiveInfinity;
            int crossings = 0;
            for (int tick = 0; tick < 10 * hz; tick++)
            {
                float before = Feet(s).Y;
                s = g.Step(s, direction, true, true, dt, Tuning);
                Vector3 feet = Feet(s);
                if (Footed(s)) Assert.Fail($"footing on the cliff, heading {degrees}, tick {tick}: {Show(s)}");
                if (s.VerticalVelocity == Tuning.JumpSpeed)
                    Assert.Fail($"launched, heading {degrees}, tick {tick}: {Show(s)}");
                if (!(feet.Y <= before - HalfSkin))
                    Assert.Fail($"did not descend, heading {degrees}, tick {tick}: {Show(s)}");
                if (Cell(feet) != cell)
                {
                    if (!(peak <= previousPeak + HalfSkin))
                        Assert.Fail($"crossing {crossings} peaked {peak} above {previousPeak}, " +
                            $"heading {degrees}, tick {tick}: {Show(s)}");
                    (previousPeak, peak, cell) = (peak, feet.Y, Cell(feet));
                    crossings++;
                }
                peak = Math.Max(peak, feet.Y);
            }
            if (!(peak <= previousPeak + HalfSkin))
                Assert.Fail($"heading {degrees}: the last stretch peaked {peak}");
            if (!(crossings >= 2)) Assert.Fail($"heading {degrees}: only {crossings} crossings, {Show(s)}");
        }
    }
}
