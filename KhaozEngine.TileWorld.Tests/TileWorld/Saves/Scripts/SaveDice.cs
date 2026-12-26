using System;

namespace KhaozEngine.Tests.TileWorld.Saves;

/// <summary>Random numbers that are the same on every runtime (SplitMix64).</summary>
internal sealed class SaveDice(ulong seed)
{
    ulong _state = seed;

    public int Next(int below) => (int)(Next() % (ulong)below);

    public int Next(int from, int to) => from + Next(to - from);

    /// <summary>Random bits that are a finite number.</summary>
    public float Number()
    {
        while (true)
            if (BitConverter.UInt32BitsToSingle((uint)Next()) is var number && float.IsFinite(number)) return number;
    }

    public bool OneIn(int count) => Next(count) == 0;

    ulong Next()
    {
        ulong z = _state += 0x9E3779B97F4A7C15;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EB;
        return z ^ (z >> 31);
    }
}
