using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using KhaozEngine.Locomotion;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;
using KhaozEngine.Physics;

namespace KhaozEngine.Movement;

/// <summary>What the file of a square keeps of each drop down a slope, in the rows that the native writer
/// reads.</summary>
internal sealed class GroundNativeDescents(bool drifted)
{
    private readonly Dictionary<MovementSupportKey, uint> _ownerNumbers = [];
    private readonly Dictionary<(string Source, long Address), long> _solids = [];

    internal bool Drifted => drifted;
    internal List<khaoz_nav_descent> Drops { get; } = [];
    internal List<khaoz_nav_descent_face> Faces { get; } = [];
    internal List<khaoz_nav_shape_point> Points { get; } = [];
    internal List<khaoz_nav_shape_owner> Owners { get; } = [];
    internal List<byte> Names { get; } = [];
    internal List<byte> Fringe { get; } = [];

    /// <summary>The records of every drop down a slope that the profile was baked with.</summary>
    internal static GroundNativeDescents Of(GroundNavigation navigation)
    {
        if (navigation.Terrain is not { } baked) return new(drifted: false);
        // The profile makes its own certificates when a body first needs one, and these go with the file.
        ContactTerrainNavigation terrain = baked.Rebind(baked.Evidence);
        var records = new GroundNativeDescents(terrain.Evidence.Drifted);
        // Numbers by first use would differ between two windows that bake the same block.
        foreach ((string Source, long Address) solid in Enumerable.Range(0, terrain.Evidence.FaceCount)
                     .Select(terrain.Evidence.Face).Where(face => !face.Analytic)
                     .Select(face => (face.Key.Source, face.Key.Address)).Distinct()
                     .OrderBy(solid => solid.Source, StringComparer.Ordinal).ThenBy(solid => solid.Address))
            records._solids.Add(solid, records._solids.Count);
        ContactTerrainPreparation? preparation = null;
        foreach (NavLink link in navigation.Graph.Links)
            if (link.Kind == NavLinkKind.Drop && terrain.TryGet(link, out ContactTerrainDropCertificate? certificate,
                    preparation ??= terrain.CreatePreparation()))
                records.Add(link, certificate!.Way, certificate.InBand, certificate.FaceSets());
        return records;
    }

    /// <summary>Adds the record of one drop. The fringe says for each column of the way whether a steep face is within
    /// the radius of it.</summary>
    internal void Add(NavLink link, NavColumnRange way, Func<int, int, bool> fringe,
        IEnumerable<(DescentFace Face, khaoz_nav_face_set Sets)> faces)
    {
        uint first = (uint)Faces.Count;
        foreach ((DescentFace face, khaoz_nav_face_set sets) in faces) Add(face, sets);
        Drops.Add(new()
        {
            from_layer = link.FromLayer, from_x = link.FromX, from_z = link.FromZ,
            to_layer = link.ToLayer, to_x = link.ToX, to_z = link.ToZ,
            way = new() { x = way.X0, z = way.Z0, width = way.Width, height = way.Height },
            first_face = first,
            face_count = (uint)Faces.Count - first,
            first_fringe = (uint)Fringe.Count,
        });
        for (int column = 0; column < way.Width * way.Height; column++)
        {
            if (column % 8 == 0) Fringe.Add(0);
            if (fringe(way.X0 + column % way.Width, way.Z0 + column / way.Width)) Fringe[^1] |= (byte)(1 << column % 8);
        }
    }

    private void Add(DescentFace face, khaoz_nav_face_set sets)
    {
        ReadOnlySpan<PhysicsEvidencePoint> corners = face.Points;
        var row = new khaoz_nav_descent_face
        {
            address = face.Key.Address,
            part = face.Key.Part,
            first_point = (uint)Points.Count,
            point_count = (uint)corners.Length,
            owner = Owner(face.CanonicalOwner),
            kind = (byte)face.Kind,
            ground = face.Analytic ? (byte)1 : (byte)0,
            sets = (byte)sets,
        };
        row.installed_owner = row.owner;
        foreach (PhysicsEvidencePoint point in corners) Points.Add(new() { x = point.X, y = point.Y, z = point.Z });
        if (!face.Analytic)
        {
            var solid = (face.Key.Source, face.Key.Address);
            if (!_solids.TryGetValue(solid, out row.address)) _solids.Add(solid, row.address = _solids.Count);
        }
        if (corners.IsEmpty) AddRound(ref row, face);
        if (face.Installed is { } installed)
        {
            row.leaf = installed.Leaf;
            row.feature = installed.Feature;
            row.drift = face.AuthoredDriftMetres;
            row.installed_owner = Owner(face.Owner);
            foreach (PhysicsEvidencePoint point in installed.Authored)
                Points.Add(new() { x = point.X, y = point.Y, z = point.Z });
        }
        Faces.Add(row);
    }

    private static void AddRound(ref khaoz_nav_descent_face row, DescentFace face)
    {
        Vector3 position = face.Pose.Position;
        Quaternion rotation = face.Pose.Orientation;
        row.position = new() { x = position.X, y = position.Y, z = position.Z };
        row.rotation[0] = rotation.X;
        row.rotation[1] = rotation.Y;
        row.rotation[2] = rotation.Z;
        row.rotation[3] = rotation.W;
        row.radius = face.Radius;
        row.half_length = face.HalfLength;
    }

    private uint Owner(MovementSupportKey owner)
    {
        if (_ownerNumbers.TryGetValue(owner, out uint number)) return number;
        number = (uint)Owners.Count;
        _ownerNumbers.Add(owner, number);
        byte[] world = Encoding.UTF8.GetBytes(owner.WorldId), local = Encoding.UTF8.GetBytes(owner.LocalId);
        Owners.Add(new() { world_bytes = (uint)world.Length, local_bytes = (uint)local.Length });
        Names.AddRange(world);
        Names.AddRange(local);
        return number;
    }
}
