using System;
using System.Numerics;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>Narrows terrain links over their retained physical shell, including steep columns with no ordinary node.</summary>
internal static class ContactTerrainAreaExclusions
{
    internal static bool Allows(GroundNavigation navigation, NavLink link)
    {
        var terrain = navigation.Terrain;
        var space = navigation.Graph.Space;
        var from = ContactDropProof.Feet(space.Layers[link.FromLayer], link.FromX, link.FromZ);
        var to = ContactDropProof.Feet(space.Layers[link.ToLayer], link.ToX, link.ToZ);
        if (terrain?.Route(link with { Kind = NavLinkKind.Drop }) != ContactDropRoute.Terrain)
            return navigation.Footprint.AcceptsExclusions(from, to);
        var footprint = navigation.Footprint;
        if (!footprint.AcceptsExclusions(from, from) || !footprint.AcceptsExclusions(to, to)) return false;
        uint excluded = footprint.ExcludedAreas;
        return excluded == 0 || (ShellAreas(navigation, terrain.Evidence, from, to) & excluded) == 0;
    }

    /// <summary>Which of the <paramref name="known"/> areas close a certified terrain link, one bit each.</summary>
    internal static uint DeniedAreas(GroundNavigation navigation, PhysicsNavDescentEvidence evidence, NavLink link,
        uint known, NavAreaFootprint[] views)
    {
        var space = navigation.Graph.Space;
        var from = ContactDropProof.Feet(space.Layers[link.FromLayer], link.FromX, link.FromZ);
        var to = ContactDropProof.Feet(space.Layers[link.ToLayer], link.ToX, link.ToZ);
        uint denied = ShellAreas(navigation, evidence, from, to) & known;
        for (int i = 0; i < views.Length; i++)
        {
            uint bit = 1u << i;
            if ((known & bit) == 0 || (denied & bit) != 0) continue;
            views[i] ??= navigation.Footprint.ExcludingAreas(bit);
            if (!views[i].AcceptsExclusions(from, from) || !views[i].AcceptsExclusions(to, to)) denied |= bit;
        }
        return denied;
    }

    /// <summary>The areas of every upward analytic face in the link's shell.</summary>
    private static uint ShellAreas(GroundNavigation navigation, PhysicsNavDescentEvidence evidence, Vector3 from, Vector3 to)
    {
        var options = evidence.Options;
        // A centre may stray one radius from the affine route. Its shell needs a second radius of clearance.
        double radius = 2d * navigation.AgentRadius;
        int Cell(double coordinate, float origin, int count)
            => Math.Clamp((int)Math.Floor((coordinate - origin) / options.CellSize), 0, count - 1);
        int x0 = Cell(Math.Min(from.X, to.X) - radius, options.MinX, evidence.Width);
        int x1 = Cell(Math.Max(from.X, to.X) + radius, options.MinX, evidence.Width);
        int z0 = Cell(Math.Min(from.Z, to.Z) - radius, options.MinZ, evidence.Height);
        int z1 = Cell(Math.Max(from.Z, to.Z) + radius, options.MinZ, evidence.Height);
        uint areas = 0;
        for (int cz = z0; cz <= z1; cz++)
            for (int cx = x0; cx <= x1; cx++)
            {
                double left = options.MinX + cx * (double)options.CellSize, bottom = options.MinZ + cz * (double)options.CellSize;
                if (!NavFootprintGeometry.Touches(from, to, left, bottom, options.CellSize, radius)) continue;
                foreach (var entry in evidence.Column(cx, cz))
                {
                    var face = evidence.Face(entry.Face);
                    if (face.Analytic && face.Normal.Y > 0) areas |= entry.Areas;
                }
            }
        return areas;
    }
}
