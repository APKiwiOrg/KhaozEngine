using System;
using System.IO;

namespace KhaozEngine.TileWorld;

internal sealed record TileRegionRows(TileRegion Region, ulong Revision)
{
    internal const byte AllLayers = 63;

    internal static TileRegionRows Stage(TileRegion region, ulong revision = 0) => new(region, revision);

    internal byte[] Encode()
    {
        using var data = new MemoryStream();
        using var w = new TileManifestRows.Writer(data);
        w.Write(0);
        w.Int(1, Region.Coord.Rx); w.Int(2, Region.Coord.Rz); w.U64(3, Revision);
        w.Count(4, Region.Planes.Length);
        foreach (var plane in Region.Planes)
        {
            w.U8(5, AllLayers);
            w.Layer(6, plane.Heights);
            w.Layer(7, plane.Underlay);
            w.Layer(8, plane.Overlay);
            w.Layer(9, plane.OverlayShape);
            w.Layer(10, plane.OverlayRotation);
            w.Layer(11, plane.Settings);
        }
        w.Bool(12, true);
        w.Count(13, Region.Objects.Count);
        foreach (var obj in Region.Objects)
        {
            w.Bool(14, true);
            w.Long(15, obj.Id); w.Text(16, obj.ArchetypeId);
            w.Int(17, obj.X); w.Int(18, obj.Z); w.Int(19, obj.Plane); w.Int(20, obj.Rotation);
            w.Tags(21, obj.Tags);
        }
        w.Bool(23, true);
        w.Count(24, Region.Markers.Count);
        foreach (var marker in Region.Markers)
        {
            w.Bool(25, true);
            w.Text(26, marker.Name); w.Int(27, marker.X); w.Int(28, marker.Z); w.Int(29, marker.Plane);
            w.Tags(30, marker.Tags);
        }
        data.Position = 0;
        w.Write(w.Fields);
        return data.ToArray();
    }

    internal static TileRegionRows Decode(ReadOnlySpan<byte> data)
    {
        var r = new TileManifestRows.Reader(data);
        var coord = new RegionCoord(r.Int(1), r.Int(2));
        ulong revision = r.U64(3);
        int planes = r.Count(4);
        if (planes == 0) throw new InvalidDataException();
        var region = new TileRegion(coord, planes);
        foreach (var plane in region.Planes)
        {
            if (r.U8(5) != AllLayers) throw new InvalidDataException();
            plane.Heights = r.Layer<short>(6);
            plane.Underlay = r.Layer<ushort>(7);
            plane.Overlay = r.Layer<ushort>(8);
            plane.OverlayShape = r.Layer<byte>(9);
            plane.OverlayRotation = r.Layer<byte>(10);
            plane.Settings = r.Layer<byte>(11);
        }
        if (!r.Bool(12)) throw new InvalidDataException();
        for (int n = r.Count(13); n > 0; n--)
        {
            if (!r.Bool(14)) throw new InvalidDataException();
            region.Objects.Add(new TileObject
            {
                Id = r.Long(15), ArchetypeId = r.Text(16)!, X = r.Int(17), Z = r.Int(18), Plane = r.Int(19),
                Rotation = r.Int(20), Tags = r.Tags(21),
            });
        }
        if (!r.Bool(23)) throw new InvalidDataException();
        for (int n = r.Count(24); n > 0; n--)
        {
            if (!r.Bool(25)) throw new InvalidDataException();
            region.Markers.Add(new TileMarker
            {
                Name = r.Text(26)!, X = r.Int(27), Z = r.Int(28), Plane = r.Int(29), Tags = r.Tags(30),
            });
        }
        r.End();
        return new(region, revision);
    }
}
