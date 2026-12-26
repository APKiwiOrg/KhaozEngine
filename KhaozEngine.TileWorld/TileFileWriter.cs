using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_refusal_family;
using static KhaozEngine.Native.Interop.khaoz_tiles_scalar_presence;

namespace KhaozEngine.TileWorld;

/// <summary>The bytes of one file and the lowercase hex digest returned by the native writer.</summary>
internal readonly record struct TileFileBytes(byte[] Bytes, string Hash);

/// <summary>A value that no file can hold, or that no load would accept again.</summary>
internal sealed class TileWriteRefusedException(khaoz_tiles_refusal_family family, uint reason) :
    InvalidOperationException($"Native tiles refused to write a file ({family}, {reason}).")
{
    /// <summary>The write family, or the world family for what a load refuses too.</summary>
    public khaoz_tiles_refusal_family Family { get; } = family;
    /// <summary>A <see cref="khaoz_tiles_write_reason"/> or a <see cref="TileWorldRefusal"/>, by family.</summary>
    public uint Reason { get; } = reason;
    public RegionCoord? Region { get; init; }
    public int? Plane { get; init; }
    public long? ObjectId { get; init; }
    public string? Field { get; init; }
}

/// <summary>Asks native code for the bytes of tile world files. Only tests do, a save stays with <see cref="TileWorldFile"/>.</summary>
internal static unsafe class TileFileWriter
{
    private const int FirstBuffer = 1 << 18;

    private delegate int Write(byte* dst, uint capacity, khaoz_tiles_file_info* info, khaoz_tiles_refusal* refusal);

    /// <summary>The file of one loaded region. The read has to cover the whole document.</summary>
    internal static TileFileBytes WriteRegion(in TileNativeRead read, RegionCoord key)
    {
        ulong lease = read.ProductLease(out var context);
        var coord = new khaoz_tiles_region_coord { rx = key.Rx, rz = key.Rz };
        return Call(context.expected_lineage, (dst, capacity, info, refusal) =>
            khaoz_tiles_write_region(lease, coord, dst, capacity, info, refusal));
    }

    /// <summary>world.json. A region that is not loaded needs its hash, and a loaded one without a hash gets that of its
    /// native file. The markers are those of the manifest that the save replaces.</summary>
    internal static TileFileBytes WriteManifest(in TileNativeRead read, IReadOnlyCollection<TileWorldManifestRegion> hashes,
        IReadOnlyCollection<TileWorldManifestMarker> markers)
    {
        ulong lease = read.ProductLease(out var context);
        byte[] rows = Encode(w =>
        {
            w.Count(9, hashes.Count);
            w.Count(10, markers.Count);
            foreach (var row in hashes)
            {
                w.Bool(12, true); w.Int(13, row.Rx); w.Int(14, row.Rz); w.Text(15, row.Hash);
            }
            foreach (var marker in markers)
            {
                w.Bool(16, marker is not null);
                if (marker is null) continue;
                w.Text(17, marker.Name); w.Int(18, marker.X); w.Int(19, marker.Z); w.Int(20, marker.Plane);
                w.Tags(21, marker.Tags);
            }
        });
        return Call(context.expected_lineage, (dst, capacity, info, refusal) =>
        {
            fixed (byte* data = rows)
            {
                var input = View(data, rows.Length);
                return khaoz_tiles_write_manifest(lease, &input, dst, capacity, info, refusal);
            }
        });
    }

    internal static TileFileBytes WritePrefab(TilePrefab prefab)
    {
        byte[] rows = EncodePrefab(prefab);
        return Call(0, (dst, capacity, info, refusal) =>
        {
            fixed (byte* data = rows)
            {
                var input = View(data, rows.Length);
                return khaoz_tiles_write_prefab(&input, dst, capacity, info, refusal);
            }
        });
    }

