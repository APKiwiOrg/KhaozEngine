using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using KhaozEngine.Locomotion;
using KhaozEngine.Locomotion.Contacts;
using KhaozEngine.Native.Interop;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

/// <summary>One named raw transition's immutable topology. Physical coverage never grants ordinary nodes.</summary>
internal sealed class ContactTerrainDropCertificate
{
    readonly PhysicsNavDescentEvidence _evidence;
    readonly Dictionary<MovementSurfaceFeatureKey, int> _keys = [];
    readonly Dictionary<(long Address, int Part, MovementSupportKey Owner), int>? _recorded;
    readonly HashSet<int> _way, _upper, _steep, _landing, _sourceCell, _targetCell;
    readonly ContactTerrainBandIndex? _fringe;
    readonly NavLink _link;
    internal ContactTerrainRepresentation Representation { get; }
    /// <summary>The columns around both ends and twice the radius.</summary>
    internal NavColumnRange Way { get; }
    internal ContactTerrainDropGround Ground { get; }
    internal NavDropFootprint Corridor { get; }
    internal Vector3 From { get; }
    internal Vector3 To { get; }
    internal NavDropFootprint CreateCorridor(MoveTuning tuning, float allowance) => new(tuning, From, To, allowance);

    ContactTerrainDropCertificate(ContactTerrainDropCertificate source)
    {
        _evidence = source._evidence; _keys = source._keys; _way = source._way; _upper = source._upper;
        _steep = new(source._steep); _landing = source._landing;
        _sourceCell = source._sourceCell; _targetCell = source._targetCell; _fringe = source._fringe;
        _recorded = source._recorded; _link = source._link; Representation = source.Representation;
        Ground = source.Ground; Corridor = source.Corridor; From = source.From; To = source.To; Way = source.Way;
    }
    internal ContactTerrainDropCertificate WithoutSteepForTests(MovementSurfaceFeatureKey key)
    {
        var copy = new ContactTerrainDropCertificate(this);
        if (copy._keys.TryGetValue(key, out int face)) copy._steep.Remove(face);
        return copy;
    }

    ContactTerrainDropCertificate(PhysicsNavDescentEvidence evidence, NavAreaFootprint ground, MoveTuning tuning,
        NavSpace space, NavLink link, Vector3 from, Vector3 to, float allowance, HashSet<int> faces,
        HashSet<int> upper, HashSet<int> steep, HashSet<int> landing, int sourceFace, int targetFace,
        ContactTerrainPreparation? preparation)
    {
        _evidence = evidence; From = from; To = to; _link = link;
        _way = faces; _upper = upper; _steep = steep; _landing = landing;
        _sourceCell = Component(evidence, [sourceFace], upper.Intersect(evidence.Column(link.FromX, link.FromZ).ToArray().Select(c => c.Face)).ToHashSet());
        _targetCell = Component(evidence, [targetFace], landing.Intersect(evidence.Column(link.ToX, link.ToZ).ToArray().Select(c => c.Face)).ToHashSet());
        _fringe = preparation?.Band(steep) ?? new(evidence, [steep.ToArray()], tuning);
        Ground = new ContactTerrainDropMap(evidence.Options, ground, _fringe, space.Layers[link.ToLayer], link);
        Corridor = new(tuning, from, to, allowance);
        foreach (int face in faces) _keys.Add(evidence.Face(face).Key, face);
        Way = ProjectedRange(evidence, tuning, from, to);
        Representation = new(evidence, faces, Way);
    }

    /// <summary>A certificate from the record of a path world, whose faces know nothing of their source.</summary>
    internal ContactTerrainDropCertificate(ContactTerrainDropRecord record, MoveTuning tuning, float allowance)
    {
        _evidence = record.Evidence; Ground = record; _link = record.Link; From = record.From; To = record.To;
        Way = record.Way;
        _recorded = [];
        _upper = record.With(khaoz_nav_face_set.KHAOZ_NAV_FACE_UPPER);
        _steep = record.With(khaoz_nav_face_set.KHAOZ_NAV_FACE_STEEP);
        _landing = record.With(khaoz_nav_face_set.KHAOZ_NAV_FACE_LANDING);
        _sourceCell = record.With(khaoz_nav_face_set.KHAOZ_NAV_FACE_SOURCE);
        _targetCell = record.With(khaoz_nav_face_set.KHAOZ_NAV_FACE_TARGET);
        Corridor = new(tuning, From, To, allowance);
        _way = record.With(khaoz_nav_face_set.KHAOZ_NAV_FACE_ON_WAY);
        foreach (int face in _way)
            if (_evidence.Face(face) is { Analytic: true } ground)
                _recorded.Add((ground.Key.Address, ground.Key.Part, ground.CanonicalOwner), face);
        Representation = new(_evidence, _way, Way);
    }

    internal static bool HasSteep(PhysicsNavDescentEvidence evidence, MoveTuning tuning, Vector3 from, Vector3 to, float? slopeCos = null) =>
        ProjectedFaces(evidence, tuning, from, to).Any(i => evidence.Face(i).Analytic &&
            evidence.Face(i).Normal.Y > 0 && evidence.Face(i).Normal.Y < (slopeCos ?? MathF.Cos(tuning.MaxSlopeRadians)));

