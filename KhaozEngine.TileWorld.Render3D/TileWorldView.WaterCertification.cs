using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

internal sealed record TileWaterCertificationInput(TileWaterTrianglePreparation.Request[] Requests, Action? OnProof) : TileProfileBuildInput
{
    internal TileWaterCertificationOutput Build()
    {
        var outcomes = new TileWaterTriangleOutcome[Requests.Length];
        for (int i = 0; i < outcomes.Length; i++) outcomes[i] = Requests[i].Certify(OnProof);
        return new(outcomes);
    }
}

internal sealed record TileWaterCertificationOutput(TileWaterTriangleOutcome[] Outcomes) : TileProfileBuildOutput;

public sealed partial class TileWorldView
{
    sealed class PendingCertification(long age, long groundGeneration, TileGroundCpuBuild ground, TileWaterPreparation water)
    {
        internal long Age { get; } = age;
        internal long GroundGeneration { get; } = groundGeneration;
        internal TileGroundCpuBuild Ground { get; } = ground;
        internal TileWaterPreparation Water { get; } = water;
        internal TileWaterPublication.Group? Group { get; set; }
        internal bool NeedsCapture { get; set; } = true;
        internal TileGroundSurfaceSnapshot? PreviousSurface { get; set; }
        internal long Job { get; set; }
        internal int SynchronousReplacements { get; set; }
        internal bool Applying { get; set; }
    }

    readonly Dictionary<TileWorldBuildKey, PendingCertification> _waterCertifications = new();
    bool _usedWaterPublicationStep;

    internal Action? OnWaterProof { set => _publication.OnProof = value; }
    internal Action<TileWaterPublicationPhase, long, int>? WaterPhaseMeasured { get; set; }

    static TileWorldBuildKey CertificationKey(TileWorldBuildKey ground) => ground with
    {
        Kind = ground.Kind == TileWorldBuildKind.FullGround
            ? TileWorldBuildKind.WaterCertification
            : TileWorldBuildKind.CoarseWaterCertification,
    };

    void StartWaterCertification(TileWorldBuildKey key, long groundGeneration, TileGroundCpuBuild ground,
        TileWaterPreparation water)
    {
        _waterCertifications[key] = new(NextProfileGeneration(), groundGeneration, ground, water);
        _publication.SweepDue = true;
    }

    bool CaptureCertification(TileWorldBuildKey key, PendingCertification pending)
    {
        var reads = new TileGroundReadValidation();
        using var measure = new TileWaterPhaseMeasurement(WaterPhaseMeasured, TileWaterPublicationPhase.Capture, reads);
        TileGroundSurfaceSnapshot? candidate = pending.Ground.Surface;
        if (!GroundStampCurrent(candidate, pending.Water) ||
            candidate?.SourceWitness.IsCurrent(_doc, _catalogs, _mesher, reads) == false)
        {
            if (_waterSettle?.Forces(key) != true)
            {
                CancelWaterCertification(key);
                Queue(key.Region, key.Plane);
            }
            _waterSettle?.Reject(key);
            return false;
        }
        pending.PreviousSurface = AcceptedGroundSurface(key.Region, key.Plane);
        pending.Group = _publication.Capture(key.Region, key.Plane, changesSource: true, candidate, pending.Water,
            _acceptedSurface, WaterSources with { Reads = reads }, WaterInputsCurrent, CaptureWater);
        pending.Group.Ground = pending.Ground;
        pending.NeedsCapture = false;
        _publication.SweepDue = true;
        return true;
    }

