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
    // A 5 m central difference, wider than the 4 m creases, so this normal never matches the plane under the feet.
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

    // Every cell is a plane of 68.6 to 77.1 degrees with fall lines within 24 degrees of each other, so there is no
    // footing and no wedge anywhere.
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
        // The seed cell's plane: x gradient 0.5, z gradient -4.1. A mesh body starts a radius and a skin out along its
        // normal, where the shell clears it.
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