    internal static ContactTerrainDropCertificate? Create(PhysicsNavDescentEvidence evidence,
        ContactTerrainProfileEvidence sources, NavAreaFootprint ground, MoveTuning tuning, NavSpace space,
        NavLink link, Vector3 from, Vector3 to, float allowance, float? slopeCos = null, ContactTerrainPreparation? preparation = null)
    {
        if (space.Layers.Any(grid => grid.Width != evidence.Width || grid.Height != evidence.Height ||
                grid.CellSize != evidence.Options.CellSize || grid.OriginX != evidence.Options.MinX || grid.OriginZ != evidence.Options.MinZ) ||
            !sources.TryGet(link.FromLayer, link.FromX, link.FromZ, out var source) ||
            !sources.TryGet(link.ToLayer, link.ToX, link.ToZ, out var target) ||
            !new ContactTerrainDropCorridor(evidence, ground, tuning, from, to, allowance).Certify(preparation?.Columns)) return null;
        var faces = ProjectedFaces(evidence, tuning, from, to);
        float cos = slopeCos ?? MathF.Cos(tuning.MaxSlopeRadians);
        var (topology, disconnected) = SelectTopology(evidence, faces, source.Face, target.Face, from, to, cos);
        if (disconnected && evidence.Drifted)
        {
            var interior = ProjectedFaces(evidence, tuning, from, to, excludeStrips: true);
            (topology, _) = SelectTopology(evidence, interior, source.Face, target.Face, from, to, cos);
        }
        if (topology is not { } selected) return null;
        var certificate = new ContactTerrainDropCertificate(evidence, ground, tuning, space, link, from, to, allowance,
            faces, selected.Upper, selected.Chain, selected.Landing, source.Face, target.Face, preparation);
        return certificate.TargetInBand(sources, space, tuning, allowance) ? certificate : null;
    }

    readonly record struct Topology(HashSet<int> Upper, HashSet<int> Chain, HashSet<int> Landing);

    static (Topology? Topology, bool Disconnected) SelectTopology(PhysicsNavDescentEvidence evidence, HashSet<int> faces,
        int sourceFace, int targetFace, Vector3 from, Vector3 to, float cos)
    {
        var walkable = faces.Where(i => evidence.Face(i).Analytic && evidence.Face(i).Normal.Y >= cos).ToHashSet();
        var upper = Component(evidence, [sourceFace], walkable);
        var landing = Component(evidence, [targetFace], walkable);
        if (upper.Count == 0 || landing.Count == 0) return (null, false);
        var steepFaces = faces.Where(i => evidence.Face(i).Analytic && evidence.Face(i).Normal.Y > 0 &&
            evidence.Face(i).Normal.Y < cos && (double)evidence.Face(i).Normal.X * (to.X - (double)from.X) +
                (double)evidence.Face(i).Normal.Z * (to.Z - (double)from.Z) > 0).ToHashSet();
        var seeds = steepFaces.Where(i => evidence.Joins(i).ToArray().Any(upper.Contains)).ToArray();
        if (seeds.Length == 0) return (null, false);
        var chain = Component(evidence, [seeds[0]], steepFaces);
        if (seeds.Any(i => !chain.Contains(i))) return (null, true);
        if (!chain.Any(i => evidence.Joins(i).ToArray().Any(landing.Contains))) return (null, false);
        return (new(upper, chain, landing), false);
    }

    internal bool TryFace(in ContactSupportEvidence support, out int index)
    {
        index = -1;
        if (support.Feature is not { } feature || !feature.IsValid || !support.Binding.IsValid ||
            support.Binding.Owner.WorldId != feature.Owner.WorldId || !TryName(feature, out index)) return false;
        var face = _evidence.Face(index);
        if (!face.Analytic || face.CanonicalOwner != feature.Owner || face.Points.Length != 3) return false;
        // Drifted points are packed copies, so live authored vertices meet the retained authored triangle.
        if (face.Installed is { } installed) return DescentAnalyticIdentity.SameVertices(installed.Authored, feature);
        return Contains(feature.A) && Contains(feature.B) && Contains(feature.C);
        bool Contains(Vector3 p)
        {
            foreach (var q in face.Points) if (q.X == p.X && q.Y == p.Y && q.Z == p.Z) return true;
            return false;
        }
    }

    // The source of a face ends in a digest over the ground of a whole world, which a record cannot know.
    bool TryName(in MovementSurfaceFeature feature, out int index) => _recorded is null
        ? _keys.TryGetValue(feature.Key, out index)
        : _recorded.TryGetValue((feature.Key.Address, feature.Key.Part, feature.Owner), out index);

