using System;
using System.Collections.Generic;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldView
{
    readonly TileWaterDepthMode _waterDepthMode;
    readonly ITileWorldWaterTriangleOpticsScene? _opticsScene;
    readonly TileWaterPublication _publication;
    readonly TileWaterDrawnLook _look;
    readonly Dictionary<RegionCoord, HashSet<RegionCoord>> _waterSourceRefusals = new();
    // Refused proofs whose present field stayed. The same attempt is not repeated until one of its inputs changes.
    readonly Dictionary<(RegionCoord Region, int Plane), WaterAttempt> _waterAttempts = new();
    // Profile requests own their preparation stamps until the queue stops tracking that generation.
    readonly Dictionary<TileWorldBuildKey, (long Generation, TileWaterPreparation Water, bool Marked)> _pendingWater = new();
    readonly List<TileWorldBuildKey> _pendingRetired = new();
    readonly List<(RegionCoord Region, int Plane)> _waterReview = new();
    float _waterTileSize, _waterPlaneHeight;

    readonly record struct WaterAttempt(long Revision, float TileSize, float PlaneHeight, float Padding);

    /// <summary>Bounded refusal diagnostics for resident region-planes. The read-only snapshot changes
    /// only when a preparation refusal changes or is resolved.</summary>
    public IReadOnlyList<TileWaterOpticsFailure> WaterOpticsFailures => _publication.Failures;

    /// <summary>Retained optical source-snapshot bytes, resident and awaiting publication. Zero outside
    /// <see cref="TileWaterDepthMode.AuthoredBed"/>. Optical fields themselves are reported by the scene.</summary>
    public TileWaterOpticsSourceBytes WaterOpticsSourceBytes
    {
        get
        {
            long resident = 0;
            foreach (RegionHandles handles in _loaded.Values)
                foreach (TileGroundSurfaceSnapshot? surface in handles.Surfaces)
                    resident = checked(resident + (surface?.RetainedBytes ?? 0));
            return new TileWaterOpticsSourceBytes(resident,
                checked(_profileBuilds.ReadyBytes(PendingSurfaceBytes) + WaitingSurfaceBytes()));
        }
    }

    static long PendingSurfaceBytes(TileProfileBuildOutput output) =>
        output is TileGroundBuildOutput ground ? ground.Ground.Surface?.RetainedBytes ?? 0 : 0;

    internal TileWaterDependencyRegistry WaterRegistry => _publication.Registry;
    internal int WaterRefusalCount => _publication.Refused.Count;
    internal int WaterSourceRefusalCount => _waterSourceRefusals.Count;
    internal int PendingWaterCount => _pendingWater.Count + _changes.Count;

    /// <summary>The surface identities a resident field consumed, empty when none is resident.</summary>
    internal TileGroundSurfaceId[] WaterSourcesOf(RegionCoord region, int plane) =>
        _publication.Resident.TryGetValue((region, plane), out TileWaterGeneration? generation) ? generation.Sources : [];

    TileWaterSourceContext WaterSources => new(_doc, _catalogs, _mesher,
        GroundSurfaceRequested ? _publication.Registry : null, Waits: Waits);

    WaterAttempt AttemptAt(float padding) =>
        new(_publication.Registry.Revision, _doc.TileSize, _doc.PlaneHeight, padding);

    TileWaterOpticsFailure? LatchedRefusal((RegionCoord Region, int Plane) key) =>
        _waterAttempts.TryGetValue(key, out WaterAttempt attempt) && attempt == AttemptAt(_look.ProofPadding)
            ? _publication.FailureOf(key) : null;

    // The scene's padding refusal, mapped to its TileWorld kind. A reason without one reports
    // UncertifiedDisplacement.
    static TileWaterOpticsFailureKind UncertifiedKind(WaterOpticsSurfaceFailure reason) => reason switch
    {
        WaterOpticsSurfaceFailure.IncompleteCoverage => TileWaterOpticsFailureKind.IncompleteSurfaceCoverage,
        WaterOpticsSurfaceFailure.AmbiguousSurface => TileWaterOpticsFailureKind.AmbiguousSurface,
        WaterOpticsSurfaceFailure.CapacityExceeded => TileWaterOpticsFailureKind.SurfaceCapacityExceeded,
        WaterOpticsSurfaceFailure.UnrepresentableSurface => TileWaterOpticsFailureKind.UnrepresentableSurface,
        _ => TileWaterOpticsFailureKind.UncertifiedDisplacement,
    };

    // All disk materialization happens here, before terrain capture and body/rim collection. Mesh audits still
    // perform strict corner reads and refuse genuinely absent coverage. The neighbours are optics-only sources,
    // so an uncertified look reads none of them and a failed read never costs terrain: it is memoised, the
    // dependency stays known-unloaded, and the strict reads refuse any water that needs it, naming it.
    void EnsureWaterSources(RegionCoord region)
    {
        if (!GroundSurfaceRequested || !_look.Certified || _doc.Source is not { } source) return;
        double margin = Math.Ceiling((double)_look.ProofPadding / _doc.TileSize) + 1;
        if (!double.IsFinite(margin) || margin < 1 ||
            TileRegion.Size + 1 + 2 * margin > WaterOpticsTriangleField.MaxDimension)
            return;
        long minX = (long)region.OriginX - (long)margin;
        long minZ = (long)region.OriginZ - (long)margin;
        long maxX = (long)region.OriginX + TileRegion.Size + (long)margin;
        long maxZ = (long)region.OriginZ + TileRegion.Size + (long)margin;
        if (minX <= int.MinValue || minZ <= int.MinValue || maxX > int.MaxValue || maxZ > int.MaxValue) return;
        RegionCoord min = RegionCoord.Of((int)minX - 1, (int)minZ - 1);
        RegionCoord max = RegionCoord.Of((int)maxX, (int)maxZ);
        for (int z = min.Rz; z <= max.Rz; z++)
            for (int x = min.Rx; x <= max.Rx; x++)
            {
                var dependency = new RegionCoord(x, z);
                if (source.IsLoaded(dependency) || !source.IsKnown(dependency)) continue;
                // Requests sharing this unavailable dependency must not reopen it every flush. The memo is
                // owned by the regions that met it and released with the last of them or an availability change.
                if (_waterSourceRefusals.TryGetValue(dependency, out HashSet<RegionCoord>? owners))
                {
                    owners.Add(region);
                    continue;
                }
                try { source.EnsureLoaded(dependency); }
                catch (Exception error) when (error is TileWorldException or System.IO.IOException or UnauthorizedAccessException)
                {
                    _waterSourceRefusals[dependency] = new HashSet<RegionCoord> { region };
                    continue;
                }
                MarkRegionStreamed(dependency);
            }
    }

    void ReleaseWaterSourceRefusals(RegionCoord owner)
    {
        foreach (var entry in _waterSourceRefusals)
            if (entry.Value.Remove(owner) && entry.Value.Count == 0) _waterSourceRefusals.Remove(entry.Key);
    }

    TileWaterPreparation CaptureWater(RegionCoord region, int plane)
    {
        // Scene-depth water collects lazily at draw, per mesh, so its builds read no water at all.
        if (!GroundSurfaceRequested)
            return new TileWaterPreparation([], new TileWaterSourceStamp(_doc, [], null), 0f, _options.WaterLook);
        EnsureWaterSources(region);
        WaterCollections++;
        IReadOnlyList<WaterPlane> collected = TileWaterPlanes.Collect(_doc, _catalogs, region, plane, _look.Drawn);
        var planes = new WaterPlane[collected.Count];
        for (int i = 0; i < planes.Length; i++) planes[i] = collected[i];
        return AtPresentLook((region, plane), new TileWaterPreparation(planes, new TileWaterSourceStamp(_doc,
            WaterDependencies(region, plane, planes), _publication.Registry), _look.ProofPadding, _look.Drawn));
    }

    // A kept refusal suppresses only the field. The ground it belongs to still publishes.
    TileWaterPreparation AtPresentLook((RegionCoord Region, int Plane) key, TileWaterPreparation water)
    {
        if (water.Planes.Length == 0) return water;
        if (!_look.Certified)
            return water with
            {
                Padding = 0f,
                Uncertified = true,
                Refusal = new TileWaterOpticsFailure(key.Region, key.Plane, water.Planes[0].SurfaceY, UncertifiedKind(_look.Refusal)),
            };
        if (water.Uncertified || water.Padding != _look.ProofPadding) EnsureWaterSources(key.Region);
        return water with { Padding = _look.ProofPadding, Uncertified = false, Refusal = LatchedRefusal(key) };
    }

    TileWaterPreparation PrepareDependent((RegionCoord Region, int Plane) key)
    {
        TileWaterPreparation water = _publication.PreparationOf(key)!;
        return water.Stamp.IsCurrent(_doc, _publication.Registry) ? AtPresentLook(key, water) : CaptureWater(key.Region, key.Plane);
    }

    // Body and rim inputs. Bed sources are tracked by surface identity and witness instead. A body touching a
    // region border reads rim corners that neighbouring regions can own, including derived planes.
    IEnumerable<TileWaterOpticsDependency> WaterDependencies(RegionCoord region, int plane, WaterPlane[] planes)
    {
        yield return new TileWaterOpticsDependency(region, null);
        yield return new TileWaterOpticsDependency(region, plane);
        if (planes.Length == 0) yield break;
        bool west = false, east = false, north = false, south = false;
        float tileSize = _doc.TileSize;
        foreach (WaterPlane p in planes)
        {
            double x0 = ((double)p.CenterX - p.HalfExtentX) / tileSize, x1 = ((double)p.CenterX + p.HalfExtentX) / tileSize;
            double z0 = -((double)p.CenterZ + p.HalfExtentZ) / tileSize, z1 = -((double)p.CenterZ - p.HalfExtentZ) / tileSize;
            west |= x0 < region.OriginX + 0.5;
            east |= x1 > (double)region.OriginX + TileRegion.Size - 0.5;
            south |= z0 < region.OriginZ + 0.5;
            north |= z1 > (double)region.OriginZ + TileRegion.Size - 0.5;
        }
        for (int dz = south ? -1 : 0; dz <= (north ? 1 : 0); dz++)
            for (int dx = west ? -1 : 0; dx <= (east ? 1 : 0); dx++)
            {
                RegionCoord rim = region.Offset(dx, dz);
                if (rim != region) yield return new TileWaterOpticsDependency(rim, null);
                for (int q = 0; q <= plane; q++)
                    if (rim != region || q != plane) yield return new TileWaterOpticsDependency(rim, q);
            }
    }

    void WaterHeightChanged(RegionCoord region, int plane)
    {
        if (!GroundSurfaceRequested) return;
        _publication.Registry.Changed(new TileWaterOpticsDependency(region, plane));
        QueueStaleWater();
    }

    void WaterAvailabilityChanged(RegionCoord region)
    {
        if (!GroundSurfaceRequested) return;
        _publication.Registry.Changed(new TileWaterOpticsDependency(region, null));
        _waterSourceRefusals.Remove(region);
        QueueStaleWater();
    }

    // Water whose document inputs changed asks for its region. What is on the screen stays until that lands.
    void QueueStaleWater()
    {
        TileWaterDependencyRegistry registry = _publication.Registry;
        foreach (var (key, generation) in _publication.Resident)
            if (generation.QueuedAt != registry.Revision && IsStale(generation.Preparation, generation.Availability) &&
                QueueStale(key)) generation.QueuedAt = registry.Revision;
        foreach (var (key, refusal) in _publication.Refused)
            if (refusal.QueuedAt != registry.Revision && IsStale(refusal.Preparation, refusal.Availability) &&
                QueueStale(key)) refusal.QueuedAt = registry.Revision;

        bool IsStale(TileWaterPreparation water, TileWaterSourceStamp? availability) =>
            !water.Stamp.IsCurrent(_doc, registry) || availability?.IsCurrent(_doc, registry) == false;
    }

    // Ground that is already on its way with the present inputs answers the change by itself.
    bool QueueStale((RegionCoord Region, int Plane) key)
    {
        if (!_loaded.ContainsKey(key.Region) || GroundOnItsWay(key.Region, key.Plane, (water, _) => water.Stamp.IsCurrent(_doc, _publication.Registry))) return false;
        Queue(key.Region, key.Plane);
        return true;
    }

    // Runs at the start of every flush, because the look, the scene and the document scale change unannounced.
    void ReviewWater()
    {
        if (!GroundSurfaceRequested) return;
        if (_waterTileSize != _doc.TileSize || _waterPlaneHeight != _doc.PlaneHeight) RescaleWater();
        QueueStaleWater();
        _look.Update(_options.WaterLook, NarrowestProof(), retarget: _proof is not null);
        if (_look.Certified) AskForProofs();
        else RefuseAllWater();
        foreach (TileWaterGeneration generation in _publication.Resident.Values) generation.SetLook(_look.Drawn);
    }

    // The drawn ground moves with the scale, so nothing that was proven over it can stay.
    void RescaleWater()
    {
        _waterTileSize = _doc.TileSize;
        _waterPlaneHeight = _doc.PlaneHeight;
        _publication.Registry.SettingsChanged();
        foreach (RegionCoord region in _loaded.Keys)
            for (int plane = 0; plane < _planes; plane++)
            {
                CancelChange(region, plane);
                _publication.Withdraw((region, plane));
                Queue(region, plane);
            }
    }

    // A proof that already runs for new ground will be drawn too, so the look waits for it.
    float NarrowestProof()
    {
        float narrowest = float.PositiveInfinity;
        foreach (TileWaterGeneration generation in _publication.Resident.Values)
            if (generation.Planes.Length > 0) narrowest = MathF.Min(narrowest, generation.Preparation.Padding);
        foreach (TileWaterChange change in _changes.Values)
            if (change.Job != 0 && change.Ground is not null && change.NeedsProof) narrowest = MathF.Min(narrowest, change.Padding);
        return narrowest;
    }

    void RefuseAllWater()
    {
        _waterReview.Clear();
        foreach (var (key, generation) in _publication.Resident)
            if (generation.Planes.Length > 0) _waterReview.Add(key);
        TileWaterOpticsFailureKind kind = UncertifiedKind(_look.Refusal);
        foreach (var (key, refusal) in _publication.Refused)
            if (!refusal.Preparation.Uncertified || refusal.Failure.Kind != kind) _waterReview.Add(key);
        foreach (var key in _waterReview) _publication.Refuse(key, AtPresentLook(key, _publication.PreparationOf(key)!));
    }

    // Every field and refusal that was not proven for the asked wave width gets its own change over the drawn ground.
    void AskForProofs()
    {
        _waterReview.Clear();
        foreach (var key in _publication.Resident.Keys)
            if (AsksForProof(key)) _waterReview.Add(key);
        foreach (var key in _publication.Refused.Keys)
            if (AsksForProof(key)) _waterReview.Add(key);
        if (_proof is not null)
        {
            FinishLook();
            return;
        }
        foreach (var key in _waterReview)
            if (!Waits(key.Region, key.Plane) && !_changes.ContainsKey(key)) _changes[key] = NewChange(key, null, _publication.PreparationOf(key)!);
    }

    bool AsksForProof((RegionCoord Region, int Plane) key)
    {
        if (!_look.Certified) return false;
        if (_publication.Resident.TryGetValue(key, out TileWaterGeneration? generation))
            return generation.Planes.Length > 0 && (_look.Target is { } target
                ? generation.Preparation.Padding < target
                : generation.Preparation.Padding != _look.Padding && LatchedRefusal(key) is null);
        return _publication.Refused.TryGetValue(key, out TileWaterRefusal? refusal) &&
            (refusal.Preparation.Uncertified || refusal.Preparation.Padding != _look.ProofPadding ||
                (refusal.Preparation.Refusal is not null && LatchedRefusal(key) is null));
    }

    void SweepWaterMetadata()
    {
        if (!GroundSurfaceRequested) return;
        _pendingRetired.Clear();
        foreach (var entry in _pendingWater)
            if (!_profileBuilds.IsTracked(entry.Key, entry.Value.Generation)) _pendingRetired.Add(entry.Key);
        foreach (TileWorldBuildKey key in _pendingRetired) _pendingWater.Remove(key);
        if (_pendingRetired.Count > 0) _publication.SweepDue = true;
        _pendingRetired.Clear();
        if (!_publication.SweepDue) return;
        _publication.Sweep(PendingStamps());
    }

    IEnumerable<TileWaterSourceStamp> PendingStamps()
    {
        foreach (var entry in _pendingWater) yield return entry.Value.Water.Stamp;
        foreach (TileWaterChange change in _changes.Values)
        {
            yield return change.Water.Stamp;
            foreach (TileWaterChange.Member member in change.Members)
            {
                yield return member.Preparation.Stamp;
                foreach (TileWaterSourceStamp stamp in member.Captured.Stamps()) yield return stamp;
            }
        }
    }

    void TrackPendingWater(TileWorldBuildKey key, long generation, TileWaterPreparation water, bool marked)
    {
        if (!GroundSurfaceRequested) return;
        _pendingWater[key] = (generation, water, marked);
        _publication.SweepDue = true;
    }
}
