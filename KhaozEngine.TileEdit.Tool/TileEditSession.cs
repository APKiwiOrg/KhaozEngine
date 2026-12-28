using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileEdit;

/// <summary>Owns the open tile world, its editing history and its resolved content paths.</summary>
public sealed partial class TileEditSession
{
    readonly object _lock = new();
    readonly string? _defaultContentRoot;
    readonly ITileSaveBackend? _saveBackend;

    TileEditingDocument? _editing;
    string? _openedPath;
    string? _explicitContentRoot;
    IReadOnlyList<string> _catalogPaths = Array.Empty<string>();
    // One mesh source per open world and mesh root, because each one parses every glb it is asked for and a kit
    // runs to a hundred or more. Dropped by OpenLocked and rebuilt when the resolved root moves.
    ITileMeshGeometry? _clearanceMeshes;
    (string ContentRoot, string MeshRoot)? _clearanceScope;

    string? CurrentPath => _editing?.Document.SaveState.HomeDirectory ?? _openedPath;
    string? CurrentContentRoot => _explicitContentRoot ?? CurrentPath;

    /// <summary>Creates a session with an optional default root for world content.</summary>
    public TileEditSession(string? contentRoot = null)
    {
        _defaultContentRoot = contentRoot is null ? null : Path.GetFullPath(contentRoot);
        _saveBackend = TilePendingSave.Backend;
    }

    internal TileEditSession(string? contentRoot, ITileSaveBackend? backend) : this(contentRoot) => _saveBackend = backend;

    /// <summary>Opens a world and resolves its catalogs within the selected content root.</summary>
    public OpenResult Open(string path, string? contentRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        lock (_lock)
        {
            TileWorldDocument doc;
            string absolutePath;
            try
            {
                absolutePath = Path.GetFullPath(path);
                doc = TileWorldFile.LoadWithRegionReader(path, null, TileRegionDiskReader.Load, absolutePath,
                    trackSaveState: _saveBackend is not null);
            }
            catch (Exception ex) when (ex is not TileWorldException)
            {
                throw new TileWorldException(TileWorldRefusal.SessionOpenFailed,
                    $"{path}: cannot open world. {ex.Message}", ex)
                { SourceName = path };
            }
            string? explicitRoot = ExplicitContentRoot(contentRoot);
            string root = explicitRoot ?? absolutePath;
            IReadOnlyList<string> resolved = TileEditContentPaths.Catalogs(absolutePath, root, doc.CatalogPaths);
            var opened = OpenLocked(doc, TileWorldCatalogs.Load(resolved), absolutePath, explicitRoot, resolved);
            if (doc.Source?.UsedStagedRegion == true)
                Warn($"{path}: loaded staged region data. Run world_finish_save before copying or committing the world.");
            return opened;
        }
    }

