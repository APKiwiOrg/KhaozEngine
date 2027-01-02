using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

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

    internal static readonly Pin[] RegionSources =
    [
        new("KhaozEngine.TileWorld/TileRegionFile.cs", "bb385dc83380498bb44a2082dc69e4cec36d38c3",
            "807474239a48e2db14bacefc0fa885df83488efe58f17d57e09aafaf6bed47a2"),
        new("KhaozEngine.TileWorld/TileLayerCodec.cs", "1d638404559147cf3fbe84d9b62c619febdee46e",
            "f59a363c6eaf1600dc52981f616ea41ba84d0434508a4baa1c261106b9a9b811"),
        new("KhaozEngine.TileWorld/TileCoords.cs", "4d8e0f9ead7dbbc427dc0d14cfc4babb480993c9",
            "eb9a409bca4941709901f875a396db1de29789260590175f439892a429709972"),
        new("KhaozEngine.TileWorld/TileRegion.cs", "cbfd40a3880594e7e04d560e59aa6f1c98b2b229",
            "eebb56efadf13d91d94b231fa113293aea4112922479c0e87354d701c936f21b"),
        new("KhaozEngine.TileWorld/TileLayers.cs", "a5133db25ea3b6f397d786937f7cb02e5e0ed406",
            "169b721b9e4a2745081bc03ef6352a2812969dc914d21c053740e83a44aafd62"),
        new("KhaozEngine.TileWorld/TileObject.cs", "7a271c5e09ab43199f9f9190b1fdc9f3dfabff96",
            "1d3309db45878ef8061c19026d92bd849b53d77cf94a7d2fac48b9d1daa55858"),
        new("KhaozEngine.TileWorld/TileWorldHash.cs", "519c30219f92383388e863a9be164001285fc0ed",
            "a115fa0de82b50e847905f003f6499a01d5a74079b6f2a859ece44e5b25cd4b8"),
    ];

    internal static readonly Pin[] CatalogSchemaSources =
    [
        new("KhaozEngine.TileWorld/tileworld.catalog.schema.json", "bb40a36eea85029ce7ed04addb16f82497cf2491",
            "6050b5112289a0c9a26c93f39fc1da6c60d5ad468d2c8cdf97b5a409e42d10b1"),
        new("KhaozEngine.TileWorld/TileWorldCatalogs.cs", "889d71ce35e7499930218d3d50ae03b2dd746bfb",
            "243364361421034d57069dfb2cc86a7a19b9fe0a3e87cf9ff4650ad3edbef2ca"),
        new("KhaozEngine.TileWorld/TileWorldSchema.cs", "0a41a5fd230a0f663c0c9e86849222c933b98eac",
            "c8a6371870d4f42b9404ceecfa41e9d31c6171287a4aa82bf3934f47ffb86f67"),
        new("KhaozEngine.Content/JsonSchemaValidator.cs", "be6806cc5a5be3772b069391e5489664e4b60e2f",
            "6dac8a0b23582afc856d1ad415062e7dbdc97d453a24b38a9517cfcacb083563"),
        new("KhaozEngine.Content/JsonSchemaFinding.cs", "b906fc79771561c6ab3eaa93b193520e0dbe6fd3",
            "6587b3381f53ce3ca8a064780fe9c71242890ca40b754967f504e8acc94ae15a"),
        new("KhaozEngine.Content/ValidationReport.cs", "70b44b8473cc9403e8fdfc08d084053e542b421e",
            "8741d6e858bcbc1b2273ee7f6f40bf58fa66e0ee3f8299e2e26d34811076b768"),
    ];

    internal static readonly Pin[] CatalogSources =
    [
        new("KhaozEngine.TileWorld/GroundMaterialAntiTiling.cs", "67f2c357190488115ad5a7f980cd60ccaa1aa267",
            "95283da46723aabdee09106971981eb97defcd62ed57c9e679a7f868ee74ce76"),
        new("KhaozEngine.TileWorld/GroundMaterialFeather.cs", "d376f935ffd2b9b095eb57b61fba2922e1274a33",
            "93b96dd323218896be190697723d9728d7c21e0572b15c57499fc7d3003a4c57"),
        new("KhaozEngine.TileWorld/GroundMaterialRelief.cs", "f461442dc0348e134ae606a4de33f6830b6ccdfe",
            "f4c0da7456f2734b72c5a11e75eb405f65f7ca1df276ad969cbca4fee6afcff6"),
        new("KhaozEngine.TileWorld/GroundMaterialReliefRules.cs", "abd362b2559ce61412b5be00262f46da6d829586",
            "6b1826b36689e7bf4abdce50ac1d9c4f50f62ad5fee455107fc11645693950af"),
        new("KhaozEngine.TileWorld/GroundMaterialSteepProblem.cs", "85e13615b9a28edb22738b7e5f8b102b28333d0b",
            "9e82e25b23306254c75d444f5beb4116f87b5641b30fd893705d23b725cb8f95"),
        new("KhaozEngine.TileWorld/TileCollisionBox.cs", "da1233f696c825aa0ac8838fdf057e33f643ad08",
            "604d6dbb60958385049945f59cf1e2f6f59a63c016a389e331a8c89bd6ff4c3b"),
        new("KhaozEngine.TileWorld/TileCollisionBoxRules.cs", "0d9d42bfe51611f0540f0386bde815910294cf89",
            "4b517e5636cc8c912e83ce9e58dbfe0b10e8c1606d978b4d1eb5c180b422c5cd"),
        new("KhaozEngine.TileWorld/TileWalkSurface.cs", "b515867e189c96f299bb9142839412f573c2c9f1",
            "1e477cb32f420bc10eb1fee496c4c219e477c2f0ff256b877a792423441154f2"),
    ];

    internal static readonly Pin[] CoordinateSources =
    [
        new("KhaozEngine.TileWorld/TileWorldSpace.cs", "270f0877f26eb4369242b4b015420e8be4908bcf",
            "4da046a66e8b9491291dc5a08e3afc626fdbbb699df2227a57a2d6b898756029"),
        new("KhaozEngine.TileWorld/TilePathfinder.cs", "e8b254f3ecc2208cc23357fdc453f36abab873db",
            "d3a501aed4b27f921f415791154cebd9dfd9a2a83d2c1a50a08e248042af61ea"),
    ];

    internal static readonly Pin[] LatticeSources =
    [
        new("KhaozEngine.TileWorld/TileWorldDocument.HeightReads.cs", "4f0d650dff615d9b66039e919886a5534db7b06e",
            "d109289099861164095e77d136ff4c64ec13455b16a57e073d952795783d3854"),
        new("KhaozEngine.TileWorld/TileCornerHeightRead.cs", "2f0384c828f43a3c383cc7265e4344756e701452",
            "f466893db0bb0399c449bd636ed2e42b7dea782a620338f4e9d7fa9bb9250739"),
    ];

    internal static readonly Pin[] CellSources =
    [
        new("KhaozEngine.TileWorld/TileGroundTriangles.cs", "e49b705bdad719c6ee6402155d1cba16f621d908",
            "44829dc1109fba410dd8d0efe893f5faa75c9b86772b8c086cfd3e8894eaf301"),
        new("KhaozEngine.TileWorld/TileTriangulation.cs", "d4b987ceb927eac4458dc4c3d054b5d37946c84c",
            "361396de91c7859d05c1e8e745be612c7c623b8d84381f8e7a08ca27d6e0ee67"),
        new("KhaozEngine.TileWorld/TileWorldDocument.Tiles.cs", "3a8a9a86448e93ee3b67bb3323a42898b8a7792b",
            "785f6f8d2320636f2cb2ebed9c565c0cdab30d1d1123740df5fd0814c24b561b"),
    ];

    internal static readonly Pin[] MeshSources =
    [
        new("KhaozEngine.TileWorld/TileGroundMesh.cs", "816ac72da66ff7357d7c2ffa070e651275624c05",
            "d543397c471ed32d2a808229ef35c4957b45d0526246b3b48409bfbd101186c0"),
    ];

    internal static readonly Pin[] DrawnSources =
    [
        new("KhaozEngine.TileWorld/TileGroundHeight.cs", "761313fd4c217b3f914a76a010bd85806e49a3d4",
            "7515c03aef19f88c9f722135b319546dbf84f6f081f4fbe0a58f42f4bc0bffe7"),
        new("KhaozEngine.TileWorld/DrawnGroundTriangle.cs", "53f443e4f3dcd65da8d349cb389a74dbe6d469b3",
            "63f9eaf2a7b33c98d4a60ce2a96ed76f341e9e19ab34fef5d913d1bddcf29e5d"),
        new("KhaozEngine.TileWorld/DrawnGroundEvaluation.cs", "2e518f3b1baba8896e2030fe9eefbd304cb43230",
            "c65336932513bf1a63bdba0835d1702f7466f620bfcedb825564d452128d5b9c"),
    ];

    internal static readonly Pin[] GroundRaySources =
    [
        new("KhaozEngine.TileWorld/TileRaycast.cs", "66a733c5254b2cd2eecf7402a95d0a916842ee22",
            "89db021070a304505892f11a14653e6dbd5d84b6e0d873de8768d7226f8c72fa"),
    ];

    internal static readonly Pin[] CollisionSources =
    [
        new("KhaozEngine.TileWorld/TileCollisionMap.cs", "8cb3c5d61f24c97094e77957c9990456401f5547",
            "812ccc9dff482d2c4f263c23aeab931fe9e763cb746a97b30d436a681d8bd7ad"),
        new("KhaozEngine.TileWorld/TileCollisionFlags.cs", "941d1085dd97dd5178e54f57ba7716e3d94e1c8a",
            "cc4277164ca251c1154a9373e67d0aac38275cbbd2581da2915c5f1570297c14"),
    ];

    internal static readonly Pin[] MovementSources =
    [
        new("KhaozEngine.TileWorld/TileCollision.cs", "a4d0b83941a608eef24b3f0da1f7a6d8e8e3a817",
            "ca95887097a1b30e39ab375f2246b5ad2fe6d6fa5a3a357c6249c3f5872e1981"),
        new("KhaozEngine.TileWorld/TileCollisionBaker.cs", "8c2c8769e9f7e05d9c3763a3d679e278277299b1",
            "1651e8aff32402d6ffabacc874dc207a23b95dd79f7903c9c61efe1c098999c9"),
    ];

    internal static readonly Pin[] WalkSources =
    [
        new("KhaozEngine.TileWorld/TileWalkSurfaces.cs", "d8050e7400eb2062b50803aa7294a1c924b62523",
            "53b690dee2f8ea71892152a7fd9ba02b76bce9061f55cd258b360d4fe85fc4a8"),
    ];

    internal static readonly Pin[] WalkRaySources =
    [
        new("KhaozEngine.Primitives/RayMath.cs", "c92e3cff1eb7a4bb7cc781aa5c55fb6521f9dcfb",
            "c1bc1ff10a6cbf5b73b366332aa2005dff88b252a46f1ca76762af97d2a3d962"),
    ];

    internal static readonly Pin[] WaterSources =
    [
        new("KhaozEngine.TileWorld/TileWaterBodies.cs", "a3d6b2f773d28bdae34b303a3bc3acfbea7b84ca",
            "32204f9aac92aa616ecbf5fc9a16fe701fd6827229767d1a16ecbb5cd2b05760"),
    ];

    internal static readonly Pin[] ClearanceSources =
    [
        new("KhaozEngine.Primitives/Clearance/ClearanceMesh.cs", "cd32e32173d8e7d7dcd7eaaa26cacfa794a33590",
            "b0e02f769aab8b7aef6ae78a3ca611e591143e55c5c20e8de5ecd9bcb51f493b"),
        new("KhaozEngine.Primitives/Clearance/ClearanceSamples.cs", "bac8fd89da48e1bc2dc9440f83b2bcf2fdc292ab",
            "268bef9ee8bb25aa40aaa44c917f5c621e604343e473b978da0814821c68977b"),
    ];

    internal static readonly Pin[] BoxSources =
    [
        new("KhaozEngine.TileWorld/TileColliderBounds.cs", "cb0880b8015fcea45865bdaa4a0d1f9dfcac4cec",
            "e54a1d1246cc4a3e7622e3ceab117b73ceaad4d8b6f5df76c35f1d6cd625d01b"),
        new("build/FloatUlp.cs", "d404865584abe480cd541dff4604356d6acc1305",
            "11a0ed33a9327706a2b347bd26e14b86ecc7f75d08b493ebfda0952262f34b81"),
    ];

    internal static readonly Pin[] PhysicsRowSources =
    [
        new("KhaozEngine.TileWorld.Physics/TileColliderKind.cs", "32f1e7641fbf113a3787f368c081d7fff273692e",
            "61c28f44a55172325f4ec2089e47fa77f4b8de69d1122d7bda05104579a624cb"),
    ];

    internal static readonly Pin[] SolidSources =
    [
        new("KhaozEngine.Primitives/Clearance/ClearanceSolid.cs", "e1c33a6d326dba11bc952c647b9726e9ad914551",
            "ca09892147e35e434d26087949de8d21a85afd6852936c5d57a7c46114f0f810"),
    ];

    internal static readonly Pin[] ProbeSources =
    [
        new("KhaozEngine.Primitives/Clearance/ClearanceProbe.cs", "611dd01131eb99a141a8bbafeea8afc397ee8292",
            "c4d546eba9d71b47b7369d3bc27fb7c3d18a83f1a4f0516010e2267601e63256"),
    ];

    internal static readonly Pin[] PlanSources =
    [
        new("KhaozEngine.TileWorld/TileWorldClearance.cs", "3325a72013fd728bcef4db90c72872a3104c2b8e",
            "2dc0d52a09ed10b455a0bda6d921772b202e51d026c71e6104d33c8146195878"),
    ];

    internal static readonly Pin[] CoverSources =
    [
        new("KhaozEngine.TileWorld.Render3D/TileFoliageSurface.cs", "06ad3fd3c1e1a2b738bc2f8a60a13babc31bbab2",
            "ed09eb0f4e39b7c0450e877d56d0ca3017b115f2fadbad543b071dffb032d2c5"),
        new("KhaozEngine.TileWorld.Render3D/TileCoverObjectIndex.cs", "7cae991f6ce634a4ba6fc4dbae29855f1c1b84c7",
            "a32156f68d08e15788b8f20f9160c07e36d197dfe0e76a3ab858f54744cdcd35"),
        new("KhaozEngine.TileWorld.Render3D/TileFoliageDecision.cs", "79e4a6e2ad5838c436c805859f513b13eebcca0f",
            "e466c79700f27f59ac25fc9a5a1298cc5293ddd03dd839cb4a73fb944d39e64e"),
        new("KhaozEngine.TileWorld.Render3D/TileGroundMesher.cs", "6e384ff12c70e1108fad50281ca5bb35c55a528b",
            "09cbd1f96616a8ec64fb8d81f1940cd553df04aa1d0fe42862d54d4224ee6456"),
    ];

    internal static readonly Pin[] CoverChannelSources =
    [
        new("KhaozEngine.TileWorld.Render3D/TileCoverBuildInput.cs", "00efb15c329cc8b93b8bf6a25f83f4e3db2e2e36",
            "69425c2a76099196fdd26b5f20db506836ee6dd3a225699708ced39e771275ad"),
        new("KhaozEngine.Terrain/GroundCoverDistribution.cs", "cdbf58145933b41ceeb4f04cb796772d82bb2ddb",
            "ac7ea1bb3b35a6212a696ea3763efee5795e2f8d0d0f7e6186c132ef55387481"),
        new("KhaozEngine.Terrain/GroundCoverCandidateEvaluator.cs", "3aed2ac8fbc248a9934282c80b2a27039562815c",
            "65ae8bd09d46bf42e377e8e469f6c895739c9459b8a8fc939b0154fd8f207bce"),
        new("KhaozEngine.Terrain/GroundCoverTrace.cs", "156455b60ff32b805f36ac7c0d3fd7ed56ace742",
            "c30d2e17bb900f7f4c0b021b63c4ad5f0a18d81622ce68cff6dfc4aa2119ee01"),
        new("native/src/worlddata/terrain/cover.cpp", "3ed544b6ba8ed3262aa8d5ea95e83602a41073d8",
            "c2b946d89040fa61a7a80dad92b0889f5515d6ac9255c4d39f35cb5e8730d994"),
    ];

    internal static readonly Pin[] InteriorSources =
    [
        new("KhaozEngine.TileWorld/TileWorldInteriors.cs", "3c742e62324c4a49a9215a71c01a39e8f851ce9f",
            "bc15fe1af12c3411568bf3c86cff63010e8eaa548a2c0d26666a7f81404f1ec5"),
        new("KhaozEngine.TileWorld/TileInteriorRoofSamples.cs", "ef6a72ecdaadeb38c7756a3f8e1fd1e1e85ccb64",
            "b9b55b3a5807147f317164c2df9cbf5ea27a3d36e9c112c818cfb146f86b5f5b"),
        new("KhaozEngine.TileWorld/TileInteriorInputs.cs", "26e02642754a149f7b6232cac7efce165800d536",
            "5c43e12f2d46f9cedbf2981e5c16624830db386aef1276c6c37bf11fbf1e9c03"),
        new("KhaozEngine.TileWorld/ITileMeshGeometry.cs", "831eace4bcc8e87ef7eb90db0c740d99f8929748",
            "dd953d120f1949bae630b0783b5f0b82a75627a4112563b90093ee36c0d8a20b"),
        new("KhaozEngine.TileWorld/TileWorldValidator.cs", "6a4e6ac883e1bcc305069eb830d33f4739d3c2f3",
            "c906b6e4a3c93c7abbe2848baa30e88805ccb37f6bb5e986edfd90d15089cec0"),
        new("KhaozEngine.Primitives/InteriorCut/InteriorWindow.cs", "fcdba8150369ecbc2fd48eb8bc1ad0166965d0b3",
            "9fd98d1ab19aef225c27e9b8806192a2c6d26cc7aeda52c7f6c7fa45f78273a4"),
        new("KhaozEngine.Primitives/InteriorCut/InteriorLattice.cs", "c9d8726cb5aa26b6246bb1b0d2c14407f1c7a19b",
            "36219cb9bb7496322d9772d535c339dde3c9bc6b93ac6f629c9170226c1753c3"),
        new("KhaozEngine.Primitives/InteriorCut/IInteriorSource.cs", "1390514386d7510d8ff80eda8f69c9d6b55bdecc",
            "a634c635a080e3ba576f7f48d612b6daf43b70a18a23f22dcce0ae0ada6254b6"),
        new("KhaozEngine.Primitives/InteriorCut/InteriorVolume.cs", "dd9a0bcd49db7bdcd7f681f6a48ffd127362ef13",
            "25152f109bac89ccfc4a0daac25cbe5b7409e9d89be3e2579613b654522c5c1f"),
        new("KhaozEngine.TileWorld.Render3D/TileInteriorFill.cs", "8f85a0452ac430ce9ce4ad224caf769ee1d7d88b",
            "322452308d64a3a337c603ef29d38854744a9af9a46cf419d37f66f3dbc4cd9c"),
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
        .. RegionSources,
        .. CatalogSchemaSources,
        .. CatalogSources,
        .. CoordinateSources,
        .. LatticeSources,
        .. CellSources,
        .. MeshSources,
        .. DrawnSources,
        .. GroundRaySources,
        .. CollisionSources,
        .. MovementSources,
        .. WalkSources,
        .. WalkRaySources,
        .. BoxSources,
        .. PhysicsRowSources,
        .. WaterSources,
        .. ClearanceSources,
        .. SolidSources,
        .. ProbeSources,
        .. PlanSources,
        .. CoverSources,
        .. CoverChannelSources,
        .. InteriorSources,
    ];

    /// <summary>Files that the interior collector runs, pinned as this checkout has them and not as they stand in O.</summary>
    internal static readonly Pin[] CollectorReviewedSources =
    [
        new("KhaozEngine.TileWorld/TileCollisionBaker.cs", "5d545d293f3975774d44c73db5b1b8e24a887d98",
            "ff33f6de708fd63ca97e4d377d0d89cc65d64237630cec9fc7fda5637690dd63"),
        new("KhaozEngine.TileWorld/TileWorldDocument.Heights.cs", "978359d91d798d5738cfcc1259e169dd7b68bb76",
            "d4e71c18271c08c29f663c8b6b393d45a415341f604daa13ccc311117e2e3744"),
        new("KhaozEngine.TileWorld/TileWorldDocument.Tiles.cs", "4b1628f9cb2f11f40794eafd3fbfa1349c6ad0e6",
            "5721d8fa928e28963cb3ab6b49ca942de2742edcd2238bdd004c99c124603052"),
        new("KhaozEngine.TileWorld/TileLayers.cs", "fbc50abadc712e8df59969a77964f6a8af09cced",
            "b3c006b031662e322ba86cee6b50e1bd0287ecb23dcc8e2a6fdea228a755e6a7"),
        new("KhaozEngine.TileWorld/TileLayer.cs", "52a52007d2f1ac5a0d62489cc41f3cba01d05939",
            "f7b7c88a3984e29aad1e5be0ee37e21cd7dc387cf1d966d59a04ea0150f6a789"),
        new("KhaozEngine.TileWorld/TileRegion.cs", "bf0eca9baa97e2bc417ef836efb0d9a67a701779",
            "a615f6cad6a802c53d9f3d433a16201b997fef3e6d52fa6c768bd7c5cb17f238"),
        new("KhaozEngine.TileWorld/TileRegionTable.cs", "0f9f3d1a1d54b796eabf97f1cd8cf3ea526512d8",
            "ffc6108a361d543d047eee9c6faad746831f3d24c4661b31e62f84f3d89cfbe0"),
        new("KhaozEngine.TileWorld/TileObject.cs", "ff8be47cdd04dd9cfe56578ad9d51a6e09c232e2",
            "55d86d87872548471f626c6e083dc44a10bf2ed1fd7bd9385dcbf824648250f2"),
        new("KhaozEngine.TileWorld/TileList.cs", "87ee3d4bbf4912af1ef27cbcadd6d2e49d93d5cf",
            "1cf68420cc27a60fb2a601d34525c5be49c9e9a622e79d6e3d8da0bd8f463ba3"),
        new("KhaozEngine.TileWorld/TileRowKeeper.cs", "ad788bf3ad7edea9e396654d0bc6d9b4cf6815c0",
            "a7b1b1ece74a2ed69c334b2b931c1303f357c3500b47e8dc148823c2f89afd1e"),
        new("KhaozEngine.TileWorld/TilePlanes.cs", "5dcea56f28b021f67d58670e0ce965461bf116b7",
            "709bf6a735cf7353a84b0ba6a5cdc07c87ca53480ed021be3138ddcbc95aea0e"),
        new("KhaozEngine.TileWorld/TileNativeBlock.cs", "f5e79323456438f2392b04b208c1ec50377fe610",
            "26a335811ecc815ee3ef827344505ee8ef260a2ad5dc00c615c5f47e41f19d93"),
        new("KhaozEngine.TileWorld/TileObjectPlacement.cs", "0463584087822b39ee6d21ac1e1bedbf86f57a23",
            "9f3eee036c145762800979b17f245c4aa7b16f1c63c83202ef4c5deab63a3927"),
        new("native/managed/PortableTurn.cs", "616c62f2101167a21929f7c7e8e899a358fcbf46",
            "b72c3c886da9729c8f8f45d288a6ef4ffeaaee9e4ae8a0d8157b1a1bfcc78c8c"),
    ];

    /// <summary>The pinned files that decide what TileWorldInteriors.Collect answers. TileWorldDocument.cs and TileWorldCatalogs.cs do too, but both differ from O, so CollectorExcerpts has their lines.</summary>
    internal static readonly Pin[] CollectorSources = [.. InteriorSources.Where(pin =>
        pin.Path != "KhaozEngine.TileWorld/TileWorldValidator.cs" &&
        Array.TrueForAll(CollectorReviewedSources, reviewed => reviewed.Path != pin.Path)), .. Sources.Where(pin =>
        Array.TrueForAll(CollectorReviewedSources, reviewed => reviewed.Path != pin.Path) && (ClearanceSources.Contains(pin) || pin.Path is
            "KhaozEngine.TileWorld/TileWorldSpace.cs" or "KhaozEngine.TileWorld/TileObjectPlacement.cs" or
            "KhaozEngine.TileWorld/TileCoords.cs" or "native/managed/PortableMath.cs" or
            "native/src/worlddata/math/portable_math.cpp")), .. CollectorReviewedSources];

    /// <summary>Some lines of a file whose rest may differ from O. They stand in O as well, unless they are newer.</summary>
    internal sealed record Excerpt(string Path, string First, int Lines, string Sha256, bool Newer = false);

    /// <summary>What the interior oracle runs of files that it does not pin whole: the regions and their order, the refusal of a plane, the finding, the footprints and the lookup. The header setters, TileKnownRegions and the change marks run too, and only hold or count what they get.</summary>
    internal static readonly Excerpt[] CollectorExcerpts =
    [
        new("KhaozEngine.TileWorld/TileWorldDocument.cs", "    readonly TileRegionTable _regions = new();", 1,
            "e293893b633950d008a0c07b59dfdfd93658e18e9d4618a0554a14d8331fa501", Newer: true),
        new("KhaozEngine.TileWorld/TileWorldDocument.cs", "    public IReadOnlyDictionary<RegionCoord, TileRegion> Regions => _regions;", 1,
            "754fe92b1a56d64dea9e4901ac053d9153d21fbb8583104015a7d581b93104d1"),
        new("KhaozEngine.TileWorld/TileWorldDocument.cs", "    public TileRegion? GetRegion(RegionCoord c) => _regions.Find(c);", 1,
            "8dc401fe5b66c94ca3c52302e4f40477b3717169298bf9e256263bc397e109e4", Newer: true),
        new("KhaozEngine.TileWorld/TileWorldDocument.cs", "    public TileRegion GetOrCreateRegion(RegionCoord c)", 9,
            "3ec5b7ec7c04ebfedfbbb0184969f6b294ba63dc451639d420858d57bd213973", Newer: true),
        new("KhaozEngine.TileWorld/TileWorldDocument.cs", "    private void Attach(TileRegion region, TileArrival arrival)", 10,
            "47bd771c603ce67fa4ee86387a2d7d5dc381044e080084e18f78ea5f18144626", Newer: true),
        new("KhaozEngine.TileWorld/TileWorldDocument.Objects.cs", "    public IEnumerable<TileObject> AllObjects() => _regions.Values.SelectMany(r => r.Objects);", 1,
            "a7e669d7df22d64f3b1d27b7de8d495bf55241a66298066451573f75c22fe36d", Newer: true),
        new("KhaozEngine.TileWorld/TileWorldDocument.cs", "    public TileRegion? RegionAt(int x, int z) => GetRegion(RegionCoord.Of(x, z));", 1,
            "eee3f92e8e72f07dd70fe168ce6fa45cc371129df07864099f6e58a8f43b2683"),
        new("KhaozEngine.TileWorld/TileWorldDocument.cs", "    void RequirePlane(int plane)", 4,
            "3a6c435050579e0eb12a117459e6a07fccc721b27fe0cd3aa12f364504263f91"),
        new("KhaozEngine.TileWorld/TileWorldValidator.cs", "public sealed record TileWorldIssue(string Code, string Message, RegionCoord? Region, TileCoord? Tile)", 6,
            "d40f7c12e0f49c4d995528c14d7d976848e79ddf2a92cc92429b6fadf5f0c186"),
        new("KhaozEngine.TileWorld/TileWorldCatalogs.cs", "    public static (int SizeX, int SizeZ) Rotated(TileObjectArchetype a, int rotation) =>", 2,
            "220175ca680f997623b205bf74a2365a6b2d4a5fed92d151f89679b64c040b9c"),
        new("KhaozEngine.TileWorld/TileWorldCatalogs.cs", "    public static TileRect Of(TileObjectArchetype a, int x, int z, int rotation)", 5,
            "ecac37a7b193e966e75ccbed52aeb29578824779e777c25edcab80cbce173aa9"),
        new("KhaozEngine.TileWorld/TileWorldCatalogs.cs", "    readonly Dictionary<string, TileObjectArchetype> _archetypes = new(StringComparer.Ordinal);", 1,
            "d8db99d6764247d26965e5f8e6497ef13970415394768b52b08d59111ecff3e4"),
        new("KhaozEngine.TileWorld/TileWorldCatalogs.cs", "    public TileObjectArchetype? Archetype(string? id) =>", 2,
            "fdd516cc1262a1f6da21c21cf667ceb2c3dd4f2252bf2f79258ce5a527ba3378"),
        new("KhaozEngine.TileWorld/TileWorldCatalogs.cs", "    internal static TileWorldCatalogs FromRows(TileCatalogRows rows)", 15,
            "4495a3d3a3fd414ae333ff8714d3baa8cf2fa0f06ed91ea63bc994394630e456", Newer: true),
    ];

    private const string CollectorNamespace = "namespace KhaozEngine.TileWorld;\n",
        MovedNamespace = "namespace KhaozEngine.Tests.WorldData.Tiles.Oracle;\n\nusing KhaozEngine.TileWorld;\n";

    /// <summary>The pinned files that the product no longer has. They stand beside this one, with <see cref="MovedNamespace"/> for their namespace line.</summary>
    private static readonly string[] MovedSources =
        ["KhaozEngine.TileWorld/TileWorldInteriors.cs", "KhaozEngine.TileWorld/TileInteriorRoofSamples.cs", "KhaozEngine.TileWorld/TileInteriorInputs.cs"];

    /// <summary>A moved file as it is compiled here, with its first namespace line again, or null for a pin whose file still stands at its path.</summary>
    internal static byte[]? MovedBytes(Pin pin)
    {
        if (!MovedSources.Contains(pin.Path)) return null;
        using var text = new StreamReader(typeof(SourceInventory).Assembly.GetManifestResourceStream(Path.GetFileName(pin.Path))!);
        string[] parts = text.ReadToEnd().ReplaceLineEndings("\n").Split(MovedNamespace);
        return parts.Length == 2 ? Encoding.UTF8.GetBytes(string.Join(CollectorNamespace, parts))
            : throw new InvalidDataException($"{pin.Path} moved without its one namespace line.");
    }

    internal static void VerifyCollector(IReadOnlyList<string[]> source, string root)
    {
        foreach (Excerpt excerpt in CollectorExcerpts)
        {
            string[] live = File.ReadAllText(Path.Combine(root, excerpt.Path)).ReplaceLineEndings("\n").Split('\n');
            string[] frozen = excerpt.Newer ? live : source[Array.FindIndex(Sources, pin => pin.Path == excerpt.Path)];
            foreach (string[] file in new[] { live, frozen })
            {
                int from = Array.IndexOf(file, excerpt.First);
                if (from < 0 || TileOracleRunner.Hash(Encoding.UTF8.GetBytes(string.Join('\n', file.Skip(from).Take(excerpt.Lines)))) != excerpt.Sha256)
                    throw new InvalidDataException($"{excerpt.Path} has other lines from \"{excerpt.First.Trim()}\" on.");
            }
        }
    }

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
