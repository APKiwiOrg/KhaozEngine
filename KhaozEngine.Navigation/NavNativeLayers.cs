using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;

namespace KhaozEngine.Navigation;

/// <summary>Grids in the native form, in unmanaged copies that live for one create call.</summary>
internal sealed unsafe class NavNativeLayers : IDisposable
{
    // A native page is a square of cells, each with its state and its label.
    private const int PageSide = 64, PageCellBytes = 20;

    private readonly List<nint> _blocks = [];

    /// <summary>Copies the grids, with the decisions of a graph when there is one.</summary>
    internal NavNativeLayers(IReadOnlyList<NavGrid> grids, IReadOnlyList<NavTraversalLayer>? decisions)
    {
        Count = grids.Count;
        try
        {
            First = Allocate<khaoz_nav_layer>(Count);
            for (int i = 0; i < Count; i++) First[i] = Layer(grids[i], decisions?[i]);
        }
        catch
        {
            // Nobody else can free the first copies when a later one finds no memory.
            Dispose();
            throw;
        }
    }

    internal khaoz_nav_layer* First { get; }

    internal int Count { get; }

    /// <summary>About what the native map keeps of the grids.</summary>
    internal long Bytes { get; private set; }

    private khaoz_nav_layer Layer(NavGrid grid, NavTraversalLayer? decisions)
    {
        var clearance = Allocate<ushort>(grid.Width * grid.Height);
        ReadOnlySpan<byte> stored = grid.Clearance;
        int pagesWide = Pages(grid.Width);
        var open = new bool[pagesWide * Pages(grid.Height)];
        for (int z = 0, i = 0; z < grid.Height; z++)
            for (int x = 0; x < grid.Width; x++, i++)
            {
                clearance[i] = stored[i];
                if (stored[i] != 0) open[z / PageSide * pagesWide + x / PageSide] = true;
            }
        // The native map makes no page without an open cell.
        Bytes += (long)open.AsSpan().Count(true) * PageSide * PageSide * PageCellBytes;
        (float sin, float cos) = grid.CellYaw;
        return new()
        {
            width = grid.Width,
            height = grid.Height,
            cell_size = grid.CellSize,
            origin_x = grid.OriginX,
            origin_z = grid.OriginZ,
            yaw_radians = grid.YawRadians,
            y_min = grid.YMin,
            y_max = grid.YMax,
            cell_yaw_cosine = cos,
            cell_yaw_sine = sin,
            box_yaw_cosine = Math.Cos(grid.YawRadians),
            box_yaw_sine = Math.Sin(grid.YawRadians),
            clearance = clearance,
            surface_heights = Copy(grid.RawHeights),
            resting_heights = Copy(grid.RawRestingHeights),
            accepted = decisions is null ? null : (byte*)Copy(decisions.AcceptedNodes),
            exits = decisions is null ? null : Copy(decisions.ExitMasks),
        };
    }

    private static int Pages(int side) => (side - 1) / PageSide + 1;

    private T* Allocate<T>(int count) where T : unmanaged
    {
        _blocks.EnsureCapacity(_blocks.Count + 1);
        var block = (T*)NativeMemory.AllocZeroed((nuint)count, (nuint)sizeof(T));
        _blocks.Add((nint)block);
        return block;
    }

    // Null for an empty span, which the native map reads as an absent array.
    private T* Copy<T>(ReadOnlySpan<T> source) where T : unmanaged
    {
        if (source.IsEmpty) return null;
        T* block = Allocate<T>(source.Length);
        source.CopyTo(new Span<T>(block, source.Length));
        return block;
    }

    public void Dispose()
    {
        foreach (nint block in _blocks) NativeMemory.Free((void*)block);
        _blocks.Clear();
    }
}
