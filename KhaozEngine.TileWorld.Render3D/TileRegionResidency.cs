using System;
using System.Collections.Generic;

namespace KhaozEngine.TileWorld;

/// <summary>Keeps a square ring of REGIONS resident around one observer tile: it materialises each region
/// through a <see cref="TileWorldSource"/> and hands it to a <see cref="TileWorldView"/>, then drops both again
/// once the observer has moved past the hysteresis band. The whole streaming client in one type, and GPU-free by
/// construction, because everything the view does goes through its scene seam.
/// <para><b>Order matters on both sides.</b> A load is source first then view, because the view meshes what the
/// document holds and an empty region meshes to nothing. An unload is view first then source, because the view's
/// mesh handles have to be freed before the data they were built from goes.</para>
/// <para><b>Streaming a region dirties its dependants.</b> Ground meshes read neighbouring height and colour
/// data, while ground-cover caches depend on solid footprints, upper roofs and same-plane tagged doors. Every
/// load and unload therefore marks each loaded cache reached by those dependencies. The view's per-flush budget
/// keeps the resulting rebuild burst off one frame.</para>
/// <para><b>A torn region file throws out of <see cref="Update"/>.</b>
/// <see cref="TileWorldSource.EnsureLoaded(RegionCoord)"/>
/// hash-checks the bytes and raises <see cref="TileWorldException"/> when they disagree with the manifest, and
/// this passes it straight through: a world whose files no longer match what wrote them is not something a
/// streaming loop should paper over by drawing a hole.</para>
/// <para><b>A dirty region is never dropped.</b> <see cref="TileWorldSource.Unload"/> throws on a region with
/// unsaved edits, so an editor that walks away from its own unsaved work would take an exception on a frame that
/// has nothing to do with editing. This keeps that region resident instead and says so once through
/// <see cref="Log"/>. It leaves the resident set able to exceed the ring, which is the correct trade: an editor
/// holds a handful of dirty regions at most, and the alternative is losing the edit.</para>
/// <para>Regions the manifest does not list are skipped entirely rather than treated as an error, and they do
/// not consume the per-update budget. The edge of an authored world is a normal place to stand: the view draws
/// nothing there and collision reads the tiles as blocked.</para></summary>
public sealed class TileRegionResidency
{
    readonly TileWorldSource _source;
    readonly TileWorldView _view;
    readonly TileRegionResidencyProfile _profile;

    // Regions already reported as dirty-and-kept, so an observer standing still logs one line rather than one an
    // update. A region drops out of here when it leaves for real, and also when it comes back INSIDE the unload
    // radius, so the promise is one line per spell outside the ring rather than one line ever: a region that is
    // saved, re-entered and dirtied again reports again, which is the behaviour an editor wants.
    readonly HashSet<RegionCoord> _dirtyReported = new();

    // Reused across updates: the loaded set as this update found it, this update's load candidates, and the
    // regions leaving. None of them outlive the call, and none of them are ever handed out.
    readonly HashSet<RegionCoord> _loaded = new();
    readonly List<Candidate> _candidates = new();
    readonly List<RegionCoord> _departing = new();
    // This profile move's newly loaded regions and its decor to gameplay promotions, which a prime hands to the
    // view so it settles only the arrivals and their borders on the calling thread.
    readonly HashSet<RegionCoord> _arrivals = new();
    readonly HashSet<RegionCoord> _promotions = new();

    readonly record struct Candidate(RegionCoord Region, int Distance);

