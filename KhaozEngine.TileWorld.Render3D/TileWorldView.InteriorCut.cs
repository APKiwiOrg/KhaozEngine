using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using KhaozEngine.Primitives;
using KhaozEngine.Terrain;

namespace KhaozEngine.TileWorld;

public sealed partial class TileWorldView
{
    static readonly TileWorldBuildKey InteriorFieldKey = new(default, -1, TileWorldBuildKind.InteriorCut);
    readonly TileWorldBuildQueue<TileInteriorBuildInput, TileInteriorBuildOutput> _interiorBuilds;
    readonly TileInteriorTexels _interiorTexels = new();
    readonly HashSet<string> _reportedInteriorIssues = new(StringComparer.Ordinal);
    readonly ITileMeshResolver _propLayerResolver;
    readonly TileWorldBuildQueueOptions? _propLayerQueueOptions;
    readonly IChunkBuildDispatcher? _propLayerDispatcher;
    TilePropLayerDefinition[] _propLayerInputs = [];
    FrozenSet<string>[] _propLayerArchetypes = [];
    FrozenSet<string> _cutArchetypeIds = Array.Empty<string>().ToFrozenSet(StringComparer.Ordinal);
    ITileMeshGeometry? _interiorMeshes;
    InteriorWindow? _requestedInteriorWindow;
    TileInteriorState? _requestedInteriorState;
    long _interiorGeneration;
    long _settledInteriorGeneration;
    bool _interiorInputsDirty = true;
    bool _interiorWindowLogged;

