using System;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal enum TileOpcode : uint
{
    Protocol = 1, W0c = 2, Manifest = 3, Migration = 4, Metadata = 5, Region = 6, Catalog = 7, Live = 8,
    Identity = 9, Scope = 10, Edit = 11, Unload = 12, Delete = 13, Reload = 14, Coordinates = 15,
    Ground = 16, Collision = 17, Pathfinder = 18, Placement = 19, Walk = 20, Boxes = 21, Water = 22,
    Clearance = 23, Channels = 24,
}

internal readonly record struct TileCommand(uint Step, TileOpcode Opcode, byte[] Payload, string? ManifestId = null)
{
    internal uint Word(int offset) => Payload[offset] | ((uint)Payload[offset + 1] << 8) |
        ((uint)Payload[offset + 2] << 16) | ((uint)Payload[offset + 3] << 24);

    internal float Float(int offset) => BitConverter.UInt32BitsToSingle(Word(offset));
}

internal static class TileOracleInput
{
    internal static TileCommand[] Common() => [Protocol(1, 0), Protocol(2, 1)];

    internal static TileCommand[] W0cCases() =>
    [
        W0c(1001, 0, -53.3690071105957f, 0f, 35.00184631347656f, 35.00185012817383f),
        W0c(1002, 0, 106.7380142211914f, 0f, 35.018035888671875f, 35.01803970336914f),
        W0c(1003, 0, 0f, 90f, 40f, 55f),
        W0c(1004, 1, 0f, -90f, 40f, 55f),
        W0c(1005, 2, 0f, 0f, 40f, 55f),
        W0c(1006, -1, 0f, 0f, 40f, 55f),
    ];

    internal static TileCommand Manifest(uint id, byte[] bytes)
    {
        const string manifestId = "minimal";
        const string fixture = "{\"formatVersion\":1,\"id\":\"" + manifestId + "\"}";
        if (bytes.Length != fixture.Length)
            throw new InvalidOperationException();
        for (int i = 0; i < bytes.Length; i++)
            if (bytes[i] != fixture[i])
                throw new InvalidOperationException();
        return new(id, TileOpcode.Manifest, bytes, manifestId);
    }

    internal static TileCommand Migration(uint id, byte[] bytes) => new(id, TileOpcode.Migration, bytes);
    internal static TileCommand Metadata(uint id, byte[] bytes) => new(id, TileOpcode.Metadata, bytes);
    internal static TileCommand Region(uint id, byte[] bytes) => new(id, TileOpcode.Region, bytes);
    internal static TileCommand Catalog(uint id, byte[] bytes) => new(id, TileOpcode.Catalog, bytes);
    internal static TileCommand Live(uint id, byte[] bytes) => new(id, TileOpcode.Live, bytes);
    internal static TileCommand Identity(uint id, byte[] bytes) => new(id, TileOpcode.Identity, bytes);
    internal static TileCommand Scope(uint id, byte[] bytes) => new(id, TileOpcode.Scope, bytes);
    internal static TileCommand Edit(uint id, byte[] bytes) => new(id, TileOpcode.Edit, bytes);
    internal static TileCommand Unload(uint id, byte[] bytes) => new(id, TileOpcode.Unload, bytes);
    internal static TileCommand Delete(uint id, byte[] bytes) => new(id, TileOpcode.Delete, bytes);
    internal static TileCommand Reload(uint id, byte[] bytes) => new(id, TileOpcode.Reload, bytes);
    internal static TileCommand Coordinates(uint id, byte[] bytes) => new(id, TileOpcode.Coordinates, bytes);
    internal static TileCommand Ground(uint id, byte[] bytes) => new(id, TileOpcode.Ground, bytes);
    internal static TileCommand Collision(uint id, byte[] bytes) => new(id, TileOpcode.Collision, bytes);
    internal static TileCommand Pathfinder(uint id, byte[] bytes) => new(id, TileOpcode.Pathfinder, bytes);
    internal static TileCommand Placement(uint id, byte[] bytes) => new(id, TileOpcode.Placement, bytes);
    internal static TileCommand Walk(uint id, byte[] bytes) => new(id, TileOpcode.Walk, bytes);
    internal static TileCommand Boxes(uint id, byte[] bytes) => new(id, TileOpcode.Boxes, bytes);
    internal static TileCommand Water(uint id, byte[] bytes) => new(id, TileOpcode.Water, bytes);
    internal static TileCommand Clearance(uint id, byte[] bytes) => new(id, TileOpcode.Clearance, bytes);
    internal static TileCommand Channels(uint id, byte[] bytes) => new(id, TileOpcode.Channels, bytes);

    private static TileCommand Protocol(uint id, byte selector) => new(id, TileOpcode.Protocol, [selector]);

    private static TileCommand W0c(uint id, int rotation, float yaw, float box, float from, float to)
    {
        byte[] payload = new byte[20];
        WriteWord(payload, 0, (uint)rotation);
        WriteWord(payload, 4, BitConverter.SingleToUInt32Bits(yaw));
        WriteWord(payload, 8, BitConverter.SingleToUInt32Bits(box));
        WriteWord(payload, 12, BitConverter.SingleToUInt32Bits(from));
        WriteWord(payload, 16, BitConverter.SingleToUInt32Bits(to));
        return new(id, TileOpcode.W0c, payload);
    }

    private static void WriteWord(byte[] target, int offset, uint word)
    {
        for (int i = 0; i < sizeof(uint); i++)
            target[offset + i] = (byte)(word >> (8 * i));
    }
}
