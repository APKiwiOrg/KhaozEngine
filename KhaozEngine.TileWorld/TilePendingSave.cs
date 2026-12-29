using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace KhaozEngine.TileWorld;

internal interface ITileSaveBackend
{
    TilePreparedSave Prepare(TileSaveLock lease, TileSaveDestination destination, TileVersionHold version,
        RegionCoord[] changed, bool create);
}

internal abstract class TilePreparedSave : IDisposable
{
    protected bool RetainedPrevious { get; private set; }
    protected bool RetainedNext { get; private set; }

    internal abstract TileSavedManifest Previous { get; }
    internal abstract TileSavedManifest Next { get; }
    internal abstract IReadOnlyDictionary<RegionCoord, string> ResidentHashes { get; }
    internal abstract TileWorldSaveOutcome Commit();
    internal abstract void ThrowFailure();
    public abstract void Dispose();

    internal void RetainSnapshots(bool previous)
    {
        RetainedPrevious = previous;
        RetainedNext = true;
    }
}

internal sealed class TilePendingSave : IDisposable
{
    private const bool UseVersionWriter = false;
    private static readonly AsyncLocal<bool> TestVersionWriter = new();
    internal static ITileSaveBackend? Backend =>
        UseVersionWriter || TestVersionWriter.Value ? TileNativeVersionSave.Instance : null;

    internal static void WithVersionWriterForTests(Action run)
    {
        bool previous = TestVersionWriter.Value;
        TestVersionWriter.Value = true;
        try { run(); }
        finally { TestVersionWriter.Value = previous; }
    }

    private readonly TileWorldDocument _doc;
    private readonly TilePreparedSave _plan;
    private readonly TileSaveDestination _destination;
    private readonly TileSaveState _committed, _uncertain;
    private readonly TileWorldSource.PreparedIndex? _index;
    private readonly ulong _regionMembershipVersion;
    private readonly TileRegion[] _covered;
    private readonly TileSaveLock _lease;
    private readonly bool _create;
    private readonly TileSavedContent? _content;
    private bool _spent;
    private Exception? _missingReply;

    private TilePendingSave(TileWorldDocument doc, TileSaveLock lease, TileSaveDestination destination,
        TilePreparedSave plan, ulong at, bool create)
    {
        _doc = doc;
        _lease = lease;
        _plan = plan;
        _destination = destination;
        _create = create;
        _regionMembershipVersion = doc.RegionMembershipVersion;
        var manifest = plan.Next.Rows?.Manifest ?? throw new InvalidDataException("The save plan has no next manifest.");
        var next = new TileSavedManifest(plan.Next.Revision, plan.Next.Rows, plan.Next.File, at);
        (_committed, _uncertain) = doc.SaveState.Prepare(destination, plan.Previous, next);
        AtHome = destination.AtHome;
        _covered = AtHome ? [.. doc.Regions.Values] : [];
        var hashes = new Dictionary<RegionCoord, string>(manifest.Regions.Count);
        foreach (var row in manifest.Regions) hashes.Add(new(row.Rx, row.Rz), row.Hash);
        if (hashes.Count != doc.Regions.Count + doc.UnloadedRegionHashes.Count || plan.ResidentHashes.Count != doc.Regions.Count)
            throw new InvalidDataException("The save receipt does not cover the held world.");
        foreach (var (coord, raw) in doc.UnloadedRegionHashes)
            if (!hashes.TryGetValue(coord, out var saved) || !StringComparer.OrdinalIgnoreCase.Equals(raw, saved))
                throw new InvalidDataException("The save receipt changed a carried region.");
        foreach (var coord in doc.Regions.Keys)
        {
            if (!hashes.ContainsKey(coord) || !plan.ResidentHashes.TryGetValue(coord, out string? canonical))
                throw new InvalidDataException("The save receipt omitted a resident region.");
            hashes[coord] = canonical;
        }
        WorldHash = TileWorldHash.OfSavedWorld(doc, hashes);
        _index = AtHome ? doc.Source?.PrepareIndex(lease.Directory, lease.AbsoluteDirectory, manifest) : null;
        _content = AtHome && doc.TracksSavedContent ? new(doc) : null;
    }

    internal bool AtHome { get; }
    internal string WorldHash { get; }