    /// <summary>Every face that the live shapes have to show again, and what it is to this drop.</summary>
    internal IEnumerable<(DescentFace Face, khaoz_nav_face_set Sets)> FaceSets()
    {
        var faces = new SortedSet<int>(_way);
        foreach (int way in _way)
            foreach (int member in _evidence.SolidInterval(way).Members) faces.Add(member);
        foreach (int face in faces)
        {
            khaoz_nav_face_set sets = 0;
            if (_way.Contains(face)) sets |= khaoz_nav_face_set.KHAOZ_NAV_FACE_ON_WAY;
            if (_upper.Contains(face)) sets |= khaoz_nav_face_set.KHAOZ_NAV_FACE_UPPER;
            if (_steep.Contains(face)) sets |= khaoz_nav_face_set.KHAOZ_NAV_FACE_STEEP;
            if (_landing.Contains(face)) sets |= khaoz_nav_face_set.KHAOZ_NAV_FACE_LANDING;
            if (_sourceCell.Contains(face)) sets |= khaoz_nav_face_set.KHAOZ_NAV_FACE_SOURCE;
            if (_targetCell.Contains(face)) sets |= khaoz_nav_face_set.KHAOZ_NAV_FACE_TARGET;
            yield return (_evidence.Face(face), sets);
        }
    }

    /// <summary>Whether a column lies within the radius of a steep face.</summary>
    internal bool InBand(int x, int z) => Ground.InBand(x, z);

    internal bool Upper(int face) => _upper.Contains(face);
    internal bool Steep(int face) => _steep.Contains(face);
    internal bool Source(int face) => _sourceCell.Contains(face);
    internal bool Landing(int face, Vector3 feet) =>
        _landing.Contains(face) && Corridor.Contains(feet) && Ground.MayLand(feet);
    internal bool Terminal(int face, Vector3 feet) => _targetCell.Contains(face) && Ground.AtTarget(feet) &&
        Ground.Accepts(feet) && GroundTraversalProbe.Near(feet, To);

    bool TargetInBand(ContactTerrainProfileEvidence sources, NavSpace space, MoveTuning tuning, float allowance)
    {
        int x = _link.ToX - _link.FromX, z = _link.ToZ - _link.FromZ;
        int distance = Math.Max(Math.Abs(x), Math.Abs(z)), dx = Math.Sign(x), dz = Math.Sign(z);
        if (distance == 0 || x != dx * distance || z != dz * distance) return false;
        int direction = Enumerable.Range(0, 8).Single(i => NavTraversalLayer.NeighborX(i) == dx && NavTraversalLayer.NeighborZ(i) == dz);
        if (distance > _fringe!.Reach(_link.FromX, _link.FromZ, direction)) return false;
        for (int d = 1; d <= distance; d++)
            for (int layer = 0; layer < space.Layers.Count; layer++)
            {
                int nx = _link.FromX + dx * d, nz = _link.FromZ + dz * d;
                if (!sources.TryGet(layer, nx, nz, out _)) continue;
                double drop = (double)From.Y - space.Layers[layer].RestingHeightAt(nx, nz)!.Value;
                if (Math.Abs(drop) <= tuning.StepHeight || d < distance && drop > tuning.StepHeight && drop <= allowance)
                    return false;
            }
        return true;
    }

    static HashSet<int> Component(PhysicsNavDescentEvidence evidence, IEnumerable<int> seeds, HashSet<int> allowed)
    {
        var result = seeds.Where(allowed.Contains).ToHashSet();
        var queue = new Queue<int>(result);
        while (queue.TryDequeue(out int next))
            foreach (int joined in evidence.Joins(next))
                if (allowed.Contains(joined) && result.Add(joined)) queue.Enqueue(joined);
        return result;
    }
    static NavColumnRange ProjectedRange(PhysicsNavDescentEvidence evidence, MoveTuning tuning, Vector3 from, Vector3 to)
    {
        var o = evidence.Options;
        double radius = 2d * tuning.CapsuleRadius;
        int Cell(double p, float origin, int count) => (int)Math.Clamp(Math.Floor((p - origin) / o.CellSize), 0, count - 1);
        return new(Cell(Math.Min(from.X, to.X) - radius, o.MinX, evidence.Width), Cell(Math.Max(from.X, to.X) + radius, o.MinX, evidence.Width),
            Cell(Math.Min(from.Z, to.Z) - radius, o.MinZ, evidence.Height), Cell(Math.Max(from.Z, to.Z) + radius, o.MinZ, evidence.Height));
    }

    static HashSet<int> ProjectedFaces(PhysicsNavDescentEvidence evidence, MoveTuning tuning, Vector3 from, Vector3 to,
        bool excludeStrips = false)
    {
        var o = evidence.Options;
        double radius = 2d * tuning.CapsuleRadius;
        var (x0, x1, z0, z1) = ProjectedRange(evidence, tuning, from, to);
        var result = new HashSet<int>();
        for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++)
        {
            double left = o.MinX + x * (double)o.CellSize, bottom = o.MinZ + z * (double)o.CellSize;
            if (!NavFootprintGeometry.Touches(from, to, left, bottom, o.CellSize, radius)) continue;
            foreach (var face in evidence.Column(x, z))
            {
                if (excludeStrips && (result.Contains(face.Face) ||
                    DescentColumnOverlap.IsStrip(evidence.Face(face.Face), left, bottom, o.CellSize))) continue;
                result.Add(face.Face);
            }
        }
        return result;
    }
}
