using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed record TileWaterCertificationInput(TileWaterTrianglePreparation.Request[] Requests) : TileProfileBuildInput
{
    internal TileWaterCertificationOutput Build()
    {
        var outcomes = new TileWaterTriangleOutcome[Requests.Length];
        for (int i = 0; i < outcomes.Length; i++) outcomes[i] = Requests[i].Certify();
        return new(outcomes);
    }
}

internal sealed record TileWaterCertificationOutput(TileWaterTriangleOutcome[] Outcomes) : TileProfileBuildOutput;

public sealed partial class TileWorldView
{
    sealed record PendingCertification(long Generation, long GroundGeneration, TileWaterPublication.Group Group,
        TileGroundSurfaceSnapshot? PreviousSurface);

    readonly Dictionary<TileWorldBuildKey, PendingCertification> _waterCertifications = new();

    static TileWorldBuildKey CertificationKey(TileWorldBuildKey ground) => ground with
    {
        Kind = ground.Kind == TileWorldBuildKind.FullGround
            ? TileWorldBuildKind.WaterCertification
            : TileWorldBuildKind.CoarseWaterCertification,
    };

    void StartWaterCertification(TileWorldBuildKey key, long groundGeneration, TileGroundCpuBuild ground,
        TileWaterPreparation water)
    {
        RegionCoord region = key.Region;
        int plane = key.Plane;
        if (!GroundInputsCurrent(ground.Surface, water))
        {
            Queue(region, plane);
            return;
        }

        TileGroundSurfaceSnapshot? previous = AcceptedGroundSurface(region, plane);
        TileWaterPublication.Group group = _publication.Capture(region, plane, changesSource: true, ground.Surface,
            water, _acceptedSurface, WaterSources, WaterInputsCurrent, CaptureWater);
        group.Ground = ground;
        var pending = new PendingCertification(NextProfileGeneration(), groundGeneration, group, previous);
        var requests = new TileWaterTrianglePreparation.Request[group.Members.Count];
        bool needsWorker = false;
        for (int i = 0; i < requests.Length; i++)
        {
            requests[i] = group.Members[i].Request;
            needsWorker |= requests[i].NeedsWorker;
        }
        var input = new TileWaterCertificationInput(requests);
        _waterCertifications[key] = pending;
        _publication.SweepDue = true;
        if (needsWorker)
        {
            _profileBuilds.Request(new TileWorldBuildRequest<TileProfileBuildInput>(key, pending.Generation, input));
            return;
        }

        ApplyWaterCertification(key, pending.Generation, input.Build());
    }

    bool GroundRequestCurrent(TileWorldBuildKey key, PendingCertification pending, out RegionHandles? handles)
    {
        if (!_loaded.TryGetValue(key.Region, out handles) ||
            !_waterCertifications.TryGetValue(key, out PendingCertification? current) || !ReferenceEquals(current, pending))
            return false;
        return key.Kind == TileWorldBuildKind.WaterCertification
            ? handles.Residency == TileRegionResidencyState.Gameplay &&
                handles.FullGroundGenerations[key.Plane] == pending.GroundGeneration
            : handles.CoarseGroundGenerations[key.Plane] == pending.GroundGeneration;
    }

    bool CertificationCurrent(TileWorldBuildKey key, PendingCertification pending)
    {
        TileWaterPublication.Group group = pending.Group;
        return GroundRequestCurrent(key, pending, out RegionHandles? handles) &&
            ReferenceEquals(handles!.Surfaces[key.Plane], pending.PreviousSurface) &&
            GroundInputsCurrent(group.Ground!.Surface, group.Members[0].Preparation) &&
            _publication.Validation.IsGroupCurrent(group, WaterInputsCurrent, WaterSources, group.Ground.Surface);
    }

    void ApplyWaterCertification(TileWorldBuildKey key, long generation, TileWaterCertificationOutput result)
    {
        if (!_waterCertifications.TryGetValue(key, out PendingCertification? pending) || pending.Generation != generation)
            return;
        TileWaterPublication.Group group = pending.Group;
        bool committed = false;
        try
        {
            if (CertificationCurrent(key, pending))
            {
                for (int i = 0; i < result.Outcomes.Length; i++) group.Members[i].Outcome = result.Outcomes[i];
                _publication.Upload(group);
                TileGroundCpuBuild ground = group.Ground!;
                group.Mesh = ground.Mesh is null ? null : _scene.LoadMesh(ground.Mesh, _material);
                foreach (TileWaterPublication.Member member in group.Members) member.Staged?.SetLook(_options.WaterLook);
                ResolveWaterDisplacement();
                if (CertificationCurrent(key, pending))
                {
                    committed = true;
                    CommitGround(_loaded[key.Region], group);
                    return;
                }
                DiscardGround(group);
            }

            if (GroundRequestCurrent(key, pending, out _))
                StartWaterCertification(key, pending.GroundGeneration, group.Ground!,
                    group.Members[0].Preparation);
        }
        catch
        {
            if (!committed) DiscardGround(group);
            throw;
        }
        finally
        {
            if (_waterCertifications.TryGetValue(key, out PendingCertification? current) && ReferenceEquals(current, pending))
                _waterCertifications.Remove(key);
            _publication.SweepDue = true;
        }
    }

    void CancelWaterCertifications(RegionCoord region, int plane)
    {
        CancelWaterCertification(new TileWorldBuildKey(region, plane, TileWorldBuildKind.WaterCertification));
        CancelWaterCertification(new TileWorldBuildKey(region, plane, TileWorldBuildKind.CoarseWaterCertification));
    }

    void CancelWaterCertification(TileWorldBuildKey key)
    {
        if (!_waterCertifications.Remove(key)) return;
        _profileBuilds.Cancel(key);
        _publication.SweepDue = true;
    }

    void SupersedeObsoleteDisplacementCertifications()
    {
        _pendingRetired.Clear();
        foreach (var entry in _waterCertifications)
            if (!DisplacementCurrent(entry.Value.Group.Members[0].Preparation)) _pendingRetired.Add(entry.Key);
        foreach (TileWorldBuildKey key in _pendingRetired)
        {
            CancelWaterCertification(key);
            Queue(key.Region, key.Plane);
        }
        _pendingRetired.Clear();
    }

    void RetireWaterCertifications()
    {
        _pendingRetired.Clear();
        foreach (var entry in _waterCertifications)
            if (!_profileBuilds.IsTracked(entry.Key, entry.Value.Generation)) _pendingRetired.Add(entry.Key);
        foreach (TileWorldBuildKey key in _pendingRetired)
            CancelWaterCertification(key);
        _pendingRetired.Clear();
    }

    IEnumerable<TileWaterSourceStamp> PendingCertificationStamps()
    {
        foreach (PendingCertification pending in _waterCertifications.Values)
            foreach (TileWaterPublication.Member member in pending.Group.Members)
            {
                yield return member.Preparation.Stamp;
                foreach (TileWaterSourceStamp stamp in member.Request.Stamps()) yield return stamp;
            }
    }

    long PendingCertificationSurfaceBytes()
    {
        long bytes = 0;
        foreach (PendingCertification pending in _waterCertifications.Values)
            bytes = checked(bytes + (pending.Group.Ground!.Surface?.RetainedBytes ?? 0));
        return bytes;
    }

    void PrimeProfileGround(RegionCoord focus, IReadOnlySet<RegionCoord>? regions)
    {
        try
        {
            if (regions is null) _profileBuilds.PrimeForCapture(focus);
            else _profileBuilds.PrimeGameplay(focus, regions);
        }
        finally
        {
            RetireWaterCertifications();
            SweepWaterMetadata();
        }
    }
}