    /// <summary>Creates and opens a new world with one empty region, holding the save lock through the existence check and write.</summary>
    public OpenResult Create(string path, string id, string displayName, int planeCount, float tileSize,
        IReadOnlyList<string> catalogPaths, string? contentRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(catalogPaths);
        ArgumentOutOfRangeException.ThrowIfLessThan(planeCount, 1);
        if (planeCount > TileWriteBudget.Planes)
            throw TileWriteBudget.Limit(TileWorldFile.ManifestPath(path), "planeCount", planeCount, TileWriteBudget.Planes);
        if (!(float.IsFinite(tileSize) && tileSize > 0f))
            throw new ArgumentOutOfRangeException(nameof(tileSize), tileSize, "tileSize must be finite and positive.");
        lock (_lock)
        {
            using var lease = UsesVersionWriter
                ? TileSaveLock.AcquireForSave(path, create: true) : TileSaveLock.Acquire(path, create: true);
            WarnIfUnlocked(path, lease.Exclusive);
            if (ManifestEntryExists(lease.AbsoluteDirectory))
                throw new TileWorldException(TileWorldRefusal.SessionWorldExists,
                    $"{path}: a world already exists there ({TileWorldFile.ManifestPath(path)}). Open it, or " +
                    "choose a different directory.")
                {
                    WorldDirectory = path, SourceName = TileWorldFile.ManifestPath(path),
                    SaveOutcome = UsesVersionWriter ? TileWorldSaveOutcome.Refused : null,
                };

            var doc = new TileWorldDocument
            {
                Id = id,
                DisplayName = displayName ?? "",
                PlaneCount = planeCount,
                TileSize = tileSize,
            };
            foreach (string entry in catalogPaths) doc.CatalogPaths.Add(entry);
            doc.GetOrCreateRegion(new RegionCoord(0, 0));

            string? explicitRoot = ExplicitContentRoot(contentRoot);
            string root = explicitRoot ?? lease.AbsoluteDirectory;
            IReadOnlyList<string> resolved = TileEditContentPaths.Catalogs(lease.AbsoluteDirectory, root, catalogPaths);
            TileWorldCatalogs catalogs = TileWorldCatalogs.Load(resolved);
            // Validated before the first byte lands, so a bad header (a plane count a region cannot carry, a
            // tile size no load would accept) fails with the validator's message rather than half a world.
            TileWorldValidator.ValidateOrThrow(doc, catalogs);
            var editing = new TileEditingDocument(doc, catalogs, compareSavedContent: UsesVersionWriter);
            if (_saveBackend is { } backend)
                return CreateVersionLocked(editing, lease, explicitRoot, resolved, backend);

            string absolutePath = lease.AbsoluteDirectory;
            var opened = new OpenResult(absolutePath, doc.Id, doc.DisplayName, BuildSummary(editing, absolutePath));
            TileWorldFile.SaveLocked(doc, lease, force: true);
            InstallOpen(editing, absolutePath, explicitRoot, resolved);
            return opened;
        }
    }

    /// <summary>Validates the open world and checks its clearance rules and, when both pass, writes it back to its
    /// own directory and marks the current history position as saved. An invalid world throws and nothing is
    /// written, so the directory never holds a world this engine would refuse to load. A clearance failure throws
    /// with <see cref="TileWorldRefusal.SessionClearanceFailed"/>, the world id, total issue count, all issues,
    /// both mesh-root forms and an owned read-only overlap snapshot. The message lists every issue, one per line.</summary>
    public SaveResult Save() => Save(replace: false);

    /// <summary>Saves the home world and optionally replaces a conflicting revision when fully loaded.</summary>
    public SaveResult Save(bool replace)
    {
        if (_saveBackend is { } backend)
        {
            lock (_lock)
            {
                var editing = RequireOpenLocked();
                return SaveVersionLocked(editing, CurrentPath!, backend, replace, copy: false);
            }
        }
        if (replace) throw new NotSupportedException("Replacing a changed world requires the new save writer.");
        return Save(static (doc, path) => TileWorldFile.SaveWithLock(doc, path, force: false));
    }

    internal SaveResult Save(Func<TileWorldDocument, string, bool> write)
    {
        lock (_lock)
        {
            TileEditingDocument e = RequireOpenLocked();
            ValidateSaveLocked(e);
            string path = CurrentPath!;
            bool exclusive = write(e.Document, path);
            e.MarkSaved();
            WarnIfUnlocked(path, exclusive);
            return new SaveResult(path, TileWorldHash.OfWorld(e.Document));
        }
    }

    void ValidateSaveLocked(TileEditingDocument editing)
    {
        TileWorldValidator.ValidateOrThrow(editing.Document, editing.Catalogs);
        IReadOnlyList<TileWorldIssue> clearance = ClearanceIssuesLocked(editing);
        if (clearance.Count == 0) return;
        throw new TileWorldException(TileWorldRefusal.SessionClearanceFailed,
            $"world '{editing.Document.Id}' has {clearance.Count} clearance {(clearance.Count == 1 ? "issue" : "issues")}:\n" +
            string.Join('\n', clearance.Select(i => $"[{i.Code}] {i.Message}")))
        {
            WorldId = editing.Document.Id,
            IssueCount = clearance.Count,
            Issues = clearance,
            MeshRoot = editing.Document.Clearance!.MeshRoot,
            ResolvedMeshRoot = TileWorldClearance.ResolveMeshRoot(CurrentPath!, editing.Document.Clearance),
            Overlaps = clearance.Where(i => i.Overlap.HasValue).Select(i => i.Overlap!.Value).ToArray(),
        };
    }

