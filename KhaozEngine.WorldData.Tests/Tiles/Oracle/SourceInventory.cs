using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;

internal static class SourceInventory
{
    internal const string Control = "40ea63a26253e5a403e07a9e9f2bac171584e76d";
    internal const string ControlTree = "3b4e191b6492f79e6927414efc2c15cbb841d71a";
    internal const string WitnessFile = "KhaozEngine.WorldData.Tests/Tiles/Oracle/TileOracleWitness.cs";

    internal sealed record Pin(string Path, string Blob, string Sha256);

    internal static readonly Pin[] MetadataSources =
    [
        new("KhaozEngine.TileWorld/TileWorldFile.Foliage.cs", "115e221d40b8cca984898a5b389f8d34f4e81eae",
            "2e9234a8ca1da84061aa8adba01deeeaccb705d6101a7b4ef636ea25c16e13d0"),
        new("KhaozEngine.TileWorld/TileWorldFile.Clearance.cs", "f9490607517c48345b3973d8e48fa2502cc5d34e",
            "0d7c470f736c1a1e5c832d52468d28e792531953658f789d2cc2e5f75792378d"),
        new("KhaozEngine.TileWorld/TileFoliageLayer.cs", "33c6ec3b0a84e9873cee1ef65ff1d3dfe6ddc7b8",
            "5e01865c1669af45039a9c8caba478e053c1a5050481f9cd3c0a5ffa0eb7ca9a"),
        new("KhaozEngine.TileWorld/TileClearanceSettings.cs", "49261e3b507d6535864ec74496eac11ae6f2e256",
            "85fe482e34e194795a89bf7a7dcb3b692ed70276e392acd3c75a917a63e7001e"),
        new("KhaozEngine.TileWorld/TileWorldSource.cs", "e45e90b58457f2c4f407c9821818427b242ef574",
            "abaf65146e179ff4773208d90a4771b5c656eedcb923c92aa2d7894161295c67"),
        new("KhaozEngine.TileWorld/TileWorldDocument.Foliage.cs", "ab52d8d07a4f7e955435929edb057ce4b9ca2737",
            "3867f4997c97c3413cfe621706d5a619aad5a5d3dd5f99161f34d0a665869523"),
        new("KhaozEngine.TileWorld/TileFoliageArgumentException.cs", "a059f9e9baa77145214ce5de95ab9b0a8f4b22fc",
            "7568c517bfb63d6421aafc961ed24be0217b6929ec6f42755f09343057e4db3a"),
        new("KhaozEngine.TileWorld/TileClearanceArgumentException.cs", "775254cd437eb3a77b31711e1335fb636798cdf6",
            "55d03f99aa2be2b492a32ff0cec98f33c9e9e688dc144fb0301f709d472818d4"),
        new("KhaozEngine.TileWorld/TileWorldException.cs", "6312fd008b1451c27bf6be66702dc0d12c02d431",
            "08cefcf11da026b24114a6d0d1e76fde261b1a1f35d87a20ffed59eb6d8d7fca"),
        new("KhaozEngine.TileWorld/TileWorldRefusal.cs", "a40b4ba4cb6e566f3600a9f091779872c0773b7f",
            "b1efbd40b068f6c17177048d07f2308bf3dcab9e4561855409f566be6ee3247f"),
    ];

