using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using KhaozEngine.MapDoc.Scene;

namespace KhaozEngine.MapDoc.Storage;

/// <summary>Records the file stamps observed before a pinned payload read, under revocable admission.</summary>
internal sealed class MapPayloadReadStamps : IDisposable
{
    readonly MapSceneAdmission _admission;
    readonly MapPreparationLedger.OptionalWorkspace _workspace;
    MapPayloadReadStamps? _previous;
    Dictionary<(string Root, string RelativePath), Stamp>? _files = new();
    long _bytes;
    bool _kept, _invalid;

    readonly record struct Stamp(long Length, DateTime LastWriteUtc);

    MapPayloadReadStamps(MapSceneAdmission admission, MapPreparationLedger.OptionalWorkspace workspace)
    {
        _admission = admission;
        _workspace = workspace;
        _bytes = 256;
        _previous = admission.PayloadReadStamps;
        admission.PayloadReadStamps = this;
    }

    internal static MapPayloadReadStamps? Begin(MapSceneAdmission admission, MapPreparationLedger.OptionalWorkspace workspace) =>
        workspace.TryReserve(256) ? new(admission, workspace) : null;

    internal void Record(string root, string relativePath, string path)
    {
        if (!Valid || _files is not { } files) return;
        if (Read(path) is not { } current) { Invalidate(); return; }
        var file = (root, relativePath);
        if (files.TryGetValue(file, out var previous))
        {
            if (previous != current) Invalidate();
            return;
        }
        long bytes = 256 + 2L * relativePath.Length;
        if (!_workspace.TryReserve(bytes)) { Invalidate(); return; }
        _bytes += bytes;
        files.Add(file, current);
    }

    internal void Invalidate() => _invalid = true;
    internal bool Valid => !_invalid && _files is not null && _workspace.Active;
    internal int FileCountForTests => _files?.Count ?? 0;
    internal void Keep() => _kept = true;

    internal bool Matches()
    {
        if (!Valid || _files is not { } files) return false;
        foreach (var file in files)
            if (Read(Path.Combine(file.Key.Root, file.Key.RelativePath)) != file.Value) return false;
        return true;
    }

    Stamp? Read(string path)
    {
        var diagnostics = _admission.AcquisitionDiagnostics;
        long started = diagnostics is null ? 0 : Stopwatch.GetTimestamp();
        try
        {
            var info = new FileInfo(path);
            return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) == 0
                ? new(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (diagnostics is not null) diagnostics.PayloadStampTicks += Stopwatch.GetTimestamp() - started;
        }
    }

    internal void DiscardActive(MapPreparationLedger.OptionalWorkspace workspace)
    {
        for (var capture = this; capture is not null; capture = capture._previous)
            if (ReferenceEquals(capture._workspace, workspace)) capture.Discard();
    }

    // The optional workspace releases the discarded bytes in one step.
    internal void Discard()
    {
        _files = null;
        _bytes = 0;
    }

    internal void Release()
    {
        long bytes = _bytes;
        Discard();
        if (bytes != 0) _workspace.Release(bytes);
    }

    public void Dispose()
    {
        _admission.PayloadReadStamps = _previous;
        _previous = null;
        if (!_kept) Release();
    }
}