    /// <summary>Verifies and finishes a save without opening an editing session.</summary>
    public TileWorldFinishSaveResult FinishSave(string path) => FinishSave(path, TileWorldFiles.FinishSaveWithLock);

    internal TileWorldFinishSaveResult FinishSave(string path,
        Func<string, (TileWorldFinishSaveResult Result, bool Exclusive)> finish)
    {
        var (result, exclusive) = finish(path);
        WarnIfUnlocked(path, exclusive);
        return result;
    }

    static void WarnIfUnlocked(string path, bool exclusive)
    {
        if (!exclusive)
            Warn($"{path}: this drive does not support save locks. Save with one writer at a time.");
    }

    static void Warn(string message)
    {
        try { Console.Error.WriteLine(message); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
    }

    /// <summary>A flat summary of the open world: identity, geometry, counts, hash and editing state.</summary>
    public WorldSummary Summary()
    {
        lock (_lock)
        {
            RequireOpenLocked();
            return BuildSummary(_editing!, CurrentPath!);
        }
    }

    /// <summary>Validates the open world against its catalogs, then its clearance rules against its meshes,
    /// reporting every issue as <c>[code] message</c> rather than throwing, so a client can ask what is wrong
    /// without a failed call.</summary>
    public ValidateResult Validate()
    {
        lock (_lock)
        {
            TileEditingDocument e = RequireOpenLocked();
            IReadOnlyList<TileWorldIssue> issues =
                TileWorldValidator.Validate(e.Document, e.Catalogs).Concat(ClearanceIssuesLocked(e)).ToArray();
            return new ValidateResult(issues.Count == 0,
                issues.Select(i => $"[{i.Code}] {i.Message}").ToArray());
        }
    }

    /// <summary>The open world's clearance issues against the meshes under its resolved mesh root, empty when it
    /// declares no rules. A mesh root that is not a directory is one <c>clearance.mesh</c> issue, so a typo in the
    /// root never reads as a world with nothing to check.
    ///
    /// <para>One mesh source serves the open world while its resolved mesh root stays the same (see
    /// <see cref="ClearanceMeshes"/>). It re-reads a glb whose last write time or length changed and probes a missing
    /// one again on every check, so a glb exported or re-exported while the world is open is seen at the next
    /// check.</para></summary>
    /// <exception cref="TileWorldException">No world is open.</exception>
    public IReadOnlyList<TileWorldIssue> ClearanceIssues()
    {
        lock (_lock) return ClearanceIssuesLocked(RequireOpenLocked());
    }

    /// <summary>The mesh source the last clearance check used, or null before one has run on this open world.
    /// Exposed for the tests that pin its reuse.</summary>
    internal ITileMeshGeometry? ClearanceMeshes { get { lock (_lock) return _clearanceMeshes; } }

    IReadOnlyList<TileWorldIssue> ClearanceIssuesLocked(TileEditingDocument e)
    {
        if (e.Document.Clearance is not { Rules.Count: > 0 } settings) return Array.Empty<TileWorldIssue>();
        string contentRoot = CurrentContentRoot!;
        string root;
        try { root = TileEditContentPaths.Resolve(contentRoot, CurrentPath!, settings.MeshRoot); }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.WorldFilePathUnsafe)
        {
            return [new TileWorldIssue(TileWorldClearance.MeshCode, ex.Message, null, null)];
        }
        catch (TileWorldException ex) when (ex.Reason == TileWorldRefusal.CatalogReadFailed)
        {
            string message = TileEditContentPaths.MeshReadError(settings.MeshRoot, ex);
            return [new TileWorldIssue(TileWorldClearance.MeshCode, message, null, null)];
        }
        if (!Directory.Exists(root))
            return new[]
            {
                new TileWorldIssue(TileWorldClearance.MeshCode,
                    $"mesh root '{settings.MeshRoot}' resolves to '{root}', which is not a directory", null, null),
            };
        if (_clearanceMeshes is null || _clearanceScope != (contentRoot, root))
        {
            _clearanceMeshes = new TileEditClearanceMesh(contentRoot, root);
            _clearanceScope = (contentRoot, root);
        }
        return TileWorldClearance.Check(e.Document, e.Catalogs, _clearanceMeshes);
    }

