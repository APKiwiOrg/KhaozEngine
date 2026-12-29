using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;
using static KhaozEngine.Native.Interop.khaoz_status_code;
using static KhaozEngine.Native.Interop.khaoz_tiles_write_reason;

namespace KhaozEngine.TileWorld;

internal static unsafe class TileNativePrefabSave
{
    internal static void Save(TilePrefab prefab, string source, string destination)
    {
        var outcome = TileWorldSaveOutcome.Refused;
        string directory = Path.GetDirectoryName(destination) ?? destination;
        try
        {
            TilePrefabFile.CheckWriteLimits(prefab, source);
            var reply = Publish(prefab, destination, out int status);
            outcome = (TileWorldSaveOutcome)reply.outcome;
            TileNativeRefusal.ThrowIfPrefabSaveFailed(status, reply.refusal, source);
        }
        catch (TileWriteRefusedException error) when (error.Reason == (uint)KHAOZ_TILES_WRITE_PREFAB_PLANES_MISSING)
        {
            throw MissingPlanes(prefab, source, directory, error);
        }
        catch (TileNativeOperationException error)
        {
            var reason = error.Status == KHAOZ_ERROR_INVALID_ARGUMENT
                ? TileWorldRefusal.PrefabJsonMalformed : TileWorldRefusal.WorldSaveIoFailed;
            throw new TileWorldException(reason,
                $"{TileRefusalDetails.Location(source)}: cannot save the prefab. {TileRefusalDetails.Reason(error)}", error)
            { SourceName = source, WorldDirectory = directory, SaveOutcome = outcome };
        }
        catch (TileWorldException error)
        {
            throw error.WithSaveResult(error.Message, directory, outcome);
        }
        if (outcome == TileWorldSaveOutcome.Saved) return;
        throw new TileWorldException(TileWorldRefusal.WorldSaveIoFailed,
            $"{TileRefusalDetails.Location(source)}: the prefab save ended with {outcome}.")
        { SourceName = source, WorldDirectory = directory, SaveOutcome = outcome };
    }

    private static khaoz_tiles_save_reply Publish(TilePrefab prefab, string destination, out int status)
    {
        TileFileHandle.RequireExports();
        byte[] rows = EncodePrefab(prefab);
        khaoz_tiles_save_reply reply = default;
        fixed (char* path = destination)
        fixed (byte* data = rows)
        {
            var file = TileFileHandle.PathView(path, destination.Length);
            var input = new khaoz_tiles_byte_view
            {
                byte_size = (uint)sizeof(khaoz_tiles_byte_view), abi_version = KHAOZ_NATIVE_ABI_VERSION,
                bytes = data, count = (uint)rows.Length,
            };
            status = khaoz_tiles_save_prefab(&file, &input, &reply);
        }
        return reply;
    }

    private static TileWorldException MissingPlanes(TilePrefab prefab, string source, string directory, TileWriteRefusedException error)
    {
        var reason = prefab.Width < 1 || prefab.Height < 1 ? TileWorldRefusal.PrefabSizeNonPositive :
            prefab.PlaneCount < 1 ? TileWorldRefusal.PrefabPlaneCountNonPositive : TileWorldRefusal.PrefabPlaneCountMismatch;
        return new TileWorldException(reason, $"{TileRefusalDetails.Location(source)}: the prefab has no planes list.", error)
        {
            SourceName = source, WorldDirectory = directory, SaveOutcome = TileWorldSaveOutcome.Refused, PrefabName = prefab.Name,
            Width = reason == TileWorldRefusal.PrefabSizeNonPositive ? prefab.Width : null,
            Height = reason == TileWorldRefusal.PrefabSizeNonPositive ? prefab.Height : null,
            PlaneCount = reason == TileWorldRefusal.PrefabPlaneCountNonPositive ? prefab.PlaneCount : null,
            ExpectedPlaneCount = reason == TileWorldRefusal.PrefabPlaneCountMismatch ? prefab.PlaneCount : null,
            ActualPlaneCount = reason == TileWorldRefusal.PrefabPlaneCountMismatch ? 0 : null,
        };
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
}
