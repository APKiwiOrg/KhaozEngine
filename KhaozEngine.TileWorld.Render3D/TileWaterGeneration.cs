using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using KhaozEngine.Render3D;
using KhaozEngine.TileWorld.Render3D;

namespace KhaozEngine.TileWorld;

// A CPU preparation travels with its ground request, never with the completion-time document. Optical
// fields are built later, from the completed candidate and accepted mesh snapshots of one publication group.
// A preparation captured under a refused displacement carries that Refusal and publishes terrain only.
internal sealed record TileWaterPreparation(WaterPlane[] Planes, TileWaterSourceStamp Stamp, float Padding, WaterLook? Look,
    TileWaterOpticsFailure? Refusal = null);

/// <summary>Document provenance of one preparation. Tracked entries own their registry epochs while the stamp is
/// referenced by a resident generation, pending request or refusal. Availability identities also detect source
/// changes made between stream notification and preparation.</summary>
internal sealed class TileWaterSourceStamp
{
    internal readonly record struct Entry(TileWaterOpticsDependency Dependency, long Epoch, TileRegion? Region,
        byte Availability);
    readonly Entry[] _entries;
    readonly float _tileSize, _planeHeight;

    /// <summary>A null registry is the untracked default policy. It records document scale only.</summary>
    internal TileWaterSourceStamp(TileWorldDocument document, IEnumerable<TileWaterOpticsDependency> dependencies,
        TileWaterDependencyRegistry? registry)
    {
        _tileSize = document.TileSize;
        _planeHeight = document.PlaneHeight;
        var entries = new List<Entry>();
        if (registry is not null)
            foreach (TileWaterOpticsDependency dependency in dependencies)
                entries.Add(new Entry(dependency, dependency.Plane is null ? 0 : registry.Acquire(dependency),
                    document.GetRegion(dependency.Region), TileGroundHeightWitness.Availability(document, dependency.Region)));
        _entries = entries.ToArray();
    }

    internal ReadOnlySpan<Entry> Entries => _entries;

    internal bool ScaleIsCurrent(TileWorldDocument document) =>
        _tileSize == document.TileSize && _planeHeight == document.PlaneHeight;

    // An availability entry holds the region it saw, so an announcement that changed nothing leaves it current.
    internal bool IsCurrent(TileWorldDocument document, TileWaterDependencyRegistry? registry)
    {
        if (!ScaleIsCurrent(document)) return false;
        foreach (Entry entry in _entries)
            if (registry is null || (entry.Dependency.Plane is null
                ? entry.Availability != TileGroundHeightWitness.Availability(document, entry.Dependency.Region) ||
                    !ReferenceEquals(entry.Region, document.GetRegion(entry.Dependency.Region))
                : !registry.IsCurrent(entry.Dependency, entry.Epoch)))
                return false;
        return true;
    }
}

// Owns each unique reference-level field once, regardless of the number of row-run submissions.
internal sealed class TileWaterGeneration : IDisposable
{
    readonly ITileWorldWaterTriangleOpticsScene? _scene;
    readonly List<WaterOpticsHandle> _handles;
    internal TileWaterPreparation Preparation { get; }
    internal TileWaterTriangleBuild[] Fields { get; }
    // Identities only. A generation never retains another region's surface payload.
    internal TileGroundSurfaceId[] Sources { get; }
    internal TileWaterSourceStamp? Availability { get; }
    internal WaterPlane[] Planes { get; }
    internal WaterLook? Look { get; private set; }

    /// <summary>The announced change its region was last queued for, so a failed rebuild is not tried in every frame.</summary>
    internal long QueuedAt { get; set; } = -1;

    /// <summary>The age of the change that put it on the screen.</summary>
    internal long Age { get; init; }
    bool _disposed;

    internal TileWaterGeneration(TileWaterPreparation preparation, TileWaterTriangleOutcome outcome,
        ITileWorldWaterTriangleOpticsScene? scene)
    {
        Preparation = preparation;
        Fields = outcome.Fields;
        Sources = outcome.Sources;
        Availability = outcome.Availability;
        _handles = new List<WaterOpticsHandle>(Fields.Length);
        _scene = scene;
        Planes = (WaterPlane[])preparation.Planes.Clone();
        Look = preparation.Look;
        try
        {
            foreach (TileWaterTriangleBuild field in Fields)
            {
                try { _handles.Add(scene!.LoadWaterOpticsTriangles(field.Field)); }
                catch (WaterOpticsSurfaceException refused) { throw new TileWaterFieldRefusedException(field, refused); }
            }
            for (int i = 0; i < Planes.Length; i++)
                for (int f = 0; f < Fields.Length; f++)
                    if (Planes[i].SurfaceY == Fields[f].Level)
                    {
                        TileWaterTriangleBuild field = Fields[f];
                        Planes[i] = Planes[i].WithOptics(new WaterOpticsBinding(_handles[f], field.Origin, field.Field.Size));
                        break;
                    }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void SetLook(WaterLook? look)
    {
        if (ReferenceEquals(look, Look)) return;
        for (int i = 0; i < Planes.Length; i++)
        {
            WaterPlane p = Planes[i];
            Planes[i] = new WaterPlane(p.CenterX, p.SurfaceY, p.CenterZ, p.HalfExtentX, p.HalfExtentZ, look, p.Optics,
                p.FloorY);
        }
        Look = look;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TileSceneRelease.Each(_handles, _scene!.UnloadWaterOpticsField);
        _handles.Clear();
    }
}

internal static class TileSceneRelease
{
    /// <summary>Releases every item even when one release throws, then lets the first exception go on.</summary>
    internal static void Each<T>(List<T> items, Action<T> release)
    {
        ExceptionDispatchInfo? first = null;
        foreach (T item in items)
        {
            try { release(item); }
            catch (Exception failure) { first ??= ExceptionDispatchInfo.Capture(failure); }
        }
        first?.Throw();
    }
}

/// <summary>The backend refused one field's scalars before allocating. Names that field, so the refusal reports
/// its own reference level and domain.</summary>
internal sealed class TileWaterFieldRefusedException(TileWaterTriangleBuild field, WaterOpticsSurfaceException refused)
    : Exception(refused.Message, refused)
{
    internal TileWaterTriangleBuild Field { get; } = field;
    internal WaterOpticsSurfaceFailure Reason { get; } = refused.Reason;
}
