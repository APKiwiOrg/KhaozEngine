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
    readonly MapPayloadReadStamps? _previous;
    readonly Dictionary<string, Stamp> _files = new(StringComparer.Ordinal);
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

    internal void Record(string path)
    {
        if (_invalid || !_workspace.Active) return;
        if (Read(path) is not { } current) { Invalidate(); return; }
        if (_files.TryGetValue(path, out var previous))
        {
            if (previous != current) Invalidate();
            return;
        }
        long bytes = 256 + 2L * path.Length;
        if (!_workspace.TryReserve(bytes)) { Invalidate(); return; }
        _bytes += bytes;
        _files.Add(path, current);
    }

    internal void Invalidate() => _invalid = true;
    internal bool Valid => !_invalid && _workspace.Active;
    internal void Keep() => _kept = true;

    internal bool Matches()
    {
        foreach (var file in _files)
            if (Read(file.Key) != file.Value) return false;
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

    internal void Release() => _workspace.Release(_bytes);

    public void Dispose()
    {
        _admission.PayloadReadStamps = _previous;
        if (!_kept) Release();
    }
}
