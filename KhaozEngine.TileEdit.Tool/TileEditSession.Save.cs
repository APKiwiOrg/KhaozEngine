using System;
using System.Collections.Generic;
using System.IO;
using KhaozEngine.TileWorld;
using KhaozEngine.TileWorld.Editing;

namespace KhaozEngine.TileEdit;

public sealed partial class TileEditSession
{
    internal bool UsesVersionWriter => _saveBackend is not null;

    /// <summary>Saves a copy without moving the editor's home save point.</summary>
    public SaveResult SaveCopy(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        lock (_lock)
        {
            TileEditingDocument editing = RequireOpenLocked();
            var backend = _saveBackend ?? throw new NotSupportedException("Saving a copy requires the new save writer.");
            return SaveVersionLocked(editing, path, backend, replace: false, copy: true);
        }
    }

    private SaveResult SaveVersionLocked(TileEditingDocument editing, string path, ITileSaveBackend backend,
        bool replace, bool copy)
    {
        bool create = copy || editing.Document.SaveState.Home is null;
        if (!create && !Directory.Exists(path))
            throw new TileWorldException(TileWorldRefusal.WorldSaveLockUnavailable,
                $"{TileRefusalDetails.Location(path)}: the home directory is unavailable.")
            { WorldDirectory = path, SourceName = path, SaveOutcome = TileWorldSaveOutcome.Refused };
        ValidateSaveLocked(editing);
        SaveResult result;
        bool exclusive;
        using (var lease = AcquireSaveLock(path, create))
        using (var pending = TilePendingSave.Prepare(editing.Document, lease, backend, force: false, replace, copyOnly: copy))
        {
            result = new(lease.AbsoluteDirectory, pending.WorldHash)
            {
                UnresolvedCatalogPaths = copy ? UnresolvedCatalogs(editing.Document, lease.AbsoluteDirectory) : null,
            };
            var outcome = pending.Commit();
            if (pending.AtHome && outcome is TileWorldSaveOutcome.Saved or TileWorldSaveOutcome.SavedWithLeftovers)
                editing.MarkSaved();
            pending.ThrowIfFailed(outcome);
            exclusive = lease.Exclusive;
        }
        WarnIfUnlocked(path, exclusive);
        return result;
    }

    private static TileSaveLock AcquireSaveLock(string path, bool create)
    {
        try { return TileSaveLock.Acquire(path, create); }
        catch (TileWorldException error)
        {
            throw error.WithSaveResult(error.Message, path, TileWorldSaveOutcome.Refused);
        }
    }

    private OpenResult CreateVersionLocked(TileEditingDocument editing, TileSaveLock lease,
        string? explicitRoot, IReadOnlyList<string> resolved, ITileSaveBackend backend)
    {
        var doc = editing.Document;
        using var pending = TilePendingSave.Prepare(doc, lease, backend, force: true, replace: false, create: true);
        string path = lease.AbsoluteDirectory;
        var opened = new OpenResult(path, doc.Id, doc.DisplayName, BuildSummary(editing, path, pending.WorldHash));
        var outcome = pending.Commit();
        if (outcome is TileWorldSaveOutcome.Saved or TileWorldSaveOutcome.SavedWithLeftovers)
        {
            editing.MarkSaved();
            InstallOpen(editing, path, explicitRoot, resolved);
        }
        pending.ThrowIfFailed(outcome);
        return opened;
    }

    private IReadOnlyList<string> UnresolvedCatalogs(TileWorldDocument doc, string directory)
    {
        var missing = new List<string>();
        string root = _explicitContentRoot ?? directory;
        foreach (string path in doc.CatalogPaths)
        {
            try
            {
                string resolved = TileEditContentPaths.Resolve(root, directory, path);
                if (!File.Exists(resolved)) missing.Add(path);
            }
            catch (TileWorldException error) when (error.Reason is TileWorldRefusal.WorldFilePathUnsafe or TileWorldRefusal.CatalogReadFailed)
            {
                missing.Add(path);
            }
        }
        return missing.AsReadOnly();
    }
}
