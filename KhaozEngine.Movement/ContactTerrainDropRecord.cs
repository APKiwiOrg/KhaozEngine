using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using KhaozEngine.Locomotion;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>The record of a drop down a slope over a path world. Its columns count from the edge of the world, as those
/// of a whole map do.</summary>
internal sealed class ContactTerrainDropRecord : ContactTerrainDropGround
{
    private readonly NavWorldDescent _descent;
    private readonly NavWorldFrame _frame;
    private readonly NavAreaFootprint _body;
    private readonly (int X, int Z) _first;

    /// <param name="descent">What the path world keeps of the drop.</param>
    /// <param name="traversal">Both ends, whose link counts the columns of the path world.</param>
    /// <param name="tuning">The body.</param>
    /// <param name="areas">The areas that it needs and refuses.</param>
    internal ContactTerrainDropRecord(NavWorldDescent descent, NavDropTraversal traversal, in MoveTuning tuning,
        NavAreaFilter areas)
    {
        _descent = descent;
        _frame = descent.Frame;
        _first = _frame.First;
        NavLink link = traversal.Link;
        Link = link with
        {
            FromX = link.FromX - _first.X, FromZ = link.FromZ - _first.Z,
            ToX = link.ToX - _first.X, ToZ = link.ToZ - _first.Z,
        };
        From = traversal.StartFeet;
        To = traversal.LandingFeet;
        khaoz_nav_column_box way = descent.Way;
        Way = new(way.x - _first.X, way.x - _first.X + way.width - 1, way.z - _first.Z, way.z - _first.Z + way.height - 1);
        var options = new PhysicsNavBakeOptions(_frame.Edge.min_x, _frame.Edge.min_z, _frame.Edge.max_x, _frame.Edge.max_z,
            _frame.CellSize, 0f, 0f, 0f, 0, descent.LiveFaces);
        _body = new(NoColumns(options), options, tuning, areas);
        Evidence = new(options, 0, 0, Faces(descent), [0], [], [], [], [], drifted: descent.Drifted);
    }

    internal PhysicsNavDescentEvidence Evidence { get; }
    internal NavLink Link { get; }
    internal Vector3 From { get; }
    internal Vector3 To { get; }
    internal NavColumnRange Way { get; }

    /// <summary>The numbers of the faces that belong to one set.</summary>
    internal HashSet<int> With(khaoz_nav_face_set set)
    {
        var faces = new HashSet<int>();
        for (int i = 0; i < _descent.Faces.Length; i++)
            if ((_descent.Faces[i].sets & (byte)set) != 0) faces.Add(i);
        return faces;
    }

    internal override bool Accepts(Vector3 feet)
    {
        if (!_body.TryBounds(feet, feet, out int x0, out int x1, out int z0, out int z1)) return false;
        for (int z = z0; z <= z1; z++)
        {
            double left = _frame.Edge.min_x, bottom = _body.RowBottom(z);
            for (int x = x0; x <= x1; x++)
                if (NavFootprintGeometry.Touches(feet, feet, left + x * (double)_frame.CellSize, bottom, _frame.CellSize,
                        _body.Radius) &&
                    !_body.AcceptsSurfaces(Column(x, z), feet.Y, feet.Y, onlyExclusions: false)) return false;
        }
        return true;
    }

    internal override bool InBand(int x, int z)
    {
        if (x < Way.X0 || x > Way.X1 || z < Way.Z0 || z > Way.Z1) return false;
        int bit = (z - Way.Z0) * Way.Width + x - Way.X0;
        return (_descent.Fringe[bit >> 3] >> (bit & 7) & 1) != 0;
    }

    internal override bool MayLand(Vector3 feet)
    {
        int x = (int)Math.Floor((feet.X - (double)_frame.Edge.min_x) / _frame.CellSize);
        int z = (int)Math.Floor((feet.Z - (double)_frame.Edge.min_z) / _frame.CellSize);
        return InBand(x, z) || x == Link.ToX && z == Link.ToZ;
    }

    internal override bool AtTarget(Vector3 feet)
    {
        (int x, int z) = _frame.ColumnOf(feet.X, feet.Z);
        return x - _first.X == Link.ToX && z - _first.Z == Link.ToZ;
    }

    // Each box is empty where no body at rest on its end touches a column. Those of a short drop overlap, so what is empty
    // in the one can be held in the other.
    private ReadOnlySpan<PhysicsNavSurface> Column(int x, int z)
    {
        khaoz_nav_column_box from = _descent.FromGround;
        ReadOnlySpan<PhysicsNavSurface> column = Column(from, 0, x, z);
        return column.IsEmpty ? Column(_descent.ToGround, from.width * from.height, x, z) : column;
    }

    private ReadOnlySpan<PhysicsNavSurface> Column(khaoz_nav_column_box box, int before, int x, int z)
    {
        int column = x + _first.X - box.x, row = z + _first.Z - box.z;
        if ((uint)column >= (uint)box.width || (uint)row >= (uint)box.height) return default;
        int at = before + row * box.width + column;
        uint first = _descent.Starts[at], end = _descent.Starts[at + 1];
        return MemoryMarshal.Cast<khaoz_nav_surface, PhysicsNavSurface>(
            _descent.Surfaces.AsSpan((int)first, (int)(end - first)));
    }

    private static PhysicsNavColumns NoColumns(PhysicsNavBakeOptions options) => PhysicsNavColumns.Own(options, 0, 0, [0], [], []);

    private static DescentFace[] Faces(NavWorldDescent descent)
    {
        var owners = Array.ConvertAll(descent.Owners, owner => new MovementSupportKey(owner.World, owner.Local));
        ReadOnlySpan<PhysicsEvidencePoint> points = MemoryMarshal.Cast<khaoz_nav_shape_point, PhysicsEvidencePoint>(descent.Points);
        var faces = new DescentFace[descent.Faces.Length];
        for (int i = 0; i < faces.Length; i++)
        {
            ref readonly khaoz_nav_descent_face row = ref descent.Faces[i];
            bool ground = row.ground != 0;
            int corners = (int)row.point_count, first = (int)row.first_point;
            var rotation = new Quaternion(row.rotation[0], row.rotation[1], row.rotation[2], row.rotation[3]);
            var pose = new Pose(new(row.position.x, row.position.y, row.position.z), rotation);
            // Solids only need to hold together, so their number takes the place of a source.
            faces[i] = new(new(ground ? "ground" : "solid", row.address, row.part), owners[row.installed_owner], ground,
                (PhysicsEvidenceKind)row.kind, points.Slice(first, corners).ToArray(), pose, row.radius, row.half_length,
                owners[row.owner])
            {
                AuthoredDriftMetres = row.drift,
                Installed = descent.Drifted
                    ? new(row.leaf, row.feature, ground ? points.Slice(first + corners, 3).ToArray() : []) : null,
            };
        }
        return faces;
    }
}
