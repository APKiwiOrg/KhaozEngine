using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.Native.Interop;
using KhaozEngine.Primitives;
using KhaozEngine.WorldMap;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;

namespace KhaozEngine.TileWorld.WorldMap;

/// <summary>Samples a held tile lattice and resolves material colours through the source's palette.</summary>
internal sealed unsafe class TileWorldMapSurface
{
    readonly TileStoreHandle _surface;
    readonly TileWorldCatalogs _catalogs;
    readonly float _tileSize;
    readonly ConcurrentDictionary<ushort, Color> _colours = new();
    readonly Dictionary<ushort, Color>? _groundPalette;

    internal TileWorldMapSurface(TileWorldDocument document, TileWorldCatalogs catalogs, int plane, float tileSize,
        IReadOnlyDictionary<ushort, Color>? groundPalette)
    {
        _catalogs = catalogs;
        _tileSize = tileSize;
        _groundPalette = groundPalette is null ? null : new Dictionary<ushort, Color>(groundPalette);
        using var hold = TileNativeWorld.Of(document).HoldCurrent(catalogs);
        ulong lease = hold.ProductLease(out var context), token;
        khaoz_tiles_refusal refusal;
        int status = khaoz_tiles_open_map_surface(lease, &context, plane, &token, &refusal);
        CheckStatus(status, default, refusal);
        _surface = TileStoreHandle.AdoptMapSurface(token);
    }

    internal WorldMapSurfaceGrid Sample(MapRect area, float maxCellSize)
    {
        if (!float.IsFinite(maxCellSize)) throw new ArgumentOutOfRangeException(nameof(maxCellSize));
        int stride = checked((int)MathF.Max(1f, MathF.Floor(maxCellSize / _tileSize)));
        TileRect rect = TileWorldMapSource.TilesCovering(area, _tileSize);
        int left = checked((int)Math.Floor((double)rect.X / stride));
        int bottom = checked((int)Math.Floor((double)rect.Z / stride));
        int width = rect.Width <= 0 ? 0 : checked((int)Math.Ceiling((double)rect.X1 / stride) - left);
        int height = rect.Height <= 0 ? 0 : checked((int)Math.Ceiling((double)rect.Z1 / stride) - bottom);
        var grid = new WorldMapSurfaceGrid(new Vector2(checked(left * stride) * _tileSize, checked(bottom * stride) * _tileSize),
            stride * _tileSize, width, height);
        int count = grid.Ground.Length;
        if (count == 0) return grid;
        _ = checked((left + (width - 1)) * stride + stride / 2);
        _ = checked((bottom + (height - 1)) * stride + stride / 2);
        var request = new khaoz_tiles_map_grid
        {
            left = left, bottom = bottom, stride = stride, width = (uint)width, height = (uint)height,
        };
        var cells = ArrayPool<khaoz_tiles_map_cell>.Shared.Rent(count);
        try
        {
            CheckStatus((int)KHAOZ_OK, _surface.Borrow(token => Read(token, request, cells, count)), default);
            uint previous = uint.MaxValue;
            Color colour = default;
            for (int i = 0; i < count; i++)
            {
                var cell = cells[i];
                if (cell.material != previous)
                {
                    previous = cell.material;
                    colour = previous == uint.MaxValue ? default : _colours.GetOrAdd(checked((ushort)previous),
                        static (material, source) => source.ParseColour(material), this);
                }
                grid.Ground[i] = colour;
                grid.SurfaceHeight[i] = cell.height;
                grid.WaterSurface[i] = cell.water;
            }
        }
        finally { ArrayPool<khaoz_tiles_map_cell>.Shared.Return(cells); }
        return grid;
    }

    private static khaoz_tiles_product_outcome Read(ulong token, khaoz_tiles_map_grid request,
        khaoz_tiles_map_cell[] cells, int count)
    {
        fixed (khaoz_tiles_map_cell* buffer = cells)
        {
            khaoz_tiles_product_outcome outcome;
            int status = khaoz_tiles_read_map_surface(token, request, buffer, (uint)count, &outcome);
            if (status != (int)KHAOZ_OK) CheckStatus(status, default, default);
            return outcome;
        }
    }

    private static void CheckStatus(int status, in khaoz_tiles_product_outcome outcome, in khaoz_tiles_refusal refusal)
    {
        if (status == (int)KHAOZ_ERROR_OUT_OF_MEMORY) throw new OutOfMemoryException();
        TileProductOutcome.ThrowIfFailed(status, outcome, refusal);
    }

    Color ParseColour(ushort material) => _groundPalette is not null && _groundPalette.TryGetValue(material, out Color colour)
        ? colour : Color.FromHex(_catalogs.Material(material)!.Color);
}
