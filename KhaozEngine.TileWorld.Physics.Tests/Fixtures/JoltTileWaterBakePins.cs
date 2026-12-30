using System;
using System.Collections.Generic;
using KhaozEngine.Locomotion;

namespace KhaozEngine.Tests.TileWorld.Physics.Fixtures;

internal static class JoltTileWaterBakePins
{
    static readonly IReadOnlyDictionary<(string World, WaterTraversalMode Mode, string Drops), string> ByCase =
        new Dictionary<(string, WaterTraversalMode, string), string>
    {
        [("census-bank", WaterTraversalMode.DryOnly, "drop")] = "d9f87909284d9f58886bc202e4b602a8c613aada36a0533ca15a9139e24136b7",
        [("census-bank", WaterTraversalMode.DryOnly, "no-drop")] = "e8dbf05954d46c8c1718f6109bc8ea2263d9e05cbabfb65020a0fe7949d128e3",
        [("census-bank", WaterTraversalMode.DryOnly, "terrain-drop")] = "5cf813cedcab68e0937a1c646e11fa79db8ad2dc46eb83895da2567f3133d915",
        [("census-bank", WaterTraversalMode.SurfaceSwimmer, "drop")] = "a4a7fbdc7532c083528790e2b1f0650554d69b6bdf09629cf4bb01f92b5c2670",
        [("census-bank", WaterTraversalMode.SurfaceSwimmer, "no-drop")] = "bb5ff2377a0161f341cf9a9670815d630916c531231fe29c49f81b248b394f02",
        [("census-bank", WaterTraversalMode.SurfaceSwimmer, "terrain-drop")] = "180c2e14b801ba0ad3eaf93bb77bd58f82aacfad8d00d816274a1369283620ff",
        [("census-bank", WaterTraversalMode.WadeOnly, "drop")] = "5db9e0e9998bc439b889d7986f3e19eef85cc5038d3cae5479fa21b304eacfcc",
        [("census-bank", WaterTraversalMode.WadeOnly, "no-drop")] = "02d574826a0e1dcccddc612d4fdcc850e446fe1d497207b6bb640405a4e7e04b",
        [("census-bank", WaterTraversalMode.WadeOnly, "terrain-drop")] = "f2bb13de0e68b12a52f93140acc7abf1033afbe10ac7049d78da94a69dd807a5",
        [("drawn-bed-level", WaterTraversalMode.DryOnly, "drop")] = "f38a800228e5fa67c9f14c0d46099f8b6c2f885b795a94b7d6953bc5827671bb",
        [("drawn-bed-level", WaterTraversalMode.DryOnly, "no-drop")] = "15b06537955d5404e4d61c240d728fd71540e1bec1bc488e9c50a088f51dddf8",
        [("drawn-bed-level", WaterTraversalMode.DryOnly, "terrain-drop")] = "ae411ba9ad1eccecbf45acb713d397f1221c147595aea9d563c5fff199dbb3f5",
        [("drawn-bed-level", WaterTraversalMode.SurfaceSwimmer, "drop")] = "3ef873a353ff6f8713ed759b7098b6316e875a33438821f2a62555802cdd7ea0",
        [("drawn-bed-level", WaterTraversalMode.SurfaceSwimmer, "no-drop")] = "6f75c67baf7a08a6dc9185876b290a39c9d56f31655878e295743172dc78923b",
        [("drawn-bed-level", WaterTraversalMode.SurfaceSwimmer, "terrain-drop")] = "877d737330fe01235054c4f1a9d683a250be33c88efcf0370e974390e422a782",
        [("drawn-bed-level", WaterTraversalMode.WadeOnly, "drop")] = "4964b973b4a497140b9a5531f1e13606b1e6cee0ae496805acffd5cab9439547",
        [("drawn-bed-level", WaterTraversalMode.WadeOnly, "no-drop")] = "99126982cf4ab4b04945c620e2ca23a1d3b5e44a778d40f0f6e6dfb3b9354f1e",
        [("drawn-bed-level", WaterTraversalMode.WadeOnly, "terrain-drop")] = "abacc3db640e1d99d1436334000ad0f06566e762cddc63aeecdd9e708253bde7",
        [("drawn-bed-sloped", WaterTraversalMode.DryOnly, "drop")] = "43cca0c0d8e9d2aedba60245506e6d114360497d65482dfb16dede4317a7ba2a",
        [("drawn-bed-sloped", WaterTraversalMode.DryOnly, "no-drop")] = "6a2d6d0d582a24c0edaa48a6f076c49a87aafae9fd9dfddce75d056f53c0ae5f",
        [("drawn-bed-sloped", WaterTraversalMode.DryOnly, "terrain-drop")] = "4dac8c552abbed6005b007319875abf9c4ec384748ac8726ecde6cf96b9b463c",
        [("drawn-bed-sloped", WaterTraversalMode.SurfaceSwimmer, "drop")] = "79a75b0c89f704ab3995dfc5cc114fed84b22466dd4d1e1d134327dc9630e207",
        [("drawn-bed-sloped", WaterTraversalMode.SurfaceSwimmer, "no-drop")] = "901842e76bb343216d53b43ec921e3f998cb764215b884fd060124a402f2ebf4",
        [("drawn-bed-sloped", WaterTraversalMode.SurfaceSwimmer, "terrain-drop")] = "7a0e52f9a8166e1a2f51987f34626231335dafe94d1b9e187fc4c224d64995f7",
        [("drawn-bed-sloped", WaterTraversalMode.WadeOnly, "drop")] = "384c3a0d9864fb991c0fddf98ee1eba223e7369d841f2886c8d3dd195186e7b5",
        [("drawn-bed-sloped", WaterTraversalMode.WadeOnly, "no-drop")] = "605bf93f67d29c27d32eabc7c2c9add226b069e6b54288fa5ab07801c49751fb",
        [("drawn-bed-sloped", WaterTraversalMode.WadeOnly, "terrain-drop")] = "fc85f051192c25fcc0d7dac395d51bf860cda92dc5e0d6e3b00348068049e6a5",
        [("shore-1697", WaterTraversalMode.DryOnly, "drop")] = "ef00d6ab8d496bf6e734908c0395218712ca9367a6e686c9c07477399e2177ad",
        [("shore-1697", WaterTraversalMode.DryOnly, "no-drop")] = "570cf85c161117074164a46ae558b74b8ea0298a7d49e9961383286dc96a5867",
        [("shore-1697", WaterTraversalMode.DryOnly, "terrain-drop")] = "a4d534fa69b539cdf7b6c7b363403278b2d7866e2799a73519ceb629e812729a",
        [("shore-1697", WaterTraversalMode.SurfaceSwimmer, "drop")] = "ca6c6a2f6feaab8488309fc607f0614625904d60014b5150aa317fc306106275",
        [("shore-1697", WaterTraversalMode.SurfaceSwimmer, "no-drop")] = "e165e61725cbf16989f7bff1cd6d9244dd7ef901466b0df27957302563df2072",
        [("shore-1697", WaterTraversalMode.SurfaceSwimmer, "terrain-drop")] = "66fe3a66ee39ba0ebf83ddc97a89240747405ba9f9e8c0994155a20f58b3d80c",
        [("shore-1697", WaterTraversalMode.WadeOnly, "drop")] = "31fa2c83c19725f4cc3bfb211e6327fe281ef10e81f0f9edcf0fb5c794d97ff4",
        [("shore-1697", WaterTraversalMode.WadeOnly, "no-drop")] = "02e3a168635389394c975051c449b18311a655b6d7f70f61f2a8d7dc5d59fd7d",
        [("shore-1697", WaterTraversalMode.WadeOnly, "terrain-drop")] = "cb93122d0dd70f837f3be59f352c1c4a7d5a2d57634227e15cf9a6beef16a89c",
        [("terrain-pool", WaterTraversalMode.DryOnly, "drop")] = "a6c4b075fe75b649b3d45c2e84678273df9ef86c51149177aa1eb225f7267aed",
        [("terrain-pool", WaterTraversalMode.DryOnly, "no-drop")] = "0e9da02ad4b219dd8975629d0a678c12f0b6c850c294d7a4d1505eabe23ae84a",
        [("terrain-pool", WaterTraversalMode.DryOnly, "terrain-drop")] = "acdbb93ee84882b5a99235846db758ca7b28d04e0689497bb6424d521bf6d821",
        [("terrain-pool", WaterTraversalMode.SurfaceSwimmer, "drop")] = "f01e0d37556bced2db5fd4fb0b349073f58c99602c3d854b897c7ea7a9e7be5e",
        [("terrain-pool", WaterTraversalMode.SurfaceSwimmer, "no-drop")] = "901e38d24a2999ad57576a72d882face38ac5250af89f44b53339b92c78d82f5",
        [("terrain-pool", WaterTraversalMode.SurfaceSwimmer, "terrain-drop")] = "cfb1e3ae1801cc08797167507dc009ee7f0be0d1227765583f43af5e25db70f7",
        [("terrain-pool", WaterTraversalMode.WadeOnly, "drop")] = "2c3ff567291a1610fe244e94f78ad11da77dd6edc5a08fe3cdb5655be5468ee2",
        [("terrain-pool", WaterTraversalMode.WadeOnly, "no-drop")] = "9db95f67d6f7aeac6f5de63fcf249864ff54ecef11ba6d3d1cab171c20542991",
        [("terrain-pool", WaterTraversalMode.WadeOnly, "terrain-drop")] = "9f96c36c1457a89515643314a57e39e72c1ebe5be879a432dc9cb26a7bb098df",
    };

