using System;
using System.Collections.Generic;
using KhaozEngine.Render3D;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldView
{
    const int MaxSynchronousCertificationReplacements = 3;
    readonly List<(RegionCoord Region, int Plane)> _frameWaterDependents = new();

    int WaitingWaterCertificationCount()
    {
        int count = 0;
        foreach (PendingCertification pending in _waterCertifications.Values)
            if (pending.Job == 0) count++;
        return count;
    }

    static bool IsWaterCertification(TileWorldBuildKey key) =>
        key.Kind is TileWorldBuildKind.WaterCertification or TileWorldBuildKind.CoarseWaterCertification;

    static bool SelectedForWaterSettle(TileWorldBuildKey key, IReadOnlySet<RegionCoord>? regions) =>
        regions is null || (key.Kind == TileWorldBuildKind.WaterCertification && regions.Contains(key.Region));

    bool HasPendingProfileGround(RegionCoord region, int plane, bool currentDisplacement = false)
    {
        if (!_loaded.TryGetValue(region, out RegionHandles? handles) || !handles.ProfileManaged) return false;
        if (!currentDisplacement && _dirty.Contains((region, plane))) return true;
        var full = GroundKey(region, plane, TileWorldBuildKind.FullGround);
        var coarse = GroundKey(region, plane, TileWorldBuildKind.CoarseGround);
        return IsPending(full, handles.FullGroundGenerations[plane]) || IsPending(coarse, handles.CoarseGroundGenerations[plane]);

        bool IsPending(TileWorldBuildKey key, long generation)
        {
            if (_waterCertifications.TryGetValue(CertificationKey(key), out PendingCertification? pending) &&
                (!currentDisplacement || DisplacementCurrent(pending.Water))) return true;
            return _pendingWater.TryGetValue(key, out var water) && _profileBuilds.IsTracked(key, generation) &&
                (!currentDisplacement || DisplacementCurrent(water.Water));
        }
    }

    RegionCoord? FindPendingRefreshSource((RegionCoord Region, int Plane) water,
        WaterPlane[] planes, float padding)
    {
        if (_waterCertifications.Count == 0 && _pendingWater.Count == 0 && _dirty.Count == 0) return null;
        return TileWaterTrianglePreparation.FindSourceInReach(planes, padding, _doc.TileSize,
            region => region != water.Region && HasPendingProfileGround(region, water.Plane));
    }

    bool CanApplyProfileBuild(TileWorldBuildKey key) => !IsWaterCertification(key) ||
        (!_usedWaterPublicationStep && _waterCertifications.TryGetValue(key, out PendingCertification? pending) &&
            !HasOlderOverlap(pending, regions: null));

    bool WouldOvertakeInDraw(RegionCoord region, int plane)
    {
        foreach (PendingCertification pending in _waterCertifications.Values)
        {
            if (pending.Group is not { } group || pending.SynchronousReplacements < MaxSynchronousCertificationReplacements - 1)
                continue;
            if (TileWaterPublicationOverlap.Touches(group, region, plane)) return true;
            _frameWaterDependents.Clear();
            _publication.CollectDependents((region, plane), _frameWaterDependents);
            foreach (var dependent in _frameWaterDependents)
                if (TileWaterPublicationOverlap.Touches(group, dependent.Region, dependent.Plane)) return true;
        }
        return false;
    }

    bool HasOlderOverlap(PendingCertification pending, IReadOnlySet<RegionCoord>? regions)
    {
        foreach (var (key, earlier) in _waterCertifications)
            if (earlier.Age < pending.Age && SelectedForWaterSettle(key, regions) &&
                (earlier.Group is null || TileWaterPublicationOverlap.Overlap(earlier.Group, pending.Group!)))
                return true;
        return false;
    }

    bool AdvanceWaterCertification(IReadOnlySet<RegionCoord>? regions = null, bool settle = false)
    {
        TileWorldBuildKey key = default;
        PendingCertification? pending = null;
        foreach (var (candidateKey, candidate) in _waterCertifications)
        {
            if (!SelectedForWaterSettle(candidateKey, regions) || (!settle && candidate.Job != 0) ||
                (pending is not null && candidate.Age > pending.Age) ||
                (candidate.Group is not null && HasOlderOverlap(candidate, regions))) continue;
            key = candidateKey;
            pending = candidate;
        }
        if (pending is null) return false;
        if (!GroundRequestCurrent(key, pending, out _))
        {
            CancelWaterCertification(key);
            return true;
        }
        if (pending.Job != 0)
        {
            if (!_profileBuilds.IsTracked(key, pending.Job))
            {
                CancelWaterCertification(key);
                return true;
            }
            try { _profileBuilds.PrimeCertification(key); }
            finally { RetireWaterCertifications(); }
            return true;
        }
        if (pending.NeedsCapture || !CertificationCurrent(key, pending, reads: null))
        {
            if (!CaptureCertification(key, pending)) return true;
        }
        if (!HasOlderOverlap(pending, regions)) DispatchCertification(key, pending, settle);
        return true;
    }

    void AdvanceAfterSynchronousGround(ReadOnlySpan<TileWaterPublication.Group?> changes, bool allowSettlement = true)
    {
        if (_waterCertifications.Count == 0) return;
        var overtaken = new List<(TileWorldBuildKey Key, PendingCertification Pending)>();
        foreach (var (key, pending) in _waterCertifications)
        {
            if (pending.Group is not { } group || _waterSettle?.Selects(key) == true) continue;
            foreach (TileWaterPublication.Group? changed in changes)
            {
                if (changed is null || !TileWaterPublicationOverlap.ChangesInputsOf(changed, group)) continue;
                if (++pending.SynchronousReplacements >= MaxSynchronousCertificationReplacements && allowSettlement && !pending.Applying)
                    overtaken.Add((key, pending));
                break;
            }
        }
        overtaken.Sort((left, right) => left.Pending.Age.CompareTo(right.Pending.Age));
        foreach (var (key, pending) in overtaken) SettleOvertakenCertification(key, pending);
    }

    void SettleOvertakenCertification(TileWorldBuildKey key, PendingCertification pending)
    {
        if (!GroundRequestCurrent(key, pending, out _)) return;
        if (_dirty.Contains((key.Region, key.Plane)))
        {
            CancelWaterCertification(key);
            return;
        }

        WaterSettle? previous = _waterSettle;
        _waterSettle = new WaterSettle(regions: null, selectedPrime: false, forced: key);
        try
        {
            while (GroundRequestCurrent(key, pending, out _))
            {
                _profileBuilds.Cancel(key);
                TileGroundLod lod = key.Kind == TileWorldBuildKind.WaterCertification ? TileGroundLod.Full : TileGroundLod.Coarse4;
                TileWaterPreparation water = CaptureWater(key.Region, key.Plane);
                TileGroundCpuBuild ground = TileGroundCpuBuild.Build(_doc, _catalogs, key.Region, key.Plane, lod, _mesher,
                    GroundSurfaceRequested);
                pending = new PendingCertification(pending.Age, pending.GroundGeneration, ground, water);
                _waterCertifications[key] = pending;
                if (!CaptureCertification(key, pending)) continue;
                SettleOlderOverlaps(pending);
                if (GroundRequestCurrent(key, pending, out _) && !CertificationCurrent(key, pending, reads: null))
                {
                    _waterSettle.Reject(key);
                    continue;
                }
                if (GroundRequestCurrent(key, pending, out _)) DispatchCertification(key, pending, settle: true);
            }
        }
        finally { _waterSettle = previous; }
    }

    void SettleOlderOverlaps(PendingCertification pending)
    {
        var older = new List<(TileWorldBuildKey Key, PendingCertification Pending)>();
        foreach (var (key, earlier) in _waterCertifications)
            if (earlier.Age < pending.Age && !earlier.Applying) older.Add((key, earlier));
        older.Sort((left, right) => left.Pending.Age.CompareTo(right.Pending.Age));
        foreach (var (key, earlier) in older)
        {
            if (!GroundRequestCurrent(key, earlier, out _)) continue;
            if (earlier.Group is null && !CaptureCertification(key, earlier)) continue;
            if (TileWaterPublicationOverlap.Overlap(earlier.Group!, pending.Group!)) SettleOvertakenCertification(key, earlier);
        }
    }
}
