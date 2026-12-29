using System;
using System.Numerics;
using KhaozEngine.Locomotion;

namespace KhaozEngine.Movement;

/// <summary>Physical coverage prerequisite only. Motion and original boundary proofs remain mandatory.</summary>
internal sealed class ContactTerrainDropCorridor(PhysicsNavDescentEvidence evidence, NavAreaFootprint ground,
    MoveTuning tuning, Vector3 from, Vector3 to, float allowance)
{
    readonly NavDropFootprint _volume = new(ground, tuning, from, to, allowance);
    internal bool Contains(Vector3 feet) => _volume.Contains(feet);

    internal bool Certify(ContactTerrainColumnCache? columns = null)
    {
        var options = evidence.Options;
        double radius = 2d * tuning.CapsuleRadius;
        double minX = Math.Min(from.X, to.X) - radius, maxX = Math.Max(from.X, to.X) + radius;
        double minZ = Math.Min(from.Z, to.Z) - radius, maxZ = Math.Max(from.Z, to.Z) + radius;
        if (minX < options.MinX || minZ < options.MinZ || maxX >= options.MaxX || maxZ >= options.MaxZ) return false;
        var heightBand = new ContactTerrainHeightBand(from, to, radius);
        double lower = (double)from.Y - allowance, upper = (double)from.Y + tuning.StepHeight;
        double bodyHeight = 2d * tuning.CapsuleHalfHeight;
        for (int z = Cell(minZ, options.MinZ); z <= Cell(maxZ, options.MinZ); z++)
            for (int x = Cell(minX, options.MinX); x <= Cell(maxX, options.MinX); x++)
            {
                double left = options.MinX + x * (double)options.CellSize, bottom = options.MinZ + z * (double)options.CellSize;
                if (!NavFootprintGeometry.Touches(from, to, left, bottom, options.CellSize, radius)) continue;
                bool certified = columns is null
                    ? CertifyColumn(evidence, x, z, lower, upper, bodyHeight, ground.Areas, heightBand)
                    : columns.Certify(x, z, lower, upper, bodyHeight, heightBand);
                if (!certified) return false;
            }
        return true;
    }
    int Cell(double p, float origin) => (int)Math.Floor((p - origin) / evidence.Options.CellSize);

    internal static bool CertifyColumn(PhysicsNavDescentEvidence evidence, int x, int z,
        double lower, double upper, double bodyHeight, NavAreaFilter areas, ContactTerrainHeightBand? heightBand = null) =>
        ContactTerrainColumn.Certify(evidence, x, z, lower, upper, bodyHeight, areas, heightBand, null);
}