    /// <summary>Runs <paramref name="fn"/> against the open editing document under the session lock, which is
    /// how every query and every render reads the world.</summary>
    public T Read<T>(Func<TileEditingDocument, T> fn)
    {
        ArgumentNullException.ThrowIfNull(fn);
        lock (_lock)
        {
            return fn(RequireOpenLocked());
        }
    }

    /// <summary>Runs <paramref name="edit"/> against the open catalogs under the session lock, for a caller that
    /// rewrites catalog FILES, then loads every catalog file again from the world's resolved paths under the same
    /// lock and refreshes ONLY <c>collisionHeight</c> on the open archetypes, so the next verb reads the heights now
    /// on disk without a <c>world_open</c>. Any other catalog edit made outside the tool still needs
    /// <c>world_open</c>.
    ///
    /// <para>The editing document, its undo history, its dirty flag and its baked collision map stay as they were:
    /// no baked collision reads a height, and rebuilding the document to swap its catalogs would drop the history
    /// and report unsaved edits as saved.</para>
    ///
    /// <para>The refresh runs only when <paramref name="wroteFiles"/> says the edit wrote a file, so an edit that
    /// wrote nothing never reports a refresh failure. When the edit succeeded but the refresh fails (a catalog file
    /// no longer loads), the edit's result is not lost: <paramref name="refreshFailed"/> gets it with the loader's
    /// exception and returns what the caller reports. When the edit itself throws, the refresh is still attempted,
    /// since a failed edit may already have written a file, and the edit's own exception is the one that
    /// propagates.</para></summary>
    /// <exception cref="TileWorldException">No world is open.</exception>
    public T EditCatalogFiles<T>(Func<TileWorldCatalogs, T> edit, Func<T, bool> wroteFiles,
        Func<T, TileWorldException, T> refreshFailed)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(wroteFiles);
        ArgumentNullException.ThrowIfNull(refreshFailed);
        lock (_lock)
        {
            TileEditingDocument e = RequireOpenLocked();
            T result;
            try
            {
                result = edit(e.Catalogs);
            }
            catch
            {
                // An edit that failed part way may already have written a file, so the session still follows the
                // disk. The edit's own failure is the one reported.
                try { ReloadCollisionHeightsLocked(e); }
                catch (TileWorldException) { }
                throw;
            }
            if (!wroteFiles(result)) return result;
            try
            {
                ReloadCollisionHeightsLocked(e);
            }
            catch (TileWorldException ex)
            {
                return refreshFailed(result, ex);
            }
            return result;
        }
    }

    void ReloadCollisionHeightsLocked(TileEditingDocument e)
    {
        TileWorldCatalogs reloaded = TileWorldCatalogs.Load(ResolvedCatalogsLocked());
        foreach (TileObjectArchetype live in e.Catalogs.Archetypes.Values)
        {
            if (reloaded.Archetype(live.Id) is { } fresh) live.CollisionHeight = fresh.CollisionHeight;
        }
    }

    /// <summary>The one mutation entry point: <paramref name="build"/> reads the open document and returns the
    /// command that expresses the edit, and that command is executed under the same lock acquisition, so nothing
    /// can move between the read and the apply. A builder or an apply that throws propagates untouched, leaving
    /// the document exactly as it was (the command layer's own guarantee), and the returned result carries the
    /// rects the edit touched before they are acknowledged.
    ///
    /// <para>The gesture is SEALED after every command, so each call lands as its own undo step. This is the
    /// one place the tool deliberately parts company with the GUI: coalescing exists so a drag of a hundred
    /// mouse-move events undoes in one go, but over MCP each call is a discrete instruction a client issued on
    /// purpose, and two <c>object_move</c> calls that quietly became one undo step would leave a client unable
    /// to step back through its own edits. A GUI drag tool (R5) drives <see cref="TileEditingDocument"/>
    /// directly and keeps the coalescing.</para></summary>
    /// <exception cref="ArgumentOutOfRangeException">The command reports a dirty rect on a plane the world does
    /// not have.</exception>
    public MutationResult Execute(Func<TileEditingDocument, ITileCommand> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        lock (_lock)
        {
            TileEditingDocument e = RequireOpenLocked();
            ITileCommand command = build(e);
            e.Execute(command);
            // After the execute, not before: the barrier stops the NEXT command merging into this one, and
            // raising it first would only stop this one merging into whatever came before.
            e.SealGesture();
            DirtyRectInfo[] rects = TakeRebuildsLocked(e);
            return new MutationResult(command.Label, e.IsDirty, e.History.UndoDepth,
                TileWorldHash.OfWorld(e.Document), rects);
        }
    }

    /// <summary>Undoes up to <paramref name="steps"/> commands, stopping early when the stack runs out, and
    /// reports how many actually moved.</summary>
    public UndoResult Undo(int steps = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(steps, 1);
        lock (_lock)
        {
            TileEditingDocument e = RequireOpenLocked();
            int moved = 0;
            while (moved < steps && e.Undo()) moved++;
            return BuildUndoResultLocked(e, moved);
        }
    }

    /// <summary>Redoes up to <paramref name="steps"/> commands, stopping early when the stack runs out, and
    /// reports how many actually moved.</summary>
    public UndoResult Redo(int steps = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(steps, 1);
        lock (_lock)
        {
            TileEditingDocument e = RequireOpenLocked();
            int moved = 0;
            while (moved < steps && e.Redo()) moved++;
            return BuildUndoResultLocked(e, moved);
        }
    }

    /// <summary>Ends the current gesture. <see cref="Execute"/> already seals after every command, so over MCP
    /// this is a no-op kept for the callers that want to say so explicitly.</summary>
    public void SealGesture()
    {
        lock (_lock) RequireOpenLocked().SealGesture();
    }

    /// <summary>Throws <see cref="TileWorldRefusal.SessionNotOpen"/> when no world is open, with
    /// <see cref="TileWorldException.RequiredTools"/> naming world_open and world_create. Every other member
    /// calls this for itself, so a client never has to.</summary>
    /// <exception cref="TileWorldException">No world is open.</exception>
    public void RequireOpen()
    {
        lock (_lock) RequireOpenLocked();
    }

    /// <summary>Throws unless <paramref name="plane"/> is one the open world has, naming the legal range.
    ///
    /// <para>Lives here rather than on one service because BOTH sides need it and for the same reason: anything
    /// that reads the DERIVED collision map gets <c>Blocked</c> back for a plane the world does not have, by
    /// design (an unloaded region has to read as a wall rather than as a void), so a caller handed a plane out
    /// of range would get a plausible map of solid rock, or a mutation that silently skipped every tile,
    /// instead of an error. Layers read through the document, which throws for itself.</para></summary>
    /// <exception cref="TileWorldException">No world is open, which is the more fundamental complaint and is
    /// therefore reported first.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The plane is outside the world's range.</exception>
    public void RequirePlane(int plane)
    {
        lock (_lock)
        {
            int planes = RequireOpenLocked().Document.PlaneCount;
            if ((uint)plane >= (uint)planes)
                throw new ArgumentOutOfRangeException(nameof(plane), plane,
                    $"the world has {planes} planes, so the plane must be 0..{planes - 1}.");
        }
    }

    /// <summary>Turns a caller-supplied path into a normalised absolute one: a relative path resolves against
    /// the open world's directory, the same rule the manifest's catalog entries follow, and a rooted one is
    /// normalised as it stands so an echoed path never carries a <c>..</c> segment back to the client.
    ///
    /// <para>Requires an open world, which is the point rather than a side effect: every verb that touches the
    /// filesystem comes through here, and without a world there is no directory to be relative TO. Falling back
    /// to the process working directory would let a closed session read and enumerate whatever the MCP client
    /// happened to launch the server in.</para></summary>
    /// <exception cref="TileWorldException">No world is open.</exception>
    public string ResolvePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        lock (_lock)
        {
            RequireOpenLocked();
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(CurrentPath!, path));
        }
    }

    /// <summary>Whether a world is currently open.</summary>
    public bool HasDocument { get { lock (_lock) return _editing is not null; } }

    /// <summary>The directory of the open world, or null when none is open.</summary>
    public string? DocumentPath { get { lock (_lock) return CurrentPath; } }

    /// <summary>The catalog paths the open world resolved to, absolute, in manifest order.</summary>
    public IReadOnlyList<string> CatalogPaths { get { lock (_lock) return ResolvedCatalogsLocked(); } }

    IReadOnlyList<string> ResolvedCatalogsLocked() => CurrentPath is { } home && home != _openedPath
        ? TileEditContentPaths.Catalogs(home, CurrentContentRoot!, _editing!.Document.CatalogPaths)
        : _catalogPaths;

    /// <summary>The open editing document, or null when none is open. Exposed for the tests and for the verbs
    /// that need the document's own types: everything that MUTATES still goes through <see cref="Execute"/>.</summary>
    public TileEditingDocument? Editing { get { lock (_lock) return _editing; } }

    string? ExplicitContentRoot(string? supplied) =>
        supplied is null ? _defaultContentRoot : Path.GetFullPath(supplied);

    static bool ManifestEntryExists(string path)
    {
        try { _ = File.GetAttributes(TileWorldFile.ManifestPath(path)); }
        catch (FileNotFoundException) { return false; }
        return true;
    }

    OpenResult OpenLocked(TileWorldDocument doc, TileWorldCatalogs catalogs, string absolutePath,
        string? explicitRoot, IReadOnlyList<string> resolved)
    {
        var editing = new TileEditingDocument(doc, catalogs, compareSavedContent: UsesVersionWriter);
        var opened = new OpenResult(absolutePath, doc.Id, doc.DisplayName, BuildSummary(editing, absolutePath));
        InstallOpen(editing, absolutePath, explicitRoot, resolved);
        return opened;
    }

    void InstallOpen(TileEditingDocument editing, string absolutePath, string? explicitRoot, IReadOnlyList<string> resolved)
    {
        _editing = editing;
        _openedPath = absolutePath;
        _explicitContentRoot = explicitRoot;
        _catalogPaths = resolved;
        _clearanceMeshes = null;
        _clearanceScope = null;
    }

    // The rects accumulated since the last acknowledgement, handed to the caller and cleared. Every mutation
    // path takes them, so one verb's report can never carry the rects of the verb before it.
    static DirtyRectInfo[] TakeRebuildsLocked(TileEditingDocument e)
    {
        DirtyRectInfo[] rects = e.PendingRebuilds
            .Select(d => new DirtyRectInfo(RectInfo.Of(d.Rect), d.Plane)).ToArray();
        e.AcknowledgeRebuilds();
        return rects;
    }

    UndoResult BuildUndoResultLocked(TileEditingDocument e, int moved)
    {
        TakeRebuildsLocked(e);
        return new UndoResult(moved, e.IsDirty, e.History.UndoDepth, e.History.RedoDepth,
            e.History.UndoLabel, e.History.RedoLabel, TileWorldHash.OfWorld(e.Document));
    }

    static WorldSummary BuildSummary(TileEditingDocument e, string path, string? worldHash = null)
    {
        TileWorldDocument d = e.Document;
        return new WorldSummary(d.Id, d.DisplayName, path,
            d.PlaneCount, d.TileSize, d.Regions.Count, d.AllObjects().Count(), d.AllMarkers().Count(),
            worldHash ?? TileWorldHash.OfWorld(d), e.IsDirty, e.History.UndoDepth, e.History.RedoDepth,
            e.History.UndoLabel, e.History.RedoLabel, d.CatalogPaths.ToArray());
    }

    TileEditingDocument RequireOpenLocked() =>
        _editing ?? throw new TileWorldException(TileWorldRefusal.SessionNotOpen,
            "no world is open, call world_open or world_create first")
        { RequiredTools = new[] { "world_open", "world_create" } };
}
