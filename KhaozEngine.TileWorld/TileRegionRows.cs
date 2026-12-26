using System;
using System.IO;

namespace KhaozEngine.TileWorld;

internal sealed record TileRegionRows(TileRegion Region, ulong Revision, byte[] LayerCoverage,
    bool ObjectsCovered, bool MarkersCovered)
{
    internal const byte AllLayers = 63;

    internal bool CanonicalWritable => ObjectsCovered && MarkersCovered &&
        Array.TrueForAll(LayerCoverage, static mask => mask == AllLayers) &&
        !Region.Objects.Contains(null!) && !Region.Markers.Contains(null!);

    internal static TileRegionRows Stage(TileRegion region, ulong revision = 0)
    {
        var layers = new byte[region.Planes.Length];
        Array.Fill(layers, AllLayers);
        return new(region, revision, layers, true, true);
    }

    /// <summary>The rows of the region. A shared patch leaves the layers out and names them by token.</summary>
    internal byte[] Encode(bool layers = true)
    {
        if (LayerCoverage.Length != Region.Planes.Length) throw new InvalidDataException();
        using var data = new MemoryStream();
        using var w = new TileManifestRows.Writer(data);
        w.Write(0);
        w.Int(1, Region.Coord.Rx); w.Int(2, Region.Coord.Rz); w.U64(3, Revision);
        w.Count(4, Region.Planes.Length);
        for (int i = 0; i < Region.Planes.Length; i++)
        {
            var p = Region.Planes[i];
            byte mask = LayerCoverage[i];
            if (mask > AllLayers) throw new InvalidDataException();
            w.U8(5, mask);
            if (!layers) continue;
            if ((mask & 1) != 0) w.Layer(6, p.Heights);
            if ((mask & 2) != 0) w.Layer(7, p.Underlay);
            if ((mask & 4) != 0) w.Layer(8, p.Overlay);
            if ((mask & 8) != 0) w.Layer(9, p.OverlayShape);
            if ((mask & 16) != 0) w.Layer(10, p.OverlayRotation);
            if ((mask & 32) != 0) w.Layer(11, p.Settings);
        }
        w.Bool(12, ObjectsCovered);
        if (ObjectsCovered)
        {
            w.Count(13, Region.Objects.Count);
            foreach (var obj in Region.Objects)
            {
                w.Bool(14, obj is not null);
                if (obj is null) continue;
                w.Long(15, obj.Id); w.Text(16, obj.ArchetypeId);
                w.Int(17, obj.X); w.Int(18, obj.Z); w.Int(19, obj.Plane); w.Int(20, obj.Rotation);
                w.Tags(21, obj.Tags);
            }
        }
        w.Bool(23, MarkersCovered);
        if (MarkersCovered)
        {
            w.Count(24, Region.Markers.Count);
            foreach (var marker in Region.Markers)
            {
                w.Bool(25, marker is not null);
                if (marker is null) continue;
                w.Text(26, marker.Name); w.Int(27, marker.X); w.Int(28, marker.Z); w.Int(29, marker.Plane);
                w.Tags(30, marker.Tags);
            }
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
        var coverage = new byte[planes];
        for (int i = 0; i < planes; i++)
        {
            byte mask = r.U8(5);
            if (mask > AllLayers) throw new InvalidDataException();
            coverage[i] = mask;
            var p = region.Planes[i];
            if ((mask & 1) != 0) p.Heights = r.Layer<short>(6);
            if ((mask & 2) != 0) p.Underlay = r.Layer<ushort>(7);
            if ((mask & 4) != 0) p.Overlay = r.Layer<ushort>(8);
            if ((mask & 8) != 0) p.OverlayShape = r.Layer<byte>(9);
            if ((mask & 16) != 0) p.OverlayRotation = r.Layer<byte>(10);
            if ((mask & 32) != 0) p.Settings = r.Layer<byte>(11);
        }
        bool objects = r.Bool(12);
        if (objects)
        {
            for (int n = r.Count(13); n > 0; n--)
                region.Objects.Add(!r.Bool(14) ? null! : new TileObject
                {
                    Id = r.Long(15), ArchetypeId = r.Text(16)!, X = r.Int(17), Z = r.Int(18), Plane = r.Int(19),
                    Rotation = r.Int(20), Tags = r.Tags(21),
                });
        }
        bool markers = r.Bool(23);
        if (markers)
        {
            for (int n = r.Count(24); n > 0; n--)
                region.Markers.Add(!r.Bool(25) ? null! : new TileMarker
                {
                    Name = r.Text(26)!, X = r.Int(27), Z = r.Int(28), Plane = r.Int(29), Tags = r.Tags(30),
                });
        }
        r.End();
        return new(region, revision, coverage, objects, markers);
    }
}
