using System;

namespace KhaozEngine.TileWorld;

/// <summary>A value that no file can hold, or that no load would accept again.</summary>
internal sealed class TileWriteRefusedException(uint reason) :
    InvalidOperationException($"Native tiles refused to write a file ({reason}).")
{
    public uint Reason { get; } = reason;
    public RegionCoord? Region { get; init; }
    public int? Plane { get; init; }
    public long? ObjectId { get; init; }
    public string? Field { get; init; }
}