    static readonly Dictionary<(string World, WaterTraversalMode Mode), string> LinuxTerrainDrops = new()
    {
        [("census-bank", WaterTraversalMode.DryOnly)] = "5f01ae4b32cc7642faf78c40046d92ba2cb4aba1554e637e3c3514801a35dae6",
        [("census-bank", WaterTraversalMode.SurfaceSwimmer)] = "1a8e872fc89cd109d8dc42833f502a00338b695b7213a2e33f3f77289cd95c06",
        [("census-bank", WaterTraversalMode.WadeOnly)] = "073f1c2156f377aff0c5c5523848c5327a5de81ed9e9087ea9b6d9fc51bb5eaa",
        [("drawn-bed-level", WaterTraversalMode.DryOnly)] = "e9ddc24961b554b3580e247f637aa596127240da87949a4b96df558694a9d225",
        [("drawn-bed-level", WaterTraversalMode.SurfaceSwimmer)] = "f23e11fa1c304aa226567f79ca7a2016bcd7ae64052d97715fea4bffc9b713a6",
        [("drawn-bed-level", WaterTraversalMode.WadeOnly)] = "55aae53080ee40a857ff0630a2269f1f8224a9376ac02fb18fd746b53a879541",
        [("drawn-bed-sloped", WaterTraversalMode.DryOnly)] = "9f5f1eda9a7239e7f97b088a411c3594324db4145a4692853483da9635a6c7c1",
        [("drawn-bed-sloped", WaterTraversalMode.SurfaceSwimmer)] = "d325f59ef12b0ada30330aa4bd3e4639d650a3a99b21baaefd733015416a41f0",
        [("drawn-bed-sloped", WaterTraversalMode.WadeOnly)] = "8ed5821a7c04727838096f6d59dfdaafc0d247ae242003a97af6616eef4258f1",
        [("shore-1697", WaterTraversalMode.DryOnly)] = "ecc4d1ec5d146bcfd5c59daebfdda78df374188d1598d71b997fb33da5c8102f",
        [("shore-1697", WaterTraversalMode.SurfaceSwimmer)] = "f52f40d2253a6aca4c03df0512f0fe2cc58c72dc5241a1e43d838bca2e1130f5",
        [("shore-1697", WaterTraversalMode.WadeOnly)] = "661cf36321dd316e09cd1856668c54bdafc6f6be86d118a5534f206bfe9b3e38",
        [("terrain-pool", WaterTraversalMode.DryOnly)] = "4f3449aa2b1e7a3a4c85dabcfb5ab1552ec7801ac90853d750ea98bc6872d1bc",
        [("terrain-pool", WaterTraversalMode.SurfaceSwimmer)] = "a18a4d2abef33147fef655d827782afffcc119223742c3e8bac56b5c81cd0fdf",
        [("terrain-pool", WaterTraversalMode.WadeOnly)] = "f3837b747f368405dfcb16214bde98f2998fb32a618b6ec4739eb61d7bea5b0f",
    };

    internal static IEnumerable<(string World, WaterTraversalMode Mode, string Drops)> Cases => ByCase.Keys;

    internal static string ForCase(string world, WaterTraversalMode mode, string drops) =>
        drops == "terrain-drop" && !OperatingSystem.IsMacOS()
            ? LinuxTerrainDrops[(world, mode)]
            : ByCase[(world, mode, drops)];
}
