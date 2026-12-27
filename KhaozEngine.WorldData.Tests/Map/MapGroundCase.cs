using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using KhaozEngine.MapDoc.Surfaces;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal struct MapGroundRandom
{
    private ulong _state;

    internal MapGroundRandom(ulong seed, int index)
    {
        _state = unchecked(seed + (ulong)index * 0x9e3779b97f4a7c15UL);
        if (_state == 0) _state = 1;
    }

    internal ulong Next()
    {
        _state ^= _state >> 12;
        _state ^= _state << 25;
        _state ^= _state >> 27;
        return unchecked(_state * 2685821657736338717UL);
    }

    internal int Below(int count) => (int)(Next() % (ulong)count);
    internal bool Chance(int of) => Below(of) == 0;
}

internal enum MapGroundTheme { Mixed, Legacy, Divided, Sizes, Large, Far, Heights, Masks, Refusals }

internal readonly record struct MapGroundEdge(int X, int Z, int Edge, int Segments);

/// <summary>One surface, one patch and one compile request, built alike by both sides.</summary>
internal sealed class MapGroundCase
{
    private static readonly int[] UnitTops = [1, 1, 1, 2, 3, 5, 13, 1000000];
    private static readonly int[] UnitBottoms = [1, 1, 1, 2, 7, 17, 64, 1000003];
    private static readonly long[] FarSlots =
    [
        0, 1, -1, 1L << 20, -(1L << 20), 1L << 31, -(1L << 33), 1L << 40, -(1L << 40), (1L << 56) - 1, 1L << 56,
        -(1L << 56), 1L << 57, -(1L << 57), long.MaxValue / 64, long.MinValue / 64, long.MaxValue, long.MinValue,
    ];

    internal string Id = "ground";
    internal int CellTop = 1, CellBottom = 1, HeightTop = 1, HeightBottom = 100, Rows, Datum, Role, Policy, Priority;
    internal long SlotX, SlotZ;
    internal int MinX, MinZ, Width = 1, Depth = 1;
    internal int[] Heights = [];
    internal byte[] Cells = [];
    internal ulong[] Presence = [];
    internal readonly List<MapGroundEdge> Edges = [];
    internal ulong[]? Mask;
    internal int MaxFaces = MapSurfaceCompiler.MaxFacesPerPatch;
    internal bool Logical;

    internal MapPatchKey Key => new("ground", SlotX, SlotZ);

    internal MapSurfaceRef Surface => new(Id,
        new MapLatticeFrame(Unit(CellTop, CellBottom), Unit(HeightTop, HeightBottom), (MapRowDirection)Rows,
            (MapHeightDatum)Datum),
        (MapSurfaceRole)Role, (MapPresencePolicy)Policy, null, null, "")
    { PaintPriority = Priority };

    internal MapSlotCellMask CellMask => Mask is null ? MapSlotCellMask.All : MapSlotCellMask.FromRows(Mask);

    internal static MapRational Unit(int top, int bottom) => top == 0 && bottom == 0 ? default : new(top, bottom);

    internal byte[] Wire()
    {
        var heights = new byte[Heights.Length * 4];
        for (int i = 0; i < Heights.Length; i++) BinaryPrimitives.WriteInt32LittleEndian(heights.AsSpan(i * 4), Heights[i]);
        var presence = new byte[Presence.Length * 8];
        for (int i = 0; i < Presence.Length; i++) BinaryPrimitives.WriteUInt64LittleEndian(presence.AsSpan(i * 8), Presence[i]);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture,
            $"{{\"key\":{{\"surfaceId\":\"ground\",\"slotX\":\"{SlotX}\",\"slotZ\":\"{SlotZ}\"}},\"cellMinX\":{MinX},\"cellMinZ\":{MinZ},");
        text.Append(CultureInfo.InvariantCulture, $"\"width\":{Width},\"depth\":{Depth},\"heights\":\"{Convert.ToBase64String(heights)}\",");
        text.Append(CultureInfo.InvariantCulture,
            $"\"cells\":\"{Convert.ToBase64String(Cells)}\",\"presence\":\"{Convert.ToBase64String(presence)}\",");
        text.Append("\"cornerDependencies\":[],\"edgeSubdivisions\":[");
        text.AppendJoin(',', Edges.Select(e => string.Create(CultureInfo.InvariantCulture,
            $"{{\"cellX\":{e.X},\"cellZ\":{e.Z},\"edge\":{e.Edge},\"segments\":{e.Segments}}}")));
        text.Append("],\"records\":[]}");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    internal bool Present(int x, int z) => (Presence[(z * Width + x) / 64] & (1UL << ((z * Width + x) % 64))) != 0;