    /// <summary>Binds a ring to a source and the view that draws it, and owns neither.</summary>
    /// <exception cref="ArgumentException">The profile is degenerate, see <see cref="TileRegionResidencyProfile.Validate"/>.</exception>
    public TileRegionResidency(TileWorldSource source, TileWorldView view, TileRegionResidencyProfile profile)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate(nameof(profile));
        _source = source;
        _view = view;
        _profile = profile;
    }

    /// <summary>Where a region kept resident because it is dirty is reported, once per region. Null discards the
    /// line. Separate from the view's own log, so a host can route a streaming decision somewhere other than the
    /// renderer's diagnostics.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>The tuning this ring runs on.</summary>
    public TileRegionResidencyProfile Profile => _profile;

    /// <summary>The resident regions, straight from the view, which is the single authority on what is loaded.
    /// A snapshot rather than a live view, so a caller may load or unload while walking it. Allocates on every
    /// read, so a per-frame caller uses <see cref="CollectResident"/> instead.</summary>
    public IReadOnlyCollection<RegionCoord> Resident => _view.LoadedRegions;

    /// <summary>Fills a caller's collection with the resident regions, cleared first, without allocating once the
    /// buffer is warm. The same set as <see cref="Resident"/>, through
    /// <see cref="TileWorldView.CollectLoadedRegions"/>.</summary>
    /// <param name="into">The buffer to fill, reused across calls.</param>
    public void CollectResident(ICollection<RegionCoord> into) => _view.CollectLoadedRegions(into);

    /// <summary>Moves the ring to the observer's region and loads at most
    /// <see cref="TileRegionResidencyProfile.MaxLoadsPerUpdate"/> missing regions, so a jump runs <see cref="PrimeAround"/>.</summary>
    public void Update(TileCoord observer) => MoveProfile(observer, _profile.MaxLoadsPerUpdate);

    /// <summary>Fills the whole ring ignoring the load budget and settles the gameplay ground its arrivals change before
    /// it returns, so a teleport draws no hole in the gameplay ring.</summary>
    public void PrimeAround(TileCoord observer)
    {
        _view.RequireOutsidePublication();
        MoveProfile(observer, int.MaxValue);
        _view.FlushProfilePrime(RegionCoord.Of(observer.X, observer.Z), _arrivals, _promotions);
    }

    void MoveProfile(TileCoord observer, int budget)
    {
        RegionCoord centre = RegionCoord.Of(observer.X, observer.Z);

        _view.CollectLoadedRegions(_loaded);
        _arrivals.Clear();
        _promotions.Clear();

        DropProfileDeparted(centre);
        TransitionProfileResidents(centre);
        LoadProfileArrivals(centre, budget);
    }

    void DropProfileDeparted(RegionCoord centre)
    {
        _departing.Clear();
        foreach (RegionCoord region in _loaded)
        {
            if (_profile.Classify(region, centre, currentlyResident: true) == TileRegionResidencyState.Unloaded)
                _departing.Add(region);
            else
                _dirtyReported.Remove(region);
        }

        for (int i = 0; i < _departing.Count; i++)
        {
            RegionCoord region = _departing[i];
            if (_source.Document.GetRegion(region)?.Dirty == true)
            {
                _view.LoadRegion(region, TileRegionResidencyState.Decor);
                if (_dirtyReported.Add(region))
                    Log?.Invoke($"tile world: region {region} has unsaved changes and is kept resident past the unload radius. Save the world to let it stream out.");
                continue;
            }
            _view.UnloadRegion(region);
            _view.MarkRegionStreamed(region);
            _source.Unload(region);
            _loaded.Remove(region);
            _dirtyReported.Remove(region);
        }
    }

    void TransitionProfileResidents(RegionCoord centre)
    {
        foreach (RegionCoord region in _loaded)
        {
            TileRegionResidencyState wanted = _profile.Classify(region, centre, currentlyResident: true);
            if (wanted == TileRegionResidencyState.Unloaded || wanted == _view.ResidencyOf(region)) continue;
            // A promotion changes only this region's representation. Its terrain and objects were already in
            // the document and already announced when it streamed in, so no neighbour is marked here.
            _view.LoadRegion(region, wanted);
            if (wanted == TileRegionResidencyState.Gameplay) _promotions.Add(region);
        }
    }

    void LoadProfileArrivals(RegionCoord centre, int budget)
    {
        _candidates.Clear();
        int radius = _profile.DecorRadius;
        for (int dz = -radius; dz <= radius; dz++)
            for (int dx = -radius; dx <= radius; dx++)
            {
                var region = new RegionCoord(centre.Rx + dx, centre.Rz + dz);
                if (_loaded.Contains(region) || !_source.IsKnown(region)) continue;
                _candidates.Add(new Candidate(region, Math.Max(Math.Abs(dx), Math.Abs(dz))));
            }
        _candidates.Sort(NearestFirst);

        int taken = 0;
        for (int i = 0; i < _candidates.Count && taken < budget; i++)
        {
            Candidate candidate = _candidates[i];
            if (_source.EnsureLoaded(candidate.Region) is null) continue;
            TileRegionResidencyState state = candidate.Distance <= _profile.GameplayRadius
                ? TileRegionResidencyState.Gameplay
                : TileRegionResidencyState.Decor;
            _view.LoadRegion(candidate.Region, state);
            _view.MarkRegionStreamed(candidate.Region);
            _loaded.Add(candidate.Region);
            _arrivals.Add(candidate.Region);
            taken++;
        }
    }

    // Nearest first, with an ascending (rz, then rx) tie-break so the whole ring has ONE order. Without it the
    // pair of regions that arrive on a budgeted update would depend on nothing in particular, and a streaming
    // bug would reproduce on one run in four.
    static int NearestFirst(Candidate a, Candidate b)
    {
        if (a.Distance != b.Distance) return a.Distance.CompareTo(b.Distance);
        if (a.Region.Rz != b.Region.Rz) return a.Region.Rz.CompareTo(b.Region.Rz);
        return a.Region.Rx.CompareTo(b.Region.Rx);
    }
}
