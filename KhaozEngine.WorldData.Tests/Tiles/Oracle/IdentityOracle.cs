using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class IdentityOracle
{
    internal const string Raw = "AÉ𐐀-not-hex";
    internal const string Canonical = """{"rx":0,"rz":0,"planes":[null],"objects":[],"markers":[]}""";

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));

    private static string Hex(byte[] digest) => Convert.ToHexStringLower(digest);

    internal static TileRow[] Evaluate(in TileCommand command)
    {
        if (command.Step == 8007)
            return [new(6, TileFieldType.U32, 4), new(7, TileFieldType.I32, 3), new(8, TileFieldType.I32, 0xffffffff)];

        bool loaded = command.Step == 8001;
        string lower = loaded ? Hex(Hash(Canonical)) : Raw.ToLowerInvariant();
        byte[] world = Hash(loaded ? "ketw/2\n1\n1\n3\n0 0 " + lower + "\n" :
            "ketw/2\n1\n1\n3\n3 -1 " + lower + "\n-1 0 abc\n");
        uint bits = loaded ? 0 : command.Word(0);
        string yaw = BitConverter.UInt32BitsToSingle(bits).ToString("R", CultureInfo.InvariantCulture);
        byte[] catalogs = Hash(loaded ? "ketw/catalogs/2\n" :
            "ketw/catalogs/2\na 2:𐀀 1:B 1:m - 1 1 None 00 " + yaw + " 0 \n" +
            "a 2:𐀀 1:C 1:m 0: 1 1 None 00 0 0 \n" +
            "a 1:\ue000 1:A 1:m - 1 1 None 00 0 0 \n");
        string composition = "ketw/worldcat/2\n" + Hex(world) + "\n";
        byte[] combined = Hash(composition + Hex(catalogs) + "\n");
        return
        [
            new(1, TileFieldType.F32, bits, Present: !loaded),
            TileRow.String(2, TileFieldType.Utf8, lower),
            new(3, TileFieldType.Sha256, Bytes: world),
            new(4, TileFieldType.Sha256, Bytes: catalogs),
            new(5, TileFieldType.Sha256, Bytes: combined),
        ];
    }
}