    internal static MapGroundCase Make(MapGroundTheme theme, int index)
    {
        var random = new MapGroundRandom(0x6b656d6170UL + (ulong)theme * 0x100000001b3UL, index);
        var made = new MapGroundCase();
        made.ChooseSize(theme, index, ref random);
        made.ChooseSurface(theme, ref random);
        made.ChooseGround(theme, ref random);
        made.ChooseEdges(theme, ref random);
        made.ChooseRequest(theme, ref random);
        return made;
    }

    private void ChooseSize(MapGroundTheme theme, int index, ref MapGroundRandom random)
    {
        if (theme == MapGroundTheme.Sizes)
        {
            Width = index % 64 + 1;
            Depth = index / 64 % 64 + 1;
        }
        else if (theme == MapGroundTheme.Large)
        {
            Width = index % 4 == 3 ? 1 : 64;
            Depth = index % 4 == 2 ? 1 : 64;
        }
        else
        {
            int most = theme == MapGroundTheme.Divided ? 4 : 6;
            Width = random.Below(most) + 1;
            Depth = random.Below(most) + 1;
            if (random.Chance(40)) Width = random.Below(24) + 1;
        }

        MinX = random.Below(64 - Width + 1);
        MinZ = random.Below(64 - Depth + 1);
        if (theme == MapGroundTheme.Far)
        {
            // The first nine slots stay representable with small units.
            SlotX = FarSlots[random.Below(random.Chance(4) ? FarSlots.Length : 9)];
            SlotZ = FarSlots[random.Below(random.Chance(4) ? FarSlots.Length : 9)];
        }
        else
        {
            SlotX = random.Below(7) - 3;
            SlotZ = random.Below(7) - 3;
        }
    }

    private void ChooseSurface(MapGroundTheme theme, ref MapGroundRandom random)
    {
        Role = random.Below(2);
        Rows = random.Below(2);
        Policy = theme == MapGroundTheme.Legacy || (theme != MapGroundTheme.Divided && random.Chance(5)) ? 1 : 0;
        if (theme == MapGroundTheme.Divided && random.Chance(4)) Policy = 1;
        if (Policy == 0)
        {
            (CellTop, CellBottom) = Reduced(ref random);
            (HeightTop, HeightBottom) = Reduced(ref random);
            if (theme == MapGroundTheme.Far && random.Chance(4)) (CellTop, CellBottom) = (int.MaxValue, 1);
            if (theme == MapGroundTheme.Far && random.Chance(6)) (CellTop, CellBottom) = (1, int.MaxValue);
            if (theme == MapGroundTheme.Heights && random.Chance(3)) (HeightTop, HeightBottom) = (int.MaxValue, 1);
            if (theme == MapGroundTheme.Heights && random.Chance(6)) (HeightTop, HeightBottom) = (1, int.MaxValue);
        }
        else
        {
            Rows = 1;
        }

        if (theme != MapGroundTheme.Refusals) return;
        switch (random.Below(8))
        {
            case 0: Id = "other"; break;
            case 1: Role = 3; break;
            case 2: Policy = 2; break;
            case 3: Priority = random.Below(5) - 2; break;
            case 4: Role = 2; Priority = random.Below(3); break;
            case 5: Policy = 1; Rows = random.Below(2); break;
            case 6: Policy = 0; Rows = random.Below(3); Datum = random.Below(2); break;
            default: break;
        }
    }

    private static (int, int) Reduced(ref MapGroundRandom random)
    {
        int top = UnitTops[random.Below(UnitTops.Length)];
        int bottom = UnitBottoms[random.Below(UnitBottoms.Length)];
        int a = top, b = bottom;
        while (b != 0) (a, b) = (b, a % b);
        return (top / a, bottom / a);
    }