    internal static TilePendingSave Prepare(TileWorldDocument doc, TileSaveLock lease, ITileSaveBackend backend,
        bool force, bool replace, bool create = false, bool copyOnly = false)
    {
        var destination = doc.SaveState.Destination(lease.Directory, lease.AbsoluteDirectory, lease.Folder, force, replace);
        if (copyOnly && destination.AtHome)
            throw new TileWorldException(TileWorldRefusal.WorldSaveCopyIsHome,
                $"{TileRefusalDetails.Location(lease.Directory)}: save a copy to a different directory.")
            { WorldDirectory = lease.Directory, SaveOutcome = TileWorldSaveOutcome.Refused };
        if (replace && doc.UnloadedRegionHashes.Count != 0)
            throw new TileWorldException(TileWorldRefusal.WorldSaveRequiresLoadedRegions,
                $"{TileRefusalDetails.Location(lease.Directory)}: load every region before replacing the world.")
            { WorldDirectory = lease.Directory, SaveOutcome = TileWorldSaveOutcome.Refused };
        if (destination.ReplacedFolder && !replace)
            throw TileSaveConflict.ChangedFolder(lease, destination);
        if (destination.ReplacedFolder)
            destination = destination with { Baseline = null };

        TileVersion version;
        TilePreparedSave plan;
        try
        {
            version = TileNativeWorld.Of(doc).Ask();
            using var hold = version.Hold();
            plan = backend.Prepare(lease, destination, hold, ChangedKeys(doc, destination), create);
        }
        catch (TileWorldException error) when (error.Reason == TileWorldRefusal.WorldChangedOnDisk && error.DiskChange is null)
        {
            throw TileSaveConflict.Describe(lease, destination, error.ExpectedHash, error.ActualHash, error.Region);
        }
        catch (Exception error) when (error is TileWorldException or InvalidOperationException)
        {
            throw TileSavePreparationRefusal.Describe(doc, lease.Directory, error);
        }
        try { return new(doc, lease, destination, plan, version.At, create); }
        catch { plan.Dispose(); throw; }
    }

    private static RegionCoord[] ChangedKeys(TileWorldDocument doc, TileSaveDestination destination)
    {
        var keys = new HashSet<RegionCoord>();
        var baseline = destination.Baseline;
        ulong at = doc.SaveState.SavedAt;
        foreach (var region in doc.LoadedRegions)
            if (!destination.AtHome || destination.ReplacedFolder || region.EditedAt > at ||
                (baseline?.Attempted is not null &&
                 !baseline.BothContainAcknowledgedHash(region.Coord, doc.Source?.AcknowledgedHash(region.Coord))))
                keys.Add(region.Coord);
        AddDepartures(baseline?.Known.Rows);
        AddDepartures(baseline?.Attempted?.Rows);
        return [.. keys.OrderBy(key => key.Rz).ThenBy(key => key.Rx)];

        void AddDepartures(TileManifestRows? rows)
        {
            if (rows is null) return;
            foreach (var row in rows.Manifest.Regions)
            {
                var key = new RegionCoord(row.Rx, row.Rz);
                if (doc.GetRegion(key) is null && !doc.UnloadedRegionHashes.ContainsKey(key)) keys.Add(key);
            }
        }
    }

    internal TileWorldSaveOutcome Commit()
    {
        if (_spent) throw new InvalidOperationException("The save plan has already been committed.");
        if (_regionMembershipVersion != _doc.RegionMembershipVersion)
            throw new InvalidOperationException("The world's regions changed after save preparation. Prepare the save again.");
        _spent = true;
        TileWorldSaveOutcome outcome;
        try { outcome = _plan.Commit(); }
        catch (Exception error)
        {
            _missingReply = error;
            outcome = TileWorldSaveOutcome.Uncertain;
        }
        switch (outcome)
        {
            case TileWorldSaveOutcome.Saved:
            case TileWorldSaveOutcome.SavedWithLeftovers:
                _plan.RetainSnapshots(previous: false);
                _doc.SaveState = _committed;
                if (_index is not null) _doc.Source!.Install(_index);
                if (_content is not null) _doc.SavedContent = _content;
                foreach (var region in _covered)
                    if (region.EditedAt <= _committed.SavedAt && ReferenceEquals(region, _doc.GetRegion(region.Coord)))
                        region.Dirty = false;
                return outcome;
            case TileWorldSaveOutcome.Refused:
                return outcome;
            default:
                _plan.RetainSnapshots(previous: true);
                _doc.SaveState = _uncertain;
                return TileWorldSaveOutcome.Uncertain;
        }
    }

    internal void ThrowIfFailed(TileWorldSaveOutcome outcome)
    {
        if (outcome == TileWorldSaveOutcome.Saved) return;
        Exception? error = _missingReply;
        if (error is null)
        {
            try { _plan.ThrowFailure(); }
            catch (Exception failure) { error = failure; }
        }
        string location = TileRefusalDetails.Location(_lease.Directory);
        string message = _create && outcome == TileWorldSaveOutcome.Uncertain
            ? $"{location}: the save outcome is uncertain. A complete new world may be there. Open it to check."
            : error switch
            {
                TileWorldException failure => failure.Message,
                not null => TileRefusalDetails.Reason(error),
                null => $"{location}: the save ended with {outcome}.",
            };
        if (error is TileWorldException tileError)
        {
            if (outcome == TileWorldSaveOutcome.Refused && tileError.Reason == TileWorldRefusal.WorldChangedOnDisk &&
                tileError.DiskChange is null)
                throw TileSaveConflict.Describe(_lease, _destination, tileError.ExpectedHash, tileError.ActualHash, tileError.Region);
            throw tileError.WithSaveResult(message, _lease.Directory, outcome);
        }
        throw new TileWorldException(TileWorldRefusal.WorldSaveIoFailed, message, error!)
        {
            SourceName = TileWorldFile.ManifestPath(_lease.Directory), WorldDirectory = _lease.Directory, SaveOutcome = outcome,
        };
    }

    public void Dispose() => _plan.Dispose();
}
