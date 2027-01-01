using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Interiors;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D;

namespace KhaozEngine.MapEditor;

public sealed partial class ViewportWorld
{
    internal MapRenderReadiness SettleNativeForTests(int maxOperations) => _nativeView!.SettleForCapture(maxOperations);
    internal void RecordNativeForTests(MapFrameState frame, IMapDrawSink sink) => _nativeView!.RecordForTests(frame, sink);
    internal IReadOnlyList<MapScopedScene> NativeScenesForTests => _nativeView!.ScenesForTests;
    internal string NativePolicyDigestForTests => _nativeView!.DesiredPolicyDigestForTests;
    NativeMapView? _nativeView;
    /// <summary>The map of the accepted view, which draws and lights, and the newest one that the host gave, which every new window shows.</summary>
    MapNativeRenderContext? _nativeContext, _nativeNewest;
    MapRenderSourceState? _nativeState, _nativePendingState;
    MapNativeRenderContext? _nativePendingContext;
    MapFrameState _nativeFrame;
    public IMapNativeRenderHost? NativeRenderHost { get; set; }
    public MapEditSessionLimits SessionLimits { get; set; } = new();
    public string NativeDocumentPath { get; set; } = "";
    public string NativeStyleId { get; set; } = "";
    public Func<MapFramePoint>? NativeObserver { get; set; }
    public Func<string?>? NativeObserverSpaceId { get; set; }
    public MapRoofMode NativeRoofMode { get; set; } = MapRoofMode.AlwaysVisible;
    internal bool IsNative => _nativeView is not null;
    internal MapNativeRenderContext? NativeContext => _nativeContext;
    /// <summary>Why the newest map is not there, until a view of it is accepted. The old one or none stays drawn.</summary>
    internal MapRenderTransition? NativeRefusal { get; private set; }
    /// <summary>The middle of the window that <see cref="NativeRefusal"/> refused.</summary>
    internal Vector3 NativeRefusalPlace { get; private set; }
    bool _nativeHostRefused;
    bool TryBuildNative(MapDocument document, Vector3 focus)
    {
        if (document.ResolverIdentity is null) return false;
        var host = NativeRenderHost ?? throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "NativeRenderHostRequired") { DocumentId = document.Id, FieldPath = nameof(NativeRenderHost) };
        MapNativeRenderContext context;
        try { context = host.Resolve(document, NativeDocumentPath, NativeStyleId); }
        // A first view has no older one to keep. A reload catches this refusal and keeps the old map.
        catch (Exception error) when (error is not (OutOfMemoryException or MapDocumentException))
        { throw new MapDocumentException(MapDocumentRefusal.AcquisitionContractMismatch, error.Message, error) { DocumentId = document.Id, Path = NativeDocumentPath, Operation = nameof(Build) }; }
        if (NativeObserver is null) throw new MapDocumentException(MapDocumentRefusal.SchemaValueRequired, "NativeObserverRequired") { DocumentId = document.Id, FieldPath = nameof(NativeObserver) };
        _nativeState = NativeState(context, focus);
        _nativeContext = _nativeNewest = context; _doc = document;
        _nativeView = new(_scene, new(_nativeState, new MapScene3DSink(_scene), SessionLimits.Render));
        _nativeFrame = Frame(focus, 0); _built = true; return true;
    }
    MapRenderSourceState NativeState(MapNativeRenderContext context, Vector3 focus)
    {
        const float radius = 32;
        var scope = new MapSceneScope(new(WorldFrame.Origin, new(focus.X - radius, focus.Z - radius), new(focus.X + radius, focus.Z + radius),
            null, null, Enum.GetValues<MapSurfaceRole>(), null, SessionLimits.Query),
            new(focus.X - radius, -500, focus.Z - radius, focus.X + radius, 500, focus.Z + radius), MapSceneChannels.All, 1);
        return new(context.Source, context.Closure, context.Extents, context.RenderPolicy, [scope])
        { MaxPreparedBytes = SessionLimits.Render.MaxPlanBytes, MaxPreparedFaces = SessionLimits.MaxPreparedFaces };
    }
    MapFrameState Frame(Vector3 focus, double time) => new(WorldFrame.Origin, NativeObserver!(), NativeRoofMode, time, 0,
        new(WorldFrame.Origin, focus));
    bool UpdateNative(Vector3 focus, float dt)
    {
        if (_nativeView is null) return false;
        // A window changes only after the focus leaves its accepted 64 metre domain.
        var b = _nativeState!.Windows[0].DrawBounds;
        if (_nativePendingState is null && (focus.X < b.MinX + 8 || focus.X > b.MaxX - 8 || focus.Z < b.MinZ + 8 || focus.Z > b.MaxZ - 8))
        {
            var next = NativeState(_nativeNewest!, focus);
            _nativePendingState = next; _nativePendingContext = _nativeNewest; _nativeView.Replace(next);
        }
        _nativeFrame = Frame(focus, _nativeFrame.TimeSeconds + dt);
        var readiness = _nativeView.Update(_nativeFrame);
        KeepRefusal(readiness.Transition);
        AcceptNative(readiness); return true;
    }
    bool DrawNative() { if (_nativeView is null) return false; _nativeView.Draw(_nativeFrame); return true; }
    public MapPresentationHit? PickNative(MapPresentationRay ray, MapPresentationChannel channel) => _nativeView?.Pick(ray, channel, _nativeFrame);
    public bool RefreshNative(MapDocument document, MapNativeEditEffects? effects = null)
    {
        if (_nativeView is null) return false;
        MapNativeRenderContext context;
        try { context = NativeRenderHost!.Resolve(document, NativeDocumentPath, NativeStyleId); }
        // The host is code of the game and can refuse with anything.
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var refusal = error as MapRenderAssetRefusal;
            NativeRefusal = new(0, MapSceneStatus.Invalid, null, null) { Findings = [error.Message], RoofPlacementId = refusal?.RoofPlacementId, RoofAssetId = refusal?.RoofAssetId };
            return _nativeHostRefused = true;
        }
        _nativeHostRefused = false; _nativeNewest = context;
        var state = NativeState(context, _nativeFrame.Focus.Local);
        _nativePendingState = state; _nativePendingContext = context;
        var transition = effects is null ? _nativeView.Replace(state) : _nativeView.Invalidate(state, effects);
        KeepRefusal(transition);
        if (transition.Status is MapSceneStatus.Incomplete or MapSceneStatus.CompleteForScope) _doc = document;
        else { _nativePendingState = null; _nativePendingContext = null; }
        return true;
    }
    void KeepRefusal(MapRenderTransition transition)
    {
        // Every window shows the newest map, so an accepted one ends the refusal, unless the host has refused a newer map since.
        if (!_nativeHostRefused && transition.Status != MapSceneStatus.Incomplete)
        {
            // A refusal is seen again in every frame, and only the first time is its window still the pending one.
            if (NativeRefusal?.Epoch != transition.Epoch)
            {
                var window = (_nativePendingState ?? _nativeState)!.Windows[0].DrawBounds;
                NativeRefusalPlace = new((float)(window.MinX + window.MaxX) / 2, 0, (float)(window.MinZ + window.MaxZ) / 2);
            }
            NativeRefusal = transition.Status == MapSceneStatus.CompleteForScope ? null : transition;
        }
    }
    void AcceptNative(MapRenderReadiness readiness)
    {
        if (_nativePendingState is not { } pending || readiness.Transition.PendingWitness is not null) return;
        var accepted = readiness.Transition.AcceptedWitness;
        if (readiness.Transition.Status == MapSceneStatus.CompleteForScope && accepted?.SourceGeneration == pending.Source.SourceGeneration && accepted.PolicyDigest == pending.Policy.Digest)
        { _nativeState = pending; _nativeContext = _nativePendingContext; }
        _nativePendingState = null; _nativePendingContext = null;
    }
    void DisposeNative() { _nativeView?.Dispose(); _nativeView = null; _nativeState = null; _nativeContext = _nativeNewest = null; _nativePendingState = null; _nativePendingContext = null; NativeRefusal = null; _nativeHostRefused = false; }
}

public partial class MapEditorScene
{
    bool? _nativeDriveEnvironment;
    MapNativeRenderContext? _nativeLightingApplied;
    void BuildViewport()
    {
        _viewport.Build(_document.Doc, _document.Registry); _controller.Field = _viewport.Field;
    }
    void ApplyViewportEnvironment(Scene3D scene)
    {
        if (!_viewport.IsNative) { ApplyEnvironment(scene.Post); return; }
        if (_nativeDriveEnvironment != _options.DriveEnvironment)
        { _viewport.RefreshNative(_document.Doc); _nativeDriveEnvironment = _options.DriveEnvironment; }
        if (_options.DriveEnvironment && _viewport.NativeContext is { } context && !ReferenceEquals(context, _nativeLightingApplied))
        { context.Lighting.ApplyTo(scene); _nativeLightingApplied = context; }
        if (!_options.DriveEnvironment) _nativeLightingApplied = null;
    }
    void InvalidateViewportPlacements()
    { if (!_viewport.RefreshNative(_document.Doc, _document.LastNativeEffects)) _viewport.InvalidatePlacements(); }
}