    internal static readonly Pin[] Sources =
    [
        new("KhaozEngine.TileWorld/TileObjectPlacement.cs", "fb00c06019e4bc1f1be246c1ce94db6e53234e59",
            "b1d16db0686f17eb531edf308e37ed621287d631d67575a4ce14ad51095c5532"),
        new("KhaozEngine.TileWorld/TileWorldDocument.Heights.cs", "b88f154d69e713e2de2bead47c96c5522422d547",
            "830314eed818fca690ba542244625ba11cb5a10f444598e86e59e7b17ef1c89a"),
        new("KhaozEngine.TileWorld/GroundMaterialSteep.cs", "7d6a7e0200099e0d04e45e5ea27a54cf863db12a",
            "a7be85cb62e24178c6f8bfa9e4ff5e36354a55cd67a844aba625637cc58692d6"),
        new("KhaozEngine.TileWorld/TileCollisionBoxes.cs", "d902745ec2efbe07065c9397c5ff35356a75a709",
            "2a5540b65050e96c2a204118fc2335681a61abd0cc13c7b988e9775ada5d9651"),
        new("KhaozEngine.TileWorld.Physics/TileColliderBuilder.Objects.cs", "b5e42dd55096018ff047c18f5e6e6fbe27d25c52",
            "38e712102847d9da377c58b3c6688c639b95477c91688b7ab6960e7e1567564e"),
        new("KhaozEngine.TileWorld/TileWorldDocument.cs", "daa9c0e2ba3a177fb80869a36cf4dc594a5b61f1",
            "1f7aec1aa22462ed99e41e3b6312a135cb247adc51c5c8afea617709ee10ff34"),
        new("KhaozEngine.TileWorld/TileWorldManifest.cs", "74a84147ee8837671de0727db772255c0cb37ebe",
            "ba179a342a25b822389025b7790438cbb5a2ef6f2b8783329749eb5d3ae4c644"),
        new("KhaozEngine.TileWorld/TileWorldFile.cs", "6417f93ad9bc99840408d416e667a6dfb5c6aa68",
            "c7c06e7f7059da900bb52e10e9ae90b7e2e9c2e5001c59da962b7acf957e1c10"),
        new("native/managed/PortableMath.cs", "7acdb0fc72c9caab06b3bfea7919d21ca8962ac7",
            "784bad6ce37109e13e6a30fa21691a955cf7b94044ff212714323586999f1661"),
        new("native/src/worlddata/math/portable_math.cpp", "26b4c9ce6f51b5c170909d2818af84c531c0d5a0",
            "fdc5c869e34b5dc2d9a5ddc579bb64ce5a3e236d12e52c0be55a4dae49d4262c"),
        new("KhaozEngine.Serialization/Jsonc.cs", "00248afdb2f4598eb21705432084a235afad6bbc",
            "f0323d029c6bc6d9e2a4d763ac0cb323e480539b67c1ce8896c900071bf7e499"),
        new("KhaozEngine.TileWorld/TileWorldLoadOptions.cs", "a50d281ba762fd5654ceb0632c6846f1afcae748",
            "651b04c749a876267beabe88ac9a2388d5480eb356a0f2e6571e3eb265afc43c"),
        .. MetadataSources,
    ];

    internal static void VerifyExcerpts(IReadOnlyList<string[]> source, string witness)
    {
        string At(int file, int from, int to) => string.Join('\n', source[file][(from - 1)..to]);
        string Detached(string text) => text.Replace("o.Rotation", "rotation", StringComparison.Ordinal)
            .Replace("archetype.YawOffsetDegrees", "yawOffset", StringComparison.Ordinal)
            .Replace("TileObjectPlacement.", "", StringComparison.Ordinal);

        string expected = string.Join("\n\n", new[]
        {
            At(0, 11, 11),
            "    internal static float YawRadians(int rotation, float yawOffset)\n    {\n" + Detached(At(0, 24, 25)),
            At(0, 42, 44)
                .Replace("public static Matrix4x4 LocalToWorld(TileWorldDocument doc, TileObjectArchetype archetype, TileObject o)",
                    "internal static Matrix4x4 LocalToWorld(float yawRadians, Vector3 anchor)", StringComparison.Ordinal)
                .Replace("YawRadians(archetype, (o ?? throw new ArgumentNullException(nameof(o))).Rotation)",
                    "yawRadians", StringComparison.Ordinal)
                .Replace("AnchorPosition(doc, archetype, o)", "anchor", StringComparison.Ordinal),
            At(0, 46, 55), At(0, 75, 91), At(0, 93, 100),
            "    internal static float InterpolateHeight(float h00, float h10, float h01, float h11, float fx, float fz)\n    {\n"
                + At(1, 80, 83),
            At(2, 149, 149),
            "    private static double BoxCentreX(float anchorX, double localX, double localZ, float cos, float sin) =>\n"
                + At(3, 130, 130).Replace("double centreX = ", "", StringComparison.Ordinal),
            "    private static Quaternion BoxOrientation(int rotation, float yawOffset, float boxYaw)\n    {\n"
                + Detached(At(3, 136, 141) + "\n" + At(3, 159, 161))
                    .Replace("Quaternion orientation = ", "return ", StringComparison.Ordinal) + "\n    }",
            "    private static Quaternion WalkOrientation(float cos, float sin, float yawRadians)\n    {\n"
                + string.Join('\n', Detached(At(4, 124, 127)).Split('\n').Select(line => line[4..]))
                    .Replace("Quaternion orientation = ", "return ", StringComparison.Ordinal)
                    .Replace("YawOrientation(YawRadians(archetype, rotation))", "YawOrientation(yawRadians)",
                        StringComparison.Ordinal) + "\n    }",
            At(5, 13, 13), At(5, 15, 15), At(5, 17, 17),
        }).Replace("PortableMath.", "TileOracleMath.", StringComparison.Ordinal);

        witness = witness.ReplaceLineEndings("\n");
        const string begin = "    // BEGIN O EXCERPTS\n";
        const string end = "\n    // END O EXCERPTS";
        int start = witness.IndexOf(begin, StringComparison.Ordinal);
        int finish = witness.IndexOf(end, StringComparison.Ordinal);
        if (start < 0 || finish < start + begin.Length || witness[(start + begin.Length)..finish] != expected)
            throw new InvalidDataException("Frozen TileWorld excerpts differ from the pinned O source and substitutions.");
    }
}