    private void ChooseGround(MapGroundTheme theme, ref MapGroundRandom random)
    {
        int count = Width * Depth;
        Heights = new int[(Width + 1) * (Depth + 1)];
        bool ends = theme == MapGroundTheme.Heights;
        int pattern = ends ? 2 + random.Below(4) : random.Below(6);
        if (!ends && pattern == 4) pattern = 5;
        int level = random.Below(2001) - 1000;
        for (int i = 0; i < Heights.Length; i++)
        {
            // Pattern five draws the kind of each corner, so one patch holds flat, sloped and steep cells.
            int drawn = pattern == 5 ? random.Below(ends ? 5 : 4) : pattern;
            if (theme == MapGroundTheme.Far && drawn == 2) drawn = 1;
            Heights[i] = Height(drawn, level, ref random);
        }
        Cells = new byte[count * 8];
        for (int i = 0; i < count; i++) ChooseCell(theme, Cells.AsSpan(i * 8, 8), ref random);
        Presence = new ulong[(count + 63) / 64];
        if (theme == MapGroundTheme.Sizes)
        {
            for (int i = random.Below(4); i >= 0; i--)
            {
                int at = random.Below(count);
                Presence[at / 64] |= 1UL << (at % 64);
            }
            return;
        }

        int sparse = theme == MapGroundTheme.Divided ? 3 : 8;
        for (int i = 0; i < count; i++)
            if (!random.Chance(sparse)) Presence[i / 64] |= 1UL << (i % 64);
    }

    private static int Height(int pattern, int level, ref MapGroundRandom random) => pattern switch
    {
        0 => level,
        1 => level + random.Below(401) - 200,
        2 => unchecked((int)random.Next()),
        3 => random.Below(3) * 50,
        _ => random.Below(6) switch
        {
            0 => int.MinValue,
            1 => int.MaxValue,
            2 => short.MinValue,
            3 => short.MaxValue,
            4 => 1,
            _ => 0,
        },
    };

    private void ChooseCell(MapGroundTheme theme, Span<byte> cell, ref MapGroundRandom random)
    {
        int underlay = random.Chance(8) ? 0 : random.Below(65536);
        int overlay = random.Chance(4) ? 0 : random.Below(65536);
        BinaryPrimitives.WriteUInt16LittleEndian(cell, (ushort)underlay);
        BinaryPrimitives.WriteUInt16LittleEndian(cell[2..], (ushort)overlay);
        int cut = random.Below(4), rotation = random.Below(4);
        int flags = random.Below(8);
        if (random.Chance(3)) flags |= 16;
        if (Policy == 1 && random.Chance(5)) flags |= 8;
        int topology = random.Chance(4) ? 1 + random.Below(2) : 0;
        if (topology != 0 && cut == 1) topology = rotation % 2 == 0 ? 1 : 2;
        if (theme == MapGroundTheme.Refusals && random.Chance(40)) flags |= 8;
        if (theme == MapGroundTheme.Refusals && random.Chance(40)) topology = 1 + random.Below(2);
        cell[4] = (byte)cut;
        cell[5] = (byte)rotation;
        cell[6] = (byte)flags;
        cell[7] = (byte)topology;
    }

    private void ChooseEdges(MapGroundTheme theme, ref MapGroundRandom random)
    {
        int often = theme switch
        {
            MapGroundTheme.Divided => 2,
            MapGroundTheme.Legacy or MapGroundTheme.Far or MapGroundTheme.Heights => 6,
            MapGroundTheme.Large => 3,
            _ => 12,
        };
        ReadOnlySpan<int> stepX = [0, 1, 0, -1], stepZ = [-1, 0, 1, 0];
        for (int z = 0; z < Depth; z++)
            for (int x = 0; x < Width; x++)
            {
                if (!Present(x, z)) continue;
                for (int edge = 0; edge < 4; edge++)
                {
                    int nx = x + stepX[edge], nz = z + stepZ[edge];
                    if (nx >= 0 && nx < Width && nz >= 0 && nz < Depth && Present(nx, nz)) continue;
                    if (!random.Chance(often)) continue;
                    int most = theme is MapGroundTheme.Divided or MapGroundTheme.Sizes ? 63 : 7;
                    if (random.Chance(16)) most = 63;
                    Edges.Add(new(x, z, edge, 2 + random.Below(most)));
                }
            }
    }

    private void ChooseRequest(MapGroundTheme theme, ref MapGroundRandom random)
    {
        Logical = random.Chance(theme == MapGroundTheme.Legacy ? 2 : 10);
        if (theme == MapGroundTheme.Masks || random.Chance(20))
        {
            Mask = new ulong[64];
            for (int i = 0; i < 64; i++) Mask[i] = random.Next() | (random.Chance(2) ? random.Next() : 0);
        }

        if (theme == MapGroundTheme.Masks && random.Chance(3)) MaxFaces = random.Below(60);
        if (theme == MapGroundTheme.Refusals && random.Chance(6)) MaxFaces = random.Below(8);
    }
}