    private static byte[] EncodePrefab(TilePrefab prefab) => Encode(w =>
    {
        w.Text(180, prefab.Name); w.Int(181, prefab.Width); w.Int(182, prefab.Height); w.Int(183, prefab.PlaneCount);
        List(184, prefab.Planes, plane =>
        {
            Layer(187, plane.HeightsRelative); Layer(188, plane.Underlay); Layer(189, plane.Overlay);
            Layer(190, plane.OverlayShape); Layer(191, plane.OverlayRotation); Layer(192, plane.Settings);
        });
        List(193, prefab.Objects, placed =>
        {
            w.Text(196, placed.ArchetypeId); w.Int(197, placed.X); w.Int(198, placed.Z); w.Int(199, placed.Plane);
            w.Int(200, placed.Rotation); w.Int(201, placed.SizeX); w.Int(202, placed.SizeZ); w.Tags(203, placed.Tags);
        });
        List(205, prefab.Markers, marker =>
        {
            w.Text(208, marker.Name); w.Int(209, marker.X); w.Int(210, marker.Z); w.Int(211, marker.Plane); w.Tags(212, marker.Tags);
        });

        void List<T>(uint field, IReadOnlyCollection<T?>? items, Action<T> write) where T : class
        {
            w.Bool(field, items is not null);
            if (items is null) return;
            w.Count(field + 1, items.Count);
            foreach (var item in items)
            {
                w.Bool(field + 2, item is not null);
                if (item is not null) write(item);
            }
        }

        void Layer<T>(uint field, T[]? values) where T : unmanaged, IEquatable<T>
        {
            if (values is null) w.Layer<T>(field, null);
            else w.Bytes(field, MemoryMarshal.AsBytes<T>(values).ToArray());
        }
    });

    private static byte[] Encode(Action<TileManifestRows.Writer> write)
    {
        using var data = new MemoryStream();
        using var w = new TileManifestRows.Writer(data);
        w.Write(0);
        write(w);
        data.Position = 0;
        w.Write(w.Fields);
        return data.ToArray();
    }

    private static khaoz_tiles_byte_view View(byte* data, int count) => new()
    {
        byte_size = (uint)sizeof(khaoz_tiles_byte_view), abi_version = KHAOZ_NATIVE_ABI_VERSION, bytes = data, count = (uint)count,
    };

    private static TileFileBytes Call(ulong lineage, Write write)
    {
        khaoz_tiles_file_info info;
        khaoz_tiles_refusal refusal;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(FirstBuffer);
        try
        {
            int status;
            fixed (byte* dst = buffer) status = write(dst, (uint)buffer.Length, &info, &refusal);
            if (status == (int)KHAOZ_ERROR_INSUFFICIENT_CAPACITY && info.required > buffer.Length)
            {
                byte[] larger = ArrayPool<byte>.Shared.Rent(checked((int)info.required));
                ArrayPool<byte>.Shared.Return(buffer);
                buffer = larger;
                fixed (byte* dst = buffer) status = write(dst, (uint)buffer.Length, &info, &refusal);
            }
            ThrowIfRefused(status, refusal);
            if (info.lineage != lineage || info.written == 0 || info.written != info.required) throw new InvalidDataException();
            return new(buffer.AsSpan(0, (int)info.written).ToArray(), Convert.ToHexStringLower(info.sha256.bytes));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static void ThrowIfRefused(int status, in khaoz_tiles_refusal value)
    {
        bool own = value.family == (byte)KHAOZ_TILES_FAMILY_WRITE;
        if (status != 0 || value.present == 0 || (!own && value.family != (byte)KHAOZ_TILES_FAMILY_WORLD))
        {
            TileNativeRefusal.ThrowIfFailed(status, value);
            return;
        }
        using TileStoreHandle? detail = value.detail == 0 ? null : TileStoreHandle.AdoptRefusalDetail(value.detail);
        throw new TileWriteRefusedException((khaoz_tiles_refusal_family)value.family, value.reason)
        {
            Region = TileNativeRefusal.Has(value, KHAOZ_TILES_HAS_REGION) ? new RegionCoord(value.rx, value.rz) : null,
            Plane = TileNativeRefusal.Has(value, KHAOZ_TILES_HAS_PLANE) ? value.plane : null,
            ObjectId = TileNativeRefusal.Has(value, KHAOZ_TILES_HAS_OBJECT_ID) ? value.object_id : null,
            Field = own ? detail?.Borrow(TileNativeRefusal.ReadField) : null,
        };
    }
}
