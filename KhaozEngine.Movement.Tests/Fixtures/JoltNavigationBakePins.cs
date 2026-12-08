using System;
using System.Collections.Generic;

namespace KhaozEngine.Tests.Movement.Fixtures;

internal static class JoltNavigationBakePins
{
    internal const string Drop = "97cfb261680a7b457e56ec656794a43fd398201e7e9d3e1d915fe186842b02c0";
    internal const string Penetration = "8dc879897a4cdfed8602306ff7fc9d7c6d316988270a01de71ee5c55a523bc17";

    internal static readonly IReadOnlyDictionary<string, string> Contact = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["deck-over-ground"] = "93c3745173a787cc41e07a2da6fe657142d04d9ec372691de2f0a219867c3847",
        ["low-lip-bank"] = "ad8af3a37cbfdcfdfde994f00fdabea85b196e344efe95bde97c6c12b924e41a",
        ["mixed-legacy-contact"] = "35e2c5366a9a3e8641f0395de93a7308d3cfc790b3ce2adb2d22104fadb25d2f",
        ["multi-layer-row-bands"] = "3b7810f8854db80818bd01563069d3c4d4299f71a738f37f88a3a2fcf921aa64",
        ["rebased-origin"] = "03cb7658d170a0333bdb33f44f04079ee11e2096a724efd6bac94d1ba6b028b8",
        ["stair-accepted-refused"] = "4b6a542b605d85507c0cd3dfc5169aa606eb16adb206cad47b81b12555f76330",
        ["wade-only-pool"] = "25ef6a9a2080c8419e7ec4ac2a453b092b7090521a2dac165d847afa773456dd",
    };
}
