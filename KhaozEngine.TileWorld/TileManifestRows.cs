using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using static KhaozEngine.TileWorld.TileLiveImage;

namespace KhaozEngine.TileWorld;

internal enum TileBlockAction : byte { Keep = 0, Clear = 1, Replace = 2 }

internal sealed record TileManifestRows(TileWorldManifest Manifest, string SourceName,
    TileBlockAction Foliage, TileBlockAction Clearance)
{
    private const byte ScalarText = 11, RawUtf16LE = 0x10;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static TileManifestRows Stage(TileWorldManifest manifest, string sourceName) => new(manifest, sourceName,
        manifest.FoliageLayers is null ? TileBlockAction.Clear : TileBlockAction.Replace,
        manifest.Clearance is null ? TileBlockAction.Clear : TileBlockAction.Replace);

    internal static TileManifestRows Stage(TileWorldDocument doc, in TileReadScope scope)
    {
        var m = new TileWorldManifest
        {
            FormatVersion = TileWorldFile.CurrentFormatVersion, Id = doc.Id, DisplayName = doc.DisplayName,
            TileSize = doc.TileSize, PlaneHeight = doc.PlaneHeight, PlaneCount = doc.PlaneCount,
            NextObjectId = doc.NextObjectId, CatalogPaths = doc.CatalogPaths,
        };
        foreach (var (coord, hash) in doc.UnloadedRegionHashes)
            m.Regions.Add(new() { Rx = coord.Rx, Rz = coord.Rz, Hash = hash });
        if (doc.Source is { } source)
            foreach (var marker in source.CopyIndex().Markers.Values)
                m.Markers.Add(new() { Name = marker.Name, X = marker.X, Z = marker.Z, Plane = marker.Plane, Tags = marker.Tags });
        if (scope.Foliage && doc.FoliageLayers.Count != 0)
        {
            m.FoliageLayers = [];
            for (int i = 0; i < doc.FoliageLayers.Count; i++)
                m.FoliageLayers.Add(TileWorldFile.FoliageToDto(doc.FoliageLayers[i]));
        }
        if (scope.Clearance && doc.Clearance is { } clearance) m.Clearance = TileWorldFile.ClearanceToDto(clearance);
        var rows = Stage(m, "");
        return rows with
        {
            Foliage = scope.Foliage ? rows.Foliage : TileBlockAction.Keep,
            Clearance = scope.Clearance ? rows.Clearance : TileBlockAction.Keep,
        };
    }

    internal bool Matches(TileWorldDocument doc, in TileReadScope scope)
    {
        var m = Manifest;
        if (m.Id != doc.Id || m.DisplayName != doc.DisplayName || !SameBits(m.TileSize, doc.TileSize) ||
            !SameBits(m.PlaneHeight, doc.PlaneHeight) || m.PlaneCount != doc.PlaneCount ||
            m.NextObjectId != doc.NextObjectId || !TileRegionImage.SameTags(m.CatalogPaths, doc.CatalogPaths) ||
            m.Regions.Count != doc.UnloadedRegionHashes.Count) return false;
        int index = 0;
        foreach (var (coord, hash) in doc.UnloadedRegionHashes)
        {
            var row = m.Regions[index++];
            if (row.Rx != coord.Rx || row.Rz != coord.Rz || row.Hash != hash) return false;
        }
        if (doc.Source is { } source ? !source.MatchesIndex(m.Markers) : m.Markers.Count != 0) return false;
        if (scope.Foliage)
        {
            if (Foliage == TileBlockAction.Keep || (m.FoliageLayers?.Count ?? 0) != doc.FoliageLayers.Count) return false;
            for (int i = 0; i < doc.FoliageLayers.Count; i++)
                if (!SameLayer(m.FoliageLayers![i], doc.FoliageLayers[i])) return false;
        }
        if (!scope.Clearance) return true;
        if (Clearance == TileBlockAction.Keep) return false;
        if (m.Clearance is not { } a || doc.Clearance is not { } b)
            return m.Clearance is null && doc.Clearance is null;
        if (a.MeshRoot != b.MeshRoot || !SameBits(a.CellSize, b.CellSize) || a.WaiverTag != b.WaiverTag ||
            a.Rules.Count != b.Rules.Count) return false;
        for (int i = 0; i < a.Rules.Count; i++)
        {
            var x = a.Rules[i];
            var y = b.Rules[i];
            if (x.Name != y.Name || !SameBits(x.Tolerance, y.Tolerance) ||
                !TileRegionImage.SameTags(x.SubjectTags, y.SubjectTags) ||
                !TileRegionImage.SameTags(x.ObstacleTags, y.ObstacleTags)) return false;
        }
        return true;
    }

    private static bool SameLayer(TileFoliageLayerDto a, TileFoliageLayer b)
    {
        if (a.Id != b.Id || a.Plane != b.Plane || !SameBits(a.OriginX, b.OriginX) || !SameBits(a.OriginZ, b.OriginZ) ||
            !SameBits(a.CellSize, b.CellSize) || a.Width != b.Width || a.Height != b.Height || a.Seed != b.Seed ||
            !SameBits(a.Spacing, b.Spacing) || !SameBits(a.ScaleMin, b.ScaleMin) || !SameBits(a.ScaleMax, b.ScaleMax) ||
            !SameBits(a.RootOffset, b.RootOffset) || a.ExcludeIndoors != b.ExcludeIndoors ||
            a.ExcludeSolidObjects != b.ExcludeSolidObjects || !SameBits(a.DoorClearance, b.DoorClearance) ||
            !SameBits(a.EdgeFade, b.EdgeFade) || a.Archetypes.Count != b.Archetypes.Count ||
            a.AllowedUnderlays!.Count != b.AllowedUnderlays.Count) return false;
        for (int i = 0; i < a.Archetypes.Count; i++)
            if (a.Archetypes[i].Id != b.Archetypes[i].Id || !SameBits(a.Archetypes[i].Weight, b.Archetypes[i].Weight))
                return false;
        for (int i = 0; i < a.AllowedUnderlays.Count; i++)
            if (a.AllowedUnderlays[i] != b.AllowedUnderlays[i]) return false;
        for (int z = 0; z < a.Height; z++)
            for (int x = 0; x < a.Width; x++)
                if (a.Density[z * a.Width + x] != b.DensityAt(x, z)) return false;
        return true;
    }

    internal byte[] Encode()
    {
        var m = Manifest;
        using var data = new MemoryStream();
        using var w = new Writer(data);
        w.Write(0);
        w.U32(1, unchecked((uint)m.FormatVersion));
        w.Text(2, m.Id); w.Text(3, m.DisplayName);
        w.Float(4, m.TileSize); w.Int(5, m.PlaneCount); w.Float(6, m.PlaneHeight); w.Long(7, m.NextObjectId);
        w.Count(8, m.CatalogPaths.Count); w.Count(9, m.Regions.Count); w.Count(10, m.Markers.Count);
        foreach (string path in m.CatalogPaths) w.Text(11, path);
        foreach (var r in m.Regions)
        {
            w.Bool(12, true); w.Int(13, r.Rx); w.Int(14, r.Rz); w.Text(15, r.Hash);
        }
        foreach (var marker in m.Markers)
        {
            w.Bool(16, true); w.Text(17, marker.Name); w.Int(18, marker.X); w.Int(19, marker.Z); w.Int(20, marker.Plane);
            w.Tags(21, marker.Tags);
        }
        w.Text(23, m.Schema); w.Text(24, SourceName);
        w.Action(25, Foliage, m.FoliageLayers is not null);
        if (m.FoliageLayers is { } layers)
        {
            w.Count(26, layers.Count);
            foreach (var l in layers)
            {
                w.Text(27, l.Id); w.Int(28, l.Plane); w.Float(29, l.OriginX); w.Float(30, l.OriginZ);
                w.Float(31, l.CellSize); w.Int(32, l.Width); w.Int(33, l.Height); w.Bytes(34, l.Density);
                w.Int(35, l.Seed); w.Float(36, l.Spacing); w.Float(37, l.ScaleMin); w.Float(38, l.ScaleMax);
                w.Float(39, l.RootOffset); w.Count(40, l.Archetypes.Count);
                foreach (var a in l.Archetypes) { w.Text(41, a.Id); w.Float(42, a.Weight); }
                w.Count(43, l.AllowedUnderlays?.Count ?? 0);
                if (l.AllowedUnderlays is { } materials)
                    foreach (ushort material in materials) w.U16(44, material);
                w.Bool(45, l.ExcludeIndoors); w.Bool(46, l.ExcludeSolidObjects);
                w.Float(47, l.DoorClearance); w.Float(48, l.EdgeFade);
            }
        }
        w.Action(49, Clearance, m.Clearance is not null);
        if (m.Clearance is { } c)
        {
            w.Text(50, c.MeshRoot); w.Float(51, c.CellSize ?? TileClearanceSettings.DefaultCellSize);
            w.Text(52, c.WaiverTag); w.Count(53, c.Rules.Count);
            foreach (var rule in c.Rules)
            {
                w.Text(54, rule.Name); w.Float(55, rule.Tolerance ?? 0);
                w.Tags(56, rule.SubjectTags); w.Tags(58, rule.ObstacleTags);
            }
        }
        data.Position = 0;
        w.Write(w.Fields);
        return data.ToArray();
    }

    internal static TileManifestRows Decode(ReadOnlySpan<byte> data)
    {
        var r = new Reader(data);
        var m = new TileWorldManifest
        {
            FormatVersion = unchecked((int)r.U32(1)), Id = r.Text(2)!, DisplayName = r.Text(3)!,
            TileSize = r.Float(4), PlaneCount = r.Int(5), PlaneHeight = r.Float(6), NextObjectId = r.Long(7),
        };
        int paths = r.Count(8), regions = r.Count(9), markers = r.Count(10);
        for (int i = 0; i < paths; i++) m.CatalogPaths.Add(r.Text(11)!);
        var known = new HashSet<RegionCoord>();
        for (int i = 0; i < regions; i++)
        {
            if (!r.Bool(12)) throw new InvalidDataException();
            var key = new RegionCoord(r.Int(13), r.Int(14));
            if (!known.Add(key)) throw new InvalidDataException();
            m.Regions.Add(new() { Rx = key.Rx, Rz = key.Rz, Hash = r.Text(15)! });
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < markers; i++)
        {
            if (!r.Bool(16)) throw new InvalidDataException();
            string name = r.RequiredText(17);
            if (!names.Add(name)) throw new InvalidDataException();
            m.Markers.Add(new()
            {
                Name = name, X = r.Int(18), Z = r.Int(19), Plane = r.Int(20), Tags = r.Tags(21),
            });
        }
        m.Schema = r.Text(23);
        string source = r.RequiredText(24);
        var foliage = r.Action(25);
        if (foliage == TileBlockAction.Replace)
        {
            m.FoliageLayers = [];
            int layers = r.Count(26);
            for (int i = 0; i < layers; i++)
            {
                var l = new TileFoliageLayerDto
                {
                    Id = r.RequiredText(27), Plane = r.Int(28), OriginX = r.Float(29), OriginZ = r.Float(30),
                    CellSize = r.Float(31), Width = r.Int(32), Height = r.Int(33), Density = r.Bytes(34),
                    Seed = r.Int(35), Spacing = r.Float(36), ScaleMin = r.Float(37), ScaleMax = r.Float(38),
                    RootOffset = r.Float(39), AllowedUnderlays = [],
                };
                int archetypes = r.Count(40);
                for (int j = 0; j < archetypes; j++)
                    l.Archetypes.Add(new() { Id = r.RequiredText(41), Weight = r.Float(42) });
                int materials = r.Count(43);
                for (int j = 0; j < materials; j++) l.AllowedUnderlays.Add(r.U16(44));
                l.ExcludeIndoors = r.Bool(45); l.ExcludeSolidObjects = r.Bool(46);
                l.DoorClearance = r.Float(47); l.EdgeFade = r.Float(48);
                m.FoliageLayers.Add(l);
            }
        }
        var clearance = r.Action(49);
        if (clearance == TileBlockAction.Replace)
        {
            m.Clearance = new() { MeshRoot = r.RequiredText(50), CellSize = r.Float(51), WaiverTag = r.Text(52) };
            int rules = r.Count(53);
            for (int i = 0; i < rules; i++)
                m.Clearance.Rules.Add(new()
                {
                    Name = r.RequiredText(54), Tolerance = r.Float(55),
                    SubjectTags = r.Tags(56) ?? throw new InvalidDataException(),
                    ObstacleTags = r.Tags(58) ?? throw new InvalidDataException(),
                });
        }
        r.End();
        return new(m, source, foliage, clearance);
    }

    internal sealed class Writer(Stream data) : BinaryWriter(data, Utf8, leaveOpen: true)
    {
        internal uint Fields { get; private set; }
        private void Header(uint id, byte type, int size, bool present = true)
        {
            Write(id); Write(type); Write(present); Write(size);
            Fields = checked(Fields + 1);
        }

        internal void Bool(uint id, bool value) { Header(id, 1, 1); Write(value); }
        internal void U16(uint id, ushort value) { Header(id, 3, 2); Write(value); }
        internal void U32(uint id, uint value) { Header(id, 4, 4); Write(value); }
        internal void U64(uint id, ulong value) { Header(id, 5, 8); Write(value); }
        internal void U8(uint id, byte value) { Header(id, 2, 1); Write(value); }
        internal void Count(uint id, int count) => U32(id, checked((uint)count));
        internal void Int(uint id, int value) { Header(id, 7, 4); Write(value); }
        internal void Long(uint id, long value) { Header(id, 8, 8); Write(value); }
        internal void Float(uint id, float value) { Header(id, 9, 4); Write(value); }
        internal void Bytes(uint id, byte[] value) { Header(id, 12, value.Length); Write(value); }

        internal void Layer<T>(uint id, T[]? values) where T : unmanaged, IBinaryInteger<T>
        {
            if (values is null) { Header(id, 12, 0, false); return; }
            if (values is byte[] bytes) { Bytes(id, bytes); return; }
            Header(id, 12, checked(values.Length * 2));
            foreach (T value in values) Write(ushort.CreateTruncating(value));
        }

        internal void Text(uint id, string? value)
        {
            if (value is null)
            {
                Header(id, ScalarText, 0, false);
                return;
            }
            if (HasUnpairedSurrogate(value))
            {
                Header(id, RawUtf16LE, checked(value.Length * 2));
                foreach (char unit in value) Write((ushort)unit);
                return;
            }
            byte[] bytes = Utf8.GetBytes(value);
            Header(id, ScalarText, bytes.Length);
            Write(bytes);
        }

        private static bool HasUnpairedSurrogate(string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                if (!char.IsSurrogate(value[i])) continue;
                if (!char.IsSurrogatePair(value, i)) return true;
                i++;
            }
            return false;
        }

        internal void Tags(uint id, List<string>? values)
        {
            if (values is null) { Header(id, 4, 0, false); return; }
            Count(id, values.Count);
            foreach (var tag in values) Text(id + 1, tag);
        }

        internal void Action(uint id, TileBlockAction action, bool present)
        {
            if (action > TileBlockAction.Replace || (action == TileBlockAction.Replace) != present)
                throw new InvalidDataException();
            Header(id, 2, 1);
            Write((byte)action);
        }
    }

    internal ref struct Reader
    {
        private ReadOnlySpan<byte> _data;
        private uint _remaining;

        internal Reader(ReadOnlySpan<byte> data)
        {
            if (data.Length < 4) throw new InvalidDataException();
            _remaining = BinaryPrimitives.ReadUInt32LittleEndian(data);
            _data = data[4..];
        }

        private ReadOnlySpan<byte> Take(uint id, byte type, int? width = null) =>
            Take(id, type, out _, width, nullable: false);

        private ReadOnlySpan<byte> Take(uint id, byte type, out bool present, int? width = null, bool nullable = true)
        {
            if (_remaining == 0 || _data.Length < 10 || BinaryPrimitives.ReadUInt32LittleEndian(_data) != id ||
                _data[4] != type || _data[5] > 1) throw new InvalidDataException();
            present = _data[5] != 0;
            int length = BinaryPrimitives.ReadInt32LittleEndian(_data[6..]);
            _data = _data[10..];
            if ((uint)length > (uint)_data.Length || (present ? width.HasValue && width != length : !nullable || length != 0))
                throw new InvalidDataException();
            _remaining--;
            var payload = _data[..length];
            _data = _data[length..];
            return payload;
        }

        internal bool Bool(uint id) => Take(id, 1, 1)[0] switch
            { 0 => false, 1 => true, _ => throw new InvalidDataException() };
        internal ushort U16(uint id) => BinaryPrimitives.ReadUInt16LittleEndian(Take(id, 3, 2));
        internal uint U32(uint id) => BinaryPrimitives.ReadUInt32LittleEndian(Take(id, 4, 4));
        internal ulong U64(uint id) => BinaryPrimitives.ReadUInt64LittleEndian(Take(id, 5, 8));
        internal byte U8(uint id) => Take(id, 2, 1)[0];
        internal int Count(uint id)
        {
            uint n = U32(id);
            return n <= _remaining && n <= (uint)_data.Length / 10 ? (int)n : throw new InvalidDataException();
        }
        internal int Int(uint id) => BinaryPrimitives.ReadInt32LittleEndian(Take(id, 7, 4));
        internal long Long(uint id) => BinaryPrimitives.ReadInt64LittleEndian(Take(id, 8, 8));
        internal float Float(uint id) => BinaryPrimitives.ReadSingleLittleEndian(Take(id, 9, 4));
        internal byte[] Bytes(uint id) => Take(id, 12).ToArray();
        internal string RequiredText(uint id) => Text(id) ?? throw new InvalidDataException();

        internal T[]? Layer<T>(uint id) where T : unmanaged, IBinaryInteger<T>
        {
            var bytes = Take(id, 12, out bool present);
            if (!present) return null;
            if (typeof(T) == typeof(byte)) return (T[])(object)bytes.ToArray();
            if ((bytes.Length & 1) != 0) throw new InvalidDataException();
            var result = new T[bytes.Length / 2];
            for (int i = 0; i < result.Length; i++)
                result[i] = T.CreateTruncating(BinaryPrimitives.ReadUInt16LittleEndian(bytes[(2 * i)..]));
            return result;
        }

        internal string? Text(uint id)
        {
            bool raw = _data.Length >= 5 && _data[4] == RawUtf16LE;
            var payload = Take(id, raw ? RawUtf16LE : ScalarText, out bool present);
            if (!present) return null;
            if (!raw) return Utf8.GetString(payload);
            if ((payload.Length & 1) != 0) throw new InvalidDataException();
            var units = new char[payload.Length / 2];
            for (int i = 0; i < units.Length; i++)
                units[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(payload[(2 * i)..]);
            return new string(units);
        }

        internal List<string>? Tags(uint id)
        {
            var count = Take(id, 4, out bool present, 4);
            if (!present) return null;
            uint n = BinaryPrimitives.ReadUInt32LittleEndian(count);
            var tags = new List<string>();
            for (uint i = 0; i < n; i++) tags.Add(Text(id + 1)!);
            return tags;
        }

        internal TileBlockAction Action(uint id)
        {
            var action = (TileBlockAction)Take(id, 2, 1)[0];
            return action <= TileBlockAction.Replace ? action : throw new InvalidDataException();
        }

        internal readonly void End()
        {
            if (_remaining != 0 || !_data.IsEmpty) throw new InvalidDataException();
        }
    }
}
