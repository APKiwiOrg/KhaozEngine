using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace KhaozEngine.TileWorld;

internal sealed class TileFileKeyHash :
    IEqualityComparer<long>,
    IEqualityComparer<(int X, int Z)>,
    IEqualityComparer<(long X, long Z)>,
    IEqualityComparer<TileCoord>,
    IEqualityComparer<(TileCoord Tile, TileDirection Edge)>
{
    internal static TileFileKeyHash Instance { get; } = new();
    private static readonly ulong Multiplier = CreateMultiplier();

    private TileFileKeyHash() { }

    internal static int Coordinates(int x, int z) => Hash(unchecked(((ulong)(uint)x << 32) | (uint)z));

    internal static int Hash(ulong value) => unchecked((int)((value * Multiplier) >> 32));

    public bool Equals(long left, long right) => left == right;
    public int GetHashCode(long value) => Hash(unchecked((ulong)value));

    public bool Equals((int X, int Z) left, (int X, int Z) right) => left == right;
    public int GetHashCode((int X, int Z) value) => Coordinates(value.X, value.Z);

    public bool Equals((long X, long Z) left, (long X, long Z) right) => left == right;
    public int GetHashCode((long X, long Z) value) => HashCode.Combine(GetHashCode(value.X), GetHashCode(value.Z));

    public bool Equals(TileCoord left, TileCoord right) => left == right;
    public int GetHashCode(TileCoord value) => HashCode.Combine(Coordinates(value.X, value.Z), value.Plane);

    public bool Equals((TileCoord Tile, TileDirection Edge) left, (TileCoord Tile, TileDirection Edge) right) =>
        left == right;
    public int GetHashCode((TileCoord Tile, TileDirection Edge) value) => HashCode.Combine(GetHashCode(value.Tile), value.Edge);

    private static ulong CreateMultiplier()
    {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        ulong multiplier;
        do
        {
            RandomNumberGenerator.Fill(bytes);
            multiplier = BinaryPrimitives.ReadUInt64LittleEndian(bytes) | 1UL;
        }
        while (multiplier == 1);
        return multiplier;
    }
}