    /// <summary>Dedicated geometry reader for this serialized driver. It must not be shared with other jobs or
    /// the view thread, because readers such as GltfTileMeshGeometry are single-threaded.</summary>
    public ITileMeshGeometry? InteriorMeshes
    {
        get => _interiorMeshes;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (ReferenceEquals(value, _interiorMeshes)) return;
            _interiorMeshes = value;
            ResetInteriorCut();
        }
    }

    /// <summary>The exact field published to the scene, also used by cut-aware picks.</summary>
    public InteriorHeightField? AppliedInteriorCut { get; private set; }

    internal IReadOnlySet<string> CutArchetypeIds => _cutArchetypeIds;

    /// <summary>Test seam that sees every lease an interior pump takes.</summary>
    internal Action<TileRendererLease>? InteriorLeaseTaken { get; set; }

    void RememberInteriorLayers(TileWorldPropClusters.ValidatedLayers validated)
    {
        _propLayerInputs = new TilePropLayerDefinition[validated.Layers.Length];
        _propLayerArchetypes = new FrozenSet<string>[validated.Layers.Length];
        var cut = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < validated.Layers.Length; i++)
        {
            TileWorldPropClusters.ValidatedLayer layer = validated.Layers[i];
            _propLayerInputs[i] = layer.Definition;
            _propLayerArchetypes[i] = layer.ArchetypeIds.ToFrozenSet(StringComparer.Ordinal);
            if (layer.Definition.CutInsideInteriors) cut.UnionWith(layer.ArchetypeIds);
        }
        _cutArchetypeIds = cut.ToFrozenSet(StringComparer.Ordinal);
    }

    void RefreshInteriorLayers()
    {
        IReadOnlyList<TilePropLayerDefinition> current = _options.PropLayers;
        ArgumentNullException.ThrowIfNull(current);
        bool same = current.Count == _propLayerInputs.Length;
        for (int i = 0; same && i < current.Count; i++)
            same = current[i] == _propLayerInputs[i] &&
                TilePropLayerMembership.Matches(_propLayerArchetypes[i], current[i].ArchetypeIds);
        if (same) return;
        TileWorldPropClusters.ValidatedLayers validated = TileWorldPropClusters.Validate(_catalogs, current);
        // Build the replacement before retiring the live resources, so a resolver failure keeps them intact.
        var replacement = new TileWorldPropClusters(_scene, _catalogs, _propLayerResolver, _propMeshes,
            validated, _doc.TileSize, _propLayerQueueOptions, _propLayerDispatcher, _cameraFades, _release);
        ResetInteriorCut();
        _propClusters.Dispose();
        _propClusters = replacement;
        RememberInteriorLayers(validated);
        foreach (KeyValuePair<RegionCoord, RegionHandles> entry in _loaded)
        {
            using var releases = _release.Enter();
            RegionHandles handles = entry.Value;
            for (int plane = 0; plane < _planes; plane++)
                handles.Props[plane] = _propClusters.Build(_doc, entry.Key, plane, OverrideLookup());
            if (handles.Residency == TileRegionResidencyState.Gameplay) RequestPropClusters(handles.Props);
            ReleaseAnimatedFoliage(handles);
        }
    }

    // A world that changes in every frame would overtake each build, so a frame lets the last one land first.
    // A capture asks for the newest world instead.
    void PumpInteriorCut(Vector3 focus, bool newest = false)
    {
        if (_interiorMeshes is null || _cutArchetypeIds.Count == 0)
        {
            if (_requestedInteriorWindow.HasValue || AppliedInteriorCut is not null) ResetInteriorCut();
            // Canceled workers still finish off-thread. Drop their completions before another source starts.
            _interiorBuilds.Pump(default);
            return;
        }
        float cellSize = TileWorldInteriors.CellSizeFor(_doc.TileSize);
        int cells = InteriorWindow.CellsFor(512f, cellSize);
        if (cells == InteriorWindow.MaxCells && cellSize * cells < 512f && !_interiorWindowLogged)
        {
            _interiorWindowLogged = true;
            _options.Log?.Invoke(string.Create(CultureInfo.InvariantCulture,
                $"interior.window: {cells} cells reduce the interior window to {cellSize * cells:0.###} m."));
        }
        var horizontalFocus = new Vector2(focus.X, focus.Z);
        bool recentre = _requestedInteriorWindow is not { } window || window.CellSize != cellSize ||
            window.Cells != cells || window.NeedsRecentre(horizontalFocus, 64f);
        bool changed = newest ? _interiorInputsDirty || InteriorBuildFailed
            : _interiorInputsDirty && !_interiorBuilds.IsTracked(InteriorFieldKey, _interiorGeneration);
        if (recentre || changed)
        {
            RequestInteriorBuild(recentre
                ? InteriorWindow.Centred(horizontalFocus, cellSize, cells) : _requestedInteriorWindow!.Value, recentre);
            _interiorInputsDirty = false;
        }
        // Request before pumping, so even a completed old window cannot publish after a re-centre.
        _interiorBuilds.Pump(default);
    }

    // The queue forgets a build that failed, so the next mark or capture asks for the same world again.
    bool InteriorBuildFailed => _settledInteriorGeneration != _interiorGeneration &&
        !_interiorBuilds.IsTracked(InteriorFieldKey, _interiorGeneration);

    // Takes one lease and hands it to a build. It ends here when the world and the window are the ones asked for.
    void RequestInteriorBuild(InteriorWindow window, bool recentre)
    {
        TileRendererLease lease = TileGroundLease.Take(_doc, _catalogs);
        bool handedOver = false;
        try
        {
            InteriorLeaseTaken?.Invoke(lease);
            TileInteriorState state = TileInteriorNative.State(lease);
            if (!recentre && state == _requestedInteriorState && !InteriorBuildFailed) return;
            _requestedInteriorWindow = window;
            _requestedInteriorState = state;
            _interiorGeneration++;
            if (state.ManagedOnly)
            {
                DropManagedOnlyInterior();
                return;
            }
            _interiorBuilds.Request(new TileWorldBuildRequest<TileInteriorBuildInput>(InteriorFieldKey,
                _interiorGeneration, new TileInteriorBuildInput(lease, _interiorMeshes!, window, AppliedInteriorCut,
                    _interiorTexels)));
            handedOver = true;
        }
        finally
        {
            if (!handedOver) lease.Dispose();
        }
    }

    // A field from an older world could hide the wrong floor, so it goes.
    void DropManagedOnlyInterior()
    {
        _interiorBuilds.Cancel(InteriorFieldKey);
        if (AppliedInteriorCut is not null) PublishInteriorCut(null);
        _settledInteriorGeneration = _interiorGeneration;
        ReportInterior("interior.managed-only: the world needs the managed interior collector, so nothing is cut");
    }

    TileInteriorBuildOutput BuildInteriorCpu(TileWorldBuildRequest<TileInteriorBuildInput> request)
    {
        _onCpuBuild?.Invoke(request.Key);
        return TileInteriorBuild.Run(request.Input);
    }

    void ApplyInteriorBuild(TileWorldBuildResult<TileInteriorBuildOutput> result)
    {
        if (_disposed || _interiorMeshes is null || _cutArchetypeIds.Count == 0 ||
            result.Generation != _interiorGeneration) return;
        if (result.Payload.Field is { } field) PublishInteriorCut(field);
        _settledInteriorGeneration = result.Generation;
        foreach (string issue in result.Payload.Issues) ReportInterior(issue);
    }

    void ReportInterior(string issue)
    {
        if (_reportedInteriorIssues.Add(issue)) _options.Log?.Invoke(issue);
    }

    void PublishInteriorCut(InteriorHeightField? field)
    {
        AppliedInteriorCut = field;
        _scene.SetInteriorCut(field);
    }

    void ResetInteriorCut()
    {
        _interiorGeneration++;
        _interiorBuilds.Cancel(InteriorFieldKey);
        _requestedInteriorWindow = null;
        _requestedInteriorState = null;
        _interiorInputsDirty = true;
        _interiorTexels.Keep(null);
        if (AppliedInteriorCut is not null) PublishInteriorCut(null);
    }

    void DisposeInteriorCut()
    {
        ResetInteriorCut();
        _interiorMeshes = null;
        _interiorBuilds.Dispose();
    }
}
