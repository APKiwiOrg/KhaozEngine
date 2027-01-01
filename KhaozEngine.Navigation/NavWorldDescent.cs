using System;
using System.Text;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.KhaozNative;

namespace KhaozEngine.Navigation;

/// <summary>The record of a drop down a slope, as the file of its source has it, and the columns under both feet. It
/// belongs to the body that read it, so it outlives every change of the map.</summary>
internal sealed unsafe class NavWorldDescent
{
    internal required NavWorldFrame Frame { get; init; }

    /// <summary>The faces by name, each with points of its own.</summary>
    internal required khaoz_nav_descent_face[] Faces { get; init; }

    internal required khaoz_nav_shape_point[] Points { get; init; }

    /// <summary>The world and the name there of what the faces belong to.</summary>
    internal required (string World, string Local)[] Owners { get; init; }

    /// <summary>A bit for each column of the way by Z and X, set where a steep face is within the radius.</summary>
    internal required byte[] Fringe { get; init; }

    internal required khaoz_nav_column_box Way { get; init; }

    /// <summary>Whether each face says where the shapes hold it and how far that is off.</summary>
    internal required bool Drifted { get; init; }

    /// <summary>The most faces that one look at the live shapes takes.</summary>
    internal required int LiveFaces { get; init; }

    internal required khaoz_nav_column_box FromGround { get; init; }

    internal required khaoz_nav_column_box ToGround { get; init; }

    /// <summary>Where the surfaces of each column begin, by Z and X, first those of the source, and the end.</summary>
    internal required uint[] Starts { get; init; }

    internal required khaoz_nav_surface[] Surfaces { get; init; }

    /// <summary>Reads the record that these rows were told the size of, and nothing when the map changed since.</summary>
    internal static NavWorldDescent? Read(NavNativeHandle view, ref khaoz_nav_drop_rows rows, NavWorldFrame frame)
    {
        ref khaoz_nav_descent_rows record = ref rows.descent;
        var starts = new uint[rows.starts_needed];
        var surfaces = new khaoz_nav_surface[rows.surfaces_needed];
        var faces = new khaoz_nav_descent_face[record.faces_needed];
        var points = new khaoz_nav_shape_point[record.points_needed];
        var fringe = new byte[record.fringe_needed];
        Span<khaoz_nav_shape_owner> owners = new khaoz_nav_shape_owner[record.owners_needed];
        Span<byte> names = new byte[record.names_needed];
        fixed (uint* start = starts)
        fixed (khaoz_nav_surface* surface = surfaces)
        fixed (khaoz_nav_descent_face* face = faces)
        fixed (khaoz_nav_shape_point* point = points)
        fixed (byte* bits = fringe)
        fixed (khaoz_nav_shape_owner* owner = owners)
        fixed (byte* text = names)
        fixed (khaoz_nav_drop_rows* all = &rows)
        {
            rows.starts = start;
            rows.start_capacity = (uint)starts.Length;
            rows.surfaces = surface;
            rows.surface_capacity = (uint)surfaces.Length;
            record.faces = face;
            record.face_capacity = (uint)faces.Length;
            record.points = point;
            record.point_capacity = (uint)points.Length;
            record.fringe = bits;
            record.fringe_capacity = (uint)fringe.Length;
            record.owners = owner;
            record.owner_capacity = (uint)owners.Length;
            record.names = text;
            record.name_capacity = (uint)names.Length;
            int status = khaoz_nav_world_read_drop(view.Token, all);
            GC.KeepAlive(view);
            if (status == (int)khaoz_status_code.KHAOZ_ERROR_INSUFFICIENT_CAPACITY) return null;
            NavNativeStatus.ThrowIfFailed(status, "drop");
        }
        if (rows.kind != (uint)khaoz_nav_drop_kind.KHAOZ_NAV_DROP_SLOPE) return null;
        return new()
        {
            Frame = frame,
            Faces = faces,
            Points = points,
            Owners = OwnersOf(owners[..(int)record.owners_needed], names),
            Fringe = fringe,
            Way = record.way,
            Drifted = record.drifted != 0,
            LiveFaces = (int)rows.trial.live_faces,
            FromGround = rows.from_ground,
            ToGround = rows.to_ground,
            Starts = starts,
            Surfaces = surfaces,
        };
    }

    /// <summary>Cuts the names out of the text in which they follow one another.</summary>
    private static (string World, string Local)[] OwnersOf(ReadOnlySpan<khaoz_nav_shape_owner> owners, ReadOnlySpan<byte> names)
    {
        var result = new (string World, string Local)[owners.Length];
        for (int i = 0; i < result.Length; i++)
        {
            khaoz_nav_shape_owner owner = owners[i];
            string world = Encoding.UTF8.GetString(names[..(int)owner.world_bytes]);
            names = names[(int)owner.world_bytes..];
            result[i] = (world, Encoding.UTF8.GetString(names[..(int)owner.local_bytes]));
            names = names[(int)owner.local_bytes..];
        }
        return result;
    }
}