    void DispatchCertification(TileWorldBuildKey key, PendingCertification pending, bool settle)
    {
        TileWaterPublication.Group group = pending.Group!;
        var requests = new TileWaterTrianglePreparation.Request[group.Members.Count];
        bool needsWorker = false;
        for (int i = 0; i < requests.Length; i++)
        {
            requests[i] = group.Members[i].Request;
            needsWorker |= requests[i].NeedsWorker;
        }
        var input = new TileWaterCertificationInput(requests, _publication.OnProof);
        pending.Job = NextProfileGeneration();
        if (settle)
        {
            ApplyWaterCertification(key, pending.Job, input.Build());
            return;
        }
        if (needsWorker)
            _profileBuilds.Request(new TileWorldBuildRequest<TileProfileBuildInput>(key, pending.Job, input));
        else
            _profileBuilds.Ready(new TileWorldBuildResult<TileProfileBuildOutput>(key, pending.Job, input.Build()));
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

    bool CertificationCurrent(TileWorldBuildKey key, PendingCertification pending, TileGroundReadValidation? reads)
    {
        TileWaterPublication.Group group = pending.Group!;
        TileGroundSurfaceSnapshot? candidate = pending.Ground.Surface;
        return GroundRequestCurrent(key, pending, out RegionHandles? handles) &&
            ReferenceEquals(handles!.Surfaces[key.Plane], pending.PreviousSurface) &&
            GroundStampCurrent(candidate, pending.Water) &&
            _publication.Validation.IsGroupCurrent(group, WaterInputsCurrent, WaterSources with { Reads = reads },
                compareValues: reads is not null);
    }

    void ApplyWaterCertification(TileWorldBuildKey key, long generation, TileWaterCertificationOutput result)
    {
        if (!_waterCertifications.TryGetValue(key, out PendingCertification? pending) || pending.Job != generation)
            return;
        TileWaterPublication.Group group = pending.Group!;
        _usedWaterPublicationStep = true;
        pending.Applying = true;
        bool committed = false;
        bool recapture = false;
        bool rebuild = false;
        using var publication = EnterPublication();
        try
        {
            if (CertificationCurrent(key, pending, reads: null))
            {
                UploadCertification(group, result);
                if (CheckCertification(key, pending, out rebuild))
                {
                    committed = true;
                    CommitGround(_loaded[key.Region], group);
                }
                else DiscardGround(group);
            }
            if (!committed && GroundRequestCurrent(key, pending, out _))
            {
                if (rebuild && _waterSettle?.Forces(key) != true) Queue(key.Region, key.Plane);
                else recapture = true;
                _waterSettle?.Reject(key);
            }
        }
        catch
        {
            if (!committed) DiscardGround(group);
            throw;
        }
        finally
        {
            pending.Applying = false;
            if (recapture)
            {
                pending.Job = 0;
                pending.NeedsCapture = true;
            }
            else if (_waterCertifications.TryGetValue(key, out PendingCertification? current) && ReferenceEquals(current, pending))
                _waterCertifications.Remove(key);
            _publication.SweepDue = true;
        }
        if (committed && _waterSettle?.IsPrime == true) AdvanceAfterSynchronousGround([group]);
        if (recapture && pending.SynchronousReplacements >= MaxSynchronousCertificationReplacements)
            SettleOvertakenCertification(key, pending);
    }

    void UploadCertification(TileWaterPublication.Group group, TileWaterCertificationOutput result)
    {
        using var measure = new TileWaterPhaseMeasurement(WaterPhaseMeasured, TileWaterPublicationPhase.Upload);
        for (int i = 0; i < result.Outcomes.Length; i++) group.Members[i].Outcome = result.Outcomes[i];
        _publication.Upload(group);
        TileGroundCpuBuild ground = group.Ground!;
        group.Mesh = ground.Mesh is null ? null : _scene.LoadMesh(ground.Mesh, _material);
        foreach (TileWaterPublication.Member member in group.Members) member.Staged?.SetLook(_options.WaterLook);
        ResolveWaterDisplacement();
    }

    bool CheckCertification(TileWorldBuildKey key, PendingCertification pending, out bool rebuild)
    {
        var reads = new TileGroundReadValidation();
        using var measure = new TileWaterPhaseMeasurement(WaterPhaseMeasured, TileWaterPublicationPhase.Comparison, reads);
        rebuild = pending.Ground.Surface?.SourceWitness.IsCurrent(_doc, _catalogs, _mesher, reads) == false;
        return !rebuild && CertificationCurrent(key, pending, reads);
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
            if (!DisplacementCurrent(entry.Value.Water)) _pendingRetired.Add(entry.Key);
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
            if (!entry.Value.Applying && entry.Value.Job != 0 && !_profileBuilds.IsTracked(entry.Key, entry.Value.Job))
                _pendingRetired.Add(entry.Key);
        foreach (TileWorldBuildKey key in _pendingRetired)
            CancelWaterCertification(key);
        _pendingRetired.Clear();
    }

    IEnumerable<TileWaterSourceStamp> PendingCertificationStamps()
    {
        foreach (PendingCertification pending in _waterCertifications.Values)
        {
            yield return pending.Water.Stamp;
            if (pending.Group is not { } group) continue;
            foreach (TileWaterPublication.Member member in group.Members)
            {
                if (!member.Own) yield return member.Preparation.Stamp;
                foreach (TileWaterSourceStamp stamp in member.Request.Stamps()) yield return stamp;
            }
        }
    }

    long PendingCertificationSurfaceBytes()
    {
        long bytes = 0;
        foreach (PendingCertification pending in _waterCertifications.Values)
            bytes = checked(bytes + (pending.Ground.Surface?.RetainedBytes ?? 0));
        return bytes;
    }

    void PrimeProfileGround(RegionCoord focus, IReadOnlySet<RegionCoord>? regions)
    {
        WaterSettle? previous = _waterSettle;
        _waterSettle = new WaterSettle(regions);
        try
        {
            while (true)
            {
                if (regions is null) _profileBuilds.PrimeForCapture(focus, includeCertifications: false);
                else _profileBuilds.PrimeGameplay(focus, regions, includeCertifications: false);
                while (AdvanceWaterCertification(regions, settle: true)) { }
                if (!SubmitDirtyPrimeRebuilds(regions)) break;
            }
        }
        finally
        {
            _waterSettle = previous;
            RetireWaterCertifications();
            SweepWaterMetadata();
        }
    }
}
